using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Pulse.App.Services;
using Pulse.App.Settings;
using Pulse.App.Tools;
using Pulse.App.Widgets;
using Pulse.Core;
using Pulse.Core.Clipboard;
using Pulse.Core.Dates;
using Pulse.Core.Home;
using Pulse.Core.Input;
using Pulse.Core.Pomodoro;
using Pulse.Core.Security;
using Pulse.Core.Settings;
using Pulse.Core.Timers;
using Pulse.Core.Tools.YouTube;
using Pulse.Media;
using Pulse.Media.Audio;
using Pulse.Sensors;
using Pulse.Sensors.Fps;
using Pulse.Sensors.Peripherals;
using Pulse.Sensors.Providers;
using Pulse.Taskbar;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Audio;
using Pulse.Widgets.Clipboard;
using Pulse.Widgets.Dates;
using Pulse.Widgets.Flyouts;
using Pulse.Widgets.Home;
using Pulse.Widgets.Media;
using Pulse.Widgets.Osd;
using Pulse.Widgets.Peripherals;
using Pulse.Widgets.Pomodoro;
using Pulse.Widgets.Taskbar;
using Pulse.Widgets.Theme;
using Pulse.Widgets.Timers;
using Pulse.Widgets.Tools;

namespace Pulse.App;

/// <summary>
/// Command line: --dev opens the developer window at start, --spike adds the F0 test widget,
/// --settings opens the settings window, --hw-render keeps hardware rendering.
/// </summary>
public partial class App : Application
{
    private static readonly TimeSpan PerfLogInterval = TimeSpan.FromMinutes(10);
    private const string MicMuteHotkey = "mic-mute";
    private const string HomeHotkeyPrefix = "home-"; // + the row's index

    private Mutex? _singleInstance;
    private SettingsStore? _settings;
    private SensorService? _sensors;
    private TaskbarManager? _manager;
    private SystemEventsWindow? _systemEvents;
    private ControlServer? _control;
    private MediaService? _media;
    private AudioVisualizer? _visualizer;
    private AudioDevices? _audio;
    private FlyoutController<SystemFlyout>? _systemFlyouts;
    private FlyoutController<MediaFlyout>? _mediaFlyouts;
    private FlyoutController<AudioFlyout>? _audioFlyouts;
    private FlyoutController<PomodoroFlyout>? _pomodoroFlyouts;
    private FlyoutController<TimerFlyout>? _timerFlyouts;
    private FlyoutController<CountdownFlyout>? _countdownFlyouts;
    private FlyoutController<ClipboardFlyout>? _clipboardFlyouts;
    private FlyoutController<ToolsFlyout>? _toolsFlyouts;
    private FlyoutController<HomeFlyout>? _homeFlyouts;
    private BatterySlot[] _batteries = [];
    private YouTubeDownloader? _youTube;
    private YouTubeWindow? _youTubeWindow;
    private PomodoroService? _pomodoro;
    private TimerService? _timers;
    private CountdownService? _countdown;
    private string? _profile; // --profile: settings and secrets in this folder
    private ClipboardHistory? _clipboard;
    private ClipboardWatcher? _clipboardWatcher;
    private AlertService? _alerts;
    private FrameRateMonitor? _frameRate;
    private LockKeyWatcher? _lockKeys;
    private OsdPresenter? _osd;
    private HotkeyService? _hotkeys;
    private TrayIcon? _tray;
    private GameMode? _gameMode;
    private UpdateService? _updates;
    private SecretStore? _secrets;
    private ToastPresenter? _toasts;
    private HomeAssistantBridge? _homeAssistant;
    private HomeService? _home;
    private int _homeHotkeys; // rows registered as "home-0" … "home-(n-1)"
    private SettingsWindow? _settingsWindow;
    private ControlWindow? _devWindow;
    private Timer? _perfTimer;
    private bool _spike;
    private readonly string _logDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse", "logs");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Thread.CurrentThread.Name = "Pulse.Main";

        _singleInstance = new Mutex(true, @"Local\Pulse.SingleInstance", out bool isFirst);
        if (!isFirst)
        {
            // Windows starting us for a click on a notification: the running Pulse already got it.
            if (e.Args.Any(a => a.StartsWith("-ToastActivated", StringComparison.OrdinalIgnoreCase) || a.Equals("-Embedding", StringComparison.OrdinalIgnoreCase)))
            {
                Shutdown();
                return;
            }
            // Started again (Start menu, double click): the running Pulse opens its settings.
            // We were started by the user, so we may hand it the right to come to the front.
            ControlServer.AllowAnyForeground();
            ControlServer.TrySend("settings", TimeSpan.FromSeconds(2));
            Shutdown();
            return;
        }

        Log.Start(_logDir);
        Log.Info($"Pulse {typeof(App).Assembly.GetName().Version} starting. pid={Environment.ProcessId} " +
                 $".NET {Environment.Version} os={Environment.OSVersion.Version} args='{string.Join(' ', e.Args)}'");

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled exception on main UI thread", args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Unhandled exception (fatal)", args.ExceptionObject as Exception);
        // After a crash or hang Windows starts us again (if we ran for at least a minute).
        Safely("restart after crash", () => RestartRegistration.Register("--restarted"));
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        bool HasFlag(string flag) => e.Args.Contains(flag, StringComparer.OrdinalIgnoreCase);

        // A few small 2D surfaces do not need Direct3D: software rendering keeps the GPU
        // driver's user-mode DLLs (100+ MB on NVIDIA) out of the process. --hw-render restores it.
        if (!HasFlag("--hw-render")) RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        _spike = HasFlag("--spike");

        // --profile <folder>: settings and secrets there instead of %APPDATA%\Pulse (a dev build
        // tried out next to the real settings must not change them).
        int profileAt = Array.FindIndex(e.Args, a => string.Equals(a, "--profile", StringComparison.OrdinalIgnoreCase));
        _profile = profileAt >= 0 && profileAt + 1 < e.Args.Length ? Path.GetFullPath(e.Args[profileAt + 1]) : null;
        if (_profile is not null) Directory.CreateDirectory(_profile);
        var settings = _settings = new SettingsStore(_profile is null ? SettingsStore.DefaultPath : Path.Combine(_profile, "settings.json"));
        var s = settings.Current;
        Log.Info($"Settings: {settings.FilePath} ({settings.LoadedFrom})");

        Palette.Configure(s.Theme, s.Accent);
        IconChrome.Style = s.IconStyle;
        var sensors = _sensors = new SensorService();
        ApplySensors(s);
        var media = _media = new MediaService();
        _visualizer = new AudioVisualizer(media);
        var audio = _audio = new AudioDevices { SwitchCommunications = s.Audio.SwitchCommunications };
        _systemFlyouts = new FlyoutController<SystemFlyout>(
            () => new SystemFlyout(sensors, _frameRate, ShowDeveloperWindow, () => Shutdown()));
        _mediaFlyouts = new FlyoutController<MediaFlyout>(() => new MediaFlyout(media));
        _audioFlyouts = new FlyoutController<AudioFlyout>(
            () => new AudioFlyout(audio, () => settings.Current.Audio.HiddenOutputs, ToggleMicrophone, () => ShowSettings(SettingsWindow.AudioPage)));
        var pomodoro = _pomodoro = new PomodoroService(s.Pomodoro);
        pomodoro.PhaseEnded += t => Dispatcher.BeginInvoke(() => OnPomodoroPhaseEnded(t));
        _pomodoroFlyouts = new FlyoutController<PomodoroFlyout>(
            () => new PomodoroFlyout(pomodoro, () => settings.Current.Pomodoro, () => ShowSettings(SettingsWindow.PomodoroPage)));
        var timers = _timers = new TimerService(s.Timer);
        timers.Finished += t => Dispatcher.BeginInvoke(() => OnTimerFinished(t));
        timers.Chosen += (mode, length) => Dispatcher.BeginInvoke(() => RememberTimer(mode, length));
        _timerFlyouts = new FlyoutController<TimerFlyout>(() => new TimerFlyout(timers, () => ShowSettings(SettingsWindow.TimerPage)));
        var countdown = _countdown = new CountdownService(s.Countdown);
        countdown.Reached += item => Dispatcher.BeginInvoke(() => OnCountdownReached(item));
        _countdownFlyouts = new FlyoutController<CountdownFlyout>(
            () => new CountdownFlyout(countdown, ChooseCountdown, () => ShowSettings(SettingsWindow.CountdownPage)));
        // The batteries of wireless devices; a new kind is one more line here.
        _batteries =
        [
            new BatterySlot(BatteryLook.Mouse, () => new MouseBatteryService(), Dispatcher, reason => _manager?.Configure(ModulesFor, reason)),
            new BatterySlot(BatteryLook.Headset, () => new HeadsetBatteryService(), Dispatcher, reason => _manager?.Configure(ModulesFor, reason)),
        ];
        foreach (var battery in _batteries)
            Safely(battery.Look.LogName.ToLowerInvariant() + " battery", () => battery.Apply(s.Widget(battery.Look.Id).Enabled));
        var clipboard = _clipboard = new ClipboardHistory(s.Clipboard.MaxItems);
        _clipboardFlyouts = new FlyoutController<ClipboardFlyout>(
            () => new ClipboardFlyout(clipboard, text => _clipboardWatcher?.SetText(text) == true, () => ShowSettings(SettingsWindow.ClipboardPage)));
        Safely("clipboard history", () => ApplyClipboard(s));
        Safely("tools", () =>
        {
            var youTube = _youTube = new YouTubeDownloader(new YtDlpInstaller());
            youTube.Finished += job => Dispatcher.BeginInvoke(() => OnDownloadFinished(job));
            // The Instagram login goes to yt-dlp for Instagram links only.
            youTube.CookiesFor = site => site == VideoSite.Instagram ? _secrets?.Get(SecretStore.InstagramCookies) : null;
            _ = Task.Run(youTube.CleanUpOldWork);
            // The toolbar: one tile per tool; a new tool is one more line here.
            _toolsFlyouts = new FlyoutController<ToolsFlyout>(() => new ToolsFlyout(
            [
                new ToolTile("\uE896", "Letöltő", () => DownloadStatus(youTube), () => ShowYouTube(), youTube),
            ]));
        });

        _manager = new TaskbarManager(ModulesFor)
        {
            LayoutOptions = LayoutFor(s),
            SeparatorColor = () => Palette.ForTaskbar().SeparatorColor,
        };
        _manager.ModuleFaulted += (decision, _) => Dispatcher.BeginInvoke(() => OnWidgetFault(decision));
        _systemEvents = new SystemEventsWindow(_manager);

        // Caps / Num / Scroll Lock and Insert indicator (FluentFlyout's "lock keys"), microphone indicator.
        // Optional features must not take the rest of the start-up down with them.
        _osd = new OsdPresenter();
        Safely("lock keys", () => ApplyLockKeys(s));
        Safely("hotkeys", () =>
        {
            _hotkeys = new HotkeyService();
            ApplyHotkeys(s);
        });

        settings.Changed += (old, now) =>
        {
            if (Dispatcher.CheckAccess()) ApplySettings(old, now);
            else Dispatcher.BeginInvoke(() => ApplySettings(old, now));
        };

        _control = new ControlServer(_manager, sensors, media, _visualizer, audio, settings, new ControlHooks(
            ShowFlyout: ShowFlyoutOnTaskbar,
            HideFlyouts: HideFlyouts,
            ShowLockKey: ShowLockKey,
            DescribeKeys: () => _lockKeys?.Describe() ?? "lock keys: off (settings)",
            DescribeHotkeys: () => _hotkeys?.Describe() ?? "",
            ToggleMicrophone: ToggleMicrophone,
            ShowMicrophone: ShowMicrophoneIndicator,
            ShowSettings: page => ShowSettings(page),
            Pomodoro: PomodoroCommand,
            Timer: TimerCommand,
            Countdown: CountdownCommand,
            Battery: (id, arg) => _batteries.FirstOrDefault(b => b.Look.Id == id)?.Command(arg) ?? $"{id}: unknown",
            Alerts: AlertsCommand,
            Clipboard: ClipboardCommand,
            YouTube: YouTubeCommand,
            Update: UpdateCommand,
            Fps: FpsCommand,
            HomeAssistant: HomeAssistantCommand,
            Home: HomeCommand,
            GameMode: arg =>
            {
                if (_gameMode is null) return "game mode: not running";
                switch (arg)
                {
                    case "on": _gameMode.Force(true); break;
                    case "off": _gameMode.Force(false); break;
                    case "auto": _gameMode.Force(null); break;
                    case "": break;
                    default: return "usage: game-mode [on|off|auto]";
                }
                return $"{_gameMode.Describe()}; sensors every {(_sensors!.Throttled ? "5 s at least" : $"{_sensors.Interval.TotalSeconds:0} s")}, " +
                       $"taskbar watch {(_manager!.Relaxed ? "relaxed (3 s / 10 s)" : "normal (1 s / 2 s)")}";
            }));
        _control.Start();

        Safely("tray icon", () => _tray = new TrayIcon("Pulse", ShowSettings,
        [
            new TrayCommand("Beállítások", ShowSettings, IsDefault: true),
            new TrayCommand("Naplók megnyitása", OpenLogs),
            new TrayCommand("Fejlesztői ablak", ShowDeveloperWindow),
            null,
            new TrayCommand("Kilépés", () => Shutdown()),
        ]));

        Safely("alerts", () => _alerts = new AlertService(sensors, s.Alerts, (_, title, text) =>
            Dispatcher.BeginInvoke(() => _tray?.ShowNotification(title, text, warning: true, onClick: () => ShowSettings(SettingsWindow.AlertsPage)))));

        Safely("updates", () =>
        {
            var updates = _updates = new UpdateService(s.Updates.Automatic);
            updates.Downloaded += version => Dispatcher.BeginInvoke(() => _tray?.ShowNotification("Frissítés letöltve",
                $"A Pulse {version} a következő indításkor települ. Ha most szeretnéd, kattints ide.", warning: false, onClick: RestartForUpdate));
            if (updates.IsInstalled) Autostart.TakeOverForInstalledCopy();
        });

        Safely("home assistant", () =>
        {
            _secrets = new SecretStore(_profile is null ? SecretStore.DefaultPath : Path.Combine(_profile, "secrets.dat"));
            _toasts = new ToastPresenter(_updates?.AppId);
            var bridge = _homeAssistant = new HomeAssistantBridge(new HomeAssistantSources(
                settings, _secrets, audio, sensors, media,
                id => _batteries.FirstOrDefault(b => b.Look.Id == id)?.Device?.State,
                ShowHomeAssistantNotification,
                _updates?.CurrentVersion ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "?"));
            _systemEvents.Suspending += bridge.Suspend;
            _systemEvents.Resumed += bridge.Resume;
            bridge.Apply(s.HomeAssistant);
        });

        Safely("home", () =>
        {
            var home = _home = new HomeService();
            _homeFlyouts = new FlyoutController<HomeFlyout>(() => new HomeFlyout(home, () => ShowSettings(SettingsWindow.HomePage)));
            if (_secrets is { } secrets)
                secrets.Changed += name =>
                {
                    if (name == SecretStore.HomeAssistantToken) Dispatcher.BeginInvoke(() => Safely("home", () => ConfigureHome(settings.Current)));
                };
            ConfigureHome(s);
        });

        if (HasFlag("--dev")) ShowDeveloperWindow();
        if (HasFlag("--settings")) ShowSettings();

        _sensors.Start();
        Safely("frame rate", () =>
        {
            _frameRate = new FrameRateMonitor();
            _frameRate.Configure(s.Fps.Enabled, s.Fps.OnlyFullscreen);
        });
        // The session manager is requested off the UI thread: its events come on the thread pool anyway.
        _ = Task.Run(media.StartAsync);
        _visualizer.Start();
        audio.Start();
        _manager.Start();

        Safely("game mode", () =>
        {
            _gameMode = new GameMode();
            _gameMode.Changed += _ => ApplyGameMode(entering: _gameMode.Active);
        });

        _perfTimer = new Timer(_ => Log.Info("Perf: " + PerfInfo.Describe()), null, PerfLogInterval, PerfLogInterval);
    }

    // ---- settings -----------------------------------------------------------------------

    /// <summary>The widgets of one taskbar (watcher thread): which ones, on which side, which monitors.</summary>
    private IReadOnlyList<ModuleDefinition> ModulesFor(TaskbarInfo info)
    {
        var s = _settings!.Current;
        var monitor = s.Monitor(info.MonitorName);
        if (!monitor.Enabled) return [];

        var modules = new List<ModuleDefinition>();
        // Clicks arrive on the taskbar UI thread; the flyouts live on the main UI thread.
        if (s.SystemWidget.Enabled && monitor.Shows(WidgetIds.System))
            modules.Add(Placed(SystemWidget.Definition(_sensors!, _frameRate, a => Dispatcher.BeginInvoke(() => _systemFlyouts!.Toggle(a))), s));
        if (s.MediaWidget.Enabled && monitor.Shows(WidgetIds.Media))
            modules.Add(Placed(MediaWidget.Definition(_media!, _visualizer!, a => Dispatcher.BeginInvoke(() => _mediaFlyouts!.Toggle(a)),
                new MediaWidgetOptions(s.Visualizer, s.VisualizerColor == AccentSource.Cover, s.MediaButtons)), s));
        if (s.AudioWidget.Enabled && monitor.Shows(WidgetIds.Audio))
            modules.Add(Placed(AudioWidget.Definition(_audio!, a => Dispatcher.BeginInvoke(() => _audioFlyouts!.Toggle(a)),
                () => Dispatcher.BeginInvoke(ToggleMicrophone)), s));
        if (s.PomodoroWidget.Enabled && monitor.Shows(WidgetIds.Pomodoro))
            modules.Add(Placed(PomodoroWidget.Definition(_pomodoro!, a => Dispatcher.BeginInvoke(() => _pomodoroFlyouts!.Toggle(a)),
                () => Dispatcher.BeginInvoke(_pomodoro!.Toggle)), s));
        if (s.ShowsWidget(WidgetIds.Timer) && monitor.Shows(WidgetIds.Timer))
            modules.Add(Placed(TimerWidget.Definition(_timers!, a => Dispatcher.BeginInvoke(() => _timerFlyouts!.Toggle(a)),
                () => Dispatcher.BeginInvoke(_timers!.Toggle)), s));
        if (s.ShowsWidget(WidgetIds.Countdown) && monitor.Shows(WidgetIds.Countdown))
            modules.Add(Placed(CountdownWidget.Definition(_countdown!, s.Countdown.Format,
                a => Dispatcher.BeginInvoke(() => _countdownFlyouts!.Toggle(a))), s));
        if (s.ClipboardWidget.Enabled && monitor.Shows(WidgetIds.Clipboard))
            modules.Add(Placed(ClipboardWidget.Definition(_clipboard!, a => Dispatcher.BeginInvoke(() => _clipboardFlyouts!.Toggle(a))), s));
        if (s.ToolsWidget.Enabled && monitor.Shows(WidgetIds.Tools) && _toolsFlyouts is not null)
            modules.Add(Placed(ToolsWidget.Definition(_youTube, a => Dispatcher.BeginInvoke(() => _toolsFlyouts.Toggle(a))), s));
        if (s.ShowsWidget(WidgetIds.Home) && monitor.Shows(WidgetIds.Home) && _home is not null && _homeFlyouts is not null)
            modules.Add(Placed(HomeWidget.Definition(_home, a => Dispatcher.BeginInvoke(() => _homeFlyouts.Toggle(a))), s));
        foreach (var battery in _batteries)
            if (s.ShowsWidget(battery.Look.Id) && monitor.Shows(battery.Look.Id) && battery.Module() is { } module)
                modules.Add(Placed(module, s));
        if (_spike) modules.Add(SpikeWidget.Definition);
        return modules;
    }

    /// <summary>Main UI thread: a widget failed. Only a widget that is turned off for good is worth a notification.</summary>
    private void OnWidgetFault(FaultDecision decision)
    {
        if (!decision.Disabled) return;
        string name = decision.ModuleId switch
        {
            "system" => "Rendszer",
            "media" => "Lejátszás",
            "audio" => "Hang",
            "pomodoro" => "Pomodoro",
            "timer" => "Időzítő",
            "countdown" => "Visszaszámláló",
            "clipboard" => "Vágólap",
            "tools" => "Eszközök",
            "mouse" => "Egér",
            "headset" => "Fejhallgató",
            "home" => "Otthon",
            _ => decision.ModuleId,
        };
        string article = name.Length > 0 && "AÁEÉIÍOÓÖŐUÚÜŰ".Contains(char.ToUpperInvariant(name[0])) ? "Az" : "A";
        _tray?.ShowWarning($"{article} {name} widget kikapcsolt",
            "Rövid időn belül többször hibázott, ezért kikapcsoltam; a többi widget fut tovább. " +
            "A beállítások módosításakor vagy a Pulse újraindításakor újra próbálkozom. A részletek a naplóban vannak.");
    }

    /// <summary>The user's side, size limit and order for a widget (its id is the module's id).</summary>
    private static ModuleDefinition Placed(ModuleDefinition module, PulseSettings settings)
    {
        var widget = settings.Widget(module.Request.Id);
        return Placed(module, widget, settings.OrderOf(module.Request.Id));
    }

    private static ModuleDefinition Placed(ModuleDefinition module, WidgetSettings widget, int order) => module with
    {
        Request = module.Request with
        {
            Order = order,
            PreferredZone = widget.Side == WidgetSide.Right ? ZoneKind.AfterIcons : ZoneKind.BeforeIcons,
            NextToIcons = widget.Side == WidgetSide.BesideStart,
            MaxLevel = widget.MaxSize switch
            {
                WidgetSize.Compact => SizeLevel.Compact,
                WidgetSize.Icon => SizeLevel.Icon,
                _ => SizeLevel.Full,
            },
        },
    };

    /// <summary>Separators between the widgets, or the plain gap.</summary>
    private static LayoutOptions LayoutFor(PulseSettings s) => s.WidgetSeparators ? LayoutOptions.WithSeparators : LayoutOptions.Default;

    /// <summary>Main UI thread, after every change (settings window or control pipe).</summary>
    private void ApplySettings(PulseSettings old, PulseSettings now)
    {
        Log.Info("Settings changed");
        Palette.Configure(now.Theme, now.Accent);
        if (now.AffectsTaskbar(old))
        {
            // Read by the widgets and the layout of the rebuilt taskbars.
            IconChrome.Style = now.IconStyle;
            if (_manager is not null) _manager.LayoutOptions = LayoutFor(now);
            _manager?.Configure(ModulesFor, "settings changed");
        }
        ApplySensors(now);
        if (_audio is not null) _audio.SwitchCommunications = now.Audio.SwitchCommunications;
        if (now.LockKeys != old.LockKeys) Safely("lock keys", () => ApplyLockKeys(now));
        if (now.Audio.MicMuteHotkey != old.Audio.MicMuteHotkey) Safely("hotkeys", () => ApplyHotkeys(now));
        if (now.QuietInFullscreen != old.QuietInFullscreen) ApplyGameMode(entering: false);
        if (now.Pomodoro != old.Pomodoro) _pomodoro?.Configure(now.Pomodoro);
        if (now.Timer != old.Timer) _timers?.Configure(now.Timer);
        if (now.Countdown != old.Countdown) _countdown?.Configure(now.Countdown);
        if (now.Alerts != old.Alerts) _alerts?.Configure(now.Alerts);
        if (now.Fps != old.Fps) _frameRate?.Configure(now.Fps.Enabled, now.Fps.OnlyFullscreen);
        if (now.Updates != old.Updates) _updates?.Configure(now.Updates.Automatic);
        if (now.Clipboard != old.Clipboard || now.ClipboardWidget.Enabled != old.ClipboardWidget.Enabled) Safely("clipboard history", () => ApplyClipboard(now));
        foreach (var battery in _batteries)
            if (now.Widget(battery.Look.Id).Enabled != old.Widget(battery.Look.Id).Enabled)
                Safely(battery.Look.LogName.ToLowerInvariant() + " battery", () => battery.Apply(now.Widget(battery.Look.Id).Enabled));
        if (now.HomeAssistant != old.HomeAssistant || now.Audio.HiddenOutputs != old.Audio.HiddenOutputs)
            Safely("home assistant", () => _homeAssistant?.Apply(now.HomeAssistant));
        if (now.Home != old.Home || now.HomeAssistant.Url != old.HomeAssistant.Url || now.HomeWidget.Enabled != old.HomeWidget.Enabled)
            Safely("home", () => ConfigureHome(now));
        if (now.Home.Hotkeys != old.Home.Hotkeys) Safely("hotkeys", () => ApplyHomeHotkeys(now));
    }

    // ---- home assistant --------------------------------------------------------------------

    /// <summary>Any thread: a notification from Home Assistant; a tray balloon (no buttons) if Windows notifications fail.</summary>
    private void ShowHomeAssistantNotification(HaNotification n, string? image, Action<string> onButton)
    {
        string title = n.Title.Length > 0 ? n.Title : "Home Assistant";
        var buttons = n.Actions.Select(a => new ToastButton(a.Action, a.Title)).ToList();
        var expires = n.DurationSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
        if (_toasts?.Show(title, n.Message, image, buttons, expires, "Home Assistant", onButton) != true)
            Dispatcher.BeginInvoke(() => _tray?.ShowNotification(title, n.Message, warning: false));
    }

    /// <summary>Control pipe: home-assistant [retry | leftovers | notify-test]. Never shows the password or token.</summary>
    private string HomeAssistantCommand(string arg)
    {
        if (_homeAssistant is not { } ha) return "home assistant: not running";
        switch (arg)
        {
            case "":
                break;
            case "retry":
                ha.RetryNow();
                break;
            case "leftovers":
                var leftovers = ha.Leftovers;
                return leftovers.Count == 0 ? "no leftover entities" : string.Join("\n", leftovers.Select(l => $"{l.Name}  ({l.Topic})"));
            case "notify-test":
                // A local sample: nothing goes to Home Assistant, a button press is only logged.
                ShowHomeAssistantNotification(
                    new HaNotification("[próba] Home Assistant", "Így jelenik meg egy értesítés a Home Assistantből.", null, null, 30,
                        [new HaNotificationAction("test_ok", "Rendben"), new HaNotificationAction("test_later", "Később")]),
                    null, action => Log.Info($"Home Assistant: test notification button '{action}' (not reported)"));
                return "test notification shown";
            default:
                return "usage: home-assistant [retry | leftovers | notify-test]";
        }
        return ha.Describe();
    }

    // ---- home widget ---------------------------------------------------------------------------

    /// <summary>
    /// What the home service follows: the panel's entities (while the widget is on) and the
    /// hotkeys', at Home Assistant's address with the stored token.
    /// </summary>
    private void ConfigureHome(PulseSettings s)
    {
        if (_home is null) return;
        var home = s.HomeWidget.Enabled ? s.Home : s.Home with { Tiles = [] };
        _home.Configure(home, s.HomeAssistant.Url, _secrets?.Get(SecretStore.HomeAssistantToken));
    }

    /// <summary>The home hotkeys: one per row that has a key and an entity, named by the row's index.</summary>
    private void ApplyHomeHotkeys(PulseSettings s)
    {
        if (_hotkeys is null) return;
        var rows = s.Home.Hotkeys;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            Hotkey? key = null;
            if (row.Hotkey.Length > 0 && row.EntityId.Length > 0)
            {
                if (Hotkey.TryParse(row.Hotkey, out var parsed)) key = parsed;
                else Log.Warn($"Settings: home hotkey '{row.Hotkey}' is not valid; not registered");
            }
            _hotkeys.Set(HomeHotkeyPrefix + i, key, () => RunHomeHotkey(row));
        }
        for (int i = rows.Length; i < _homeHotkeys; i++) _hotkeys.Set(HomeHotkeyPrefix + i, null, () => { });
        _homeHotkeys = rows.Length;
    }

    /// <summary>Main UI thread: a home hotkey was pressed; does its action and, if wanted, says what happened.</summary>
    private void RunHomeHotkey(HomeHotkey row)
    {
        if (_home is not { } home) return;
        _ = RunHomeHotkeyAsync(home, row);
    }

    private async Task RunHomeHotkeyAsync(HomeService home, HomeHotkey row)
    {
        string id = row.EntityId, domain = HaState.DomainOf(id);
        var before = home.StateOf(id);
        string name = _settings?.Current.Home.Tiles.FirstOrDefault(t => t.EntityId == id) is { Name.Length: > 0 } tile ? tile.Name : before?.Name ?? id;
        bool note = _settings?.Current.Home.HotkeyIndicator == true;

        // The new state comes as an event shortly after the call's answer.
        var changed = new TaskCompletionSource<HaState?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(HomeSnapshot _)
        {
            if (home.StateOf(id) is { } now && !ReferenceEquals(now, before)) changed.TrySetResult(now);
        }
        home.Changed += OnChanged;
        try
        {
            string? error = await home.RunAsync(id, row.Action);
            if (error is not null)
            {
                Log.Warn($"Home hotkey {row.Hotkey}: {row.Action} {id} failed ({error})");
                if (note) ShowHomeNote(new OsdContent(HomeGlyphs.For(domain, before), OsdTone.Critical, name, "nem sikerült"));
                return;
            }
            if (!note) return;
            var after = await changed.Task.WaitAsync(TimeSpan.FromSeconds(2)).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : home.StateOf(id), TaskScheduler.Default);
            string state = row.Action == HomeAction.Run || after is null ? HomeActions.Label(row.Action, domain) : HomeText.State(after);
            if (state.Length == 0) state = HomeActions.Label(row.Action, domain);
            ShowHomeNote(new OsdContent(HomeGlyphs.For(domain, after ?? before), HomeText.IsOn(after) ? OsdTone.Accent : OsdTone.Neutral, name, state));
        }
        finally { home.Changed -= OnChanged; }
    }

    private void ShowHomeNote(OsdContent content)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowHomeNote(content));
            return;
        }
        if (_osd is not null) Log.Debug("Home note: " + _osd.Show(content));
    }

    /// <summary>
    /// Control pipe: home [retry | list | run &lt;entity&gt; &lt;action&gt; | hotkey &lt;row&gt;]. The last two
    /// really switch things: only for tests against a test Home Assistant.
    /// </summary>
    private string HomeCommand(string arg)
    {
        if (_home is not { } home) return "home: not running";
        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (parts.FirstOrDefault() ?? "")
        {
            case "":
                return home.Describe();
            case "retry":
                home.Retry();
                return "retrying";
            case "list":
                try
                {
                    var list = home.ListEntitiesAsync().WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                    return $"{list.Count} entities\n" + string.Join("\n", list.Take(60).Select(e => $"  {e.EntityId} | {e.Name} | {e.Area} | {e.State}"));
                }
                catch (Exception ex) { return $"list failed: {ex.Message}"; }
            case "run" when parts.Length == 3 && Enum.TryParse<HomeAction>(parts[2], ignoreCase: true, out var action):
                string? error = home.RunAsync(parts[1], action).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                return error ?? "ok";
            case "hotkey" when parts.Length == 2 && int.TryParse(parts[1], out int row):
                var rows = _settings?.Current.Home.Hotkeys ?? [];
                if (row < 0 || row >= rows.Length) return $"no hotkey row {row}";
                Dispatcher.BeginInvoke(() => RunHomeHotkey(rows[row]));
                return $"hotkey row {row}: {rows[row].Action} {rows[row].EntityId}";
            default:
                return "usage: home [retry | list | run <entity> <action> | hotkey <row>]";
        }
    }

    /// <summary>
    /// The clipboard is only watched while its widget is enabled; turning it off also forgets
    /// what was recorded (the history lives in memory only).
    /// </summary>
    private void ApplyClipboard(PulseSettings s)
    {
        if (_clipboard is null) return;
        _clipboard.Capacity = s.Clipboard.MaxItems;
        if (s.ClipboardWidget.Enabled && _clipboardWatcher is null)
        {
            _clipboardWatcher = new ClipboardWatcher(_clipboard);
        }
        else if (!s.ClipboardWidget.Enabled && _clipboardWatcher is not null)
        {
            _clipboardWatcher.Dispose();
            _clipboardWatcher = null;
            _clipboard.Clear();
            Log.Info("Clipboard history: turned off, history cleared");
        }
    }

    /// <summary>Main UI thread: a Pomodoro phase ran out. A notification says what comes next.</summary>
    private void OnPomodoroPhaseEnded(PomodoroTransition t)
    {
        var p = _settings?.Current.Pomodoro ?? new PomodoroSettings();
        var state = _pomodoro?.State;
        string title, text;
        if (t.Ended == PomodoroPhase.Focus)
        {
            bool longBreak = t.Next == PomodoroPhase.LongBreak;
            int minutes = longBreak ? p.LongBreakMinutes : p.ShortBreakMinutes;
            title = longBreak ? "Kész egy kör: jöhet a hosszú szünet" : "Lejárt a fókuszidő";
            text = $"Jöhet {minutes} perc {(longBreak ? "hosszú " : "")}szünet" +
                   (t.NextRunning ? ", a visszaszámlálás már megy." : ". A tálcán indíthatod.") +
                   (state is { CompletedToday: > 0 } ? $" Ma {state.CompletedToday} fókuszszakasz kész." : "");
        }
        else
        {
            title = "Vége a szünetnek";
            text = t.NextRunning
                ? $"Indul a következő {p.FocusMinutes} perc fókusz."
                : $"Ha készen állsz, indítsd a következő {p.FocusMinutes} percet a tálcán.";
        }
        _tray?.ShowNotification(title, text, warning: false, sound: p.Sound, onClick: OpenPomodoroPanel);
    }

    /// <summary>Opens the Pomodoro panel next to a visible Pomodoro widget (the main taskbar's first).</summary>
    private void OpenPomodoroPanel() => OpenPanel(WidgetIds.Pomodoro, _pomodoroFlyouts, SettingsWindow.PomodoroPage);

    /// <summary>
    /// Opens a widget's panel next to the widget (the main taskbar's first visible one); with no
    /// such widget on any taskbar, its settings page instead.
    /// </summary>
    private void OpenPanel<T>(string widgetId, FlyoutController<T>? flyouts, int settingsPage) where T : FlyoutWindow
    {
        if (_manager is null) return;
        var target = _manager.Status
            .OrderByDescending(st => st.Info.IsPrimary)
            .Select(st => (Status: st, Placement: st.Layout?.Placements.FirstOrDefault(p => p.Id == widgetId && p.Rect.Width > 0)))
            .FirstOrDefault(x => x.Placement is not null);
        if (target.Placement is { } placement) flyouts?.ShowAt(placement.Rect, target.Status.Info.Edge);
        else ShowSettings(settingsPage);
    }

    /// <summary>Main UI thread: the timer ran out.</summary>
    private void OnTimerFinished(TimerState t)
    {
        bool sound = _settings?.Current.Timer.Sound ?? true;
        _tray?.ShowNotification("Lejárt az időzítő", $"{TimeText.Length(t.Length)} telt el. A tálcán vagy a panelen újraindíthatod.",
            warning: false, sound: sound, onClick: () => OpenPanel(WidgetIds.Timer, _timerFlyouts, SettingsWindow.TimerPage));
    }

    /// <summary>Main UI thread: the panel picked a mode or a timer length; remembered for the next start.</summary>
    private void RememberTimer(TimerMode mode, TimeSpan length)
    {
        int seconds = (int)Math.Round(length.TotalSeconds);
        _settings?.Update(s => s.Timer.Mode == mode && s.Timer.Seconds == seconds ? s : s with { Timer = s.Timer with { Mode = mode, Seconds = seconds } });
    }

    /// <summary>Main UI thread: a date came (the notification, if wanted).</summary>
    private void OnCountdownReached(CountdownItem item)
    {
        var c = _settings?.Current.Countdown ?? new CountdownSettings();
        if (!c.Notify) return;
        string title = item.Event.Name.Length > 0 ? $"Elérkezett: {item.Event.Name}" : "Elérkezett a dátum";
        string text = CountdownText.Date(item.Target) + (item.Event.Yearly ? ". Jövőre újra számol." : ".");
        _tray?.ShowNotification(title, text, warning: false, sound: c.Sound,
            onClick: () => OpenPanel(WidgetIds.Countdown, _countdownFlyouts, SettingsWindow.CountdownPage));
    }

    /// <summary>The countdown panel: a date (its id) on the taskbar, or null for the nearest.</summary>
    private void ChooseCountdown(string? id) =>
        _settings?.Update(s => s.Countdown.Shown == id ? s : s with { Countdown = s.Countdown with { Shown = id } });

    private string TimerCommand(string arg)
    {
        if (_timers is null) return "timer: not running";
        var words = arg.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string verb = words.Length > 0 ? words[0] : "";
        string rest = words.Length > 1 ? words[1] : "";
        switch (verb)
        {
            case "": break;
            case "toggle": _timers.Toggle(); break;
            case "sw": _timers.ToggleStopwatch(); break;
            case "sw-reset": _timers.ResetStopwatch(); break;
            case "lap": _timers.Lap(); break;
            case "t": _timers.ToggleTimer(); break;
            case "t-reset": _timers.ResetTimer(); break;
            case "set" or "start" or "add" when TimeText.ParseLength(rest) is { } length:
                if (verb == "add") _timers.AddTime(length);
                else _timers.SetTimer(length, start: verb == "start");
                break;
            case "mode" when rest is "stopwatch" or "timer":
                _timers.SetMode(rest == "timer" ? TimerMode.Timer : TimerMode.Stopwatch);
                break;
            default: return "usage: timer [toggle | sw | sw-reset | lap | t | t-reset | set <length> | start <length> | add <length> | mode stopwatch|timer]";
        }
        return _timers.Describe();
    }

    /// <summary>countdown: the dates; countdown test: the notification of the taskbar's date, as if it came now.</summary>
    private string CountdownCommand(string arg)
    {
        if (_countdown is null) return "countdown: not running";
        if (arg == "test")
        {
            if (_countdown.State.Shown is not { } item) return "countdown: no dates";
            OnCountdownReached(item);
            return $"test notification: {CountdownText.Label(item)}";
        }
        return arg == "" ? _countdown.Describe() : "usage: countdown [test]";
    }

    private string PomodoroCommand(string arg)
    {
        if (_pomodoro is null) return "pomodoro: not running";
        switch (arg)
        {
            case "": break;
            case "start": _pomodoro.Start(); break;
            case "pause": _pomodoro.Pause(); break;
            case "toggle": _pomodoro.Toggle(); break;
            case "skip": _pomodoro.Skip(); break;
            case "reset": _pomodoro.Reset(); break;
            default: return "usage: pomodoro [start|pause|toggle|skip|reset]";
        }
        return _pomodoro.Describe();
    }

    private string AlertsCommand(string arg)
    {
        if (_alerts is null) return "alerts: not running";
        if (arg.StartsWith("test", StringComparison.OrdinalIgnoreCase))
        {
            // Shows what a notification looks like, with made-up numbers; nothing is evaluated.
            var kind = Enum.TryParse<Pulse.Core.Alerts.AlertKind>(arg[4..].Trim(), ignoreCase: true, out var k) ? k : Pulse.Core.Alerts.AlertKind.GpuTemperature;
            var sample = new Pulse.Core.Alerts.AlertEvent(kind, kind is Pulse.Core.Alerts.AlertKind.Memory or Pulse.Core.Alerts.AlertKind.GpuMemory ? 93 : 88, 85, TimeSpan.FromSeconds(16));
            var (title, text) = AlertService.Describe(sample, _sensors?.Latest);
            Dispatcher.BeginInvoke(() => _tray?.ShowNotification("[próba] " + title, text, warning: true, onClick: () => ShowSettings(SettingsWindow.AlertsPage)));
            return $"test notification: {title}";
        }
        return arg == "" ? _alerts.Describe() : "usage: alerts [test GpuTemperature|Memory|GpuMemory]";
    }

    /// <summary>Control pipe: "fps" reports; "fps target &lt;pid&gt;" measures that process (test), "fps target auto" the app in front.</summary>
    private string FpsCommand(string arg)
    {
        if (_frameRate is null) return "fps: not running";
        var parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[0] == "diag")
        {
            _frameRate.Diagnose = parts[1] == "on";
        }
        else if (parts.Length == 2 && parts[0] == "target")
        {
            if (parts[1] == "auto") _frameRate.ForceTarget(0);
            else if (int.TryParse(parts[1], out int pid) && pid > 0) _frameRate.ForceTarget(pid);
            else return "usage: fps [target <pid>|auto|diag on|off]";
        }
        else if (arg != "")
        {
            return "usage: fps [target <pid>|auto|diag on|off]";
        }
        return _frameRate.Describe();
    }

    /// <summary>Control pipe: never prints the copied texts themselves.</summary>
    private string ClipboardCommand(string arg)
    {
        if (_clipboard is null) return "clipboard: not running";
        switch (arg)
        {
            case "": break;
            case "pause": _clipboard.Paused = true; break;
            case "resume": _clipboard.Paused = false; break;
            case "clear": _clipboard.Clear(); break;
            default: return "usage: clipboard [pause|resume|clear]";
        }
        var items = _clipboard.Items;
        return $"clipboard history: {(_clipboardWatcher is null ? "off" : _clipboard.Paused ? "paused" : "recording")}, " +
               $"{items.Count}/{_clipboard.Capacity} entries, {items.Sum(i => i.Text.Length)} characters";
    }

    // ---- updates --------------------------------------------------------------------------

    /// <summary>Installs the downloaded update now: Pulse closes normally and the updater starts the new version.</summary>
    private void RestartForUpdate()
    {
        if (_updates?.PrepareRestart() == true) Shutdown();
    }

    /// <summary>Control pipe: update [check|restart].</summary>
    private string UpdateCommand(string arg)
    {
        if (_updates is null) return "updates: not running";
        switch (arg)
        {
            case "": break;
            case "check":
                _ = _updates.CheckAsync();
                return "update check started (update: see the status)";
            case "restart":
                if (_updates.ReadyVersion is null) return "no downloaded update";
                RestartForUpdate();
                return "restarting into the update";
            default: return "usage: update [check|restart]";
        }
        return _updates.Describe();
    }

    // ---- tools ----------------------------------------------------------------------------

    /// <summary>The YouTube tile's status line: how far the downloads are, nothing when idle.</summary>
    private static string? DownloadStatus(YouTubeDownloader youTube)
    {
        if (youTube.OverallProgress is not { } p) return null;
        int pending = youTube.Jobs.Count(j => !j.IsFinished);
        return pending > 1 ? $"{p * 100:0}% · {pending} db" : $"{p * 100:0}%";
    }

    /// <summary>Opens (or brings forward) the video downloader; a link given here fills the link box.</summary>
    private void ShowYouTube(string? url = null)
    {
        if (_settings is null || _youTube is null) return;
        if (_youTubeWindow is not { IsLoaded: true })
        {
            _youTubeWindow = new YouTubeWindow(_settings, _youTube, _secrets);
            _youTubeWindow.Closed += (_, _) => _youTubeWindow = null;
            _youTubeWindow.Show();
            Log.Info("YouTube window opened");
        }
        else if (_youTubeWindow.WindowState == WindowState.Minimized)
        {
            _youTubeWindow.WindowState = WindowState.Normal;
        }
        if (url is not null) _youTubeWindow.SetLink(url);
        _youTubeWindow.Activate();
    }

    /// <summary>Main UI thread: a download ended. Done: a notification that opens the folder; failed: one that opens the window.</summary>
    private void OnDownloadFinished(DownloadJob job)
    {
        switch (job.Status)
        {
            case JobStatus.Done:
                string what = job.Request.Kind == DownloadKind.Audio ? "MP3" : "videó";
                string where = job.FilePath is { } f ? Path.GetDirectoryName(f) ?? job.Request.Folder : job.Request.Folder;
                _tray?.ShowNotification("Kész a letöltés", $"{job.DisplayTitle} ({what})\n{where}", warning: false,
                    onClick: () =>
                    {
                        if (job.FilePath is { } file && File.Exists(file)) YouTubeWindow.ShowInFolder(file);
                        else ShowYouTube();
                    });
                break;
            case JobStatus.Failed:
                _tray?.ShowNotification("Nem sikerült a letöltés", $"{job.DisplayTitle}\n{job.Error}", warning: true, onClick: () => ShowYouTube());
                break;
        }
    }

    /// <summary>
    /// Control pipe: youtube [open [url] | get &lt;url&gt; video|audio [quality] [folder] | cancel &lt;id&gt; |
    /// retry &lt;id&gt; | clear | update]. The link keeps its case (video ids are case sensitive).
    /// </summary>
    private string YouTubeCommand(string arg)
    {
        if (_youTube is null) return "youtube: not running";
        var parts = arg.Split(' ', 5, StringSplitOptions.RemoveEmptyEntries);
        string verb = parts.Length > 0 ? parts[0].ToLowerInvariant() : "";
        const string usage = "usage: youtube [open [url] | get <url> video|audio [mp4best|mp4720|mp4480|original] [folder] | cancel <id> | retry <id> | clear | update]";
        switch (verb)
        {
            case "":
                break;
            case "open":
                ShowYouTube(parts.Length > 1 ? parts[1] : null);
                return "window opened";
            case "get":
                if (parts.Length < 3 || !VideoLinks.IsWebLink(parts[1])) return usage;
                var kind = parts[2].ToLowerInvariant() switch
                {
                    "video" => DownloadKind.Video,
                    "audio" or "mp3" => DownloadKind.Audio,
                    _ => (DownloadKind?)null,
                };
                var quality = VideoQuality.Mp4Best;
                if (kind is null || (parts.Length > 3 && !Enum.TryParse(parts[3], ignoreCase: true, out quality))) return usage;
                string folder = parts.Length > 4 ? parts[4].Trim('"') : _settings!.Current.YouTube.Folder ?? KnownFolders.Downloads;
                if (!Path.IsPathFullyQualified(folder)) return "the folder must be a full path";
                return $"queued #{_youTube.Enqueue(new DownloadRequest(parts[1], kind.Value, quality, folder))} -> {folder}";
            case "cancel" or "retry" when parts.Length > 1 && long.TryParse(parts[1], out long id):
                if (verb == "cancel") _youTube.Cancel(id);
                else if (_youTube.Retry(id) is { } again) return $"retrying as #{again}";
                break;
            case "clear":
                _youTube.ClearFinished();
                break;
            case "update":
                var youTube = _youTube;
                _ = youTube.Installer.EnsureCurrentAsync(force: true, mayReplace: () => !youTube.IsRunning);
                return "update check started (youtube: see the status)";
            default:
                return usage;
        }
        var login = InstagramCookies.Parse(_secrets?.Get(SecretStore.InstagramCookies));
        string instagram = login switch
        {
            null => "none",
            { HasSession: false } => $"{login.Count} cookies without a session",
            _ => $"yes, {login.Count} cookies, session until {login.SessionExpires?.LocalDateTime.ToString("yyyy-MM-dd") ?? "browser close"}",
        };
        return _youTube.Describe() + $"; instagram login: {instagram}";
    }

    /// <summary>
    /// Game mode (any thread): quieter sampling and taskbar watching while a full-screen app is in
    /// front, and on the way in the memory Pulse can give back goes back to the game.
    /// </summary>
    private void ApplyGameMode(bool entering)
    {
        bool quiet = _gameMode?.Active == true && _settings?.Current.QuietInFullscreen == true;
        if (_sensors is not null) _sensors.Throttled = quiet;
        if (_manager is not null) _manager.Relaxed = quiet;
        if (quiet && entering) Log.Info("Game mode: " + PerfDetails.CollectAggressively().Split(Environment.NewLine)[0]);
    }

    private static void Safely(string what, Action action)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"Could not set up {what}", ex); }
    }

    private void ApplySensors(PulseSettings s)
    {
        if (_sensors is null) return;
        _sensors.Interval = TimeSpan.FromSeconds(s.SensorIntervalSeconds);
        _sensors.CpuMetric = s.CpuMetric == "time" ? CpuMetric.Time : CpuMetric.Utility;
    }

    private void ApplyLockKeys(PulseSettings s)
    {
        if (_osd is not null) _osd.Duration = TimeSpan.FromMilliseconds(s.LockKeys.DurationMs);
        // Without the indicator nothing listens to the keyboard at all.
        if (s.LockKeys.Enabled && _lockKeys is null)
        {
            _lockKeys = new LockKeyWatcher();
            _lockKeys.Toggled += OnLockKey;
        }
        else if (!s.LockKeys.Enabled && _lockKeys is not null)
        {
            _lockKeys.Dispose();
            _lockKeys = null;
            Log.Info("Lock keys: indicator turned off");
        }
    }

    private void OnLockKey(LockKey key, bool on)
    {
        var s = _settings?.Current.LockKeys;
        bool wanted = s is not null && key switch
        {
            LockKey.CapsLock => s.CapsLock,
            LockKey.NumLock => s.NumLock,
            LockKey.ScrollLock => s.ScrollLock,
            LockKey.Insert => s.Insert,
            _ => false,
        };
        if (wanted && _osd is not null) Log.Debug("Lock keys: " + _osd.Show(OsdContent.ForLockKey(key, on)));
    }

    /// <summary>All hotkeys: the microphone's first, so it wins a clash with a home row.</summary>
    private void ApplyHotkeys(PulseSettings s)
    {
        ApplyMicHotkey(s);
        ApplyHomeHotkeys(s);
    }

    private void ApplyMicHotkey(PulseSettings s)
    {
        if (_hotkeys is null) return;
        string text = s.Audio.MicMuteHotkey;
        if (string.IsNullOrWhiteSpace(text))
        {
            _hotkeys.Set(MicMuteHotkey, null, ToggleMicrophone);
            return;
        }
        if (!Hotkey.TryParse(text, out var key))
        {
            Log.Warn($"Settings: microphone hotkey '{text}' is not valid; none registered");
            _hotkeys.Set(MicMuteHotkey, null, ToggleMicrophone);
            return;
        }
        _hotkeys.Set(MicMuteHotkey, key, ToggleMicrophone);
    }

    // ---- actions ------------------------------------------------------------------------

    /// <summary>Hotkey, widget or panel: mute / unmute the default microphone and say so on screen.</summary>
    private void ToggleMicrophone()
    {
        _audio?.ToggleInputMute(mic => Dispatcher.BeginInvoke(() =>
        {
            if (mic is null)
            {
                Log.Info("Microphone: none to toggle");
                return;
            }
            if (_settings?.Current.Audio.MicMuteIndicator == true && _osd is not null)
                Log.Debug("Microphone indicator: " + _osd.Show(OsdContent.ForMicrophone(mic.Muted)));
        }));
    }

    private void ShowSettings() => ShowSettings(-1);

    /// <param name="page">Page to open (0 = General); -1 keeps the current one.</param>
    private void ShowSettings(int page)
    {
        if (_settings is null || _audio is null || _manager is null) return;
        if (_settingsWindow is { IsLoaded: true })
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            _settingsWindow.ShowPage(page);
            _settingsWindow.Activate();
            return;
        }
        var manager = _manager;
        _settingsWindow = new SettingsWindow(new SettingsServices(
            Store: _settings,
            Audio: _audio,
            Taskbars: () => manager.Status,
            SuspendHotkeys: suspend => _hotkeys?.Suspend(suspend),
            MicHotkeyProblem: () => _hotkeys?.Problem(MicMuteHotkey),
            PreviewLockKey: key => Log.Debug("Lock keys preview: " + ShowLockKey(key, null)),
            OpenLogs: OpenLogs,
            ShowDeveloperWindow: ShowDeveloperWindow,
            TestAlert: () => Log.Info("Settings: " + AlertsCommand("test")),
            Updates: _updates,
            RestartForUpdate: RestartForUpdate,
            HomeAssistant: _homeAssistant,
            Secrets: _secrets,
            TestNotification: () => Log.Info("Settings: " + HomeAssistantCommand("notify-test")),
            Home: _home,
            HomeHotkeyProblem: row => _hotkeys?.Problem(HomeHotkeyPrefix + row)));
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.ShowPage(page);
        _settingsWindow.Show();
        _settingsWindow.Activate();
        Log.Info("Settings window opened");
    }

    private void OpenLogs()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_logDir}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Could not open the log folder: {ex.Message}"); }
    }

    private void ShowDeveloperWindow()
    {
        if (_manager is null) return;
        if (_devWindow is { IsLoaded: true })
        {
            if (_devWindow.WindowState == WindowState.Minimized) _devWindow.WindowState = WindowState.Normal;
            _devWindow.Activate();
            return;
        }
        _devWindow = new ControlWindow(_manager);
        _devWindow.Closed += (_, _) => _devWindow = null;
        _devWindow.Show();
    }

    /// <summary>Control pipe: open a flyout as if widget <paramref name="id"/> on taskbar #index was clicked.</summary>
    private string ShowFlyoutOnTaskbar(string id, int index)
    {
        if (_manager is null) return "not running";
        var status = _manager.Status.FirstOrDefault(s => s.Index == index);
        var placement = status?.Layout?.Placements.FirstOrDefault(p => p.Id == id);
        if (status is null || placement is null || placement.Rect.Width <= 0)
            return $"no visible {id} widget on taskbar #{index}";
        Action<RectPx, TaskbarEdge>? show = id switch
        {
            "media" => _mediaFlyouts!.ShowAt,
            "audio" => _audioFlyouts!.ShowAt,
            "system" => _systemFlyouts!.ShowAt,
            "pomodoro" => _pomodoroFlyouts!.ShowAt,
            "timer" => _timerFlyouts!.ShowAt,
            "countdown" => _countdownFlyouts!.ShowAt,
            "clipboard" => _clipboardFlyouts!.ShowAt,
            "tools" => _toolsFlyouts!.ShowAt,
            "home" => _homeFlyouts is { } homeFlyouts ? homeFlyouts.ShowAt : null,
            "mouse" or "headset" => _batteries.First(b => b.Look.Id == id).ShowAt,
            _ => null,
        };
        if (show is null) return $"{id} has no flyout";
        show(placement.Rect, status.Info.Edge);
        return $"{id} flyout opened next to {placement.Rect} on {status.Info.MonitorName}";
    }

    /// <summary>Control pipe: show the indicator for a key with its current state (no key press needed),
    /// optionally on the monitor of taskbar #index instead of the foreground window's.</summary>
    private string ShowLockKey(LockKey key, int? taskbar) =>
        ShowIndicator(OsdContent.ForLockKey(key, LockKeys.IsOn(key)), taskbar);

    /// <summary>Control pipe: the microphone indicator with the current state (nothing is toggled).</summary>
    private string ShowMicrophoneIndicator(int? taskbar) =>
        _audio?.Current.Input is { } mic ? ShowIndicator(OsdContent.ForMicrophone(mic.Muted), taskbar) : "no microphone";

    private string ShowIndicator(OsdContent content, int? taskbar)
    {
        if (_osd is null || _manager is null) return "not running";
        RectPx? monitor = null;
        if (taskbar is { } index)
        {
            if (_manager.Status.FirstOrDefault(s => s.Index == index) is not { } status) return $"no taskbar #{index}";
            monitor = status.Info.MonitorBounds;
        }
        return _osd.Show(content, monitor);
    }

    private void HideFlyouts()
    {
        _systemFlyouts?.Hide();
        _mediaFlyouts?.Hide();
        _audioFlyouts?.Hide();
        _pomodoroFlyouts?.Hide();
        _timerFlyouts?.Hide();
        _countdownFlyouts?.Hide();
        _clipboardFlyouts?.Hide();
        _toolsFlyouts?.Hide();
        _homeFlyouts?.Hide();
        foreach (var battery in _batteries) battery.Hide();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("Pulse shutting down");
        _perfTimer?.Dispose();
        // "offline" to Home Assistant while the network is surely still there.
        try { _homeAssistant?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.Warn($"Home Assistant: stopping failed ({ex.Message})"); }
        try { _home?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.Warn($"Home: stopping failed ({ex.Message})"); }
        _tray?.Dispose();
        _control?.Dispose();
        _hotkeys?.Dispose();
        _systemEvents?.Dispose();
        _manager?.Dispose();
        _lockKeys?.Dispose();
        _alerts?.Dispose();
        _frameRate?.Dispose();
        _pomodoro?.Dispose();
        _timers?.Dispose();
        _countdown?.Dispose();
        foreach (var battery in _batteries) battery.Dispose();
        _clipboardWatcher?.Dispose();
        _youTube?.Dispose(); // stops a running download; its temporary folder goes at the next start
        _updates?.Dispose();
        _osd?.Hide();
        _audio?.Dispose();
        _visualizer?.Dispose();
        _media?.Dispose();
        _sensors?.Dispose();
        if (_perfTimer is not null) Log.Info("Perf at exit: " + PerfInfo.Describe());
        Log.Shutdown(TimeSpan.FromSeconds(2));
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
