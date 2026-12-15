using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SunoExporter;

public class SunoException(string message) : Exception(message);

/**
 * Déchiffrement « Mango DRM » (portage fidèle de MangoCrypto.kt) :
 * KEK = SHA-256(JWT d'accès) (ou de glt pour les anciennes variantes),
 * enveloppes key/iv en AES-GCM (AAD = identifiant de clip), média en AES-CTR.
 */
public static class MangoCrypto
{
    private static byte[] Sha256(string s) => SHA256.HashData(Encoding.UTF8.GetBytes(s));

    private static List<byte[]> DecodeVariants(string s)
    {
        var clean = s.Trim();
        var outp = new List<byte[]>(2);
        try { outp.Add(Convert.FromBase64String(clean)); } catch { }
        if (clean.Length % 2 == 0 && clean.All(Uri.IsHexDigit))
        {
            try
            {
                var b = new byte[clean.Length / 2];
                for (int i = 0; i < b.Length; i++) b[i] = Convert.ToByte(clean.Substring(2 * i, 2), 16);
                outp.Add(b);
            }
            catch { }
        }
        return outp;
    }

    private static byte[] UnpackEnvelope(byte[] raw, byte[] userKey, byte[] aad)
    {
        if (raw.Length is 16 or 32) return raw; // clé déjà en clair
        if (raw.Length < 28) throw new SunoException("enveloppe trop courte");
        var plain = new byte[raw.Length - 12 - 16];
        using var gcm = new AesGcm(userKey, 16);
        gcm.Decrypt(raw[..12], raw[12..^16], raw[^16..], plain, aad);
        return plain;
    }

    private static byte[] EcbEncryptBlock(Aes aes, byte[] block) => aes.EncryptEcb(block, PaddingMode.None);

    /** AES-CTR, compteur 128 bits complet. */
    private static byte[] CtrXor(byte[] data, byte[] key, byte[] counter)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var block = (byte[])counter.Clone();
        var output = new byte[data.Length];
        var keystream = new byte[16];
        for (int i = 0; i < data.Length; i += 16)
        {
            Array.Copy(EcbEncryptBlock(aes, block), keystream, 16);
            var n = Math.Min(16, data.Length - i);
            for (int j = 0; j < n; j++) output[i + j] = (byte)(data[i + j] ^ keystream[j]);
            for (int b = 15; b >= 0; b--) { if (++block[b] != 0) break; }
        }
        return output;
    }

    /** AES-CTR, seuls les 64 bits de poids faible incrémentent. */
    private static byte[] CtrXor64(byte[] data, byte[] key, byte[] counter)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var block = new byte[16];
        Array.Copy(counter, block, Math.Min(16, counter.Length));
        var output = new byte[data.Length];
        var keystream = new byte[16];
        for (int i = 0; i < data.Length; i += 16)
        {
            Array.Copy(EcbEncryptBlock(aes, block), keystream, 16);
            var n = Math.Min(16, data.Length - i);
            for (int j = 0; j < n; j++) output[i + j] = (byte)(data[i + j] ^ keystream[j]);
            for (int b = 15; b >= 8; b--) { if (++block[b] != 0) break; }
        }
        return output;
    }

    private static bool LooksLikeMedia(byte[] d)
    {
        var head = d.AsSpan(0, Math.Min(64, d.Length));
        if (head.IndexOf("ftyp"u8) >= 0) return true;
        return head.Length >= 4 && head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3;
    }

    public static byte[] DecryptMedia(JsonElement rights, string clipId, byte[] media, string? jwt)
    {
        if (LooksLikeMedia(media)) return media; // flux direct non chiffré
        string GetStr(params string[] names)
        {
            foreach (var n in names)
                if (rights.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                {
                    var s = v.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s;
                }
            rights.TryGetProperty("data", out var dataEl);
            if (dataEl.ValueKind == JsonValueKind.Object)
                foreach (var n in names)
                    if (dataEl.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                    {
                        var s = v.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s;
                    }
            return "";
        }

        var glt = GetStr("glt");
        var keyStr = GetStr("key");
        var ivStr = GetStr("iv");
        if (string.IsNullOrEmpty(keyStr) || string.IsNullOrEmpty(ivStr))
            throw new SunoException($"Payload rights sans key/iv (clip {clipId})");

        var userKeys = new List<byte[]>(2);
        if (!string.IsNullOrWhiteSpace(jwt)) userKeys.Add(Sha256(jwt));
        if (!string.IsNullOrWhiteSpace(glt)) userKeys.Add(Sha256(glt));
        if (userKeys.Count == 0)
            throw new SunoException($"Payload rights sans glt et token absent (clip {clipId})");

        var aads = new List<byte[]> { Encoding.UTF8.GetBytes(clipId) };
        var aadField = GetStr("aad");
        if (!string.IsNullOrEmpty(aadField) && aadField != clipId) aads.Add(Encoding.UTF8.GetBytes(aadField));

        var keyVariants = DecodeVariants(keyStr);
        var ivVariants = DecodeVariants(ivStr);

        foreach (var userKey in userKeys)
            foreach (var aad in aads)
                foreach (var keyRaw in keyVariants)
                    foreach (var ivRaw in ivVariants)
                    {
                        byte[] contentKey, contentIv;
                        try { contentKey = UnpackEnvelope(keyRaw, userKey, aad); } catch { continue; }
                        try { contentIv = UnpackEnvelope(ivRaw, userKey, aad); } catch { continue; }
                        var ck = contentKey.Length > 32 ? contentKey[..32] : contentKey;
                        if (ck.Length is not (16 or 24 or 32)) continue;
                        var counter = new byte[16];
                        Array.Copy(contentIv, counter, Math.Min(16, contentIv.Length));
                        foreach (var plain in new[] {
                            RunSafe(() => CtrXor(media, ck, counter)),
                            RunSafe(() => CtrXor64(media, ck, counter)) })
                        {
                            if (plain != null && LooksLikeMedia(plain)) return plain;
                        }
                    }
        throw new SunoException(
            $"Déchiffrement impossible après toutes variantes (clip {clipId}) — KEK essayées : " +
            $"{(jwt != null ? "jwt" : "")}{(glt.Length > 0 ? (jwt != null ? "+glt" : "glt") : "")} ; " +
            $"média {media.Length} octets. Les droits expirent vite : relancez l'export.");
    }

    private static byte[]? RunSafe(Func<byte[]> f) { try { return f(); } catch { return null; } }

    public static string MediaUrlFor(JsonElement rights, string clipId)
    {
        string? FindUrl(JsonElement r)
        {
            if (r.TryGetProperty("media_url", out var mu) && mu.GetString() is { } s && s.StartsWith("http")) return s;
            if (r.TryGetProperty("media_urls", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var o in arr.EnumerateArray())
                    if (o.TryGetProperty("url", out var u) && u.GetString() is { } us && us.StartsWith("http") &&
                        o.TryGetProperty("content_type", out var ct) && (ct.GetString() ?? "").Contains("m4a"))
                        return us;
            return null;
        }
        return FindUrl(rights)
            ?? (rights.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? FindUrl(d) : null)
            ?? $"https://d2lwuy8qc234o3.cloudfront.net/1/clip/{clipId}.m4a";
    }
}
