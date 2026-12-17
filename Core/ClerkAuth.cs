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
    private static string? _cachedSession;
    private static string? _cachedJwt;
    private static long _cachedExp;

    public record JwtClaims(string? Sid, long Exp);

    public static (string? Token, string? Error) ParseSessionInput(string? input, long now)
    {
        var text = input?.Trim() ?? "";
        if (text.StartsWith("__session=", StringComparison.Ordinal))
            text = text["__session=".Length..].Trim();
        text = text.TrimEnd(';').TrimEnd();
        if (text.Length == 0) return (null, "Colle la valeur de la session Suno pour continuer.");
        var parts = text.Split('.');
        if (parts.Length != 3 || parts.Any(p => p.Length == 0 || p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            || DecodeJwt(text) is not { Exp: > 0 } claims)
            return (null, "Cette valeur n’est pas une session Suno complète. Consulte l’aide ci-dessus.");
        if (claims.Exp <= now) return (null, "La session a expiré. Actualise Suno dans le navigateur, puis importe la nouvelle valeur.");
        return (text, null);
    }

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

    public static void Invalidate() { _cachedSession = null; _cachedJwt = null; _cachedExp = 0; }

    public static string? SessionCookie =>
        string.IsNullOrWhiteSpace(Settings.Current.SessionCookie) ? null : Settings.Current.SessionCookie.Trim();

    /** JWT d'accès frais, ou null si non connecté / expiré. */
    public static async Task<string?> AccessTokenAsync(CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var session = SessionCookie;
            if (session == null) return null;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (_cachedSession == session && _cachedJwt != null && _cachedExp > now + 15) return _cachedJwt;
            var jwt = await ExchangeSessionAsync(session, cancellationToken);
            _cachedSession = session;
            _cachedJwt = jwt;
            _cachedExp = jwt == null ? 0 : (DecodeJwt(jwt)?.Exp ?? (now + 50));
            return jwt;
        }
        finally { Gate.Release(); }
    }

    /** Teste une session candidate sans modifier la session active ni les réglages. */
    internal static async Task<string?> ExchangeSessionAsync(string session, CancellationToken cancellationToken = default)
    {
        var claims = DecodeJwt(session);
        if (!string.IsNullOrEmpty(claims?.Sid))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post,
                    $"{ClerkBase}/v1/client/sessions/{Uri.EscapeDataString(claims.Sid)}/tokens");
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + session);
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.TryAddWithoutValidation("Origin", "https://suno.com");
                req.Headers.Referrer = new Uri("https://suno.com/");
                req.Headers.UserAgent.ParseAdd(SunoApi.Ua);
                req.Content = new ByteArrayContent(Array.Empty<byte>());
                using var resp = await Http.SendAsync(req, cancellationToken);
                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cancellationToken));
                    if (doc.RootElement.TryGetProperty("jwt", out var j) && j.GetString() is { Length: > 10 } jwt)
                        return jwt;
                }
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested) { /* repli : session directe */ }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return claims is { Exp: > 0 } && claims.Exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ? null : session;
    }
}
