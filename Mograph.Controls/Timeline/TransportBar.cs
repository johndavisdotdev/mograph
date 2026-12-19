using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Mograph.Controls.Timeline;

/// <summary>
/// Transport for a <see cref="TimelineView"/>: go to start, previous beat, play/pause, next beat, go to end, the
/// timecode readout and zoom. Ported from the beats Transport bar.
/// </summary>
public class TransportBar : Border
{
    public static readonly StyledProperty<TimelineView?> TargetProperty = AvaloniaProperty.Register<TransportBar, TimelineView?>(nameof(Target));
    public TimelineView? Target { get => GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    readonly Button _play;
    readonly TextBlock _timecode = new() { FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Foreground = new ImmutableSolidColorBrush(TimelineTheme.TextOnFill), Margin = new Thickness(14, 0) };
    readonly TextBlock _duration = new() { FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = new ImmutableSolidColorBrush(TimelineTheme.TextDim) };
    /// <summary>Extra controls placed at the right end of the bar.</summary>
    public StackPanel Trailing { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };

    public TransportBar()
    {
        Background = new ImmutableSolidColorBrush(TimelineTheme.Chrome);
        BorderBrush = new ImmutableSolidColorBrush(TimelineTheme.LaneBorder);
        BorderThickness = new Thickness(0, 1, 0, 1);
        Padding = new Thickness(8, 4);
        Button B(string glyph, string tip, Action act)
        {
            var b = new Button { Content = glyph, Padding = new Thickness(8, 2), MinWidth = 32, HorizontalContentAlignment = HorizontalAlignment.Center, Focusable = false };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => act();
            return b;
        }
        _play = B("▶", "Play / pause (Space)", () => Target?.Toggle());
        var left = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                B("⏮", "Go to start (↑)", () => { Target?.Seek(0); Target?.RevealTime(0); }),
                B("◀︎◀︎", "Previous beat (←)", () => Target?.GoToPreviousBeat()),
                _play,
                B("▶︎▶︎", "Next beat (→)", () => Target?.GoToNextBeat()),
                B("⏭", "Go to end (↓)", () => { if (Target is { } t) { t.Seek(t.Data.Duration); t.RevealTime(t.Data.Duration); } }),
                _timecode, _duration,
            },
        };
        var zoom = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children = { B("−", "Zoom out (−)", () => Target?.ZoomBy(1 / 1.4)), B("Fit", "Zoom to fit (0)", () => Target?.ZoomToFit()), B("+", "Zoom in (+)", () => Target?.ZoomBy(1.4)) },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(Trailing, 2); grid.Children.Add(Trailing);
        zoom.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(zoom, 3); grid.Children.Add(zoom);
        Child = grid;
    }

    TimelineView? _subscribed;
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != TargetProperty) return;
        if (_subscribed is not null) { _subscribed.PropertyChanged -= OnTargetChanged; _subscribed.ViewportChanged -= OnViewport; }
        _subscribed = Target;
        if (_subscribed is not null) { _subscribed.PropertyChanged += OnTargetChanged; _subscribed.ViewportChanged += OnViewport; }
        Sync();
    }

    void OnTargetChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TimelineView.TimeProperty || e.Property == TimelineView.IsPlayingProperty) Sync();
    }

    void OnViewport(TimelineViewport _) => Sync(); // a new project refits the viewport, so its duration shows here too

    void Sync()
    {
        if (Target is not { } t) return;
        _timecode.Text = Timecode.Format(t.Time, t.Data.Fps);
        _duration.Text = "/ " + Timecode.Format(t.Data.Duration, t.Data.Fps);
        _play.Content = t.IsPlaying ? "❚❚" : "▶";
    }
}
