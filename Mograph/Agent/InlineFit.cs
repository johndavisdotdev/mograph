using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Lattice.Controls;

namespace Mograph;

/// <summary>
/// Controls placed inline in Lattice markdown are measured as text runs (no width or height to go by). This finds the
/// width of the message they sit in, and re-measures them when it changes.
/// </summary>
static class InlineFit
{
    public static double Width(Control c, double fallback)
    {
        var host = c.FindAncestorOfType<MarkdownText>();
        return host is { Bounds.Width: > 40 } ? host.Bounds.Width - 4 : fallback;
    }

    /// <summary>Re-measures <paramref name="c"/> whenever its message changes width.</summary>
    public static void Track(Control c)
    {
        MarkdownText? host = null;
        void OnBounds(object? s, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == Visual.BoundsProperty && ((Rect)e.OldValue!).Width != ((Rect)e.NewValue!).Width) c.InvalidateMeasure();
        }
        c.AttachedToVisualTree += (_, _) =>
        {
            // Markdown paragraphs have a fixed line height and clip to it; let this paragraph's lines grow instead.
            if (c.FindAncestorOfType<TextBlock>() is { } paragraph && !double.IsNaN(paragraph.LineHeight)) paragraph.LineHeight = double.NaN;
            host = c.FindAncestorOfType<MarkdownText>();
            if (host is not null) host.PropertyChanged += OnBounds;
            c.InvalidateMeasure();
        };
        c.DetachedFromVisualTree += (_, _) => { if (host is not null) host.PropertyChanged -= OnBounds; host = null; };
    }
}

/// <summary>A bitmap drawn at its pixel size, scaled down to fit the message (and at most a set width).</summary>
sealed class FitImage : Control
{
    readonly Bitmap _bitmap;
    readonly double _max;

    public FitImage(Bitmap bitmap, double max)
    {
        _bitmap = bitmap;
        _max = max;
        InlineFit.Track(this);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = _bitmap.Size;
        var w = Math.Min(Math.Min(size.Width, _max), InlineFit.Width(this, _max));
        return new Size(w, size.Width > 0 ? w * size.Height / size.Width : 0);
    }

    public override void Render(DrawingContext context) =>
        context.DrawImage(_bitmap, new Rect(_bitmap.Size), new Rect(Bounds.Size));
}
