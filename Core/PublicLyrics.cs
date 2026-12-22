using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SunoExporter;

/**
 * Paroles affichées sur la page publique suno.com/song/{id} (port de
 * PublicLyrics.kt Android) : texte seul, jamais d'horodatage inventé.
 * Gère la forme visible directe et la forme « flight » repliée
 * (<template>/<button> + self.__next_f.push).
 */
public static partial class PublicLyrics
{
    [GeneratedRegex(@"<h3\b[^>]*>\s*Lyrics\s*</h3>\s*</div>\s*<p\b[^>]*>(.*?)</p>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    [GeneratedRegex(@"<script[^>]*>\s*self\.__next_f\.push\((.*?)\)\s*</script>", RegexOptions.Singleline)]
    private static partial Regex Payloads();

    [GeneratedRegex(@"(?:^|\n)[0-9a-f]+:T([0-9a-f]+),")]
    private static partial Regex TextStart();

    private static string Flat(string v) => Regex.Replace(v.Trim(), @"\s+", " ");

    internal static string UnescapeFlight(string t)
    {
        if (!t.Contains('\\')) return t;
        var outS = new StringBuilder(t.Length);
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '\\' && i + 1 < t.Length)
            {
                switch (t[i + 1])
                {
                    case 'n': outS.Append('\n'); i += 2; continue;
                    case 't': outS.Append('\t'); i += 2; continue;
                    case '[': case ']': case '\\': case '\'': case '"':
                        outS.Append(t[i + 1]); i += 2; continue;
                }
            }
            outS.Append(t[i]);
        }
        return outS.ToString();
    }

    private static string HtmlToText(string html)
    {
        var withBreaks = Regex.Replace(html, @"(?i)<br\s*/?>|</p>", "\n");
        var text = Regex.Replace(withBreaks, @"<[^>]+>", "");
        return WebUtility.HtmlDecode(text).Trim();
    }

    public static string? Extract(string html)
    {
        var match = Heading().Match(html);
        if (!match.Success) return null;
        var p = match.Groups[1].Value;
        var visible = HtmlToText(p.Split("<!--")[0].Split("<template")[0].Split("<button")[0]);
        if (visible.Length == 0) return null;
        var needsExpansion = p.Contains("<template") || p.Contains("<button");
        if (!needsExpansion) return visible;

        var rows = new StringBuilder();
        foreach (var payload in Payloads().Matches(html).Take(1000))
        {
            try
            {
                using var doc = JsonDocument.Parse(payload.Groups[1].Value);
                if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 1 &&
                    doc.RootElement[0].GetInt32() == 1)
                    rows.Append(doc.RootElement[1].GetString());
            }
            catch { }
        }
        var rowsText = rows.ToString();
        var bytes = Encoding.UTF8.GetBytes(rowsText);
        var prefix = Flat(UnescapeFlight(visible));
        string? found = null;
        var seen = new HashSet<string>();
        foreach (var m in TextStart().Matches(rowsText).Take(200))
        {
            var size = int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : -1;
            if (size is < 1 or > 96000) continue;
            var start = Encoding.UTF8.GetByteCount(rowsText[..(m.Index + m.Length)]);
            if (start + size > bytes.Length) continue;
            var chunk = UnescapeFlight(Encoding.UTF8.GetString(bytes, start, size).Trim());
            if (!Flat(chunk).StartsWith(prefix, StringComparison.Ordinal) || !seen.Add(chunk)) continue;
            if (found != null) return found == chunk ? found : null; // ambiguïté → prudence
            found = chunk;
        }
        return found;
    }
}
