using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace SunoExporter;

public partial class MainWindow : Window
{
    private readonly SunoApi _api = new();
    private List<SunoApi.Workspace> _workspaces = new();
    private readonly Dictionary<string, List<SunoApi.Clip>> _clipsByWs = new();
    private readonly HashSet<string> _selectedClips = new();
    private readonly HashSet<string> _selectedFiles = new();
    private List<string> _convertibleFiles = new(); // chemins m4a
    private JobProgress _job = new();
    private string _previewingClipId = "";
    private bool _jobWasRunning;

    public MainWindow()
    {
        InitializeComponent();
        _job.OnUi = p => Dispatcher.UIThread.Post(() => RenderJob(p));
        var s = Settings.Current;
        folderBox.Text = s.ExportFolder;
        patternBox.SelectedIndex = s.NamePattern switch { "title" => 1, "artist_title" => 2, _ => 0 };
        deleteSourcesCheck.IsChecked = s.DeleteSourcesAfterConvert;
        cookieBox.Text = s.SessionCookie;

        btnReload.Click += async (_, _) => await LoadLibraryAsync();
        workspaceBox.SelectionChanged += async (_, _) => await EnsureClipsLoadedAsync();
        searchBox.TextChanged += (_, _) => RenderClips();
        btnAllLib.Click += (_, _) => ToggleAllClips();
        btnExport.Click += async (_, _) => await StartExportAsync();
        btnAllFiles.Click += (_, _) => ToggleAllFiles();
        btnConvert.Click += async (_, _) => await StartConvertAsync();
        btnSaveCookie.Click += (_, _) => SaveCookie();
        btnLogout.Click += (_, _) => Logout();
        btnBrowse.Click += async (_, _) => await BrowseFolderAsync();
        folderBox.LostFocus += (_, _) => SaveSettings();
        patternBox.SelectionChanged += (_, _) => SaveSettings();
        deleteSourcesCheck.IsCheckedChanged += (_, _) => SaveSettings();

        RefreshSessionStatus();
        UpdateFileControls();
        _ = LoadLibraryAsync();
    }

    // ---------- Bibliothèque ----------

    private async Task LoadLibraryAsync()
    {
        if (string.IsNullOrEmpty(ClerkAuth.SessionCookie))
        {
            libStatus.Text = "Collez votre cookie __session dans l'onglet Compte.";
            return;
        }
        libStatus.Text = "Chargement…";
        try
        {
            _workspaces = await _api.WorkspacesAsync();
            _clipsByWs.Clear();
            workspaceBox.Items.Clear();
            foreach (var w in _workspaces) workspaceBox.Items.Add($"{w.Name} ({(w.ClipCount >= 0 ? w.ClipCount.ToString() : "…")})");
            if (_workspaces.Count > 0) workspaceBox.SelectedIndex = 0;
            libStatus.Text = $"{_workspaces.Count} médiathèque(s)";
            await EnsureClipsLoadedAsync();
        }
        catch (Exception e) { libStatus.Text = e.Message; }
    }

    private async Task EnsureClipsLoadedAsync()
    {
        var idx = workspaceBox.SelectedIndex;
        if (idx < 0 || idx >= _workspaces.Count) return;
        var ws = _workspaces[idx];
        if (!_clipsByWs.ContainsKey(ws.Id))
        {
            libStatus.Text = "Chargement des pistes…";
            try
            {
                var all = new List<SunoApi.Clip>();
                string? cursor = null;
                for (int page = 0; page < 20; page++)
                {
                    var (clips, next) = await _api.FeedPageAsync(ws.Id, cursor);
                    all.AddRange(clips);
                    if (next == null || clips.Count == 0) break;
                    cursor = next;
                }
                _clipsByWs[ws.Id] = all;
            }
            catch (Exception e) { libStatus.Text = e.Message; RenderClips(); return; }
        }
        libStatus.Text = $"{_clipsByWs[ws.Id].Count} piste(s)";
        RenderClips();
    }

    private List<SunoApi.Clip> FilteredClips()
    {
        var idx = workspaceBox.SelectedIndex;
        if (idx < 0 || idx >= _workspaces.Count) return new();
        var clips = _clipsByWs.GetValueOrDefault(_workspaces[idx].Id) ?? new();
        var q = searchBox.Text?.Trim() ?? "";
        if (q.Length == 0) return clips;
        return clips.Where(c =>
            c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            c.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            c.Tags.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void RenderClips()
    {
        clipList.Items.Clear();
        foreach (var clip in FilteredClips())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(2, 4) };
            var check = new CheckBox { IsChecked = _selectedClips.Contains(clip.Id), VerticalAlignment = VerticalAlignment.Center };
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true) _selectedClips.Add(clip.Id); else _selectedClips.Remove(clip.Id);
                UpdateExportButton();
            };
            var texts = new StackPanel { Orientation = Orientation.Vertical, Width = 520 };
            texts.Children.Add(new TextBlock { Text = clip.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = $"{clip.Artist}" + (clip.Tags.Length > 0 ? $" · {clip.Tags}" : "") + (clip.Model.Length > 0 ? $" · {clip.Model}" : "");
            texts.Children.Add(new TextBlock { Text = sub, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
            var play = new Button
            {
                Content = PlayGlyph(clip.Id),
                Width = 36, Height = 36,
                VerticalAlignment = VerticalAlignment.Center,
            };
            ToolTip.SetTip(play, "Écouter un aperçu");
            play.Click += async (_, _) => await TogglePreviewAsync(clip);
            var d = (int)clip.Duration;
            var dur = new TextBlock
            {
                Text = d > 0 ? $"{d / 60}:{d % 60:00}" : "–:–",
                VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Right,
            };
            row.Children.Add(check); row.Children.Add(texts); row.Children.Add(play); row.Children.Add(dur);
            clipList.Items.Add(row);
        }
        UpdateExportButton();
    }

    private string PlayGlyph(string clipId)
    {
        if (_previewingClipId == clipId && AudioPreview.IsPlaying) return "■";
        return "▶";
    }

    private async Task TogglePreviewAsync(SunoApi.Clip clip)
    {
        if (_previewingClipId == clip.Id && AudioPreview.IsPlaying)
        {
            AudioPreview.Stop(); _previewingClipId = ""; RenderClips(); return;
        }
        AudioPreview.Stop();
        _previewingClipId = clip.Id;
        libJob.Text = $"Aperçu de « {clip.Title} »…";
        RenderClips();
        try
        {
            await Jobs.PreviewAsync(clip, Path.Combine(Path.GetTempPath(), "sunoexporter-cache"));
            libJob.Text = AudioPreview.IsPlaying ? $"Lecture : {clip.Title}" : "Aperçu terminé";
        }
        catch (Exception e) { libJob.Text = $"Aperçu impossible : {e.Message}"; }
        _previewingClipId = AudioPreview.IsPlaying ? clip.Id : "";
        RenderClips();
    }

    private void ToggleAllClips()
    {
        var clips = FilteredClips();
        if (_selectedClips.Count >= clips.Count && clips.Count > 0) _selectedClips.Clear();
        else foreach (var c in clips) _selectedClips.Add(c.Id);
        RenderClips();
    }

    private void UpdateExportButton() => btnExport.Content = $"Exporter ({_selectedClips.Count})";

    private async Task StartExportAsync()
    {
        var clips = FilteredClips().Where(c => _selectedClips.Contains(c.Id)).ToList();
        if (clips.Count == 0) return;
        _selectedClips.Clear();
        await RunJobAsync(() => Jobs.RunExportAsync(clips, _job));
        _clipsByWs.Clear();
        UpdateFileControls();
        RenderClips();
    }

    // ---------- Fichiers ----------

    private void UpdateFileControls()
    {
        folderLabel.Text = $"Dossier : {Settings.Current.ExportFolder}";
        fileList.Items.Clear();
        _convertibleFiles.Clear();
        var dir = Settings.Current.ExportFolder;
        if (!Directory.Exists(dir)) { btnConvert.Content = "Convertir en MP3 (0)"; return; }
        var files = new DirectoryInfo(dir).GetFiles()
            .Where(f => new[] { "m4a", "mp3", "txt" }.Contains(f.Extension.ToLowerInvariant()))
            .OrderByDescending(f => f.LastWriteTime).ToList();
        foreach (var f in files)
        {
            var ext = f.Extension.ToLowerInvariant();
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(2, 4) };
            if (ext is ".m4a" or ".wav")
            {
                _convertibleFiles.Add(f.FullName);
                var check = new CheckBox { IsChecked = _selectedFiles.Contains(f.FullName), VerticalAlignment = VerticalAlignment.Center };
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) _selectedFiles.Add(f.FullName); else _selectedFiles.Remove(f.FullName);
                    UpdateConvertButton();
                };
                row.Children.Add(check);
            }
            else row.Children.Add(new Border { Width = 20 });
            var name = new TextBlock { Text = f.Name, Width = 560, TextTrimming = TextTrimming.CharacterEllipsis };
            row.Children.Add(name);
            row.Children.Add(new TextBlock { Text = FormatSize(f.Length), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
            if (ext == ".mp3")
            {
                var open = new Button { Content = "Ouvrir le dossier", FontSize = 11, Padding = new(8, 2) };
                open.Click += (_, _) => OpenInFolder(f.FullName);
                row.Children.Add(open);
                var listen = new Button { Content = "▶", Width = 32, Height = 30 };
                listen.Click += async (_, _) =>
                {
                    AudioPreview.Stop();
                    try { await Task.Run(() => AudioPreview.Play(f.FullName)); } catch (Exception e) { filesJob.Text = e.Message; }
                };
                row.Children.Add(listen);
            }
            fileList.Items.Add(row);
        }
        UpdateConvertButton();
    }

    private void UpdateConvertButton() => btnConvert.Content = $"Convertir en MP3 ({_selectedFiles.Count})";

    private void ToggleAllFiles()
    {
        if (_selectedFiles.Count >= _convertibleFiles.Count && _convertibleFiles.Count > 0) _selectedFiles.Clear();
        else foreach (var f in _convertibleFiles) _selectedFiles.Add(f);
        UpdateFileControls();
    }

    private async Task StartConvertAsync()
    {
        var files = _selectedFiles.ToList();
        if (files.Count == 0) return;
        _selectedFiles.Clear();
        await RunJobAsync(() => Jobs.RunConvertAsync(files, _job));
        UpdateFileControls();
    }

    private static string FormatSize(long b) => b switch
    {
        >= 1_000_000 => $"{b / 1_000_000.0:0.0} Mo",
        >= 1_000 => $"{b / 1_000} Ko",
        _ => $"{b} o",
    };

    private void OpenInFolder(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"-R \"{path}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{Path.GetDirectoryName(path)}\"") { UseShellExecute = true });
        }
        catch (Exception e) { filesJob.Text = $"Explorateur indisponible : {e.Message}"; }
    }

    // ---------- Jobs & UI ----------

    private async Task RunJobAsync(Func<Task> body)
    {
        _job = new JobProgress { OnUi = p => Dispatcher.UIThread.Post(() => RenderJob(p)) };
        await body();
    }

    private void RenderJob(JobProgress p)
    {
        var (bar, text) = tabs.SelectedIndex switch
        {
            0 => (libProgress, libJob),
            _ => (filesProgress, filesJob),
        };
        bar.IsVisible = p.Running;
        if (p.Running)
        {
            bar.IsIndeterminate = false;
            bar.Maximum = Math.Max(1, p.Total);
            bar.Value = p.Current;
            text.Text = p.Message;
            _jobWasRunning = true;
        }
        else
        {
            text.Text = p.Errors.Count == 0 ? p.Message : string.Join("\n", p.Errors).Truncate(300);
            if (_jobWasRunning && p.Message.Length > 0)
            {
                _jobWasRunning = false;
                _ = ShowDialog(p);
            }
        }
    }

    private async Task ShowDialog(JobProgress p)
    {
        var body = p.Errors.Count == 0 ? "Aucune erreur." : string.Join("\n", p.Errors).Truncate(1200);
        var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        var dlg = new Window
        {
            Title = p.Message,
            Content = new StackPanel { Margin = new(16), Spacing = 12, Children = {
                new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
                ok,
            } },
            SizeToContent = SizeToContent.Height,
            Width = 460, WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
        };
        ok.Click += (_, _) => dlg.Close();
        await dlg.ShowDialog(this);
    }

    // ---------- Compte ----------

    private void SaveCookie()
    {
        var text = cookieBox.Text?.Trim() ?? "";
        if (text.StartsWith("__session=")) text = text["__session=".Length..];
        if (ClerkAuth.DecodeJwt(text) == null)
        {
            sessionStatus.Text = "Cookie invalide : valeur __session attendue (JWT).";
            return;
        }
        Settings.Current.SessionCookie = text;
        Settings.Current.Save();
        ClerkAuth.Invalidate();
        RefreshSessionStatus();
        _ = LoadLibraryAsync();
    }

    private void Logout()
    {
        Settings.Current.SessionCookie = "";
        Settings.Current.Save();
        ClerkAuth.Invalidate();
        cookieBox.Text = "";
        RefreshSessionStatus();
        clipList.Items.Clear();
    }

    private void RefreshSessionStatus()
    {
        var s = ClerkAuth.SessionCookie;
        if (s == null) { sessionStatus.Text = "Non connecté"; return; }
        var claims = ClerkAuth.DecodeJwt(s);
        var days = claims is { Exp: > 0 } ? (claims.Exp - DateTimeOffset.UtcNow.ToUnixTimeSeconds()) / 86400 : -1;
        sessionStatus.Text = days >= 0 ? $"Connecté — session valide encore {days} jour(s)" : "Connecté";
    }

    private void SaveSettings()
    {
        var s = Settings.Current;
        var folder = folderBox.Text?.Trim();
        if (!string.IsNullOrEmpty(folder)) s.ExportFolder = folder!;
        s.NamePattern = patternBox.SelectedIndex switch { 1 => "title", 2 => "artist_title", _ => "title_artist" };
        s.DeleteSourcesAfterConvert = deleteSourcesCheck.IsChecked == true;
        s.Save();
        folderLabel.Text = $"Dossier : {s.ExportFolder}";
    }

    private async Task BrowseFolderAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Dossier d'export", AllowMultiple = false,
        });
        if (picked.Count > 0)
        {
            folderBox.Text = picked[0].Path.LocalPath;
            SaveSettings();
            UpdateFileControls();
        }
    }
}
