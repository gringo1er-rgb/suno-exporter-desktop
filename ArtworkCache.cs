using System.Collections.Concurrent;
using System.Net;
using Avalonia.Media.Imaging;

namespace SunoExporter;

/**
 * Cache léger en mémoire de pochettes décodées à petite taille (128px)
 * pour la liste virtualisée sans bloquer le thread UI ni saturer la RAM.
 */
internal static class ArtworkCache
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
    }) { Timeout = TimeSpan.FromSeconds(15) };

    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new();
    private static readonly SemaphoreSlim Gate = new(6);

    public static bool TryGet(string? url, out Bitmap? bitmap)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            bitmap = null;
            return false;
        }
        return Cache.TryGetValue(url, out bitmap);
    }

    public static Task<Bitmap?> LoadAsync(string? url, int decodeWidth = 128)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<Bitmap?>(null);

        var key = $"{decodeWidth}:{url}";
        if (Cache.TryGetValue(key, out var existing))
            return Task.FromResult(existing);

        return InFlight.GetOrAdd(key, _ => FetchAsync(url, key, decodeWidth));
    }

    private static async Task<Bitmap?> FetchAsync(string url, string key, int decodeWidth)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(SunoApi.Ua);
            req.Headers.Referrer = new Uri("https://suno.com/");
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                Cache[key] = null;
                return null;
            }
            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length < 128)
            {
                Cache[key] = null;
                return null;
            }
            using var ms = new MemoryStream(bytes);
            var bmp = Bitmap.DecodeToWidth(ms, decodeWidth);
            if (Cache.Count > 400) Cache.Clear();
            Cache[key] = bmp;
            return bmp;
        }
        catch
        {
            return null;
        }
        finally
        {
            InFlight.TryRemove(key, out _);
            Gate.Release();
        }
    }
}
