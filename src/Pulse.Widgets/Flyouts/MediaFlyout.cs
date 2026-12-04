using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Media;

namespace Pulse.Widgets.Flyouts;

/// <summary>Now-playing panel: big cover, track details, seekable progress and the controls.</summary>
public sealed class MediaFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 360;
    private const double CoverSize = 112;

    private const string GlyphPrevious = "\uE892";
    private const string GlyphNext = "\uE893";
    private const string GlyphPlay = "\uE768";
    private const string GlyphPause = "\uE769";

    private readonly MediaService _media;
    private readonly DispatcherTimer _clock;
    private MediaSnapshot? _pending;
    private int _renderScheduled;
    private MediaSnapshot? _shown;

    private readonly TextBlock _app, _title, _artist, _album, _elapsed, _duration, _empty, _playGlyph;
    private readonly Border _cover;
    private readonly ImageBrush _coverBrush = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _coverNote;
    private readonly ProgressTrack _progress;
    private readonly Border _previous, _play, _next;
    private readonly Border _card;

    public MediaFlyout(MediaService media) : base("Media", "Pulse – lejátszás", FlyoutWidth)
    {
        _media = media;
        _clock = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateProgress(), Dispatcher);

        _app = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _app.Margin = new Thickness(2, 0, 2, 10);

        _coverNote = Text("♪", 40, FontWeights.Normal, Palette.Secondary, new FontFamily("Segoe UI Symbol"));
        _coverNote.HorizontalAlignment = HorizontalAlignment.Center;
        _coverNote.VerticalAlignment = VerticalAlignment.Center;
        _cover = new Border
        {
            Width = CoverSize,
            Height = CoverSize,
            CornerRadius = new CornerRadius(6),
            Background = Palette.Track,
            Child = _coverNote,
        };

        _title = Text("", 16, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _title.TextWrapping = TextWrapping.Wrap;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.MaxHeight = 44;
        _artist = Text("", 13, FontWeights.Normal, Palette.Foreground);
        _artist.TextTrimming = TextTrimming.CharacterEllipsis;
        _artist.Margin = new Thickness(0, 4, 0, 0);
        _album = Small("");
        _album.Margin = new Thickness(0, 2, 0, 0);
        var text = new StackPanel { Margin = new Thickness(14, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_artist);
        text.Children.Add(_album);

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.Children.Add(_cover);
        Grid.SetColumn(text, 1);
        top.Children.Add(text);

        _progress = new ProgressTrack { Height = 14, Margin = new Thickness(0, 14, 0, 0), Track = Palette.Track, Fill = Palette.Normal };
        _progress.SeekRequested += fraction =>
        {
            if (_shown is { CanSeek: true, HasTimeline: true } m) _media.Seek(TimeSpan.FromTicks((long)(m.Duration.Ticks * fraction)));
        };
        _elapsed = Text("", 11.5, FontWeights.Normal, Palette.Secondary);
        _duration = Text("", 11.5, FontWeights.Normal, Palette.Secondary);
        _duration.HorizontalAlignment = HorizontalAlignment.Right;
        var times = new Grid();
        times.Children.Add(_elapsed);
        times.Children.Add(_duration);

        _previous = FlyoutButton(GlyphPrevious, () => _media.Previous(), icon: true, size: 16);
        _play = FlyoutButton(GlyphPlay, () => _media.TogglePlayPause(), new Thickness(10, 0, 10, 0), icon: true, size: 22);
        _playGlyph = (TextBlock)_play.Child;
        _next = FlyoutButton(GlyphNext, () => _media.Next(), icon: true, size: 16);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        controls.Children.Add(_previous);
        controls.Children.Add(_play);
        controls.Children.Add(_next);

        var details = new StackPanel();
        details.Children.Add(top);
        details.Children.Add(_progress);
        details.Children.Add(times);
        details.Children.Add(controls);
        _card = Card(details);

        _empty = Text("Most nem szól semmi.", 13, FontWeights.Normal, Palette.Secondary);
        _empty.Margin = new Thickness(2, 4, 2, 8);

        var stack = new StackPanel();
        stack.Children.Add(_app);
        stack.Children.Add(_card);
        stack.Children.Add(_empty);
        Content = new Border { Padding = new Thickness(14, 12, 14, 6), Child = stack };
    }

    protected override void BeforeShow() => Render(_media.Current);

    protected override void StartUpdates()
    {
        _media.Changed += OnMediaChanged;
        _clock.Start();
        Render(_media.Current);
    }

    protected override void StopUpdates()
    {
        _media.Changed -= OnMediaChanged;
        _clock.Stop();
    }

    private void OnMediaChanged(MediaSnapshot? snapshot)
    {
        Volatile.Write(ref _pending, snapshot);
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _renderScheduled, 0);
                Render(Volatile.Read(ref _pending));
            }, DispatcherPriority.Normal);
    }

    private void Render(MediaSnapshot? m)
    {
        _shown = m;
        _card.Visibility = m is null ? Visibility.Collapsed : Visibility.Visible;
        _empty.Visibility = m is null ? Visibility.Visible : Visibility.Collapsed;
        _app.Text = m is null ? "Lejátszás" : m.AppName;
        if (m is null) return;

        _title.Text = m.Title.Length > 0 ? m.Title : m.AppName;
        _artist.Text = m.Artist;
        _album.Text = m.Album;
        _album.Visibility = m.Album.Length > 0 && m.Album != m.Title ? Visibility.Visible : Visibility.Collapsed;

        if (m.Cover is { } image)
        {
            _coverBrush.ImageSource = image;
            _cover.Background = _coverBrush;
            _coverNote.Visibility = Visibility.Collapsed;
        }
        else
        {
            _cover.Background = Palette.Track;
            _coverNote.Visibility = Visibility.Visible;
        }

        _progress.Fill = m.Accent is { } c
            ? Frozen(new SolidColorBrush(Accent.ForBackground(c, darkBackground: !Palette.IsLight)))
            : Palette.Normal;
        _progress.CanSeek = m.CanSeek && m.HasTimeline;
        _progress.Visibility = m.HasTimeline ? Visibility.Visible : Visibility.Collapsed;
        ((FrameworkElement)_elapsed.Parent).Visibility = m.HasTimeline ? Visibility.Visible : Visibility.Collapsed;

        _playGlyph.Text = m.IsPlaying ? GlyphPause : GlyphPlay;
        SetEnabled(_previous, m.CanPrevious);
        SetEnabled(_play, m.CanPlayPause);
        SetEnabled(_next, m.CanNext);
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        if (_shown is not { HasTimeline: true } m) return;
        var position = m.PositionAt(DateTimeOffset.Now);
        _progress.Value = position.TotalSeconds / m.Duration.TotalSeconds;
        _elapsed.Text = MediaSnapshot.Format(position);
        _duration.Text = MediaSnapshot.Format(m.Duration);
    }

    private static void SetEnabled(Border button, bool enabled)
    {
        button.IsEnabled = enabled;
        button.Opacity = enabled ? 1 : 0.35;
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    /// <summary>Thin rounded progress bar; click to seek when the app allows it.</summary>
    private sealed class ProgressTrack : FrameworkElement
    {
        private double _value;

        public event Action<double>? SeekRequested;

        public Brush Track { get; set; } = Brushes.Gray;

        public Brush Fill { get; set; } = Brushes.White;

        public bool CanSeek
        {
            get => Cursor == Cursors.Hand;
            set => Cursor = value ? Cursors.Hand : null;
        }

        public double Value
        {
            get => _value;
            set
            {
                double v = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1);
                if (Math.Abs(v - _value) < 0.0005) return;
                _value = v;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            // Transparent full-height hit area, 4 px bar in the middle.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            double y = (ActualHeight - 4) / 2;
            dc.DrawRoundedRectangle(Track, null, new Rect(0, y, ActualWidth, 4), 2, 2);
            if (_value > 0) dc.DrawRoundedRectangle(Fill, null, new Rect(0, y, Math.Max(4, ActualWidth * _value), 4), 2, 2);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if (!CanSeek || ActualWidth <= 0) return;
            e.Handled = true;
            SeekRequested?.Invoke(Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1));
        }
    }
}
