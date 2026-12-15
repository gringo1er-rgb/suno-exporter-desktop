using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SunoExporter;

/**
 * Auth Clerk pour suno.com (portage de ClerkAuth.kt) : le cookie __session
 * (JWT de session) est échangé contre des JWT d'accès courts via
 * https://clerk.suno.com/v1/client/sessions/{sid}/tokens, comme le site.
 */
public static class ClerkAuth
{
    private const string ClerkBase = "https://clerk.suno.com";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static string? _cachedJwt;
    private static long _cachedExp;

    public record JwtClaims(string? Sid, long Exp);

    public static JwtClaims? DecodeJwt(string token)
    {
        try
        {
            var parts = token.Split('.');
            if (parts.Length < 2) return null;
            var payload = Base64UrlDecode(parts[1]);
            using var doc = JsonDocument.Parse(payload);
            var sid = doc.RootElement.TryGetProperty("sid", out var s) ? s.GetString() : null;
            var exp = doc.RootElement.TryGetProperty("exp", out var e) && e.TryGetInt64(out var l) ? l : 0L;
            return new JwtClaims(sid, exp);
        }
        catch { return null; }
    }

    private static byte[] Base64UrlDecode(string s)
    {
        var t = s.Replace('-', '+').Replace('_', '/');
        switch (t.Length % 4) { case 2: t += "=="; break; case 3: t += "="; break; }
        return Convert.FromBase64String(t);
    }

    public static void Invalidate() { _cachedJwt = null; _cachedExp = 0; }

    public static string? SessionCookie =>
        string.IsNullOrWhiteSpace(Settings.Current.SessionCookie) ? null : Settings.Current.SessionCookie.Trim();

    /** JWT d'accès frais, ou null si non connecté / expiré. */
    public static async Task<string?> AccessTokenAsync()
    {
        var session = SessionCookie;
        if (session == null) return null;
        await Gate.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!string.IsNullOrEmpty(_cachedJwt) && _cachedExp > now + 15) return _cachedJwt;

            var claims = DecodeJwt(session);
            if (claims?.Sid != null)
            {
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post,
                        $"{ClerkBase}/v1/client/sessions/{claims.Sid}/tokens");
                    req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + session);
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    req.Headers.Referrer = new Uri("https://suno.com/");
                    req.Headers.UserAgent.ParseAdd("Mozilla/5.0");
                    req.Content = new ByteArrayContent(Array.Empty<byte>());
                    using var resp = await Http.SendAsync(req);
                    if (resp.IsSuccessStatusCode)
                    {
                        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                        if (doc.RootElement.TryGetProperty("jwt", out var j) && j.GetString() is { Length: > 10 } jwt)
                        {
                            _cachedJwt = jwt;
                            _cachedExp = DecodeJwt(jwt)?.Exp ?? (now + 50);
                            return jwt;
                        }
                    }
                }
                catch { /* repli : session directe */ }
            }

            if (claims != null && claims.Exp != 0 && claims.Exp < now) return null; // session expirée
            _cachedJwt = session;
            _cachedExp = claims?.Exp ?? (now + 300);
            return session;
        }
        finally { Gate.Release(); }
    }
}
