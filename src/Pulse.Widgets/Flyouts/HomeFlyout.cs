using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Core.Home;
using Pulse.Widgets.Home;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// The home panel: the chosen Home Assistant entities as tiles with their live state. A click on
/// a light, plug or TV switches it, on a scene runs it; a blind has up / stop / down, a
/// thermostat − / +; sensors only show their value. The entities are chosen on the settings page.
/// </summary>
public sealed class HomeFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 344;
    private const double TileWidth = 155, TileHeight = 70, Gap = 6;
    private const double WideWidth = TileWidth * 2 + Gap;
    private const double OfflineOpacity = 0.55;

    // Home Assistant's cover features (CoverEntityFeature).
    private const int CoverOpen = 1, CoverClose = 2, CoverStop = 8;

    private enum Kind { Click, Cover, Climate, Read }

    private readonly HomeService _home;
    private readonly Action _openSettings;
    private readonly Border _status;
    private readonly TextBlock _statusGlyph, _statusTitle, _statusText;
    private readonly Border _retry, _statusSettings;
    private readonly Border _empty;
    private readonly WrapPanel _tiles;
    private readonly TextBlock _error;
    private readonly DispatcherTimer _errorTimer;
    private readonly Dictionary<string, TileView> _views = new(StringComparer.Ordinal);
    private readonly SolidColorBrush _onBackground, _onHover;
    private string _key = "";
    private string _layout = "";
    private bool _usable;
    private HomeSnapshot? _pending;
    private int _scheduled;

    /// <param name="openSettings">Opens the home settings page (the entities are chosen there).</param>
    public HomeFlyout(HomeService home, Action openSettings)
        : base("Home", "Pulse – Otthon", FlyoutWidth)
    {
        _home = home;
        _openSettings = openSettings;
        var accent = Palette.Normal.Color;
        _onBackground = Frozen(Color.FromArgb(Palette.IsLight ? (byte)0x2C : (byte)0x3A, accent.R, accent.G, accent.B));
        _onHover = Frozen(Color.FromArgb(Palette.IsLight ? (byte)0x44 : (byte)0x55, accent.R, accent.G, accent.B));

        var title = Text("Otthon", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        _statusGlyph = Text(HomeGlyphs.Offline, 16, FontWeights.Normal, Palette.Secondary, IconFont);
        _statusGlyph.Margin = new Thickness(0, 1, 10, 0);
        DockPanel.SetDock(_statusGlyph, Dock.Left);
        _statusTitle = Text("", 13, FontWeights.SemiBold, Palette.Foreground);
        _statusTitle.TextWrapping = TextWrapping.Wrap;
        _statusText = Note("");
        _statusText.Margin = new Thickness(0, 2, 0, 0);
        _retry = FlyoutButton("Újra", () => _home.Retry());
        _statusSettings = FlyoutButton("Beállítások", OpenSettings, new Thickness(6, 0, 0, 0));
        var statusButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        statusButtons.Children.Add(_retry);
        statusButtons.Children.Add(_statusSettings);
        var statusTexts = new StackPanel();
        statusTexts.Children.Add(_statusTitle);
        statusTexts.Children.Add(_statusText);
        statusTexts.Children.Add(statusButtons);
        var statusDock = new DockPanel();
        statusDock.Children.Add(_statusGlyph);
        statusDock.Children.Add(statusTexts);
        _status = Card(statusDock);

        var choose = FlyoutButton("Eszközök kiválasztása", OpenSettings);
        choose.HorizontalAlignment = HorizontalAlignment.Left;
        choose.Margin = new Thickness(0, 10, 0, 0);
        _empty = Card(Note("Még nincs eszköz a panelen. A beállításokban kiválaszthatod őket a Home Assistantből: lámpákat, konnektorokat, redőnyöket, a tévét, jeleneteket vagy érzékelőket."), choose);

        // The tiles' right margins add up to one gap more than the width.
        _tiles = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, -Gap, 0) };

        _error = Text("", 11.5, FontWeights.Normal, Palette.Critical);
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Margin = new Thickness(2, 2, 2, 8);
        _error.Visibility = Visibility.Collapsed;
        _errorTimer = new DispatcherTimer(TimeSpan.FromSeconds(6), DispatcherPriority.Normal, (_, _) => HideError(), Dispatcher);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 6) };
        footer.Children.Add(FlyoutButton("Beállítások", OpenSettings));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(_status);
        stack.Children.Add(_empty);
        stack.Children.Add(_tiles);
        stack.Children.Add(_error);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render(_home.Snapshot);

    protected override void StartUpdates()
    {
        _home.Changed += OnChanged;
        Render(_home.Snapshot);
    }

    protected override void StopUpdates()
    {
        _home.Changed -= OnChanged;
        _errorTimer.Stop();
    }

    private void OpenSettings()
    {
        HideFlyout();
        _openSettings();
    }

    private void OnChanged(HomeSnapshot state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    // ---- rendering ----------------------------------------------------------------------------

    private void Render(HomeSnapshot s)
    {
        _usable = s.Connected;
        RenderStatus(s);
        _empty.Visibility = s.Tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        string key = string.Join('|', s.Tiles.Select(t => $"{t.EntityId}:{KindOf(t)}:{CoverFeatures(t.State)}"));
        if (key != _key)
        {
            _key = key;
            BuildTiles(s.Tiles);
        }
        foreach (var tile in s.Tiles)
            if (_views.TryGetValue(tile.EntityId, out var view))
            {
                view.Tile = tile;
                Paint(view);
            }

        string layout = $"{key}#{_status.Visibility}{_empty.Visibility}{_error.Visibility}{_statusText.Text.Length > 0}";
        if (layout != _layout)
        {
            _layout = layout;
            Dispatcher.BeginInvoke(Refit, DispatcherPriority.Loaded);
        }
    }

    private void RenderStatus(HomeSnapshot s)
    {
        string? title = null, text = null;
        bool retry = false, settings = false;
        switch (s.Connection)
        {
            case HomeConnectionState.Connected:
                break;
            case HomeConnectionState.Off:
                if (s.Tiles.Count == 0) break; // the empty card says what to do
                title = "Nincs beállítva a kapcsolat";
                text = "Add meg a Home Assistant címét és egy hosszú élettartamú tokent a beállítások Home Assistant oldalán.";
                settings = true;
                break;
            case HomeConnectionState.Connecting:
                title = "Kapcsolódás a Home Assistanthez…";
                break;
            case HomeConnectionState.AuthFailed:
                title = "A Home Assistant nem fogadta el a tokent";
                text = "Készíts újat a Home Assistant profiloldalán (Biztonság → Hosszú élettartamú tokenek), és add meg a beállításokban.";
                settings = true;
                break;
            default:
                title = "Nincs kapcsolat a Home Assistanttel";
                text = s.Problem is { Length: > 0 } p ? $"{p}. Hamarosan újra próbálom." : "Hamarosan újra próbálom.";
                retry = true;
                break;
        }
        _status.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        _statusTitle.Text = title ?? "";
        _statusText.Text = text ?? "";
        _statusText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        _statusGlyph.Foreground = s.Connection == HomeConnectionState.AuthFailed ? Palette.Warning : Palette.Secondary;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        _statusSettings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        _statusSettings.Margin = new Thickness(retry ? 6 : 0, 0, 0, 0);
        ((FrameworkElement)_retry.Parent).Visibility = retry || settings ? Visibility.Visible : Visibility.Collapsed;
    }

    private static Kind KindOf(HomeTileState t) => t.Domain switch
    {
        "cover" => Kind.Cover,
        "climate" => Kind.Climate,
        _ => HomeActions.Primary(t.Domain) is null ? Kind.Read : Kind.Click,
    };

    /// <summary>The cover's buttons; without the attribute all three.</summary>
    private static int CoverFeatures(HaState? s) =>
        s?.Domain == "cover" && s.Number("supported_features") is { } f ? (int)f & (CoverOpen | CoverClose | CoverStop) : CoverOpen | CoverClose | CoverStop;

    private void BuildTiles(IReadOnlyList<HomeTileState> tiles)
    {
        _tiles.Children.Clear();
        _views.Clear();
        foreach (var tile in tiles)
        {
            var view = Build(tile);
            _views[tile.EntityId] = view;
            _tiles.Children.Add(view.Root);
        }
    }

    private TileView Build(HomeTileState tile)
    {
        var kind = KindOf(tile);
        var glyph = Text("", 18, FontWeights.Normal, Palette.Secondary, IconFont);
        var name = Text("", 12.5, FontWeights.SemiBold, Palette.Foreground);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var state = Text("", 11.5, FontWeights.Normal, Palette.Secondary);
        state.TextTrimming = TextTrimming.CharacterEllipsis;
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(name);
        texts.Children.Add(state);

        var root = new Border
        {
            Width = kind is Kind.Cover or Kind.Climate ? WideWidth : TileWidth,
            MinHeight = kind is Kind.Cover or Kind.Climate ? 0 : TileHeight,
            Margin = new Thickness(0, 0, Gap, Gap),
            CornerRadius = new CornerRadius(6),
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            ToolTip = $"{tile.Name}\n{tile.EntityId}",
        };
        var view = new TileView(kind, root, glyph, name, state) { Tile = tile };

        if (kind is Kind.Cover or Kind.Climate)
        {
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (kind == Kind.Cover)
            {
                view.Up = IconButton(HomeGlyphs.Up, "Fel", () => Run(view, HomeActions.Call(view.Tile.EntityId, HomeAction.Open)));
                view.Stop = IconButton(HomeGlyphs.Stop, "Állj", () => Run(view, HomeActions.Call(view.Tile.EntityId, HomeAction.Stop)));
                view.Down = IconButton(HomeGlyphs.Down, "Le", () => Run(view, HomeActions.Call(view.Tile.EntityId, HomeAction.Close)));
                buttons.Children.Add(view.Up);
                buttons.Children.Add(view.Stop);
                buttons.Children.Add(view.Down);
            }
            else
            {
                view.Minus = IconButton(HomeGlyphs.Minus, "Hűvösebb", () => Step(view, -1));
                view.Target = Text("", 13, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
                view.Target.VerticalAlignment = VerticalAlignment.Center;
                view.Target.MinWidth = 52;
                view.Target.TextAlignment = TextAlignment.Center;
                view.Plus = IconButton(HomeGlyphs.Plus, "Melegebb", () => Step(view, +1));
                buttons.Children.Add(view.Minus);
                buttons.Children.Add(view.Target);
                buttons.Children.Add(view.Plus);
            }
            DockPanel.SetDock(buttons, Dock.Right);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            glyph.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(glyph, Dock.Left);
            var dock = new DockPanel();
            dock.Children.Add(buttons);
            dock.Children.Add(glyph);
            dock.Children.Add(texts);
            root.Child = dock;
        }
        else
        {
            glyph.Margin = new Thickness(0, 0, 0, 5);
            var panel = new StackPanel();
            panel.Children.Add(glyph);
            panel.Children.Add(texts);
            root.Child = panel;
        }

        if (kind == Kind.Click)
        {
            root.MouseEnter += (_, _) =>
            {
                view.Hovered = true;
                Paint(view);
            };
            root.MouseLeave += (_, _) =>
            {
                view.Hovered = false;
                Paint(view);
            };
            root.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (HomeActions.Primary(view.Tile.Domain) is { } action) Run(view, HomeActions.Call(view.Tile.EntityId, action));
            };
        }
        return view;
    }

    private Border IconButton(string glyph, string tip, Action onClick)
    {
        var button = FlyoutButton(glyph, onClick, new Thickness(2, 0, 0, 0), icon: true, size: 13);
        button.ToolTip = tip;
        return button;
    }

    private void Paint(TileView view)
    {
        var st = view.Tile.State;
        bool usable = _usable && st is not null && st.State != "unavailable";
        bool on = HomeText.IsOn(st);
        view.Glyph.Text = HomeGlyphs.For(view.Tile.Domain, st);
        view.Glyph.Foreground = on ? Palette.Normal : view.Kind == Kind.Read ? Palette.Foreground : Palette.Secondary;
        view.Name.Text = view.Tile.Name;
        view.State.Text = view.Busy ? "…" : StateText(view);
        view.Root.Opacity = usable ? 1 : OfflineOpacity;
        view.Root.IsEnabled = usable;
        if (view.Kind == Kind.Click)
        {
            view.Root.Cursor = usable ? Cursors.Hand : null;
            view.Root.Background = view.Hovered && usable ? (on ? _onHover : Palette.Hover) : on ? _onBackground : Palette.CardBackground;
        }
        if (view.Kind == Kind.Cover)
        {
            int features = CoverFeatures(st);
            view.Up!.Visibility = (features & CoverOpen) != 0 ? Visibility.Visible : Visibility.Collapsed;
            view.Stop!.Visibility = (features & CoverStop) != 0 ? Visibility.Visible : Visibility.Collapsed;
            view.Down!.Visibility = (features & CoverClose) != 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        if (view.Kind == Kind.Climate)
        {
            double? target = st?.Number("temperature");
            view.Target!.Text = target is { } t ? $"{HomeText.Number(t)} °C" : "–";
            var steps = target is null ? Visibility.Hidden : Visibility.Visible;
            view.Minus!.Visibility = steps;
            view.Plus!.Visibility = steps;
        }
    }

    /// <summary>The tile's second line; a scene or a button says what a click does.</summary>
    private static string StateText(TileView view)
    {
        string text = view.Kind == Kind.Climate && view.Tile.State is { } climate ? HomeText.ClimateNow(climate) : HomeText.State(view.Tile.State);
        if (text.Length > 0 || view.Tile.State is null) return text;
        return HomeActions.Primary(view.Tile.Domain) is { } action ? HomeActions.Label(action, view.Tile.Domain) : "";
    }

    // ---- actions ------------------------------------------------------------------------------

    private void Step(TileView view, int direction)
    {
        if (view.Tile.State is { } st) Run(view, HomeActions.StepTemperature(st, direction));
    }

    private async void Run(TileView view, HomeCall? call)
    {
        if (call is null || view.Busy || !_usable) return;
        view.Busy = true;
        Paint(view);
        string? error;
        try { error = await _home.CallAsync(call); }
        catch (Exception ex) { error = ex.Message; }
        view.Busy = false;
        Paint(view);
        if (error is not null)
        {
            Log.Warn($"Home panel: {call} failed ({error})");
            ShowError($"{view.Tile.Name}: {error}");
        }
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
        _errorTimer.Stop();
        _errorTimer.Start();
        Render(_home.Snapshot);
    }

    private void HideError()
    {
        _errorTimer.Stop();
        _error.Visibility = Visibility.Collapsed;
        Render(_home.Snapshot);
    }

    private static SolidColorBrush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private sealed class TileView(Kind kind, Border root, TextBlock glyph, TextBlock name, TextBlock state)
    {
        public Kind Kind { get; } = kind;
        public Border Root { get; } = root;
        public TextBlock Glyph { get; } = glyph;
        public TextBlock Name { get; } = name;
        public TextBlock State { get; } = state;
        public required HomeTileState Tile { get; set; }
        public bool Busy { get; set; }
        public bool Hovered { get; set; }
        public Border? Up { get; set; }
        public Border? Stop { get; set; }
        public Border? Down { get; set; }
        public Border? Minus { get; set; }
        public Border? Plus { get; set; }
        public TextBlock? Target { get; set; }
    }
}
