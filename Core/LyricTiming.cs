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
}
