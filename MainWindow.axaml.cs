using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace SunoExporter;

public partial class MainWindow : Window
{
    private enum FileFilter { All, Sources, Mp3, Lyrics }

    private readonly SunoApi _api = new();
    private List<SunoApi.Workspace> _workspaces = new();
    private readonly Dictionary<string, List<SunoApi.Clip>> _clipsByWs = new();
    private readonly HashSet<string> _finishedWorkspaces = new();
    private readonly ObservableCollection<SunoApi.Clip> _visibleClips = new();
    private CancellationTokenSource? _clipLoad;
    private bool _rebuildingWorkspaces;
    private readonly HashSet<string> _selectedClips = new();
    private readonly HashSet<string> _selectedFiles = new();
    private List<string> _convertibleFiles = new();
    private List<ExportFiles.Entry> _allFileEntries = new();
    private FileFilter _fileFilter = FileFilter.All;
    private JobProgress _job = new();
    private CancellationTokenSource? _jobCts;
    private string _previewingClipId = "";
    private bool _previewLoading;
    private bool _jobWasRunning;
    private bool _checkingSession;
    private CancellationTokenSource? _browserLogin;
    private bool _sessionVerified;
    private bool _sessionRejected;
    private bool _initializingSettings = true;

    public MainWindow()
    {
        InitializeComponent();

        var ver = typeof(MainWindow).Assembly.GetName().Version;
        if (ver != null) versionBadge.Text = $"v{ver.Major}.{ver.Minor}.{ver.Build}";

        // macOS traffic-light clearance + draggable titlebar header.
        if (OperatingSystem.IsMacOS())
        {
            headerBrand.Margin = new Thickness(68, 0, 0, 0);
        }
        headerBar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is Border or Grid or StackPanel or TextBlock)
                BeginMoveDrag(e);
        };

        clipList.ItemsSource = _visibleClips;
        // Avalonia can call the presenter with null when it clears a virtualized row.
        clipList.ItemTemplate = new FuncDataTemplate<SunoApi.Clip>(
            (clip, _) => clip is null ? null : CreateClipRow(clip), supportsRecycling: false);

        AudioPreview.StateChanged += OnAudioPreviewStateChanged;
        Closed += (_, _) =>
        {
            AudioPreview.StateChanged -= OnAudioPreviewStateChanged;
            AudioPreview.Stop();
            _clipLoad?.Cancel();
            _browserLogin?.Cancel();
            _jobCts?.Cancel();
        };
        Closing += (_, e) => { if (_browserLogin != null) e.Cancel = true; };

        _job.OnUi = p => Dispatcher.UIThread.Post(() => RenderJob(p));

        var s = Settings.Current;
        folderBox.Text = s.ExportFolder;
        patternBox.SelectedIndex = s.NamePattern switch { "title" => 1, "artist_title" => 2, _ => 0 };
        deleteSourcesCheck.IsChecked = s.DeleteSourcesAfterConvert;
        themeBox.SelectedIndex = s.Theme switch { "light" => 1, "system" => 2, _ => 0 };
        _initializingSettings = false;
        UpdatePatternPreview();
        UpdateThemeUi();

        btnAccount.Click += (_, _) => tabs.SelectedIndex = 2;
        btnHeaderStatus.Click += (_, _) => tabs.SelectedIndex = 2;
        btnQuickTheme.Click += (_, _) => ToggleQuickTheme();
        btnMiniStop.Click += (_, _) => StopPreview();
        btnCancelJob.Click += (_, _) => _jobCts?.Cancel();

        btnBrowserLogin.Click += async (_, _) => await OpenBrowserLoginAsync();
        if (BrowserLogin.FindBrowser() == null)
        {
            btnBrowserLogin.IsEnabled = false;
            btnBrowserLogin.Content = "Navigateur Chrome/Edge introuvable — import manuel ci-dessous";
        }
        btnPasteCookie.Click += async (_, _) => await PasteSessionAsync();
        cookieBox.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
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
        btnOpenExportDir.Click += (_, _) => OpenDirectory(Settings.Current.ExportFolder);
        btnConvert.Click += async (_, _) => await StartConvertAsync();
        btnFilterAll.Click += (_, _) => SetFileFilter(FileFilter.All);
        btnFilterSources.Click += (_, _) => SetFileFilter(FileFilter.Sources);
        btnFilterMp3.Click += (_, _) => SetFileFilter(FileFilter.Mp3);
        btnFilterLyrics.Click += (_, _) => SetFileFilter(FileFilter.Lyrics);

        btnSaveCookie.Click += async (_, _) => await ConnectAsync();
        btnLogout.Click += (_, _) => Logout();
        btnBrowse.Click += async (_, _) => await BrowseFolderAsync();
        folderBox.LostFocus += (_, _) => SaveSettings();
        patternBox.SelectionChanged += (_, _) => { UpdatePatternPreview(); SaveSettings(); };
        deleteSourcesCheck.IsCheckedChanged += (_, _) => SaveSettings();
        themeBox.SelectionChanged += (_, _) => OnThemeSelectionChanged();

        RefreshSessionStatus();
        UpdateFileControls();
        if (ClerkAuth.SessionCookie == null) tabs.SelectedIndex = 2;
        _ = LoadLibraryAsync();
        _ = ResumePendingLoginAsync();
    }

    private void OnAudioPreviewStateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!AudioPreview.IsPlaying && !_previewLoading)
                _previewingClipId = "";
            UpdateMiniPlayer();
            if (tabs.SelectedIndex == 0) RenderClips();
            else if (tabs.SelectedIndex == 1) RenderFilteredFiles();
        });
    }

    private void UpdateMiniPlayer()
    {
        var active = _previewLoading || AudioPreview.IsPlaying;
        miniPlayerBar.IsVisible = active;
        if (!active)
        {
            miniPlayerArt.Source = null;
            return;
        }
        if (_previewLoading && !AudioPreview.IsPlaying)
        {
            miniPlayerTitle.Text = "Préparation de l'aperçu…";
            miniPlayerSub.Text = "Déchiffrement et décodage audio";
            miniPlayerArt.Source = null;
            return;
        }
        miniPlayerTitle.Text = string.IsNullOrWhiteSpace(AudioPreview.CurrentTitle) ? "Aperçu audio" : AudioPreview.CurrentTitle;
        miniPlayerSub.Text = string.IsNullOrWhiteSpace(AudioPreview.CurrentSubtitle)
            ? "Lecture en cours"
            : $"{AudioPreview.CurrentSubtitle} · Lecture en cours";
        var url = AudioPreview.CurrentImageUrl;
        if (!string.IsNullOrWhiteSpace(url))
        {
            _ = LoadImageIntoAsync(miniPlayerArt, url, 96);
        }
        else
        {
            miniPlayerArt.Source = null;
        }
    }

    private void StopPreview()
    {
        _previewLoading = false;
        _previewingClipId = "";
        AudioPreview.Stop();
        UpdateMiniPlayer();
        RenderClips();
        RenderFilteredFiles();
    }

    private void ToggleQuickTheme()
    {
        var next = Settings.Current.Theme == "light" ? "dark" : "light";
        Settings.Current.Theme = next;
        Settings.Current.Save();
        App.ApplyTheme(next);
        _initializingSettings = true;
        themeBox.SelectedIndex = next == "light" ? 1 : 0;
        _initializingSettings = false;
        UpdateThemeUi();
    }

    private void OnThemeSelectionChanged()
    {
        if (_initializingSettings) return;
        var mode = themeBox.SelectedIndex switch { 1 => "light", 2 => "system", _ => "dark" };
        Settings.Current.Theme = mode;
        Settings.Current.Save();
        App.ApplyTheme(mode);
        UpdateThemeUi();
    }

    private void UpdateThemeUi()
    {
        themeIcon.Text = Settings.Current.Theme == "light" ? "☾" : "☀";
    }

    private void UpdatePatternPreview()
    {
        patternPreview.Text = patternBox.SelectedIndex switch
        {
            1 => "Aperçu : Midnight Echo.mp3",
            2 => "Aperçu : MonArtiste - Midnight Echo.mp3",
            _ => "Aperçu : Midnight Echo - MonArtiste.mp3",
        };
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
            libStatus.Text = "Connexion requise — ouvre l'onglet Compte pour te connecter";
            return;
        }
        libStatus.Text = "Chargement des espaces…";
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
        clip.Tags.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        clip.Model.Contains(query, StringComparison.OrdinalIgnoreCase);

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
        var row = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,*,Auto,Auto,Auto"),
            Margin = new Thickness(12, 8),
        };

        var check = new CheckBox
        {
            IsChecked = _selectedClips.Contains(clip.Id),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        };
        check.IsCheckedChanged += (_, _) =>
        {
            if (check.IsChecked == true) _selectedClips.Add(clip.Id); else _selectedClips.Remove(clip.Id);
            UpdateExportButton();
        };

        // Cover art thumbnail
        var artImg = new Image { Stretch = Stretch.UniformToFill };
        var artBox = new Border
        {
            Width = 46,
            Height = 46,
            CornerRadius = new CornerRadius(10),
            ClipToBounds = true,
            Margin = new Thickness(0, 0, 12, 0),
            Background = TryGetBrush("StudioGradient") ?? new SolidColorBrush(Color.Parse("#6D28D9")),
            Child = new Grid
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = "♪",
                        FontSize = 19,
                        FontWeight = FontWeight.Bold,
                        Foreground = Brushes.White,
                        Opacity = 0.85,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    },
                    artImg,
                },
            },
        };
        if (!string.IsNullOrWhiteSpace(clip.ImageUrl))
            _ = LoadImageIntoAsync(artImg, clip.ImageUrl, 96);

        // Title + metadata
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = clip.Title,
            FontWeight = FontWeight.SemiBold,
            FontSize = 14,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (!string.IsNullOrWhiteSpace(clip.Model))
        {
            titleRow.Children.Add(new Border
            {
                Background = TryGetBrush("AccentSoftBrush") ?? Brushes.Transparent,
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = clip.Model,
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = TryGetBrush("AccentTextBrush") ?? Brushes.White,
                },
            });
        }

        var sub = clip.Artist + (clip.Tags.Length > 0 ? $" · {clip.Tags}" : "");
        var texts = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
        };
        texts.Children.Add(titleRow);
        texts.Children.Add(new TextBlock
        {
            Text = sub,
            FontSize = 12,
            Opacity = 0.72,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var isPlaying = _previewingClipId == clip.Id && (AudioPreview.IsPlaying || _previewLoading);
        var play = new Button
        {
            Content = isPlaying ? "■" : "▶",
            Width = 34,
            Height = 34,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        play.Classes.Add(isPlaying ? "accent" : "icon-btn");
        ToolTip.SetTip(play, isPlaying ? "Arrêter l'aperçu" : "Écouter un aperçu");
        play.Click += async (_, _) => await TogglePreviewAsync(clip);

        var info = new Button
        {
            Content = "ℹ",
            Width = 34,
            Height = 34,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        info.Classes.Add("icon-btn");
        ToolTip.SetTip(info, "Voir détails, prompt et paroles");
        info.Click += async (_, _) => await ShowClipDetailsAsync(clip);

        var d = (int)clip.Duration;
        var dur = new TextBlock
        {
            Text = d > 0 ? $"{d / 60}:{d % 60:00}" : "–:–",
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 44,
            TextAlignment = TextAlignment.Right,
        };

        Grid.SetColumn(check, 0);
        Grid.SetColumn(artBox, 1);
        Grid.SetColumn(texts, 2);
        Grid.SetColumn(play, 3);
        Grid.SetColumn(info, 4);
        Grid.SetColumn(dur, 5);
        row.Children.Add(check);
        row.Children.Add(artBox);
        row.Children.Add(texts);
        row.Children.Add(play);
        row.Children.Add(info);
        row.Children.Add(dur);
        return row;
    }

    private static async Task LoadImageIntoAsync(Image target, string url, int decodeWidth)
    {
        target.Tag = url;
        var bmp = await ArtworkCache.LoadAsync(url, decodeWidth);
        if (bmp != null)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (Equals(target.Tag, url)) target.Source = bmp;
            });
        }
    }

    private IBrush? TryGetBrush(string key) =>
        Application.Current?.TryFindResource(key, ActualThemeVariant, out var val) == true ? val as IBrush : null;

    private async Task ShowClipDetailsAsync(SunoApi.Clip clip)
    {
        var artImg = new Image { Stretch = Stretch.UniformToFill };
        var artBox = new Border
        {
            Width = 96,
            Height = 96,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Background = TryGetBrush("StudioGradient") ?? Brushes.MediumPurple,
            Child = new Grid
            {
                Children =
                {
                    new TextBlock { Text = "♪", FontSize = 34, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    artImg,
                },
            },
        };
        if (!string.IsNullOrWhiteSpace(clip.ImageUrl))
            _ = LoadImageIntoAsync(artImg, clip.ImageUrl, 192);

        var d = (int)clip.Duration;
        var metaLine = $"{clip.Artist}"
            + (clip.Model.Length > 0 ? $" · {clip.Model}" : "")
            + (d > 0 ? $" · {d / 60}:{d % 60:00}" : "")
            + (clip.CreatedAt.Length >= 10 ? $" · {clip.CreatedAt[..10]}" : "");

        var header = new Grid { ColumnDefinitions = new("Auto,*") };
        header.Children.Add(artBox);
        var infoStack = new StackPanel { Spacing = 6, Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock { Text = clip.Title, FontSize = 18, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        infoStack.Children.Add(new TextBlock { Text = metaLine, FontSize = 12, Opacity = 0.78 });
        if (!string.IsNullOrWhiteSpace(clip.Tags))
            infoStack.Children.Add(new TextBlock { Text = clip.Tags, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = TryGetBrush("AccentTextBrush") ?? Brushes.MediumPurple });
        Grid.SetColumn(infoStack, 1);
        header.Children.Add(infoStack);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);

        if (!string.IsNullOrWhiteSpace(clip.Prompt))
        {
            body.Children.Add(new TextBlock { Text = "Prompt", FontWeight = FontWeight.SemiBold, FontSize = 13 });
            body.Children.Add(new Border
            {
                Background = TryGetBrush("BgCardElevated") ?? Brushes.Transparent,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 8),
                Child = new TextBlock { Text = clip.Prompt, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
            });
        }

        if (!string.IsNullOrWhiteSpace(clip.Lyrics))
        {
            body.Children.Add(new TextBlock { Text = "Paroles", FontWeight = FontWeight.SemiBold, FontSize = 13 });
            body.Children.Add(new Border
            {
                Background = TryGetBrush("BgCardElevated") ?? Brushes.Transparent,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10),
                Child = new TextBlock { Text = clip.Lyrics, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
            });
        }

        var btnPlay = new Button { Content = "▶ Écouter" };
        var btnExp = new Button { Content = "Exporter cette piste" };
        btnExp.Classes.Add("accent");
        var btnClose = new Button { Content = "Fermer" };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Children = { btnPlay, btnExp, btnClose },
        };

        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(actions);
        root.Children.Add(new ScrollViewer { Content = body, MaxHeight = 420 });

        var dlg = new Window
        {
            Title = clip.Title,
            Width = 560,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = root,
        };
        btnPlay.Click += async (_, _) => await TogglePreviewAsync(clip);
        btnExp.Click += async (_, _) =>
        {
            dlg.Close();
            if (!_job.Running)
            {
                await RunJobAsync(ct => Jobs.RunExportAsync(new List<SunoApi.Clip> { clip }, _job, ct));
                UpdateFileControls();
            }
        };
        btnClose.Click += (_, _) => dlg.Close();
        await dlg.ShowDialog(this);
    }

    private async Task TogglePreviewAsync(SunoApi.Clip clip)
    {
        if (_previewingClipId == clip.Id && (AudioPreview.IsPlaying || _previewLoading))
        {
            StopPreview();
            return;
        }
        AudioPreview.Stop();
        _previewingClipId = clip.Id;
        _previewLoading = true;
        libJob.Text = $"Aperçu de « {clip.Title} »…";
        UpdateMiniPlayer();
        RenderClips();
        try
        {
            await Jobs.PreviewAsync(clip, Path.Combine(Path.GetTempPath(), "sunoexporter-cache"));
            libJob.Text = AudioPreview.IsPlaying ? $"Lecture : {clip.Title}" : "Aperçu terminé";
        }
        catch (Exception e) { libJob.Text = $"Aperçu impossible : {e.Message}"; }
        finally
        {
            _previewLoading = false;
            _previewingClipId = AudioPreview.IsPlaying ? clip.Id : "";
            UpdateMiniPlayer();
            RenderClips();
        }
    }

    private void ToggleAllClips()
    {
        var all = _visibleClips.Count > 0 && _visibleClips.All(clip => _selectedClips.Contains(clip.Id));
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
        await RunJobAsync(ct => Jobs.RunExportAsync(clips, _job, ct));
        UpdateFileControls();
        RenderClips();
    }

    // ---------- Fichiers ----------

    private void SetFileFilter(FileFilter filter)
    {
        _fileFilter = filter;
        UpdateFilterChips();
        RenderFilteredFiles();
    }

    private void UpdateFilterChips()
    {
        void StyleChip(Button b, bool active, string label)
        {
            b.Content = label;
            b.Classes.Remove("chip");
            b.Classes.Remove("chip-active");
            b.Classes.Add(active ? "chip-active" : "chip");
        }
        var total = _allFileEntries.Count;
        var sources = _allFileEntries.Count(e => e.Convertible);
        var mp3 = _allFileEntries.Count(e => e.Extension == ".mp3");
        var lyrics = _allFileEntries.Count(e => e.Extension is ".txt" or ".lrc");
        StyleChip(btnFilterAll, _fileFilter == FileFilter.All, $"Tous ({total})");
        StyleChip(btnFilterSources, _fileFilter == FileFilter.Sources, $"À convertir ({sources})");
        StyleChip(btnFilterMp3, _fileFilter == FileFilter.Mp3, $"MP3 ({mp3})");
        StyleChip(btnFilterLyrics, _fileFilter == FileFilter.Lyrics, $"Paroles ({lyrics})");
        tabFiles.Header = sources > 0 ? $"Fichiers ({sources})" : "Fichiers";
    }

    private void UpdateFileControls()
    {
        folderLabel.Text = Settings.Current.ExportFolder;
        _convertibleFiles.Clear();
        _allFileEntries.Clear();
        var dir = Settings.Current.ExportFolder;
        List<ExportFiles.Entry> entries;
        try { entries = ExportFiles.List(dir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            filesStatus.Text = "Impossible de lire ce dossier. Vérifie son emplacement et ses permissions.";
            _selectedFiles.Clear();
            fileList.Items.Clear();
            UpdateFilterChips();
            UpdateConvertButton();
            return;
        }
        _allFileEntries = entries;
        _convertibleFiles.AddRange(entries.Where(e => e.Convertible).Select(e => e.File.FullName));
        _selectedFiles.IntersectWith(_convertibleFiles);
        var totalSize = entries.Sum(e => e.File.Length);
        filesStatus.Text = entries.Count == 0
            ? "Aucun fichier exporté dans ce dossier."
            : $"{entries.Count} fichier(s) · {FormatSize(totalSize)} · {_convertibleFiles.Count} source(s) à convertir";
        UpdateFilterChips();
        RenderFilteredFiles();
        UpdateConvertButton();
    }

    private void RenderFilteredFiles()
    {
        fileList.Items.Clear();
        IEnumerable<ExportFiles.Entry> filtered = _fileFilter switch
        {
            FileFilter.Sources => _allFileEntries.Where(e => e.Convertible),
            FileFilter.Mp3 => _allFileEntries.Where(e => e.Extension == ".mp3"),
            FileFilter.Lyrics => _allFileEntries.Where(e => e.Extension is ".txt" or ".lrc"),
            _ => _allFileEntries,
        };

        foreach (var entry in filtered)
        {
            var f = entry.File;
            var ext = entry.Extension;
            var (badgeBgKey, badgeFgKey, badgeText, typeLabel) = ext switch
            {
                ".mp3" => ("SuccessBg", "SuccessFg", "MP3", "MP3 taggé"),
                ".txt" => ("InfoBg", "InfoFg", "TXT", "Sidecar & paroles"),
                ".lrc" => ("InfoBg", "InfoFg", "LRC", "Paroles synchronisées"),
                ".wav" => ("WarnBg", "WarnFg", "WAV", "Source WAV"),
                _ => ("WarnBg", "WarnFg", "M4A", "Source M4A"),
            };

            var rowGrid = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto") };

            if (entry.Convertible)
            {
                var check = new CheckBox
                {
                    IsChecked = _selectedFiles.Contains(f.FullName),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0),
                };
                check.IsCheckedChanged += (_, _) =>
                {
                    if (check.IsChecked == true) _selectedFiles.Add(f.FullName); else _selectedFiles.Remove(f.FullName);
                    UpdateConvertButton();
                };
                rowGrid.Children.Add(check);
            }
            else
            {
                rowGrid.Children.Add(new Border { Width = 30 });
            }

            var badge = new Border
            {
                Width = 44,
                Height = 32,
                CornerRadius = new CornerRadius(8),
                Background = TryGetBrush(badgeBgKey) ?? Brushes.DarkSlateGray,
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 11,
                    FontWeight = FontWeight.Bold,
                    Foreground = TryGetBrush(badgeFgKey) ?? Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
            Grid.SetColumn(badge, 1);
            rowGrid.Children.Add(badge);

            var infoCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            infoCol.Children.Add(new TextBlock
            {
                Text = f.Name,
                FontWeight = FontWeight.SemiBold,
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            infoCol.Children.Add(new TextBlock
            {
                Text = $"{typeLabel} · {FormatSize(f.Length)}",
                FontSize = 11,
                Opacity = 0.72,
            });
            Grid.SetColumn(infoCol, 2);
            rowGrid.Children.Add(infoCol);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

            if (ext is ".mp3" or ".m4a" or ".wav")
            {
                var playingThis = _previewingClipId == f.FullName && (AudioPreview.IsPlaying || _previewLoading);
                var listen = new Button
                {
                    Content = playingThis ? "■" : "▶",
                    Width = 32,
                    Height = 32,
                };
                listen.Classes.Add(playingThis ? "accent" : "icon-btn");
                ToolTip.SetTip(listen, playingThis ? "Arrêter" : "Écouter");
                listen.Click += async (_, _) => await ToggleLocalPreviewAsync(f.FullName);
                actions.Children.Add(listen);
            }

            if (ext == ".mp3")
            {
                var open = new Button { Content = "Révéler", FontSize = 12, Padding = new Thickness(10, 5) };
                open.Click += (_, _) => OpenInFolder(f.FullName);
                actions.Children.Add(open);
            }

            if (ext is ".txt" or ".lrc")
            {
                var view = new Button { Content = "Voir", FontSize = 12, Padding = new Thickness(10, 5) };
                view.Click += async (_, _) => await ShowSidecarViewerAsync(f);
                actions.Children.Add(view);
            }

            var del = new Button { Content = "✕", Width = 32, Height = 32 };
            del.Classes.Add("danger-subtle");
            ToolTip.SetTip(del, "Supprimer ce fichier");
            del.Click += async (_, _) => await ConfirmDeleteFileAsync(f);
            actions.Children.Add(del);

            Grid.SetColumn(actions, 3);
            rowGrid.Children.Add(actions);

            var card = new Border
            {
                Background = TryGetBrush("BgCard") ?? Brushes.Transparent,
                BorderBrush = TryGetBrush("BorderSubtle") ?? Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9),
                Margin = new Thickness(0, 3),
                Child = rowGrid,
            };
            fileList.Items.Add(card);
        }
    }

    private async Task ToggleLocalPreviewAsync(string fullPath)
    {
        if (_previewingClipId == fullPath && (AudioPreview.IsPlaying || _previewLoading))
        {
            StopPreview();
            return;
        }
        AudioPreview.Stop();
        _previewingClipId = fullPath;
        _previewLoading = true;
        UpdateMiniPlayer();
        RenderFilteredFiles();
        try
        {
            await Jobs.PreviewLocalAsync(fullPath, Path.Combine(Path.GetTempPath(), "sunoexporter-cache"));
        }
        catch (Exception e) { filesJob.Text = $"Lecture impossible : {e.Message}"; }
        finally
        {
            _previewLoading = false;
            _previewingClipId = AudioPreview.IsPlaying ? fullPath : "";
            UpdateMiniPlayer();
            RenderFilteredFiles();
        }
    }

    private async Task ShowSidecarViewerAsync(FileInfo file)
    {
        string content;
        try { content = await File.ReadAllTextAsync(file.FullName); }
        catch (Exception e) { filesJob.Text = e.Message; return; }

        var title = file.Name;
        var subtitle = "";
        var bodyText = content;
        if (file.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var meta = SidecarMeta.Parse(content);
                if (!string.IsNullOrWhiteSpace(meta.Title)) title = meta.Title;
                subtitle = $"{meta.Artist}" + (meta.Model.Length > 0 ? $" · {meta.Model}" : "")
                    + (meta.Tags.Length > 0 ? $" · {meta.Tags}" : "");
                if (!string.IsNullOrWhiteSpace(meta.Lyrics)) bodyText = meta.Lyrics;
            }
            catch { }
        }

        var ok = new Button { Content = "Fermer", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(subtitle))
            stack.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new Border
        {
            Background = TryGetBrush("BgCardElevated") ?? Brushes.Transparent,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10),
            Child = new TextBlock { Text = bodyText, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
        });

        var dock = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(ok, Dock.Bottom);
        ok.Margin = new Thickness(0, 12, 0, 0);
        dock.Children.Add(ok);
        dock.Children.Add(new ScrollViewer { Content = stack, MaxHeight = 460 });

        var dlg = new Window
        {
            Title = file.Name,
            Width = 540,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = dock,
        };
        ok.Click += (_, _) => dlg.Close();
        await dlg.ShowDialog(this);
    }

    private async Task ConfirmDeleteFileAsync(FileInfo file)
    {
        var btnCancel = new Button { Content = "Annuler", MinWidth = 84 };
        var btnConfirm = new Button { Content = "Supprimer", MinWidth = 96 };
        btnConfirm.Classes.Add("accent");

        var confirmed = false;
        var dlg = new Window
        {
            Title = "Supprimer le fichier ?",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = $"« {file.Name} » sera supprimé définitivement du dossier d'export.", TextWrapping = TextWrapping.Wrap },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { btnCancel, btnConfirm },
                    },
                },
            },
        };
        btnCancel.Click += (_, _) => dlg.Close();
        btnConfirm.Click += (_, _) => { confirmed = true; dlg.Close(); };
        await dlg.ShowDialog(this);

        if (confirmed)
        {
            if (_previewingClipId == file.FullName) StopPreview();
            try { File.Delete(file.FullName); } catch (Exception e) { filesJob.Text = e.Message; }
            UpdateFileControls();
        }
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
        await RunJobAsync(ct => Jobs.RunConvertAsync(files, _job, ct));
        UpdateFileControls();
    }

    private static string FormatSize(long b) => b switch
    {
        >= 1_000_000 => $"{b / 1_000_000.0:0.0} Mo",
        >= 1_000 => $"{b / 1_000} Ko",
        _ => $"{b} o",
    };

    private void OpenDirectory(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open", $"\"{dir}\"") { UseShellExecute = true });
            else
                Process.Start(new ProcessStartInfo("xdg-open", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch (Exception e) { filesJob.Text = $"Explorateur indisponible : {e.Message}"; }
    }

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

    private async Task RunJobAsync(Func<CancellationToken, Task> body)
    {
        _jobCts?.Dispose();
        _jobCts = new CancellationTokenSource();
        _job = new JobProgress { OnUi = p => Dispatcher.UIThread.Post(() => RenderJob(p)) };
        UpdateExportButton();
        UpdateConvertButton();
        try { await body(_jobCts.Token); }
        finally
        {
            _jobCts?.Dispose();
            _jobCts = null;
            UpdateExportButton();
            UpdateConvertButton();
        }
    }

    private void RenderJob(JobProgress p)
    {
        globalJobBanner.IsVisible = p.Running;
        var text = tabs.SelectedIndex == 0 ? libJob : filesJob;
        libProgress.IsVisible = false;
        filesProgress.IsVisible = false;

        if (p.Running)
        {
            globalJobProgress.IsIndeterminate = false;
            globalJobProgress.Maximum = Math.Max(1, p.Total);
            globalJobProgress.Value = p.Current + 1;
            globalJobTitle.Text = p.Message;
            globalJobCount.Text = p.Total > 0 ? $"{Math.Min(p.Current + 1, p.Total)} / {p.Total}" : "";
            text.Text = "";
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
        UpdateExportButton();
        UpdateConvertButton();
    }

    private async Task ShowDialog(JobProgress p)
    {
        var body = p.Errors.Count == 0 ? "Traitement terminé sans aucune erreur." : string.Join("\n", p.Errors).Truncate(1200);
        var ok = new Button { Content = "OK", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90 };
        ok.Classes.Add("accent");
        var dlg = new Window
        {
            Title = p.Message,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = p.Message, FontSize = 16, FontWeight = FontWeight.Bold },
                    new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
                    ok,
                },
            },
            SizeToContent = SizeToContent.Height,
            Width = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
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
            var value = Clipboard == null ? null : await Clipboard.TryGetTextAsync();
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
        StopPreview();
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

        var (statusLabel, pillLabel, dotColor) = (session, expired, _sessionRejected, _sessionVerified) switch
        {
            (null, _, _, _) => ("Non connecté", "Non connecté", "#A69EC2"),
            (_, true, _, _) => ("Session expirée", "Expirée", "#FBBF24"),
            (_, _, true, _) => ("Session refusée par Suno", "Refusée", "#F87171"),
            (_, _, _, true) => ("Connecté à Suno", "Connecté", "#34D399"),
            _ => ("Session enregistrée — en attente de vérification", "En attente…", "#A78BFA"),
        };

        sessionStatus.Text = statusLabel;
        headerStatusText.Text = pillLabel;
        statusDot.Fill = new SolidColorBrush(Color.Parse(dotColor));
        btnLogout.IsEnabled = session != null && !_checkingSession;
        btnAccount.IsVisible = session == null || expired || _sessionRejected;
    }

    private void SaveSettings()
    {
        if (_initializingSettings) return;
        var s = Settings.Current;
        var folder = folderBox.Text?.Trim();
        if (!string.IsNullOrEmpty(folder)) s.ExportFolder = folder!;
        s.NamePattern = patternBox.SelectedIndex switch { 1 => "title", 2 => "artist_title", _ => "title_artist" };
        s.DeleteSourcesAfterConvert = deleteSourcesCheck.IsChecked == true;
        s.Save();
        folderLabel.Text = s.ExportFolder;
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
