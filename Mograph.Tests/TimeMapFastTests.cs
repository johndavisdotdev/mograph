using System.Text.Json.Nodes;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>Ruling O8 (RHI-2166): the time-scale extended, additively, for the orbit take's time-lapse: a speed above 1,
/// a take that starts at a negative film time, and an ease on ln(speed) over take seconds (separate in and out).</summary>
public class TimeMapFastTests
{
    [Fact]
    public void ASpeedAboveOne_ShortensTheTake()
    {
        var m = TimeMap.From([new TimeScaleSegment(0, 100, 10, 0)]);
        Assert.Equal(10, m.TakeAt(100), 9);
        Assert.Equal(300 - 90, m.TakeLength(300), 9);
        Assert.Equal(55, m.FilmAt(5.5), 9);
    }

    [Fact]
    public void ATakeMayStartBeforeFilmTimeZero()
    {
        var m = TimeMap.From([new TimeScaleSegment(-100, 0, 10, 0)], start: -100);
        Assert.Equal(-100, m.Start);
        Assert.Equal(-100, m.FilmAt(0), 9);
        Assert.Equal(0, m.FilmAt(10), 9);
        Assert.Equal(5, m.FilmAt(15), 9);
        Assert.Equal(5, m.TakeAt(-50), 9);
        Assert.Equal(10 + 334, m.TakeLength(334), 9);
        Assert.Throws<ArgumentException>(() => TimeMap.From([new TimeScaleSegment(-100, 0, 10, 0)], start: -50));
    }

    /// <summary>The orbit's shape: ×N to the ramp, then ln(speed) falls by a smootherstep over 2 take seconds to ×1.</summary>
    [Fact]
    public void ALogEaseInTakeSeconds_LastsItsTakeSeconds_AndIsSmooth()
    {
        const double N = 59.17, from = -909.74;
        var seg = new TimeScaleSegment(from, 17, N, 0, EaseIn: 0, EaseOut: 2, Log: true, TakeEase: true);
        var m = TimeMap.From([seg], start: from);
        // speed by take time, independently: N, then exp(ln N · (1 − S5)) over the last 2 s
        static double S5(double x) { x = Math.Clamp(x, 0, 1); return x * x * x * (x * (6 * x - 15) + 10); }
        var takeOf17 = m.TakeAt(17); var rampStart = takeOf17 - 2;
        double Speed(double u) => u <= rampStart ? N : u >= takeOf17 ? 1 : Math.Exp(Math.Log(N) * (1 - S5((u - rampStart) / 2)));
        // film time by a plain sum of the speed over take time from the start
        double film = from; const int K = 400_000; var du = takeOf17 / K;
        for (var k = 0; k < K; k++) film += Speed((k + .5) * du) * du;
        Assert.Equal(17, film, 5);
        Assert.Equal(Math.Sqrt(N), m.SpeedAt(m.FilmAt(rampStart + 1)), 6);
        foreach (var u in new[] { 0.0, 3.3, rampStart, rampStart + .25, rampStart + 1.7, takeOf17, takeOf17 + 5 })
            Assert.Equal(u, m.TakeAt(m.FilmAt(u)), 9);
        // C¹: the speed has no step at either end of the ramp
        Assert.Equal(N, m.SpeedAt(m.FilmAt(rampStart + 1e-6)), 3);
        Assert.Equal(1, m.SpeedAt(m.FilmAt(takeOf17 - 1e-6)), 6);
    }

    [Fact]
    public void TheNewFields_RoundTripThroughTheProject()
    {
        var node = JsonNode.Parse("""[{"from": -909.74, "to": 17, "speed": 59.17, "ease": 0, "easeIn": 0, "easeOut": 2, "shape": "log", "easeUnit": "take", "start": -909.74}]""");
        var m = TimeMap.Read(node);
        Assert.Equal(-909.74, m.Start, 12);
        var s = m.Segments[0];
        Assert.True(s.Log && s.TakeEase);
        Assert.Equal(2, s.Out, 12); Assert.Equal(0, s.In, 12);
        var back = TimeMap.Read(m.Write());
        Assert.Equal(m.FilmAt(12.5), back.FilmAt(12.5), 12);
        Assert.Equal(m.Start, back.Start);
        // a plain slow-motion segment writes as it did (no new fields)
        var slow = TimeMap.From([new TimeScaleSegment(96, 97, 1 / 40.0, .1)]).Write().ToJsonString();
        Assert.DoesNotContain("easeOut", slow); Assert.DoesNotContain("start", slow);
    }
}
