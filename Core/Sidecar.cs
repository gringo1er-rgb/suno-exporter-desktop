using System.Text;

namespace SunoExporter;

/**
 * Sidecar TXT au format de l'app Android : lignes « clé: valeur » puis
 * « lyrics: » suivi des paroles jusqu'à la fin.
 */
public class SidecarMeta
{
    public string Title = "", Artist = "", Album = "Suno AI Music", Tags = "", Model = "", CreatedAt = "",
                  ClipId = "", WorkspaceId = "", ImageUrl = "", Prompt = "", Lyrics = "";
    public double Duration;
    public IReadOnlyList<LyricCue> SynchronizedLyrics { get; set; } = Array.Empty<LyricCue>();

    public static void ImportLrc(SidecarMeta metadata, string path)
    {
        if (!File.Exists(path)) return;
        var cues = LyricTiming.ParseLrc(File.ReadAllText(path));
        if (cues.Length == 0) throw new InvalidDataException($"Le fichier {Path.GetFileName(path)} ne contient aucune parole horodatée valide.");
        metadata.SynchronizedLyrics = cues;
        if (string.IsNullOrWhiteSpace(metadata.Lyrics))
            metadata.Lyrics = string.Join("\n", cues.Select(c => c.Text));
    }

    public static string Build(SidecarMeta m)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"title: {m.Title}");
        sb.AppendLine($"artist: {m.Artist}");
        sb.AppendLine($"album: {m.Album}");
        sb.AppendLine($"tags: {m.Tags}");
        sb.AppendLine($"model: {m.Model}");
        sb.AppendLine($"duration: {m.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        sb.AppendLine($"created_at: {m.CreatedAt}");
        sb.AppendLine($"clip_id: {m.ClipId}");
        sb.AppendLine($"workspace_id: {m.WorkspaceId}");
        sb.AppendLine($"image_url: {m.ImageUrl}");
        sb.AppendLine($"prompt: {m.Prompt.Replace("\n", "\\n")}");
        if (m.SynchronizedLyrics.Count > 0)
        {
            sb.AppendLine("lyrics_timed:");
            foreach (var cue in m.SynchronizedLyrics) sb.AppendLine(LyricTiming.Format(cue));
        }
        sb.AppendLine("lyrics:");
        sb.AppendLine(m.Lyrics);
        return sb.ToString();
    }

    private static readonly string[] Keys =
        { "title", "artist", "album", "tags", "model", "duration", "created_at", "clip_id", "workspace_id", "image_url", "prompt" };

    public static SidecarMeta Parse(string text)
    {
        var map = new Dictionary<string, string>();
        var lyrics = new StringBuilder();
        var timed = new StringBuilder();
        var inLyrics = false;
        var inTimed = false;
        foreach (var line in text.Split('\n'))
        {
            var clean = line.TrimEnd('\r');
            if (inLyrics) { lyrics.Append(clean).Append('\n'); continue; }
            var idx = clean.IndexOf(':');
            var key = idx > 0 ? clean[..idx].Trim().ToLowerInvariant() : "";
            if (key == "lyrics") { inLyrics = true; if (clean[(idx + 1)..].Trim() is { Length: > 0 } first) lyrics.Append(first).Append('\n'); continue; }
            if (key == "lyrics_timed") { inTimed = true; continue; }
            if (inTimed) { timed.Append(clean).Append('\n'); continue; }
            if (Keys.Contains(key)) map[key] = clean[(idx + 1)..].Trim();
        }
        var plain = lyrics.ToString().Trim();
        var cues = LyricTiming.ParseLrc(timed.Length > 0 ? timed.ToString() : plain);
        if (cues.Length > 0 && (plain.Length == 0 || timed.Length == 0))
            plain = string.Join("\n", cues.Select(c => c.Text));
        return new SidecarMeta
        {
            Title = map.GetValueOrDefault("title", "Suno Track"),
            Artist = map.GetValueOrDefault("artist", "Suno AI"),
            Album = map.GetValueOrDefault("album", "Suno AI Music"),
            Tags = map.GetValueOrDefault("tags", ""),
            Model = map.GetValueOrDefault("model", ""),
            Duration = double.TryParse(map.GetValueOrDefault("duration", "0"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0,
            CreatedAt = map.GetValueOrDefault("created_at", ""),
            ClipId = map.GetValueOrDefault("clip_id", ""),
            WorkspaceId = map.GetValueOrDefault("workspace_id", ""),
            ImageUrl = map.GetValueOrDefault("image_url", ""),
            Prompt = map.GetValueOrDefault("prompt", "").Replace("\\n", "\n"),
            Lyrics = plain,
            SynchronizedLyrics = cues,
        };
    }

    public static SidecarMeta FromClip(SunoApi.Clip c) => new()
    {
        Title = c.Title, Artist = c.Artist, Tags = c.Tags, Model = c.Model,
        Duration = c.Duration, CreatedAt = c.CreatedAt, ClipId = c.Id,
        WorkspaceId = c.WorkspaceId, ImageUrl = c.ImageUrl, Prompt = c.Prompt,
        Lyrics = !string.IsNullOrWhiteSpace(c.Lyrics) ? c.Lyrics : string.Join("\n", c.SynchronizedLyrics.Select(cue => cue.Text)),
        SynchronizedLyrics = c.SynchronizedLyrics,
    };
}
