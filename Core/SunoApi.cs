using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SunoExporter;

/** Client de l'API studio Suno (portage de SunoApi.kt). */
public class SunoApi
{
    public record Workspace(string Id, string Name, int ClipCount);
    public record Clip(string Id, string Title, string Artist, string Tags, string Model, double Duration,
                       string CreatedAt, string Prompt, string Lyrics, string ImageUrl, string WorkspaceId)
    {
        public IReadOnlyList<LyricCue> SynchronizedLyrics { get; init; } = Array.Empty<LyricCue>();
    }

    private const string ApiBase = "https://studio-api-prod.suno.com";
    internal const string Ua =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private static readonly HttpClient Http = NewClient();
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private static HttpClient NewClient()
    {
        var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(120) };
    }

    private static string BrowserToken()
    {
        var inner = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $"{{\"timestamp\":{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}}}"));
        return $"{{\"token\":\"{inner}\"}}";
    }

    private static async Task<JsonElement> Request(string path, string? body = null,
        string? explicitToken = null, CancellationToken cancellationToken = default)
    {
        var token = explicitToken ?? await ClerkAuth.AccessTokenAsync(cancellationToken)
            ?? throw new SunoException("Non connecté à Suno");
        using var req = new HttpRequestMessage(body != null ? HttpMethod.Post : HttpMethod.Get, ApiBase + path);
        req.Headers.Add("User-Agent", Ua);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        req.Headers.Referrer = new Uri("https://suno.com/");
        req.Headers.TryAddWithoutValidation("Origin", "https://suno.com");
        req.Headers.TryAddWithoutValidation("device-id", Settings.Current.DeviceId);
        req.Headers.TryAddWithoutValidation("browser-token", BrowserToken());
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode} sur {path}", null, resp.StatusCode);
        var text = await resp.Content.ReadAsStringAsync(cancellationToken);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
        return doc.RootElement.Clone();
    }

    private const string WorkspaceQuery = "&sort=created_at&show_trashed=false&exclude_shared=false";

    public static async Task<bool> VerifySessionAsync(string session, CancellationToken cancellationToken)
    {
        var token = await ClerkAuth.ExchangeSessionAsync(session, cancellationToken);
        if (token == null) return false;
        try
        {
            var data = await Request("/api/project/me?page=1" + WorkspaceQuery,
                explicitToken: token, cancellationToken: cancellationToken);
            if (data.ValueKind == JsonValueKind.Object && (data.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array
                || data.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object
                    && nested.TryGetProperty("projects", out projects) && projects.ValueKind == JsonValueKind.Array))
                return true;
            throw new SunoException("Réponse inattendue de Suno.");
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { return false; }
    }

    public async Task<List<Workspace>> WorkspacesAsync()
    {
        var outp = new List<Workspace>();
        for (int page = 1; page <= 20; page++)
        {
            var data = await Request($"/api/project/me?page={page}" + WorkspaceQuery);
            var arr = data.TryGetProperty("projects", out var p) ? p
                : data.TryGetProperty("data", out var d) && d.TryGetProperty("projects", out var p2) ? p2
                : default;
            if (arr.ValueKind != JsonValueKind.Array) break;
            foreach (var o in arr.EnumerateArray())
            {
                var id = Str(o, "id").IfEmpty(Str(o, "project_id"));
                if (id.Length == 0) continue;
                outp.Add(new Workspace(id,
                    Str(o, "name").IfEmpty(Str(o, "title").IfEmpty(id)),
                    o.TryGetProperty("clip_count", out var cc) && cc.TryGetInt32(out var n) ? n : -1));
            }
            var total = data.TryGetProperty("num_total_results", out var t) && t.TryGetInt32(out var tv) ? tv : outp.Count;
            if (arr.GetArrayLength() == 0 || outp.Count >= total) break;
        }
        return outp;
    }

    public async Task<(List<Clip> Clips, string? NextCursor)> FeedPageAsync(string workspaceId, string? cursor,
        CancellationToken cancellationToken = default)
    {
        var body = JsonSerializer.Serialize(new
        {
            cursor, limit = 100,
            filters = new { workspace = new { presence = "True", workspaceId } },
        });
        return ParseFeedPage(await Request("/api/feed/v3", body, cancellationToken: cancellationToken));
    }

    internal static (List<Clip> Clips, string? NextCursor) ParseFeedPage(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new SunoException("Page Suno illisible.");
        var root = data.TryGetProperty("data", out var inner) && inner.ValueKind == JsonValueKind.Object ? inner : data;
        var clips = new List<Clip>();
        void Collect(JsonElement list)
        {
            foreach (var e in list.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (e.TryGetProperty("clips", out var embedded) && embedded.ValueKind == JsonValueKind.Array) Collect(embedded);
                else
                {
                    var raw = e.TryGetProperty("clip", out var clip) && clip.ValueKind == JsonValueKind.Object ? clip : e;
                    if (Normalize(raw) is { } normalized) clips.Add(normalized);
                }
            }
        }
        if (root.TryGetProperty("clips", out var direct) && direct.ValueKind == JsonValueKind.Array) Collect(direct);
        else if (root.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array) Collect(entries);
        else throw new SunoException("La réponse Suno ne contient pas de liste de pistes.");
        var next = Str(root, "next_cursor").IfEmpty(Str(data, "next_cursor"));
        if (!root.TryGetProperty("has_more", out var more)) data.TryGetProperty("has_more", out more);
        var finished = more.ValueKind == JsonValueKind.False ||
            more.ValueKind == JsonValueKind.String && string.Equals(more.GetString(), "false", StringComparison.OrdinalIgnoreCase);
        if (!finished && string.IsNullOrWhiteSpace(next) && (more.ValueKind == JsonValueKind.True ||
            more.ValueKind == JsonValueKind.String && string.Equals(more.GetString(), "true", StringComparison.OrdinalIgnoreCase)))
            throw new SunoException("Suno signale une suite sans fournir de curseur.");
        return (clips, finished || string.IsNullOrWhiteSpace(next) ? null : next);
    }

    public async Task<Clip?> ClipAsync(string id)
    {
        try
        {
            var data = await Request($"/api/clip/{id}");
            var root = data.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : data;
            var raw = root.TryGetProperty("clip", out var c) && c.ValueKind == JsonValueKind.Object ? c : root;
            return Normalize(raw);
        }
        catch { return null; }
    }

    public async Task<JsonElement> AlignedLyricsAsync(string clipId)
    {
        var data = await Request($"/api/gen/{clipId}/aligned_lyrics/v3");
        return data;
    }

    /** Repli : paroles de la page publique suno.com/song/{id} (jamais d'horodatage). */
    public async Task<string?> PublicLyricsAsync(string clipId, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://suno.com/song/{clipId}");
            req.Headers.Add("User-Agent", Ua);
            req.Headers.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength > 2L * 1024 * 1024) return null;
            var html = await resp.Content.ReadAsStringAsync(ct);
            if (html.Length > 2 * 1024 * 1024) return null;
            return PublicLyrics.Extract(html);
        }
        catch { return null; }
    }

    public async Task<JsonElement> MangoRightsAsync(string clipId)
    {
        var body = $"{{\"content_params\":{{\"content_id\":\"{clipId}\",\"content_type\":\"clip\"}}}}";
        var data = await Request("/api/mango/rights", body);
        return data.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d : data;
    }

    public async Task<byte[]> GetBytesAsync(string url)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("User-Agent", Ua);
        req.Headers.Referrer = new Uri("https://suno.com/");
        using var resp = await Http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) throw new SunoException($"HTTP {(int)resp.StatusCode} sur le média");
        return await resp.Content.ReadAsByteArrayAsync();
    }

    // ---- helpers de normalisation (miroir de normalize() côté Android) ----

    private static string Str(JsonElement o, string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.ToString(),
            _ => ""
        } : "";

    private static string IfEmpty(string s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;

    public static double ExtractDuration(JsonElement raw)
    {
        double? Parse(JsonElement v) => v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetDouble(out var d) && d > 0 ? d : null,
            JsonValueKind.String => ParseString(v.GetString() ?? ""),
            _ => null
        };
        static double? ParseString(string s)
        {
            s = s.Trim();
            if (s.Contains(':'))
            {
                var p = s.Split(':').Select(x => int.TryParse(x, out var i) ? i : -1).ToArray();
                return p.Length switch
                {
                    2 when p[0] >= 0 && p[1] >= 0 => p[0] * 60 + p[1],
                    3 when p.All(x => x >= 0) => p[0] * 3600 + p[1] * 60 + p[2],
                    _ => null
                };
            }
            return double.TryParse(s, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d) && d > 0 ? d : null;
        }
        foreach (var k in new[] { "duration", "duration_s", "audio_duration" })
            if (raw.TryGetProperty(k, out var v) && Parse(v) is { } d1) return d1;
        foreach (var k in new[] { "entity", "metadata", "clip", "data" })
            if (raw.TryGetProperty(k, out var inner) && inner.ValueKind == JsonValueKind.Object)
                foreach (var kk in new[] { "duration", "duration_s", "audio_duration" })
                    if (inner.TryGetProperty(kk, out var v2) && Parse(v2) is { } d2) return d2;
        if (raw.TryGetProperty("media_urls", out var mu) && mu.ValueKind == JsonValueKind.Array)
            foreach (var o in mu.EnumerateArray())
                if (o.ValueKind == JsonValueKind.Object && o.TryGetProperty("duration", out var v3) && Parse(v3) is { } d3) return d3;
        return 0;
    }

    public static Clip? Normalize(JsonElement raw)
    {
        var id = Str(raw, "id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        var tags = "";
        if (raw.TryGetProperty("tags", out var t))
            tags = t.ValueKind switch
            {
                JsonValueKind.Array => string.Join(", ", t.EnumerateArray().Select(x => x.ValueKind switch
                {
                    JsonValueKind.String => x.GetString(),
                    JsonValueKind.Object => Str(x, "value").IfEmpty(Str(x, "name")),
                    _ => null
                }).Where(x => !string.IsNullOrWhiteSpace(x))),
                JsonValueKind.String => t.GetString() ?? "",
                _ => ""
            };
        var lyrics = Str(raw, "lyrics");
        if (raw.TryGetProperty("lyrics", out var lo) && lo.ValueKind == JsonValueKind.Object)
            lyrics = Str(lo, "lyrics");
        raw.TryGetProperty("metadata", out var metadata);
        lyrics = lyrics.IfEmpty(Str(metadata, "lyrics"));
        var timed = LyricTiming.FromMetadata(raw);
        if (timed.Length == 0) timed = LyricTiming.FromMetadata(metadata);
        if (timed.Length == 0 && lo.ValueKind == JsonValueKind.Object) timed = LyricTiming.FromMetadata(lo);
        var createdAt = Str(raw, "created_at");
        return new Clip(
            id,
            Str(raw, "title").IfEmpty("Suno Track"),
            Str(raw, "display_name").IfEmpty(Str(raw, "author").IfEmpty("Suno AI")),
            tags,
            Str(raw, "major_model_version").IfEmpty(Str(raw, "model_version")),
            ExtractDuration(raw),
            createdAt,
            Str(raw, "prompt").IfEmpty(Str(raw, "gpt_description_prompt")),
            lyrics,
            Str(raw, "image_large_url").IfEmpty(Str(raw, "image_url")),
            raw.TryGetProperty("project", out var proj) && proj.ValueKind == JsonValueKind.Object ? Str(proj, "id") : Str(raw, "project_id"))
        {
            SynchronizedLyrics = timed,
        };
    }
}
