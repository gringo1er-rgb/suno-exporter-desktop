using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SunoExporter;

// Miroir privé de l'implémentation pour fabriquer un vecteur de test.
static class TestHelper
{
    public static byte[] CtrCrypt(byte[] data, byte[] key, byte[] counter)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var block = (byte[])counter.Clone();
        var output = new byte[data.Length];
        for (int i = 0; i < data.Length; i += 16)
        {
            var ks = aes.EncryptEcb(block, PaddingMode.None);
            var n = Math.Min(16, data.Length - i);
            for (int j = 0; j < n; j++) output[i + j] = (byte)(data[i + j] ^ ks[j]);
            for (int b = 15; b >= 0; b--) { if (++block[b] != 0) break; }
        }
        return output;
    }

    public static string Wrap(byte[] plain, byte[] userKey, byte[] aad)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ct = new byte[plain.Length];
        var tag = new byte[16];
        using (var gcm = new AesGcm(userKey, 16)) gcm.Encrypt(nonce, plain, ct, tag, aad);
        var all = new byte[12 + ct.Length + 16];
        nonce.CopyTo(all, 0); ct.CopyTo(all, 12); tag.CopyTo(all, 12 + ct.Length);
        return Convert.ToBase64String(all);
    }
}

class Tests
{
    static int failures = 0;
    static void Check(bool ok, string name)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
        if (!ok) failures++;
    }

    static int Main()
    {
        // --- Mango : enveloppe GCM (KEK=SHA256(jwt), AAD=clip) + média CTR ---
        var clipId = "1c911090-b361-4f40-a2c2-2c0477a9da0e";
        var jwt = "fake.jwt.token";
        var userKey = SHA256.HashData(Encoding.UTF8.GetBytes(jwt));
        var contentKey = RandomNumberGenerator.GetBytes(16);
        var contentIv = RandomNumberGenerator.GetBytes(16);
        var aadBytes = Encoding.UTF8.GetBytes(clipId);
        var rights = JsonDocument.Parse($$"""
            {"key":"{{TestHelper.Wrap(contentKey, userKey, aadBytes)}}",
             "iv":"{{TestHelper.Wrap(contentIv, userKey, aadBytes)}}"}
            """).RootElement;
        var plainMedia = Encoding.UTF8.GetBytes("00000020ftypM4A 1234567890");
        var payload = new byte[plainMedia.Length + 33];
        for (int i = 0; i < plainMedia.Length; i++) payload[i] = plainMedia[i];
        // on chiffre exactement plainMedia avec CTR 128 bits
        var enc = TestHelper.CtrCrypt(plainMedia, contentKey, contentIv);
        var decrypted = MangoCrypto.DecryptMedia(rights, clipId, enc, jwt);
        Check(decrypted.SequenceEqual(plainMedia), "Mango roundtrip jwt-KEK");

        // variante glt (KEK = SHA256(glt))
        var glt = "glt-secret";
        var gltKey = SHA256.HashData(Encoding.UTF8.GetBytes(glt));
        var rights2 = JsonDocument.Parse($$"""
            {"glt":"{{glt}}","key":"{{TestHelper.Wrap(contentKey, gltKey, aadBytes)}}",
             "iv":"{{TestHelper.Wrap(contentIv, gltKey, aadBytes)}}"}
            """).RootElement;
        var dec2 = MangoCrypto.DecryptMedia(rights2, clipId, enc, null);
        Check(dec2.SequenceEqual(plainMedia), "Mango roundtrip glt-KEK");

        // média déjà en clair (ftyp) : passe tel quel
        var dec3 = MangoCrypto.DecryptMedia(rights, clipId, plainMedia, jwt);
        Check(dec3.SequenceEqual(plainMedia), "flux direct non chiffré");

        // --- Sidecar aller-retour ---
        var meta = new SidecarMeta
        {
            Title = "Jingle Bells", Artist = "El Gringo", Tags = "jazz, swing",
            Duration = 185.5, CreatedAt = "2026-12-15T00:00:00Z", ClipId = clipId,
            ImageUrl = "https://cdn.example/img.jpeg", Lyrics = "line1\nline2",
        };
        var back = SidecarMeta.Parse(SidecarMeta.Build(meta));
        Check(back.Title == "Jingle Bells" && Math.Abs(back.Duration - 185.5) < 0.01
              && back.Lyrics == "line1\nline2" && back.ClipId == clipId
              && back.ImageUrl == "https://cdn.example/img.jpeg", "sidecar roundtrip");

        // --- ID3 : structure + frames ---
        var tag = Id3.Build(back, new byte[] { 1, 2, 3 }, "image/jpeg");
        Check(Encoding.ASCII.GetString(tag, 0, 3) == "ID3" && tag[3] == 3, "ID3 header v2.3");
        var tagText = Encoding.ASCII.GetString(tag);
        Check(tagText.Contains("TIT2") && tagText.Contains("TPE1") && tagText.Contains("USLT")
              && tagText.Contains("APIC"), "ID3 frames présentes");

        // --- extractDuration multi-formes ---
        Check(Math.Abs(SunoApi.ExtractDuration(JsonDocument.Parse("""{"duration":"3:05"}""").RootElement) - 185) < 0.01,
            "durée chaîne m:ss");
        Check(Math.Abs(SunoApi.ExtractDuration(JsonDocument.Parse("""{"entity":{"duration_s":200}}""").RootElement) - 200) < 0.01,
            "durée imbriquée entity.duration_s");
        Check(SunoApi.ExtractDuration(JsonDocument.Parse("{}").RootElement) == 0, "durée absente = 0");

        // --- noms de fichiers ---
        Check(Jobs.FileNameFor(back, "title_artist") == "Jingle Bells - El Gringo"
              && Jobs.FileNameFor(back, "title") == "Jingle Bells"
              && Jobs.FileNameFor(back, "artist_title") == "El Gringo - Jingle Bells", "patterns de nom");

        // Import manuel : bords du texte copié, mauvais format et expiration.
        var now = 1_800_000_000L;
        static string Jwt(long exp) => "e30." + Convert.ToBase64String(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { sid = "sess_test", exp }))).TrimEnd('=').Replace('+', '-').Replace('/', '_') + ".c2ln";
        var validSession = Jwt(now + 60);
        Check(ClerkAuth.ParseSessionInput("  __session=" + validSession + ";\n", now) == (validSession, null), "session copiée avec préfixe et point-virgule");
        Check(ClerkAuth.ParseSessionInput(validSession, now) == (validSession, null), "valeur seule acceptée");
        Check(ClerkAuth.ParseSessionInput("e30.e30.", now).Token is null, "session incomplète rejetée");
        Check(ClerkAuth.ParseSessionInput(Jwt(now), now).Error?.Contains("expiré") == true, "session expirée signalée");
        Check(ClerkAuth.ParseSessionInput("mot de passe", now).Token is null, "texte non JWT rejeté");

        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : $"{failures} ÉCHEC(S)");
        return failures == 0 ? 0 : 1;
    }
}
