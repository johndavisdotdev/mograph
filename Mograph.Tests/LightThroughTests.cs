using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>Light through a solved wormhole: the join as rays take it (the render kernel's nrCross and its CPU mirror).</summary>
public class LightThroughTests(ITestOutputHelper output)
{
    [Fact]
    public void CrossLight_MirrorsTheAtlas()
    {
        const double a = 1;
        MouthCut[] cuts = [
            new(new D3(-6, 0, 0), default, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), a, a - .25, .25, 0, 0),
            new(new D3(6, .5, 0), default, new D3(0, 1, 0), new D3(0, 0, 1), new D3(1, 0, 0), a, a - .25, .25, 0, 1)];
        var at = new Atlas(cuts);
        // a header with nothing in it but the mouths: 2 nodes, 1 slice, a table of 2, no boxes
        var h = new List<float> { 2, 1, 2, -1, 1, 0, 0, 0, 0, 2, 0, -1, 1, 0, 1, 0, 0 };
        foreach (var mc in cuts) h.AddRange([(float)mc.C.X, (float)mc.C.Y, (float)mc.C.Z, (float)mc.A, (float)mc.Ex.X, (float)mc.Ex.Y, (float)mc.Ex.Z, (float)mc.Ey.X, (float)mc.Ey.Y, (float)mc.Ey.Z, (float)mc.Ez.X, (float)mc.Ez.Y, (float)mc.Ez.Z, 0, 0, 0]);
        var header = h.ToArray(); Span<double> j = stackalloc double[9];
        D3[] offsets = [new(.5, .2, -.3), new(-.4, .6, .5), new(.1, -.6, .7), new(.05, .9, .1)];
        D3[] vectors = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1), new(.3, -.8, .5)];
        for (var m = 0; m < 2; m++) foreach (var o in offsets)
        {
            var x0 = cuts[m].C + o; var x = x0; var p0 = new D3(.7, -.2, .4); var p = p0;
            Assert.Equal(m, SolvedSpacetime.CrossLight(ref x, ref p, header));
            Assert.True((x - at.Map(m, x0)).Length < 1e-5, "the place is the atlas's");
            // a covector: p_B · (J v) = p_A · v for every v
            at.Jacobian(m, x0, j);
            foreach (var v in vectors)
            {
                var jv = new D3(j[0] * v.X + j[1] * v.Y + j[2] * v.Z, j[3] * v.X + j[4] * v.Y + j[5] * v.Z, j[6] * v.X + j[7] * v.Y + j[8] * v.Z);
                Assert.Equal(D3.Dot(p0, v), D3.Dot(p, jv), 5);
            }
        }
        // outside every mouth nothing happens
        var y = new D3(0, 3, 0); var q = new D3(1, 0, 0);
        Assert.Equal(-1, SolvedSpacetime.CrossLight(ref y, ref q, header));
        Assert.Equal(new D3(0, 3, 0), y);
    }

    [Fact]
    public void RaysThroughEllis_MatchTheEngineTier()
    {
        // a lone wormhole (throat radius 2), solved for a moment; rays from 20 away aimed at and around mouth A
        var s = TestSolver.Solve([], 10, .05, SolveOptions.For(SolveQuality.Draft), null, default, [WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)])!;
        RaysThroughEllis(s, output);
    }

    /// <summary>The check itself, on a solve of the lone wormhole above by either solver.</summary>
    internal static void RaysThroughEllis(ISolvedSpacetime s, ITestOutputHelper output)
    {
        Assert.False(s.Crashed);
        var (h, d) = s.LightData(0);
        Assert.Equal(2, (int)h[9]);
        var ws = new WormholeState[] { new("W", 2, 0, new MouthState(new D3(-40, 0, 0), new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0, default), new MouthState(new D3(40, 0, 0), new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0, default), 0) };
        GravityBody[] none = [];
        var cam = new D3(-60, 1.5, .7); D3 fwd = (new D3(-40, 0, 0) - cam).Normalized, right = D3.Cross(fwd, new D3(0, 0, 1)).Normalized, up = D3.Cross(right, fwd);
        var (centre, escape) = Wormholes.EscapeSphere(ws, none, cam);
        var errs = new List<double>(); int through = 0, differ = 0, stopped = 0, winding = 0;
        for (var jy = 0; jy < 9; jy++) for (var ix = 0; ix < 16; ix++)
        {
            double sx = (ix + .5 - 8) / 8 * .16, sy = (jy + .5 - 4.5) / 4.5 * .09;
            var p = Wormholes.CameraRay(ws, none, cam, fwd, up, right, sx, sy);
            var path = new List<(D3 X, D3 P, int Crossings)>();
            var r = Wormholes.Trace(ws, none, cam, p, 60000, escape, centre, path, backward: true);
            var t = SolvedSpacetime.TraceLight(cam, p, 0, h, d, centre, escape);
            if (!r.Escaped || !t.Escaped) { stopped++; continue; }
            if (r.Crossings != t.Crossings) { differ++; continue; }       // grazing the throat: one tracer went through, one round
            if (t.Crossings > 0) through++;
            var dirR = (r.P * -1).Normalized; var dirS = (t.P * -1).Normalized;
            errs.Add(Math.Acos(Math.Clamp(D3.Dot(dirR, dirS), -1, 1)) * 180 / Math.PI);
            var turn = Math.Acos(Math.Clamp(D3.Dot(dirR, (p * -1).Normalized), -1, 1)) * 180 / Math.PI;
            if (errs[^1] > 1 + .07 * turn) { winding++; output.WriteLine($"  ray ({ix},{jy}) crossings {t.Crossings}: error {errs[^1]:0.00}°, turned {turn:0.0}° in the engine tier"); }
        }
        errs.Sort();
        output.WriteLine($"{errs.Count} rays compared ({through} through the wormhole), {differ} grazing (crossings differ), {stopped} stopped; direction error median {errs[errs.Count / 2]:0.000}°, 90% under {errs[errs.Count * 9 / 10]:0.000}°, worst {errs[^1]:0.000}°");
        Assert.True(through >= 20, $"rays should go through the wormhole: {through} did");
        Assert.True(differ <= 16, $"only grazing rays may differ in crossings: {differ} did");
        Assert.True(errs[errs.Count / 2] < 1, "median direction error under 1°");
        // Rays that skim the throat wind round it, and there the turn grows without bound as the ray nears the critical
        // one: the few that do may differ by tens of degrees. Every other ray agrees to 1° + 7% of its turn.
        Assert.True(errs[errs.Count * 9 / 10] < 4, "90% of rays within 4°");
        Assert.True(winding <= 6, $"only rays skimming the throat may differ by more than 1° + 7% of their turn: {winding} did");
    }

    [Fact]
    public void Slices_AreDenseWhereTheCameraSeesThingsMove()
    {
        // 301 stored slices over 12 units of time, room for 45: a hole seen at times 4…6, the mouths at 2…8
        var t = Enumerable.Range(0, 301).Select(i => .04 * i).ToList();
        var pick = SolvedSpacetime.PickSlices(t, 0, 300, 45, [(4, 6)], [(2, 8)]);
        double Gap(double lo, double hi) { var inside = pick.Select(i => t[i]).Where(x => x >= lo && x <= hi).ToList(); return inside.Zip(inside.Skip(1), (a, b) => b - a).DefaultIfEmpty(99).Max(); }
        output.WriteLine($"{pick.Count} slices; widest gap where the hole is seen {Gap(4, 6):0.00}, where the mouths are {Gap(2, 8):0.00}");
        Assert.True(pick.Count <= 45 && pick.Count >= 40);
        Assert.Equal(pick.OrderBy(i => i).Distinct(), pick);
        Assert.Contains(0, pick); Assert.Contains(300, pick);
        Assert.True(Gap(4, 6) <= .13, "the hole moves less than its own width between slices");
        Assert.True(Gap(2, 8) <= .6);
        // nothing marked: spread evenly
        var even = SolvedSpacetime.PickSlices(t, 0, 300, 31, [], []);
        Assert.Equal(31, even.Count); Assert.Equal(10, even[1] - even[0]);
    }
}
