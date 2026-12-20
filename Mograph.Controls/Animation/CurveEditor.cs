using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Mograph.Controls.Timeline;
using T = Mograph.Controls.Timeline.TimelineTheme;

namespace Mograph.Controls.Animation;

/// <summary>
/// A graph editor for <see cref="AnimationCurve"/>s. The left column lists the keyframed properties; the graph shares
/// its time axis with a <see cref="TimelineView"/> (same zoom, scroll and playhead), so keys line up with the lanes above.
/// Keys and Bézier handles are dragged in 2D; double-click adds a key; right-click a key to change its interpolation.
/// </summary>
public class CurveEditor : Control
{
    public static readonly StyledProperty<TimelineView?> TimeSourceProperty = AvaloniaProperty.Register<CurveEditor, TimelineView?>(nameof(TimeSource));
    public static readonly StyledProperty<bool> NormalizeProperty = AvaloniaProperty.Register<CurveEditor, bool>(nameof(Normalize), true);

    /// <summary>The timeline whose viewport and playhead this editor follows.</summary>
    public TimelineView? TimeSource { get => GetValue(TimeSourceProperty); set => SetValue(TimeSourceProperty, value); }
    /// <summary>Draw every curve scaled to its own range, so positions, angles and FOV can be read together.</summary>
    public bool Normalize { get => GetValue(NormalizeProperty); set => SetValue(NormalizeProperty, value); }

    IReadOnlyList<AnimationCurve> _curves = [];
    public IReadOnlyList<AnimationCurve> Curves { get => _curves; set { _curves = value; _selection.RemoveWhere(k => CurveOf(k) is null); if (_active is not null && !value.Contains(_active)) _active = null; InvalidateVisual(); } }

    AnimationCurve? _active;
    /// <summary>The curve being edited: drawn on top, labels its values on the axis, takes keys from double-clicks in empty space.</summary>
    public AnimationCurve? ActiveCurve { get => _active; set { _active = value; InvalidateVisual(); SelectionChanged?.Invoke(); } }

    readonly HashSet<CurveKey> _selection = [];
    public IReadOnlyCollection<CurveKey> SelectedKeys => _selection;

    /// <summary>Keys or handles changed: false while dragging, true once on release (the undoable edge).</summary>
    public event Action<bool>? Changed;
    public event Action? SelectionChanged;

    /// <summary>The interpolation every selected key shares, or null when mixed or nothing is selected.</summary>
    public CurveInterpolation? SelectedInterpolation
    {
        get
        {
            var modes = _selection.Select(k => k.Interpolation).Distinct().ToList();
            return modes.Count == 1 ? modes[0] : null;
        }
    }

    static CurveEditor()
    {
        FocusableProperty.OverrideDefaultValue<CurveEditor>(true);
        ClipToBoundsProperty.OverrideDefaultValue<CurveEditor>(true);
        AffectsRender<CurveEditor>(NormalizeProperty);
    }

    public CurveEditor() => AddHandler(PointerTouchPadGestureMagnifyEvent, (_, e) => { ZoomValues(Math.Exp(e.Delta.X * 2), _lastPointer.Y); e.Handled = true; });

    // ── Geometry ─────────────────────────────────────────────────────────────
    const double StripH = 20, RowH = 26, KeyR = 4.5, HandleR = 3.5, HitPx = 7;
    double HW => T.HeaderWidth;
    double Top => StripH + 10;
    double Bottom => Math.Max(Top + 10, Bounds.Height - 12);
    double LaneW => Math.Max(0, Bounds.Width - HW);
    TimelineViewport VP => TimeSource?.Viewport is { PxPerSecond: > 0 } v ? v : new TimelineViewport(10, 0);
    int Fps => TimeSource?.Data.Fps ?? 30;
    double Now => TimeSource?.Time ?? 0;

    (double Min, double Max) _viewNorm = (-0.08, 1.08), _viewAbs = (-1, 1);
    (double Min, double Max) View { get => Normalize ? _viewNorm : _viewAbs; set { if (Normalize) _viewNorm = value; else _viewAbs = value; } }
    readonly Dictionary<AnimationCurve, (double Min, double Max)> _ranges = [];
    bool _rangesFrozen, _absFitted;

    IEnumerable<AnimationCurve> Keyed => _curves.Where(c => c.Keys.Count > 0);
    IEnumerable<AnimationCurve> Shown => Keyed.Where(c => c.Visible);

    double X(double t) => HW + ViewportMath.TimeToX(t, VP);
    double TimeAt(double x) => ViewportMath.XToTime(x - HW, VP);
    double YOfDisplay(double d) { var (a, b) = View; return Bottom - (d - a) / (b - a) * (Bottom - Top); }
    double DisplayAt(double y) { var (a, b) = View; return a + (Bottom - y) / (Bottom - Top) * (b - a); }
    (double Min, double Max) Range(AnimationCurve c) => _ranges.TryGetValue(c, out var r) ? r : (0, 1);
    double ToDisplay(AnimationCurve c, double v) { if (!Normalize) return v; var (a, b) = Range(c); return (v - a) / (b - a); }
    double FromDisplay(AnimationCurve c, double d) { if (!Normalize) return d; var (a, b) = Range(c); return a + d * (b - a); }
    double Y(AnimationCurve c, double v) => YOfDisplay(ToDisplay(c, v));
    double ValuePerPx(AnimationCurve c) { var (a, b) = View; var d = (b - a) / (Bottom - Top); if (!Normalize) return d; var (ra, rb) = Range(c); return d * (rb - ra); }

    void UpdateRanges()
    {
        if (_rangesFrozen) return;
        _ranges.Clear();
        foreach (var c in Keyed)
        {
            var (a, b) = c.ValueRange();
            if (b - a < 1e-6) { a -= 0.5; b += 0.5; }
            _ranges[c] = (a, b);
        }
        if (!_absFitted && Shown.Any()) { FitAbsolute(); _absFitted = true; }
    }

    void FitAbsolute()
    {
        var shown = Shown.ToList();
        if (shown.Count == 0) return;
        double a = shown.Min(c => Range(c).Min), b = shown.Max(c => Range(c).Max), pad = (b - a) * 0.08;
        _viewAbs = (a - pad, b + pad);
    }

    /// <summary>Frame the value axis on the shown curves (or the active one, unnormalised).</summary>
    public void FitValues()
    {
        _rangesFrozen = false; UpdateRanges();
        if (Normalize) _viewNorm = (-0.08, 1.08);
        else if (_active is { Keys.Count: > 0 } c) { var (a, b) = Range(c); var pad = (b - a) * 0.08; _viewAbs = (a - pad, b + pad); }
        else FitAbsolute();
        InvalidateVisual();
    }

    AnimationCurve? CurveOf(CurveKey k) => _curves.FirstOrDefault(c => c.Keys.Contains(k));

    // ── Timeline link ────────────────────────────────────────────────────────
    TimelineView? _linked;
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TimeSourceProperty)
        {
            if (_linked is not null) { _linked.ViewportChanged -= OnViewport; _linked.PropertyChanged -= OnTimelineProperty; }
            _linked = TimeSource;
            if (_linked is not null) { _linked.ViewportChanged += OnViewport; _linked.PropertyChanged += OnTimelineProperty; }
            InvalidateVisual();
        }
        else if (change.Property == NormalizeProperty) { _rangesFrozen = false; FitValues(); }
    }
    void OnViewport(TimelineViewport _) => InvalidateVisual();
    void OnTimelineProperty(object? s, AvaloniaPropertyChangedEventArgs e) { if (e.Property == TimelineView.TimeProperty) InvalidateVisual(); }

    // ── Drawing ──────────────────────────────────────────────────────────────
    static IBrush B(Color c, double a = 1) => new ImmutableSolidColorBrush(c, a);
    readonly Dictionary<(string, int), FormattedText> _text = [];
    FormattedText Text(string s, int style)
    {
        if (_text.TryGetValue((s, style), out var ft)) return ft;
        if (_text.Count > 2000) _text.Clear();
        var (size, color, weight) = style switch { 1 => (11.0, T.Text, FontWeight.SemiBold), 2 => (10.0, T.TextDim, FontWeight.Normal), _ => (10.0, T.TextDim, FontWeight.Normal) };
        var tf = style == 1 ? new Typeface(FontFamily.Default, FontStyle.Normal, weight) : new Typeface(new FontFamily("Menlo, Consolas, monospace"));
        return _text[(s, style)] = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, size, B(color));
    }

    static double NiceStep(double raw)
    {
        if (raw <= 0 || double.IsNaN(raw)) return 1;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw))); var m = raw / p;
        return (m < 1.5 ? 1 : m < 3.5 ? 2 : m < 7.5 ? 5 : 10) * p;
    }

    static string Fmt(double v, double step) => v.ToString(step >= 1 ? "0" : step >= 0.1 ? "0.0" : step >= 0.01 ? "0.00" : "0.000", CultureInfo.InvariantCulture);

    public override void Render(DrawingContext g)
    {
        var W = Bounds.Width; var H = Bounds.Height;
        g.FillRectangle(B(T.Base), new Rect(0, 0, W, H));
        UpdateRanges();
        var keyed = Keyed.ToList();
        DrawHeader(g, keyed);
        if (LaneW <= 0) return;
        using var clip = g.PushClip(new Rect(HW, 0, LaneW, H));

        // time strip and vertical grid from the timeline's ticks
        var (ticks, step) = ViewportMath.VisibleTicks(VP, LaneW, T.MinTickLabelPx);
        g.FillRectangle(B(T.Chrome), new Rect(HW, 0, LaneW, StripH));
        foreach (var tk in ticks)
        {
            var x = Math.Round(tk.X + HW);
            g.FillRectangle(tk.Major ? B(T.GridMajor, 0.55) : B(T.GridMinor, 0.5), new Rect(x, StripH, 1, H - StripH));
            g.FillRectangle(B(T.GridMajor), tk.Major ? new Rect(x, StripH - 8, 1, 8) : new Rect(x, StripH - 4, 1, 4));
            if (tk.Major) g.DrawText(Text(Timecode.FormatTick(tk.Time, step), 0), new Point(x + 4, 3));
        }
        g.FillRectangle(B(T.LaneBorder), new Rect(HW, StripH - 1, LaneW, 1));

        // horizontal grid in the active curve's units (or the shared units when not normalised)
        DrawValueGrid(g);

        var shown = Shown.ToList();
        if (shown.Count == 0)
        {
            var msg = Text(keyed.Count == 0 ? "No keyframes yet: set the playhead, pose the camera and press K." : "Every keyframed property is hidden.", 2);
            g.DrawText(msg, new Point(HW + (LaneW - msg.Width) / 2, (Top + Bottom - msg.Height) / 2));
        }
        foreach (var c in shown.Where(c => c != _active)) DrawCurve(g, c, _active is null ? 0.95 : 0.35);
        if (_active is { Visible: true } act && shown.Contains(act)) DrawCurve(g, act, 1);

        if (_drag.Kind == DragKind.Box)
        {
            var r = new Rect(_drag.Start, _lastPointer).Normalize();
            g.DrawRectangle(B(T.Selection, 0.06), new Pen(B(T.Selection, 0.5), 1), r);
        }

        var px = Math.Round(X(Now));
        g.FillRectangle(B(T.Playhead), new Rect(px, 0, 1, H));
        var tri = new StreamGeometry();
        using (var c = tri.Open()) { c.BeginFigure(new Point(px - 6, 0), true); c.LineTo(new Point(px + 7, 0)); c.LineTo(new Point(px + 0.5, 9)); c.EndFigure(true); }
        g.DrawGeometry(B(T.Playhead), null, tri);
    }

    void DrawValueGrid(DrawingContext g)
    {
        var (a, b) = View;
        AnimationCurve? units = Normalize ? _active : null;
        double lo, hi;
        if (Normalize && units is null)
        {
            // no shared units: mark each curve's own minimum and maximum
            foreach (var d in new[] { 0.0, 1.0 })
            {
                var y = Math.Round(YOfDisplay(d));
                g.FillRectangle(B(T.GridMajor, 0.7), new Rect(HW, y, LaneW, 1));
                g.DrawText(Text(d == 0 ? "min" : "max", 0), new Point(HW + 4, y - 13));
            }
            return;
        }
        if (units is not null) { lo = FromDisplay(units, a); hi = FromDisplay(units, b); } else { lo = a; hi = b; }
        var step = NiceStep((hi - lo) / Math.Max(1, (Bottom - Top) / 36));
        for (var v = Math.Ceiling(lo / step) * step; v <= hi; v += step)
        {
            var y = Math.Round(units is not null ? Y(units, v) : YOfDisplay(v));
            var zero = Math.Abs(v) < step * 1e-6;
            g.FillRectangle(B(zero ? T.GridMajor : T.GridMinor, zero ? 0.9 : 0.8), new Rect(HW, y, LaneW, 1));
            g.DrawText(Text(Fmt(v, step) + (units?.Unit is { Length: > 0 } u ? " " + u : ""), 0), new Point(HW + 4, y - 13));
        }
    }

    void DrawCurve(DrawingContext g, AnimationCurve c, double alpha)
    {
        var keys = c.Keys;
        var pen = new Pen(B(c.Color, alpha), c == _active ? 2 : 1.5);
        var t0 = keys[0].Time; var t1 = keys[^1].Time;
        double xa = Math.Max(HW, X(t0)), xb = Math.Min(HW + LaneW, X(t1));
        // held before the first key and after the last: dashed
        var dash = new Pen(B(c.Color, alpha * 0.45), 1) { DashStyle = new DashStyle([4, 4], 0) };
        if (X(t0) > HW) g.DrawLine(dash, new Point(HW, Y(c, keys[0].Value)), new Point(X(t0), Y(c, keys[0].Value)));
        if (X(t1) < HW + LaneW) g.DrawLine(dash, new Point(X(t1), Y(c, keys[^1].Value)), new Point(HW + LaneW, Y(c, keys[^1].Value)));
        if (xb > xa && keys.Count > 1)
        {
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                var first = true;
                // sample every 1.5 px, plus the exact key positions so holds step cleanly and corners stay sharp
                var times = new List<double>();
                for (var x = xa; x <= xb; x += 1.5) times.Add(TimeAt(x));
                times.Add(TimeAt(xb));
                foreach (var k in keys) if (X(k.Time) >= xa && X(k.Time) <= xb) { times.Add(k.Time); times.Add(k.Time - 1e-7); }
                times.Sort();
                foreach (var t in times)
                {
                    var p = new Point(X(t), Y(c, c.Evaluate(t)));
                    if (first) { ctx.BeginFigure(p, false); first = false; } else ctx.LineTo(p);
                }
                ctx.EndFigure(false);
            }
            g.DrawGeometry(null, pen, geo);
        }
        // handles of selected keys
        for (var i = 0; i < keys.Count; i++)
        {
            var k = keys[i];
            if (!_selection.Contains(k)) continue;
            foreach (var (isOut, h) in Handles(c, i))
            {
                var kp = new Point(X(k.Time), Y(c, k.Value));
                var hp = new Point(X(k.Time + h.Dt), Y(c, k.Value + h.Dv));
                g.DrawLine(new Pen(B(T.TextDim, 0.9), 1), kp, hp);
                g.DrawEllipse(B(T.Base), new Pen(B(c.Color), 1.5), hp, HandleR, HandleR);
            }
        }
        foreach (var k in keys)
        {
            var x = X(k.Time);
            if (x < HW - 8 || x > HW + LaneW + 8) continue;
            var on = _selection.Contains(k);
            var y = Y(c, k.Value);
            var r = on ? KeyR + 1 : KeyR;
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                if (k.Interpolation is CurveInterpolation.Linear or CurveInterpolation.Hold)
                { ctx.BeginFigure(new Point(x - r + 1, y - r + 1), true); ctx.LineTo(new Point(x + r - 1, y - r + 1)); ctx.LineTo(new Point(x + r - 1, y + r - 1)); ctx.LineTo(new Point(x - r + 1, y + r - 1)); }
                else { ctx.BeginFigure(new Point(x, y - r), true); ctx.LineTo(new Point(x + r, y)); ctx.LineTo(new Point(x, y + r)); ctx.LineTo(new Point(x - r, y)); }
                ctx.EndFigure(true);
            }
            g.DrawGeometry(on ? B(T.TextOnFill) : B(c.Color, alpha < 1 ? 0.6 : 1), new Pen(B(on ? c.Color : T.Base), 1.2), geo);
        }
    }

    /// <summary>Editable handles of key i: its in handle when the previous segment is Bézier, its out handle when its own is Bézier or quadratic.</summary>
    static IEnumerable<(bool IsOut, CurveHandle H)> Handles(AnimationCurve c, int i)
    {
        var k = c.Keys[i];
        if (i > 0 && c.Keys[i - 1].Interpolation == CurveInterpolation.Bezier) yield return (false, k.In);
        if (i < c.Keys.Count - 1 && k.Interpolation is CurveInterpolation.Bezier or CurveInterpolation.Quadratic) yield return (true, k.Out);
    }

    Rect RowRect(int i) => new(0, StripH + 4 + i * RowH, HW, RowH);
    Rect EyeRect(int i) { var r = RowRect(i); return new Rect(8, r.Y + 6, 14, 14); }

    void DrawHeader(DrawingContext g, List<AnimationCurve> keyed)
    {
        g.FillRectangle(B(T.Chrome), new Rect(0, 0, HW, Bounds.Height));
        g.DrawText(Text("Property", 2), new Point(30, 4));
        g.DrawText(Text("at playhead", 2), new Point(HW - 10 - Text("at playhead", 2).Width, 4));
        g.FillRectangle(B(T.LaneBorder), new Rect(0, StripH - 1, HW, 1));
        for (var i = 0; i < keyed.Count; i++)
        {
            var c = keyed[i]; var r = RowRect(i);
            if (c == _active) g.FillRectangle(B(T.Brand, 0.22), r);
            var eye = EyeRect(i);
            g.DrawRectangle(c.Visible ? B(c.Color) : null, new Pen(B(c.Color), 1.2), eye.Deflate(1), 3, 3);
            g.DrawText(Text(c.Name, 1), new Point(30, r.Y + 6));
            var v = c.Evaluate(Now);
            var val = Text(v.ToString(Math.Abs(v) >= 100 ? "0.0" : "0.00", CultureInfo.InvariantCulture) + (c.Unit.Length > 0 ? " " + c.Unit : ""), 0);
            g.DrawText(val, new Point(HW - 10 - val.Width, r.Y + 7));
            var count = Text(c.Keys.Count.ToString(CultureInfo.InvariantCulture) + "◆", 2);
            g.DrawText(count, new Point(HW - 10 - val.Width - count.Width - 10, r.Y + 7));
        }
        g.FillRectangle(B(T.LaneBorder), new Rect(HW - 1, 0, 1, Bounds.Height));
    }

    // ── Hit testing ──────────────────────────────────────────────────────────
    enum DragKind { None, Keys, Handle, Box, Pan, Scrub }
    sealed record DragState(DragKind Kind)
    {
        public Point Start;
        public Dictionary<CurveKey, (double T, double V, AnimationCurve C)> Origin = [];
        public AnimationCurve? Curve; public CurveKey? Key; public bool IsOut;
        public (double Min, double Max) View; public double Scroll;
        public bool Moved;
    }
    DragState _drag = new(DragKind.None);
    Point _lastPointer;

    IEnumerable<AnimationCurve> HitOrder() => Shown.OrderBy(c => c == _active ? 0 : 1);

    (AnimationCurve C, CurveKey K)? KeyAt(Point p)
    {
        foreach (var c in HitOrder())
            foreach (var k in c.Keys)
                if (Math.Abs(X(k.Time) - p.X) <= HitPx && Math.Abs(Y(c, k.Value) - p.Y) <= HitPx) return (c, k);
        return null;
    }

    (AnimationCurve C, CurveKey K, bool IsOut)? HandleAt(Point p)
    {
        foreach (var c in HitOrder())
            for (var i = 0; i < c.Keys.Count; i++)
            {
                var k = c.Keys[i];
                if (!_selection.Contains(k)) continue;
                foreach (var (isOut, h) in Handles(c, i))
                    if (Math.Abs(X(k.Time + h.Dt) - p.X) <= HitPx && Math.Abs(Y(c, k.Value + h.Dv) - p.Y) <= HitPx) return (c, k, isOut);
            }
        return null;
    }

    AnimationCurve? CurveAt(Point p)
    {
        var t = TimeAt(p.X);
        return HitOrder().FirstOrDefault(c => Math.Abs(Y(c, c.Evaluate(t)) - p.Y) <= 5);
    }

    void Select(IEnumerable<CurveKey> keys, bool add)
    {
        if (!add) _selection.Clear();
        foreach (var k in keys) _selection.Add(k);
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    // ── Pointer ──────────────────────────────────────────────────────────────
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this); _lastPointer = p;
        var props = e.GetCurrentPoint(this).Properties;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (p.X < HW) { HeaderPressed(p); e.Handled = true; return; }
        e.Pointer.Capture(this); e.Handled = true;
        if (p.Y < StripH && props.IsLeftButtonPressed) { _drag = new DragState(DragKind.Scrub); TimeSource?.Seek(TimeAt(p.X)); return; }

        if (props.IsRightButtonPressed && KeyAt(p) is { } rk)
        {
            if (!_selection.Contains(rk.K)) Select([rk.K], false);
            ShowKeyMenu();
            e.Pointer.Capture(null); return;
        }
        if (props.IsRightButtonPressed || props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            _drag = new DragState(DragKind.Pan) { Start = p, View = View, Scroll = VP.ScrollSeconds };
            Cursor = new Cursor(StandardCursorType.SizeAll); return;
        }

        if (e.ClickCount == 2) { DoubleClick(p); return; }

        if (HandleAt(p) is { } h)
        {
            _rangesFrozen = true;
            _drag = new DragState(DragKind.Handle) { Curve = h.C, Key = h.K, IsOut = h.IsOut, Start = p };
            return;
        }
        if (KeyAt(p) is { } hit)
        {
            if (shift) { if (!_selection.Remove(hit.K)) _selection.Add(hit.K); SelectionChanged?.Invoke(); InvalidateVisual(); }
            else if (!_selection.Contains(hit.K)) Select([hit.K], false);
            if (_active != hit.C && _active is not null) ActiveCurve = hit.C;
            _rangesFrozen = true;
            var origin = new Dictionary<CurveKey, (double, double, AnimationCurve)>();
            foreach (var k in _selection) if (CurveOf(k) is { } c) origin[k] = (k.Time, k.Value, c);
            _drag = new DragState(DragKind.Keys) { Start = p, Origin = origin };
            return;
        }
        if (CurveAt(p) is { } curve && !shift) { ActiveCurve = curve; }
        if (!shift && _selection.Count > 0) Select([], false);
        _drag = new DragState(DragKind.Box) { Start = p };
    }

    void HeaderPressed(Point p)
    {
        var keyed = Keyed.ToList();
        for (var i = 0; i < keyed.Count; i++)
        {
            if (!RowRect(i).Contains(p)) continue;
            var c = keyed[i];
            if (EyeRect(i).Inflate(3).Contains(p)) { c.Visible = !c.Visible; if (!c.Visible && _active == c) _active = null; _absFitted = false; InvalidateVisual(); return; }
            ActiveCurve = _active == c ? null : c;
            if (_active is not null && !_active.Visible) _active.Visible = true;
            return;
        }
    }

    void DoubleClick(Point p)
    {
        var t = Math.Max(0, Timecode.SnapToFrame(TimeAt(p.X), Fps));
        CurveKey? added = null; AnimationCurve? on = null;
        if (KeyAt(p) is { } hit) { ActiveCurve = hit.C; Select([hit.K], false); return; }
        if (CurveAt(p) is { } c) { added = c.InsertOnCurve(t); on = c; }
        else if (_active is { } a) { added = a.SetKey(t, FromDisplay(a, DisplayAt(p.Y))); on = a; }
        if (added is null) return;
        ActiveCurve = on; Select([added], false);
        Changed?.Invoke(true);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this); _lastPointer = p;
        switch (_drag.Kind)
        {
            case DragKind.None:
                Cursor = new Cursor(p.X < HW ? StandardCursorType.Arrow : p.Y < StripH ? StandardCursorType.SizeWestEast
                    : HandleAt(p) is not null || KeyAt(p) is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
                return;
            case DragKind.Scrub: TimeSource?.Seek(TimeAt(p.X)); return;
            case DragKind.Box: InvalidateVisual(); return;
            case DragKind.Pan:
            {
                var (a, b) = _drag.View; var dv = (p.Y - _drag.Start.Y) / (Bottom - Top) * (b - a);
                View = (a + dv, b + dv);
                TimeSource?.ScrollTo(Math.Max(0, _drag.Scroll - (p.X - _drag.Start.X) / VP.PxPerSecond));
                InvalidateVisual(); return;
            }
            case DragKind.Keys: DragKeys(p, e.KeyModifiers.HasFlag(KeyModifiers.Shift)); return;
            case DragKind.Handle: DragHandle(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt)); return;
        }
    }

    void DragKeys(Point p, bool axisLock)
    {
        double dx = p.X - _drag.Start.X, dy = p.Y - _drag.Start.Y;
        if (!_drag.Moved && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
        _drag.Moved = true;
        if (axisLock) { if (Math.Abs(dx) > Math.Abs(dy)) dy = 0; else dx = 0; }
        var frame = 1.0 / Fps;
        var dt = Math.Round(dx / VP.PxPerSecond * Fps) / Fps;
        // keys may not pass an unselected neighbour on their curve, nor go before zero
        foreach (var (k, o) in _drag.Origin)
        {
            var keys = o.C.Keys; var i = keys.IndexOf(k);
            var prev = keys.Take(i).LastOrDefault(x => !_drag.Origin.ContainsKey(x));
            var next = keys.Skip(i + 1).FirstOrDefault(x => !_drag.Origin.ContainsKey(x));
            var lo = (prev?.Time ?? -frame) + frame; var hi = (next?.Time ?? double.PositiveInfinity) - frame;
            dt = Math.Clamp(dt, Math.Max(lo - o.T, -o.T), Math.Max(lo - o.T, hi - o.T));
        }
        foreach (var (k, o) in _drag.Origin)
        {
            k.Time = o.T + dt;
            k.Value = o.V - dy * ValuePerPx(o.C);
        }
        foreach (var c in _drag.Origin.Values.Select(o => o.C).Distinct()) c.Sort();
        Changed?.Invoke(false); InvalidateVisual();
    }

    void DragHandle(Point p, bool broken)
    {
        if (_drag.Curve is not { } c || _drag.Key is not { } k) return;
        _drag.Moved = true;
        var dt = TimeAt(p.X) - k.Time;
        var dv = FromDisplay(c, DisplayAt(p.Y)) - k.Value;
        if (_drag.IsOut) dt = Math.Max(dt, 0); else dt = Math.Min(dt, 0);
        var h = new CurveHandle(dt, dv);
        var i = c.Keys.IndexOf(k);
        var hasIn = i > 0 && c.Keys[i - 1].Interpolation == CurveInterpolation.Bezier;
        var hasOut = i < c.Keys.Count - 1 && k.Interpolation is CurveInterpolation.Bezier or CurveInterpolation.Quadratic;
        if (_drag.IsOut) k.Out = h; else k.In = h;
        // aligned by default: the opposite handle keeps its length in time and takes the same slope (Alt breaks the tangent)
        if (!broken && hasIn && hasOut && Math.Abs(dt) > 1e-9)
        {
            var slope = dv / dt;
            if (_drag.IsOut) k.In = new CurveHandle(k.In.Dt, k.In.Dt * slope);
            else k.Out = new CurveHandle(k.Out.Dt, k.Out.Dt * slope);
        }
        Changed?.Invoke(false); InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var d = _drag; _drag = new DragState(DragKind.None); Cursor = Cursor.Default;
        if (d.Kind == DragKind.Box)
        {
            var r = new Rect(d.Start, e.GetPosition(this)).Normalize();
            if (r.Width > 2 || r.Height > 2)
            {
                var inside = Shown.SelectMany(c => c.Keys.Where(k => r.Contains(new Point(X(k.Time), Y(c, k.Value)))));
                Select(inside, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            }
            else if (d.Start.Y >= StripH) TimeSource?.Seek(TimeAt(d.Start.X)); // a plain click on empty graph moves the playhead
            InvalidateVisual();
        }
        if (d.Kind is DragKind.Keys or DragKind.Handle)
        {
            _rangesFrozen = false;
            if (d.Moved) { MergeCoincident(); Changed?.Invoke(true); }
            InvalidateVisual();
        }
    }

    /// <summary>After a drag, two keys on one curve on the same frame collapse into the one that moved.</summary>
    void MergeCoincident()
    {
        foreach (var c in _curves)
            for (var i = c.Keys.Count - 1; i > 0; i--)
                if (Math.Abs(c.Keys[i].Time - c.Keys[i - 1].Time) < 0.5 / Fps)
                {
                    var drop = _selection.Contains(c.Keys[i]) ? c.Keys[i - 1] : c.Keys[i];
                    c.Keys.Remove(drop); _selection.Remove(drop);
                }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        e.Handled = true;
        var p = e.GetPosition(this); var d = e.Delta;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)) { TimeSource?.ZoomAround(Math.Exp(d.Y * 0.12), Math.Max(0, p.X - HW)); return; }
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { ZoomValues(Math.Exp(-d.Y * 0.12), p.Y); return; }
        var dx = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && d.X == 0 ? d.Y : d.X;
        var dy = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0 : d.Y;
        if (dx != 0) TimeSource?.ScrollTo(Math.Max(0, VP.ScrollSeconds - dx * 40 / VP.PxPerSecond));
        if (dy != 0) { var (a, b) = View; var s = dy * 0.04 * (b - a); View = (a + s, b + s); InvalidateVisual(); }
    }

    void ZoomValues(double factor, double y)
    {
        var anchor = DisplayAt(y); var (a, b) = View;
        View = (anchor + (a - anchor) / factor, anchor + (b - anchor) / factor);
        InvalidateVisual();
    }

    // ── Commands ─────────────────────────────────────────────────────────────
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var none = e.KeyModifiers == KeyModifiers.None;
        if ((e.Key is Key.Delete or Key.Back) && none && _selection.Count > 0) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.F && none) { FitValues(); e.Handled = true; }
        else if (e.Key == Key.A && (e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        { Select((_active is { } a ? [a] : Shown).SelectMany(c => c.Keys), false); e.Handled = true; }
    }

    public void SetInterpolation(CurveInterpolation mode)
    {
        if (_selection.Count == 0) return;
        foreach (var k in _selection.ToList()) CurveOf(k)?.SetInterpolation(k, mode);
        Changed?.Invoke(true); SelectionChanged?.Invoke(); InvalidateVisual();
    }

    public void DeleteSelected()
    {
        if (_selection.Count == 0) return;
        foreach (var k in _selection) CurveOf(k)?.Keys.Remove(k);
        _selection.Clear();
        if (_active is { Keys.Count: 0 }) _active = null;
        Changed?.Invoke(true); SelectionChanged?.Invoke(); InvalidateVisual();
    }

    void ShowKeyMenu()
    {
        var current = SelectedInterpolation;
        MenuItem Item(string header, CurveInterpolation mode) => new()
        {
            Header = header, Command = new Relay(() => SetInterpolation(mode)),
            Icon = current == mode ? new TextBlock { Text = "✓" } : null,
        };
        var menu = new ContextMenu
        {
            ItemsSource = new object[]
            {
                Item("Hold", CurveInterpolation.Hold), Item("Linear", CurveInterpolation.Linear), Item("Smooth (auto)", CurveInterpolation.Smooth),
                Item("Bézier", CurveInterpolation.Bezier), Item("Quadratic", CurveInterpolation.Quadratic),
                new Separator(),
                new MenuItem { Header = _selection.Count > 1 ? $"Delete {_selection.Count} keys" : "Delete key", Command = new Relay(DeleteSelected) },
            },
        };
        menu.Open(this);
    }

    sealed class Relay(Action act) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => act();
    }
}
