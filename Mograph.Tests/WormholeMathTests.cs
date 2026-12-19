using System.Numerics;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

public class WormholeMathTests
{
    static readonly IReadOnlyList<GravityBody> NoBodies = [];

    internal static MouthState Mouth(D3 c, double spin = 0, double mass = 0) =>
        new(c, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), spin, mass, default);

    internal static WormholeState Worm(double b = 1, double l = 0, double spinA = 0, double spinB = 0, double sep = 100) =>
        new("w", b, l, Mouth(default, spinA), Mouth(new D3(sep, 0, 0), spinB), 0);

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 0.5)]
    [InlineData(2, 7)]
    public void Chart_IsContinuousAtSurface(double b, double l)
    {
        var w = Worm(b, l);
        const double e = 1e-7;
        var o = Wormholes.Chart(w, w.Rho0 + e); var i = Wormholes.Chart(w, Math.Max(w.Rho0 - e, w.RhoIn));
        Assert.Equal(2, o.A, 5); Assert.Equal(2, o.S, 5); Assert.Equal(b, o.r, 5);
        Assert.Equal(o.A, i.A, 4); Assert.Equal(o.S, i.S, 4);
        // S′ is the same from both sides: −4/b
        var h = 1e-5 / (1 + w.K);
        var so = (Wormholes.Chart(w, w.Rho0 + 2 * h).S - Wormholes.Chart(w, w.Rho0 + h).S) / h;
        Assert.Equal(-4 / b, so, 2);
        var si = (Wormholes.Chart(w, w.Rho0 - h).S - Wormholes.Chart(w, w.Rho0 - 2 * h).S) / h;
        Assert.Equal(-4 / b, si, 2);
        // the shell's proper depth is half the throat
        Assert.Equal(l / 2, 2 * w.Shell + 2 * w.Shell * w.Shell / b + w.K * Math.Pow(w.Shell, 3) / 3, 9);
        // and the radial scale's slope is continuous too: −4/b
        var ao = (Wormholes.Chart(w, w.Rho0 + 2 * h).A - Wormholes.Chart(w, w.Rho0 + h).A) / h;
        var ai = (Wormholes.Chart(w, w.Rho0 - h).A - Wormholes.Chart(w, w.Rho0 - 2 * h).A) / h;
        Assert.Equal(-4 / b, ao, 2); Assert.Equal(-4 / b, ai, 2);
        Assert.True(w.RhoIn >= b / 4 - 1e-12);
    }

    static double EllisSweep(double b, double h)
    {
        // Δφ = 2 ∫ h dl / (r √(r² − h²)), l = l₀ cosh u  →  2 ∫₀^∞ h du / √(l₀² cosh² u + b²)
        var l0 = Math.Sqrt(h * h - b * b); const int n = 40000; const double umax = 40; double s = 0;
        double F(double u) => h / Math.Sqrt(l0 * l0 * Math.Cosh(u) * Math.Cosh(u) + b * b);
        var du = umax / n;
        for (var k = 0; k < n; k++) s += du / 6 * (F(k * du) + 4 * F((k + .5) * du) + F((k + 1) * du));
        return 2 * s;
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(3)]
    [InlineData(10)]
    public void Deflection_MatchesQuadrature(double h)
    {
        var w = Worm(1, 0, sep: 1e6);
        WormholeState[] ws = [w];
        var x = new D3(-3000, h, 0); var d = new D3(1, 0, 0);
        var p = Wormholes.NullMomentum(ws, NoBodies, x, d);
        var r = Wormholes.Trace(ws, NoBodies, x, p, 200000, 3000);
        Assert.Equal(0, r.Crossings);
        var bend = Math.Acos(Math.Clamp(D3.Dot(r.P.Normalized, d), -1, 1));
        var expected = EllisSweep(1, h) - Math.PI;
        Assert.InRange(bend, expected * .98 - 3e-4, expected * 1.02 + 3e-4);
        // the closed form: Δφ = 2K(b/h), K by the arithmetic–geometric mean
        double a = 1, g = Math.Sqrt(1 - 1 / (h * h)); for (var i = 0; i < 30; i++) (a, g) = ((a + g) / 2, Math.Sqrt(a * g));
        Assert.Equal(Math.PI / a, EllisSweep(1, h), 5);
    }

    [Fact]
    public void Ray_ThroughThroat_ComesOutAndReverses()
    {
        var w = Worm(1, 0); WormholeState[] ws = [w];
        var x0 = new D3(-40, .5, .1); var d = new D3(1, 0, 0);
        var p0 = Wormholes.NullMomentum(ws, NoBodies, x0, d);
        var r = Wormholes.Trace(ws, NoBodies, x0, p0, 200000, 60, w.Bm.C);
        Assert.Equal(1, r.Crossings);
        Assert.True((r.X - w.Bm.C).Length > 59);
        // send it back
        var back = Wormholes.Trace(ws, NoBodies, r.X, r.P * -1.0, 200000, 40.0125, w.A.C);
        Assert.Equal(1, back.Crossings);
        Assert.True((back.X - x0).Length < 5e-2, $"returned to {back.X}");
    }

    [Fact]
    public void Hamiltonian_StaysZero_AndLzConserved_WithSpin()
    {
        var w = Worm(1, 1.5, .6, .6); WormholeState[] ws = [w];
        var x0 = new D3(-30, .45, .2); var d = new D3(1, .01, 0).Normalized;
        var p0 = Wormholes.NullMomentum(ws, NoBodies, x0, d);
        var path = new List<(D3 X, D3 P, int Crossings)>();
        var r = Wormholes.Trace(ws, NoBodies, x0, p0, 400000, 30, w.Bm.C, path);
        Assert.Equal(1, r.Crossings);
        double lzA = double.NaN, lzB = double.NaN;
        foreach (var (x, p, c) in path)
        {
            Assert.True(Math.Abs(Wormholes.H(ws, NoBodies, x, p)) < 2e-4, $"H = {Wormholes.H(ws, NoBodies, x, p)} at {x}");
            var m = c == 0 ? w.A : w.Bm; var lz = D3.Dot(D3.Cross(x - m.C, p), m.Ez);
            if (c == 0) { if (double.IsNaN(lzA)) lzA = lz; Assert.Equal(lzA, lz, 2); }
            else { if (double.IsNaN(lzB)) lzB = lz; Assert.Equal(lzB, lz, 2); }
        }
        Assert.Equal(lzA, lzB, 2);
    }

    [Fact]
    public void Cylinder_TransitMatchesClosedForm()
    {
        var w = Worm(1, 4); WormholeState[] ws = [w];
        var x0 = new D3(-30, .5, 0); var d = new D3(1, 0, 0);
        var p0 = Wormholes.NullMomentum(ws, NoBodies, x0, d);
        var path = new List<(D3 X, D3 P, int Crossings)>();
        var r = Wormholes.Trace(ws, NoBodies, x0, p0, 400000, 30, w.Bm.C, path);
        Assert.Equal(1, r.Crossings);
        var lam = D3.Cross(x0 - w.A.C, p0).Length;
        var expected = lam * w.L / (w.B * w.B * Math.Sqrt(1 - lam * lam / (w.B * w.B)));
        // direction from the mouth's centre where the ray enters A's shell, and where it leaves B's (in A's labelling: −n)
        var enter = path.First(s => s.Crossings == 0 && (s.X - w.A.C).Length < w.Rho0).X.Normalized;
        var last = path.Last(s => s.Crossings == 1 && (s.X - w.Bm.C).Length < w.Rho0);
        var leave = (last.X - w.Bm.C).Normalized * -1.0;
        var angle = Math.Acos(Math.Clamp(D3.Dot(enter, leave), -1, 1));
        Assert.Equal(expected, angle, 1);
        Assert.InRange(angle, expected - .03, expected + .03);
    }

    [Fact]
    public void MouthMass_HorizonThreshold()
    {
        var w = Worm(2) with { A = Mouth(default, mass: .5) };
        Assert.Equal(Math.PI * .5 / 2, Wormholes.MassF(w, 0, w.Rho0), 9);
        Assert.Equal(2 * .5 / 1000, Wormholes.MassF(w, 0, 1000), 5);
    }

    [Fact]
    public void Dipole_FactorAtZeroLength()
    {
        var (near, far) = Wormholes.DipoleFactors(1, 0);
        Assert.Equal(1 / (3 * Math.PI), far, 12); Assert.Equal(1 / (3 * Math.PI), near, 12);
        var (n2, f2) = Wormholes.DipoleFactors(1, 3);
        Assert.True(f2 < far * .05 && n2 > 0);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 3)]
    public void MouthMass_PotentialSolvesTheMonopoleEquation(double b, double l)
    {
        // outside a mouth space is ds² + r(s)² dΩ²: a potential with no source there has the same flux r² dU/ds through
        // every sphere, and that flux is the mass (U = f/2, U → m/s far away)
        var w = Worm(b, l) with { A = Mouth(default, mass: .3) };
        foreach (var rho in new[] { w.Rho0 * 1.001, w.Rho0 * 1.5, b * 3, b * 40 })
        {
            var h = 1e-5 * rho;
            double U(double r) => Wormholes.MassF(w, 0, r) / 2;
            var (c0, c1) = (Wormholes.Chart(w, rho - h), Wormholes.Chart(w, rho + h));
            var flux = Wormholes.Chart(w, rho).r * Wormholes.Chart(w, rho).r * (U(rho + h) - U(rho - h)) / (c1.s - c0.s);
            Assert.Equal(-.3, flux, 5);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    [InlineData(2)]
    public void Dipole_FactorsMatchARelaxedThroat(double l)
    {
        // The l = 1 part of a potential on the whole wormhole (proper length x along it, sphere radius r(x): b on the
        // cylinder, √(s² + b²) at distance s outside either mouth): R″ + (2r′/r) R′ − 2R/r² = 0, solved on a grid with
        // a uniform field g far out on one side (R → g x + D/x²) and nothing coming in on the other (R → D′/x²). At a
        // mouth's surface the response part is c·b, and its dipole moment is c·b³/3.
        const double b = 1, g = 1, L = 100, h = .005;
        var n = (int)Math.Round(2 * L / h) + 1;
        double X(int i) => -L + i * h;
        double S(double x) => Math.Max(Math.Abs(x) - l / 2, 0);
        double R2(double x) => S(x) * S(x) + b * b;
        double P(double x) => 2 * Math.Sign(x) * S(x) / R2(x);          // 2 r′/r
        double[] lo = new double[n], di = new double[n], up = new double[n], rhs = new double[n];
        for (var i = 0; i < n; i++)
        {
            var x = X(i);
            lo[i] = 1 / (h * h) - P(x) / (2 * h); up[i] = 1 / (h * h) + P(x) / (2 * h); di[i] = -2 / (h * h) - 2 / R2(x);
        }
        // far end: R′ = 2R/s (decaying); near end: R′ + 2R/s = 3g; the point beyond each end is eliminated with these
        di[0] += lo[0] * (-2 * h * 2 / S(X(0))); up[0] += lo[0]; lo[0] = 0;
        di[n - 1] += up[n - 1] * (-2 * h * 2 / S(X(n - 1))); lo[n - 1] += up[n - 1]; rhs[n - 1] = -up[n - 1] * 2 * h * 3 * g; up[n - 1] = 0;
        for (var i = 1; i < n; i++) { var m = lo[i] / di[i - 1]; di[i] -= m * up[i - 1]; rhs[i] -= m * rhs[i - 1]; }
        var R = new double[n]; R[n - 1] = rhs[n - 1] / di[n - 1];
        for (var i = n - 2; i >= 0; i--) R[i] = (rhs[i] - up[i] * R[i + 1]) / di[i];
        double At(double x) => R[(int)Math.Round((x + L) / h)];
        var (near, far) = Wormholes.DipoleFactors(b, l);
        // the near side's response is what is left of R at the surface once the uniform field's own value there is
        // taken off: R = g s + c (s atan(s/b) + b − πs/2), so c b = R(surface)
        Assert.InRange(At(-l / 2) / (3 * b * g) / far, .97, 1.03);
        Assert.InRange(At(l / 2) / (3 * b * g) / near, .97, 1.03);
    }

    [Fact]
    public void ClockRate_PotentialAndSpeed()
    {
        var w = Worm() with { A = Mouth(default) with { V = new D3(.6, 0, 0) } };
        Assert.Equal(.8, Wormholes.ClockRate(w, 0, NoBodies), 9);
        var body = new GravityBody("m", new Vector3(0, 10, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1, 0, 5);
        Assert.Equal(Math.Sqrt(1 - .2), Wormholes.ClockRate(Worm(), 0, [body]), 5);
    }

    [Fact]
    public void NoWormholes_NormMatchesGravityNorm()
    {
        var body = new GravityBody("m", new Vector3(1, 2, 3), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1, .4, .5);
        var x = new D3(6, -3, 2); var v = new D3(.1, .2, -.05);
        var expected = Gravity.Norm([body], x.ToVector3(), 1, v.ToVector3());
        Assert.Equal(expected, Wormholes.Norm([], [body], x, 1, v), 4);
    }

    [Fact]
    public void Cross_MovingMouth_DopplerShiftsLight()
    {
        var w = Worm() with { Bm = Mouth(new D3(100, 0, 0)) with { V = new D3(.5, 0, 0) } }; WormholeState[] ws = [w];
        var x = new D3(-w.RhoIn, 0, 0); var p = Wormholes.NullMomentum(ws, NoBodies, x, new D3(1, 0, 0));
        var e = Wormholes.Cross(ws, NoBodies, w, 0, ref x, ref p);
        Assert.Equal(100 + w.RhoIn, x.X, 9);                       // in at A's −x face, out of B's +x face
        Assert.True(p.X > 0);
        Assert.Equal(1.5 / Math.Sqrt(.75), e, 2);                  // γ(1 + v) for light sent ahead of a mouth moving at v
        Assert.True(Math.Abs(Wormholes.H(ws, NoBodies, x, p)) < 1e-9);
    }

    [Fact]
    public void MotionFrame_IntoAndBackOut_LeavesThePhotonAsItWas()
    {
        var w = Worm(b: .01) with { A = Mouth(default) with { V = new D3(.3, .1, 0) } }; WormholeState[] ws = [w];
        var x0 = new D3(.02, .01, -.01); var p0 = Wormholes.NullMomentum(ws, NoBodies, x0, new D3(.3, -.8, .5)); var T0 = -3.0;
        D3 x = x0, p = p0; var T = T0;
        Wormholes.MotionFrame(ws, NoBodies, w.A, -1, true, ref x, ref p, ref T);
        Assert.True((x - x0).Length > 1e-4);                                   // it did change frames
        Wormholes.MotionFrame(ws, NoBodies, w.A, -1, false, ref x, ref p, ref T);
        Assert.True((x - x0).Length < 1e-9); Assert.True((p - p0).Length < 1e-9); Assert.Equal(T0, T, 9);
    }

    [Fact]
    public void MotionFrame_AberratesLight_AsSpecialRelativitySays()
    {
        // far from a tiny throat (flat space): a photon going +y, seen from a mouth moving at 0.6 c along +x
        // (γ = 1.25), goes along (−0.6, 0.8, 0); the event (T = 0, x = 50 x̂) is at T′ = γ(0 − 0.6·50), x′ = γ·50 x̂
        var w = Worm(b: 1e-3) with { A = Mouth(default) with { V = new D3(.6, 0, 0) } }; WormholeState[] ws = [w];
        var x = new D3(50, 0, 0); var p = Wormholes.NullMomentum(ws, NoBodies, x, new D3(0, 1, 0)); var T = 0.0;
        Wormholes.MotionFrame(ws, NoBodies, w.A, 0, true, ref x, ref p, ref T);
        var n = p.Normalized;
        Assert.Equal(-.6, n.X, 6); Assert.Equal(.8, n.Y, 6); Assert.Equal(0, n.Z, 6);
        Assert.Equal(-37.5, T, 6); Assert.Equal(62.5, x.X, 6);
    }

    [Fact]
    public void TurnProfile_IsTheSlowlyRotatingThroats_HalfAtTheThroat()
    {
        // (ψ⁶ρ⁴P′)′ = 0 on the Ellis slice (ψ² = 1 + a²/ρ², a = b/2): P′ = −(16a³/π) ρ²/(ρ² + a²)³, ½ at the throat
        const double a = .7;
        Assert.Equal(.5, Wormholes.TurnProfile(a, a), 12);
        foreach (var r in new[] { 1.4 * a, 3 * a, 10 * a })
        {
            Assert.Equal(1, Wormholes.TurnProfile(r, a) + Wormholes.TurnProfile(a * a / r, a), 12);
            var h = 1e-5 * r; var d = (Wormholes.TurnProfile(r + h, a) - Wormholes.TurnProfile(r - h, a)) / (2 * h);
            Assert.Equal(-(16 * a * a * a / Math.PI) * r * r / Math.Pow(r * r + a * a, 3), d, 6);
        }
    }

    [Fact]
    public void Cross_TurningMouths_CarryLightByTheTurningMap()
    {
        // both mouths turning alike: the map stands still, and light crosses as if neither turned
        static MouthState Turning(MouthState m, double w) => m with { Turn = new D3(0, 0, w) };
        var still = Worm(); WormholeState[] s0 = [still];
        var alike = still with { A = Turning(still.A, .05), Bm = Turning(still.Bm, .05) }; WormholeState[] s1 = [alike];
        var x = new D3(0, -still.RhoIn, 0); var p = Wormholes.NullMomentum(s0, NoBodies, x, new D3(1, 0, 0));
        D3 xa = x, pa = p, xb = x, pb = p;
        var e0 = Wormholes.Cross(s0, NoBodies, still, 0, ref xa, ref pa);
        var e1 = Wormholes.Cross(s1, NoBodies, alike, 0, ref xb, ref pb, t: .3);
        Assert.Equal(e0, e1, 9); Assert.True((xa - xb).Length < 1e-9); Assert.True((pa - pb).Length < 1e-9);
        // A alone turning at ω about z: the image of a point at rest at A's d = (0, −ρ_in, 0) moves at ω × d on B's
        // side, ω b in proper speed (mid-throat's areal radius is b); light along +x there leaves B along −x, so its
        // energy changes by 1 + u·n = 1 − ω b (first order)
        var one = still with { A = Turning(still.A, .05) }; WormholeState[] s2 = [one];
        D3 xc = x, pc = Wormholes.NullMomentum(s2, NoBodies, x, new D3(1, 0, 0));     // (null under the turning metric: it drags)
        var e2 = Wormholes.Cross(s2, NoBodies, one, 0, ref xc, ref pc);
        Assert.Equal(1 - .05 * still.B, e2, 2);                    // (to (ωb)²/2: 1.2e-3)
        Assert.True(Math.Abs(Wormholes.H(s2, NoBodies, xc, pc)) < 1e-9);
    }

    [Fact]
    public void Cross_MassNearOneMouth_ShiftsLight()
    {
        var w = Worm(); WormholeState[] ws = [w];
        GravityBody[] bodies = [new("m", new Vector3(0, 10, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1, 0, 5)];
        var x = new D3(-w.RhoIn, 0, 0); var p = Wormholes.NullMomentum(ws, bodies, x, new D3(1, 0, 0));
        var e = Wormholes.Cross(ws, bodies, w, 0, ref x, ref p);
        // what an observer at A measures is what one at B measures; A sits at f ≈ 0.2, B at f ≈ 0.02
        Assert.InRange(e, 1.09, 1.13);
        Assert.True(Math.Abs(Wormholes.H(ws, bodies, x, p)) < 1e-9);
    }

    [Fact]
    public void Trace_Converges_ThroughMassiveSpinningMouths()
    {
        // mouths with mass (the force jumps on their surfaces), spin and a throat with length: the same ray traced with
        // steps a quarter the size comes out in the same direction, and stays a light ray all the way
        var w = new WormholeState("w", 1.5, 2, Mouth(new D3(0, 0, 0), .6, .2), new MouthState(new D3(24, 0, 2), new D3(.9, .43589, 0).Normalized, new D3(.43589, -.9, 0).Normalized, new D3(0, 0, -1), -.3, -.1, default), 0);
        WormholeState[] ws = [w];
        var X = new D3(-3.5, .3, .4);
        var (c, e) = Wormholes.EscapeSphere(ws, NoBodies, X);
        foreach (var (sx, sy) in new[] { (0.05, -0.1), (0.2, 0.05), (-0.15, -0.2) })
        {
            var p = Wormholes.CameraRay(ws, NoBodies, X, new D3(1, 0, 0), new D3(0, 0, 1), new D3(0, -1, 0), sx, sy);
            D3 Dir(double scale, out double hMax)
            {
                var path = new List<(D3 X, D3 P, int Crossings)>();
                var r = Wormholes.Trace(ws, NoBodies, X, p, 400000, e, c, path, backward: true, stepScale: scale);
                Assert.True(r.Escaped); Assert.Equal(1, r.Crossings);
                hMax = 0; var ball = Wormholes.BallAt(ws, X);
                foreach (var q in path.Where((_, i) => i % 7 == 0)) hMax = Math.Max(hMax, Math.Abs(Wormholes.H(ws, NoBodies, q.X, q.P)));
                return (r.X - path[^1].X).Normalized;
            }
            var d1 = Dir(1, out var h1); var d2 = Dir(.25, out _);
            Assert.True(Math.Acos(Math.Clamp(D3.Dot(d1, d2), -1, 1)) * 180 / Math.PI < 1e-2, $"({sx}, {sy}): {Math.Acos(Math.Clamp(D3.Dot(d1, d2), -1, 1)) * 180 / Math.PI}°");
            Assert.True(h1 < 1e-4, $"H = {h1}");
        }
    }

    [Fact]
    public void LongThroat_SpaceStaysPositive()
    {
        // deep in a long throat 1/A² is smaller than the other mouth's far tail: the two must not be added
        var w = Worm(1, 12, 0, 0, 12); WormholeState[] ws = [w];
        var x = new D3(-(w.RhoIn + .01), 0, 0);
        var g = Wormholes.InverseMetric(ws, NoBodies, x);
        Assert.True(g[1, 1] > 0 && g[2, 2] > 0 && g[3, 3] > 0);
        var p = Wormholes.NullMomentum(ws, NoBodies, new D3(-3, .2, .1), new D3(1, 0, 0));
        var r = Wormholes.Trace(ws, NoBodies, new D3(-3, .2, .1), p, 400000, 80, new D3(6, 0, 0));
        Assert.True(r.Escaped); Assert.Equal(1, r.Crossings);
    }

    [Fact]
    public void InsideBall_FindsTheMouth()
    {
        var w = Worm(1, 2); WormholeState[] ws = [w];
        Assert.Equal(-1, Wormholes.InsideBall(ws, new D3(3, 0, 0), out _));
        Assert.Equal(0, Wormholes.InsideBall(ws, new D3(100.3, 0, 0), out var side)); Assert.Equal(1, side);
    }
}
