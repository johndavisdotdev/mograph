using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

public unsafe class WormholeDataTests(ITestOutputHelper output)
{
    const double B = 2, A = B / 2, H = A / 16;

    internal static (GridSet Gs, Atlas At) Make(MetalCompute M, double apart, int n0 = 128)
    {
        MouthCut Cut(D3 c, int side) => new(c, default, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), A, A - 4 * H, 4 * H, 0, side);
        var at = new Atlas([Cut(new D3(-apart / 2, 0, 0), 0), Cut(new D3(apart / 2, 0, 0), 1)]);
        var centres = at.Mouths.Select(m => new Centre(m.C, H, 1.5 * m.DonorReach)).ToList();
        var half = apart / 2 + 1.5 * at.Mouths[0].DonorReach + 1;
        // level 0's core has to hold each tower: the mouth, and 20 level-1 cells either side of it
        var levels = 1; while (H * Math.Pow(2, levels) * (n0 / 2 - 22 - 12) < half) levels++;
        var h0 = H * Math.Pow(2, levels);
        var map = GridMap.Make(n0, h0, n0 / 2 - 22, Math.Max(60, 6 * half), default);
        var notes = new List<string>();
        var boxes = GridLayout.Make(map, centres, 32, levels, 600L << 20, notes);
        Assert.True(notes.Count == 0 && boxes.Max(b => b.Level) == levels, $"h0 {h0}, levels {levels}: " + string.Join("; ", boxes.Select(b => $"L{b.Level} {b.N}³ h {b.H}")) + " | " + string.Join("; ", notes));
        return (new GridSet(M, map, boxes, new NRU(), false, 32, centres), at);
    }

    [Fact]
    public void EllisData_MatchTheExactSolution()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var (gs, at) = Make(M, 80);
        var r = WormholeData.Relax(gs, at, _ => 1, _ => default, _ => 0, _ => 0, null, x => at.Mouths.Any(m => (x - m.C).Length < 4 * m.A), default);
        output.WriteLine($"{gs.Grids.Count} grids; residual {r.Before:0.0e0} → {r.After:0.0e0} in {r.Sweeps} sweeps (momentum {r.Momentum})");
        Assert.True(r.After < 2e-2 * r.Before || r.After < 1e-5, $"residual {r.Before:0.0e0} → {r.After:0.0e0}");
        double worstPsi = 0, worstPhi = 0;
        for (var m = 0; m < 2; m++)
        {
            var mc = at.Mouths[m]; var g = gs.Finest(mc.C)!; var gi = gs.Grids.IndexOf(g); double? offset = null;
            for (var k = 4; k < g.N - 4; k += 2) for (var j = 4; j < g.N - 4; j += 2) for (var i = 4; i < g.N - 4; i += 2)
            {
                var x = g.Node(i, j, k); var rho = (x - mc.C).Length; if (rho < A || rho > 4 * A) continue;
                var p = (k * g.N + j) * g.N + i;
                var psi = 1 + r.U[gi][p];
                worstPsi = Math.Max(worstPsi, Math.Abs(psi * psi / (1 + A * A / (rho * rho)) - 1));
                var exact = (m == 0 ? 1 : -1) * WormholeData.EllisPhi(rho, A);
                offset ??= r.Phi[gi][p] - exact;
                worstPhi = Math.Max(worstPhi, Math.Abs(r.Phi[gi][p] - exact - offset.Value));
            }
        }
        output.WriteLine($"ψ² against 1 + a²/ρ²: worst {worstPsi:P2}; φ against Ellis: worst {worstPhi:0.0e0} (period {Atlas.Period:0.000})");
        Assert.True(worstPsi < .01, $"ψ² off by {worstPsi:P2}");
        Assert.True(worstPhi < .01 * Atlas.Period, $"φ off by {worstPhi:0.0e0}");
    }

    [Theory]
    [InlineData(1, 0, 0, 0, "stage 4")]
    [InlineData(0, .1, 0, 0, "stage 3")]
    [InlineData(0, 0, 1, 0, "stage 3")]
    [InlineData(0, 0, 0, .5, "stage 3")]
    public void Unsupported_IsRefused(double length, double mass, double offset, double spin, string stage)
    {
        var w = WormholeEvolutionTests.Worm("W", new D3(-8, 0, 0), new D3(8, 0, 0), 2, length, offset, mass, spin);
        var e = Assert.Throws<InvalidOperationException>(() => SolvedSpacetime.Solve([], 10, .1, SolveOptions.For(SolveQuality.Draft), null, default, [w]));
        Assert.Contains(stage, e.Message);
        Assert.Contains("W:", e.Message);
    }

    [Fact]
    public void ParametersTheAppKeysButLeavesConstant_AreNotWhatIsRefused()
    {
        // the app hands every wormhole its radius, length and offset as functions of time, constant or not
        var plain = WormholeEvolutionTests.Worm("W", new D3(-8, 0, 0), new D3(8, 0, 0), 2, mass: .1);
        DynamicWormhole Keyed(Func<double, double> b, Func<double, double> l, Func<double, double> o) => new() { Id = "W", Name = "W", B = 2, A = plain.A, Bm = plain.Bm, BAt = b, LAt = l, OffsetGivenAt = o };
        string Refusal(DynamicWormhole w) => Assert.Throws<InvalidOperationException>(() => SolvedSpacetime.Solve([], 10, 2, SolveOptions.For(SolveQuality.Draft), null, default, [w])).Message;
        Assert.Contains("a mouth with mass", Refusal(Keyed(_ => 2, _ => 0, _ => 0)));       // constants pass; the mouth's mass is what stops it
        Assert.Contains("a throat with length", Refusal(Keyed(_ => 2, t => t > 1 ? .5 : 0, _ => 0)));
        Assert.Contains("a time offset", Refusal(Keyed(_ => 2, _ => 0, t => t > 1.5 ? .2 : 0)));
        Assert.Contains("keyed over time", Refusal(Keyed(t => 2 + .1 * t, _ => 0, _ => 0)));
    }

    [Fact]
    public void AMouthKeyedToGainMassOrSpinLater_IsRefused()
    {
        DynamicWormhole With(Func<double, MouthFrame> at)
        {
            DynamicMouth M(D3 x) => new() { Free = true, X0 = x, At = at };
            return new() { Id = "W", Name = "W", B = 2, A = M(new D3(-8, 0, 0)), Bm = M(new D3(8, 0, 0)) };
        }
        MouthFrame F(double spin, double mass) => new(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), spin, mass);
        string Refusal(DynamicWormhole w) => Assert.Throws<InvalidOperationException>(() => SolvedSpacetime.Solve([], 10, 2, SolveOptions.For(SolveQuality.Draft), null, default, [w])).Message;
        Assert.Contains("a mouth with mass", Refusal(With(t => F(0, t > 1 ? .1 : 0))));
        Assert.Contains("a spinning mouth", Refusal(With(t => F(t > 1.5 ? .3 : 0, 0))));
        Assert.Contains("turns over time", Refusal(With(t => new MouthFrame(new D3(Math.Cos(t), Math.Sin(t), 0), new D3(-Math.Sin(t), Math.Cos(t), 0), new D3(0, 0, 1), 0, 0))));
    }

    [Fact]
    public void AHoleWhoseImageWouldLieWhereTheJoinReads_IsRefused()
    {
        // 1.72 radii from the mouth: its image through the mouth is 0.58 radii from the other centre, in the filled band
        var e = Assert.Throws<InvalidOperationException>(() => SolvedSpacetime.Solve([WormholeEvolutionTests.HoleBody("h", new D3(-41.72, 0, 0), default, .1)], 10, .01, SolveOptions.For(SolveQuality.Draft), null, default,
            [WormholeEvolutionTests.Worm("W", new D3(-40, 0, 0), new D3(40, 0, 0), 2)]));
        Assert.Contains("starts inside or against a wormhole mouth", e.Message);
    }
}
