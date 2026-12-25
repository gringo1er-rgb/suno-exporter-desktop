using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SunoExporter;

public class JobProgress
{
    public bool Running;
    public int Current, Total;
    public string Message = "";
    public List<string> Errors = new();
    public Action<JobProgress>? OnUi; // callback thread-safe géré par la fenêtre
}

/** Pipeline export/conversion — mêmes règles que l'app Android validée. */
public static class Jobs
{
    public static string Sanitize(string s)
    {
        foreach (var c in Path.GetInvalidFileNameChars().Append(':').Append('/').Append('\\'))
            s = s.Replace(c, '_');
        s = RegexClean(s);
        return s.Length > 100 ? s[..100] : s;
    }
    private static string RegexClean(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();

    public static string FileNameFor(SidecarMeta m, string pattern) => pattern switch
    {
        "title" => m.Title,
        "artist_title" => $"{m.Artist} - {m.Title}",
        _ => $"{m.Title} - {m.Artist}",
    };

    /** Paroles manquantes ou non horodatées : aligned_lyrics/v3, sinon page publique. */
    public static async Task ApplyLyricsAsync(SunoApi api, SidecarMeta meta)
    {
        if (string.IsNullOrWhiteSpace(meta.ClipId)) return;
        if (meta.SynchronizedLyrics.Count == 0)
        {
            try
            {
                var cues = LyricTiming.FromAlignedResponse(await api.AlignedLyricsAsync(meta.ClipId));
                if (cues.Length > 0)
                {
                    meta.SynchronizedLyrics = cues;
                    if (string.IsNullOrWhiteSpace(meta.Lyrics))
                        meta.Lyrics = string.Join("\n", cues.Select(c => c.Text));
                    return;
                }
            }
            catch { }
        }
        if (string.IsNullOrWhiteSpace(meta.Lyrics))
        {
            var publicText = await api.PublicLyricsAsync(meta.ClipId);
            if (!string.IsNullOrWhiteSpace(publicText)) meta.Lyrics = publicText.Trim();
        }
    }

    /** Export M4A + TXT d'un clip (décryptage Mango). */
    public static async Task ExportClipAsync(SunoApi api, SunoApi.Clip clip, JobProgress job)
    {
        var settings = Settings.Current;
        var fresh = clip.Duration <= 0 || string.IsNullOrWhiteSpace(clip.Lyrics) || string.IsNullOrWhiteSpace(clip.ImageUrl)
            ? await api.ClipAsync(clip.Id) ?? clip : clip;
        var rights = await api.MangoRightsAsync(fresh.Id);
        var url = MangoCrypto.MediaUrlFor(rights, fresh.Id);
        var media = await api.GetBytesAsync(url);
        var jwt = await ClerkAuth.AccessTokenAsync();
        var plain = MangoCrypto.DecryptMedia(rights, fresh.Id, media, jwt);

        var meta = SidecarMeta.FromClip(fresh);
        await ApplyLyricsAsync(api, meta);
        var baseName = Sanitize(FileNameFor(meta, settings.NamePattern));
        SidecarMeta.ImportLrc(meta, Path.Combine(settings.ExportFolder, baseName + ".lrc"));
        Directory.CreateDirectory(settings.ExportFolder);
        File.WriteAllBytes(Path.Combine(settings.ExportFolder, baseName + ".m4a"), plain);
        File.WriteAllText(Path.Combine(settings.ExportFolder, baseName + ".txt"), SidecarMeta.Build(meta), new UTF8Encoding(false));
    }

    public static async Task RunExportAsync(List<SunoApi.Clip> clips, JobProgress job, CancellationToken ct = default)
    {
        job.Running = true; job.Errors.Clear();
        var cancelled = false;
        for (int i = 0; i < clips.Count; i++)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var clip = clips[i];
            job.Current = i; job.Total = clips.Count;
            job.Message = $"Export de « {clip.Title} »";
            job.OnUi?.Invoke(job);
            try { await ExportClipAsync(new SunoApi(), clip, job); }
            catch (OperationCanceledException) { cancelled = true; break; }
            catch (Exception e) { job.Errors.Add($"{clip.Title}: {e.Message}"); }
        }
        job.Running = false; job.Current = cancelled ? job.Current : job.Total;
        job.Message = cancelled ? "Export annulé" : "Export terminé";
        job.OnUi?.Invoke(job);
        if (!cancelled)
            Notify.Done("Suno Exporter", job.Errors.Count == 0 ? "Export terminé — aucune erreur"
                : $"Export terminé — {job.Errors.Count} erreur(s)");
    }

    /** Conversion m4a → mp3 (ID3 complet + pochette), purge des sources si succès. */
    public static async Task RunConvertAsync(List<string> m4aPaths, JobProgress job, CancellationToken ct = default)
    {
        var settings = Settings.Current;
        var api = new SunoApi();
        job.Running = true; job.Errors.Clear();
        var cancelled = false;
        for (int i = 0; i < m4aPaths.Count; i++)
        {
            if (ct.IsCancellationRequested) { cancelled = true; break; }
            var path = m4aPaths[i];
            var name = Path.GetFileName(path);
            job.Current = i; job.Total = m4aPaths.Count;
            job.Message = $"Conversion de « {name} »";
            job.OnUi?.Invoke(job);
            try
            {
                var baseNoExt = Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path));
                var txtPath = baseNoExt + ".txt";
                var meta = File.Exists(txtPath) ? SidecarMeta.Parse(File.ReadAllText(txtPath)) : new SidecarMeta();
                if (string.IsNullOrWhiteSpace(meta.Title)) meta.Title = Path.GetFileNameWithoutExtension(path);
                var lrcPath = baseNoExt + ".lrc";
                if (meta.SynchronizedLyrics.Count == 0 && File.Exists(lrcPath))
                {
                    SidecarMeta.ImportLrc(meta, lrcPath);
                    await File.WriteAllTextAsync(txtPath, SidecarMeta.Build(meta), new UTF8Encoding(false));
                }
                else if (meta.ClipId.Length > 0 &&
                         (string.IsNullOrWhiteSpace(meta.Lyrics) || meta.SynchronizedLyrics.Count == 0))
                {
                    await ApplyLyricsAsync(api, meta);
                    if (File.Exists(txtPath) || meta.Lyrics.Length > 0)
                        await File.WriteAllTextAsync(txtPath, SidecarMeta.Build(meta), new UTF8Encoding(false));
                }

                // Pochette : URL du sidecar, sinon fiche clip (sidecars anciens).
                var imgUrl = meta.ImageUrl;
                if (!imgUrl.StartsWith("http") && !string.IsNullOrWhiteSpace(meta.ClipId))
                {
                    var fresh = await api.ClipAsync(meta.ClipId);
                    imgUrl = fresh?.ImageUrl ?? "";
                }
                byte[]? cover = null; var mime = "image/jpeg";
                string? coverError = null;
                if (imgUrl.StartsWith("http"))
                {
                    var c = Cover.Download(imgUrl);
                    if (c != null) { cover = c.Value.Data; mime = c.Value.Mime; }
                    else coverError = "téléchargement impossible";
                }

                var tmpMp3 = Path.Combine(Path.GetTempPath(), $"sunoexp-{Guid.NewGuid():N}.mp3");
                try
                {
                    await Task.Run(() => Ffmpeg.EncodeMp3(path, tmpMp3, null));
                    var tag = Id3.Build(meta, cover, mime);
                    var outPath = baseNoExt + ".mp3";
                    int n = 2;
                    while (File.Exists(outPath)) outPath = baseNoExt + $" ({n++}).mp3";
                    using (var src = File.OpenRead(tmpMp3))
                    using (var dst = File.Create(outPath))
                    {
                        dst.Write(tag);
                        await src.CopyToAsync(dst);
                    }
                }
                finally { try { File.Delete(tmpMp3); } catch { } }

                if (coverError != null) job.Errors.Add($"{name}: pochette non récupérée ({coverError})");
                else if (settings.DeleteSourcesAfterConvert)
                {
                    TryDelete(path);
                    if (File.Exists(txtPath)) TryDelete(txtPath);
                }
            }
            catch (OperationCanceledException) { cancelled = true; break; }
            catch (Exception e) { job.Errors.Add($"{name}: {e.Message}"); }
        }
        job.Running = false; job.Current = cancelled ? job.Current : job.Total;
        job.Message = cancelled ? "Conversion annulée" : "Conversion terminée";
        job.OnUi?.Invoke(job);
        if (!cancelled)
            Notify.Done("Suno Exporter", job.Errors.Count == 0 ? "Conversion terminée — aucune erreur"
                : $"Conversion terminée — {job.Errors.Count} erreur(s)");
    }

    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    /** Aperçu : déchiffre en cache, décode en wav, lit dans un processus tuable. */
    public static async Task PreviewAsync(SunoApi.Clip clip, string cacheDir)
    {
        Directory.CreateDirectory(cacheDir);
        foreach (var f in Directory.GetFiles(cacheDir, "preview_*")) TryDelete(f);
        var api = new SunoApi();
        var rights = await api.MangoRightsAsync(clip.Id);
        var url = MangoCrypto.MediaUrlFor(rights, clip.Id);
        var media = await api.GetBytesAsync(url);
        var jwt = await ClerkAuth.AccessTokenAsync();
        var plain = MangoCrypto.DecryptMedia(rights, clip.Id, media, jwt);
        var m4a = Path.Combine(cacheDir, $"preview_{clip.Id}.m4a");
        var wav = Path.Combine(cacheDir, $"preview_{clip.Id}.wav");
        await File.WriteAllBytesAsync(m4a, plain);
        await Task.Run(() => Ffmpeg.ToWav(m4a, wav));
        AudioPreview.Play(wav, clip.Id, clip.Title, clip.Artist, clip.ImageUrl);
    }

    /** Aperçu d'un fichier local (M4A/WAV/MP3) : convertit M4A en WAV si nécessaire. */
    public static async Task PreviewLocalAsync(string filePath, string cacheDir)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var name = Path.GetFileNameWithoutExtension(filePath);
        var playPath = filePath;
        if (ext == ".m4a")
        {
            Directory.CreateDirectory(cacheDir);
            foreach (var f in Directory.GetFiles(cacheDir, "local_preview_*")) TryDelete(f);
            var wav = Path.Combine(cacheDir, $"local_preview_{Guid.NewGuid():N}.wav");
            await Task.Run(() => Ffmpeg.ToWav(filePath, wav));
            playPath = wav;
        }
        AudioPreview.Play(playPath, filePath, name, ext.TrimStart('.').ToUpperInvariant(), "");
    }
}
