namespace Mograph.Controls.Timeline;

// Domain model for the timeline, ported from the beats UI (packages/ui/src/timeline/core/types.ts).
// Everything is in seconds; frames only appear when formatting a timecode or snapping at the edge.

/// <summary>What a piece of timeline content is; drives its colour and how its body is drawn.</summary>
public enum TimelineItemKind { Narration, Broll, Graphic, Caption, Music }

public enum TimelineTrackMediaType { Audio, Video }

public enum TimelineCompositingMode { Overlay, Subtract, Intersect, Union, Screen, Mask, Multiply, Add }

public enum TimelineInterpolation { Hold, Linear, Smooth }

public sealed class TimelineKeyframe<T>
{
    /// <summary>Seconds relative to the beginning of the owning layer or item.</summary>
    public double Time { get; set; }
    public T Value { get; set; } = default!;
}

/// <summary>A value that is either static or driven by keyframes.</summary>
public sealed class Automatable<T>
{
    public T Value { get; set; } = default!;
    /// <summary>Diamond-button state. Keyframes stay stored while this is false.</summary>
    public bool Keyframing { get; set; }
    public TimelineInterpolation Interpolation { get; set; } = TimelineInterpolation.Linear;
    public List<TimelineKeyframe<T>> Keyframes { get; set; } = [];
}

/// <summary>One source inside a composite item. <see cref="Start"/> is relative to the owning item's start.</summary>
public sealed class TimelineItemLayer
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public TimelineItemKind Kind { get; set; }
    public double Start { get; set; }
    public double Duration { get; set; }
    public float[]? Waveform { get; set; }
    public bool Locked { get; set; }
}

public sealed class TimelineItem
{
    public string Id { get; set; } = "";
    public string TrackId { get; set; } = "";
    /// <summary>Seconds from the start of the project.</summary>
    public double Start { get; set; }
    /// <summary>Seconds. Always greater than zero.</summary>
    public double Duration { get; set; }
    public string Label { get; set; } = "";
    public TimelineItemKind Kind { get; set; }
    /// <summary>Normalised 0..1 amplitude samples, stretched to fit the item's width.</summary>
    public float[]? Waveform { get; set; }
    /// <summary>Sources composited to produce this item, revealed when its track opens.</summary>
    public List<TimelineItemLayer>? Layers { get; set; }
    public bool Locked { get; set; }

    public TimelineItem Clone() => (TimelineItem)MemberwiseClone();
}

public sealed class TimelineTrack
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public TimelineItemKind Kind { get; set; }
    /// <summary>Lane height in device-independent pixels, clamped to the track-control minimum.</summary>
    public double Height { get; set; } = 56;
    public bool Enabled { get; set; } = true;
    public bool Solo { get; set; }
    public TimelineTrackMediaType? MediaType { get; set; }
    public double VolumeDb { get; set; }
    public double Opacity { get; set; } = 1;
    public TimelineCompositingMode CompositingMode { get; set; }
    public bool Locked { get; set; }
    public bool Expandable { get; set; }
    public bool DefaultExpanded { get; set; }
    public double LayerHeight { get; set; } = 34;
    public int Depth { get; set; }
    /// <summary>A group heading rather than a real lane: no item references it.</summary>
    public bool IsGroup { get; set; }
}

/// <summary>Something the viewer should come away having learned; its span is derived from its beats.</summary>
public sealed class TimelineTopic
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string? Objective { get; set; }
}

/// <summary>A named span of the project, drawn as a band above the lanes.</summary>
public sealed class TimelineBeat
{
    public string Id { get; set; } = "";
    public double Start { get; set; }
    public double Duration { get; set; }
    public string Label { get; set; } = "";
    public string? TopicId { get; set; }
    public string? Script { get; set; }
}

/// <summary>A point in time with a name, such as a music cue. Drawn as a line through the lanes.</summary>
public sealed class TimelineMarker
{
    public string Id { get; set; } = "";
    public double Time { get; set; }
    public string Label { get; set; } = "";
    public Avalonia.Media.Color Color { get; set; } = Avalonia.Media.Color.FromRgb(0x7a, 0x52, 0xff);
}

/// <summary>A keyframe diamond shown on the ruler; the host owns what the key holds.</summary>
public sealed class TimelineKeyMarker
{
    public string Id { get; set; } = "";
    public double Time { get; set; }
}

public sealed class TimelineData
{
    public List<TimelineTrack> Tracks { get; set; } = [];
    public List<TimelineItem> Items { get; set; } = [];
    public List<TimelineBeat> Beats { get; set; } = [];
    public List<TimelineTopic> Topics { get; set; } = [];
    /// <summary>Total project length in seconds.</summary>
    public double Duration { get; set; } = 60;
    public int Fps { get; set; } = 30;
}

/// <summary>Pan and zoom. <see cref="ScrollSeconds"/> is the project time at the left edge of the lane area.</summary>
public readonly record struct TimelineViewport(double PxPerSecond, double ScrollSeconds);

public readonly record struct ItemChange(string Id, string TrackId, double Start, double Duration, string PreviousTrackId, double PreviousStart, double PreviousDuration);
