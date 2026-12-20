using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>The solver with refinement boxes, against itself without them at the same finest spacing.</summary>
public class RefinedSolveTests(ITestOutputHelper output)
{
    static readonly D3[] Probes = [new(3, 0, 0), new(0, 5, 0)];
    static SolveOptions Refined => new(96, 6, 6, Levels: 2, BoxN: 32) { Probes = Probes };
    static SolveOptions Unrefined => new(160, 6, 6) { Probes = Probes };
    static readonly Lazy<ISolveRecord> OneRefined = new(() => TestSolver.Solve([SolverGoldenTests.Hole("h", default, default, 1)], 10, .6, Refined, null, default)!);
    static readonly Lazy<ISolveRecord> OneUnrefined = new(() => TestSolver.Solve([SolverGoldenTests.Hole("h", default, default, 1)], 10, .6, Unrefined, null, default)!);

    [Fact]
    public void OneHole_TwoLevels_HoldsStill()
    {
        ISolveRecord r = OneRefined.Value, f = OneUnrefined.Value;
        output.WriteLine($"refined: {r.Summary}\n  {string.Join("\n  ", r.Notes)}\nunrefined: {f.Summary}");
        Assert.False(r.Crashed);
        Assert.Equal(3, r.GridCount);
        Assert.Equal(1 / 6.0, r.FinestSpacing, 9);
        Assert.True(r.At(0, .6).X.Length < .02, $"the hole moved to {r.At(0, .6).X}");
        Assert.True(r.HamEnd < 3 * f.HamEnd, $"constraint {r.HamEnd:0.0e0} refined, {f.HamEnd:0.0e0} unrefined");
        Assert.True(r.GpuSeconds < f.GpuSeconds, $"GPU {r.GpuSeconds:0.0} s refined, {f.GpuSeconds:0.0} s unrefined");
    }

    [Fact]
    public void RefinedEqualsUnrefined_WhereBothResolve()
    {
        ISolveRecord r = OneRefined.Value, f = OneUnrefined.Value;
        for (var i = 0; i < Probes.Length; i++)
        {
            output.WriteLine($"lapse at {Probes[i]}: {r.ProbeLapse[i]:0.00000} refined, {f.ProbeLapse[i]:0.00000} unrefined");
            Assert.Equal(f.ProbeLapse[i], r.ProbeLapse[i], 2e-3);
        }
    }

    [Fact]
    public void ATestBody_OrbitsARefinedHole_AsItDoesAnUnrefinedOne()
    {
        // a massless body on a roughly circular orbit at r = 6: it passes in and out of the level-1 box
        DynamicBody[] Scene() => [SolverGoldenTests.Hole("h", default, default, 1), SolverGoldenTests.Hole("t", new D3(6, 0, 0), new D3(0, 3.6, 0), 0, true)];
        var r = TestSolver.Solve(Scene(), 10, 1, Refined, null, default)!;
        var f = TestSolver.Solve(Scene(), 10, 1, Unrefined, null, default)!;
        foreach (var t in new[] { .25, .5, .75, 1 })
        {
            D3 a = r.At(1, t).X, b = f.At(1, t).X;
            output.WriteLine($"t = {t}: {a} refined, {b} unrefined");
            Assert.True((a - b).Length < .05, $"at {t} s the body is at {a} refined, {b} unrefined");
        }
        Assert.True((r.At(1, 1).X - new D3(6, 0, 0)).Length > 2, "the body moved");
    }

    [Fact]
    public void Puncture_IsTrackedOnTheFinestGrid()
    {
        DynamicBody[] Scene() => [SolverGoldenTests.Hole("h", default, new D3(3, 0, 0), 1, true)];
        var r = TestSolver.Solve(Scene(), 10, .8, Refined, null, default)!;
        var f = TestSolver.Solve(Scene(), 10, .8, Unrefined, null, default)!;
        D3 a = r.At(0, .8).X, b = f.At(0, .8).X;
        output.WriteLine($"{a} refined ({r.Summary})\n{b} unrefined ({f.Summary})");
        Assert.True(b.X > .5, $"the hole moved only {b.X}");
        Assert.True((a - b).Length < .1 * b.X, $"the hole is at {a} refined, {b} unrefined");
    }

    [Fact]
    public void RelaxedData_HasSmallerConstraintThanSampledData()
    {
        DynamicBody[] Scene() => [SolverGoldenTests.Hole("h", default, new D3(3, 0, 0), 1, true)];
        var on = TestSolver.Solve(Scene(), 10, .02, Refined, null, default)!;
        var off = TestSolver.Solve(Scene(), 10, .02, Refined with { RelaxData = false }, null, default)!;
        output.WriteLine($"relaxed {on.HamStart:0.00e0}, sampled {off.HamStart:0.00e0}\n  {string.Join("\n  ", on.Notes)}");
        Assert.True(on.HamStart < off.HamStart / 3, $"constraint {on.HamStart:0.0e0} relaxed, {off.HamStart:0.0e0} sampled");
    }

    [Fact]
    public void RelaxedData_LeavesAResolvedSingleGridAlone()
    {
        var s = TestSolver.Solve([SolverGoldenTests.Hole("h", default, default, 1)], 10, .4, new SolveOptions(64, 3, 3) { RelaxData = true }, null, default)!;
        output.WriteLine($"{s.HamStart:R} {s.HamEnd:R}\n  {string.Join("\n  ", s.Notes)}");
        Assert.Equal(SolverGoldenTests.GoldenOne.HamStart, s.HamStart, SolverGoldenTests.GoldenOne.HamStart * .02);
        Assert.Equal(SolverGoldenTests.GoldenOne.HamEnd, s.HamEnd, SolverGoldenTests.GoldenOne.HamEnd * .02);
    }

    [Fact]
    public void ASolvedHole_KeepsItsMass()
    {
        ISolveRecord r = OneRefined.Value, f = OneUnrefined.Value;
        Horizon? a = r.Horizons[0], b = f.Horizons[0];
        output.WriteLine($"refined {a}\nunrefined {b}");
        Assert.NotNull(a); Assert.NotNull(b);
        Assert.Equal(1, a.Mass, .02);
        Assert.Equal(b.Mass, a.Mass, .01);
        Assert.True(a.Spin < .15, $"spin from shape {a.Spin}");
    }

    [Fact]
    public void AMovingHole_KeepsItsBoxes()
    {
        // fast enough to travel more than its finest box's half-width (3.7)
        var s = TestSolver.Solve([SolverGoldenTests.Hole("h", new D3(-4, 0, 0), new D3(6, 0, 0), 1, true)], 10, 2, Refined, null, default)!;
        var x = s.At(0, 2).X;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}\n  ended at {x}; boxes moved {s.Regrids} times; horizon {s.Horizons[0]}");
        Assert.False(s.Crashed);
        Assert.True(x.X - -4 > 4.5, $"the hole went only from -4 to {x.X}");
        Assert.True(s.Regrids >= 1, "the boxes never moved");
        Assert.True(s.Levels >= 2);
        Assert.All(s.HoleLevels, l => Assert.Equal(s.Levels, l));
        Assert.NotNull(s.Horizons[0]);
        Assert.Equal(1, s.Horizons[0]!.Mass, .1);
        Assert.True(s.HamEnd < 5e-3, $"constraint {s.HamEnd:0.0e0}");
    }

    [Fact]
    public void TwoHoles_Merging_Boxes()
    {
        var s = TestSolver.Solve([SolverGoldenTests.Hole("a", new D3(-5, 0, 0), new D3(4, 0, 0), 1, true), SolverGoldenTests.Hole("b", new D3(5, 0, 0), new D3(-4, 0, 0), 1, true)],
            10, 3, new SolveOptions(112, 6, 6, Levels: 2, BoxN: 32), null, default)!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}\n  {string.Join("\n  ", s.Events)}\n  boxes per level over time: {string.Join(" | ", s.BoxHistory)}");
        Assert.False(s.Crashed);
        Assert.Contains(s.Events, e => e.Contains("merged"));
        Assert.True(s.BoxHistory.Distinct().Count() > 1, "the number of boxes per level never changed");
    }

    [Fact]
    public void LightData_FindsTheFinestGrid()
    {
        var r = OneRefined.Value;
        var (h, d) = r.LightData(.6);
        var f = new float[SolvedSpacetime.LightFields];
        // (3, 0, 0) is inside the finest box, (0, 5, 0) inside the level-1 box only, (0, 9, 0) on level 0 only
        Assert.Equal(0, SolvedSpacetime.SampleLight(Probes[0], r.EndT, h, d, f));
        output.WriteLine($"lapse at {Probes[0]}: {f[0]:0.0000} from the slices, {r.ProbeLapse[0]:0.0000} from the grids");
        Assert.Equal(r.ProbeLapse[0], f[0], .02 * r.ProbeLapse[0]);
        Assert.Equal(1, SolvedSpacetime.SampleLight(Probes[1], r.EndT, h, d, f));
        output.WriteLine($"lapse at {Probes[1]}: {f[0]:0.0000} from the slices, {r.ProbeLapse[1]:0.0000} from the grids");
        Assert.Equal(r.ProbeLapse[1], f[0], .02 * r.ProbeLapse[1]);
        Assert.Equal(-1, SolvedSpacetime.SampleLight(new D3(0, 9, 0), r.EndT, h, d, f));
        Assert.InRange(f[0], .85f, .95f);                    // 1 − M/r, roughly
        Assert.Equal(-2, SolvedSpacetime.SampleLight(new D3(0, 900, 0), r.EndT, h, d, f));
        // the lapse's gradient is stored too: it is the slope of the stored lapse
        SolvedSpacetime.SampleLight(Probes[1] + new D3(0, .5, 0), r.EndT, h, d, f); var up = f[0];
        SolvedSpacetime.SampleLight(Probes[1] - new D3(0, .5, 0), r.EndT, h, d, f); var dn = f[0];
        SolvedSpacetime.SampleLight(Probes[1], r.EndT, h, d, f);
        output.WriteLine($"lapse gradient at {Probes[1]}: {f[2]:0.0000} stored, {up - dn:0.0000} by difference");
        Assert.True(f[2] > 0);
        Assert.Equal(up - dn, f[2], .1 * f[2]);
        // an unrefined solve has no box slots, and the same arrays come back for the same moment
        var u = OneUnrefined.Value; var (hu, du) = u.LightData(.6);
        Assert.Equal(0, hu[8]);
        Assert.Equal(-1, SolvedSpacetime.SampleLight(Probes[0], u.EndT, hu, du, f));
        Assert.Equal(u.ProbeLapse[0], f[0], .02 * u.ProbeLapse[0]);
        Assert.Same(du, u.LightData(.6).Data);
    }

    // ── found by the stage's review ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AStarFarFromAHole_StaysPut_AndSlicesStayFrequent()
    {
        // far apart: the solve adds levels, and level 0 no longer resolves the star
        var s = TestSolver.Solve([SolverGoldenTests.Hole("h", default, default, 1, true), SolverGoldenTests.Star("s", new D3(60, 0, 0), default, .2, 3)],
            10, 1, SolveOptions.For(SolveQuality.Draft), null, default)!;
        var x = s.At(1, 1).X;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}\n  {string.Join("\n  ", s.Events)}\n  star at {x}; {s.SnapT.Count} slices");
        Assert.False(s.Crashed);
        Assert.True(s.Levels > 2);
        Assert.True((x - new D3(60, 0, 0)).Length < .2, $"the star is reported at {x}");
        Assert.Empty(s.Events);
        var gap = s.SnapT.Zip(s.SnapT.Skip(1), (a, b) => b - a).Max();
        Assert.True(gap <= 4 * s.FinestSpacing + .2, $"slices are {gap:0.##} apart in time");
    }

    [Fact]
    public void AFastHole_KeepsGoing_AndKeepsItsMass_OnDraft()
    {
        var s = TestSolver.Solve([SolverGoldenTests.Hole("h", default, new D3(5, 0, 0), 1, true)], 10, 5, SolveOptions.For(SolveQuality.Draft), null, default)!;
        double x5 = s.At(0, 5).X.X, x4 = s.At(0, 4).X.X;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}\n  x(4 s) = {x4:0.00}, x(5 s) = {x5:0.00}, horizon {s.Horizons[0]}");
        Assert.False(s.Crashed);
        Assert.True(x5 - x4 > 2, $"the hole has all but stopped: {x5 - x4:0.00} in the last second");
        Assert.NotNull(s.Horizons[0]);
        Assert.Equal(1, s.Horizons[0]!.Mass, .025);
    }

    [Fact]
    public void AHoleThatOutrunsTheFineRegion_IsReported()
    {
        // the fine core is laid over only 5 M of the path, so the hole leaves it
        var s = TestSolver.Solve([SolverGoldenTests.Hole("h", new D3(-4, 0, 0), new D3(8, 0, 0), 1, true)], 10, 5, Refined with { MaxTravel = 5 }, null, default)!;
        output.WriteLine($"{s.Summary}\n  {string.Join("\n  ", s.Notes)}\n  levels {string.Join("", s.HoleLevels.Select(l => l.ToString()).Distinct())}");
        Assert.Contains(s.HoleLevels, l => l < s.Levels);
        Assert.Contains(s.Notes, n => n.Contains("left the finely resolved region"));
    }

    [Fact]
    public void LightData_ThinsSlicesToFitMemory()
    {
        var pick = Enumerable.Range(0, 40).ToList();
        var kept = SolvedSpacetime.ThinToBudget(pick, _ => 1_700_000, 40_000_000);
        Assert.True(kept.Count * 1_700_000L <= 40_000_000);
        Assert.Equal(39, kept[^1]);                            // the latest slice is always kept
        Assert.True(kept.Count >= 10);
        Assert.Equal(pick, SolvedSpacetime.ThinToBudget(pick, _ => 10, 40_000_000));
    }
}
