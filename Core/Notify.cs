using System.Diagnostics;

namespace SunoExporter;

/**
 * Alerte de fin de traitement : notification système (best effort) —
 * la fenêtre de l'app affiche aussi une boîte de dialogue.
 */
public static class Notify
{
    public static void Done(string title, string body)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var script = $"[reflection.assembly]::loadwithpartialname('System.Windows.Forms');" +
                    "$n=New-Object System.Windows.Forms.NotifyIcon;" +
                    "$n.Icon=[System.Drawing.SystemIcons]::Information;$n.Visible=$true;" +
                    $"$n.BalloonTipTitle='{title.Replace("'", "''")}';$n.BalloonTipText='{body.Replace("'", "''")}';" +
                    "$n.ShowBalloonTip(5000);Start-Sleep -Seconds 6;$n.Dispose()";
                Start("powershell", "-NoProfile -WindowStyle Hidden -Command \"" + script + "\"");
            }
            else if (OperatingSystem.IsMacOS())
            {
                var escBody = body.Replace("\\", "\\\\").Replace("\"", "\\\"");
                var escTitle = title.Replace("\\", "\\\\").Replace("\"", "\\\"");
                var psi = new ProcessStartInfo("osascript") { UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add($"display notification \"{escBody}\" with title \"{escTitle}\"");
                Process.Start(psi);
            }
            else
            {
                Start("notify-send", $"\"{title.Replace("\"", "\\\"")}\" \"{body.Replace("\"", "\\\"")}\"");
            }
        }
        catch { /* best effort */ }
    }

    private static void Start(string file, string args)
    {
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true });
    }
}

/**
 * Aperçu audio : lecture d'un fichier via le lecteur natif de chaque OS,
 * dans un processus tuable pour « stop », avec notification automatique de fin.
 */
public static class AudioPreview
{
    private static Process? _current;

    public static bool IsPlaying => _current is { HasExited: false };
    public static string CurrentId { get; private set; } = "";
    public static string CurrentTitle { get; private set; } = "";
    public static string CurrentSubtitle { get; private set; } = "";
    public static string CurrentImageUrl { get; private set; } = "";
    public static event Action? StateChanged;

    public static void Stop()
    {
        var prev = _current;
        _current = null;
        CurrentId = "";
        CurrentTitle = "";
        CurrentSubtitle = "";
        CurrentImageUrl = "";
        try { if (prev is { HasExited: false }) prev.Kill(entireProcessTree: true); } catch { }
        try { prev?.Dispose(); } catch { }
        StateChanged?.Invoke();
    }

    public static void Play(string audioPath, string id = "", string title = "", string subtitle = "", string imageUrl = "")
    {
        Stop();
        string exe, args;
        if (OperatingSystem.IsWindows())
        {
            exe = "powershell";
            args = $"-NoProfile -WindowStyle Hidden -Command \"(New-Object Media.SoundPlayer '{audioPath}').PlaySync()\"";
        }
        else if (OperatingSystem.IsMacOS())
        {
            exe = "afplay"; args = $"\"{audioPath}\"";
        }
        else
        {
            exe = File.Exists("/usr/bin/aplay") ? "/usr/bin/aplay" : "paplay";
            args = $"\"{audioPath}\"";
        }
        var proc = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            },
            EnableRaisingEvents = true,
        };
        proc.Exited += (_, _) =>
        {
            if (ReferenceEquals(_current, proc))
            {
                _current = null;
                CurrentId = "";
                CurrentTitle = "";
                CurrentSubtitle = "";
                CurrentImageUrl = "";
                StateChanged?.Invoke();
            }
            try { proc.Dispose(); } catch { }
        };
        CurrentId = id;
        CurrentTitle = title;
        CurrentSubtitle = subtitle;
        CurrentImageUrl = imageUrl;
        _current = proc;
        proc.Start();
        StateChanged?.Invoke();
    }
}
