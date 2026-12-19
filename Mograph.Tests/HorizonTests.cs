using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

public class HorizonTests(ITestOutputHelper output)
{
    /// <summary>A moment of time symmetry of Schwarzschild in isotropic coordinates: γ = ψ⁴ δ, ψ = 1 + M/2r, K = 0.</summary>
    static Func<D3, double[]?> Isotropic(double M, D3 at) => x =>
    {
        var r = (x - at).Length; if (r < 1e-6) return null;
        var p4 = Math.Pow(1 + M / (2 * r), 4);
        return [p4, 0, 0, p4, 0, p4, 0, 0, 0, 0, 0, 0];
    };

    /// <summary>A Kerr–Schild slice of Kerr (spin along z): γ = δ + 2H l l, K_ij = (D_i β_j + D_j β_i) / 2α with β_i = 2H l_i.</summary>
    static Func<D3, double[]?> KerrSchild(double M, double a) => x =>
    {
        static void Parts(D3 x, double M, double a, double[] g, double[] bl, out double alpha)
        {
            double R2 = x.X * x.X + x.Y * x.Y + x.Z * x.Z, w = R2 - a * a;
            var r = Math.Sqrt(.5 * (w + Math.Sqrt(w * w + 4 * a * a * x.Z * x.Z)));
            var H = M * r * r * r / (r * r * r * r + a * a * x.Z * x.Z);
            double[] l = [(r * x.X + a * x.Y) / (r * r + a * a), (r * x.Y - a * x.X) / (r * r + a * a), x.Z / r];
            g[0] = 1 + 2 * H * l[0] * l[0]; g[1] = 2 * H * l[0] * l[1]; g[2] = 2 * H * l[0] * l[2];
            g[3] = 1 + 2 * H * l[1] * l[1]; g[4] = 2 * H * l[1] * l[2]; g[5] = 1 + 2 * H * l[2] * l[2];
            for (var i = 0; i < 3; i++) bl[i] = 2 * H * l[i];
            alpha = 1 / Math.Sqrt(1 + 2 * H);
        }
        int[,] S = { { 0, 1, 2 }, { 1, 3, 4 }, { 2, 4, 5 } };
        var g = new double[6]; var b = new double[3];
        Parts(x, M, a, g, b, out var al);
        const double e = 1e-4;
        var dg = new double[3, 6]; var db = new double[3, 3];
        for (var k = 0; k < 3; k++)
        {
            double[] gp = new double[6], gm = new double[6], bp = new double[3], bm = new double[3];
            Parts(x + D3.Axis(k) * e, M, a, gp, bp, out _); Parts(x - D3.Axis(k) * e, M, a, gm, bm, out _);
            for (var q = 0; q < 6; q++) dg[k, q] = (gp[q] - gm[q]) / (2 * e);
            for (var i = 0; i < 3; i++) db[k, i] = (bp[i] - bm[i]) / (2 * e);
        }
        // inverse metric
        double c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
        var id = 1 / (g[0] * c0 + g[1] * c1 + g[2] * c2);
        double[] gu = [c0 * id, c1 * id, c2 * id, (g[0] * g[5] - g[2] * g[2]) * id, (g[1] * g[2] - g[0] * g[4]) * id, (g[0] * g[3] - g[1] * g[1]) * id];
        var res = new double[12]; g.CopyTo(res, 0);
        for (var i = 0; i < 3; i++) for (var j = i; j < 3; j++)
        {
            double conn = 0;                                 // Γ^k_ij β_k
            for (var k = 0; k < 3; k++)
            {
                double gam = 0;
                for (var l = 0; l < 3; l++) gam += .5 * gu[S[k, l]] * (dg[i, S[l, j]] + dg[j, S[l, i]] - dg[l, S[i, j]]);
                conn += gam * b[k];
            }
            res[6 + S[i, j]] = (db[i, j] + db[j, i] - 2 * conn) / (2 * al);
        }
        return res;
    };

    [Fact]
    public void Schwarzschild_IsotropicSlice_HasHorizonAtHalfM()
    {
        var h = HorizonFinder.Find(Isotropic(1, default), default, .8, new D3(0, 0, 1), 1e-3);
        Assert.NotNull(h);
        output.WriteLine($"{h}");
        Assert.Equal(.5, h.MeanRadius, 1e-3);
        Assert.Equal(1, h.Mass, 1e-3);
        Assert.True(h.Spin < .02, $"spin {h.Spin}");
    }

    [Fact]
    public void KerrSchild_Slice_GivesMassAndSpin()
    {
        var h = HorizonFinder.Find(KerrSchild(1, .6), default, 2.2, new D3(0, 0, 1), 1e-3);
        Assert.NotNull(h);
        output.WriteLine($"{h}");
        Assert.Equal(1, h.Mass, .01);
        Assert.Equal(.6, h.Spin, .03);
    }

    [Fact]
    public void Offset_Guess_StillFinds()
    {
        var h = HorizonFinder.Find(Isotropic(2, new D3(1, 2, 3)), new D3(1.2, 2.1, 2.9), 1.5, new D3(0, 1, 0), 1e-3);   // 0.2 M-ish off, another axis
        Assert.NotNull(h);
        output.WriteLine($"{h}");
        Assert.Equal(2, h.Mass, 2e-3);
        Assert.True((h.Centre - new D3(1, 2, 3)).Length < .01, $"centre {h.Centre}");
    }

    [Fact]
    public void NoHorizon_InFlatSpace_IsNull()
    {
        Assert.Null(HorizonFinder.Find(_ => [1, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0], default, 1, new D3(0, 0, 1), 1e-3));
    }
}
