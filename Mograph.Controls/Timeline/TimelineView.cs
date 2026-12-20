using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using static Mograph.Controls.Timeline.ViewportMath;
using T = Mograph.Controls.Timeline.TimelineTheme;

namespace Mograph.Controls.Timeline;

/// <summary>
/// A beat-oriented NLE timeline, ported from the beats UI's pixi scene to an Avalonia control that draws itself.
/// Hit-testing runs against the model (every rectangle is already known), and playback only moves the playhead,
/// so a playing timeline redraws but never rebuilds its layout.
/// </summary>
public partial class TimelineView : Control
{
    // ── Properties ───────────────────────────────────────────────────────────
    public static readonly StyledProperty<double> TimeProperty = AvaloniaProperty.Register<TimelineView, double>(nameof(Time), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<bool> IsPlayingProperty = AvaloniaProperty.Register<TimelineView, bool>(nameof(IsPlaying), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<bool> ShowTopicBandProperty = AvaloniaProperty.Register<TimelineView, bool>(nameof(ShowTopicBand), true);
    public static readonly StyledProperty<bool> ShowBeatBandProperty = AvaloniaProperty.Register<TimelineView, bool>(nameof(ShowBeatBand), true);
    public static readonly StyledProperty<bool> ShowHeadersProperty = AvaloniaProperty.Register<TimelineView, bool>(nameof(ShowHeaders), true);
    public static readonly StyledProperty<string?> SelectedKeyIdProperty = AvaloniaProperty.Register<TimelineView, string?>(nameof(SelectedKeyId), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    /// <summary>Playback position in seconds, quantised to the frame grid when set from the UI.</summary>
    public double Time { get => GetValue(TimeProperty); set => SetValue(TimeProperty, value); }
    public bool IsPlaying { get => GetValue(IsPlayingProperty); set => SetValue(IsPlayingProperty, value); }
    public bool ShowTopicBand { get => GetValue(ShowTopicBandProperty); set => SetValue(ShowTopicBandProperty, value); }
    public bool ShowBeatBand { get => GetValue(ShowBeatBandProperty); set => SetValue(ShowBeatBandProperty, value); }
    public bool ShowHeaders { get => GetValue(ShowHeadersProperty); set => SetValue(ShowHeadersProperty, value); }
    public string? SelectedKeyId { get => GetValue(SelectedKeyIdProperty); set => SetValue(SelectedKeyIdProperty, value); }

    TimelineData _data = new();
    /// <summary>The project. The control edits it in place; call <see cref="DataChanged"/> after changing it from outside.</summary>
    public TimelineData Data { get => _data; set { _data = value; _expanded = [.. value.Tracks.Where(t => t.Expandable && t.DefaultExpanded).Select(t => t.Id)]; DataChanged(); ZoomToFit(); } }

    /// <summary>Named points in time (cues) drawn as lines through the lanes.</summary>
    public List<TimelineMarker> Markers { get; set; } = [];
    /// <summary>Keyframe diamonds on the ruler. They can be selected and dragged; the host owns what each key holds.</summary>
    public List<TimelineKeyMarker> KeyMarkers { get; set; } = [];

    public TimelineViewport Viewport => _vp;
    public IReadOnlyCollection<string> Selection => _selection;

    // ── Events ───────────────────────────────────────────────────────────────
    /// <summary>Fired while an item is dragged or trimmed and once more on drop (<c>committed</c>).</summary>
    public event Action<ItemChange, bool>? ItemChanged;
    public event Action<IReadOnlyCollection<string>>? SelectionChanged;
    /// <summary>A key diamond moved: id, new time, committed.</summary>
    public event Action<string, double, bool>? KeyMarkerMoved;
    public event Action<string>? BeatActivated;
    public event Action<string>? TopicActivated;
    public event Action<TimelineTrack>? TrackChanged;
    public event Action<TimelineViewport>? ViewportChanged;

    // ── State ────────────────────────────────────────────────────────────────
    TimelineViewport _vp = new(10, 0);
    LaneLayout _layout = new();
    HashSet<string> _expanded = [];
    readonly HashSet<string> _selection = [];
    double _scrollTop;
    string? _hoveredId;
    Drag _drag = new(DragKind.None);
    TimeSpan? _lastFrame;
    readonly Dictionary<(string, int), FormattedText> _text = [];

    enum DragKind { None, Scrub, Pan, Move, Trim, Key }
    sealed record Drag(DragKind Kind)
    {
        public double PointerX, PointerY, ScrollSeconds, ScrollTop, GrabOffset;
        public string? TargetId, ParentId; public bool StartEdge;
        public double OriginStart, OriginDuration; public string OriginTrack = "";
    }
    sealed record ClipInfo(TimelineItem Item, Lane Lane, string? ParentId, TimelineItemLayer? Source);

    static TimelineView()
    {
        AffectsRender<TimelineView>(TimeProperty, ShowTopicBandProperty, ShowBeatBandProperty, ShowHeadersProperty, SelectedKeyIdProperty);
        FocusableProperty.OverrideDefaultValue<TimelineView>(true);
        ClipToBoundsProperty.OverrideDefaultValue<TimelineView>(true);
    }

    public TimelineView() { Cursor = Cursor.Default; SetupFileDrop(); }

    double HeaderW => ShowHeaders ? T.HeaderWidth : 0;
    double TopicTop => T.RulerHeight;
    double BeatTop => TopicTop + (ShowTopicBand ? T.TopicBandHeight : 0);
    double LanesTop => BeatTop + (ShowBeatBand ? T.BeatBandHeight : 0);
    double LaneW => Math.Max(0, Bounds.Width - HeaderW);
    ViewportBounds VB => new(LaneW, _data.Duration, 0.5, 600);
    double MaxScrollTop => Math.Max(0, _layout.TotalHeight - (Bounds.Height - LanesTop));

    // ── Public operations (the beats TimelineHandle) ─────────────────────────
    public void DataChanged() { _layout = LaneLayout.Compute(_data.Tracks, _data.Items, _expanded); _text.Clear(); InvalidateVisual(); }
    public void Play() => IsPlaying = true;
    public void Pause() => IsPlaying = false;
    public void Toggle() => IsPlaying = !IsPlaying;
    public void Stop() { IsPlaying = false; Seek(0); }
    public void Seek(double seconds) => Time = Timecode.SnapToFrame(Math.Clamp(seconds, 0, _data.Duration), _data.Fps);
    public void ZoomToFit() { if (LaneW > 0) SetViewport(Fit(VB)); }
    public void ZoomBy(double factor) => SetViewport(ZoomAt(_vp, factor, Math.Clamp(TimeToX(Time, _vp), 0, LaneW), VB));
    public void ScrollTo(double seconds) => SetViewport(_vp with { ScrollSeconds = seconds });
    /// <summary>Zoom keeping the time under <paramref name="laneX"/> (pixels from the lane area's left edge) in place.</summary>
    public void ZoomAround(double factor, double laneX) => SetViewport(ZoomAt(_vp, factor, laneX, VB));
    /// <summary>Bring a time into view, nudging only if it is off-screen.</summary>
    public void RevealTime(double seconds)
    {
        var x = TimeToX(seconds, _vp);
        if (x < 0 || x > LaneW) SetViewport(_vp with { ScrollSeconds = seconds - LaneW * 0.1 / _vp.PxPerSecond });
    }
    public void SetTrackExpanded(string trackId, bool expanded) { if (expanded) _expanded.Add(trackId); else _expanded.Remove(trackId); DataChanged(); }
    public bool IsTrackExpanded(string trackId) => _expanded.Contains(trackId);
    public void Select(IEnumerable<string> ids) { _selection.Clear(); foreach (var id in ids) _selection.Add(id); SelectionChanged?.Invoke(_selection); InvalidateVisual(); }

    /// <summary>Jump to the next beat boundary, leaving playback running.</summary>
    public void GoToNextBeat()
    {
        var b = Boundaries().FirstOrDefault(t => t > Time + 1e-4, double.NaN);
        if (!double.IsNaN(b)) { Seek(b); RevealTime(b); }
    }
    /// <summary>Jump back to the nearest boundary behind the playhead, like a track skip.</summary>
    public void GoToPreviousBeat()
    {
        var b = Boundaries().LastOrDefault(t => t < Time - 1e-4, double.NaN);
        Seek(double.IsNaN(b) ? 0 : b); RevealTime(Time);
    }
    IEnumerable<double> Boundaries() => _data.Beats.SelectMany(b => new[] { b.Start, b.Start + b.Duration }).Append(0).Append(_data.Duration).Distinct().Order();

    void SetViewport(TimelineViewport vp) { _vp = Clamp(vp, VB); ViewportChanged?.Invoke(_vp); InvalidateVisual(); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsPlayingProperty && IsPlaying) { if (Time >= _data.Duration - 1e-3) Time = 0; _lastFrame = null; TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame); }
        if (change.Property == ShowTopicBandProperty || change.Property == ShowBeatBandProperty) InvalidateVisual();
    }

    void OnFrame(TimeSpan now)
    {
        if (!IsPlaying) return;
        if (_lastFrame is { } last) Time = Math.Min(_data.Duration, Time + (now - last).TotalSeconds);
        _lastFrame = now;
        var x = TimeToX(Time, _vp);
        if (x > LaneW * 0.92) SetViewport(_vp with { ScrollSeconds = Time - LaneW * 0.1 / _vp.PxPerSecond });
        if (Time >= _data.Duration) { IsPlaying = false; return; }
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.PreviousSize.Width < 1 && LaneW > 0) ZoomToFit(); else SetViewport(_vp);
        _scrollTop = Math.Min(_scrollTop, MaxScrollTop);
    }

    // ── Culling ──────────────────────────────────────────────────────────────
    List<ClipInfo> VisibleClips()
    {
        double from = XToTime(-LaneW, _vp), to = XToTime(LaneW * 2, _vp);
        var clips = new List<ClipInfo>();
        foreach (var item in _data.Items)
        {
            if (item.Start + item.Duration < from || item.Start > to || !_layout.ByTrackId.TryGetValue(item.TrackId, out var lane)) continue;
            clips.Add(new ClipInfo(item, lane, null, null));
            if (!_layout.LayerByTrackId.TryGetValue(item.TrackId, out var children) || item.Layers is null) continue;
            for (var i = 0; i < item.Layers.Count && i < children.Count; i++)
            {
                var layer = item.Layers[i];
                if (Collision.VisibleLayerSpan(item, layer) is not { } span || span.Start + span.Duration < from || span.Start > to) continue;
                float[]? wave = null;
                if (layer.Waveform is { Length: > 0 } w)
                {
                    var a = (int)Math.Floor(Math.Max(0, -layer.Start) / layer.Duration * w.Length);
                    var b = (int)Math.Ceiling((Math.Max(0, -layer.Start) + span.Duration) / layer.Duration * w.Length);
                    wave = w[Math.Clamp(a, 0, w.Length)..Math.Clamp(b, 0, w.Length)];
                }
                clips.Add(new ClipInfo(new TimelineItem { Id = layer.Id, TrackId = item.TrackId, Start = span.Start, Duration = span.Duration, Label = layer.Label, Kind = layer.Kind, Waveform = wave, Locked = layer.Locked || item.Locked },
                    children[i], item.Id, layer));
            }
        }
        return clips;
    }

    // ── Drawing ──────────────────────────────────────────────────────────────
    static readonly Typeface Mono = new(new FontFamily("Menlo, Consolas, Cascadia Mono, monospace"));
    static readonly Typeface Ui = new(FontFamily.Default, FontStyle.Normal, FontWeight.Medium);
    static readonly Typeface UiBold = new(FontFamily.Default, FontStyle.Normal, FontWeight.Bold);
    static readonly Typeface UiSemi = new(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold);
    static IBrush B(Color c, double a = 1) => new ImmutableSolidColorBrush(c, a);

    FormattedText Text(string s, int style)
    {
        if (_text.TryGetValue((s, style), out var ft)) return ft;
        if (_text.Count > 4000) _text.Clear();
        var (tf, size, color) = style switch
        {
            0 => (Mono, 10.0, T.TextDim), 1 => (Ui, 11.0, T.TextOnFill), 2 => (UiSemi, 11.0, T.Text),
            3 => (UiBold, 11.0, T.TextOnFill), 4 => (UiSemi, 12.0, T.Text), _ => (Ui, 11.0, T.TextDim),
        };
        return _text[(s, style)] = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, size, B(color));
    }

    static void Diamond(DrawingContext g, double x, double y, double r, IBrush fill, IPen? pen)
    {
        var geo = new StreamGeometry();
        using (var c = geo.Open()) { c.BeginFigure(new Point(x, y - r), true); c.LineTo(new Point(x + r, y)); c.LineTo(new Point(x, y + r)); c.LineTo(new Point(x - r, y)); c.EndFigure(true); }
        g.DrawGeometry(fill, pen, geo);
    }

    public override void Render(DrawingContext g)
    {
        var W = Bounds.Width; var H = Bounds.Height;
        g.FillRectangle(B(T.Base), new Rect(0, 0, W, H));
        if (LaneW <= 0) return;
        var (ticks, step) = VisibleTicks(_vp, LaneW, T.MinTickLabelPx);
        var clips = VisibleClips();
        var hx = HeaderW;

        // lanes, grid and clips scroll under the chrome
        using (g.PushClip(new Rect(hx, LanesTop, LaneW, Math.Max(0, H - LanesTop))))
        using (g.PushTransform(Matrix.CreateTranslation(hx, Math.Round(LanesTop - _scrollTop))))
        {
            var contentH = Math.Max(_layout.TotalHeight, H - LanesTop);
            foreach (var lane in _layout.Lanes)
            {
                var inactive = lane.Track.IsGroup || !lane.Contributing || lane.Track.Locked;
                g.FillRectangle(B(inactive ? T.LaneInactive : lane.Index % 2 == 0 ? T.LaneColor : T.LaneAlt), new Rect(0, lane.Y, LaneW, lane.Height));
                g.FillRectangle(B(T.LaneBorder), new Rect(0, lane.Y + lane.Height - 1, LaneW, 1));
            }
            foreach (var tk in ticks)
                g.FillRectangle(tk.Major ? B(T.GridMajor, 0.55) : B(T.GridMinor, 0.5), new Rect(Math.Round(tk.X), 0, 1, contentH));
            // selected clips paint last so a dragged clip is never buried under a neighbour
            foreach (var c in clips.Where(c => !_selection.Contains(c.Item.Id))) DrawClip(g, c);
            foreach (var c in clips.Where(c => _selection.Contains(c.Item.Id))) DrawClip(g, c);
            foreach (var m in Markers)
            {
                var x = Math.Round(TimeToX(m.Time, _vp));
                if (x >= -1 && x <= LaneW + 1) g.FillRectangle(B(m.Color, 0.7), new Rect(x, 0, 1, contentH));
            }
        }

        using (g.PushClip(new Rect(hx, 0, LaneW, LanesTop)))
        using (g.PushTransform(Matrix.CreateTranslation(hx, 0)))
        {
            if (ShowTopicBand) using (g.PushTransform(Matrix.CreateTranslation(0, TopicTop))) DrawTopicBand(g);
            if (ShowBeatBand) using (g.PushTransform(Matrix.CreateTranslation(0, BeatTop))) DrawBeatBand(g);
            // ruler
            g.FillRectangle(B(T.Chrome), new Rect(0, 0, LaneW, T.RulerHeight));
            foreach (var tk in ticks)
            {
                var x = Math.Round(tk.X);
                g.FillRectangle(B(T.GridMajor), tk.Major ? new Rect(x, T.RulerHeight - 11, 1, 11) : new Rect(x, T.RulerHeight - 5, 1, 5));
                if (tk.Major) g.DrawText(Text(Timecode.FormatTick(tk.Time, step), 0), new Point(x + 4, 4));
            }
            g.FillRectangle(B(T.LaneBorder), new Rect(0, T.RulerHeight - 1, LaneW, 1));
            // cue labels sit in the ruler's upper right of each line
            double lastEnd = double.NegativeInfinity;
            foreach (var m in Markers.OrderBy(m => m.Time))
            {
                var x = Math.Round(TimeToX(m.Time, _vp));
                if (x < -1 || x > LaneW) continue;
                g.FillRectangle(B(m.Color, 0.9), new Rect(x, 0, 1, T.RulerHeight));
                if (x > lastEnd && _vp.PxPerSecond > 3)
                {
                    var label = T.Truncate(m.Label, 110);
                    var ft = Text(label, 5);
                    if (x + 3 + ft.Width < LaneW) { g.DrawText(ft, new Point(x + 3, 13)); lastEnd = x + ft.Width + 8; }
                }
            }
            // keyframe diamonds, as in drawKeyframeMarkers
            var pen = new Pen(B(T.TextOnFill, 0.9), 1);
            foreach (var k in KeyMarkers)
            {
                var x = Math.Round(TimeToX(k.Time, _vp));
                if (x < -6 || x > LaneW + 6) continue;
                var on = k.Id == SelectedKeyId;
                Diamond(g, x, T.RulerHeight - 7, on ? 5.5 : 4.5, B(on ? T.TextOnFill : T.Brand), on ? new Pen(B(T.Brand), 1.5) : pen);
            }
        }

        if (ShowHeaders) DrawHeaders(g, H);

        // playhead over everything in the lane area
        var px = Math.Round(TimeToX(Time, _vp)) + hx;
        if (px >= hx - 6 && px <= W + 6)
        {
            using (g.PushClip(new Rect(hx, 0, LaneW, H)))
            {
                g.FillRectangle(B(Colors.Black, 0.5), new Rect(px - 1, 0, 1, H));
                g.FillRectangle(B(T.Playhead), new Rect(px, 0, 1, H));
                var tri = new StreamGeometry();
                using (var c = tri.Open()) { c.BeginFigure(new Point(px - 6, 0), true); c.LineTo(new Point(px + 7, 0)); c.LineTo(new Point(px + 0.5, 9)); c.EndFigure(true); }
                g.DrawGeometry(B(T.Playhead), null, tri);
            }
        }
    }

    void DrawClip(DrawingContext g, ClipInfo clip)
    {
        var item = clip.Item; var lane = clip.Lane;
        var col = T.Kind(item.Kind);
        var x = TimeToX(item.Start, _vp); var w = Math.Max(2, item.Duration * _vp.PxPerSecond);
        double y = lane.Y + 3, h = lane.Height - 7;
        var selected = _selection.Contains(item.Id);
        var alpha = (lane.Contributing ? 1 : 0.28) * (Tracks.MediaType(lane.Track) == TimelineTrackMediaType.Video ? lane.Track.Opacity : 1);
        var rect = new Rect(x, y, w, h);
        g.DrawRectangle(B(col.Fill, alpha * (_hoveredId == item.Id && !selected ? 1 : 0.94)), null, rect, T.ClipRadius, T.ClipRadius);
        if (w > 12)
        {
            const double inset = 4;
            if (item.Waveform is { Length: > 0 } wave)
            {
                // one bar per 2px keeps the shape legible without a rect per sample
                double wx = x + inset, ww = w - inset * 2, wy = y + 14, wh = h - 17;
                var bars = Math.Max(1, Math.Min((int)(ww / 2), wave.Length));
                var bstep = ww / bars; var mid = wy + wh / 2; var brush = B(col.Detail, 0.5 * alpha);
                var left = Math.Max(0, (int)((0 - wx) / bstep)); var right = Math.Min(bars, (int)((LaneW - wx) / bstep) + 1);
                for (var i = left; i < right; i++)
                {
                    var s = wave[(int)((double)i / bars * wave.Length)];
                    var amp = Math.Max(0.5, s * wh / 2);
                    g.FillRectangle(brush, new Rect(wx + i * bstep, mid - amp, Math.Max(1, bstep - 1), amp * 2));
                }
            }
            else if (item.Kind == TimelineItemKind.Broll)
            {
                // stand-in filmstrip: evenly spaced cells that read as frames at a glance
                var cell = Math.Min((h - 16) * 1.6, 34); var brush = B(col.Detail, 0.14 * alpha);
                for (double cx = Math.Max(x + 1, x + 1 + Math.Floor((0 - x) / cell) * cell); cx + cell <= x + w && cx < LaneW; cx += cell)
                    g.FillRectangle(brush, new Rect(cx + 1, y + 14, cell - 2, h - 17));
            }
        }
        g.DrawRectangle(null, new Pen(B(selected ? T.Selection : col.Stroke, alpha), selected ? 2 : 1), rect.Deflate(selected ? 1 : 0.5), T.ClipRadius, T.ClipRadius);
        if (item.Locked)
        {
            var hatch = new Pen(B(T.Selection, 0.12), 1);
            using (g.PushClip(rect)) for (var hx = x; hx < x + w; hx += 8) g.DrawLine(hatch, new Point(hx, y), new Point(hx + h, y + h));
        }
        if (w >= 30)
        {
            var label = T.Truncate(item.Label, w - 10);
            if (label.Length > 0) using (g.PushClip(rect)) g.DrawText(Text(label, 1), new Point(Math.Round(Math.Max(x, 0)) + 5, lane.Y + 5));
        }
    }

    void DrawTopicBand(DrawingContext g)
    {
        var h = T.TopicBandHeight;
        g.FillRectangle(B(T.Chrome), new Rect(0, 0, LaneW, h));
        var spans = Topics.Spans(_data.Topics, _data.Beats);
        var active = Topics.SpanAt(spans, Time)?.Topic.Id;
        for (var i = 0; i < spans.Count; i++)
        {
            var s = spans[i]; var x = TimeToX(s.Start, _vp); var w = s.Duration * _vp.PxPerSecond;
            if (x + w < 0 || x > LaneW) continue;
            var (fill, stroke) = T.TopicPalette[i % T.TopicPalette.Length];
            var on = s.Topic.Id == active;
            var r = new Rect(x + 1, 3, Math.Max(2, w - 2), h - 7);
            g.DrawRectangle(B(fill, on ? 1 : 0.72), on ? new Pen(B(T.Selection, 0.55), 1) : null, r, 3, 3);
            g.FillRectangle(B(stroke), new Rect(x + 1, 3, 2, h - 7)); // the leading edge is the boundary worth seeing
            if (w >= 40) { var l = T.Truncate(s.Topic.Label, w - 18); if (l.Length > 0) g.DrawText(Text(l, 3), new Point(Math.Round(Math.Max(x, 0)) + 9, 5)); }
        }
        g.FillRectangle(B(T.LaneBorder), new Rect(0, h - 1, LaneW, 1));
    }

    void DrawBeatBand(DrawingContext g)
    {
        var h = T.BeatBandHeight;
        g.FillRectangle(B(T.Chrome), new Rect(0, 0, LaneW, h));
        var active = _data.Beats.FirstOrDefault(b => Time >= b.Start && Time < b.Start + b.Duration)?.Id;
        for (var i = 0; i < _data.Beats.Count; i++)
        {
            var b = _data.Beats[i]; var x = TimeToX(b.Start, _vp); var w = b.Duration * _vp.PxPerSecond;
            if (x + w < 0 || x > LaneW) continue;
            var on = b.Id == active;
            g.FillRectangle(on ? B(T.Brand, 0.85) : B(T.LaneAlt), new Rect(x + 1, 4, Math.Max(2, w - 2), h - 9));
            g.FillRectangle(B(on ? T.Selection : T.GridMajor, i % 2 == 0 ? 0.9 : 0.55), new Rect(x + 1, 4, Math.Max(2, w - 2), 2)); // alternating top rules give rhythm
            if (w >= 34) { var l = T.Truncate(b.Label, w - 14); if (l.Length > 0) g.DrawText(Text(l, 2), new Point(Math.Round(Math.Max(x, 0)) + 7, 8)); }
        }
        g.FillRectangle(B(T.LaneBorder), new Rect(0, h - 1, LaneW, 1));
    }

    // Track headers: name, kind swatch and the enable / solo / lock / expand toggles from the beats TrackHeaders.
    static readonly string[] HeaderButtons = ["eye", "solo", "lock"];
    Rect HeaderButtonRect(Lane lane, int i) => new(T.HeaderWidth - 8 - (3 - i) * 26, lane.Y + 8 - _scrollTop + LanesTop, 22, 20);

    void DrawHeaders(DrawingContext g, double H)
    {
        var hw = T.HeaderWidth;
        g.FillRectangle(B(T.Chrome), new Rect(0, 0, hw, H));
        g.DrawText(Text("Timecode", 5), new Point(10, 6));
        if (ShowTopicBand) g.DrawText(Text("Topics", 5), new Point(10, TopicTop + 6));
        if (ShowBeatBand) g.DrawText(Text("Beats", 5), new Point(10, BeatTop + 8));
        g.FillRectangle(B(T.LaneBorder), new Rect(0, LanesTop - 1, hw, 1));
        using (g.PushClip(new Rect(0, LanesTop, hw, Math.Max(0, H - LanesTop))))
        {
            foreach (var lane in _layout.Lanes)
            {
                var y = lane.Y - _scrollTop + LanesTop;
                if (y > H || y + lane.Height < LanesTop) continue;
                var track = lane.Track;
                g.FillRectangle(B(lane.Index % 2 == 0 ? T.Chrome : Color.FromRgb(0x1d, 0x1d, 0x1f)), new Rect(0, y, hw, lane.Height));
                g.FillRectangle(B(T.LaneBorder), new Rect(0, y + lane.Height - 1, hw, 1));
                if (lane.LayerIndex is { } li)
                {
                    var parentItem = _data.Items.FirstOrDefault(i => i.TrackId == track.Id && i.Layers?.Count > li);
                    g.DrawText(Text(T.Truncate(parentItem?.Layers?[li].Label ?? $"Layer {li + 1}", hw - 40), 5), new Point(30, y + lane.Height / 2 - 7));
                    continue;
                }
                var indent = 10 + track.Depth * 12;
                if (track.Expandable)
                {
                    var open = _expanded.Contains(track.Id);
                    g.DrawText(Text(open ? "▾" : "▸", 4), new Point(indent - 2, y + 8));
                    indent += 14;
                }
                g.DrawRectangle(B(T.Kind(track.Kind).Stroke), null, new Rect(indent, y + 12, 8, 8), 2, 2);
                g.DrawText(Text(T.Truncate(track.Name, hw - indent - 100), 4), new Point(indent + 14, y + 8));
                g.DrawText(Text(Tracks.MediaType(track) == TimelineTrackMediaType.Audio ? $"audio · {track.VolumeDb:+0;-0;0} dB" : $"video · {track.Opacity * 100:0}%", 5), new Point(indent + 14, y + 26));
                if (track.IsGroup) continue;
                for (var i = 0; i < 3; i++)
                {
                    var r = HeaderButtonRect(lane, i);
                    var on = i switch { 0 => track.Enabled, 1 => track.Solo, _ => track.Locked };
                    var accent = i == 1 ? Color.FromRgb(0xff, 0xd6, 0x0a) : T.Brand;
                    g.DrawRectangle(on ? B(i == 0 ? Color.FromRgb(0x2c, 0x2c, 0x30) : accent, i == 0 ? 1 : 0.85) : B(Color.FromRgb(0x24, 0x24, 0x27)), new Pen(B(T.LaneBorder), 1), r, 4, 4);
                    var glyph = i switch { 0 => track.Enabled ? (Tracks.MediaType(track) == TimelineTrackMediaType.Audio ? "♪" : "◉") : "–", 1 => "S", _ => "L" };
                    var ft = Text(glyph, 4);
                    g.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
                }
            }
        }
        g.FillRectangle(B(T.LaneBorder), new Rect(hw - 1, 0, 1, H));
    }

    // ── Hit testing ──────────────────────────────────────────────────────────
    (Lane Lane, ClipInfo? Clip, bool? StartEdge)? HitTest(double lx, double ly, List<ClipInfo> clips)
    {
        var lane = _layout.LaneAtY(ly - LanesTop + _scrollTop);
        if (lane is null) return null;
        var t = XToTime(lx, _vp);
        var clip = clips.FirstOrDefault(c => c.Lane == lane && t >= c.Item.Start && t <= c.Item.Start + c.Item.Duration);
        if (clip is null) return (lane, null, null);
        var sx = TimeToX(clip.Item.Start, _vp); var ex = TimeToX(clip.Item.Start + clip.Item.Duration, _vp);
        bool? edge = lx - sx <= T.TrimHandle ? true : ex - lx <= T.TrimHandle ? false : null;
        return (lane, clip, edge);
    }

    /// <summary>Magnetic snap to clip edges, beat boundaries, cues and the playhead; frame-quantised otherwise.</summary>
    double Snap(double time, string excludeId, List<ClipInfo> clips)
    {
        var best = Timecode.SnapToFrame(time, _data.Fps);
        var tol = T.SnapPx / _vp.PxPerSecond;
        void Consider(double c) { var d = Math.Abs(c - time); if (d < tol) { tol = d; best = c; } }
        Consider(0); Consider(Time);
        foreach (var b in _data.Beats) { Consider(b.Start); Consider(b.Start + b.Duration); }
        foreach (var m in Markers) Consider(m.Time);
        foreach (var c in clips) if (c.Item.Id != excludeId) { Consider(c.Item.Start); Consider(c.Item.Start + c.Item.Duration); }
        return best;
    }

    TimelineKeyMarker? KeyAt(double lx, double ly) =>
        ly >= T.RulerHeight - 15 && ly <= T.RulerHeight ? KeyMarkers.OrderBy(k => Math.Abs(TimeToX(k.Time, _vp) - lx)).FirstOrDefault(k => Math.Abs(TimeToX(k.Time, _vp) - lx) <= 7) : null;

    // ── Pointer input ────────────────────────────────────────────────────────
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var p = e.GetPosition(this); var props = e.GetCurrentPoint(this).Properties;
        if (p.X < HeaderW) { HeaderPressed(p); e.Handled = true; return; }
        var x = p.X - HeaderW; var y = p.Y;
        e.Pointer.Capture(this);
        if (props.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            _drag = new Drag(DragKind.Pan) { PointerX = x, PointerY = y, ScrollSeconds = _vp.ScrollSeconds, ScrollTop = _scrollTop };
            Cursor = new Cursor(StandardCursorType.SizeAll); return;
        }
        if (y < LanesTop)
        {
            if (KeyAt(x, y) is { } key) { SelectedKeyId = key.Id; Seek(key.Time); _drag = new Drag(DragKind.Key) { TargetId = key.Id, OriginStart = key.Time }; return; }
            var t = XToTime(x, _vp);
            if (ShowTopicBand && y >= TopicTop && y < BeatTop)
            {
                var span = Topics.Spans(_data.Topics, _data.Beats).FirstOrDefault(s => t >= s.Start && t <= s.Start + s.Duration);
                if (span is not null) TopicActivated?.Invoke(span.Topic.Id);
            }
            else if (ShowBeatBand && y >= BeatTop && _data.Beats.FirstOrDefault(b => t >= b.Start && t <= b.Start + b.Duration) is { } beat) BeatActivated?.Invoke(beat.Id);
            _drag = new Drag(DragKind.Scrub); Seek(t); return;
        }
        var clips = VisibleClips();
        var hit = HitTest(x, y, clips);
        if (hit?.Clip is not { } clip)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _selection.Count > 0) Select([]);
            _drag = new Drag(DragKind.Scrub); Seek(XToTime(x, _vp)); return;
        }
        var item = clip.Item;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) { if (!_selection.Remove(item.Id)) _selection.Add(item.Id); Select(_selection.ToList()); }
        else if (!_selection.Contains(item.Id) || _selection.Count > 1) Select([item.Id]);
        if (item.Locked) return;
        _drag = new Drag(hit.Value.StartEdge is null ? DragKind.Move : DragKind.Trim)
        {
            TargetId = item.Id, ParentId = clip.ParentId, StartEdge = hit.Value.StartEdge ?? false,
            GrabOffset = XToTime(x, _vp) - item.Start,
            OriginStart = clip.Source?.Start ?? item.Start, OriginDuration = clip.Source?.Duration ?? item.Duration, OriginTrack = item.TrackId,
        };
    }

    void HeaderPressed(Point p)
    {
        var lane = _layout.LaneAtY(p.Y - LanesTop + _scrollTop);
        if (lane is null || lane.LayerIndex is not null || p.Y < LanesTop) return;
        var track = lane.Track;
        for (var i = 0; i < 3 && !track.IsGroup; i++)
        {
            if (!HeaderButtonRect(lane, i).Contains(p)) continue;
            if (i == 0) track.Enabled = !track.Enabled;
            else if (i == 1)
            {
                var solo = !track.Solo; var type = Tracks.MediaType(track);
                foreach (var t in _data.Tracks.Where(t => Tracks.MediaType(t) == type)) t.Solo = t == track && solo;
            }
            else track.Locked = !track.Locked;
            TrackChanged?.Invoke(track); DataChanged(); return;
        }
        if (track.Expandable && p.X < 10 + track.Depth * 12 + 16) SetTrackExpanded(track.Id, !_expanded.Contains(track.Id));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this); var x = p.X - HeaderW; var y = p.Y;
        switch (_drag.Kind)
        {
            case DragKind.None:
            {
                if (p.X < HeaderW) { Cursor = Cursor.Default; return; }
                var hit = y < LanesTop ? null : HitTest(x, y, VisibleClips());
                var id = hit?.Clip?.Item.Id;
                if (id != _hoveredId) { _hoveredId = id; InvalidateVisual(); }
                Cursor = new Cursor(y < LanesTop ? (KeyAt(x, y) is not null ? StandardCursorType.Hand : StandardCursorType.SizeWestEast)
                    : hit?.StartEdge is not null ? StandardCursorType.SizeWestEast : hit?.Clip is not null ? StandardCursorType.Hand : StandardCursorType.Arrow);
                return;
            }
            case DragKind.Scrub: Seek(XToTime(x, _vp)); return;
            case DragKind.Key:
            {
                var key = KeyMarkers.FirstOrDefault(k => k.Id == _drag.TargetId);
                if (key is null) return;
                key.Time = Timecode.SnapToFrame(Math.Clamp(XToTime(x, _vp), 0, _data.Duration), _data.Fps);
                Seek(key.Time); KeyMarkerMoved?.Invoke(key.Id, key.Time, false); InvalidateVisual(); return;
            }
            case DragKind.Pan:
                SetViewport(_vp with { ScrollSeconds = Math.Max(0, _drag.ScrollSeconds - (x - _drag.PointerX) / _vp.PxPerSecond) });
                _scrollTop = Math.Clamp(_drag.ScrollTop - (y - _drag.PointerY), 0, MaxScrollTop); InvalidateVisual(); return;
            case DragKind.Move: DragMove(x, y); return;
            case DragKind.Trim: DragTrim(x); return;
        }
    }

    void DragMove(double x, double y)
    {
        var clips = VisibleClips();
        if (_drag.ParentId is { } pid)
        {
            var parent = _data.Items.FirstOrDefault(i => i.Id == pid); var layer = parent?.Layers?.FirstOrDefault(l => l.Id == _drag.TargetId);
            if (parent is null || layer is null) return;
            var abs = Snap(XToTime(x, _vp) - _drag.GrabOffset, layer.Id, clips);
            layer.Start = Collision.ClampLayerMove(abs - parent.Start, _drag.OriginDuration, parent.Duration);
            Cursor = new Cursor(StandardCursorType.DragMove); InvalidateVisual(); return;
        }
        var item = _data.Items.FirstOrDefault(i => i.Id == _drag.TargetId);
        if (item is null) return;
        // cross-lane drags only land on a track of the same kind
        var lane = _layout.LaneAtY(y - LanesTop + _scrollTop);
        var trackId = lane is { LayerIndex: null } && lane.Track.Kind == item.Kind && !lane.Track.Locked ? lane.Track.Id : _drag.OriginTrack;
        var desired = Math.Max(0, Snap(XToTime(x, _vp) - _drag.GrabOffset, item.Id, clips));
        var start = Collision.ResolveOverlap(desired, _drag.OriginDuration, _data.Items.Where(i => i.TrackId == trackId && i.Id != item.Id), _drag.OriginStart);
        item.Start = start; item.TrackId = trackId;
        ItemChanged?.Invoke(new ItemChange(item.Id, trackId, start, item.Duration, _drag.OriginTrack, _drag.OriginStart, _drag.OriginDuration), false);
        Cursor = new Cursor(StandardCursorType.DragMove); InvalidateVisual();
    }

    void DragTrim(double x)
    {
        var clips = VisibleClips(); var minimum = 1.0 / _data.Fps;
        if (_drag.ParentId is { } pid)
        {
            var parent = _data.Items.FirstOrDefault(i => i.Id == pid); var layer = parent?.Layers?.FirstOrDefault(l => l.Id == _drag.TargetId);
            if (parent is null || layer is null) return;
            var local = Snap(XToTime(x, _vp), layer.Id, clips) - parent.Start;
            (layer.Start, layer.Duration) = Collision.ClampLayerTrim(_drag.StartEdge, local, _drag.OriginStart, _drag.OriginDuration, parent.Duration, minimum);
            InvalidateVisual(); return;
        }
        var item = _data.Items.FirstOrDefault(i => i.Id == _drag.TargetId);
        if (item is null) return;
        var t = Collision.ClampTrim(_drag.StartEdge, Snap(XToTime(x, _vp), item.Id, clips), _drag.OriginStart, _drag.OriginDuration,
            _data.Items.Where(i => i.TrackId == _drag.OriginTrack && i.Id != item.Id));
        var end = _drag.OriginStart + _drag.OriginDuration;
        if (_drag.StartEdge)
        {
            var ns = Math.Min(end - minimum, Math.Max(0, t));
            Collision.ApplyCompositeResize(item, ns);
            item.Start = ns; item.Duration = end - ns;
        }
        else item.Duration = Math.Max(minimum, t - _drag.OriginStart);
        ItemChanged?.Invoke(new ItemChange(item.Id, item.TrackId, item.Start, item.Duration, _drag.OriginTrack, _drag.OriginStart, _drag.OriginDuration), false);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        var d = _drag; _drag = new Drag(DragKind.None); Cursor = Cursor.Default;
        if (d.Kind == DragKind.Key && KeyMarkers.FirstOrDefault(k => k.Id == d.TargetId) is { } key) KeyMarkerMoved?.Invoke(key.Id, key.Time, true);
        if (d.Kind is DragKind.Move or DragKind.Trim && d.ParentId is null && _data.Items.FirstOrDefault(i => i.Id == d.TargetId) is { } item)
            ItemChanged?.Invoke(new ItemChange(item.Id, item.TrackId, item.Start, item.Duration, d.OriginTrack, d.OriginStart, d.OriginDuration), true); // the undoable edge
        if (d.Kind is DragKind.Move or DragKind.Trim) DataChanged();
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); if (_drag.Kind == DragKind.None && _hoveredId is not null) { _hoveredId = null; InvalidateVisual(); } }

    // ── Wheel: zoom (ctrl/⌘ or pinch), horizontal pan (shift or sideways), vertical lane scroll ──
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var x = e.GetPosition(this).X - HeaderW;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
            SetViewport(ZoomAt(_vp, Math.Exp(e.Delta.Y * 0.12), Math.Max(0, x), VB));
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) || Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y))
        {
            var d = e.Delta.X != 0 ? e.Delta.X : e.Delta.Y;
            SetViewport(_vp with { ScrollSeconds = Math.Max(0, _vp.ScrollSeconds - d * 40 / _vp.PxPerSecond) });
        }
        else if (MaxScrollTop > 0) { _scrollTop = Math.Clamp(_scrollTop - e.Delta.Y * 40, 0, MaxScrollTop); InvalidateVisual(); }
        else SetViewport(ZoomAt(_vp, Math.Exp(e.Delta.Y * 0.12), Math.Max(0, x), VB));
        e.Handled = true;
    }

    // ── Keyboard: NLE transport keys; arrows walk beat boundaries, shift for frames ──
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Space: Toggle(); break;
            case Key.L: Play(); break;
            case Key.J: Pause(); Seek(Time - 1); break;
            case Key.Left: if (shift) Seek(Time - 1.0 / _data.Fps); else GoToPreviousBeat(); break;
            case Key.Right: if (shift) Seek(Time + 1.0 / _data.Fps); else GoToNextBeat(); break;
            case Key.Up: case Key.Home: Seek(0); RevealTime(0); break;
            case Key.Down: case Key.End: Seek(_data.Duration); RevealTime(_data.Duration); break;
            case Key.OemPlus: case Key.Add: ZoomBy(1.4); break;
            case Key.OemMinus: case Key.Subtract: ZoomBy(1 / 1.4); break;
            case Key.D0: ZoomToFit(); break;
            default: return;
        }
        e.Handled = true;
    }
}
