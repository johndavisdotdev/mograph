using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

public class WormholeEvolutionTests(ITestOutputHelper output)
{
    internal static DynamicWormhole Worm(string id, D3 a, D3 b, double radius, double length = 0, double offset = 0, double mass = 0, double spin = 0)
    {
        DynamicMouth Mouth(D3 x) => new() { Free = true, X0 = x, At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), spin, mass) };
        return new DynamicWormhole { Id = id, Name = id, B = radius, L = length, Offset = offset, A = Mouth(a), Bm = Mouth(b) };
    }

    static ISolveRecord Ellis(SolveOptions q, double seconds) =>
        TestSolver.Solve([], 10, seconds, q, null, default, [Worm("W", new D3(-Apart / 2, 0, 0), new D3(Apart / 2, 0, 0), 2)])!;
    static readonly double Apart = double.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_TEST_APART"), out var ap) ? ap : 80;

    /// <summary>The time at which |r/b − 1| first passes `level`, by linear interpolation (NaN: never).</summary>
    static double Passes(IReadOnlyList<SolvedSpacetime.ThroatSample> t, double b, double level)
    {
        for (var i = 1; i < t.Count; i++)
        {
            double e0 = Math.Abs(t[i - 1].Radius / b - 1), e1 = Math.Abs(t[i].Radius / b - 1);
            if (e1 >= level && e0 < level) return t[i - 1].T + (t[i].T - t[i - 1].T) * (level - e0) / (e1 - e0);
        }
        return double.NaN;
    }

    static (double T1, double Tau) Departure(ISolveRecord s, ITestOutputHelper output, string label)
    {
        var t = s.Throats[0]; const double b = 2;
        // the time to go from 2% to 20% off is ln(10) e-folding times
        double t1 = Passes(t, b, .01), t2 = Passes(t, b, .02), t20 = Passes(t, b, .2), tau = (t20 - t2) / Math.Log(10);
        output.WriteLine($"{label}: {s.GridCount} grids, finest spacing {s.FinestSpacing:0.####}; constraint {s.HamStart:0.0e0} → {s.HamEnd:0.0e0}; GPU {s.GpuSeconds:0.0} s");
        output.WriteLine($"{label}: radius/b at t = 0: {t[0].Radius / b:0.00000}; 1% off at t = {t1:0.00} ({t1 / b:0.00} b), 2% at {t2:0.00}, 20% at {t20:0.00}; e-folding time {tau:0.000} = {tau / b:0.000} b; ends at r = {t[^1].Radius:0.000}, lapse {t[^1].Lapse:0.000}");
        foreach (var e in s.Events) output.WriteLine("  " + e);
        foreach (var n in s.Notes) output.WriteLine("  note: " + n);
        return (t1, tau);
    }

    [Fact]
    public void Ellis_HoldsItsRadius_ThenDeparts()
    {
        var s = Ellis(SolveOptions.For(SolveQuality.Draft), double.TryParse(Environment.GetEnvironmentVariable("MOGRAPH_TEST_SECONDS"), out var sec) ? sec : 1.8);   // a lone throat inflates here: twice its radius by 1.97 s, and the solve fails at 1.98 s
        var (t1, tau) = Departure(s, output, "draft");
        Report(s, output, 1);
        Assert.False(s.Crashed, "the solve became unstable");
        Assert.InRange(s.Throats[0][0].Radius / 2, .99, 1.01);
        Assert.True(t1 >= 6, $"left its radius by 1% at t = {t1:0.00}, sooner than 3 b");
        Assert.InRange(tau, .6, 6);
    }

    internal static void Report(ISolveRecord s, ITestOutputHelper output, double every)
    {
        output.WriteLine($"{s.GridCount} grids, finest spacing {s.FinestSpacing:0.####}; constraint {s.HamStart:0.0e0} → {s.HamEnd:0.0e0}; GPU {s.GpuSeconds:0.0} s; reached t = {s.EndT:0.0}{(s.Crashed ? " (CRASHED)" : "")}");
        foreach (var n in s.Notes) output.WriteLine("  note: " + n);
        foreach (var e in s.Events) output.WriteLine("  " + e);
        var t = s.Throats[0]; double next = 0; var lastExp = "";
        foreach (var q in t)
        {
            if (!double.IsNaN(q.ExpansionOut)) lastExp = $"expansions {q.ExpansionOut:+0.00;-0.00}/{q.ExpansionIn:+0.00;-0.00}";
            if (q.T < next) continue; next = q.T + every;
            output.WriteLine($"  t = {q.T,5:0.0}: throat r = {q.Radius:0.000}, lapse {q.Lapse:0.000}, {lastExp}");
        }
    }

    internal static DynamicBody HoleBody(string id, D3 x, D3 v, double m) => SolverGoldenTests.Hole(id, x, v, m, true);

    [Fact]
    public void AHole_GoesThroughAWormhole()
    {
        // 38 minutes of GPU: runs only when asked (MOGRAPH_LONG_TESTS=1). Measured (mass 0.115, 0.7 c asked, 2.6 from
        // mouth A, 15 points per M): through at film 0.455 s with its horizon (mass 0.115 → 0.106); throat trapped at
        // 0.528 s; horizons round mouth A at 0.619 s and B at 0.681 s; the wormhole closed at 0.682 s; the hole stopped
        // 1.62 radii out of mouth B at 0.75 s and fell back into the black hole left there by 1.2 s.
        if (Environment.GetEnvironmentVariable("MOGRAPH_LONG_TESTS") != "1") { output.WriteLine("skipped: set MOGRAPH_LONG_TESTS=1 (38 minutes)"); return; }
        // c = 10. The hole is small beside the throat (mass 0.115, throat radius 1): the wormhole's field carries negative
        // energy, and a hole moving through it loses mass at a rate that goes as (its mass ÷ the throat's radius)².
        // Measured with mass 0.4: 0.415 on the way in, 0.32 just after crossing, and no horizon left soon after.
        static double Env(string name, double otherwise) => double.TryParse(Environment.GetEnvironmentVariable(name), System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : otherwise;
        var s = TestSolver.Solve([HoleBody("h", new D3(-40 - Env("MOGRAPH_TEST_START", 2.6), 0, 0), new D3(10 * Env("MOGRAPH_TEST_SPEED", .7), 0, 0), Env("MOGRAPH_TEST_MASS", .115))], 10, Env("MOGRAPH_TEST_SECONDS", 1.2),
            SolveOptions.For(SolveQuality.Draft) with { HolePoints = Env("MOGRAPH_TEST_HOLEPOINTS", 7.5) }, null, default, Env("MOGRAPH_TEST_NOWORM", 0) != 0 ? [] : [Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)])!;
        var h = s.IndexOf("h");
        for (var t = 0.0; t <= s.EndT / 10 + 1e-9; t += .1) { var b = s.At(h, t); output.WriteLine($"  track {t:0.00} s: x {b.X.X:0.00}, speed {b.V.Length / 10:0.00} c, mass {b.Mass:0.000}"); }
        if (s.Wormholes == 0) return;
        Report(s, output, 1.5);
        for (var t = 0.0; t <= s.EndT / 10 + 1e-9; t += .15) { var b = s.At(h, t); output.WriteLine($"  film {t:0.00} s: hole at ({b.X.X:0.00}, {b.X.Y:0.00}, {b.X.Z:0.00}), speed {b.V.Length / 10:0.00} c, mass {b.Mass:0.000}"); }
        Assert.False(s.Crashed, "the solve became unstable");
        Assert.Contains(s.Events, e => e.Contains("went through W"));
        Assert.Contains(s.Events, e => e.Contains("W closed"));
        Assert.True(s.Horizons[h] is not null, "the hole keeps its horizon");
    }

    [Fact]
    public void ATestBody_GoesThrough_AsInTheEngineTier()
    {
        // lone wormhole (throat radius 2), a body without mass aimed a little off mouth A's centre at 0.5 c
        D3 x0 = new(-43, .3, .15), v0 = new(5, 0, 0);
        DynamicBody Ball() => new() { Id = "ball", Name = "ball", Free = true, X0 = x0, V0 = v0, At = _ => new BodyState(0, 0, .05, new D3(0, 0, 1), new D3(1, 0, 0), default) };
        var w = Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2);
        var s = TestSolver.Solve([Ball()], 10, 1.2, SolveOptions.For(SolveQuality.Draft), null, default, [w])!;
        var d = new Dynamics([Ball()], 10, [w]);
        static double When(IEnumerable<string> events) => events.FirstOrDefault(e => e.Contains("went through")) is { } e && System.Text.RegularExpressions.Regex.Match(e, @"film time ([0-9.]+) s") is { Success: true } m ? double.Parse(m.Groups[1].Value.TrimEnd('.'), System.Globalization.CultureInfo.InvariantCulture) : double.NaN;
        for (var t = 0.0; t <= 1.2001; t += .1) { BodySample p = s.At(0, t), q = d.At(0, t); output.WriteLine($"  {t:0.0} s: solved x {p.X.X:0.00} y {p.X.Y:0.00}, engine x {q.X.X:0.00} y {q.X.Y:0.00}"); }
        output.WriteLine("  engine events: " + string.Join(" | ", d.Events));
        BodySample a = s.At(0, 1.2), b = d.At(0, 1.2);
        double ts = When(s.Events), td = When(d.Events);
        var angle = Math.Acos(Math.Clamp(D3.Dot(a.V.Normalized, b.V.Normalized), -1, 1)) * 180 / Math.PI;
        output.WriteLine($"{s.Summary}\n  solved: through at {ts:0.000} s, at 1.2 s ({a.X.X:0.000}, {a.X.Y:0.000}, {a.X.Z:0.000}) moving ({a.V.X:0.00}, {a.V.Y:0.00}, {a.V.Z:0.00})\n  engine: through at {td:0.000} s, at 1.2 s ({b.X.X:0.000}, {b.X.Y:0.000}, {b.X.Z:0.000}) moving ({b.V.X:0.00}, {b.V.Y:0.00}, {b.V.Z:0.00})\n  apart {(a.X - b.X).Length:0.000}, directions {angle:0.00}° apart\n  " + string.Join("\n  ", s.Events));
        Assert.False(s.Crashed);
        Assert.Equal(td, ts, .05 * td);
        Assert.True((a.X - b.X).Length < .05 * 2 + .05 * (b.X - new D3(40, 0, 0)).Length, "exit place");
        Assert.True(angle < 3, "exit direction");
        Assert.False(double.IsNaN(ts) || double.IsNaN(td), "both tiers report the crossing");
        // the track never cuts straight across space between the mouths, and past the solve's end the body coasts at its speed
        for (var t = ts - .02; t <= ts + .02; t += .0005) Assert.True(Math.Abs(s.At(0, t).X.X) > 38, $"at {t:0.0000} s the body is drawn at x = {s.At(0, t).X.X:0.0}, between the mouths");
        var later = s.At(0, 2.2);
        Assert.Equal(a.X.X + a.V.X * 1.0, later.X.X, 1e-6);
    }

    [Fact]
    public void AWormholeWhoseJoinIsCut_GoesOnAsTwoBlackHoles()
    {
        // the join of a resting wormhole is cut by hand at t = 1 (in a film this happens once the throat is trapped and
        // both mouths are behind horizons): each mouth is filled all the way in, and the solve goes on without the join
        var s = TestSolver.Solve([], 10, .4, SolveOptions.For(SolveQuality.Draft) with { SeverAt = 1 }, null, default, [Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)])!;
        output.WriteLine(s.Summary + "\n  " + string.Join("\n  ", s.Events));
        Assert.False(s.Crashed, "the solve became unstable after the join was cut");
        Assert.Contains(s.Events, e => e.Contains("W closed at film time 0.1"));
        Assert.True(double.IsFinite(s.HamEnd) && s.HamEnd < 5e-2, $"constraint at the end {s.HamEnd:0.0e0}");
        Assert.True(s.Throats[0][^1].T <= 1.0 + 1e-6, "the throat is no longer measured once it is closed");
    }

    [Fact]
    public void HoleOnlyScenes_AreUnchanged()
    {
        // an empty list of wormholes is no wormholes: the same solve, number for number
        ISolveRecord Run(IReadOnlyList<DynamicWormhole>? w) => TestSolver.Solve([HoleBody("h", default, new D3(2, 0, 0), 1)], 10, .5, SolveOptions.For(SolveQuality.Draft), null, default, w)!;
        ISolveRecord a = Run(null), b = Run([]);
        output.WriteLine($"{a.Summary}\n{b.Summary}");
        Assert.Equal(a.HamEnd, b.HamEnd);
        Assert.Equal(a.At(0, .5).X.X, b.At(0, .5).X.X);
        Assert.Equal(a.Horizons[0]!.Mass, b.Horizons[0]!.Mass);
        Assert.Equal(a.GridCount, b.GridCount);
    }

    [Fact]
    public void AHoleNearAWormhole_StartsWithTheConstraintSatisfied()
    {
        // hole (mass 0.3, 0.3 c toward mouth A, 6 from it): the starting data hold the constraint near hole and mouths alike
        var s = TestSolver.Solve([HoleBody("h", new D3(-46, 0, 0), new D3(3, 0, 0), .3)], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default, [Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)])!;
        output.WriteLine(s.Summary + "\n  " + string.Join("\n  ", s.Notes));
        Assert.False(s.Crashed);
        Assert.True(s.HamStart < 2e-2, $"constraint at the start {s.HamStart:0.0e0}");
        Assert.True(s.HamEnd < 3 * s.HamStart + 1e-3, $"constraint after 0.5 units of time {s.HamEnd:0.0e0} (start {s.HamStart:0.0e0})");
        Assert.InRange(s.Horizons[0]!.Mass, .285, .315);
    }

    [Fact]
    public void TwoWormholes_StartingDataSettle()
    {
        var s = TestSolver.Solve([], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default,
            [Worm("W1", new D3(-40, 0, 0), new D3(40, 0, 0), 2), Worm("W2", new D3(0, -30, 0), new D3(0, 30, 10), 1.5)])!;
        output.WriteLine(s.Summary + "\n  " + string.Join("\n  ", s.Notes));
        Assert.False(s.Crashed);
        Assert.Equal(2, s.Wormholes);
        Assert.True(s.HamStart < 1e-2, $"constraint at the start {s.HamStart:0.0e0}");
        Assert.InRange(s.Throats[0][0].Radius / 2, .99, 1.01);
        Assert.InRange(s.Throats[1][0].Radius / 1.5, .99, 1.01);
    }
}
