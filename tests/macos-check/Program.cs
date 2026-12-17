using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using SunoExporter;

// Reproduit le parcours réel sur la machine : navigateur lancé avec les
// arguments de production, page suno.com authentique, session injectée
// après 6 s comme si l'utilisateur venait de se connecter.
var browser = BrowserLogin.FindBrowser();
if (browser == null) { Console.Error.WriteLine("PAS DE NAVIGATEUR TROUVÉ"); return 1; }
Console.WriteLine("navigateur : " + browser);
var profile = Path.Combine(Path.GetTempPath(), $"suno-check-{Guid.NewGuid():N}");
var fixture = "e3siLCJzaWQiOiJzZXNzX2NoZWNrIiwiZXhwIjo5OTk5OTk5OTk5fQ.sig";
using var child = Process.Start(new ProcessStartInfo(browser, BrowserLogin.BuildArguments(profile))
{ RedirectStandardError = true, UseShellExecute = false })!;
try
{
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var captureTask = Task.Run(async () =>
    {
        Uri? wsUri = null;
        var lines = child.StandardError;
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (wsUri == null && DateTime.UtcNow < deadline && !cts.IsCancellationRequested)
        {
            var line = await lines.ReadLineAsync(cts.Token);
            wsUri = line == null ? null : BrowserLogin.ParseDevToolsLine(line);
        }
        if (wsUri == null) throw new InvalidOperationException("pas de endpoint DevTools");
        Console.WriteLine("endpoint DevTools OK");
        var waitTask = BrowserLogin.WaitForSessionAsync(wsUri, cts.Token);
        await Task.Delay(6000, CancellationToken.None); // le temps que la page suno se charge
        // Injection : simule la fin de connexion Google → cookie __session posé.
        using var inj = new ClientWebSocket();
        await inj.ConnectAsync(wsUri, CancellationToken.None);
        var buf = new byte[64 * 1024];
        async Task<string> Call(string payload)
        {
            await inj.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, CancellationToken.None);
            var pid = JsonDocument.Parse(payload).RootElement.GetProperty("id").GetInt32();
            while (true)
            {
                var r = await inj.ReceiveAsync(buf, CancellationToken.None);
                var text = Encoding.UTF8.GetString(buf, 0, r.Count);
                using var d = JsonDocument.Parse(text);
                if (d.RootElement.TryGetProperty("id", out var id) && id.GetInt32() == pid) return text;
            }
        }
        var targets = await Call("{\"id\":1,\"method\":\"Target.getTargets\"}");
        string? tid = null;
        foreach (var t in JsonDocument.Parse(targets).RootElement.GetProperty("result").GetProperty("targetInfos").EnumerateArray())
            if (t.GetProperty("type").GetString() == "page") { tid = t.GetProperty("targetId").GetString(); break; }
        if (tid == null) throw new InvalidOperationException("aucune page");
        var att = await Call("{\"id\":2,\"method\":\"Target.attachToTarget\",\"params\":{\"targetId\":\"" + tid + "\",\"flatten\":true}}");
        var sid = JsonDocument.Parse(att).RootElement.GetProperty("result").GetProperty("sessionId").GetString();
        await Call("{\"id\":3,\"method\":\"Network.setCookie\",\"sessionId\":\"" + sid + "\",\"params\":{\"name\":\"__session\",\"value\":\"" + fixture + "\",\"url\":\"https://suno.com\",\"secure\":true}}");
        Console.WriteLine("cookie injecté (simulation de connexion réussie)");
        return await waitTask;
    });
    var got = await captureTask;
    var ok = got == fixture;
    Console.WriteLine(ok
        ? "PASS : session capturée et transmise à l'application (parcours production complet)."
        : $"ÉCHEC : capture = {(got == null ? "null" : "mauvaise valeur")}");
    return ok ? 0 : 1;
}
finally
{
    try { if (!child.HasExited) child.Kill(entireProcessTree: true); } catch { }
    try { Directory.Delete(profile, recursive: true); } catch { }
}
