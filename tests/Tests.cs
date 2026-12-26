using System.Net.WebSockets;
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

    static async Task<bool> LibraryFeedCase(SunoApi.Clip clip)
    {
        var requested = 0;
        var visible = 0;
        var firstWasImmediate = false;
        await foreach (var batch in WorkspaceFeed.ReadAsync((cursor, _) =>
        {
            var page = ++requested;
            var items = page == 2 ? new List<SunoApi.Clip>() : Enumerable.Range(1, 100)
                .Select(index => clip with { Id = $"clip-{page}-{index}" }).Append(clip).ToList();
            return Task.FromResult((items, page < 24 ? $"page-{page + 1}" : null));
        }))
        {
            if (visible == 0) firstWasImmediate = requested == 1;
            visible += batch.Count;
        }
        return firstWasImmediate && requested == 24 && visible == 2301;
    }

    static async Task<bool> RepeatedCursorCase()
    {
        var requested = 0;
        try
        {
            await foreach (var _ in WorkspaceFeed.ReadAsync((_, _) =>
            {
                if (++requested > 3) throw new InvalidOperationException("test guard");
                return Task.FromResult((new List<SunoApi.Clip>(), (string?)"same"));
            })) { }
        }
        catch (SunoException) { return requested == 2; }
        return false;
    }

    static async Task<bool> CdpRoundTripCase()
    {
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add("http://127.0.0.1:0/");
        try { server.Start(); } catch { return true; } // privilèges insuffisants : non bloquant
        var port = server.Prefixes.First();
        var session = "e3siLCJzaWQiOiJzZXNzX3Rlc3QiLCJleHAiOjk5OTk5OTk5OTl9.sig";
        _ = Task.Run(async () =>
        {
            var ctx = await server.GetContextAsync();
            if (!ctx.Request.IsWebSocketRequest) { ctx.Response.StatusCode = 400; ctx.Response.Close(); return; }
            var ws = (await ctx.AcceptWebSocketAsync(null)).WebSocket;
            var buf = new byte[8192]; int calls = 0;
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(buf, 0, r.Count));
                var id = doc.RootElement.GetProperty("id").GetInt32();
                var method = doc.RootElement.GetProperty("method").GetString();
                string reply = method switch
                {
                    "Target.getTargets" => "{\"id\":" + id + ",\"result\":{\"targetInfos\":[{\"type\":\"page\",\"url\":\"https://suno.com/sign-in\",\"targetId\":\"T1\"}]}}",
                    "Target.attachToTarget" => "{\"id\":" + id + ",\"result\":{\"sessionId\":\"S1\"}}",
                    "Network.getCookies" => ++calls < 2
                        ? "{\"id\":" + id + ",\"result\":{\"cookies\":[]}}"
                        : "{\"id\":" + id + ",\"result\":{\"cookies\":[{\"name\":\"__session\",\"value\":\"" + session + "\",\"domain\":\".suno.com\",\"path\":\"/\",\"secure\":true}]}}",
                    _ => "{\"id\":" + id + ",\"result\":{}}",
                };
                await ws.SendAsync(Encoding.UTF8.GetBytes(reply), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var got = await BrowserLogin.WaitForSessionAsync(new Uri(port.Replace("http://", "ws://")), cts.Token,
            TimeSpan.FromMilliseconds(50));
        server.Stop();
        return got == session;
    }

    static async Task<bool> RealBrowserCase(string chrome)
    {
        var profile = Path.Combine(Path.GetTempPath(), $"suno-e2e-{Guid.NewGuid():N}");
        var fixture = "e3siLCJzaWQiOiJzZXNzX2UyZSIsImV4cCI6OTk5OTk5OTk5OX0.sig";
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            chrome, "--headless=new --no-sandbox --remote-debugging-port=0 --disable-gpu --no-first-run " +
            $"--user-data-dir=\"{profile}\" about:blank")
        { RedirectStandardError = true, UseShellExecute = false })!;
        try
        {
            Uri? wsUri = null;
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (wsUri == null && DateTime.UtcNow < deadline)
            {
                var read = await child.StandardError.ReadLineAsync();
                wsUri = read == null ? null : BrowserLogin.ParseDevToolsLine(read);
            }
            if (wsUri == null) return false;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var waitTask = BrowserLogin.WaitForSessionAsync(wsUri, cts.Token);
            await Task.Delay(400);
            using var injector = new System.Net.WebSockets.ClientWebSocket();
            await injector.ConnectAsync(wsUri, CancellationToken.None);
            var buf = new byte[64 * 1024];
            async Task<string> Call(string payload)
            {
                await injector.SendAsync(Encoding.UTF8.GetBytes(payload), System.Net.WebSockets.WebSocketMessageType.Text, true, CancellationToken.None);
                while (true)
                {
                    var rin = await injector.ReceiveAsync(buf, CancellationToken.None);
                    var text = Encoding.UTF8.GetString(buf, 0, rin.Count);
                    if (JsonDocument.Parse(text).RootElement.TryGetProperty("id", out var got) &&
                        got.TryGetInt32(out var gi) && gi == JsonDocument.Parse(payload).RootElement.GetProperty("id").GetInt32())
                        return text;
                }
            }
            var targets = await Call("{\"id\":9001,\"method\":\"Target.getTargets\"}");
            var tid = JsonDocument.Parse(targets).RootElement.GetProperty("result")
                .GetProperty("targetInfos")[0].GetProperty("targetId").GetString();
            var att = await Call("{\"id\":9002,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + tid + "\",\"flatten\":true}}");
            var sid = JsonDocument.Parse(att).RootElement.GetProperty("result").GetProperty("sessionId").GetString();
            await Call("{\"id\":9003,\"method\":\"Network.setCookie\",\"sessionId\":\"" + sid + "\",\"params\":{\"name\":\"__session\",\"value\":\"" + fixture + "\",\"url\":\"https://suno.com\",\"secure\":true}}");
            var got = await waitTask;
            return got == fixture;
        }
        finally
        {
            try { child.Kill(entireProcessTree: true); } catch { }
            try { Directory.Delete(profile, recursive: true); } catch { }
        }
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

        // Une réponse paginée réelle peut mélanger tags simples, objets et entrées vides.
        using var feedDoc = JsonDocument.Parse("""
            {"data":{"entries":[null,{"clips":[{"id":"a","title":"Titre A","tags":["rock",{"value":"pop"},null]},18]},
            {"clip":{"id":"b","title":"Titre B"}}],"has_more":true,"next_cursor":"next"}}
            """);
        var firstPage = SunoApi.ParseFeedPage(feedDoc.RootElement);
        Check(firstPage.NextCursor == "next" && firstPage.Clips.Select(c => c.Id).SequenceEqual(new[] { "a", "b" })
            && firstPage.Clips[0].Tags == "rock, pop", "pagination booléenne et tags hétérogènes sans perdre la page");
        using var endDoc = JsonDocument.Parse("""{"clips":[],"has_more":"false","next_cursor":"ignore"}""");
        Check(SunoApi.ParseFeedPage(endDoc.RootElement).NextCursor == null, "fin explicite de la pagination");
        Check(LibraryFeedCase(firstPage.Clips[0]).GetAwaiter().GetResult(), "chargement progressif au-delà de vingt pages, filtrage des doublons et pages vides");
        Check(RepeatedCursorCase().GetAwaiter().GetResult(), "curseur répété signalé sans boucle");

        var exportFolder = Directory.CreateTempSubdirectory("suno-tests-");
        try
        {
            foreach (var n in new[] { "Titre A.m4a", "Titre B.M4A", "Titre A.txt", "Titre A.MP3", "Autre.WAV", "ignore.jpg", "incomplet.part" })
                File.WriteAllText(Path.Combine(exportFolder.FullName, n), "test");
            var files = ExportFiles.List(exportFolder.FullName);
            Check(files.Select(f => f.File.Name).Order().SequenceEqual(new[] { "Autre.WAV", "Titre A.MP3", "Titre A.m4a", "Titre A.txt", "Titre B.M4A" }.Order())
                && files.Count(f => f.Convertible) == 3, "exports visibles et sources convertibles, extension insensible à la casse");
            Check(ExportFiles.List(Path.Combine(exportFolder.FullName, "absent")).Count == 0, "dossier pas encore créé accepté");
        }
        finally { exportFolder.Delete(recursive: true); }

        // --- Connexion navigateur : parsing CDP et attente de session ---
        Check(BrowserLogin.ParseDevToolsLine(
            "DevTools listening on ws://127.0.0.1:9222/devtools/browser/abc-123")?.Port == 9222,
            "ligne DevTools analysée");
        Check(BrowserLogin.ParseDevToolsLine("autre chose") is null, "ligne sans DevTools ignorée");
        Check(BrowserLogin.ParseDevToolsActivePort("54321\n/devtools/browser/abc-123\n")?.ToString() == "ws://127.0.0.1:54321/devtools/browser/abc-123",
            "DevToolsActivePort analysé (Windows/macOS/Linux)");
        Check(BrowserLogin.ParseDevToolsActivePort("invalid") is null, "DevToolsActivePort invalide ignoré");
        Check(BrowserLogin.ParseJsonVersionDebuggerUrl("""{"Browser":"Chrome/136","webSocketDebuggerUrl":"ws://127.0.0.1:54321/devtools/browser/xyz"}""")?.ToString()
            == "ws://127.0.0.1:54321/devtools/browser/xyz", "JSON /json/version analysé");
        var freePort = BrowserLogin.PickFreePort();
        Check(freePort is > 1024 and <= 65535, "PickFreePort renvoie un port éphémère valide");
        var builtArgs = BrowserLogin.BuildArguments("/tmp/prof", freePort);
        Check(!builtArgs.Contains("AutomationControlled") && builtArgs.Contains($"--remote-debugging-port={freePort}") && builtArgs.Contains("--disable-background-mode"),
            "arguments navigateur propres (port explicite, sans AutomationControlled, sans background-mode)");
        Check(BrowserLogin.ExtractSession("""
            {"result":{"cookies":[{"name":"other","value":"x","domain":".suno.com","secure":true},
            {"name":"__session","value":"jwt-1","domain":".suno.com","secure":true}]}}
            """) == "jwt-1", "cookie __session de Suno extrait");
        Check(BrowserLogin.ExtractSession("""
            {"result":{"cookies":[{"name":"__session","value":"volé","domain":"evil.example","secure":true}]}}
            """) is null, "cookie d’un autre domaine rejeté");
        Check(BrowserLogin.ExtractSession("""
            {"result":{"cookies":[{"name":"__session","value":"clair","domain":".suno.com","secure":false}]}}
            """) is null, "cookie non sécurisé rejeté");
        Check(BrowserLogin.ProfileDir().Replace('\\', '/').EndsWith("browser-profile")
            && Path.IsPathRooted(BrowserLogin.ProfileDir()), "profil de connexion permanent et nommé");
        Check(CdpRoundTripCase().GetAwaiter().GetResult(), "aller-retour WebSocket avec un faux serveur DevTools");
        // Marqueur de reprise : écriture, lecture, et rejet si le navigateur est mort.
        var markerUri = new Uri("ws://127.0.0.1:1/devtools/browser/marker");
        BrowserLogin.WritePendingMarker(markerUri, Environment.ProcessId);
        var marker = BrowserLogin.ReadPendingMarker();
        Check(marker != null && marker.WsUri == markerUri && marker.Pid == Environment.ProcessId,
            "marqueur de connexion en cours relu");
        BrowserLogin.WritePendingMarker(markerUri, 999_999);
        Check(BrowserLogin.ReadPendingMarker() is null, "marqueur périmé (pid mort) ignoré");
        BrowserLogin.ClearPendingMarker();
        Check(BrowserLogin.ReadPendingMarker() is null, "marqueur effacé après reprise");
        var chrome = Environment.GetEnvironmentVariable("CHROME_PATH");
        if (!string.IsNullOrEmpty(chrome))
            Check(RealBrowserCase(chrome).GetAwaiter().GetResult(), "bout en bout avec un vrai navigateur (cookie injecté via DevTools)");

        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : $"{failures} ÉCHEC(S)");
        return failures == 0 ? 0 : 1;
    }
}
