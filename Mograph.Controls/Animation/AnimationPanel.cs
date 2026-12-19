using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using T = Mograph.Controls.Timeline.TimelineTheme;

namespace Mograph.Controls.Animation;

/// <summary>
/// The expandable animation view: a header bar with the interpolation tools and a <see cref="CurveEditor"/> beneath it.
/// Collapsed, only the header shows, with a count of the keyframed properties.
/// </summary>
public class AnimationPanel : DockPanel
{
    public static readonly StyledProperty<bool> IsExpandedProperty = AvaloniaProperty.Register<AnimationPanel, bool>(nameof(IsExpanded));
    public static readonly StyledProperty<double> EditorHeightProperty = AvaloniaProperty.Register<AnimationPanel, double>(nameof(EditorHeight), 280);

    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public double EditorHeight { get => GetValue(EditorHeightProperty); set => SetValue(EditorHeightProperty, value); }

    public CurveEditor Editor { get; } = new();

    readonly ToggleButton _expand = new() { Content = "▸  Animation", FontWeight = FontWeight.SemiBold, Padding = new Thickness(8, 2), Background = Brushes.Transparent, Focusable = false };
    readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11, Foreground = new ImmutableSolidColorBrush(T.TextDim), Margin = new Thickness(10, 0) };
    readonly Dictionary<CurveInterpolation, ToggleButton> _modes = [];
    readonly StackPanel _tools;

    public AnimationPanel()
    {
        var header = new Border
        {
            Background = new ImmutableSolidColorBrush(T.Chrome), BorderBrush = new ImmutableSolidColorBrush(T.LaneBorder), BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(6, 3), Height = 34,
        };
        _expand.IsCheckedChanged += (_, _) => IsExpanded = _expand.IsChecked == true;
        ToolTip.SetTip(_expand, "Show the keyframed properties and their curves");

        _tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        _tools.Children.Add(new TextBlock { Text = "Interpolation", FontSize = 11, Foreground = new ImmutableSolidColorBrush(T.TextDim), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        foreach (var (mode, label, tip) in new[]
        {
            (CurveInterpolation.Hold, "Hold", "Keep the value until the next key"),
            (CurveInterpolation.Linear, "Linear", "Straight line to the next key"),
            (CurveInterpolation.Smooth, "Smooth", "Automatic tangents through the neighbouring keys"),
            (CurveInterpolation.Bezier, "Bézier", "Cubic curve with two editable handles"),
            (CurveInterpolation.Quadratic, "Quadratic", "Curve with one editable control point"),
        })
        {
            var b = new ToggleButton { Content = label, Padding = new Thickness(8, 2), FontSize = 12, Focusable = false };
            ToolTip.SetTip(b, tip + " (applies to the selected keys' outgoing segments)");
            b.Click += (_, _) => { Editor.SetInterpolation(mode); Sync(); };
            _modes[mode] = b; _tools.Children.Add(b);
        }
        var normalize = new ToggleButton { Content = "Normalize", IsChecked = true, Padding = new Thickness(8, 2), FontSize = 12, Focusable = false, Margin = new Thickness(12, 0, 0, 0) };
        ToolTip.SetTip(normalize, "Scale each curve to its own range so different units can be read together");
        normalize.IsCheckedChanged += (_, _) => Editor.Normalize = normalize.IsChecked == true;
        var fit = new Button { Content = "Fit", Padding = new Thickness(8, 2), FontSize = 12, Focusable = false };
        ToolTip.SetTip(fit, "Frame the curves vertically (F)");
        fit.Click += (_, _) => Editor.FitValues();
        var delete = new Button { Content = "Delete", Padding = new Thickness(8, 2), FontSize = 12, Focusable = false };
        ToolTip.SetTip(delete, "Delete the selected keys (⌫)");
        delete.Click += (_, _) => Editor.DeleteSelected();
        _tools.Children.Add(normalize); _tools.Children.Add(fit); _tools.Children.Add(delete);

        var help = new TextBlock
        {
            Text = "double-click adds a key · drag keys and handles · shift locks an axis · alt breaks a tangent · right-click for interpolation",
            FontSize = 10, Foreground = new ImmutableSolidColorBrush(T.TextDim), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 4, 0),
        };
        var row = new DockPanel();
        DockPanel.SetDock(_expand, Dock.Left); row.Children.Add(_expand);
        DockPanel.SetDock(_summary, Dock.Left); row.Children.Add(_summary);
        DockPanel.SetDock(_tools, Dock.Left); row.Children.Add(_tools);
        row.Children.Add(help);
        header.Child = row;

        DockPanel.SetDock(header, Dock.Top);
        Children.Add(header);
        Children.Add(Editor);
        Editor.SelectionChanged += Sync;
        Editor.Changed += _ => Sync();
        Sync();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsExpandedProperty || change.Property == EditorHeightProperty) Sync();
    }

    /// <summary>Refresh the header after the curves change from outside.</summary>
    public void Sync()
    {
        _expand.IsChecked = IsExpanded;
        _expand.Content = (IsExpanded ? "▾" : "▸") + "  Animation";
        Editor.IsVisible = IsExpanded; Editor.Height = EditorHeight;
        _tools.IsVisible = IsExpanded;
        var keyed = Editor.Curves.Where(c => c.Keys.Count > 0).ToList();
        var keys = keyed.Sum(c => c.Keys.Count);
        _summary.Text = keyed.Count == 0 ? "no keyframes" : $"{keyed.Count} properties · {keys} keys" + (Editor.SelectedKeys.Count > 0 ? $" · {Editor.SelectedKeys.Count} selected" : "");
        var mode = Editor.SelectedInterpolation;
        foreach (var (m, b) in _modes) { b.IsChecked = mode == m; b.IsEnabled = Editor.SelectedKeys.Count > 0; }
        Editor.InvalidateVisual();
    }
}
