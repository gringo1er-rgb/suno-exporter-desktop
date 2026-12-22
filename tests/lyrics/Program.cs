using System.Diagnostics;
using System.Text.Json;
using SunoExporter;

static void Check(bool ok, string description)
{
    if (!ok) throw new Exception(description);
    Console.WriteLine("OK : " + description);
}

static async Task GenerateAudio(string path)
{
    using var ffmpeg = Process.Start(new ProcessStartInfo(Ffmpeg.Locate())
    {
        UseShellExecute = false,
        ArgumentList = { "-v", "error", "-nostdin", "-f", "lavfi", "-i", "sine=frequency=440:duration=5", "-c:a", "aac", path },
    }) ?? throw new Exception("ffmpeg unavailable");
    await ffmpeg.WaitForExitAsync();
    Check(ffmpeg.ExitCode == 0, "source audio de test créée");
}

var folder = new DirectoryInfo(args[0]);
var path = Path.Combine(folder.FullName, "Chanson.m4a");
var txt = Path.ChangeExtension(path, ".txt");
var lrc = Path.ChangeExtension(path, ".lrc");
Settings.Current.DeleteSourcesAfterConvert = false;
await GenerateAudio(path);
await File.WriteAllTextAsync(txt, "title: Exemple\nartist: Interprète\nlyrics:\nÉté à Paris\n¿Dónde estás?\n");
await File.WriteAllTextAsync(lrc, "[ar:Interprète]\n[offset:100]\n[00:03.050]¿Dónde estás?\n[00:00.15][00:01.250]Été à Paris\n");
var job = new JobProgress();
await Jobs.RunConvertAsync(new() { path }, job);
Check(job.Errors.Count == 0 && File.Exists(Path.ChangeExtension(path, ".mp3")), "vraie conversion M4A → MP3");
Check((await File.ReadAllTextAsync(txt)).ReplaceLineEndings("\n").Contains("[00:00.250]Été à Paris\n"),
    "TXT conserve paroles et horodatages du LRC");

// Le script indépendant read-tags.py contrôle les trames du MP3 avec Mutagen.
using var clip = JsonDocument.Parse("""
    {"id":"exemple","metadata":{"lyrics":"L’été revient\nEnfin !","aligned_lyrics":[
        {"text":"[Refrain]","start_s":0},{"text":"L’été revient","start_s":1.543},
        {"text":"Enfin !","words":[{"text":"Enfin !","start_s":3.7}]},
        {"text":"Pas de repère"},{"text":"Invalide","start_s":-1}]}}
    """);
var fromClip = SidecarMeta.Build(SidecarMeta.FromClip(SunoApi.Normalize(clip.RootElement)!));
Check(fromClip.Contains("[00:01.543]L’été revient") && fromClip.Contains("[00:03.700]Enfin !")
    && !fromClip.Contains("[00:00.000]") && !fromClip.Contains("Pas de repère"),
    "export TXT : utilise les repères existants du clip, n’en invente pas");
var restored = SidecarMeta.Parse(fromClip.ReplaceLineEndings("\r\n"));
Check(restored.Lyrics == "L’été revient\nEnfin !" && Id3.Build(restored, null, "").AsSpan().IndexOf("SYLT"u8) >= 0,
    "aller-retour du TXT Windows vers un ID3 horodaté");
var old = SidecarMeta.Parse("title: Ancien\r\nlyrics:\r\n[Couplet]\r\nToujours là\r\n");
var oldTag = Id3.Build(old, null, "");
Check(old.Lyrics == "[Couplet]\nToujours là" && oldTag.AsSpan().IndexOf("USLT"u8) >= 0
    && oldTag.AsSpan().IndexOf("SYLT"u8) < 0, "ancien TXT : paroles simples, aucun faux horodatage");

// Réponse aligned_lyrics/v3 (alias multiples observés côté Android).
using var v3 = JsonDocument.Parse("""
    {"data":{"aligned_lyrics":[
      {"line":"[00:01.20]Premier mot","end_ms":1900},
      {"text":"Deuxième","start_ms":2000},
      {"word":"Tiers","time":"3.5"},
      {"text":"sans temps"},
      {"text":"[Refrain]","start_s":9}]}}
    """);
var v3cues = LyricTiming.FromAlignedResponse(v3.RootElement);
Check(v3cues.Select(c => $"{c.Milliseconds}:{c.Text}").SequenceEqual(new[] { "1200:Premier mot", "2000:Deuxième", "3500:Tiers" }),
    "aligned_lyrics/v3 : alias de temps et de texte, sections et sans-repère filtrés");

// Répli page publique : texte visible simple, puis forme flight repliée.
Check(PublicLyrics.Extract("<div><h3>Lyrics</h3></div><p>Verse one<br>Second line</p>")
    == "Verse one\nSecond line", "page publique : texte visible");
var flight = "<div><h3>Lyrics</h3></div><p>Intro line<template shadowrootmode=\"open\">x</template></p>" +
    "<script>self.__next_f.push([1,\"7:T16,Intro line\\nHidden tail\"])</script>";
Check(PublicLyrics.Extract(flight) == "Intro line\nHidden tail", "page publique : expansion des données flight");
Check(PublicLyrics.Extract("<html>rien</html>") is null, "page publique sans paroles → null");
