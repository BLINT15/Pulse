#pragma warning disable WPF0001 // ThemeMode (the built-in Fluent theme) is marked experimental in .NET 9/10
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.App.Services;
using Pulse.Core;
using Pulse.Core.Dates;
using Pulse.Core.Input;
using Pulse.Core.Settings;
using Pulse.Core.Timers;
using Pulse.Media.Audio;
using Pulse.Taskbar;

namespace Pulse.App.Settings;

/// <summary>What the settings window works with.</summary>
internal sealed record SettingsServices(
    SettingsStore Store,
    AudioDevices Audio,
    Func<IReadOnlyList<TaskbarStatus>> Taskbars,
    Action<bool> SuspendHotkeys,
    Func<string?> MicHotkeyProblem,
    Action<LockKey> PreviewLockKey,
    Action OpenLogs,
    Action ShowDeveloperWindow,
    Action TestAlert,
    UpdateService? Updates,
    Action RestartForUpdate,
    HomeAssistantBridge? HomeAssistant,
    Pulse.Core.Security.SecretStore? Secrets,
    Action TestNotification,
    Pulse.Core.Home.HomeService? Home,
    Func<int, string?> HomeHotkeyProblem);

/// <summary>
/// Pulse's settings, in the look of Windows 11 Settings (the built-in Fluent theme, Mica).
/// Every change applies and is saved at once; there is no OK / Cancel.
/// </summary>
internal sealed partial class SettingsWindow : Window
{
    private const string IconFont = "Segoe Fluent Icons, Segoe MDL2 Assets";

    /// <summary>Index of the "Hang" page (the audio panel's settings button opens it).</summary>
    public const int AudioPage = 4;

    public const int AlertsPage = 5;
    public const int PomodoroPage = 6;
    public const int TimerPage = 7;
    public const int CountdownPage = 8;
    public const int ClipboardPage = 9;
    public const int HomeAssistantPage = 10;
    public const int HomePage = 11;

    private readonly SettingsServices _services;
    private readonly ListBox _nav = new();
    private readonly ContentControl _page = new();
    private readonly ScrollViewer _scroll;
    private readonly List<(string Glyph, string Title, Func<UIElement> Build)> _pages;
    private bool _changing;

    public SettingsWindow(SettingsServices services)
    {
        _services = services;
        ApplyTheme();
        Title = "Pulse – beállítások";
        Width = 920;
        Height = 680;
        MinWidth = 680;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/Pulse.ico")); }
        catch (Exception ex) { Log.Warn($"Settings window icon: {ex.Message}"); }

        _pages =
        [
            ("\uE713", "Általános", BuildGeneral),
            ("\uE75B", "Tálca-widgetek", BuildTaskbar),
            ("\uE8D6", "Média", BuildMedia),
            ("\uE765", "Billentyűjelző", BuildKeys),
            ("\uE767", "Hang", BuildAudio),
            ("\uEA8F", "Riasztások", BuildAlerts),
            ("\uE916", "Pomodoro", BuildPomodoro),
            ("\uE121", "Időzítő", BuildTimer),
            ("\uEC92", "Visszaszámláló", BuildCountdown),
            ("\uE77F", "Vágólap", BuildClipboard),
            ("\uE80F", "Home Assistant", BuildHomeAssistant),
            ("\uEA80", "Otthon", BuildHome),
            ("\uE946", "Névjegy és napló", BuildAbout),
        ];

        // Left: app name and the page list.
        var appName = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16, 14, 16, 18) };
        appName.Children.Add(new Image
        {
            Source = Icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        appName.Children.Add(Text("Pulse", 14, FontWeights.SemiBold));
        foreach (var (glyph, title, _) in _pages)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 2, 4, 2) };
            item.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 16,
                Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center,
            });
            item.Children.Add(new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            _nav.Items.Add(new ListBoxItem { Content = item, Padding = new Thickness(10, 7, 10, 7) });
        }
        _nav.Background = Brushes.Transparent;
        _nav.BorderThickness = new Thickness(0);
        _nav.Margin = new Thickness(8, 0, 8, 8);
        _nav.SelectionChanged += (_, _) => ShowPage();
        var left = new DockPanel();
        DockPanel.SetDock(appName, Dock.Top);
        left.Children.Add(appName);
        left.Children.Add(_nav);

        // Right: page title and content.
        _scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Border { Padding = new Thickness(28, 20, 32, 28), MaxWidth = 900, Child = _page, HorizontalAlignment = HorizontalAlignment.Stretch },
        };

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.Children.Add(left);
        Grid.SetColumn(_scroll, 1);
        root.Children.Add(_scroll);
        Content = root;

        _services.Store.Changed += OnStoreChanged;
        Closed += (_, _) =>
        {
            _services.Store.Changed -= OnStoreChanged;
            _services.SuspendHotkeys(false);
        };
        _nav.SelectedIndex = 0;
    }

    /// <summary>Opens the given page (index into the page list).</summary>
    public void ShowPage(int index)
    {
        if (index >= 0 && index < _pages.Count) _nav.SelectedIndex = index;
    }

    /// <param name="keepScroll">Rebuild the page in place (a change on it altered other controls).</param>
    private void ShowPage(bool keepScroll = false)
    {
        double offset = _scroll.VerticalOffset;
        int index = Math.Max(0, _nav.SelectedIndex);
        var (_, title, build) = _pages[index];
        var page = new StackPanel();
        var header = Text(title, 28, FontWeights.SemiBold);
        header.Margin = new Thickness(0, 0, 0, 18);
        page.Children.Add(header);
        try { page.Children.Add(build()); }
        catch (Exception ex)
        {
            Log.Error($"Settings page '{title}' failed", ex);
            page.Children.Add(Note($"Ez az oldal nem töltődött be: {ex.Message}", critical: true));
        }
        // A control on the old page may still hold the mouse: the picker list during its double
        // click, an open combo box. Taking the page away under it throws inside WPF (the list
        // auto-scrolls its detached panel), so let go of the mouse first.
        if (Mouse.Captured is Visual held && _page.Content is Visual old && old.IsAncestorOf(held))
            Mouse.Capture(null);
        _page.Content = page;
        if (keepScroll)
            Dispatcher.BeginInvoke(() => _scroll.ScrollToVerticalOffset(offset), System.Windows.Threading.DispatcherPriority.Loaded);
        else
            _scroll.ScrollToTop();
    }

    /// <summary>A change from elsewhere (control pipe): show it, unless it came from this window.</summary>
    private void OnStoreChanged(PulseSettings old, PulseSettings now)
    {
        if (_changing) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (now.Theme != old.Theme) ApplyTheme();
            ShowPage(keepScroll: true);
        });
    }

    private void Change(Func<PulseSettings, PulseSettings> change)
    {
        _changing = true;
        try { _services.Store.Update(change); }
        catch (Exception ex) { Log.Error("Settings: change failed", ex); }
        finally { _changing = false; }
    }

    private PulseSettings Current => _services.Store.Current;

    private void ApplyTheme() => ThemeMode = Current.Theme switch
    {
        ThemeChoice.Light => ThemeMode.Light,
        ThemeChoice.Dark => ThemeMode.Dark,
        _ => ThemeMode.System,
    };

    // ---- pages ---------------------------------------------------------------------------

    private UIElement BuildGeneral()
    {
        var panel = new StackPanel();

        var autostart = Autostart.Read();
        bool here = autostart.Enabled && !autostart.PointsElsewhere;
        var startSwitch = Switch(here, on =>
        {
            try
            {
                if (on) Autostart.Enable();
                else Autostart.Disable();
            }
            catch (Exception ex)
            {
                Log.Error("Autostart: change failed", ex);
                MessageBox.Show(this, $"Nem sikerült módosítani: {ex.Message}", "Pulse", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            ShowPage();
        });
        string? startNote = autostart switch
        {
            { DisabledInTaskManager: true } => "A Feladatkezelő „Indítási alkalmazások” listájában ki van kapcsolva. Itt bekapcsolva újra engedélyezed.",
            { PointsElsewhere: true, Path: { } other } => $"Most egy másik Pulse indul a Windows-zal:\n{other}\nBekapcsolva ez a példány indul helyette.",
            _ => null,
        };
        panel.Children.Add(Card("\uE7E8", "Indítás a Windows-zal", "A Pulse bejelentkezéskor magától elindul.", startSwitch, startNote));

        panel.Children.Add(Group("Megjelenés"));
        panel.Children.Add(Card("\uE706", "Téma", "A panelek és ez az ablak. A tálcawidgetek mindig a tálca színéhez igazodnak.",
            Choice([(ThemeChoice.System, "A Windows szerint"), (ThemeChoice.Light, "Világos"), (ThemeChoice.Dark, "Sötét")], Current.Theme,
                v =>
                {
                    Change(s => s with { Theme = v });
                    ApplyTheme();
                })));
        panel.Children.Add(Card("\uE790", "Kiemelőszín", "A terhelést mutató sávok és grafikonok színe; magas terhelésnél sárga, majd piros. " +
                                                  "A Windows színét a Pulse szükség szerint világosítja vagy sötétíti, hogy olvasható maradjon.",
            Choice([(AccentChoice.Pulse, "Pulse-kék"), (AccentChoice.Windows, "A Windows kiemelőszíne")], Current.Accent,
                v => Change(s => s with { Accent = v }))));

        panel.Children.Add(Group("Rendszerfigyelés"));
        panel.Children.Add(Card("\uE9D9", "Frissítés gyakorisága", "Milyen sűrűn mérje a Pulse a processzort, a memóriát, a hálózatot és a többit. Nyitott panel mellett mindig másodpercenként.",
            Choice([(1, "Másodpercenként"), (2, "2 másodpercenként"), (5, "5 másodpercenként")], Current.SensorIntervalSeconds,
                v => Change(s => s with { SensorIntervalSeconds = v }))));
        panel.Children.Add(Card("\uE950", "Processzorterhelés", "A Feladatkezelő a „kihasználtságot” mutatja (frekvenciával súlyozva); a „processzoridő” a régi, idő alapú érték.",
            Choice([("utility", "Kihasználtság (mint a Feladatkezelő)"), ("time", "Processzoridő")], Current.CpuMetric,
                v => Change(s => s with { CpuMetric = v }))));
        panel.Children.Add(Card("\uE7FC", "Takarékos mód játék közben",
            "Ha teljes képernyős alkalmazás (játék, vetítés, film) van elöl, a Pulse legfeljebb 5 másodpercenként mér, ritkábban figyeli a tálcát, " +
            "és felszabadítja a nélkülözhető memóriát. A hangvizualizáció ilyenkor mindig szünetel.",
            Switch(Current.QuietInFullscreen, on => Change(s => s with { QuietInFullscreen = on }))));

        var fps = Current.Fps;
        var fpsScope = Choice([(true, "Csak teljes képernyőn"), (false, "Bármelyik alkalmazásnál")], fps.OnlyFullscreen,
            v => Change(s => s with { Fps = s.Fps with { OnlyFullscreen = v } }));
        fpsScope.MinWidth = 180;
        fpsScope.IsEnabled = fps.Enabled;
        var fpsToggle = Switch(fps.Enabled, on =>
        {
            Change(s => s with { Fps = s.Fps with { Enabled = on } });
            fpsScope.IsEnabled = on;
        });
        fpsToggle.Margin = new Thickness(16, 0, 0, 0);
        var fpsRow = new StackPanel { Orientation = Orientation.Horizontal };
        fpsRow.Children.Add(fpsScope);
        fpsRow.Children.Add(fpsToggle);
        panel.Children.Add(Card("\uEC4A", "Képkockasebesség (FPS)",
            "Az elöl lévő játék FPS-e a rendszerwidgeten (a hálózat helyén) és a rendszerpanelen. Rendszergazdai jog nem kell.", fpsRow));
        return panel;
    }

    private UIElement BuildTaskbar()
    {
        var panel = new StackPanel();
        panel.Children.Add(Note("A „bal oldal” a tálca bal szélére, „a Start mellett” közvetlenül a Start gomb elé (az ikonokkal együtt mozog), " +
                                "a „jobb oldal” az ikonok mögé, a tálcasarok mellé kerül. " +
                                "Ha szűkös a hely, előbb a hang-, az időzítő-, aztán a Pomodoro-, majd a rendszerwidget megy kisebbre; a fejhallgató, az egér, a vágólap és az eszköztár ikonja, " +
                                "a visszaszámláló és a médiawidget marad legtovább. Az Otthon widget a rendszerwidget előtt megy kisebbre."));

        panel.Children.Add(WidgetCard("\uE9D9", "Rendszer", "Processzor, videókártya, memória és hálózat.",
            s => s.SystemWidget, (s, w) => s with { SystemWidget = w }));
        panel.Children.Add(WidgetCard("\uE8D6", "Média", "Az éppen szóló zene vagy videó, vezérlőgombokkal.",
            s => s.MediaWidget, (s, w) => s with { MediaWidget = w }));
        panel.Children.Add(WidgetCard("\uE767", "Hang", "A hangkimenet és a mikrofon, gyors váltással.",
            s => s.AudioWidget, (s, w) => s with { AudioWidget = w }));
        panel.Children.Add(WidgetCard("\uE916", "Pomodoro", "Fókusz- és szünetidőzítő; részletek a Pomodoro oldalon.",
            s => s.PomodoroWidget, (s, w) => s with { PomodoroWidget = w }));
        panel.Children.Add(WidgetCard("\uE121", "Időzítő", "Stopper és időzítő; részletek az Időzítő oldalon.",
            s => s.TimerWidget, (s, w) => s with { TimerWidget = w }));
        panel.Children.Add(WidgetCard("\uEC92", "Visszaszámláló",
            "Visszaszámlálás egy dátumig; a dátumokat a Visszaszámláló oldalon adod meg. Az első dátum után jelenik meg.",
            s => s.CountdownWidget, (s, w) => s with { CountdownWidget = w }));
        panel.Children.Add(WidgetCard("\uE77F", "Vágólap", "A legutóbb kimásolt szövegek egy kattintásra. Kikapcsolva a Pulse nem figyeli a vágólapot.",
            s => s.ClipboardWidget, (s, w) => s with { ClipboardWidget = w }));
        panel.Children.Add(WidgetCard("\uE90F", "Eszközök", "Kis eszközök egy kattintásra; elsőként a videóletöltő (YouTube, TikTok, Instagram; videó vagy MP3).",
            s => s.ToolsWidget, (s, w) => s with { ToolsWidget = w }));
        panel.Children.Add(WidgetCard("\uE80F", "Otthon",
            "A Home Assistant lámpái, konnektorai, redőnyei és a tévé egy panelen, élő állapottal; az eszközöket az Otthon oldalon választod ki. " +
            "Az első eszköz után jelenik meg.",
            s => s.HomeWidget, (s, w) => s with { HomeWidget = w }));
        panel.Children.Add(WidgetCard("\uE962", "Egér akkumulátora",
            "A Logitech vezeték nélküli egér töltöttsége százalékban; 20% alatt sárga, 10% alatt piros, ha az egér alszik, halványan az utolsó érték. " +
            "Csak akkor jelenik meg, ha egy ilyen egér válaszolt. Kikapcsolva a Pulse nem kérdezi az egeret.",
            s => s.MouseWidget, (s, w) => s with { MouseWidget = w }));
        panel.Children.Add(WidgetCard("\uE95B", "Fejhallgató akkumulátora",
            "Az Audeze Maxwell fejhallgató töltöttsége százalékban, az USB-s vevőjén keresztül; 20% alatt sárga, 10% alatt piros, kikapcsolva halványan az utolsó érték. " +
            "Csak akkor jelenik meg, ha a fejhallgató válaszolt. Kikapcsolva a Pulse nem kérdezi a fejhallgatót.",
            s => s.HeadsetWidget, (s, w) => s with { HeadsetWidget = w }));

        panel.Children.Add(Group("Sorrend és megjelenés"));
        panel.Children.Add(OrderCard());
        panel.Children.Add(Card("\uE784", "Elválasztó vonalak", "Vékony, a végein elhalványuló vonal az egymás mellett álló widgetek között.",
            Switch(Current.WidgetSeparators, on => Change(s => s with { WidgetSeparators = on }))));
        panel.Children.Add(IconStyleCard());

        panel.Children.Add(Group("Monitorok"));
        panel.Children.Add(Note("Monitoronként kikapcsolhatod a widgeteket, vagy csak egyeseket hagyhatsz el; " +
                                "a széles kijelzőn például mind elfér, a kisebbeken elég a rendszerwidget."));
        var names = MonitorNames.Read();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var status in _services.Taskbars().OrderBy(t => t.Info.MonitorBounds.Left))
        {
            var info = status.Info;
            if (!seen.Add(info.MonitorName)) continue;
            string title = names.TryGetValue(info.MonitorName, out var friendly) ? friendly : info.MonitorName;
            string detail = $"{info.MonitorName} · {info.MonitorBounds.Width} × {info.MonitorBounds.Height} · {info.ScalePercent}%" +
                            (info.IsPrimary ? " · fő kijelző" : "");
            panel.Children.Add(MonitorCard(info.MonitorName, title, detail));
        }
        // Settings of monitors that are not connected now stay, and can be reset here.
        foreach (var name in Current.Monitors.Keys.Where(m => !seen.Contains(m)).Order(StringComparer.OrdinalIgnoreCase))
            panel.Children.Add(MonitorCard(name, name, "Most nincs csatlakoztatva."));
        if (seen.Count == 0) panel.Children.Add(Note("Most egy tálcát sem talál a Pulse."));
        return panel;
    }

    private UIElement BuildMedia()
    {
        var panel = new StackPanel();
        panel.Children.Add(Card("\uE9E9", "Hangvizualizáció",
            "Sávok a médiawidgeten: zene közben mozognak, szünetben pihennek, így a cím sem ugrál. Kompakt méretben feleannyi sáv.",
            Switch(Current.Visualizer, on => Change(s => s with { Visualizer = on }))));
        panel.Children.Add(Card("\uE790", "A sávok színe", null,
            Choice([(AccentSource.Cover, "Az albumborítóból"), (AccentSource.Windows, "A Windows kiemelőszíne")], Current.VisualizerColor,
                v => Change(s => s with { VisualizerColor = v }))));
        panel.Children.Add(Card("\uE768", "Vezérlőgombok",
            "Előző, lejátszás / szünet és következő a médiawidgeten. Kikapcsolva keskenyebb a widget; a gombok a lejátszási panelen megmaradnak.",
            Switch(Current.MediaButtons, on => Change(s => s with { MediaButtons = on }))));
        return panel;
    }

    private UIElement BuildKeys()
    {
        var panel = new StackPanel();
        var k = Current.LockKeys;
        panel.Children.Add(Card("\uE765", "Billentyűjelző", "Rövid jelzés a képernyő alján, ha a Caps Lock, a Num Lock, a Scroll Lock vagy az Insert állapota változik.",
            Switch(k.Enabled, on => Change(s => s with { LockKeys = s.LockKeys with { Enabled = on } }))));

        var keys = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        keys.Children.Add(Check("Caps Lock", k.CapsLock, on => Change(s => s with { LockKeys = s.LockKeys with { CapsLock = on } })));
        keys.Children.Add(Check("Num Lock", k.NumLock, on => Change(s => s with { LockKeys = s.LockKeys with { NumLock = on } })));
        keys.Children.Add(Check("Scroll Lock", k.ScrollLock, on => Change(s => s with { LockKeys = s.LockKeys with { ScrollLock = on } })));
        keys.Children.Add(Check("Insert", k.Insert, on => Change(s => s with { LockKeys = s.LockKeys with { Insert = on } })));
        keys.IsEnabled = k.Enabled;
        panel.Children.Add(Card(null, "Melyik billentyűknél", null, null, below: keys));

        var duration = Choice([(1000, "1 másodperc"), (1500, "1,5 másodperc"), (2000, "2 másodperc"), (3000, "3 másodperc"), (5000, "5 másodperc")],
            NearestDuration(k.DurationMs), v => Change(s => s with { LockKeys = s.LockKeys with { DurationMs = v } }));
        duration.IsEnabled = k.Enabled;
        panel.Children.Add(Card("\uE916", "Meddig látszik", "A mikrofon jelzésére is vonatkozik.", duration));

        var preview = Button("Kipróbálás", () => _services.PreviewLockKey(LockKey.CapsLock));
        panel.Children.Add(Card("\uE7B3", "Előnézet", "Megmutatja a jelzést a Caps Lock mostani állapotával.", preview));
        return panel;
    }

    private UIElement BuildAudio()
    {
        var panel = new StackPanel();
        var a = Current.Audio;

        // Microphone hotkey: click the box, press the keys.
        var problem = Note("", critical: true);
        void MicProblem(TextBlock p) => ShowHotkeyProblem(p, Current.Audio.MicMuteHotkey, _services.MicHotkeyProblem());
        var box = HotkeyBox(() => Current.Audio.MicMuteHotkey,
            key => Change(s => s with { Audio = s.Audio with { MicMuteHotkey = key } }), problem, MicProblem);
        var clear = Button("Törlés", () =>
        {
            Change(s => s with { Audio = s.Audio with { MicMuteHotkey = "" } });
            ShowPage();
        });
        clear.Margin = new Thickness(8, 0, 0, 0);
        var hotkeyRow = new StackPanel { Orientation = Orientation.Horizontal };
        hotkeyRow.Children.Add(box);
        hotkeyRow.Children.Add(clear);
        MicProblem(problem);
        panel.Children.Add(Card("\uE720", "Mikrofon némítása gyorsbillentyűvel",
            "Bárhol működik, a hívásokban is. Kattints a mezőbe, és nyomd le az új kombinációt; Esc: mégse.", hotkeyRow, below: problem));

        panel.Children.Add(Card("\uE7F4", "Jelzés némításkor", "Rövid jelzés a képernyő alján, hogy a mikrofon némítva vagy bekapcsolva.",
            Switch(a.MicMuteIndicator, on => Change(s => s with { Audio = s.Audio with { MicMuteIndicator = on } }))));
        panel.Children.Add(Card("\uE717", "Hívásokhoz is", "Kimenetváltáskor a hívásokhoz (kommunikációs eszköz) is ezt állítja be.",
            Switch(a.SwitchCommunications, on => Change(s => s with { Audio = s.Audio with { SwitchCommunications = on } }))));

        panel.Children.Add(Group("Kimenetek a hangpanelen"));
        var outputs = _services.Audio.Current.Outputs;
        if (outputs.Count == 0) panel.Children.Add(Note("Most nincs aktív hangkimenet."));
        foreach (var output in outputs)
        {
            bool shown = !a.HiddenOutputs.Contains(output.Id);
            panel.Children.Add(Card(Pulse.Widgets.Audio.AudioGlyphs.ForKind(output.Kind), output.Name,
                output.FullName == output.Name ? null : output.FullName,
                Switch(shown, on => Change(s => s with
                {
                    Audio = s.Audio with
                    {
                        HiddenOutputs = on
                            ? s.Audio.HiddenOutputs.Where(id => id != output.Id).ToArray()
                            : s.Audio.HiddenOutputs.Append(output.Id).Distinct().ToArray(),
                    },
                }))));
        }
        panel.Children.Add(Note("Csak a most csatlakoztatott eszközök látszanak. Az alapértelmezett kimenet akkor is a listán marad, ha elrejted."));
        return panel;
    }

    private UIElement BuildAlerts()
    {
        var panel = new StackPanel();
        var a = Current.Alerts;
        panel.Children.Add(Card("\uEA8F", "Riasztások",
            "Értesítés, ha egy érték 15 másodpercnél tovább a határ fölött marad. Ugyanarról legfeljebb 10 percenként szól. " +
            "Teljes képernyős játék alatt és „Ne zavarjanak” módban a Windows visszatartja az értesítést.",
            Switch(a.Enabled, on =>
            {
                Change(s => s with { Alerts = s.Alerts with { Enabled = on } });
                ShowPage(keepScroll: true);
            })));

        panel.Children.Add(Group("Mire figyeljen"));
        panel.Children.Add(AlertCard("\uE9CA", "A videókártya hőfoka", "A Feladatkezelőben is látható GPU-hőmérséklet.",
            s => s.Alerts.GpuTemperature, (s, r) => s with { Alerts = s.Alerts with { GpuTemperature = r } }, [75, 80, 85, 90, 95], "°C"));
        panel.Children.Add(AlertCard("\uE964", "Memória", "A foglalt memória a teljes RAM arányában.",
            s => s.Alerts.Memory, (s, r) => s with { Alerts = s.Alerts with { Memory = r } }, [80, 85, 90, 95], "%"));
        panel.Children.Add(AlertCard("\uEEA1", "Videómemória", "A videókártya saját memóriájának foglaltsága; ha betelik, a játékok akadozhatnak.",
            s => s.Alerts.GpuMemory, (s, r) => s with { Alerts = s.Alerts with { GpuMemory = r } }, [80, 85, 90, 95], "%"));

        var test = Button("Próbaértesítés", _services.TestAlert);
        panel.Children.Add(Card("\uE7BA", "Így néz ki", "Egy kitalált értékekkel készült értesítés, hogy lásd, hol és hogyan jelenik meg.", test));
        return panel;
    }

    private UIElement BuildPomodoro()
    {
        var panel = new StackPanel();
        var p = Current.Pomodoro;
        panel.Children.Add(Note("A tálcán a lejátszás gomb indítja és állítja meg az időzítőt, a widget többi része a Pomodoro-panelt nyitja. " +
                                "Minden szakasz végén értesítés jön."));

        panel.Children.Add(Group("Időtartamok"));
        panel.Children.Add(Card("\uE916", "Fókusz", null,
            Choice(Minutes([15, 20, 25, 30, 40, 45, 50, 60]), Nearest([15, 20, 25, 30, 40, 45, 50, 60], p.FocusMinutes),
                v => Change(s => s with { Pomodoro = s.Pomodoro with { FocusMinutes = v } }))));
        panel.Children.Add(Card("\uE916", "Rövid szünet", null,
            Choice(Minutes([3, 5, 10]), Nearest([3, 5, 10], p.ShortBreakMinutes),
                v => Change(s => s with { Pomodoro = s.Pomodoro with { ShortBreakMinutes = v } }))));
        panel.Children.Add(Card("\uE916", "Hosszú szünet", null,
            Choice(Minutes([10, 15, 20, 30]), Nearest([10, 15, 20, 30], p.LongBreakMinutes),
                v => Change(s => s with { Pomodoro = s.Pomodoro with { LongBreakMinutes = v } }))));
        panel.Children.Add(Card("\uE81C", "Hosszú szünet ennyi fókusz után", null,
            Choice(new[] { 2, 3, 4, 5, 6 }.Select(n => (n, $"{n} fókuszszakasz után")).ToList(), Nearest([2, 3, 4, 5, 6], p.LongBreakEvery),
                v => Change(s => s with { Pomodoro = s.Pomodoro with { LongBreakEvery = v } }))));

        panel.Children.Add(Group("Indulás és jelzés"));
        panel.Children.Add(Card("\uE768", "A szünet magától indul", "A fókuszidő végén azonnal indul a szünet visszaszámlálása.",
            Switch(p.AutoStartBreaks, on => Change(s => s with { Pomodoro = s.Pomodoro with { AutoStartBreaks = on } }))));
        panel.Children.Add(Card("\uE768", "A fókusz magától indul", "Kikapcsolva a szünet után a Pulse megvárja, hogy elindítsd a következő fókuszt.",
            Switch(p.AutoStartFocus, on => Change(s => s with { Pomodoro = s.Pomodoro with { AutoStartFocus = on } }))));
        panel.Children.Add(Card("\uE767", "Hang az értesítésnél", "A Windows értesítési hangja szól a szakaszok végén.",
            Switch(p.Sound, on => Change(s => s with { Pomodoro = s.Pomodoro with { Sound = on } }))));
        return panel;
    }

    private UIElement BuildTimer()
    {
        var panel = new StackPanel();
        var t = Current.Timer;
        panel.Children.Add(Note("A tálcán a lejátszás gomb indítja és állítja meg a stoppert vagy az időzítőt, a widget többi része a panelt nyitja. " +
                                "A panelen váltasz a kettő között; ott vannak a körök és a gyors időzítők, és bármilyen időt beírhatsz."));

        panel.Children.Add(Card("\uE121", "A tálcán", "Ez látszik, amíg egyik sem fut. Ha a másik fut vagy meg van állítva, az látszik.",
            Choice([(TimerMode.Stopwatch, "Stopper"), (TimerMode.Timer, "Időzítő")], t.Mode,
                v => Change(s => s with { Timer = s.Timer with { Mode = v } }))));

        int[] presets = [60, 120, 180, 300, 600, 900, 1200, 1500, 1800, 2700, 3600, 5400, 7200];
        int[] lengths = presets.Contains(t.Seconds) ? presets : [.. presets, t.Seconds];
        panel.Children.Add(Card("\uE916", "Az időzítő hossza", "A panel gyorsgombjai és a beírt idő is ezt állítják át.",
            Choice(lengths.Order().Select(v => (v, TimeText.Length(TimeSpan.FromSeconds(v)))).ToList(), t.Seconds,
                v => Change(s => s with { Timer = s.Timer with { Seconds = v } }))));
        panel.Children.Add(Card("\uE767", "Hang az értesítésnél", "A Windows értesítési hangja szól, amikor lejár az időzítő.",
            Switch(t.Sound, on => Change(s => s with { Timer = s.Timer with { Sound = on } }))));
        return panel;
    }

    /// <summary>The date just added: its name box gets the focus when the page is built again.</summary>
    private string? _newDateId;

    private UIElement BuildCountdown()
    {
        var panel = new StackPanel();
        var c = Current.Countdown;
        panel.Children.Add(Note("Add meg a dátumokat, amelyekhez a Pulse visszaszámol. A tálcán egy látszik: a legközelebbi, vagy amelyiket kiválasztod " +
                                "(itt, vagy a panelen rákattintva). Amikor egy dátum elérkezik, értesítés jön; utána azt mutatja, mennyi ideje volt."));
        if (!Current.CountdownWidget.Enabled)
            panel.Children.Add(Note("A visszaszámláló widget most ki van kapcsolva; a Tálca-widgetek oldalon kapcsolhatod be.", critical: true));

        panel.Children.Add(Group("Dátumok"));
        foreach (var item in CountdownMath.Items(c.Dates, DateTime.UtcNow, TimeZoneInfo.Local))
            panel.Children.Add(DateCard(item.Event));
        var add = Button("Új dátum", () =>
        {
            var date = new CountdownDate { Id = CountdownDate.NewId(), Date = DateTime.Today.AddDays(7) };
            _newDateId = date.Id;
            Change(s => s with { Countdown = s.Countdown with { Dates = [.. s.Countdown.Dates, date] } });
            ShowPage(keepScroll: true);
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        add.Margin = new Thickness(0, 4, 0, 0);
        add.IsEnabled = c.Dates.Length < CountdownSettings.MaxDates;
        if (!add.IsEnabled) add.ToolTip = $"Legfeljebb {CountdownSettings.MaxDates} dátum lehet.";
        panel.Children.Add(add);

        panel.Children.Add(Group("Megjelenés"));
        var format = Choice(
            [
                (CountdownFormat.Seconds, "Nap + óra:perc:mp (27 nap 07:49:12)"),
                (CountdownFormat.Minutes, "Nap, óra, perc (27 nap 7 ó 49 p)"),
                (CountdownFormat.Days, "Csak napok (27 nap)"),
            ], c.Format, v => Change(s => s with { Countdown = s.Countdown with { Format = v } }));
        format.MinWidth = 250;
        panel.Children.Add(Card("\uEC92", "Kijelzés a tálcán", "Az utolsó napon mindegyik óra:perc:másodpercet mutat. A panel mindig másodpercre pontos.", format));

        panel.Children.Add(Group("Jelzés"));
        var sound = Switch(c.Sound, on => Change(s => s with { Countdown = s.Countdown with { Sound = on } }));
        sound.IsEnabled = c.Notify;
        panel.Children.Add(Card("\uEA8F", "Értesítés, amikor elérkezik", "Az évente ismétlődő dátumoknál minden évben.",
            Switch(c.Notify, on =>
            {
                Change(s => s with { Countdown = s.Countdown with { Notify = on } });
                sound.IsEnabled = on;
            })));
        panel.Children.Add(Card("\uE767", "Hang az értesítésnél", null, sound));
        return panel;
    }

    /// <summary>
    /// One date, edited in place: name, day, time, every year, on the taskbar, delete. A text field
    /// applies when it is left (or on Enter); the line below follows at once.
    /// </summary>
    private Border DateCard(CountdownDate date)
    {
        string id = date.Id;
        CountdownDate? Find() => Current.Countdown.Dates.FirstOrDefault(d => d.Id == id);
        void Update(Func<CountdownDate, CountdownDate> change) => Change(s => s with
        {
            Countdown = s.Countdown with { Dates = s.Countdown.Dates.Select(d => d.Id == id ? change(d) : d).ToArray() },
        });

        var status = Secondary("");
        status.Margin = new Thickness(0, 6, 0, 0);
        void Refresh()
        {
            if (Find() is not { } d) return;
            var item = CountdownMath.Items([d], DateTime.UtcNow, TimeZoneInfo.Local)[0];
            string span = CountdownText.Long(item.Remaining, CountdownFormat.Minutes);
            status.Text = item.Passed
                ? $"Elmúlt: {CountdownText.Date(item.Target)}, {span} telt el azóta"
                : $"Még {span} · {CountdownText.Date(item.Target)}";
        }

        var name = new TextBox { Text = date.Name, MaxLength = CountdownSettings.MaxNameLength, ToolTip = "A neve, pl. Szilveszter (nem kötelező)" };
        void CommitName()
        {
            string text = name.Text.Trim();
            if (Find() is { } d && d.Name != text) Update(x => x with { Name = text });
            Refresh();
        }
        name.LostKeyboardFocus += (_, _) => CommitName();
        name.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitName();
        };
        if (id == _newDateId)
        {
            _newDateId = null;
            name.Loaded += (_, _) => name.Focus();
        }

        var day = new DatePicker
        {
            SelectedDate = date.Date.Date,
            Width = 180,
            FirstDayOfWeek = DayOfWeek.Monday,
            Language = XmlLanguage.GetLanguage("hu-HU"),
            Margin = new Thickness(0, 0, 8, 4),
            ToolTip = "A nap",
        };
        day.SelectedDateChanged += (_, _) =>
        {
            if (day.SelectedDate is not { } picked || Find() is not { } d || d.Date.Date == picked.Date) return;
            Update(x => x with { Date = picked.Date + x.Date.TimeOfDay });
            Refresh();
        };

        var time = new TextBox { Text = CountdownText.Time(date.Date), Width = 76, Margin = new Thickness(0, 0, 12, 4), ToolTip = "Időpont, pl. 18:30" };
        void CommitTime()
        {
            if (Find() is not { } d) return;
            if (CountdownText.ParseTime(time.Text) is { } t && d.Date.TimeOfDay != t) Update(x => x with { Date = x.Date.Date + t });
            time.Text = CountdownText.Time(Find()?.Date ?? d.Date); // a time that is not one goes back
            Refresh();
        }
        time.LostKeyboardFocus += (_, _) => CommitTime();
        time.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            CommitTime();
        };

        var yearly = Check("Évente", date.Yearly, on =>
        {
            Update(x => x with { Yearly = on });
            Refresh();
        });
        yearly.VerticalAlignment = VerticalAlignment.Center;
        yearly.Margin = new Thickness(0, 0, 16, 4);
        yearly.ToolTip = "Minden évben ugyanezen a napon (születésnap, évforduló)";
        var shown = Check("Ez látsszon a tálcán", Current.Countdown.Shown == id, on =>
        {
            Change(s => s with { Countdown = s.Countdown with { Shown = on ? id : null } });
            ShowPage(keepScroll: true); // only one can be chosen
        });
        shown.VerticalAlignment = VerticalAlignment.Center;
        shown.Margin = new Thickness(0, 0, 0, 4);
        shown.ToolTip = "Kikapcsolva a legközelebbi dátum látszik";

        var delete = Button("Törlés", () =>
        {
            Change(s => s with { Countdown = s.Countdown with { Dates = s.Countdown.Dates.Where(d => d.Id != id).ToArray() } });
            ShowPage(keepScroll: true);
        });
        delete.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(delete, Dock.Right);

        var top = new DockPanel();
        top.Children.Add(delete);
        top.Children.Add(name);
        var fields = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        fields.Children.Add(day);
        fields.Children.Add(time);
        fields.Children.Add(yearly);
        fields.Children.Add(shown);
        var content = new StackPanel();
        content.Children.Add(top);
        content.Children.Add(fields);
        content.Children.Add(status);
        Refresh();
        return Shell("\uE787", content);
    }

    private UIElement BuildClipboard()
    {
        var panel = new StackPanel();
        var c = Current.Clipboard;
        bool on = Current.ClipboardWidget.Enabled;
        panel.Children.Add(Card("\uE77F", "Vágólap-előzmények",
            "A Pulse megjegyzi a legutóbb kimásolt szövegeket, és a tálca vágólap-ikonjára kattintva bármelyiket visszamásolhatod. " +
            "Csak a memóriában tárolja (lemezre semmit nem ír), a Pulse bezárásakor vagy kikapcsoláskor törlődik. " +
            "A jelszókezelők által megjelölt másolatokat kihagyja.",
            Switch(on, value =>
            {
                Change(s => s with { ClipboardWidget = s.ClipboardWidget with { Enabled = value } });
                ShowPage(keepScroll: true);
            })));
        var count = Choice([(10, "10 szöveg"), (25, "25 szöveg"), (50, "50 szöveg")], c.MaxItems,
            v => Change(s => s with { Clipboard = s.Clipboard with { MaxItems = v } }));
        count.IsEnabled = on;
        panel.Children.Add(Card("\uE81C", "Legfeljebb ennyit őrizzen meg", "A régebbiek a lista végéről kiesnek.", count));
        panel.Children.Add(Note("Képeket és fájlokat nem rögzít. A Windows saját vágólap-előzményei (Win+V) ettől függetlenül működnek."));
        return panel;
    }

    private UIElement BuildAbout()
    {
        var panel = new StackPanel();
        string version = _services.Updates?.CurrentVersion ?? typeof(SettingsWindow).Assembly.GetName().Version?.ToString(3) ?? "?";
        panel.Children.Add(Card("\uE946", $"Pulse {version}", $"Saját tálcawidget- és rendszerfigyelő alkalmazás.\n{Environment.ProcessPath}", null));
        panel.Children.Add(UpdatesCard());

        var folders = new StackPanel { Orientation = Orientation.Horizontal };
        folders.Children.Add(Button("Naplók megnyitása", _services.OpenLogs));
        var settingsFolder = Button("Beállítások mappája", () => OpenFolder(Path.GetDirectoryName(_services.Store.FilePath)!));
        settingsFolder.Margin = new Thickness(8, 0, 0, 0);
        folders.Children.Add(settingsFolder);
        panel.Children.Add(Card("\uE8B7", "Fájlok", $"Beállítások: {_services.Store.FilePath}", folders));

        panel.Children.Add(Card("\uEC7A", "Fejlesztői ablak", "Tálcák, elrendezés, mérések élőben.",
            Button("Megnyitás", _services.ShowDeveloperWindow)));
        return panel;
    }

    /// <summary>Updates: a live status line, check now, restart into a downloaded version, automatic on/off.</summary>
    private Border UpdatesCard()
    {
        var updates = _services.Updates;
        var status = Secondary(updates?.Status ?? "A frissítő nem indult el (részletek a naplóban).");
        var check = Button("Keresés most", () => _ = updates?.CheckAsync());
        var restart = Button("Telepítés most", _services.RestartForUpdate);
        restart.SetResourceReference(StyleProperty, "AccentButtonStyle");
        restart.Margin = new Thickness(8, 0, 0, 0);
        restart.ToolTip = "A Pulse bezárul, feltelepíti az új változatot, és újraindul";
        var releases = Button("Kiadások", () => OpenUrl($"{UpdateService.RepositoryUrl}/releases"));
        releases.Margin = new Thickness(8, 0, 0, 0);
        releases.ToolTip = "A kiadások és az újdonságaik a GitHubon";
        var automatic = Switch(Current.Updates.Automatic, on => Change(s => s with { Updates = s.Updates with { Automatic = on } }));
        automatic.Margin = new Thickness(16, 0, 0, 0);
        automatic.ToolTip = "Automatikus frissítés";
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(check);
        row.Children.Add(restart);
        row.Children.Add(releases);
        row.Children.Add(automatic);

        void Refresh()
        {
            status.Text = updates?.Status ?? status.Text;
            check.IsEnabled = updates is { IsInstalled: true, Busy: false };
            restart.Visibility = updates?.ReadyVersion is null ? Visibility.Collapsed : Visibility.Visible;
            automatic.IsEnabled = updates?.IsInstalled == true;
        }
        Refresh();
        if (updates is not null)
        {
            // Changes come from a background thread; the card lives until the page or the window changes.
            Action changed = () => Dispatcher.BeginInvoke(Refresh);
            updates.Changed += changed;
            status.Unloaded += (_, _) => updates.Changed -= changed;
        }
        return Card("\uE895", "Frissítések",
            "Automatikusan a GitHubról: a háttérben letölti az új változatot, és a Pulse következő indításakor feltelepíti.",
            row, below: status);
    }

    // ---- building blocks ----------------------------------------------------------------

    private Border WidgetCard(string glyph, string title, string description,
        Func<PulseSettings, WidgetSettings> get, Func<PulseSettings, WidgetSettings, PulseSettings> set)
    {
        var w = get(Current);
        var side = Choice([(WidgetSide.Left, "Bal oldal"), (WidgetSide.BesideStart, "A Start mellett"), (WidgetSide.Right, "Jobb oldal")], w.Side,
            v => Change(s => set(s, get(s) with { Side = v })));
        side.MinWidth = 132; // "A Start mellett" is the widest; all rows the same width keeps the columns aligned
        side.IsEnabled = w.Enabled;
        side.ToolTip = "A tálca melyik oldalán";
        var size = Choice([(WidgetSize.Full, "Teljes méret"), (WidgetSize.Compact, "Tömör"), (WidgetSize.Icon, "Csak ikon")], w.MaxSize,
            v => Change(s => set(s, get(s) with { MaxSize = v })));
        size.MinWidth = 120;
        size.Margin = new Thickness(8, 0, 0, 0);
        size.IsEnabled = w.Enabled;
        size.ToolTip = "Legfeljebb ekkora; ha kevés a hely, ennél is kisebb lesz";
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(side);
        row.Children.Add(size);
        var toggle = Switch(w.Enabled, on =>
        {
            Change(s => set(s, get(s) with { Enabled = on }));
            side.IsEnabled = on;
            size.IsEnabled = on;
            ShowPage(keepScroll: true); // the monitors' widget boxes follow
        });
        toggle.Margin = new Thickness(16, 0, 0, 0);
        row.Children.Add(toggle);
        return Card(glyph, title, description, row);
    }

    /// <summary>Icon and name of a widget, as the cards above call it.</summary>
    private static (string Glyph, string Name) WidgetLabel(string id) => id switch
    {
        WidgetIds.System => ("\uE9D9", "Rendszer"),
        WidgetIds.Media => ("\uE8D6", "Média"),
        WidgetIds.Audio => ("\uE767", "Hang"),
        WidgetIds.Pomodoro => ("\uE916", "Pomodoro"),
        WidgetIds.Timer => ("\uE121", "Időzítő"),
        WidgetIds.Countdown => ("\uEC92", "Visszaszámláló"),
        WidgetIds.Clipboard => ("\uE77F", "Vágólap"),
        WidgetIds.Tools => ("\uE90F", "Eszközök"),
        WidgetIds.Mouse => ("\uE962", "Egér"),
        WidgetIds.Headset => ("\uE95B", "Fejhallgató"),
        WidgetIds.Home => ("\uE80F", "Otthon"),
        _ => ("\uE75B", id),
    };

    /// <summary>The enabled widgets of each side, left to right as on the taskbar, with arrows to move them.</summary>
    private Border OrderCard()
    {
        var rows = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (side, label) in new[] { (WidgetSide.Left, "Bal oldal"), (WidgetSide.BesideStart, "A Start mellett"), (WidgetSide.Right, "Jobb oldal") })
        {
            var ids = Current.WidgetsOn(side);
            if (ids.Count == 0) continue;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var name = Secondary(label);
            name.Width = 112;
            name.Margin = new Thickness(0, 0, 0, 6);
            name.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(name, Dock.Left);
            row.Children.Add(name);
            var chips = new WrapPanel();
            for (int i = 0; i < ids.Count; i++) chips.Children.Add(OrderChip(ids[i], canLeft: i > 0, canRight: i < ids.Count - 1));
            row.Children.Add(chips);
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0) rows.Children.Add(Secondary("Most egy widget sincs bekapcsolva."));
        return Card("\uE8CB", "Sorrend",
            "Balról jobbra, ahogy a tálcán állnak. A nyilakkal az oldalukon belül mozgathatod őket; az oldalt fent, a widgetnél választod.",
            null, below: rows);
    }

    private Border OrderChip(string id, bool canLeft, bool canRight)
    {
        var (glyph, label) = WidgetLabel(id);
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(ChipArrow("\uE76B", canLeft, $"{label} balra", () => MoveWidget(id, -1)));
        content.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 14,
            Margin = new Thickness(6, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center,
        });
        var text = Text(label, 13, FontWeights.Normal);
        text.TextWrapping = TextWrapping.NoWrap;
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, 6, 1);
        content.Children.Add(text);
        content.Children.Add(ChipArrow("\uE76C", canRight, $"{label} jobbra", () => MoveWidget(id, +1)));
        var chip = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(3),
            Margin = new Thickness(0, 0, 8, 6),
            Child = content,
        };
        chip.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        chip.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return chip;
    }

    private static Button ChipArrow(string glyph, bool enabled, string tip, Action click)
    {
        var b = new Button
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 10 },
            Padding = new Thickness(7, 6, 7, 6),
            MinWidth = 0,
            MinHeight = 0,
            IsEnabled = enabled,
            // At the end of its side the arrow has nowhere to go: hidden, but it keeps its room so the chips line up.
            Visibility = enabled ? Visibility.Visible : Visibility.Hidden,
            ToolTip = tip,
            VerticalAlignment = VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
        };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    private void MoveWidget(string id, int direction)
    {
        Change(s => s.MoveWidget(id, direction));
        ShowPage(keepScroll: true);
    }

    /// <summary>The button style of icon-only widgets, as tiles with a preview each.</summary>
    private Border IconStyleCard()
    {
        var tiles = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var (style, name, tip) in new[]
                 {
                     (IconStyle.Default, "Saját", "Minden widget a saját kinézetével, ahogy eddig"),
                     (IconStyle.Tile, "Csempe", "Lekerekített, halvány hátterű négyzet, mint a tálca keresőmezője"),
                     (IconStyle.Circle, "Kör", "Kör alakú, halvány hátterű gomb"),
                     (IconStyle.Outline, "Keret", "Csak egy vékony keret, háttér nélkül"),
                     (IconStyle.Accent, "Kiemelt", "A kiemelőszínnel (lásd Általános) színezett gomb"),
                 })
            tiles.Children.Add(StyleTile(style, name, tip, Current.IconStyle == style));
        return Card("\uE771", "Gombstílus",
            "Amikor egy widgetből csak az ikonja látszik (mert így állítottad, vagy kevés a hely), és a vágólapnál, ami mindig ikon.",
            null, below: tiles);
    }

    private Border StyleTile(IconStyle style, string name, string tip, bool selected)
    {
        var stack = new StackPanel();
        stack.Children.Add(new IconStylePreview(style) { Width = 64, Height = 44, HorizontalAlignment = HorizontalAlignment.Center });
        var label = Text(name, 12, selected ? FontWeights.SemiBold : FontWeights.Normal);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(label);
        var tile = new Border
        {
            Width = 90,
            CornerRadius = new CornerRadius(6),
            // The same outer size selected or not: the thicker border eats into the padding.
            BorderThickness = new Thickness(selected ? 2 : 1),
            Padding = new Thickness(selected ? 9 : 10, selected ? 7 : 8, selected ? 9 : 10, selected ? 7 : 8),
            Margin = new Thickness(0, 0, 8, 6),
            Child = stack,
            Cursor = Cursors.Hand,
            ToolTip = tip,
        };
        tile.SetResourceReference(Border.BackgroundProperty, "ControlFillColorDefaultBrush");
        // Pulse's accent (readable on this window's background), not the Windows one, which can be a dark gray.
        if (selected) tile.BorderBrush = Pulse.Widgets.Theme.Palette.ForPanels().Normal;
        else tile.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        tile.MouseLeftButtonUp += (_, _) =>
        {
            if (Current.IconStyle == style) return;
            Change(s => s with { IconStyle = style });
            ShowPage(keepScroll: true);
        };
        return tile;
    }

    /// <summary>An alert: on or off, and its threshold.</summary>
    private Border AlertCard(string glyph, string title, string description,
        Func<PulseSettings, AlertRule> get, Func<PulseSettings, AlertRule, PulseSettings> set, int[] thresholds, string unit)
    {
        var rule = get(Current);
        bool allOn = Current.Alerts.Enabled;
        var threshold = Choice(thresholds.Select(t => (t, $"{t} {unit} fölött")).ToList(), Nearest(thresholds, (int)Math.Round(rule.Threshold)),
            v => Change(s => set(s, get(s) with { Threshold = v })));
        threshold.MinWidth = 140;
        threshold.IsEnabled = allOn && rule.Enabled;
        var toggle = Switch(rule.Enabled, on =>
        {
            Change(s => set(s, get(s) with { Enabled = on }));
            threshold.IsEnabled = on && Current.Alerts.Enabled;
        });
        toggle.Margin = new Thickness(16, 0, 0, 0);
        toggle.IsEnabled = allOn;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(threshold);
        row.Children.Add(toggle);
        return Card(glyph, title, description, row);
    }

    private static List<(int Value, string Text)> Minutes(int[] values) => values.Select(v => (v, $"{v} perc")).ToList();

    /// <summary>The option closest to a value set elsewhere (by hand in the file, or an older default).</summary>
    private static int Nearest(int[] options, int value) => options.MinBy(o => Math.Abs(o - value));

    /// <summary>A monitor: widgets on or off, and which of the (enabled) widgets it shows.</summary>
    private Border MonitorCard(string name, string title, string detail)
    {
        var monitor = Current.Monitor(name);
        var widgets = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var (id, label) in new[]
                 {
                     (WidgetIds.System, "Rendszer"), (WidgetIds.Media, "Média"), (WidgetIds.Audio, "Hang"),
                     (WidgetIds.Pomodoro, "Pomodoro"), (WidgetIds.Timer, "Időzítő"), (WidgetIds.Countdown, "Visszaszámláló"),
                     (WidgetIds.Clipboard, "Vágólap"), (WidgetIds.Tools, "Eszközök"), (WidgetIds.Mouse, "Egér"),
                     (WidgetIds.Headset, "Fejhallgató"), (WidgetIds.Home, "Otthon"),
                 })
        {
            bool globallyOn = Current.Widget(id).Enabled;
            var box = Check(label, !monitor.HiddenWidgets.Contains(id), on =>
                Change(s => s.WithMonitor(name, m => m with
                {
                    HiddenWidgets = on ? m.HiddenWidgets.Where(h => h != id).ToArray() : [.. m.HiddenWidgets, id],
                })));
            box.IsEnabled = monitor.Enabled && globallyOn;
            box.MinWidth = 96; // three in a row next to the switch, the rest below
            box.Margin = new Thickness(0, 0, 8, 0);
            if (!globallyOn) box.ToolTip = "Ez a widget mindenhol ki van kapcsolva (fent).";
            widgets.Children.Add(box);
        }
        var toggle = Switch(monitor.Enabled, on =>
        {
            Change(s => s.WithMonitor(name, m => m with { Enabled = on }));
            ShowPage(keepScroll: true);
        });
        return Card("\uE7F4", title, detail, toggle, below: widgets);
    }

    /// <summary>One settings row: icon, title and description on the left, the control on the right.</summary>
    private static Border Card(string? glyph, string title, string? description, UIElement? control, string? note = null, UIElement? below = null)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (glyph is not null)
        {
            var icon = new TextBlock
            {
                Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 20,
                Margin = new Thickness(0, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            grid.Children.Add(icon);
        }

        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        texts.Children.Add(Text(title, 14, FontWeights.Normal));
        if (description is not null) texts.Children.Add(Secondary(description));
        if (note is not null)
        {
            var n = Secondary(note);
            n.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCautionBrush");
            n.Margin = new Thickness(0, 4, 0, 0);
            texts.Children.Add(n);
        }
        if (below is not null)
        {
            if (below is FrameworkElement fe && fe.Margin == default) fe.Margin = new Thickness(0, 6, 0, 0);
            texts.Children.Add(below);
        }
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        if (control is not null)
        {
            if (control is FrameworkElement c) c.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 2);
            grid.Children.Add(control);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 14, 18, 14),
            Margin = new Thickness(0, 0, 0, 4),
            MinHeight = 68,
            Child = grid,
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    /// <summary>The card's frame and icon around any content (for rows that need more than a title and a control).</summary>
    private static Border Shell(string glyph, UIElement content)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new TextBlock
        {
            Text = glyph, FontFamily = new FontFamily(IconFont), FontSize = 20,
            Margin = new Thickness(0, 4, 18, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        grid.Children.Add(icon);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);
        var card = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18, 14, 18, 14),
            Margin = new Thickness(0, 0, 0, 4),
            Child = grid,
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        return card;
    }

    private static TextBlock Group(string text)
    {
        var t = Text(text, 14, FontWeights.SemiBold);
        t.Margin = new Thickness(2, 18, 0, 8);
        return t;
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

    /// <summary>A free-standing explanation (or, critical, a problem) between the cards.</summary>
    private static TextBlock Note(string text, bool critical = false)
    {
        var t = Secondary(text);
        t.Margin = new Thickness(2, 2, 0, 12);
        if (critical) t.SetResourceReference(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        return t;
    }

    private static ToggleSwitch Switch(bool on, Action<bool> changed)
    {
        var s = new ToggleSwitch { IsOn = on };
        s.Toggled += changed;
        return s;
    }

    private static CheckBox Check(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Margin = new Thickness(0, 0, 24, 0) };
        c.Click += (_, _) => changed(c.IsChecked == true);
        return c;
    }

    private static ComboBox Choice<T>(IReadOnlyList<(T Value, string Text)> items, T current, Action<T> changed)
    {
        var combo = new ComboBox { MinWidth = 200 };
        foreach (var (_, text) in items) combo.Items.Add(text);
        int index = items.ToList().FindIndex(i => EqualityComparer<T>.Default.Equals(i.Value, current));
        combo.SelectedIndex = Math.Max(0, index);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedIndex >= 0) changed(items[combo.SelectedIndex].Value);
        };
        return combo;
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 5, 14, 6) };
        b.Click += (_, _) => click();
        return b;
    }

    private static int NearestDuration(int ms) =>
        new[] { 1000, 1500, 2000, 3000, 5000 }.MinBy(d => Math.Abs(d - ms));

    private static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Warn($"Could not open {folder}: {ex.Message}"); }
    }

    /// <summary>A web page in the default browser.</summary>
    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Could not open {url}: {ex.Message}"); }
    }

    // ---- hotkey recording -----------------------------------------------------------------

    /// <summary>A box that records a key combination: click it, press the keys; Esc: cancel.</summary>
    /// <param name="current">The stored combination (shown when the box is left).</param>
    /// <param name="save">Stores a new combination.</param>
    /// <param name="showProblem">Fills in (or hides) <paramref name="problem"/> after the box is left.</param>
    private TextBox HotkeyBox(Func<string> current, Action<string> save, TextBlock problem, Action<TextBlock> showProblem)
    {
        var box = new TextBox
        {
            Text = Display(current()),
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            MinWidth = 220,
            Cursor = Cursors.Hand,
            TextAlignment = TextAlignment.Center,
        };
        box.GotKeyboardFocus += (_, _) =>
        {
            // While recording, the current hotkey must not fire (and steal the key press).
            _services.SuspendHotkeys(true);
            box.Text = "Nyomd le a kombinációt…";
        };
        box.LostKeyboardFocus += (_, _) =>
        {
            _services.SuspendHotkeys(false);
            box.Text = Display(current());
            showProblem(problem);
        };
        box.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            var mods = Modifiers();
            if (key == Key.Tab && mods is HotkeyModifiers.None or HotkeyModifiers.Shift) return; // keyboard navigation
            e.Handled = true;
            if (key == Key.Escape && mods == HotkeyModifiers.None)
            {
                Keyboard.ClearFocus();
                return;
            }
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            {
                var held = new[] { (HotkeyModifiers.Ctrl, "Ctrl"), (HotkeyModifiers.Alt, "Alt"), (HotkeyModifiers.Shift, "Shift"), (HotkeyModifiers.Win, "Win") }
                    .Where(p => mods.HasFlag(p.Item1)).Select(p => p.Item2);
                box.Text = mods == HotkeyModifiers.None ? "Nyomd le a kombinációt…" : string.Join(" + ", held) + " + …";
                return;
            }
            var hotkey = new Hotkey(mods, KeyInterop.VirtualKeyFromKey(key));
            if (!hotkey.IsValid)
            {
                problem.Text = "Kell mellé Ctrl, Alt, Shift vagy Win (kivéve F13–F24, Pause, Scroll Lock).";
                return;
            }
            if (KeyboardLayouts.AltGrCharacter(hotkey) is { } typed)
            {
                problem.Text = $"A Ctrl+Alt egyben AltGr: a {Display(hotkey.ToString())} a(z) „{typed}” karaktert írja be, ezért nem lehet gyorsbillentyű. Tegyél mellé Shiftet, vagy válassz mást.";
                return;
            }
            save(hotkey.ToString());
            problem.Text = "";
            // Done: leaving the box registers the new hotkey.
            Keyboard.ClearFocus();
        };
        return box;
    }

    /// <param name="registered">Why the registered hotkey does not work, or null.</param>
    private static void ShowHotkeyProblem(TextBlock problem, string hotkey, string? registered)
    {
        string? text = string.IsNullOrWhiteSpace(hotkey) ? null
            : !Hotkey.TryParse(hotkey, out _) ? $"A „{hotkey}” nem érvényes billentyűkombináció."
            : registered;
        problem.Text = text ?? "";
        problem.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static HotkeyModifiers Modifiers()
    {
        var m = HotkeyModifiers.None;
        var k = Keyboard.Modifiers;
        if (k.HasFlag(ModifierKeys.Control)) m |= HotkeyModifiers.Ctrl;
        if (k.HasFlag(ModifierKeys.Alt)) m |= HotkeyModifiers.Alt;
        if (k.HasFlag(ModifierKeys.Shift)) m |= HotkeyModifiers.Shift;
        if (k.HasFlag(ModifierKeys.Windows)) m |= HotkeyModifiers.Win;
        return m;
    }

    /// <summary>"Ctrl+Alt+Shift+M" → "Ctrl + Alt + Shift + M"; empty → "Nincs".</summary>
    private static string Display(string hotkey) =>
        string.IsNullOrWhiteSpace(hotkey) ? "Nincs" : string.Join(" + ", hotkey.Split('+', StringSplitOptions.RemoveEmptyEntries));
}
