using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Media.Audio;
using Pulse.Widgets.Audio;
using Pulse.Widgets.Controls;

namespace Pulse.Widgets.Flyouts;

/// <summary>Audio panel: pick the output, its volume and mute, the microphone's mute and level.</summary>
public sealed class AudioFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 340;

    private readonly AudioDevices _audio;
    private readonly Func<IReadOnlyCollection<string>> _hiddenOutputs;
    private readonly Action _toggleMicrophone;
    private readonly StackPanel _outputs = new();
    private readonly ValueTrack _outputVolume, _micVolume;
    private readonly TextBlock _outputPercent, _micPercent, _micName, _noMic;
    private readonly Border _outputMute, _micMute;
    private readonly FrameworkElement _micRows;
    private AudioState _shown = AudioState.Empty;
    private AudioState? _pending;
    private int _renderScheduled;
    private string? _switchingTo;

    /// <param name="hiddenOutputs">Output ids the user left out of the switcher (settings).</param>
    /// <param name="toggleMicrophone">Mute/unmute with the on-screen indicator, like the hotkey.</param>
    /// <param name="openSettings">Opens Pulse's settings window; null hides the button.</param>
    public AudioFlyout(AudioDevices audio, Func<IReadOnlyCollection<string>> hiddenOutputs, Action toggleMicrophone, Action? openSettings)
        : base("Audio", "Pulse – hang", FlyoutWidth)
    {
        _audio = audio;
        _hiddenOutputs = hiddenOutputs;
        _toggleMicrophone = toggleMicrophone;

        var title = Text("Hang", 12, FontWeights.Normal, Palette.Secondary);
        title.Margin = new Thickness(2, 0, 2, 10);

        // Output: the device list, then volume and mute of the default one.
        _outputVolume = Track();
        _outputVolume.ValueChanging += v =>
        {
            if (_shown.Output is not { } o) return;
            _audio.SetVolume(o.Id, (float)v);
            _outputPercent!.Text = Percent(v);
        };
        _outputPercent = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _outputMute = FlyoutButton(AudioGlyphs.Volume, () =>
        {
            if (_shown.Output is { } o) _audio.SetMute(o.Id, !o.Muted);
        }, icon: true, size: 15);
        var outputCard = Card(Label("Kimenet"), _outputs, SliderRow(_outputMute, _outputVolume, _outputPercent));

        // Microphone.
        _micName = Text("", 13, FontWeights.Normal, Palette.Foreground);
        _micName.TextTrimming = TextTrimming.CharacterEllipsis;
        _micName.VerticalAlignment = VerticalAlignment.Center;
        _micVolume = Track();
        _micVolume.ValueChanging += v =>
        {
            if (_shown.Input is not { } i) return;
            _audio.SetVolume(i.Id, (float)v);
            _micPercent!.Text = Percent(v);
        };
        _micPercent = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _micMute = FlyoutButton(AudioGlyphs.Microphone, () => _toggleMicrophone(), icon: true, size: 15);
        var micHeader = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        micHeader.Children.Add(_micName);
        var micRows = new StackPanel();
        micRows.Children.Add(micHeader);
        micRows.Children.Add(SliderRow(_micMute, _micVolume, _micPercent));
        _micRows = micRows;
        _noMic = Small("Nincs mikrofon.");
        var micCard = Card(Label("Mikrofon"), _micRows, _noMic);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 2, 0, 6) };
        footer.Children.Add(FlyoutButton("Windows hangbeállítások", OpenSoundSettings));
        if (openSettings is not null) footer.Children.Add(FlyoutButton("Beállítások", () => { HideFlyout(); openSettings(); }, new Thickness(6, 0, 0, 0)));

        var stack = new StackPanel();
        stack.Children.Add(title);
        stack.Children.Add(outputCard);
        stack.Children.Add(micCard);
        stack.Children.Add(footer);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render(_audio.Current);

    protected override void StartUpdates()
    {
        _audio.Changed += OnAudioChanged;
        _audio.RequestRefresh();
        Render(_audio.Current);
    }

    protected override void StopUpdates() => _audio.Changed -= OnAudioChanged;

    private void OnAudioChanged(AudioState state)
    {
        Volatile.Write(ref _pending, state);
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _renderScheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void Render(AudioState state)
    {
        _shown = state;
        if (state.Output?.Id == _switchingTo) _switchingTo = null;

        // Device list (the current default is always listed, even when hidden).
        var hidden = _hiddenOutputs();
        _outputs.Children.Clear();
        foreach (var o in state.Outputs.Where(o => o.IsDefault || !hidden.Contains(o.Id)))
            _outputs.Children.Add(Row(o, selected: _switchingTo is null ? o.IsDefault : o.Id == _switchingTo));
        if (_outputs.Children.Count == 0) _outputs.Children.Add(Small("Nincs aktív hangkimenet."));

        if (state.Output is { } output)
        {
            if (!_outputVolume.IsDragging) _outputVolume.Value = output.Volume;
            _outputPercent.Text = output.Muted ? "néma" : Percent(output.Volume);
            ((TextBlock)_outputMute.Child).Text = AudioGlyphs.ForLevel(output.Volume, output.Muted);
            _outputVolume.Opacity = output.Muted ? 0.5 : 1;
        }

        if (state.Input is { } mic)
        {
            _micRows.Visibility = Visibility.Visible;
            _noMic.Visibility = Visibility.Collapsed;
            _micName.Text = mic.Name;
            _micName.ToolTip = mic.FullName;
            if (!_micVolume.IsDragging) _micVolume.Value = mic.Volume;
            _micPercent.Text = mic.Muted ? "néma" : Percent(mic.Volume);
            var glyph = (TextBlock)_micMute.Child;
            glyph.Text = mic.Muted ? AudioGlyphs.MicrophoneOff : AudioGlyphs.Microphone;
            glyph.Foreground = mic.Muted ? Palette.Critical : Palette.Foreground;
            _micMute.ToolTip = mic.Muted ? "Mikrofon bekapcsolása" : "Mikrofon némítása";
            _micVolume.Opacity = mic.Muted ? 0.5 : 1;
        }
        else
        {
            _micRows.Visibility = Visibility.Collapsed;
            _noMic.Visibility = Visibility.Visible;
        }
    }

    private Border Row(AudioEndpoint endpoint, bool selected)
    {
        var check = Text(selected ? AudioGlyphs.Check : "", 12, FontWeights.Normal, Palette.Normal, IconFont);
        check.VerticalAlignment = VerticalAlignment.Center;
        var glyph = Text(AudioGlyphs.ForKind(endpoint.Kind), 15, FontWeights.Normal, Palette.Foreground, IconFont);
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var name = Text(endpoint.Name, 13, selected ? FontWeights.SemiBold : FontWeights.Normal, Palette.Foreground);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(check);
        Grid.SetColumn(glyph, 1);
        grid.Children.Add(glyph);
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);

        var normal = selected ? Palette.Hover : Palette.HitTestable;
        var row = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 7, 6, 7),
            Margin = new Thickness(0, 0, 0, 2),
            Background = normal,
            Cursor = selected ? Cursors.Arrow : Cursors.Hand,
            ToolTip = endpoint.FullName,
            Child = grid,
        };
        row.MouseEnter += (_, _) => row.Background = Palette.Hover;
        row.MouseLeave += (_, _) => row.Background = normal;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            if (selected) return;
            // Show the choice right away; switching to a Bluetooth device can take a moment.
            _switchingTo = endpoint.Id;
            _audio.SetDefaultOutput(endpoint.Id);
            Render(_shown);
        };
        return row;
    }

    private Grid SliderRow(Border button, ValueTrack track, TextBlock percent)
    {
        button.Padding = new Thickness(7, 6, 7, 6);
        button.VerticalAlignment = VerticalAlignment.Center;
        percent.VerticalAlignment = VerticalAlignment.Center;
        percent.TextAlignment = TextAlignment.Right;
        track.Margin = new Thickness(6, 0, 6, 0);
        track.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.Children.Add(button);
        Grid.SetColumn(track, 1);
        grid.Children.Add(track);
        Grid.SetColumn(percent, 2);
        grid.Children.Add(percent);
        return grid;
    }

    private ValueTrack Track()
    {
        var pen = new Pen(Palette.CardBorder, 1);
        pen.Freeze();
        var outer = new SolidColorBrush(Palette.IsLight ? Colors.White : Color.FromRgb(0x45, 0x45, 0x45));
        outer.Freeze();
        return new ValueTrack { Track = Palette.Track, Fill = Palette.Normal, ThumbOuter = outer, ThumbBorder = pen };
    }

    private TextBlock Label(string text)
    {
        var t = Text(text, 12, FontWeights.SemiBold, Palette.Secondary);
        t.Margin = new Thickness(2, 0, 0, 6);
        return t;
    }

    private static string Percent(double v) => $"{v * 100:0}%";

    private void OpenSoundSettings()
    {
        HideFlyout();
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Could not open the sound settings: {ex.Message}"); }
    }
}
