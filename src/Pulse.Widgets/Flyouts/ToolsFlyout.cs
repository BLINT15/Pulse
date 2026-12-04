using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pulse.Core.Tools;

namespace Pulse.Widgets.Flyouts;

/// <summary>One tool on the toolbar panel: an icon, a name, and what it is doing now.</summary>
/// <param name="Status">A short line under the name (e.g. "45%"), or null.</param>
/// <param name="Activity">Refreshes the status while the panel is open; null for a tool that never works in the background.</param>
public sealed record ToolTile(string Glyph, string Title, Func<string?> Status, Action Open, IToolProgress? Activity = null);

/// <summary>
/// The toolbar: small tiles for the tools, in a grid. A click opens the tool and closes the panel.
/// New tools are new tiles; the panel itself does not change.
/// </summary>
public sealed class ToolsFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 292;
    private const double TileWidth = 84, TileHeight = 78;

    private readonly IReadOnlyList<ToolTile> _tools;
    private readonly List<(ToolTile Tool, TextBlock Status)> _statusLines = [];
    private int _scheduled;

    public ToolsFlyout(IReadOnlyList<ToolTile> tools)
        : base("Tools", "Pulse – eszközök", FlyoutWidth)
    {
        _tools = tools;

        var title = Text("Eszközök", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 0, 10);

        var grid = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var tool in tools) grid.Children.Add(Tile(tool));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(grid);
        Content = new Border
        {
            Padding = new Thickness(14, 12, 14, 14),
            Child = stack,
        };
    }

    private Border Tile(ToolTile tool)
    {
        var icon = Text(tool.Glyph, 22, FontWeights.Normal, Palette.Foreground, IconFont);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        icon.Margin = new Thickness(0, 2, 0, 6);
        var name = Text(tool.Title, 11.5, FontWeights.Normal, Palette.Foreground);
        name.HorizontalAlignment = HorizontalAlignment.Center;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var status = Text("", 10.5, FontWeights.Normal, Palette.Secondary);
        status.HorizontalAlignment = HorizontalAlignment.Center;
        status.TextTrimming = TextTrimming.CharacterEllipsis;
        _statusLines.Add((tool, status));

        var content = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(icon);
        content.Children.Add(name);
        content.Children.Add(status);

        var tile = new Border
        {
            Width = TileWidth,
            Height = TileHeight,
            Margin = new Thickness(0, 0, 4, 4),
            CornerRadius = new CornerRadius(6),
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new System.Windows.Thickness(1),
            Cursor = Cursors.Hand,
            Child = content,
            ToolTip = tool.Title,
        };
        tile.MouseEnter += (_, _) => tile.Background = Palette.Hover;
        tile.MouseLeave += (_, _) => tile.Background = Palette.CardBackground;
        tile.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            HideFlyout();
            tool.Open();
        };
        return tile;
    }

    protected override void BeforeShow() => RefreshStatus();

    protected override void StartUpdates()
    {
        foreach (var tool in _tools)
            if (tool.Activity is { } a) a.ProgressChanged += OnActivity;
    }

    protected override void StopUpdates()
    {
        foreach (var tool in _tools)
            if (tool.Activity is { } a) a.ProgressChanged -= OnActivity;
    }

    private void OnActivity()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                RefreshStatus();
            }, DispatcherPriority.Background);
    }

    private void RefreshStatus()
    {
        foreach (var (tool, line) in _statusLines)
        {
            string? text = null;
            try { text = tool.Status(); }
            catch (Exception ex) { Pulse.Core.Log.Warn($"Tool status ({tool.Title}): {ex.Message}"); }
            line.Text = text ?? "";
            line.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
