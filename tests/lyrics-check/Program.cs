using SunoExporter;

// Diagnostic sur machine réelle : session enregistrée + clip fourni en argument.
// Lit uniquement aligned_lyrics/v3 (et page publique en repli), n'écrit aucun fichier.
var clipId = args[0];
Console.WriteLine($"session présente : {ClerkAuth.SessionCookie != null}");
var meta = SidecarMeta.Parse($"clip_id: {clipId}\nlyrics:\n");
var api = new SunoApi();
await Jobs.ApplyLyricsAsync(api, meta);
Console.WriteLine($"repères horodatés : {meta.SynchronizedLyrics.Count} | texte : {meta.Lyrics.Length} octets");
foreach (var cue in meta.SynchronizedLyrics.Take(3)) Console.WriteLine(LyricTiming.Format(cue));
if (meta.SynchronizedLyrics.Count == 0 && meta.Lyrics.Length > 0)
    Console.WriteLine("(page publique : texte sans horodatage) " + meta.Lyrics.Split('\n')[0]);
