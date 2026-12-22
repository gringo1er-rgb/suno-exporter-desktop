using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SunoExporter;

public sealed record LyricCue(uint Milliseconds, string Text);

internal static partial class LyricTiming
{
    [GeneratedRegex(@"\G\[(\d+):([0-5]\d)(?:[.:](\d{1,3}))?\]", RegexOptions.CultureInvariant)]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"^\[offset:([+-]?\d+)\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Offset();

    public static LyricCue[] ParseLrc(string text)
    {
        var cues = new List<LyricCue>();
        var input = text.Split('\n');
        var offset = 0;
        foreach (var line in input)
        {
            var match = Offset().Match(line.Trim());
            if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.AllowLeadingSign,
                                              CultureInfo.InvariantCulture, out var value)) offset = value;
        }
        foreach (var raw in input)
        {
            var line = raw.Trim().TrimStart('\uFEFF');
            var starts = new List<long>();
            var at = 0;
            while (at < line.Length)
            {
                var match = Timestamp().Match(line, at);
                if (!match.Success) break;
                at += match.Length;
                if (!uint.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var min)) continue;
                var sec = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
                var ms = int.Parse(match.Groups[3].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                starts.Add((long)min * 60_000 + sec * 1_000 + ms + offset);
            }
            var lyrics = line[at..].TrimStart();
            if (lyrics.Length == 0) continue;
            foreach (var start in starts.Where(start => start <= uint.MaxValue))
                cues.Add(new((uint)Math.Max(0, start), lyrics));
        }
        return cues.Distinct().OrderBy(cue => cue.Milliseconds).ToArray();
    }

    public static LyricCue[] FromMetadata(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("aligned_lyrics", out var rows)
            || rows.ValueKind != JsonValueKind.Array) return Array.Empty<LyricCue>();
        var cues = new List<LyricCue>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var text = Text(row);
            var start = Start(row);
            if (row.TryGetProperty("words", out var words) && words.ValueKind == JsonValueKind.Array)
            {
                var valid = words.EnumerateArray().Where(w => w.ValueKind == JsonValueKind.Object).ToArray();
                start = valid.Where(w => Text(w).Length > 0).Select(Start).Min() ?? start;
                if (string.IsNullOrWhiteSpace(text)) text = string.Join(' ', valid.Select(Text).Where(s => s.Length > 0));
            }
            text = text.Trim();
            if (text.Length == 0 || (text.StartsWith('[') && text.EndsWith(']')) || start is not uint ms) continue;
            foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                cues.Add(new(ms, line));
        }
        return cues.Distinct().OrderBy(cue => cue.Milliseconds).ToArray();
    }

    private static string Text(JsonElement row)
    {
        foreach (var key in new[] { "text", "word" })
            if (row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        return "";
    }

    private static uint? Start(JsonElement row)
    {
        foreach (var key in new[] { "start_s", "start" })
        {
            if (!row.TryGetProperty(key, out var value)) continue;
            var raw = value.ValueKind == JsonValueKind.String ? value.GetString() :
                      value.ValueKind == JsonValueKind.Number ? value.GetRawText() : null;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds >= 0 && Math.Round(seconds * 1000, MidpointRounding.AwayFromZero) is var ms && ms <= uint.MaxValue)
                return (uint)ms;
        }
        return null;
    }

    public static string Format(LyricCue cue) => FormattableString.Invariant(
        $"[{cue.Milliseconds / 60_000:00}:{cue.Milliseconds / 1000 % 60:00}.{cue.Milliseconds % 1000:000}]{cue.Text}");

    // ---- réponse /api/gen/{id}/aligned_lyrics/v3 (port du parseur tolérant Android) ----

    private static readonly string[] Containers =
        { "lines", "items", "lyrics_lines", "lyricsLines", "aligned_lyrics", "alignedLyrics", "lyric_lines", "lyricLines", "segments", "cues", "data" };
    private static readonly string[] TimeMsKeys =
        { "startMs", "start_ms", "startMS", "timeMs", "time_ms", "offsetMs", "offset_ms", "beginMs" };
    private static readonly string[] TimeSKeys =
        { "start_s", "startTime", "start_time", "start", "time", "timestamp", "begin", "at", "t" };
    private static readonly string[] TextKeys =
        { "text", "line", "lyric", "word", "words", "value", "content", "lyrics" };
    private static readonly Regex LrcStamp = new(@"^\s*\[(\d{1,4}):(\d{1,2})(?:[.:](\d{1,3}))?\]",
        RegexOptions.CultureInvariant);

    private static JsonElement? FindLineArray(JsonElement payload, int depth = 0)
    {
        if (depth > 4) return null;
        if (payload.ValueKind == JsonValueKind.Array) return payload;
        if (payload.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in Containers)
        {
            if (!payload.TryGetProperty(key, out var v)) continue;
            if (v.ValueKind == JsonValueKind.Array) return v;
            if (v.ValueKind == JsonValueKind.Object && FindLineArray(v, depth + 1) is { } nested) return nested;
        }
        return null;
    }

    private static double? Num(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Number => v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null,
        JsonValueKind.String => double.TryParse((v.GetString() ?? "").Trim().Replace(',', '.'),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var p) && double.IsFinite(p) ? p : null,
        _ => null,
    };

    private static string EntryText(JsonElement entry) => entry.ValueKind switch
    {
        JsonValueKind.String => (entry.GetString() ?? "").Trim(),
        JsonValueKind.Object => TextKeys
            .Select(k => entry.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null)
            .FirstOrDefault(s => !string.IsNullOrEmpty(s)) ?? "",
        _ => "",
    };

    private static uint? EntryMs(JsonElement entry)
    {
        foreach (var key in TimeMsKeys)
            if (entry.TryGetProperty(key, out var v) && Num(v) is { } ms && ms >= 0 && ms <= uint.MaxValue)
                return (uint)Math.Round(ms);
        foreach (var key in TimeSKeys)
            if (entry.TryGetProperty(key, out var v) && Num(v) is { } s && s >= 0 && s * 1000 <= uint.MaxValue)
                return (uint)Math.Round(s * 1000);
        if (entry.TryGetProperty("timestamps", out var stamps) && stamps.ValueKind == JsonValueKind.Array &&
            stamps.GetArrayLength() > 0 && Num(stamps[0]) is { } t && t >= 0 && t * 1000 <= uint.MaxValue)
            return (uint)Math.Round(t * 1000);
        return null;
    }

    public static LyricCue[] FromAlignedResponse(JsonElement payload)
    {
        if (FindLineArray(payload) is not { } arr) return Array.Empty<LyricCue>();
        var cues = new List<LyricCue>();
        foreach (var entry in arr.EnumerateArray())
        {
            var text = EntryText(entry);
            if (text.Length == 0) continue;
            uint? ms = null;
            var stamp = LrcStamp.Match(text);
            if (stamp.Success)
            {
                var frac = int.Parse((stamp.Groups[3].Value + "000")[..3], CultureInfo.InvariantCulture);
                ms = (uint)((int.Parse(stamp.Groups[1].Value, CultureInfo.InvariantCulture) * 60 +
                             int.Parse(stamp.Groups[2].Value, CultureInfo.InvariantCulture)) * 1000 + frac);
                text = text[stamp.Length..].Trim();
            }
            if (ms == null && entry.ValueKind == JsonValueKind.Object) ms = EntryMs(entry);
            if (ms == null || text.Length == 0 || (text.StartsWith('[') && text.EndsWith(']'))) continue;
            cues.Add(new(ms.Value, text));
        }
        return cues.Distinct().OrderBy(cue => cue.Milliseconds).ToArray();
    }
}
