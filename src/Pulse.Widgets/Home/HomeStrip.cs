using System.Windows;
using System.Windows.Media;
using Pulse.Core.Home;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Home;

/// <summary>Segoe Fluent Icons glyphs of the home widget, its panel and its on-screen notes.</summary>
public static class HomeGlyphs
{
    public const string Home = "\uE80F";
    public const string Light = "\uEA80";
    public const string Plug = "\uE95F";
    public const string Toggle = "\uF19E";
    public const string Tv = "\uE7F4";
    public const string Cover = "\uEC8F";
    public const string Fan = "\uE9F3";
    public const string Thermometer = "\uE9CA";
    public const string Scene = "\uF4A5";
    public const string Script = "\uE768";
    public const string Button = "\uE7C9";
    public const string Sensor = "\uE9D9";
    public const string Motion = "\uE805";
    public const string Person = "\uE77B";
    public const string Locked = "\uE72E";
    public const string Unlocked = "\uE785";
    public const string Sun = "\uE706";
    public const string Automation = "\uE9F5";
    public const string Drop = "\uEB42";
    public const string Bell = "\uEA8F";

    public const string Up = "\uE74A";
    public const string Down = "\uE74B";
    public const string Stop = "\uE71A";
    public const string Plus = "\uE710";
    public const string Minus = "\uE738";
    public const string Offline = "\uEB5E";

    /// <summary>The entity's icon by its kind (and for a lock or a sensor, by its state or class).</summary>
    public static string For(string domain, HaState? state)
    {
        string? deviceClass = state?.Text("device_class");
        return domain switch
        {
            "light" => Light,
            "switch" => deviceClass == "switch" ? Toggle : Plug,
            "input_boolean" => Toggle,
            "media_player" or "remote" => Tv,
            "cover" => Cover,
            "fan" => Fan,
            "climate" or "water_heater" => Thermometer,
            "scene" => Scene,
            "script" => Script,
            "button" or "input_button" => Button,
            "automation" => Automation,
            "humidifier" => Drop,
            "siren" => Bell,
            "lock" => state?.State is "unlocked" or "open" or "unlocking" ? Unlocked : Locked,
            "person" or "device_tracker" => Person,
            "weather" or "sun" => Sun,
            "binary_sensor" when deviceClass is "motion" or "occupancy" or "presence" => Motion,
            "binary_sensor" when deviceClass is "moisture" => Drop,
            "sensor" when deviceClass is "temperature" => Thermometer,
            "sensor" when deviceClass is "humidity" or "moisture" => Drop,
            _ => Sensor,
        };
    }
}

/// <summary>Hungarian texts of the taskbar widget.</summary>
public static class HomeWidgetText
{
    /// <summary>How much the widget fades while there is no connection.</summary>
    public const double OfflineOpacity = 0.45;

    /// <summary>The widget's second line: how many things are on, or what is wrong.</summary>
    public static string Summary(HomeSnapshot s) => s.Connection switch
    {
        HomeConnectionState.Connected when s.SwitchableCount > 0 => s.OnCount == 0 ? "Minden ki" : $"{s.OnCount} bekapcsolva",
        // Only sensors and the like on the panel: the first one's value.
        HomeConnectionState.Connected => s.Tiles.FirstOrDefault(t => t.State is not null) is { } first ? HomeText.State(first.State) : "Nincs adat",
        HomeConnectionState.AuthFailed => "Hibás token",
        HomeConnectionState.Connecting => "Kapcsolódás…",
        _ => "Nincs kapcsolat",
    };
}

/// <summary>Widths in DIPs; must match the request.</summary>
internal static class HomeLayout
{
    public const double FullWidth = 128; // "12 bekapcsolva" fits
    public const double CompactWidth = 54;
    public const double IconWidth = 36;
    public const double GlyphWidth = 24;
}

/// <summary>
/// A house and how many of the panel's lights, plugs and TVs are on (full size: "Otthon" above
/// it). Accent-colored while something is on; faded without a connection.
/// </summary>
internal sealed class HomeStrip : FrameworkElement
{
    public SizeLevel Level { get; set; } = SizeLevel.Full;
    public Palette Palette { get; set; } = Palette.Dark;
    public HomeSnapshot State { get; set; } = HomeSnapshot.Empty;
    public bool Hovered { get; set; }
    public bool Pressed { get; set; }

    protected override void OnRender(DrawingContext dc)
    {
        if (Level == SizeLevel.Hidden || ActualHeight <= 0) return;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var s = State;
        bool connected = s.Connected;
        bool anyOn = connected && s.OnCount > 0;
        var accent = s.Connection == HomeConnectionState.AuthFailed ? Palette.Warning : anyOn ? Palette.Normal : Palette.Foreground;
        var area = new Rect(3, 0, Math.Max(0, ActualWidth - 6), ActualHeight);
        string count = connected && s.SwitchableCount > 0 ? s.OnCount.ToString() : "";

        if (Level == SizeLevel.Icon)
        {
            if (!IconChrome.Own) IconChrome.Draw(dc, RenderSize, Palette, Hovered, Pressed);
            else if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
            if (!connected) dc.PushOpacity(HomeWidgetText.OfflineOpacity);
            if (count.Length == 0)
            {
                StripDraw.Center(dc, StripDraw.Text(HomeGlyphs.Home, StripDraw.IconFace, 16, accent, ppd), new Rect(RenderSize));
            }
            else
            {
                var value = StripDraw.Text(count, StripDraw.TimeFace, 13, Palette.Foreground, ppd);
                var house = StripDraw.Text(HomeGlyphs.Home, StripDraw.IconFace, 9, accent, ppd);
                double total = value.Height + house.Height - 3;
                double top = (ActualHeight - total) / 2;
                dc.DrawText(value, new Point((ActualWidth - value.Width) / 2, top));
                dc.DrawText(house, new Point((ActualWidth - house.Width) / 2, top + value.Height - 3));
            }
            if (!connected) dc.Pop();
            return;
        }

        if (Hovered) StripDraw.Highlight(dc, Palette, area, ActualHeight, Pressed);
        if (!connected) dc.PushOpacity(HomeWidgetText.OfflineOpacity);

        var glyphArea = new Rect(area.Left, 0, HomeLayout.GlyphWidth, ActualHeight);
        StripDraw.Center(dc, StripDraw.Text(HomeGlyphs.Home, StripDraw.IconFace, 15, accent, ppd), glyphArea);
        var textArea = new Rect(glyphArea.Right + 3, 0, Math.Max(0, area.Right - glyphArea.Right - 4), ActualHeight);

        if (Level == SizeLevel.Full)
        {
            var label = StripDraw.Text("Otthon", StripDraw.LabelFace, 10, Palette.Secondary, ppd, textArea.Width);
            var summary = StripDraw.Text(HomeWidgetText.Summary(s), StripDraw.TimeFace, 12.5,
                s.Connection == HomeConnectionState.AuthFailed ? Palette.Warning : Palette.Foreground, ppd, textArea.Width);
            double total = label.Height + summary.Height - 4;
            double top = Math.Max(1, (ActualHeight - total) / 2);
            dc.DrawText(label, new Point(textArea.Left, top));
            dc.DrawText(summary, new Point(textArea.Left, top + label.Height - 4));
        }
        else
        {
            var value = StripDraw.Text(count.Length > 0 ? count : "–", StripDraw.TimeFace, 14, Palette.Foreground, ppd, textArea.Width);
            dc.DrawText(value, new Point(textArea.Left, Math.Max(1, (ActualHeight - value.Height) / 2)));
        }
        if (!connected) dc.Pop();
    }
}
