using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SunoExporter;

/** ffmpeg : décodage/décodage+encodage MP3 (libmp3lame), comme la version Android (VBR q2). */
public static class Ffmpeg
{
    private static string? _path;

    public static string Locate()
    {
        if (_path != null) return _path;
        var exe = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        var nextToApp = Path.Combine(AppContext.BaseDirectory, exe);
        if (File.Exists(nextToApp)) { _path = nextToApp; return _path; }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            try { var c = Path.Combine(dir, exe); if (File.Exists(c)) { _path = c; return _path; } } catch { }
        }
        throw new SunoException(
            "ffmpeg introuvable. " + (OperatingSystem.IsWindows()
                ? "Il est normalement fourni avec l'installation."
                : "Installez-le : sudo apt install ffmpeg"));
    }

    private static ProcessStartInfo Psi(string args) =>
        new(Locate(), args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };

    public static void EncodeMp3(string input, string output, IProgress<double>? progress)
    {
        var total = ProbeDuration(input);
        using var p = Process.Start(Psi(
            $"-hide_banner -nostdin -loglevel error -progress pipe:1 -y -i \"{input}\" " +
            "-vn -map 0:a:0 -map_metadata -1 -map_chapters -1 -c:a libmp3lame -q:a 2 -write_xing 1 -f mp3 " +
            $"\"{output}\""))!;
        var errTask = p.StandardError.ReadToEndAsync();
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null)
            if (total > 0 && line.StartsWith("out_time_us=") &&
                long.TryParse(line[12..], out var us))
                progress?.Report(Math.Min((double)us / 1_000_000 / total, 1.0));
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new SunoException($"ffmpeg (code {p.ExitCode}) : {Tail(errTask.GetAwaiter().GetResult())}");
    }

    public static void ToWav(string input, string output)
    {
        using var p = Process.Start(Psi(
            $"-hide_banner -nostdin -loglevel error -y -i \"{input}\" -vn -map 0:a:0 -ac 2 -ar 44100 \"{output}\""))!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new SunoException($"ffmpeg (décodage aperçu) : {Tail(err)}");
    }

    public static double ProbeDuration(string file)
    {
        try
        {
            using var p = Process.Start(Psi($"-hide_banner -i \"{file}\" -f null -"))!;
            var err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            var m = Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(\.\d+)?)");
            if (m.Success)
                return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
                       + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        }
        catch { }
        return 0;
    }

    private static string Tail(string s) =>
        string.Join(" | ", s.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).TakeLast(2).Select(l => l.Trim()));
}

/** Écrivain ID3v2.3 (porté de sunoforge) : TIT2, TPE1, TALB, TCON, TYER, USLT, APIC (pochette frontale). */
public static class Id3
{
    private static byte[] Synchsafe(int n) => new[]
    {
        (byte)((n >> 21) & 0x7F), (byte)((n >> 14) & 0x7F), (byte)((n >> 7) & 0x7F), (byte)(n & 0x7F)
    };

    private static byte[] Utf16Bytes(string s)
    {
        var le = Encoding.Unicode.GetBytes(s);
        var d = new byte[le.Length + 2];
        d[0] = 0xFF; d[1] = 0xFE;
        Array.Copy(le, 0, d, 2, le.Length);
        return d;
    }

    private static byte[] Frame(string id, byte[] body)
    {
        var f = new List<byte>(Encoding.ASCII.GetBytes(id));
        f.Add((byte)(body.Length >> 24)); f.Add((byte)(body.Length >> 16));
        f.Add((byte)(body.Length >> 8)); f.Add((byte)body.Length);
        f.Add(0); f.Add(0);
        f.AddRange(body);
        return f.ToArray();
    }

    private static byte[] TextFrame(string id, string text)
    {
        var body = new List<byte> { 0x01 };
        body.AddRange(Utf16Bytes(text));
        return Frame(id, body.ToArray());
    }

    private static byte[] SynchronizedLyricsFrame(IReadOnlyList<LyricCue> cues)
    {
        using var body = new MemoryStream();
        body.WriteByte(0x01); // texte UTF-16 avec BOM
        body.Write("und"u8); // langue non spécifiée
        body.WriteByte(0x02); // horodatage absolu en millisecondes
        body.WriteByte(0x01); // paroles
        body.Write(Utf16Bytes(""));
        body.WriteByte(0);
        body.WriteByte(0);
        Span<byte> timestamp = stackalloc byte[4];
        foreach (var cue in cues.OrderBy(c => c.Milliseconds))
        {
            body.Write(Utf16Bytes("\n" + cue.Text.Replace('\0', ' ')));
            body.WriteByte(0);
            body.WriteByte(0);
            BinaryPrimitives.WriteUInt32BigEndian(timestamp, cue.Milliseconds);
            body.Write(timestamp);
        }
        return Frame("SYLT", body.ToArray());
    }

    public static byte[] Build(SidecarMeta m, byte[]? cover, string coverMime)
    {
        var frames = new List<byte>();
        void Add(byte[] f) => frames.AddRange(f);
        if (m.Title.Length > 0) Add(TextFrame("TIT2", m.Title));
        if (m.Artist.Length > 0) Add(TextFrame("TPE1", m.Artist));
        if (m.Album.Length > 0) Add(TextFrame("TALB", m.Album));
        if (m.Tags.Length > 0) Add(TextFrame("TCON", m.Tags.Length > 200 ? m.Tags[..200] : m.Tags));
        if (m.CreatedAt.Length >= 4) Add(TextFrame("TYER", m.CreatedAt[..4]));
        if (m.Lyrics.Length > 0)
        {
            var body = new List<byte> { 0x01 };
            body.AddRange(Encoding.ASCII.GetBytes("eng"));
            body.AddRange(new byte[] { 0xFF, 0xFE, 0x00, 0x00 });
            body.AddRange(Utf16Bytes(m.Lyrics));
            Add(Frame("USLT", body.ToArray()));
        }
        if (m.SynchronizedLyrics.Count > 0) Add(SynchronizedLyricsFrame(m.SynchronizedLyrics));
        if (cover != null && cover.Length > 0)
        {
            var body = new List<byte>();
            body.Add(0x00);
            body.AddRange(Encoding.ASCII.GetBytes(coverMime)); body.Add(0x00);
            body.Add(0x03); // pochette frontale
            body.Add(0x00);
            body.AddRange(cover);
            Add(Frame("APIC", body.ToArray()));
        }
        var tag = new List<byte>(Encoding.ASCII.GetBytes("ID3"));
        tag.AddRange(new byte[] { 0x03, 0x00, 0x00 });
        tag.AddRange(Synchsafe(frames.Count));
        tag.AddRange(frames);
        return tag.ToArray();
    }
}

public static class Cover
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    }) { Timeout = TimeSpan.FromSeconds(30) };

    public static (byte[] Data, string Mime)? Download(string url)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
            req.Headers.Referrer = new Uri("https://suno.com/");
            using var resp = Http.Send(req);
            if (!resp.IsSuccessStatusCode) return null;
            var data = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            if (data.Length <= 1024) return null;
            var mime = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (!mime.StartsWith("image/"))
            {
                if (data.Length > 2 && data[0] == 0xFF && data[1] == 0xD8) mime = "image/jpeg";
                else if (data.Length > 4 && data[0] == 0x89 && data[1] == 0x50) mime = "image/png";
                else if (data.Length > 12 && Encoding.ASCII.GetString(data, 0, 4) == "RIFF" &&
                         Encoding.ASCII.GetString(data, 8, 4) == "WEBP") mime = "image/webp";
                else mime = "image/jpeg";
            }
            else if (mime == "image/jpg") mime = "image/jpeg";
            return (data, mime);
        }
        catch { return null; }
    }
}
