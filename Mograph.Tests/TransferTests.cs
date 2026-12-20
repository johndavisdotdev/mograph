using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;

namespace Mograph.Tests;

public unsafe class TransferTests
{
    const int Nv = 3;
    // (a wide core: the stretch is only once differentiable at the very centre, by an amount that dies off with the core width)
    static readonly GridMap G0 = GridMap.Make(64, 1, 27, 120, new D3(.5, 0, -1));
    static Box Top => new(0, G0.N, G0.H, G0.Center + new D3(1, 1, 1) * G0.X[0], -1);

    static D3 Pos(Box b, GridMap? m, int i, int j, int k) => new(TransferTable.NodeX(b, m, 0, i), TransferTable.NodeX(b, m, 1, j), TransferTable.NodeX(b, m, 2, k));

    static nint Fill(MetalCompute M, Box b, GridMap? m, Func<D3, int, double> f)
    {
        var n = b.N; var buf = M.Buffer((long)Nv * n * n * n * 4); var u = MetalCompute.Ptr<float>(buf);
        for (var v = 0; v < Nv; v++) for (var k = 0; k < n; k++) for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
            u[(long)v * n * n * n + (k * n + j) * n + i] = (float)f(Pos(b, m, i, j, k), v);
        return buf;
    }

    static void Run(MetalCompute M, Box dst, GridMap? dm, nint dstBuf, Box src, GridMap? sm, nint srcBuf, TransferKind kind)
    {
        var bt = M.Begin(); Transfer.Run(M, bt, Nv, dst, dm, dstBuf, src, sm, srcBuf, kind); bt.Commit();
    }

    /// <summary>Largest error against f, relative to the largest |f|, over the nodes `where` picks; and how many it picked.</summary>
    static (double Err, int Count) Compare(Box b, GridMap? m, nint buf, Func<D3, int, double> f, Func<int, int, int, bool> where)
    {
        var n = b.N; var u = MetalCompute.Ptr<float>(buf); double err = 0, big = 0; var cnt = 0;
        for (var v = 0; v < Nv; v++) for (var k = 0; k < n; k++) for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
        {
            if (!where(i, j, k)) continue;
            var want = f(Pos(b, m, i, j, k), v); cnt++;
            err = Math.Max(err, Math.Abs(u[(long)v * n * n * n + (k * n + j) * n + i] - want)); big = Math.Max(big, Math.Abs(want));
        }
        return (err / big, cnt);
    }

    static bool Edge(Box b, int i, int j, int k) => i < 3 || j < 3 || k < 3 || i >= b.N - 3 || j >= b.N - 3 || k >= b.N - 3;

    [Fact]
    public void Edges_ReproduceAPolynomialOfDegree5_Exactly()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var parent = new Box(1, 41, .5, new D3(-10, -10, -10), 0); var child = new Box(2, 33, .25, new D3(-4, -3.5, -5), 1);
        double F(D3 x, int v) => (v + 1) * (Math.Pow(x.X / 10, 5) - 2 * Math.Pow(x.X / 10, 2) * Math.Pow(x.Y / 10, 3) + Math.Pow(x.Z / 10, 4));
        var pb = Fill(M, parent, null, F); var cb = Fill(M, child, null, (_, _) => 7);
        Run(M, child, null, cb, parent, null, pb, TransferKind.Edges);
        var (e, n) = Compare(child, null, cb, F, (i, j, k) => Edge(child, i, j, k));
        Assert.True(n > 0 && e < 1e-4, $"edge error {e:0.0e0} over {n} nodes");
        var (e2, _) = Compare(child, null, cb, (_, _) => 7, (i, j, k) => !Edge(child, i, j, k));
        Assert.Equal(0, e2);                                  // the interior is untouched
    }

    [Fact]
    public void Edges_FromTheStretchedLevel0_AreSixthOrder()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        double Err(double scale)
        {
            // the same function on a level 0 of spacing 1: its wavelength set by `scale` (twice the scale = half the spacing in wavelengths)
            double F(D3 x, int v) => Math.Sin(x.X / scale) * Math.Cos(2 * x.Y / scale) + .3 * Math.Sin(x.Z / scale);
            var child = new Box(1, 33, .5, new D3(-7.25, -8, -9.1), 0);
            var pb = Fill(M, Top, G0, F); var cb = Fill(M, child, null, (_, _) => 0);
            Run(M, child, null, cb, Top, G0, pb, TransferKind.Edges);
            return Compare(child, null, cb, F, (i, j, k) => Edge(child, i, j, k)).Err;
        }
        double coarse = Err(3), fine = Err(6);
        Assert.True(fine < coarse / 40, $"error {coarse:0.0e0} at one spacing, {fine:0.0e0} at half");
    }

    [Fact]
    public void Covered_CopiesCoincidentNodesExactly_AndLeavesTheRestAlone()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var parent = new Box(1, 41, .5, new D3(-10, -10, -10), 0); var child = new Box(2, 33, .25, new D3(-4, -3.5, -5), 1);
        double F(D3 x, int v) => Math.Sin(x.X) + x.Y * x.Z + v;
        var pb = Fill(M, parent, null, (_, _) => -5); var cb = Fill(M, child, null, F);
        Run(M, parent, null, pb, child, null, cb, TransferKind.Covered);
        bool In(int i, int j, int k) => child.Holds(Pos(parent, null, i, j, k), 6);
        var (e, n) = Compare(parent, null, pb, F, In);
        Assert.Equal(11 * 11 * 11 * Nv, n);                    // the child 6 nodes in: child nodes 6…26, every other one a parent node
        Assert.True(e < 1e-6, $"covered error {e:0.0e0}");
        var (e2, _) = Compare(parent, null, pb, (_, _) => -5, (i, j, k) => !In(i, j, k));
        Assert.Equal(0, e2);
    }

    [Fact]
    public void All_FillsEveryNodeTheSourceHolds()
    {
        using var M = new MetalCompute("Mograph.Controls.Relativity.NR.metal");
        var old = new Box(2, 33, .25, new D3(-4, -3.5, -5), 1); var moved = new Box(2, 33, .25, new D3(-3, -3.5, -5), 1);   // four cells along x
        double F(D3 x, int v) => Math.Cos(x.X) * x.Y + v * x.Z;
        var ob = Fill(M, old, null, F); var nb = Fill(M, moved, null, (_, _) => 9);
        Run(M, moved, null, nb, old, null, ob, TransferKind.All);
        var (e, n) = Compare(moved, null, nb, F, (i, j, k) => i <= 28);
        Assert.True(n == 29 * 33 * 33 * Nv && e < 1e-6, $"{n} nodes, error {e:0.0e0}");
        var (e2, _) = Compare(moved, null, nb, (_, _) => 9, (i, j, k) => i > 28);
        Assert.Equal(0, e2);
    }
}
