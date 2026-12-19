using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>The phantom scalar field in the evolution kernel.</summary>
public unsafe class PhantomTests(ITestOutputHelper output)
{
    [Fact]
    public void AScalarWave_InFlatSpace_Travels()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        const double amp = 1e-4, sigma = 1, tEnd = 4;
        var map = GridMap.Make(96, .25, 26, 60, default);
        var centres = new List<Centre> { new(default, .125, 1.5) };
        var boxes = GridLayout.Make(map, centres, 32, 1, 400L << 20, []);
        Assert.Equal(2, boxes.Count);
        var dt = .25 * .125;
        var gs = new GridSet(M, map, boxes, new NRU { sigma = .05f, eta = 1, dt = (float)dt, chiFloor = 1e-6f, alphaExc = .15f, wMax = 10, stride = 1 }, false, 32, centres);
        foreach (var g in gs.Grids)
        {
            var u = MetalCompute.Ptr<float>(g.U); long N = g.N3;
            for (var k = 0; k < g.N; k++) for (var j = 0; j < g.N; j++) for (var i = 0; i < g.N; i++)
            {
                long p = ((long)k * g.N + j) * g.N + i; var r = g.Node(i, j, k).Length;
                u[p] = 1; u[1 * N + p] = 1; u[4 * N + p] = 1; u[6 * N + p] = 1; u[17 * N + p] = 1;
                u[30 * N + p] = (float)(amp * Math.Exp(-r * r / (2 * sigma * sigma)));
            }
        }
        var steps = (int)Math.Round(tEnd / dt);
        for (var done = 0; done < steps; done += 16) { var bt = M.Begin(); if (done == 0) gs.Sync(bt, g => g.U); gs.Step(bt, Math.Min(16, steps - done)); bt.Commit(); }
        static double F(double s, double sg) => Math.Exp(-s * s / (2 * sg * sg));
        double worst = 0, worstMetric = 0;
        var g0 = gs.Grids[0]; var u0 = MetalCompute.Ptr<float>(g0.U); int n = g0.N, c = n / 2;
        for (var i = 3; i < n - 3; i++)
        {
            var x = g0.Node(i, c, c); var r = x.Length; if (r < .3 || r > 6) continue;
            var exact = amp * ((r - tEnd) * F(r - tEnd, sigma) + (r + tEnd) * F(r + tEnd, sigma)) / (2 * r);
            long p = ((long)c * n + c) * n + i;
            worst = Math.Max(worst, Math.Abs(u0[30L * g0.N3 + p] - exact) / amp);
            worstMetric = Math.Max(worstMetric, Math.Abs(u0[p] - 1));
        }
        output.WriteLine($"after t = {tEnd}: worst error {worst:P2} of the pulse's height; χ − 1 at most {worstMetric:0.0e0}");
        Assert.True(worst < .02, $"worst error {worst:P2}");
        Assert.True(worstMetric < 1e-5);
    }

    [Fact]
    public void EllisData_SatisfyTheConstraint_OnlyWithNegativeEnergy()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var (gs, at) = JoinTests.Make(M);
        JoinTests.Fill(gs, at);
        gs.SetAtlas(at);
        double Worst(int extraFlags)
        {
            var bt = M.Begin(); gs.Sync(bt, g => g.U);
            foreach (var g in gs.Grids) { var un = g.Uni; un.flags |= 1 | extraFlags; bt.Run("bssn_rhs", g.N3, un, g.U, g.K, g.MapBuf, g.Mat, g.Ham, gs.Mouths); }
            bt.Commit();
            double worst = 0;
            foreach (var m in at.Mouths)
            {
                var g = gs.Finest(m.C)!; var ham = MetalCompute.Ptr<float>(g.Ham);
                for (var k = 4; k < g.N - 4; k++) for (var j = 4; j < g.N - 4; j++) for (var i = 4; i < g.N - 4; i++)
                {
                    var rho = (g.Node(i, j, k) - m.C).Length; if (rho < m.AIn || rho > 2.5 * m.A) continue;
                    worst = Math.Max(worst, Math.Abs(ham[((long)k * g.N + j) * g.N + i]));
                }
            }
            return worst;
        }
        double phantom = Worst(0), ordinary = Worst(64);
        output.WriteLine($"Hamiltonian constraint near the mouths: {phantom:0.0e0} with negative energy, {ordinary:0.0e0} with positive (2/b² = {2 / (JoinTests.B * JoinTests.B)})");
        Assert.True(phantom < 5e-3, $"constraint {phantom:0.0e0}");
        Assert.True(ordinary > .2, "the sign of the field's energy makes no difference");
    }
}
