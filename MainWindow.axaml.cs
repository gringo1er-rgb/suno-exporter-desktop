using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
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
    private readonly HashSet<string> _finishedWorkspaces = new();
    private readonly ObservableCollection<SunoApi.Clip> _visibleClips = new();
    private CancellationTokenSource? _clipLoad;
    private bool _rebuildingWorkspaces;
    private readonly HashSet<string> _selectedClips = new();
    private readonly HashSet<string> _selectedFiles = new();
    private List<string> _convertibleFiles = new(); // chemins m4a
    private JobProgress _job = new();
    private string _previewingClipId = "";
    private bool _jobWasRunning;
    private bool _checkingSession;
    private CancellationTokenSource? _browserLogin;
    private bool _sessionVerified;
    private bool _sessionRejected;

    public MainWindow()
    {
        InitializeComponent();
        clipList.ItemsSource = _visibleClips;
        // Avalonia can call the presenter with null when it clears a virtualized row.
        clipList.ItemTemplate = new FuncDataTemplate<SunoApi.Clip>(
            (clip, _) => clip is null ? null : CreateClipRow(clip), supportsRecycling: false);
        Closed += (_, _) => { _clipLoad?.Cancel(); _browserLogin?.Cancel(); };
        // La fenêtre ne peut pas se fermer pendant une connexion navigateur :
        // sans l'app vivante, la capture de session serait perdue.
        Closing += (_, e) => { if (_browserLogin != null) e.Cancel = true; };
        _job.OnUi = p => Dispatcher.UIThread.Post(() => RenderJob(p));
        var s = Settings.Current;
        folderBox.Text = s.ExportFolder;
        patternBox.SelectedIndex = s.NamePattern switch { "title" => 1, "artist_title" => 2, _ => 0 };
        deleteSourcesCheck.IsChecked = s.DeleteSourcesAfterConvert;

        btnAccount.Click += (_, _) => tabs.SelectedIndex = 2;
        btnBrowserLogin.Click += async (_, _) => await OpenBrowserLoginAsync();
        if (BrowserLogin.FindBrowser() == null)
        {
            btnBrowserLogin.IsEnabled = false;
            btnBrowserLogin.Content = "Navigateur Chrome/Edge introuvable — import manuel ci-dessous";
        }
        btnPasteCookie.Click += async (_, _) => await PasteSessionAsync();
        cookieBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Enter) return;
            e.Handled = true;
            await ConnectAsync();
        };
        btnReload.Click += async (_, _) =>
        {
            if (CurrentWorkspace is { } ws && !_finishedWorkspaces.Contains(ws.Id) && _clipLoad == null)
                await EnsureClipsLoadedAsync();
            else await LoadLibraryAsync();
        };
        workspaceBox.SelectionChanged += async (_, _) => { if (!_rebuildingWorkspaces) await EnsureClipsLoadedAsync(); };
        tabs.SelectionChanged += (_, e) => { if (e.Source == tabs && tabs.SelectedIndex == 1) UpdateFileControls(); };
        searchBox.TextChanged += (_, _) => RenderClips();
        btnAllLib.Click += (_, _) => ToggleAllClips();
        btnExport.Click += async (_, _) => await StartExportAsync();
        btnAllFiles.Click += (_, _) => ToggleAllFiles();
        btnRefreshFiles.Click += (_, _) => UpdateFileControls();
        btnFilesFolder.Click += async (_, _) => await BrowseFolderAsync();
        btnConvert.Click += async (_, _) => await StartConvertAsync();
        btnSaveCookie.Click += async (_, _) => await ConnectAsync();
        btnLogout.Click += (_, _) => Logout();
        btnBrowse.Click += async (_, _) => await BrowseFolderAsync();
        folderBox.LostFocus += (_, _) => SaveSettings();
        patternBox.SelectionChanged += (_, _) => SaveSettings();
        deleteSourcesCheck.IsCheckedChanged += (_, _) => SaveSettings();

        RefreshSessionStatus();
        UpdateFileControls();
        if (ClerkAuth.SessionCookie == null) tabs.SelectedIndex = 2;
        _ = LoadLibraryAsync();
        _ = ResumePendingLoginAsync();
    }

    /** L'app avait été fermée pendant une connexion navigateur : on la reprend. */
    private async Task ResumePendingLoginAsync()
    {
        var pending = BrowserLogin.ReadPendingMarker();
        BrowserLogin.CleanOrphanLoginWindows(pending?.Pid ?? -1);
        if (pending == null) return;
        tabs.SelectedIndex = 2;
        ShowAccountMessage("Reprise de la connexion en cours dans le navigateur…");
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var session = await BrowserLogin.WaitForSessionAsync(pending.WsUri, cts.Token);
            BrowserLogin.ClearPendingMarker();
            // Le navigateur avait été lancé par l'instance fermée : on le referme proprement.
            await BrowserLogin.CloseBrowserAsync(pending.WsUri);
            try { Process.GetProcessById(pending.Pid).Kill(entireProcessTree: true); } catch { }
            if (session != null) await ConnectAsync(session);
            else ShowAccountMessage("La connexion en attente n’a pas abouti. Relancez « Se connecter dans le navigateur ».");
        }
        catch { BrowserLogin.ClearPendingMarker(); }
    }

    // ---------- Bibliothèque ----------

    private async Task LoadLibraryAsync()
    {
        var session = ClerkAuth.SessionCookie;
        if (session == null || ClerkAuth.DecodeJwt(session) is { Exp: > 0 } claims
            && claims.Exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
        {
            libStatus.Text = "Connexion requise";
            return;
        }
        libStatus.Text = "Chargement…";
        try
        {
            var workspaces = await _api.WorkspacesAsync();
            if (ClerkAuth.SessionCookie != session) return;
            _sessionVerified = true;
            _sessionRejected = false;
            RefreshSessionStatus();
            var previousId = CurrentWorkspace?.Id;
            _clipLoad?.Cancel();
            _workspaces = workspaces;
            _clipsByWs.Clear();
            _finishedWorkspaces.Clear();
            _rebuildingWorkspaces = true;
            try
            {
                workspaceBox.ItemsSource = workspaces.Select(w => $"{w.Name} ({(w.ClipCount >= 0 ? w.ClipCount.ToString() : "…")})").ToList();
                workspaceBox.SelectedIndex = workspaces.Count == 0 ? -1 : Math.Max(0, workspaces.FindIndex(w => w.Id == previousId));
            }
            finally { _rebuildingWorkspaces = false; }
            libStatus.Text = workspaces.Count == 0 ? "Aucun espace de travail" : "Chargement…";
            await EnsureClipsLoadedAsync();
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            if (ClerkAuth.SessionCookie != session) return;
            _sessionVerified = false;
            _sessionRejected = true;
            RefreshSessionStatus();
            libStatus.Text = "Reconnecte-toi à Suno";
        }
        catch (Exception e) { if (ClerkAuth.SessionCookie == session) libStatus.Text = e.Message; }
    }

    private SunoApi.Workspace? CurrentWorkspace =>
        workspaceBox.SelectedIndex >= 0 && workspaceBox.SelectedIndex < _workspaces.Count
            ? _workspaces[workspaceBox.SelectedIndex] : null;

    private async Task EnsureClipsLoadedAsync()
    {
        _clipLoad?.Cancel();
        _clipLoad = null;
        var ws = CurrentWorkspace;
        RenderClips();
        if (ws == null) return;
        if (!_clipsByWs.TryGetValue(ws.Id, out var clips)) _clipsByWs[ws.Id] = clips = new();
        if (_finishedWorkspaces.Contains(ws.Id))
        {
            libStatus.Text = $"{clips.Count} titre(s)";
            return;
        }
        using var load = new CancellationTokenSource();
        _clipLoad = load;
        libStatus.Text = "Chargement des titres…";
        try
        {
            var known = clips.Select(clip => clip.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            await foreach (var batch in WorkspaceFeed.ReadAsync((cursor, ct) => _api.FeedPageAsync(ws.Id, cursor, ct), load.Token))
            {
                var query = searchBox.Text?.Trim() ?? "";
                foreach (var clip in batch.Where(clip => known.Add(clip.Id)))
                {
                    clips.Add(clip);
                    if (Matches(clip, query)) _visibleClips.Add(clip);
                }
                libStatus.Text = $"{clips.Count} titre(s) — chargement…";
                UpdateExportButton();
            }
            _finishedWorkspaces.Add(ws.Id);
            libStatus.Text = $"{clips.Count} titre(s)";
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (_clipLoad == load)
                libStatus.Text = $"{clips.Count} titre(s) — chargement incomplet. Actualise pour réessayer ({e.Message}).";
        }
        finally { if (_clipLoad == load) _clipLoad = null; }
    }

    private static bool Matches(SunoApi.Clip clip, string query) => query.Length == 0 ||
        clip.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        clip.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        clip.Tags.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void RenderClips()
    {
        _visibleClips.Clear();
        if (CurrentWorkspace is { } ws && _clipsByWs.TryGetValue(ws.Id, out var clips))
        {
            var query = searchBox.Text?.Trim() ?? "";
            foreach (var clip in clips.Where(c => Matches(c, query))) _visibleClips.Add(clip);
        }
        UpdateExportButton();
    }

    private Control CreateClipRow(SunoApi.Clip clip)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), Margin = new(2, 4) };
        var check = new CheckBox { IsChecked = _selectedClips.Contains(clip.Id), VerticalAlignment = VerticalAlignment.Center };
        check.IsCheckedChanged += (_, _) =>
        {
            if (check.IsChecked == true) _selectedClips.Add(clip.Id); else _selectedClips.Remove(clip.Id);
            UpdateExportButton();
        };
        var texts = new StackPanel { Orientation = Orientation.Vertical, Margin = new(8, 0) };
        texts.Children.Add(new TextBlock { Text = clip.Title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var sub = $"{clip.Artist}" + (clip.Tags.Length > 0 ? $" · {clip.Tags}" : "") + (clip.Model.Length > 0 ? $" · {clip.Model}" : "");
        texts.Children.Add(new TextBlock { Text = sub, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis });
        var play = new Button { Content = PlayGlyph(clip.Id), Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(play, "Écouter un aperçu");
        play.Click += async (_, _) => await TogglePreviewAsync(clip);
        var d = (int)clip.Duration;
        var dur = new TextBlock
        {
            Text = d > 0 ? $"{d / 60}:{d % 60:00}" : "–:–",
            VerticalAlignment = VerticalAlignment.Center, MinWidth = 48, TextAlignment = TextAlignment.Right,
        };
        Grid.SetColumn(texts, 1);
        Grid.SetColumn(play, 2);
        Grid.SetColumn(dur, 3);
        row.Children.Add(check); row.Children.Add(texts); row.Children.Add(play); row.Children.Add(dur);
        return row;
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
        var all = _visibleClips.All(clip => _selectedClips.Contains(clip.Id));
        foreach (var clip in _visibleClips)
        {
            if (all) _selectedClips.Remove(clip.Id);
            else _selectedClips.Add(clip.Id);
        }
        RenderClips();
    }

    private void UpdateExportButton()
    {
        var count = _visibleClips.Count(clip => _selectedClips.Contains(clip.Id));
        btnExport.Content = $"Exporter ({count})";
        btnExport.IsEnabled = count > 0 && !_job.Running;
    }

    private async Task StartExportAsync()
    {
        if (_job.Running) return;
        var clips = _visibleClips.Where(c => _selectedClips.Contains(c.Id)).ToList();
        if (clips.Count == 0) return;
        foreach (var clip in clips) _selectedClips.Remove(clip.Id);
        await RunJobAsync(() => Jobs.RunExportAsync(clips, _job));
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
        List<ExportFiles.Entry> entries;
        try { entries = ExportFiles.List(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            filesStatus.Text = "Impossible de lire ce dossier. Vérifie son emplacement et ses permissions.";
            _selectedFiles.Clear();
            UpdateConvertButton();
            return;
        }
        _convertibleFiles.AddRange(entries.Where(e => e.Convertible).Select(e => e.File.FullName));
        _selectedFiles.IntersectWith(_convertibleFiles);
        filesStatus.Text = entries.Count == 0 ? "Aucun fichier exporté dans ce dossier."
            : $"{entries.Count} fichier(s), {_convertibleFiles.Count} source(s) convertible(s) en MP3.";
        foreach (var entry in entries)
        {
            var f = entry.File;
            var ext = entry.Extension;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new(2, 4) };
            if (entry.Convertible)
            {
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

    private void UpdateConvertButton()
    {
        btnConvert.Content = $"Convertir en MP3 ({_selectedFiles.Count})";
        btnConvert.IsEnabled = _selectedFiles.Count > 0 && !_job.Running;
    }

    private void ToggleAllFiles()
    {
        if (_selectedFiles.Count >= _convertibleFiles.Count && _convertibleFiles.Count > 0) _selectedFiles.Clear();
        else foreach (var f in _convertibleFiles) _selectedFiles.Add(f);
        UpdateFileControls();
    }

    private async Task StartConvertAsync()
    {
        if (_job.Running) return;
        var files = _selectedFiles.Where(File.Exists).ToList();
        if (files.Count == 0) { UpdateFileControls(); return; }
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

    private async Task OpenBrowserLoginAsync()
    {
        if (_browserLogin != null || _checkingSession) return;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _browserLogin = cancel;
        btnBrowserLogin.IsEnabled = btnPasteCookie.IsEnabled = btnSaveCookie.IsEnabled =
            btnLogout.IsEnabled = cookieBox.IsEnabled = false;
        string? value = null;
        ShowAccountMessage("Le navigateur s’ouvre… connecte-toi, cette fenêtre récupérera la session toute seule.");
        try
        {
            value = await BrowserLogin.GetSessionAsync(cancel.Token);
            if (value == null) ShowAccountMessage("Connexion fermée sans session détectée. Réessaie ou utilise l’import manuel.");
        }
        catch (OperationCanceledException) { ShowAccountMessage("Connexion interrompue (délai dépassé)."); }
        catch (SunoException e) { ShowAccountMessage(e.Message); }
        catch { ShowAccountMessage("Le navigateur n’a pas pu être piloté. Utilise l’import manuel ci-dessous."); }
        finally
        {
            _browserLogin = null;
            btnPasteCookie.IsEnabled = btnSaveCookie.IsEnabled = cookieBox.IsEnabled = true;
            btnBrowserLogin.IsEnabled = BrowserLogin.FindBrowser() != null;
            RefreshSessionStatus();
        }
        if (!string.IsNullOrEmpty(value)) await ConnectAsync(value);
    }

    private async Task PasteSessionAsync()
    {
        try
        {
            var value = Clipboard == null ? null : await Clipboard.GetTextAsync();
            if (string.IsNullOrWhiteSpace(value)) { ShowAccountMessage("Le presse-papiers est vide."); return; }
            cookieBox.Text = value.Trim();
            cookieBox.Focus();
        }
        catch { ShowAccountMessage("Impossible de lire le presse-papiers. Colle la valeur dans le champ."); }
    }

    private void ShowAccountMessage(string message)
    {
        accountMessage.Text = message;
        accountMessage.IsVisible = message.Length > 0;
    }

    private async Task ConnectAsync(string? importedSession = null)
    {
        if (_checkingSession || _browserLogin != null) return;
        var (token, error) = ClerkAuth.ParseSessionInput(importedSession ?? cookieBox.Text, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (token == null) { ShowAccountMessage(error!); return; }
        _checkingSession = true;
        cookieBox.IsEnabled = btnPasteCookie.IsEnabled = btnSaveCookie.IsEnabled = btnLogout.IsEnabled = btnBrowserLogin.IsEnabled = false;
        ShowAccountMessage("Vérification auprès de Suno…");
        var connected = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            if (!await SunoApi.VerifySessionAsync(token, timeout.Token))
            {
                ShowAccountMessage("Suno n’a pas accepté cette session. Reconnecte-toi dans le navigateur, puis importe la nouvelle valeur.");
                return;
            }
            var settings = Settings.Current;
            var previous = settings.SessionCookie;
            settings.SessionCookie = token;
            try { settings.Save(); }
            catch
            {
                settings.SessionCookie = previous;
                ShowAccountMessage("Session vérifiée, mais impossible de l’enregistrer sur cet ordinateur.");
                return;
            }
            ClerkAuth.Invalidate();
            ClearLibrary();
            _sessionVerified = true;
            _sessionRejected = false;
            cookieBox.Text = "";
            sessionHelp.IsExpanded = false;
            ShowAccountMessage("");
            tabs.SelectedIndex = 0;
            connected = true;
        }
        catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            ShowAccountMessage("Suno a refusé l’accès à la bibliothèque (403). Vérifie ta session dans le navigateur.");
        }
        catch (Exception)
        {
            ShowAccountMessage("Impossible de vérifier la session auprès de Suno. Vérifie ta connexion et réessaie.");
        }
        finally
        {
            _checkingSession = false;
            cookieBox.IsEnabled = btnPasteCookie.IsEnabled = btnSaveCookie.IsEnabled = btnBrowserLogin.IsEnabled = true;
            RefreshSessionStatus();
        }
        if (connected) await LoadLibraryAsync();
    }

    private void ClearLibrary()
    {
        AudioPreview.Stop();
        _previewingClipId = "";
        _clipLoad?.Cancel();
        _workspaces.Clear();
        _clipsByWs.Clear();
        _finishedWorkspaces.Clear();
        _selectedClips.Clear();
        workspaceBox.ItemsSource = null;
        RenderClips();
    }

    private void Logout()
    {
        var settings = Settings.Current;
        var previous = settings.SessionCookie;
        settings.SessionCookie = "";
        try { settings.Save(); }
        catch
        {
            settings.SessionCookie = previous;
            ShowAccountMessage("Impossible de supprimer la session enregistrée.");
            return;
        }
        ClerkAuth.Invalidate();
        _sessionVerified = _sessionRejected = false;
        cookieBox.Text = "";
        RefreshSessionStatus();
        ClearLibrary();
        libStatus.Text = "Connexion requise";
        ShowAccountMessage("Déconnecté de l’application. Ton navigateur reste connecté à Suno.");
    }

    private void RefreshSessionStatus()
    {
        var session = ClerkAuth.SessionCookie;
        var expired = session != null && ClerkAuth.DecodeJwt(session) is { Exp: > 0 } claims
            && claims.Exp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        sessionStatus.Text = session == null ? "Non connecté"
            : expired ? "Session expirée"
            : _sessionRejected ? "Session refusée par Suno"
            : _sessionVerified ? "Connecté à Suno"
            : "Session enregistrée — en attente de vérification";
        btnLogout.IsEnabled = session != null && !_checkingSession;
        btnAccount.IsVisible = session == null || expired || _sessionRejected;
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
