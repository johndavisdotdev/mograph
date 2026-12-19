using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;

namespace Mograph.Tests;

public class AtlasTests
{
    const double B = 2, A = B / 2, H = A / 16;
    static MouthCut Cut(D3 c, int side, D3 ex, D3 ey, D3 ez) => new(c, default, ex, ey, ez, A, A - 4 * H, 4 * H, 0, side);
    // mouth B's frame is turned, so that the frames matter
    static Atlas Make(double apart = 12) => new([
        Cut(new D3(-apart / 2, 0, 0), 0, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1)),
        Cut(new D3(apart / 2, .5, 0), 1, new D3(0, 1, 0), new D3(0, 0, 1), new D3(1, 0, 0))]);
    static readonly D3[] Offsets = [new(.9, .2, -.3), new(-.4, .8, .5), new(.1, -.6, .7), new(1.2, .1, .2)];

    [Fact]
    public void Map_IsItsOwnInverse()
    {
        var at = Make();
        foreach (var o in Offsets) for (var m = 0; m < 2; m++)
        {
            var x = at.Mouths[m].C + o;
            Assert.True((at.Map(1 - m, at.Map(m, x)) - x).Length < 1e-12);
        }
    }

    [Fact]
    public void Jacobian_IsTheMapsDerivative_Conformal_AndKeepsOrientation()
    {
        var at = Make(); Span<double> j = stackalloc double[9];
        foreach (var o in Offsets)
        {
            var x = at.Mouths[0].C + o; at.Jacobian(0, x, j);
            for (var k = 0; k < 3; k++)
            {
                var e = new D3(k == 0 ? 1e-5 : 0, k == 1 ? 1e-5 : 0, k == 2 ? 1e-5 : 0);
                var d = (at.Map(0, x + e) - at.Map(0, x - e)) * (1 / 2e-5);
                Assert.Equal(d.X, j[k], 6); Assert.Equal(d.Y, j[3 + k], 6); Assert.Equal(d.Z, j[6 + k], 6);
            }
            var om = A * A / D3.Dot(o, o);
            for (var a = 0; a < 3; a++) for (var b = 0; b < 3; b++)
                Assert.Equal(a == b ? om * om : 0, j[a] * j[b] + j[3 + a] * j[3 + b] + j[6 + a] * j[6 + b], 10);
            var det = j[0] * (j[4] * j[8] - j[5] * j[7]) - j[1] * (j[3] * j[8] - j[5] * j[6]) + j[2] * (j[3] * j[7] - j[4] * j[6]);
            Assert.Equal(om * om * om, det, 10);
        }
    }

    [Fact]
    public void TheJoinSphere_GoesToTheOtherOne_PointToOppositePoint()
    {
        var at = Make(); var a = at.Mouths[0]; var b = at.Mouths[1];
        var n = new D3(.6, 0, .8);
        var y = at.Map(0, a.C + a.World(n) * A);
        Assert.True((y - (b.C + b.World(n * -1.0) * A)).Length < 1e-12);
    }

    [Fact]
    public void ExactEllis_ObeysTheFillRules()
    {
        var at = Make();
        static double Psi(double rho) => Math.Sqrt(1 + A * A / (rho * rho));
        static double Phi(double rho) => (Math.Atan((rho - A * A / rho) / B) - Math.PI / 2) / Math.Sqrt(4 * Math.PI);
        foreach (var o in Offsets)
        {
            var x = at.Mouths[0].C + o; var rho = o.Length; var rho2 = (at.Map(0, x) - at.Mouths[1].C).Length;
            Assert.Equal(A * A / rho, rho2, 12);
            Assert.Equal(Psi(rho), A / rho * Psi(rho2), 12);
            // the field about mouth B is the same profile with the other sign: φ_B(ρ) = −φ(ρ) − P/…; going through gains P
            Assert.Equal(Phi(rho), -Phi(rho2) - Atlas.Period, 12);
        }
    }

    [Fact]
    public void Check_RefusesMouthsThatAreTooClose()
    {
        Assert.Throws<InvalidOperationException>(() => Make(2.2 * A));
        Assert.NotNull(Make(6 * A));
        Assert.Contains("too close", Atlas.Check(Make(12).Mouths.Select(m => m with { C = m.C * .15 }).ToList()));
    }

    [Fact]
    public void Resolve_MovesAPointInsideABall_ToTheOtherMouth()
    {
        var at = Make();
        var x = at.Mouths[0].C + new D3(.3, 0, 0);
        var (y, c) = at.Resolve(x);
        Assert.Equal(1, c);
        Assert.Equal(A * A / .3, (y - at.Mouths[1].C).Length, 12);
        Assert.Equal(0, at.Resolve(at.Mouths[0].C + new D3(.9, 0, 0)).Crossings);
    }
}
