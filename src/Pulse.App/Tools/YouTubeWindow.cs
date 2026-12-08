#pragma warning disable WPF0001 // ThemeMode (the built-in Fluent theme) is marked experimental in .NET 9/10
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Core.Security;
using Pulse.Core.Settings;
using Pulse.Core.Tools.YouTube;
using Pulse.Sensors;

namespace Pulse.App.Tools;

/// <summary>
/// The video downloader (YouTube, TikTok, Instagram and whatever else yt-dlp knows): paste a
/// link, choose video (MP4) or audio only (MP3), download. The
/// downloads run in <see cref="YouTubeDownloader"/>, so closing the window does not stop them
/// (the toolbar icon shows the progress, and a notification says when one is ready).
/// </summary>
internal sealed class YouTubeWindow : Window
{
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    private static readonly (VideoQuality Value, string Text)[] Qualities =
    [
        (VideoQuality.Mp4Best, "MP4, legjobb (legfeljebb 1080p)"),
        (VideoQuality.Mp4720, "MP4, 720p"),
        (VideoQuality.Mp4480, "MP4, 480p"),
        (VideoQuality.Original, "Eredeti minőség (akár 4K, MKV)"),
    ];

    private readonly SettingsStore _store;
    private readonly YouTubeDownloader _downloader;
    private readonly YtDlpInstaller _installer;
    private readonly SecretStore? _secrets;
    private readonly TextBlock _instagram, _instagramHelp;
    private readonly Button _instagramRemove;
    private readonly TextBox _url;
    private readonly RadioButton _video, _audio;
    private readonly ComboBox _quality;
    private readonly TextBlock _folder, _hint, _tools, _empty;
    private readonly Button _download, _update;
    private readonly StackPanel _list = new();
    private readonly Dictionary<long, JobRow> _rows = [];
    private int _scheduled;

    /// <param name="secrets">Where the Instagram login is kept; null hides the login row.</param>
    public YouTubeWindow(SettingsStore store, YouTubeDownloader downloader, SecretStore? secrets)
    {
        _store = store;
        _downloader = downloader;
        _installer = downloader.Installer;
        _secrets = secrets;
        ThemeMode = store.Current.Theme switch
        {
            ThemeChoice.Light => ThemeMode.Light,
            ThemeChoice.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        Title = "Pulse – Videóletöltő";
        Width = 580;
        Height = 720;
        MinWidth = 460;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Pulse.ico")); }
        catch (Exception ex) { Log.Warn($"YouTube window icon: {ex.Message}"); }

        var settings = store.Current.YouTube;

        // ---- the link and the choices ----
        var linkLabel = Text("A videó linkje", 13, FontWeights.SemiBold);
        var sites = Secondary("YouTube, TikTok vagy Instagram (Reels, poszt); sok más oldal linkje is működhet.");
        sites.Margin = new Thickness(0, 2, 0, 0);
        _url = new TextBox { FontSize = 14, Margin = new Thickness(0, 6, 0, 0) };
        _url.TextChanged += (_, _) => UpdateButton();
        _url.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _download!.IsEnabled)
            {
                e.Handled = true;
                StartDownload();
            }
        };

        _video = new RadioButton { Content = "Videó", GroupName = "kind", Margin = new Thickness(0, 0, 18, 0), IsChecked = settings.Kind == DownloadKind.Video };
        _audio = new RadioButton { Content = "Csak hang (MP3)", GroupName = "kind", IsChecked = settings.Kind == DownloadKind.Audio };
        _video.Checked += (_, _) => KindChanged();
        _audio.Checked += (_, _) => KindChanged();
        var kinds = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        kinds.Children.Add(_video);
        kinds.Children.Add(_audio);

        _quality = new ComboBox { MinWidth = 280, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var (_, text) in Qualities) _quality.Items.Add(text);
        _quality.SelectedIndex = Math.Max(0, Array.FindIndex(Qualities, q => q.Value == settings.Quality));
        _quality.SelectionChanged += (_, _) =>
        {
            if (_quality.SelectedIndex >= 0)
                _store.Update(s => s with { YouTube = s.YouTube with { Quality = Qualities[_quality.SelectedIndex].Value } });
        };

        _folder = Secondary("");
        _folder.VerticalAlignment = VerticalAlignment.Center;
        _folder.TextTrimming = TextTrimming.CharacterEllipsis;
        _folder.TextWrapping = TextWrapping.NoWrap;
        var change = Button("Módosítás…", ChooseFolder);
        change.Margin = new Thickness(10, 0, 0, 0);
        var folderRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(change, Dock.Right);
        folderRow.Children.Add(change);
        var folderLabel = Secondary("Mentés ide: ");
        folderLabel.VerticalAlignment = VerticalAlignment.Center;
        folderLabel.Margin = new Thickness(0);
        DockPanel.SetDock(folderLabel, Dock.Left);
        folderRow.Children.Add(folderLabel);
        folderRow.Children.Add(_folder);

        // ---- the Instagram login (cookies exported from the browser) ----
        _instagram = Secondary("");
        _instagram.VerticalAlignment = VerticalAlignment.Center;
        _instagram.Margin = new Thickness(0);
        var instagramLoad = Button("cookies.txt betöltése…", ImportInstagramCookies);
        instagramLoad.Margin = new Thickness(10, 0, 0, 0);
        _instagramRemove = Button("Eltávolítás", RemoveInstagramCookies);
        _instagramRemove.Margin = new Thickness(6, 0, 0, 0);
        _instagramRemove.ToolTip = "A Pulse elfelejti a betöltött sütiket (az Instagramon nem jelentkeztet ki).";
        var instagramButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        instagramButtons.Children.Add(instagramLoad);
        instagramButtons.Children.Add(_instagramRemove);
        var instagramRow = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(instagramButtons, Dock.Right);
        instagramRow.Children.Add(instagramButtons);
        instagramRow.Children.Add(_instagram);
        _instagramHelp = Secondary(
            "Bejelentkezés: jelentkezz be az Instagramra a böngésződben, egy cookies.txt-exportáló bővítménnyel (olyannal, amely helyben ment) " +
            "mentsd le az instagram.com sütijeit, majd töltsd be itt. A Pulse csak az instagram.com sütijeit tartja meg, titkosítva, és csak " +
            "Instagram-letöltéshez adja át a yt-dlp-nek. A letöltés így a fiókodat használja; sok letöltésnél az Instagram korlátozhatja.");
        _instagramHelp.Margin = new Thickness(0, 4, 0, 0);
        if (secrets is null) instagramRow.Visibility = _instagramHelp.Visibility = Visibility.Collapsed;

        _hint = Secondary("");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
        _hint.Margin = new Thickness(0, 10, 0, 0);

        _download = new Button { Content = "Letöltés", Padding = new Thickness(22, 6, 22, 7), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        _download.SetResourceReference(StyleProperty, "AccentButtonStyle");
        _download.Click += (_, _) => StartDownload();

        var input = new StackPanel();
        input.Children.Add(linkLabel);
        input.Children.Add(sites);
        input.Children.Add(_url);
        input.Children.Add(kinds);
        input.Children.Add(_quality);
        input.Children.Add(folderRow);
        input.Children.Add(instagramRow);
        input.Children.Add(_instagramHelp);
        input.Children.Add(_hint);
        input.Children.Add(_download);

        // ---- the downloads ----
        var listTitle = Text("Letöltések", 13, FontWeights.SemiBold);
        listTitle.VerticalAlignment = VerticalAlignment.Center;
        var clear = Button("Befejezettek törlése a listáról", () => _downloader.ClearFinished());
        var listHeader = new DockPanel { Margin = new Thickness(2, 18, 0, 8) };
        DockPanel.SetDock(clear, Dock.Right);
        listHeader.Children.Add(clear);
        listHeader.Children.Add(listTitle);
        _empty = Secondary("Még nincs letöltés. A kész fájlok a fenti mappába kerülnek; a Pulse bezárásakor ez a lista törlődik.");
        _empty.Margin = new Thickness(2, 0, 0, 0);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel { Children = { _empty, _list } },
        };

        // ---- yt-dlp, FFmpeg, runtime ----
        _tools = Secondary("");
        _tools.VerticalAlignment = VerticalAlignment.Center;
        _update = Button("Frissítés keresése", () => _ = _installer.EnsureCurrentAsync(force: true, mayReplace: () => !_downloader.IsRunning));
        var footer = new DockPanel { Margin = new Thickness(2, 10, 0, 0) };
        DockPanel.SetDock(_update, Dock.Right);
        footer.Children.Add(_update);
        footer.Children.Add(_tools);

        var root = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var card = Card(input);
        Grid.SetRow(card, 0);
        Grid.SetRow(listHeader, 1);
        Grid.SetRow(scroll, 2);
        Grid.SetRow(footer, 3);
        root.Children.Add(card);
        root.Children.Add(listHeader);
        root.Children.Add(scroll);
        root.Children.Add(footer);
        Content = root;

        _downloader.Changed += OnChanged;
        _installer.Changed += OnChanged;
        _store.Changed += OnSettingsChanged;
        Closed += (_, _) =>
        {
            _downloader.Changed -= OnChanged;
            _installer.Changed -= OnChanged;
            _store.Changed -= OnSettingsChanged;
        };
        Activated += (_, _) => FillFromClipboard();
        Loaded += (_, _) =>
        {
            _url.Focus();
            // First use: download yt-dlp; later: at most a daily update check.
            _ = _installer.EnsureCurrentAsync(force: false, mayReplace: () => !_downloader.IsRunning);
        };

        ShowFolder();
        ShowInstagram();
        KindChanged();
        Refresh();
    }

    private void ShowInstagram()
    {
        if (_secrets is null) return;
        var login = InstagramCookies.Parse(_secrets.Get(SecretStore.InstagramCookies));
        bool expired = login?.SessionExpires is { } until && until < DateTimeOffset.Now;
        _instagram.Text = login switch
        {
            null => "Instagram: nincs bejelentkezés (sok Reel így nem tölthető le, vagy hang nélkül jönne).",
            { HasSession: false } => "Instagram: a betöltött sütikben nincs bejelentkezés.",
            { SessionExpires: { } e } when expired => $"Instagram: a bejelentkezés lejárt ({e.LocalDateTime:yyyy. MM. dd.}), tölts be újat.",
            { SessionExpires: { } e } => $"Instagram: bejelentkezve (lejár: {e.LocalDateTime:yyyy. MM. dd.}).",
            _ => "Instagram: bejelentkezve.",
        };
        _instagramRemove.Visibility = login is null ? Visibility.Collapsed : Visibility.Visible;
        _instagramHelp.Visibility = login is { HasSession: true } && !expired ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Reads a cookies.txt the user exported, keeps the instagram.com cookies only (encrypted, in
    /// the secret store) and offers to delete the file, which holds the login in plain text.
    /// </summary>
    private void ImportInstagramCookies()
    {
        if (_secrets is null) return;
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Az Instagram sütijei (cookies.txt)",
            Filter = "Süti-fájl (*.txt)|*.txt|Minden fájl (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true) return;
        string path = dialog.FileName;

        InstagramLogin? login;
        try
        {
            if (new FileInfo(path).Length > 5_000_000)
            {
                Warn("Ez a fájl túl nagy egy cookies.txt-hez.");
                return;
            }
            login = InstagramCookies.Parse(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            Warn($"Nem sikerült beolvasni: {ex.Message}");
            return;
        }
        if (login is null)
        {
            Warn("Ebben a fájlban nincs instagram.com-süti. Cookies.txt (Netscape) formátumú export kell, amelyben az instagram.com sütijei is benne vannak.");
            return;
        }
        if (!login.HasSession)
        {
            Warn("Ebben a fájlban nincs bejelentkezett Instagram-munkamenet (sessionid süti). Jelentkezz be az Instagramra a böngésződben, és exportáld újra.");
            return;
        }

        _secrets.Set(SecretStore.InstagramCookies, login.Text);
        Log.Info($"Downloader: Instagram login imported ({login.Count} cookies)");
        ShowInstagram();

        var answer = MessageBox.Show(this,
            $"Az Instagram-bejelentkezés betöltve ({login.Count} süti); a Pulse titkosítva tárolja.\n\n" +
            $"A(z) {Path.GetFileName(path)} fájlban a bejelentkezésed titkosítatlanul van, és más oldalak sütijei is lehetnek benne. Törlöm véglegesen?",
            "Pulse", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        try
        {
            File.Delete(path);
            Log.Info("Downloader: the imported cookies file was deleted");
        }
        catch (Exception ex)
        {
            Warn($"Nem sikerült törölni: {ex.Message}");
        }
    }

    private void RemoveInstagramCookies()
    {
        _secrets?.Set(SecretStore.InstagramCookies, null);
        Log.Info("Downloader: Instagram login removed");
        ShowInstagram();
    }

    private void Warn(string text) => MessageBox.Show(this, text, "Pulse", MessageBoxButton.OK, MessageBoxImage.Warning);

    /// <summary>Puts a link into the link box (control pipe, or a link handed over).</summary>
    public void SetLink(string url)
    {
        _url.Text = url.Trim();
        _url.CaretIndex = _url.Text.Length;
    }

    private DownloadKind Kind => _audio.IsChecked == true ? DownloadKind.Audio : DownloadKind.Video;

    private string Folder => _store.Current.YouTube.Folder is { } f && Directory.Exists(f) ? f : KnownFolders.Downloads;

    private void KindChanged()
    {
        _quality.Visibility = Kind == DownloadKind.Video ? Visibility.Visible : Visibility.Collapsed;
        if (_store.Current.YouTube.Kind != Kind) _store.Update(s => s with { YouTube = s.YouTube with { Kind = Kind } });
        Refresh();
    }

    /// <summary>A video link (YouTube, TikTok, Instagram) on the clipboard fills the empty link box (nothing is pasted over what is typed).</summary>
    private void FillFromClipboard()
    {
        if (_url.Text.Length > 0) return;
        string? text = null;
        try { if (Clipboard.ContainsText()) text = Clipboard.GetText(); }
        catch (Exception ex) { Log.Debug($"YouTube window: clipboard busy ({ex.Message})"); }
        if (VideoLinks.FindVideo(text) is { } link)
        {
            _url.Text = link;
            _url.SelectAll();
        }
    }

    private void UpdateButton() =>
        _download.IsEnabled = VideoLinks.IsWebLink(_url.Text) && !(Kind == DownloadKind.Audio && _installer.KnownPaths is { FfmpegDirectory: null });

    private void StartDownload()
    {
        string url = _url.Text.Trim();
        if (!VideoLinks.IsWebLink(url)) return;
        var quality = _quality.SelectedIndex >= 0 ? Qualities[_quality.SelectedIndex].Value : VideoQuality.Mp4Best;
        _downloader.Enqueue(new DownloadRequest(url, Kind, quality, Folder));
        _url.Clear();
        _url.Focus();
    }

    private void ChooseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Hová mentse a letöltéseket?", InitialDirectory = Folder };
        if (dialog.ShowDialog(this) != true) return;
        string chosen = dialog.FolderName;
        _store.Update(s => s with
        {
            YouTube = s.YouTube with { Folder = string.Equals(chosen, KnownFolders.Downloads, StringComparison.OrdinalIgnoreCase) ? null : chosen },
        });
        ShowFolder();
    }

    private void ShowFolder()
    {
        _folder.Text = Folder;
        _folder.ToolTip = Folder;
    }

    /// <summary>The folder may also change elsewhere (control pipe, a folder that was removed).</summary>
    private void OnSettingsChanged(PulseSettings old, PulseSettings now)
    {
        if (old.YouTube.Folder != now.YouTube.Folder) Dispatcher.BeginInvoke(ShowFolder);
    }

    /// <summary>Any thread, many times a second during a download: one refresh per dispatcher turn.</summary>
    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                Refresh();
            }, DispatcherPriority.Background);
    }

    private void Refresh()
    {
        // Rows: update in place, so the buttons do not jump under the mouse.
        var jobs = _downloader.Jobs;
        foreach (var gone in _rows.Keys.Except(jobs.Select(j => j.Id)).ToList())
        {
            _list.Children.Remove(_rows[gone].Element);
            _rows.Remove(gone);
        }
        for (int i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            if (!_rows.TryGetValue(job.Id, out var row))
            {
                row = new JobRow(this, job.Id);
                _rows[job.Id] = row;
            }
            if (_list.Children.IndexOf(row.Element) != i)
            {
                _list.Children.Remove(row.Element);
                _list.Children.Insert(i, row.Element);
            }
            row.Update(job);
        }
        _empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Tools line and warnings.
        var paths = _installer.KnownPaths;
        if (paths is null) _installer.DiscoverInBackground(); // raises Changed when done
        var parts = new List<string> { _installer.Status };
        if (paths is not null)
        {
            parts.Add(paths.FfmpegDirectory is null ? "nincs FFmpeg" : "FFmpeg");
            parts.Add(paths.JsRuntime switch
            {
                null => "nincs JavaScript-futtató",
                { } js when js.StartsWith("deno:", StringComparison.Ordinal) => "Deno",
                _ => "Node.js",
            });
        }
        _tools.Text = string.Join(" · ", parts);
        _update.IsEnabled = !_installer.Busy;

        var hints = new List<string>();
        if (paths is { FfmpegDirectory: null })
            hints.Add("Nem találom az FFmpeg-et: MP3 nem készülhet, videóból pedig csak a kész, kis felbontású változat tölthető le.");
        if (paths is { JsRuntime: null })
            hints.Add("Nincs JavaScript-futtató (Node.js 22+ vagy Deno): a YouTube-videók egy része vagy egyes formátumai nem tölthetők le.");
        _hint.Text = string.Join(" ", hints);
        _hint.Visibility = hints.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton();
    }

    // ---- one download in the list ----------------------------------------------------------

    private sealed class JobRow
    {
        private readonly YouTubeWindow _owner;
        private readonly long _id;
        private readonly TextBlock _icon, _title, _status;
        private readonly ProgressBar _bar;
        private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        private JobStatus? _shownStatus;

        public JobRow(YouTubeWindow owner, long id)
        {
            _owner = owner;
            _id = id;
            _icon = new TextBlock { FontFamily = new FontFamily(IconFont), FontSize = 18, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top };
            _icon.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            _title = Text("", 13.5, FontWeights.Normal);
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            _title.TextWrapping = TextWrapping.NoWrap;
            _status = Secondary("");
            _bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 8, 0, 2) };

            var texts = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
            texts.Children.Add(_title);
            texts.Children.Add(_status);
            texts.Children.Add(_bar);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(texts, 1);
            Grid.SetColumn(_buttons, 2);
            grid.Children.Add(_icon);
            grid.Children.Add(texts);
            grid.Children.Add(_buttons);
            Element = Card(grid, new Thickness(14, 10, 10, 10));
        }

        public Border Element { get; }

        public void Update(DownloadJob job)
        {
            _icon.Text = job.Request.Kind == DownloadKind.Audio ? "\uE8D6" : "\uE714"; // music note, video
            _title.Text = job.DisplayTitle;
            _title.ToolTip = job.Title is null ? job.Request.Url : $"{job.Title}\n{job.Request.Url}";
            _status.Text = StatusLine(job);
            _status.SetResourceReference(TextBlock.ForegroundProperty, job.Status == JobStatus.Failed ? "SystemFillColorCriticalBrush" : "TextFillColorSecondaryBrush");
            _bar.Visibility = job.IsFinished ? Visibility.Collapsed : Visibility.Visible;
            // Looking the video up and the steps after the download (MP3 conversion, merging) report no
            // progress: the bar moves anyway, so it does not look stuck.
            _bar.IsIndeterminate = job.Status is JobStatus.Processing or JobStatus.Starting ||
                                   (job.Status == JobStatus.Downloading && job.Progress == 0);
            _bar.Value = job.Progress;
            if (_shownStatus != job.Status)
            {
                _shownStatus = job.Status;
                BuildButtons(job);
            }
        }

        private void BuildButtons(DownloadJob job)
        {
            _buttons.Children.Clear();
            var d = _owner._downloader;
            switch (job.Status)
            {
                case JobStatus.Done:
                    if (job.FilePath is { } file)
                    {
                        _buttons.Children.Add(Button("Megnyitás", () => Open(file)));
                        _buttons.Children.Add(IconButton("\uE838", "Megjelenítés a mappában", () => ShowInFolder(file)));
                    }
                    _buttons.Children.Add(IconButton("\uE711", "Eltávolítás a listáról (a fájl megmarad)", () => d.Remove(_id)));
                    break;
                case JobStatus.Failed:
                case JobStatus.Canceled:
                    _buttons.Children.Add(Button("Újra", () => d.Retry(_id)));
                    _buttons.Children.Add(IconButton("\uE711", "Eltávolítás a listáról", () => d.Remove(_id)));
                    break;
                default:
                    _buttons.Children.Add(IconButton("\uE711", "Mégse", () => d.Cancel(_id)));
                    break;
            }
            foreach (FrameworkElement b in _buttons.Children) b.Margin = new Thickness(6, 0, 0, 0);
        }

        private static string StatusLine(DownloadJob job)
        {
            string kind = job.Request.Kind == DownloadKind.Audio ? "MP3" : job.Request.Quality == VideoQuality.Original ? "videó" : "MP4";
            switch (job.Status)
            {
                case JobStatus.Queued: return $"Várakozik · {kind}";
                case JobStatus.Starting: return "Indul…";
                case JobStatus.Done:
                    return string.Join(" · ", new[] { "Kész", job.FileBytes is { } b ? Format.Bytes(b) : null, kind }.Where(x => x is not null));
                case JobStatus.Failed: return "Hiba: " + (job.Error ?? "ismeretlen");
                case JobStatus.Canceled: return "Megszakítva";
                case JobStatus.Processing: return job.Stage + "…";
                default:
                    var parts = new List<string> { job.Stage };
                    if (job.StagePercent is { } p) parts.Add($"{p:0}%");
                    if (job.BytesPerSecond is { } s && s > 0) parts.Add(Format.Rate(s));
                    if (job.EtaSeconds is { } eta && eta > 0) parts.Add("még " + (eta >= 3600 ? TimeSpan.FromSeconds(eta).ToString(@"h\:mm\:ss") : TimeSpan.FromSeconds(eta).ToString(@"m\:ss")));
                    return string.Join(" · ", parts);
            }
        }

        private static void Open(string file)
        {
            try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Warn($"YouTube: could not open {file}: {ex.Message}"); }
        }
    }

    /// <summary>Explorer with the file selected.</summary>
    public static void ShowInFolder(string file)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"YouTube: could not show {file}: {ex.Message}"); }
    }

    // ---- building blocks (the settings window's look) ---------------------------------------

    private static Border Card(UIElement child, Thickness? padding = null)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = padding ?? new Thickness(18, 14, 18, 16),
            Margin = new Thickness(0, 0, 0, 4),
            Child = child,
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private static TextBlock Text(string text, double size, FontWeight weight)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        return t;
    }

    private static TextBlock Secondary(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        return t;
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 5) };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button IconButton(string glyph, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 12 },
            Padding = new Thickness(9, 7, 9, 7),
            ToolTip = tip,
        };
        b.Click += (_, _) => click();
        return b;
    }
}
