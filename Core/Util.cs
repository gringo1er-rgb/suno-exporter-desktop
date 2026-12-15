namespace SunoExporter;

internal static class StringExt
{
    public static string Truncate(this string s, int n) => s.Length <= n ? s : s[..n] + "…";
    public static string IfEmpty(this string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;
}
