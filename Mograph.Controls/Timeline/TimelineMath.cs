using Avalonia.Media;

namespace Mograph.Controls.Timeline;

// Pure helpers ported from the beats timeline core: viewport.ts, timecode.ts, layout.ts, tracks.ts,
// collision.ts, composite.ts, topics.ts and automation.ts.

public readonly record struct ViewportBounds(double Width, double Duration, double MinPxPerSecond, double MaxPxPerSecond);

public readonly record struct Tick(double Time, double X, bool Major);

public static class ViewportMath
{
    public static double TimeToX(double seconds, TimelineViewport vp) => (seconds - vp.ScrollSeconds) * vp.PxPerSecond;
    public static double XToTime(double x, TimelineViewport vp) => x / vp.PxPerSecond + vp.ScrollSeconds;

    /// <summary>Keeps zoom in range and allows a quarter-viewport of overscroll past the end, as Premiere and Resolve do.</summary>
    public static TimelineViewport Clamp(TimelineViewport vp, ViewportBounds b)
    {
        var px = Math.Clamp(vp.PxPerSecond, b.MinPxPerSecond, b.MaxPxPerSecond);
        var visible = b.Width / px;
        var maxScroll = Math.Max(0, b.Duration - visible * 0.75);
        return new TimelineViewport(px, Math.Clamp(vp.ScrollSeconds, 0, maxScroll));
    }

    /// <summary>Zoom by <paramref name="factor"/> keeping the time under <paramref name="anchorX"/> in place.</summary>
    public static TimelineViewport ZoomAt(TimelineViewport vp, double factor, double anchorX, ViewportBounds b)
    {
        var anchor = XToTime(anchorX, vp);
        var px = Math.Clamp(vp.PxPerSecond * factor, b.MinPxPerSecond, b.MaxPxPerSecond);
        return Clamp(new TimelineViewport(px, anchor - anchorX / px), b);
    }

    public static TimelineViewport Fit(ViewportBounds b) => Clamp(new TimelineViewport(b.Width / Math.Max(1, b.Duration), 0), b);

    static readonly double[] TickSteps = [0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];

    /// <summary>Smallest step whose on-screen width clears <paramref name="minLabelPx"/>.</summary>
    public static double ChooseTickStep(double pxPerSecond, double minLabelPx)
    {
        foreach (var s in TickSteps) if (s * pxPerSecond >= minLabelPx) return s;
        return TickSteps[^1];
    }

    /// <summary>Ticks across the visible range with four minor subdivisions per labelled major.</summary>
    public static (List<Tick> Ticks, double Step) VisibleTicks(TimelineViewport vp, double width, double minLabelPx)
    {
        var step = ChooseTickStep(vp.PxPerSecond, minLabelPx);
        var minor = step / 4;
        var start = Math.Floor(vp.ScrollSeconds / minor) * minor;
        var end = XToTime(width, vp);
        var ticks = new List<Tick>();
        for (var i = 0; ; i++)
        {
            var t = start + i * minor; // indexed off an integer so float error cannot drift a major
            if (t > end) break;
            if (t < 0) continue;
            ticks.Add(new Tick(t, TimeToX(t, vp), Math.Abs(t / step - Math.Round(t / step)) < 1e-6));
            if (ticks.Count > 2000) break;
        }
        return (ticks, step);
    }
}

public sealed class Lane
{
    public required TimelineTrack Track { get; init; }
    /// <summary>Source-row index for an expanded composite track; null on the parent.</summary>
    public int? LayerIndex { get; init; }
    public double Y { get; init; }
    public double Height { get; init; }
    public int Index { get; init; }
    public bool Contributing { get; init; }
}

public sealed class LaneLayout
{
    public List<Lane> Lanes { get; } = [];
    public double TotalHeight { get; set; }
    public Dictionary<string, Lane> ByTrackId { get; } = [];
    public Dictionary<string, List<Lane>> LayerByTrackId { get; } = [];

    public static LaneLayout Compute(IReadOnlyList<TimelineTrack> tracks, IReadOnlyList<TimelineItem> items, IReadOnlySet<string> expanded)
    {
        var layout = new LaneLayout();
        double y = 0;
        foreach (var track in tracks)
        {
            var lane = new Lane
            {
                Track = track, Y = y, Index = layout.Lanes.Count,
                Height = track.IsGroup ? track.Height : Math.Max(track.Height, TimelineTheme.TrackControlsMinHeight),
                Contributing = Tracks.IsContributing(track, tracks),
            };
            layout.Lanes.Add(lane);
            layout.ByTrackId[track.Id] = lane;
            y += lane.Height;
            if (!track.Expandable || !expanded.Contains(track.Id)) continue;
            var layerCount = items.Where(i => i.TrackId == track.Id).Select(i => i.Layers?.Count ?? 0).DefaultIfEmpty(0).Max();
            var children = new List<Lane>();
            for (var li = 0; li < layerCount; li++)
            {
                var child = new Lane { Track = track, LayerIndex = li, Y = y, Height = track.LayerHeight, Index = layout.Lanes.Count, Contributing = lane.Contributing };
                layout.Lanes.Add(child); children.Add(child); y += child.Height;
            }
            layout.LayerByTrackId[track.Id] = children;
        }
        layout.TotalHeight = y;
        return layout;
    }

    /// <summary>Lane under a vertical offset, or null below the last one.</summary>
    public Lane? LaneAtY(double y) => Lanes.FirstOrDefault(l => y >= l.Y && y < l.Y + l.Height);
}

public static class Tracks
{
    public static TimelineTrackMediaType MediaType(TimelineTrack t) =>
        t.MediaType ?? (t.Kind is TimelineItemKind.Narration or TimelineItemKind.Music ? TimelineTrackMediaType.Audio : TimelineTrackMediaType.Video);

    public static bool IsExplicitlyEnabled(TimelineTrack t) => t.Enabled;

    /// <summary>True when the track contributes after explicit visibility and soloing.</summary>
    public static bool IsContributing(TimelineTrack track, IReadOnlyList<TimelineTrack> tracks)
    {
        if (!IsExplicitlyEnabled(track)) return false;
        var type = MediaType(track);
        var hasSolo = tracks.Any(c => MediaType(c) == type && c.Solo && IsExplicitlyEnabled(c));
        return !hasSolo || track.Solo;
    }

    public static List<TimelineTrack> Reorder(List<TimelineTrack> tracks, string sourceId, string targetId, bool after)
    {
        var si = tracks.FindIndex(t => t.Id == sourceId);
        if (si < 0 || sourceId == targetId || tracks.All(t => t.Id != targetId)) return tracks;
        var next = new List<TimelineTrack>(tracks);
        var src = next[si]; next.RemoveAt(si);
        next.Insert(next.FindIndex(t => t.Id == targetId) + (after ? 1 : 0), src);
        return next;
    }
}

public static class Collision
{
    const double Epsilon = 1e-6;

    /// <summary>Slide a clip to the nearest position that overlaps nothing on the target track (a magnetic timeline).</summary>
    public static double ResolveOverlap(double desiredStart, double duration, IEnumerable<TimelineItem> neighbours, double fallbackStart)
    {
        var gaps = new List<(double Start, double End)>();
        double cursor = 0;
        foreach (var item in neighbours.OrderBy(i => i.Start))
        {
            if (item.Start - cursor > Epsilon) gaps.Add((cursor, item.Start));
            cursor = Math.Max(cursor, item.Start + item.Duration);
        }
        gaps.Add((cursor, double.PositiveInfinity));
        double best = fallbackStart, bestDistance = double.PositiveInfinity;
        foreach (var (s, e) in gaps)
        {
            if (e - s < duration - Epsilon) continue;
            var latest = double.IsPositiveInfinity(e) ? double.PositiveInfinity : e - duration;
            var clamped = Math.Min(Math.Max(desiredStart, s), latest);
            var d = Math.Abs(clamped - desiredStart);
            if (d < bestDistance) { bestDistance = d; best = clamped; }
        }
        return Math.Max(0, best);
    }

    /// <summary>Furthest legal time for a trim handle before it eats into a neighbour.</summary>
    public static double ClampTrim(bool startEdge, double time, double itemStart, double itemDuration, IEnumerable<TimelineItem> neighbours)
    {
        if (startEdge)
        {
            var prevEnd = neighbours.Where(o => o.Start + o.Duration <= itemStart + Epsilon).Select(o => o.Start + o.Duration).DefaultIfEmpty(0).Max();
            return Math.Max(prevEnd, time);
        }
        var nextStart = neighbours.Where(o => o.Start >= itemStart + itemDuration - Epsilon).Select(o => o.Start).DefaultIfEmpty(double.PositiveInfinity).Min();
        return Math.Min(nextStart, time);
    }

    /// <summary>The visible part of a source inside its composite item, in project time.</summary>
    public static (double Start, double Duration)? VisibleLayerSpan(TimelineItem item, TimelineItemLayer layer)
    {
        var ls = Math.Max(0, layer.Start);
        var le = Math.Min(item.Duration, layer.Start + layer.Duration);
        return le <= ls ? null : (item.Start + ls, le - ls);
    }

    public static double ClampLayerMove(double desiredStart, double duration, double parentDuration) => Math.Max(0, Math.Min(desiredStart, parentDuration - duration));

    public static (double Start, double Duration) ClampLayerTrim(bool startEdge, double time, double originStart, double originDuration, double parentDuration, double minimum)
    {
        if (startEdge)
        {
            var end = originStart + originDuration;
            var s = Math.Max(0, Math.Min(time, end - minimum));
            return (s, end - s);
        }
        var e = Math.Min(parentDuration, Math.Max(time, originStart + minimum));
        return (originStart, e - originStart);
    }

    /// <summary>Apply a parent resize so sources stay at their absolute times; a move keeps local offsets.</summary>
    public static void ApplyCompositeResize(TimelineItem item, double newStart)
    {
        if (item.Layers is null || newStart == item.Start) return;
        var delta = item.Start - newStart;
        foreach (var l in item.Layers) l.Start += delta;
    }
}

public sealed record TopicSpan(TimelineTopic Topic, List<TimelineBeat> Beats, double Start, double Duration);

public static class Topics
{
    public static readonly TimelineTopic Unfiled = new() { Id = "__unfiled", Label = "Unfiled", Objective = "Beats not yet assigned to a topic." };

    /// <summary>Each topic's span as the hull of its beats, ordered by where it starts on the timeline.</summary>
    public static List<TopicSpan> Spans(IReadOnlyList<TimelineTopic> topics, IReadOnlyList<TimelineBeat> beats)
    {
        var known = topics.ToDictionary(t => t.Id);
        return beats.GroupBy(b => b.TopicId ?? Unfiled.Id).Select(g =>
        {
            var ordered = g.OrderBy(b => b.Start).ToList();
            var start = ordered[0].Start;
            var end = ordered.Max(b => b.Start + b.Duration);
            return new TopicSpan(known.GetValueOrDefault(g.Key) ?? Unfiled, ordered, start, end - start);
        }).OrderBy(s => s.Start).ToList();
    }

    public static TopicSpan? SpanAt(IEnumerable<TopicSpan> spans, double seconds) => spans.FirstOrDefault(s => seconds >= s.Start && seconds < s.Start + s.Duration);
}

public static class Automation
{
    public static Automatable<T> Create<T>(T value) => new() { Value = value };

    public static double Evaluate(Automatable<double> p, double time)
    {
        if (!p.Keyframing || p.Keyframes.Count == 0) return p.Value;
        var keys = p.Keyframes.OrderBy(k => k.Time).ToList();
        var next = keys.FindIndex(k => k.Time >= time);
        if (next == 0) return keys[0].Value;
        if (next < 0) return keys[^1].Value;
        var a = keys[next - 1]; var b = keys[next];
        if (b.Time == time || b.Time == a.Time || p.Interpolation == TimelineInterpolation.Hold) return b.Time == time ? b.Value : a.Value;
        var u = (time - a.Time) / (b.Time - a.Time);
        if (p.Interpolation == TimelineInterpolation.Smooth) u = u * u * (3 - 2 * u);
        return a.Value + (b.Value - a.Value) * u;
    }

    public static void SetValue<T>(Automatable<T> p, T value, double time)
    {
        if (!p.Keyframing) { p.Value = value; return; }
        var hit = p.Keyframes.FindIndex(k => Math.Abs(k.Time - time) < 1e-6);
        if (hit >= 0) p.Keyframes[hit] = new TimelineKeyframe<T> { Time = time, Value = value };
        else p.Keyframes.Add(new TimelineKeyframe<T> { Time = time, Value = value });
        p.Keyframes.Sort((x, y) => x.Time.CompareTo(y.Time));
    }
}

/// <summary>Palette and metrics lifted from the beats theme: near-black chrome, one saturated fill per clip kind.</summary>
public static class TimelineTheme
{
    static Color C(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    public static readonly Color Base = C(0x121213), Chrome = C(0x19191a), LaneColor = C(0x1c1c1e), LaneAlt = C(0x202022),
        LaneInactive = C(0x161617), LaneBorder = C(0x2b2b2e), GridMinor = C(0x232326), GridMajor = C(0x33333a),
        Text = C(0xc0c0c3), TextDim = C(0x7c7c83), TextOnFill = C(0xf2f2f4), Playhead = C(0xff3b30), Selection = C(0xffffff), Brand = C(0x7a52ff);

    public readonly record struct KindColors(Color Fill, Color Stroke, Color Detail);

    public static KindColors Kind(TimelineItemKind k) => k switch
    {
        TimelineItemKind.Narration => new(C(0x1d6b4a), C(0x35a877), C(0x8fe3bd)),
        TimelineItemKind.Music => new(C(0x1f5f6b), C(0x2f97ab), C(0x86d9e8)),
        TimelineItemKind.Broll => new(C(0x27567f), C(0x4b8dcc), C(0x9dc7f0)),
        TimelineItemKind.Graphic => new(C(0x4c3690), C(0x8464d8), C(0xc3b0ff)),
        _ => new(C(0x6f6037), C(0xbfa96a), C(0xf0e4c0)),
    };

    public static readonly (Color Fill, Color Stroke)[] TopicPalette =
        [(C(0x3c4a7a), C(0x6d84c8)), (C(0x3f6b57), C(0x63ab8b)), (C(0x6a4570), C(0xa974b3)), (C(0x6d5a35), C(0xb5945a)), (C(0x35606d), C(0x5c9fb3))];

    public const double RulerHeight = 26, TopicBandHeight = 26, BeatBandHeight = 30, ClipRadius = 3, TrimHandle = 7,
        MinTickLabelPx = 92, HeaderWidth = 208, TrackControlsMinHeight = 56, LabelCharWidth = 5.9, SnapPx = 6;

    /// <summary>Fit text to a width by estimate (no measuring on the draw path), with an ellipsis when cut.</summary>
    public static string Truncate(string text, double maxPx)
    {
        var maxChars = (int)Math.Floor(maxPx / LabelCharWidth);
        if (maxChars >= text.Length) return text;
        if (maxChars <= 1) return "";
        return text[..(maxChars - 1)].TrimEnd() + "…";
    }
}
