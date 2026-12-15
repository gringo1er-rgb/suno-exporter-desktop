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
                // Notifie via PowerShell (NotifyIcon éphémère) sans fenêtre console.
                var script = $"[reflection.assembly]::loadwithpartialname('System.Windows.Forms');" +
                    "$n=New-Object System.Windows.Forms.NotifyIcon;" +
                    "$n.Icon=[System.Drawing.SystemIcons]::Information;$n.Visible=$true;" +
                    $"$n.BalloonTipTitle='{title.Replace("'", "''")}';$n.BalloonTipText='{body.Replace("'", "''")}';" +
                    "$n.ShowBalloonTip(5000);Start-Sleep -Seconds 6;$n.Dispose()";
                Start("powershell", "-NoProfile -WindowStyle Hidden -Command \"" + script + "\"");
            }
            else if (OperatingSystem.IsMacOS())
            {
                Start("osascript", $"-e 'display notification \"{body.Replace("\"", "\\\"")}\" with title \"{title.Replace("\"", "\\\"")}\"'");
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
 * dans un processus tuable pour « stop ».
 */
public static class AudioPreview
{
    private static Process? _current;

    public static bool IsPlaying => _current is { HasExited: false };

    public static void Stop()
    {
        try { if (IsPlaying) _current?.Kill(entireProcessTree: true); } catch { }
        _current = null;
    }

    public static void Play(string wavPath)
    {
        Stop();
        string exe, args;
        if (OperatingSystem.IsWindows())
        {
            exe = "powershell";
            args = $"-NoProfile -WindowStyle Hidden -Command \"(New-Object Media.SoundPlayer '{wavPath}').PlaySync()\"";
        }
        else if (OperatingSystem.IsMacOS())
        {
            exe = "afplay"; args = $"\"{wavPath}\"";
        }
        else
        {
            exe = File.Exists("/usr/bin/aplay") ? "/usr/bin/aplay" : "paplay";
            args = $"\"{wavPath}\"";
        }
        _current = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true });
    }
}
