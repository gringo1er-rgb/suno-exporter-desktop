using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace SunoExporter;

/**
 * Connexion « tout-en-un » : l'app lance un vrai navigateur (Chrome/Edge/Chromium)
 * dans un profil temporaire isolé, l'utilisateur se connecte à Suno comme
 * d'habitude (Google, 2FA, passkeys fonctionnent), puis l'app récupère la
 * session via le protocole de débogage local et ferme la fenêtre.
 * Aucun cookie des profils personnels du navigateur n'est lu.
 */
public static class BrowserLogin
{
    public const string SignInUrl = "https://suno.com/sign-in";

    private static readonly string[] Candidates = BuildCandidates();

    private static string[] BuildCandidates()
    {
        if (OperatingSystem.IsWindows())
            return new[]
            {
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    @"Google\Chrome\Application\chrome.exe"),
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            };
        if (OperatingSystem.IsMacOS())
            return new[]
            {
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
                "/Applications/Chromium.app/Contents/MacOS/Chromium",
            };
        return new[]
        {
            "/usr/bin/google-chrome", "/usr/bin/google-chrome-stable",
            "/usr/bin/chromium", "/usr/bin/chromium-browser", "/usr/bin/microsoft-edge",
        };
    }

    public static string? FindBrowser() => Candidates.FirstOrDefault(File.Exists);

    public static string BuildArguments(string profileDir) =>
        $"--remote-debugging-port=0 --user-data-dir=\"{profileDir}\" --no-first-run " +
        "--no-default-browser-check --disable-features=DialMediaRouteProvider " +
        SignInUrl;

    /** Lit <profileDir>/DevToolsActivePort (port en ligne 1, chemin WebSocket en ligne 2). */
    public static Uri? ParseDevToolsActivePort(string content)
    {
        var lines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return null;
        if (!int.TryParse(lines[0].Trim(), out var port) || port <= 0 || port > 65535) return null;
        var path = lines[1].Trim();
        if (!path.StartsWith('/')) return null;
        return Uri.TryCreate($"ws://127.0.0.1:{port}{path}", UriKind.Absolute, out var uri) ? uri : null;
    }

    /** « DevTools listening on ws://127.0.0.1:PORT/devtools/browser/ID » → URI. */
    public static Uri? ParseDevToolsLine(string line)
    {
        var idx = line.IndexOf("DevTools listening on ws://", StringComparison.Ordinal);
        if (idx < 0) return null;
        var rest = line[(idx + "DevTools listening on ".Length)..].Trim();
        return Uri.TryCreate(rest, UriKind.Absolute, out var uri) ? uri : null;
    }

    /** Filtre la réponse Storage.getCookies : seul le cookie __session de Suno compte. */
    public static string? ExtractSession(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("result", out var result) ||
            !result.TryGetProperty("cookies", out var cookies)) return null;
        foreach (var c in cookies.EnumerateArray())
        {
            var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
            var domain = c.TryGetProperty("domain", out var d) ? d.GetString() ?? "" : "";
            var value = c.TryGetProperty("value", out var v) ? v.GetString() : null;
            var secure = c.TryGetProperty("secure", out var s) && s.GetBoolean();
            if (name == "__session" && !string.IsNullOrEmpty(value) && secure &&
                (domain is "suno.com" or ".suno.com"))
                return value;
        }
        return null;
    }

    /** Se branche sur le navigateur déjà lancé et attend la session Suno. */
    public static async Task<string?> WaitForSessionAsync(Uri wsUri, CancellationToken ct,
        TimeSpan? poll = null)
    {
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(wsUri, ct);
        var buffer = new byte[256 * 1024];
        var nextId = 0;

        async Task<string?> Rpc(string method, string? extraParams = null, string? sessionId = null)
        {
            var id = ++nextId;
            var payload = "{\"id\":" + id + ",\"method\":\"" + method + "\""
                + (sessionId is null ? "" : ",\"sessionId\":\"" + sessionId + "\"")
                + (extraParams is null ? "" : ",\"params\":" + extraParams) + "}";
            await ws.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, ct);
            while (true)
            {
                var sb = new StringBuilder();
                WebSocketReceiveResult r;
                do
                {
                    r = await ws.ReceiveAsync(buffer, ct);
                    if (r.MessageType == WebSocketMessageType.Close) return null;
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, r.Count));
                } while (!r.EndOfMessage);
                using var doc = JsonDocument.Parse(sb.ToString());
                if (doc.RootElement.TryGetProperty("id", out var got) &&
                    got.TryGetInt32(out var gi) && gi == id) return sb.ToString();
            }
        }

        string? sessionId = null;
        while (!ct.IsCancellationRequested)
        {
            if (sessionId == null)
            {
                var targets = await Rpc("Target.getTargets");
                string? pageId = null;
                if (targets != null)
                {
                    using var doc = JsonDocument.Parse(targets);
                    if (doc.RootElement.TryGetProperty("result", out var res) &&
                        res.TryGetProperty("targetInfos", out var infos))
                    {
                        foreach (var t in infos.EnumerateArray())
                        {
                            if (Str2(t, "type") != "page") continue;
                            var url = Str2(t, "url");
                            if (url.Contains("suno.com")) { pageId = Str2(t, "targetId"); break; }
                            pageId ??= Str2(t, "targetId");
                        }
                    }
                }
                if (pageId != null)
                {
                    var att = await Rpc("Target.attachToTarget",
                        "{\"targetId\":\"" + pageId + "\",\"flatten\":true}");
                    if (att != null)
                    {
                        using var doc = JsonDocument.Parse(att);
                        if (doc.RootElement.TryGetProperty("result", out var res) &&
                            res.TryGetProperty("sessionId", out var sid)) sessionId = sid.GetString();
                    }
                }
            }
            if (sessionId != null)
            {
                var reply = await Rpc("Network.getCookies", "{\"urls\":[\"https://suno.com\"]}", sessionId);
                if (reply != null)
                {
                    var session = ExtractSession(reply);
                    if (session != null) return session;
                }
            }
            await Task.Delay(poll ?? TimeSpan.FromMilliseconds(300), ct);
        }
        return null;
    }

    private static string Str2(JsonElement o, string key) =>
        o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /** Marqueur de connexion en cours : survit à l'app pour reprendre au relancement. */
    public record PendingLogin(Uri WsUri, int Pid);
    private static string PendingMarker => Path.Combine(
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunoExporter")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "suno-exporter"),
        "pending-login.json");

    public static void WritePendingMarker(Uri wsUri, int pid)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PendingMarker)!);
            File.WriteAllText(PendingMarker, JsonSerializer.Serialize(
                new { ws = wsUri.ToString(), pid }));
        }
        catch { }
    }

    public static PendingLogin? ReadPendingMarker()
    {
        try
        {
            if (!File.Exists(PendingMarker)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(PendingMarker));
            var ws = doc.RootElement.GetProperty("ws").GetString();
            var pid = doc.RootElement.GetProperty("pid").GetInt32();
            if (ws == null || !Uri.TryCreate(ws, UriKind.Absolute, out var uri)) return null;
            try { Process.GetProcessById(pid); } catch { ClearPendingMarker(); return null; }
            return new PendingLogin(uri, pid);
        }
        catch { return null; }
    }

    public static void ClearPendingMarker()
    {
        try { File.Delete(PendingMarker); } catch { }
    }

    /** Ferme les fenêtres de connexion orphelines (tentatives avortées, app fermée brutalement). */
    public static void CleanOrphanLoginWindows(int keepPid)
    {
        if (OperatingSystem.IsWindows()) return; // ps non garanti ; orphelins rares sous Windows
        try
        {
            using var ps = Process.Start(new ProcessStartInfo("/bin/ps", "-ax -o pid=,command=")
            { RedirectStandardOutput = true, UseShellExecute = false });
            string? line;
            while ((line = ps!.StandardOutput.ReadLine()) != null)
            {
                if (!line.Contains("browser-profile") || !line.Contains("user-data-dir")) continue;
                var pidText = line.TrimStart().Split(' ', 2)[0];
                if (!int.TryParse(pidText, out var pid) || pid == keepPid || pid == Environment.ProcessId) continue;
                try { Process.GetProcessById(pid).Kill(entireProcessTree: true); } catch { }
            }
            ps.WaitForExit(5000);
        }
        catch { }
    }

    /**
     * Ferme proprement le navigateur via son protocole de pilotage : c'est
     * Chrome qui se termine lui-même, sans que macOS y voie une « modification
     * d'une autre app » (protection Gestion des apps qui bloquait le Kill).
     */
    public static async Task CloseBrowserAsync(Uri wsUri)
    {
        try
        {
            using var ws = new ClientWebSocket();
            using var t = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await ws.ConnectAsync(wsUri, t.Token);
            await ws.SendAsync(Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"Browser.close\"}"),
                WebSocketMessageType.Text, true, t.Token);
            // Le navigateur coupe la connexion en se fermant ; rien à attendre.
            for (int i = 0; i < 20 && ws.State == WebSocketState.Open; i++)
                await Task.Delay(100, CancellationToken.None);
        }
        catch { }
    }

    /** Profil navigateur permanent de l'app : la connexion Google y survit
     *  entre les sessions, seule la première connexion est longue. */
    public static string ProfileDir()
    {
        var root = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunoExporter")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "suno-exporter");
        return Path.Combine(root, "browser-profile");
    }

    /** Parcours complet : lance le navigateur, attend la connexion, la récupère, referme tout. */
    public static async Task<string?> GetSessionAsync(CancellationToken ct)
    {
        var browser = FindBrowser() ?? throw new SunoException(
            "Aucun navigateur pris en charge (Chrome, Edge ou Chromium) n’est installé.");
        // Ferme toute fenêtre de connexion résiduelle sur ce profil : une seconde
        // instance ne ferait que se fondre à la première sans exposer de port.
        CleanOrphanLoginWindows(-1);
        var profile = ProfileDir();
        Directory.CreateDirectory(profile);
        var activePortFile = Path.Combine(profile, "DevToolsActivePort");
        // Ferme aussi une éventuelle instance orpheline sous Windows via son DevToolsActivePort.
        if (File.Exists(activePortFile))
        {
            try
            {
                var stale = ParseDevToolsActivePort(File.ReadAllText(activePortFile));
                if (stale != null) await CloseBrowserAsync(stale);
            }
            catch { }
            try { File.Delete(activePortFile); } catch { }
        }
        Process? child = null;
        Uri? wsUri = null;
        try
        {
            child = Process.Start(new ProcessStartInfo(browser, BuildArguments(profile))
            { RedirectStandardError = true, UseShellExecute = false });
            if (child == null) throw new SunoException("Le navigateur n’a pas pu démarrer.");
            var stderrTask = Task.Run(async () =>
            {
                try
                {
                    string? line;
                    while ((line = await child.StandardError.ReadLineAsync(CancellationToken.None)) != null)
                    {
                        var parsed = ParseDevToolsLine(line);
                        if (parsed != null) { wsUri = parsed; return; }
                    }
                }
                catch { }
            }, CancellationToken.None);
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                while (wsUri == null && !timeout.IsCancellationRequested)
                {
                    if (File.Exists(activePortFile))
                    {
                        try
                        {
                            var fromFile = ParseDevToolsActivePort(File.ReadAllText(activePortFile));
                            if (fromFile != null) { wsUri = fromFile; break; }
                        }
                        catch { }
                    }
                    if (child.HasExited && stderrTask.IsCompleted) break;
                    await Task.Delay(100, CancellationToken.None);
                }
            }
            if (wsUri == null) throw new SunoException("Le navigateur n’a pas répondu à la demande de connexion.");
            WritePendingMarker(wsUri, child.Id);
            // Deux tentatives : si le premier flux WebSocket meurt (onglet fermé puis rouvert,
            // micro-coupure), une reconnexion peut encore capter la session avant la fin.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var session = await WaitForSessionAsync(wsUri, ct);
                if (session != null) return session;
                if (ct.IsCancellationRequested || child.HasExited) break;
            }
            return null;
        }
        finally
        {
            ClearPendingMarker();
            if (child != null)
            {
                if (wsUri != null) await CloseBrowserAsync(wsUri);
                try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
                child.Dispose();
            }
            // Le profil est conservé volontairement (mémoire de connexion Google).
        }
    }
}
