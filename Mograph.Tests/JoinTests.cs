using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>The nodes inside a mouth's ball, filled from the other mouth's surroundings on the GPU.</summary>
public unsafe class JoinTests(ITestOutputHelper output)
{
    internal const double B = 2, A = B / 2, H = A / 16; const int Nv = 32;
    static double Psi2(double rho) => 1 + A * A / (rho * rho);
    static double Phi(double rho) => (Math.Atan((rho - A * A / rho) / B) - Math.PI / 2) / Math.Sqrt(4 * Math.PI);

    internal static (GridSet Gs, Atlas At) Make(MetalCompute M, D3 va = default, D3 vb = default)
    {
        var map = GridMap.Make(96, .5, 26, 60, default);
        MouthCut Cut(D3 c, D3 v, int side, D3 ex, D3 ey, D3 ez) => new(c, v, ex, ey, ez, A, A - 4 * H, 4 * H, 0, side);
        var at = new Atlas([
            Cut(new D3(-6, 0, 0), va, 0, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1)),
            Cut(new D3(6, .5, 0), vb, 1, new D3(0, 1, 0), new D3(0, 0, 1), new D3(1, 0, 0))]);
        var centres = at.Mouths.Select(m => new Centre(m.C, H, 1.5 * m.DonorReach)).ToList();
        var notes = new List<string>();
        var boxes = GridLayout.Make(map, centres, 32, 3, 400L << 20, notes);
        Assert.Empty(notes);
        var gs = new GridSet(M, map, boxes, new NRU(), false, Nv, centres);
        return (gs, at);
    }

    /// <summary>Fill every grid: exact Ellis about the nearer mouth, plus what `extra` adds (variable, place, mouth).</summary>
    internal static void Fill(GridSet gs, Atlas at, Func<int, D3, int, double>? extra = null)
    {
        foreach (var g in gs.Grids)
        {
            var u = MetalCompute.Ptr<float>(g.U); long N = g.N3;
            for (var k = 0; k < g.N; k++) for (var j = 0; j < g.N; j++) for (var i = 0; i < g.N; i++)
            {
                var x = g.Node(i, j, k); long p = ((long)k * g.N + j) * g.N + i;
                var m = (x - at.Mouths[0].C).Length < (x - at.Mouths[1].C).Length ? 0 : 1;
                var rho = Math.Max((x - at.Mouths[m].C).Length, .05);
                for (var v = 0; v < Nv; v++)
                {
                    double f = v switch
                    {
                        0 => 1 / (Psi2(rho) * Psi2(rho)), 1 or 4 or 6 => 1, 17 => 1,
                        30 => m == 0 ? Phi(rho) : -Phi(rho), _ => 0,
                    };
                    u[v * N + p] = (float)(f + (extra?.Invoke(v, x, m) ?? 0));
                }
            }
        }
    }

    [Fact]
    public void ExactEllis_IsAFixedPointOfTheJoin()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var (gs, at) = Make(M);
        Fill(gs, at);
        // spoil the nodes the join must fill (by a fifth of a unit in every variable), so that passing means it filled
        // them, and that it did so from evolved nodes alone: one pass must be enough.
        gs.SetAtlas(at);
        var (joins, holds, _) = JoinTable.Make(gs, at);
        Assert.Equal(2, joins.Select(j => j.Dst).Distinct().Count());
        foreach (var jn in joins)
        {
            var g = gs.Grids[jn.Dst]; var u = MetalCompute.Ptr<float>(g.U); var t = MetalCompute.Ptr<float>(jn.Table);
            for (var e = 0; e < jn.Count; e++) { var p = BitConverter.SingleToInt32Bits(t[e * JoinTable.Row]); for (var v = 0; v < Nv; v++) u[v * (long)g.N3 + p] += .2f; }
        }
        gs.SetAtlas(at);
        double worst = 0, worstGam = 0; var count = 0; var byPass = new List<double>();
        for (var pass = 0; pass < 40; pass++)
        {
            var bt = M.Begin(); gs.Join(bt, g => g.U); bt.Commit();
            worst = 0; worstGam = 0; count = 0;
            foreach (var jn in joins)
            {
                var g = gs.Grids[jn.Dst]; var u = MetalCompute.Ptr<float>(g.U); var t = MetalCompute.Ptr<float>(jn.Table); long N = g.N3;
                var m = (g.Box.Mid - at.Mouths[0].C).Length < (g.Box.Mid - at.Mouths[1].C).Length ? 0 : 1;
                for (var e = 0; e < jn.Count; e++)
                {
                    var p = BitConverter.SingleToInt32Bits(t[e * JoinTable.Row]); count++;
                    var x = g.Node(p % g.N, p / g.N % g.N, p / (g.N * g.N)); var rho = (x - at.Mouths[m].C).Length;
                    void Near(double want, int v, double scale) => worst = Math.Max(worst, Math.Abs(u[v * N + p] - want) / scale);
                    var chi = 1 / (Psi2(rho) * Psi2(rho));
                    Near(chi, 0, chi); Near(1, 1, 1); Near(0, 2, 1); Near(0, 3, 1); Near(1, 4, 1); Near(0, 5, 1); Near(1, 6, 1);
                    Near(0, 7, 1); for (var q = 0; q < 6; q++) Near(0, 8 + q, 1);
                    Near(1, 17, 1); for (var q = 0; q < 3; q++) Near(0, 18 + q, 1);
                    Near(m == 0 ? Phi(rho) : -Phi(rho), 30, 1); Near(0, 31, 1);
                    for (var q = 0; q < 3; q++) worstGam = Math.Max(worstGam, Math.Abs(u[(14 + q) * N + p]));
                }
            }
            byPass.Add(worst);
        }
        output.WriteLine("worst error after passes 1, 2, 4, 8, 16, 40 of the join: " + string.Join(" ", new[] { 0, 1, 3, 7, 15, 39 }.Select(i => byPass[i].ToString("0.0e0"))));
        Assert.True(byPass[0] < 2e-4, $"one pass of the join should fill exactly: error {byPass[0]:0.0e0}");
        output.WriteLine($"{count} joined nodes, {holds.Sum(h => h.Count)} held; worst relative error {worst:0.0e0}; worst Γ̃ {worstGam:0.0e0}");
        Assert.True(count > 2000);
        Assert.True(worst < 2e-4, $"worst error {worst:0.0e0}");
        Assert.True(worstGam < 2e-3, $"Γ̃ should vanish for exact Ellis: {worstGam:0.0e0}");
        // held nodes are flat
        foreach (var hd in holds) { var g = gs.Grids[hd.Grid]; var p = MetalCompute.Ptr<int>(hd.List)[0]; Assert.Equal(1f, MetalCompute.Ptr<float>(g.U)[p]); }
    }

    [Fact]
    public void AVectorAndATensor_CrossTheJoin()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var (gs, at) = Make(M, new D3(.02, 0, .01), new D3(0, -.03, 0));
        // smooth extra fields about each mouth: a shift, a trace K and a traceless Ã (γ̃ = δ, so tracelessness is plain)
        static double Extra(int v, D3 x, int m)
        {
            var s = m == 0 ? 1 : -1.3;
            return v switch
            {
                7 => .02 * s * Math.Sin(.4 * x.Y),
                8 => .01 * s * Math.Cos(.3 * x.Z), 11 => -.004 * s * Math.Cos(.3 * x.Z), 13 => -.006 * s * Math.Cos(.3 * x.Z), 9 => .008 * s * Math.Sin(.5 * x.X), 12 => -.005 * s,
                18 => .03 * s * Math.Cos(.2 * x.Y), 19 => -.02 * s, 20 => .01 * s * Math.Sin(.3 * x.X),
                31 => .01 * s * Math.Cos(.2 * x.Z),
                _ => 0,
            };
        }
        Fill(gs, at, Extra);
        gs.SetAtlas(at);
        var bt = M.Begin(); gs.Join(bt, g => g.U); bt.Commit();
        var (joins, _, _) = JoinTable.Make(gs, at);
        double worst = 0; Span<double> J = stackalloc double[9]; var checkedNodes = 0;
        int[,] sym = { { 0, 1, 2 }, { 1, 3, 4 }, { 2, 4, 5 } };
        foreach (var jn in joins)
        {
            var g = gs.Grids[jn.Dst]; var u = MetalCompute.Ptr<float>(g.U); var t = MetalCompute.Ptr<float>(jn.Table); long N = g.N3;
            var m = (g.Box.Mid - at.Mouths[0].C).Length < (g.Box.Mid - at.Mouths[1].C).Length ? 0 : 1;
            for (var e = 0; e < jn.Count; e++)
            {
                var p = BitConverter.SingleToInt32Bits(t[e * JoinTable.Row]);
                var x = g.Node(p % g.N, p / g.N % g.N, p / (g.N * g.N)); var y = at.Map(m, x); var o = 1 - m;
                // The two mouths' test fields are unrelated, so only nodes whose donors are all outside the other join
                // sphere can be checked against them (the rest read the other mouth's filled nodes as well).
                if ((y - at.Mouths[o].C).Length < A + 3 * Math.Sqrt(3) * H) continue;
                checkedNodes++;
                at.Jacobian(m, x, J); var rate = at.MapRate(m, x);
                var rho2 = (y - at.Mouths[o].C).Length; var chiS = 1 / (Psi2(rho2) * Psi2(rho2));
                double F(int v) => Extra(v, y, o);
                // there: K_ij = (Ã_ij + δ_ij K/3)/χ
                var Kd = new double[3, 3];
                for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) Kd[i, j] = (F(8 + sym[i, j]) + (i == j ? F(7) / 3 : 0)) / chiS;
                var om = A * A / D3.Dot(x - at.Mouths[m].C, x - at.Mouths[m].C); var chi = chiS / (om * om);
                var Kp = new double[3, 3]; double tr = 0;
                for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) { double sum = 0; for (var k = 0; k < 3; k++) for (var l = 0; l < 3; l++) sum += J[3 * k + i] * J[3 * l + j] * Kd[k, l]; Kp[i, j] = sum; if (i == j) tr += chi * sum; }
                void Near(double want, int v, double scale) => worst = Math.Max(worst, Math.Abs(u[v * N + p] - want) / scale);
                Near(chi, 0, chi); Near(tr, 7, .02);
                for (var i = 0; i < 3; i++) for (var j = i; j < 3; j++) Near(chi * Kp[i, j] - (i == j ? tr / 3 : 0), 8 + sym[i, j], .01);
                // β = J⁻¹(β′ + ∂T/∂t): J⁻¹ = Jᵀ/Ω² for a conformal map
                var bp = new D3(F(18), F(19), F(20)) + rate;
                for (var i = 0; i < 3; i++) Near((J[i] * bp.X + J[3 + i] * bp.Y + J[6 + i] * bp.Z) / (om * om), 18 + i, .03);
                Near(F(31), 31, .01);
            }
        }
        output.WriteLine($"{checkedNodes} nodes checked; worst error relative to the fields' sizes: {worst:0.0e0}");
        Assert.True(checkedNodes > 500);
        Assert.True(worst < 1e-3, $"worst error {worst:0.0e0}");
    }
}
