using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Pulse.Core.Clipboard;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// Clipboard history: the recently copied texts, newest first. A click puts a text back on the
/// clipboard (paste it with Ctrl+V); the × removes it. Pause and clear at the top.
/// </summary>
public sealed class ClipboardFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 360;
    private const string RemoveGlyph = "\uE711";

    private readonly ClipboardHistory _history;
    private readonly Func<string, bool> _copy;
    private readonly StackPanel _list = new();
    private readonly TextBlock _count;
    private readonly Border _pause;
    private int _scheduled;

    /// <param name="copy">Puts a text on the clipboard; false if the clipboard was busy.</param>
    /// <param name="openSettings">Opens the settings page; null hides the button.</param>
    public ClipboardFlyout(ClipboardHistory history, Func<string, bool> copy, Action? openSettings)
        : base("Clipboard", "Pulse – vágólap", FlyoutWidth)
    {
        _history = history;
        _copy = copy;

        var title = Text("Vágólap-előzmények", 12, FontWeights.Normal, Palette.Secondary);
        title.VerticalAlignment = VerticalAlignment.Center;
        _count = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _count.VerticalAlignment = VerticalAlignment.Center;
        _count.Margin = new Thickness(6, 0, 0, 0);
        _pause = FlyoutButton("", () => _history.Paused = !_history.Paused, size: 12);
        var clear = FlyoutButton("Mind törlése", () => _history.Clear(), new Thickness(6, 0, 0, 0), size: 12);

        var header = new DockPanel { Margin = new Thickness(2, 0, 0, 10), LastChildFill = false };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_pause);
        buttons.Children.Add(clear);
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(title);
        header.Children.Add(_count);

        var scroll = new ScrollViewer
        {
            Content = _list,
            MaxHeight = 430,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };

        var note = Note("Csak a memóriában van, a Pulse bezárásakor törlődik. A jelszókezelők másolatait kihagyja.");
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.Margin = new Thickness(2, 8, 2, 0);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 6) };
        if (openSettings is not null) footer.Children.Add(FlyoutButton("Beállítások", () => { HideFlyout(); openSettings(); }));

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(scroll);
        stack.Children.Add(note);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render();

    protected override void StartUpdates()
    {
        _history.Changed += OnChanged;
        Render();
    }

    protected override void StopUpdates() => _history.Changed -= OnChanged;

    private void OnChanged(IReadOnlyList<ClipboardEntry> _)
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _scheduled, 0);
                Render();
            }, DispatcherPriority.Normal);
    }

    private void Render()
    {
        var items = _history.Items;
        ((TextBlock)_pause.Child).Text = _history.Paused ? "Folytatás" : "Szüneteltetés";
        _pause.ToolTip = _history.Paused ? "Újra rögzíti a másolt szövegeket" : "Amíg szünetel, a másolt szövegek nem kerülnek a listára";
        _count.Text = items.Count > 0 ? $"· {items.Count}" : "";
        _list.Children.Clear();
        if (items.Count == 0)
        {
            var empty = Small(_history.Paused ? "A rögzítés szünetel." : "Még nincs másolt szöveg. Amit ezután kimásolsz, itt lesz.");
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(2, 4, 2, 4);
            _list.Children.Add(empty);
            return;
        }
        var now = DateTime.Now;
        foreach (var item in items) _list.Children.Add(Row(item, now));
    }

    private Border Row(ClipboardEntry item, DateTime now)
    {
        var text = Text(item.Preview(220), 12.5, FontWeights.Normal, Palette.Foreground);
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxHeight = 36; // two lines
        var when = Small(Ago(now - item.CopiedAt) + (item.Text.Length > 220 ? $" · {item.Text.Length:N0} karakter" : ""));
        when.Margin = new Thickness(0, 2, 0, 0);
        var texts = new StackPanel();
        texts.Children.Add(text);
        texts.Children.Add(when);

        var remove = FlyoutButton(RemoveGlyph, () => _history.Remove(item.Id), icon: true, size: 10);
        remove.Padding = new Thickness(7);
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Visibility = Visibility.Hidden;
        remove.ToolTip = "Eltávolítás a listából";

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(texts);
        Grid.SetColumn(remove, 1);
        grid.Children.Add(remove);

        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 4, 7),
            Margin = new Thickness(0, 0, 0, 4),
            Background = Palette.CardBackground,
            BorderBrush = Palette.CardBorder,
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            ToolTip = "Kattints a vágólapra másoláshoz",
            Child = grid,
        };
        row.MouseEnter += (_, _) => { row.Background = Palette.Hover; remove.Visibility = Visibility.Visible; };
        row.MouseLeave += (_, _) => { row.Background = Palette.CardBackground; remove.Visibility = Visibility.Hidden; };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (_copy(item.Text)) HideFlyout();
        };
        return row;
    }

    private static string Ago(TimeSpan t) => t.TotalSeconds < 60 ? "az imént"
        : t.TotalMinutes < 60 ? $"{(int)t.TotalMinutes} perce"
        : t.TotalHours < 24 ? $"{(int)t.TotalHours} órája"
        : $"{(int)t.TotalDays} napja";
}
