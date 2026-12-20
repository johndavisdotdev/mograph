using System.Collections.Concurrent;
using System.Diagnostics;

namespace Mograph.Controls.Preview;

/// <summary>
/// Where a frame's time goes: named wall-clock spans and counters, gathered only when MOGRAPH_PROFILE is set (otherwise
/// every call is one branch). <see cref="Report"/> gives the totals; the <c>takes</c> command prints them per frame.
/// Spans nest freely; each is wall time, so a span inside another is counted in both.
/// </summary>
public static class FrameProfile
{
    public static bool On { get; set; } = Environment.GetEnvironmentVariable("MOGRAPH_PROFILE") is { Length: > 0 } v && v != "0";

    static readonly ConcurrentDictionary<string, long[]> Totals = new();   // name → [ticks, calls]

    /// <summary>Time a span: <c>using var _ = FrameProfile.Span("name");</c>.</summary>
    public static Scope Span(string name) => On ? new Scope(name, Stopwatch.GetTimestamp()) : default;

    /// <summary>Count an event without timing it.</summary>
    public static void Count(string name, long by = 1)
    {
        if (!On) return;
        var t = Totals.GetOrAdd(name, _ => new long[2]);
        Interlocked.Add(ref t[1], by);
    }

    /// <summary>Add a duration measured elsewhere (the GPU's own clock), in milliseconds.</summary>
    public static void Add(string name, double ms) => AddTicks(name, (long)(ms * Stopwatch.Frequency / 1000));

    static void AddTicks(string name, long ticks)
    {
        var t = Totals.GetOrAdd(name, _ => new long[2]);
        Interlocked.Add(ref t[0], ticks); Interlocked.Increment(ref t[1]);
    }

    /// <summary>Every span and counter so far: total milliseconds (0 for a bare counter) and calls.</summary>
    public static IReadOnlyDictionary<string, (double Ms, long Calls)> Report() =>
        Totals.ToDictionary(kv => kv.Key, kv => (kv.Value[0] * 1000.0 / Stopwatch.Frequency, kv.Value[1]));

    public static void Reset() => Totals.Clear();

    public readonly struct Scope(string? name, long start) : IDisposable
    {
        public void Dispose() { if (name is not null) AddTicks(name, Stopwatch.GetTimestamp() - start); }
    }
}
