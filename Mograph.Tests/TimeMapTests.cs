using System.Text.Json.Nodes;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>A camera's time-scale (Ruling 16): take time runs as film time except inside its segments, where film time
/// advances at the segment's speed, eased in and out by a smoothstep over the ease.</summary>
public class TimeMapTests
{
    static readonly TimeMap Slow = TimeMap.From([new TimeScaleSegment(96, 97, 1 / 40.0, .1)]);

    [Fact]
    public void Identity_WhenNoSegments()
    {
        foreach (var x in new[] { 0, 1.25, 96.5, 333.99 }) { Assert.Equal(x, TimeMap.Identity.FilmAt(x)); Assert.Equal(x, TimeMap.From([]).TakeAt(x)); }
        Assert.Equal(334, TimeMap.Identity.TakeLength(334));
        Assert.True(TimeMap.Identity.IsIdentity);
    }

    [Fact]
    public void Segment_StretchesTakeBy_SpanOverSpeed()
    {
        // the stretch by a plain Riemann sum of 1/speed (its own, independent integral)
        double speed(double f)
        {
            static double S(double u) { u = Math.Clamp(u, 0, 1); return u * u * (3 - 2 * u); }
            if (f <= 96 || f >= 97) return 1;
            if (f < 96.1) return 1 + (1 / 40.0 - 1) * S((f - 96) / .1);
            if (f > 96.9) return 1 / 40.0 + (1 - 1 / 40.0) * S((f - 96.9) / .1);
            return 1 / 40.0;
        }
        double extra = 0; const int N = 2_000_000;
        for (var k = 0; k < N; k++) { var f = 96 + (k + .5) / N; extra += (1 / speed(f) - 1) / N; }
        Assert.Equal(334 + extra, Slow.TakeLength(334), 4);
        Assert.InRange(Slow.TakeLength(334) - 334, 32, 39);   // 39 s with no ease, less with it
        Assert.Equal(96, Slow.TakeAt(96), 12); Assert.Equal(50, Slow.FilmAt(50), 12);
        Assert.Equal(334 + extra - 0.5, Slow.TakeAt(333.5), 4);
    }

    [Fact]
    public void FilmAt_IsMonotone_AndInvertsTakeAt()
    {
        var end = Slow.TakeLength(334); double prev = -1;
        for (var k = 0; k <= 10_000; k++)
        {
            var take = end * k / 10_000.0; var film = Slow.FilmAt(take);
            Assert.True(film >= prev, $"not monotone at {take}"); prev = film;
            Assert.InRange(Math.Abs(Slow.TakeAt(film) - take), 0, 1e-9);
        }
    }

    [Fact]
    public void Sidecar_HasOneEntryAFrame()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tm-{Guid.NewGuid():N}.json");
        try
        {
            Slow.WriteSidecar(path, 10, 0, 50);
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            var frames = root["frames"]!.AsArray();
            Assert.Equal(50, frames.Count);
            Assert.Equal(4.9, (double)frames[49]![0]!, 9); Assert.Equal(Slow.FilmAt(4.9), (double)frames[49]![1]!, 9);
            Assert.Equal(10, (int)root["fps"]!);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Chapter_NamesTheSlowSpan()
    {
        var (start, end, title) = Slow.Chapters(0).Single();
        Assert.Equal(96, start, 9); Assert.Equal(Slow.TakeAt(97), end, 9);
        Assert.Equal("slow motion ×40 (film 96.000–97.000 s)", title);
    }
}
