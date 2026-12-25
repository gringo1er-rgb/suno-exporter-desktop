using System.Text.Json;

namespace SunoExporter;

/** Réglages persistés (JSON dans le dossier de config de l'utilisateur). */
public class Settings
{
    public string SessionCookie { get; set; } = "";
    public string DeviceId { get; set; } = Guid.NewGuid().ToString();
    public string ExportFolder { get; set; } = DefaultFolder(); // fixed: assigned below
    public string NamePattern { get; set; } = "title_artist"; // title | title_artist | artist_title
    public bool DeleteSourcesAfterConvert { get; set; } = true;
    public string Theme { get; set; } = "dark"; // system | dark | light

    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "SunoExport");

    private static string ConfigDir =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunoExporter")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "suno-exporter");

    private static string ConfigFile => Path.Combine(ConfigDir, "settings.json");

    private static Settings? _current;
    public static Settings Current
    {
        get
        {
            if (_current == null)
            {
                try { _current = File.Exists(ConfigFile)
                    ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(ConfigFile)) ?? new()
                    : new(); }
                catch { _current = new(); }
                if (string.IsNullOrEmpty(_current.ExportFolder)) _current.ExportFolder = DefaultFolder();
            }
            return _current;
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        var staging = Path.Combine(ConfigDir, $".settings-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(staging, options))
                JsonSerializer.Serialize(stream, this, new JsonSerializerOptions { WriteIndented = true });
            File.Move(staging, ConfigFile, overwrite: true);
        }
        finally { File.Delete(staging); }
    }
}
