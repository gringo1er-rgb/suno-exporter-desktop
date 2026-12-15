using System.Text;

namespace SunoExporter;

/**
 * Sidecar TXT au format de l'app Android : lignes « clé: valeur » puis
 * « lyrics: » suivi des paroles jusqu'à la fin.
 */
public class SidecarMeta
{
    public string Title = "", Artist = "", Album = "Suno AI Music", Tags = "", Model = "", CreatedAt = "",
                  ClipId = "", WorkspaceId = "", ImageUrl = "", Prompt = "", Lyrics = "";
    public double Duration;

    public static string Build(SidecarMeta m)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"title: {m.Title}");
        sb.AppendLine($"artist: {m.Artist}");
        sb.AppendLine($"album: {m.Album}");
        sb.AppendLine($"tags: {m.Tags}");
        sb.AppendLine($"model: {m.Model}");
        sb.AppendLine($"duration: {m.Duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        sb.AppendLine($"created_at: {m.CreatedAt}");
        sb.AppendLine($"clip_id: {m.ClipId}");
        sb.AppendLine($"workspace_id: {m.WorkspaceId}");
        sb.AppendLine($"image_url: {m.ImageUrl}");
        sb.AppendLine($"prompt: {m.Prompt.Replace("\n", "\\n")}");
        sb.AppendLine("lyrics:");
        sb.AppendLine(m.Lyrics);
        return sb.ToString();
    }

    private static readonly string[] Keys =
        { "title", "artist", "album", "tags", "model", "duration", "created_at", "clip_id", "workspace_id", "image_url", "prompt" };

    public static SidecarMeta Parse(string text)
    {
        var map = new Dictionary<string, string>();
        var lyrics = new StringBuilder();
        var inLyrics = false;
        foreach (var line in text.Split('\n'))
        {
            if (inLyrics) { lyrics.AppendLine(line); continue; }
            var idx = line.IndexOf(':');
            var key = idx > 0 ? line[..idx].Trim().ToLowerInvariant() : "";
            if (key == "lyrics") { inLyrics = true; continue; }
            if (Keys.Contains(key)) map[key] = line[(idx + 1)..].Trim();
        }
        return new SidecarMeta
        {
            Title = map.GetValueOrDefault("title", "Suno Track"),
            Artist = map.GetValueOrDefault("artist", "Suno AI"),
            Album = map.GetValueOrDefault("album", "Suno AI Music"),
            Tags = map.GetValueOrDefault("tags", ""),
            Model = map.GetValueOrDefault("model", ""),
            Duration = double.TryParse(map.GetValueOrDefault("duration", "0"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 0,
            CreatedAt = map.GetValueOrDefault("created_at", ""),
            ClipId = map.GetValueOrDefault("clip_id", ""),
            WorkspaceId = map.GetValueOrDefault("workspace_id", ""),
            ImageUrl = map.GetValueOrDefault("image_url", ""),
            Prompt = map.GetValueOrDefault("prompt", "").Replace("\\n", "\n"),
            Lyrics = lyrics.ToString().Trim(),
        };
    }

    public static SidecarMeta FromClip(SunoApi.Clip c) => new()
    {
        Title = c.Title, Artist = c.Artist, Tags = c.Tags, Model = c.Model,
        Duration = c.Duration, CreatedAt = c.CreatedAt, ClipId = c.Id,
        WorkspaceId = c.WorkspaceId, ImageUrl = c.ImageUrl, Prompt = c.Prompt, Lyrics = c.Lyrics,
    };
}
