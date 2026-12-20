using System.Numerics;

namespace Mograph.Controls.Preview;

// Wormholes are part of the engine's metric, next to the massive bodies. A wormhole is two mouths joined by a throat:
//
//     ds² = −dt² + dl² + r(l)² [dθ² + sin²θ (dφ − ω(l) dt)²]
//
// with l the proper distance along the throat, r = b on the cylinder |l| ≤ ℓ/2 and r = √(b² + s²), s = |l| − ℓ/2, outside
// it (the Ellis wormhole), and ω = 2J/r³ the dragging of frames by the spinning throat (Teo's rotating wormhole). It has
// no horizon. The matter it needs is whatever Einstein's equations ask of this metric: negative energy density at the
// throat. That matter is not simulated here, so the throat never collapses.
//
// Each mouth owns a ball in the world's Cartesian chart, centred on the mouth, with coordinate radius ρ about it:
//   ρ ≥ b/2          the exterior in its isotropic radius, s = ρ − b²/(4ρ): space is conformally flat, A = S = 1 + b²/(4ρ²)
//   ρ_in ≤ ρ < b/2   that mouth's half of the cylinder: areal radius b (S = b/ρ), radial scale A = 2 + 4u/b + k u²,
//                    u = b/2 − ρ (A and S and their slopes are continuous at the mouth's surface)
//   ρ < ρ_in         nothing: the two inner spheres, one per mouth, are the same sphere (mid-throat)
// where A is proper length per unit ρ along the radius and S across it: γ_ij = A² n_i n_j + S² (δ_ij − n_i n_j). So the
// throat is ordinary charted space: rays, bodies and the camera move in it by the same equations as outside, and the one
// special event is the identification at mid-throat (Cross).
//
// Everything is composed on the inverse metric, as the bodies already are:
//   g^{TT} = −1 − Σf + 2φ_d,   g^{Ti} = β^i + Σ f k^i,   g^{ij} = (1 + 2φ_d) γ^{ij} − β^i β^j − Σ f k^i k^j
// γ^{ij} = Ω⁻² [δ − (1 − S²/A²) n n]: Ω the product of every mouth's S, the bracket for the mouth whose ball holds the
// point. β: the mouths' frame dragging; f, k: the bodies' Kerr–Schild terms and the mouths' own masses; φ_d: the dipole
// part of the bodies' field that leaks through the throat. A mouth's mass is the gravitational flux through the throat,
// so it is conserved: it changes only when mass passes through (the entry mouth gains it, the exit mouth loses it),
// until a collapse's burst carries it off (DynamicWormhole.Settle). The body that crossed does not feel the flux its
// own crossing left: that is its own field threading the throat (Dynamics.Seen).

/// <summary>One mouth at one moment: centre, axes (z = spin axis), spin χ (the throat equator's speed over c, as seen
/// from this mouth's side), mass, velocity (fraction of c).</summary>
public readonly record struct MouthState(D3 C, D3 Ex, D3 Ey, D3 Ez, double Spin, double Mass, D3 V)
{
    /// <summary>How fast the mouth's axes turn (radians per unit time, about this axis): its frame t later is these axes
    /// turned by Turn·t.</summary>
    public D3 Turn { get; init; }
}

/// <summary>A wormhole at one moment: throat radius B (areal), throat length L, its two mouths, and how much later
/// mouth B's side is than mouth A's (film seconds).</summary>
public sealed record WormholeState(string LayerId, double B, double L, MouthState A, MouthState Bm, double Offset)
{
    /// <summary>The dipole each mouth carries: the other side's field leaking through (see Wormholes.WithDipoles).</summary>
    public D3 DipA { get; init; }
    public D3 DipB { get; init; }
    /// <summary>The collapse's wave burst: pinch-off film time, strength (0: none), wavelength (scene units).</summary>
    public double Pinch { get; init; }
    public double Ripple { get; init; }
    public double RippleLength { get; init; } = 2;
    public MouthState Mouth(int side) => side == 0 ? A : Bm;
    public D3 Dipole(int side) => side == 0 ? DipA : DipB;
    /// <summary>Coordinate radius of a mouth's surface.</summary>
    public double Rho0 => B / 2;
    /// <summary>Coordinate width w of each mouth's half of the cylinder: its proper depth 2w + 2w²/b + k w³/3 is L/2,
    /// with k = 0 while that needs no more than a quarter of b, and w = b/4 beyond.</summary>
    public double Shell => L <= 1.25 * B ? B / 2 * (Math.Sqrt(1 + L / B) - 1) : B / 4;
    /// <summary>Coordinate radius of mid-throat.</summary>
    public double RhoIn => Rho0 - Shell;
    public double K => L <= 1.25 * B ? 0 : 192 * (L / 2 - .625 * B) / (B * B * B);
    public double JSide(int side) => Mouth(side).Spin * B * B / 2;
    public double JThroat => (JSide(0) + JSide(1)) / 2;
}

/// <summary>Matches Worm in Kerr.metal.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
internal struct GpuWorm
{
    public Vector4 CA, CB, ExA, ExB, EyA, EyB, EzA, EzB, VA, VB, DA, DB, K, T;

    /// <summary>T.y: where the burst's shell starts, as the ray's coordinate time relative to the camera's now
    /// ((pinch − now)·c); T.z its strength (0: none); T.w its wavelength.</summary>
    public static GpuWorm From(WormholeState w, double time, double lightSpeed)
    {
        var g = From(w);
        if (w.Ripple > 0 && lightSpeed > 0) g.T = new Vector4(g.T.X, (float)((w.Pinch - time) * lightSpeed), (float)w.Ripple, (float)w.RippleLength);
        return g;
    }

    public static GpuWorm From(WormholeState w)
    {
        static Vector4 V(D3 v, double w) => new(v.ToVector3(), (float)w);
        return new GpuWorm
        {
            CA = V(w.A.C, w.A.Mass), CB = V(w.Bm.C, w.Bm.Mass),
            ExA = V(w.A.Ex, w.JSide(0)), ExB = V(w.Bm.Ex, w.JSide(1)), EyA = V(w.A.Ey, 0), EyB = V(w.Bm.Ey, 0), EzA = V(w.A.Ez, 0), EzB = V(w.Bm.Ez, 0),
            VA = V(w.A.V, 0), VB = V(w.Bm.V, 0), DA = V(w.DipA, 0), DB = V(w.DipB, 0),
            K = new Vector4((float)w.B, (float)w.RhoIn, (float)w.K, (float)w.JThroat), T = new Vector4((float)w.Offset, 0, 0, 0),
        };
    }
}

public readonly record struct TraceResult(D3 X, D3 P, double T, int Crossings, int Steps, bool Escaped);

public static class Wormholes
{
    public const int MaxOnGpu = 4;
    public const int MaxCrossings = 8;

    /// <summary>For the `ball` arguments: the ball a point lies in is found from its position.</summary>
    public const int Auto = -2;

    /// <summary>The chart at coordinate radius ρ from a mouth: radial and transverse scales, proper distance s outside
    /// the mouth (0 inside), and the areal radius. inside: which of the two forms to use (null: by ρ). Each form runs
    /// on smoothly past the mouth's surface, so a step of a path can be taken wholly in one of them.</summary>
    public static (double A, double S, double s, double r) Chart(WormholeState w, double rho, bool? inside = null)
    {
        double b = w.B, r0 = w.Rho0;
        rho = Math.Max(rho, Math.Max(.5 * w.RhoIn, 1e-9 * b));     // the formulas run on smoothly a little past mid-throat
        if (!(inside ?? rho < r0)) { var psi = 1 + b * b / (4 * rho * rho); return (psi, psi, rho - b * b / (4 * rho), rho * psi); }
        var u = r0 - rho;
        return (2 + 4 * u / b + w.K * u * u, b / rho, 0, b);
    }

    /// <summary>The Kerr–Schild strength f = 2U of a mouth's own mass at coordinate radius ρ: U = (m/b) atan(b/s), the
    /// potential of a mass sitting at a throat (m/s far away, πm/2b at and inside the mouth).</summary>
    public static double MassF(WormholeState w, int side, double rho, bool? inside = null)
    {
        var m = w.Mouth(side).Mass; if (m == 0) return 0;
        var ins = inside ?? rho < w.Rho0;
        return 2 * m / w.B * (ins ? Math.PI / 2 : Math.Atan2(w.B, Chart(w, rho, false).s));
    }

    static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }

    /// <summary>The frame-dragging rate ω = 2J/r³ at proper distance s outside a mouth (s = 0: the cylinder).</summary>
    public static double Omega(WormholeState w, int side, double s, double r)
    {
        var jt = w.JThroat; var j = jt + (w.JSide(side) - jt) * Smooth(s / w.B);
        return 2 * j / (r * r * r);
    }

    /// <summary>The ball x lies in, as the `ball` arguments name it: 2 × wormhole + side, or −1.</summary>
    public static int BallAt(IReadOnlyList<WormholeState> ws, D3 x, uint skip = 0)
    {
        for (var i = 0; i < ws.Count; i++)
            for (var sd = 0; sd < 2; sd++)
                if ((skip >> (2 * i + sd) & 1) == 0 && (x - ws[i].Mouth(sd).C).Length < ws[i].Rho0) return 2 * i + sd;
        return -1;
    }

    /// <summary>The wormhole whose ball (mouth `side`) contains x, or −1.</summary>
    public static int InsideBall(IReadOnlyList<WormholeState> ws, D3 x, out int side)
    {
        for (var i = 0; i < ws.Count; i++)
            for (var sd = 0; sd < 2; sd++)
                if ((x - ws[i].Mouth(sd).C).Length < ws[i].Rho0) { side = sd; return i; }
        side = 0; return -1;
    }

    /// <summary>Where the bodies' flat-space fields are read for a point: itself, or, inside a mouth's ball, the point
    /// of that mouth's surface on the same radius (a body's field has no meaning inside the throat).</summary>
    public static D3 BodyPoint(IReadOnlyList<WormholeState> ws, D3 x, int ball = Auto)
    {
        if (ball == Auto) ball = BallAt(ws, x);
        if (ball < 0) return x;
        int i = ball >> 1, side = ball & 1;
        var m = ws[i].Mouth(side); var d = x - m.C; var rho = d.Length;
        return rho > 1e-12 ? m.C + d * (ws[i].Rho0 / rho) : x;
    }

    /// <summary>The inverse metric g^{μν} at x (index 0 is T). ball: the ball x is taken to lie in (see Chart).
    /// skip: mouths left out altogether (bit 2 × wormhole + side), for what a mouth itself falls through.</summary>
    public static double[,] InverseMetric(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, int ball = Auto, uint skip = 0)
    {
        if (ball == Auto) ball = BallAt(ws, x, skip);
        // The mouths' space: every mouth scales lengths by its S (the product Ω of them all), and inside a mouth's ball
        // the radius is stretched further, by A/S: γ^{ij} = Ω⁻² [δ − (1 − S²/A²) n n]. For one mouth this is its chart
        // exactly; a product (not a sum) keeps γ positive deep in a long throat, where 1/A² is smaller than any other
        // mouth's far tail.
        double omega = 1, e = 0, phi = 0; D3 nd = default, beta = default;
        for (var wi = 0; wi < ws.Count; wi++)
            for (var side = 0; side < 2; side++)
            {
                if ((skip >> (2 * wi + side) & 1) != 0) continue;
                var w = ws[wi]; var inside = ball == 2 * wi + side;
                var mo = w.Mouth(side); var d = x - mo.C; var rho = Math.Max(d.Length, 1e-12);
                var n = d * (1 / rho);
                var (A, S, s, r) = Chart(w, rho, inside);
                omega *= S;
                if (inside) { e = 1 - S * S / (A * A); nd = n; }
                beta -= D3.Cross(mo.Ez, d) * Omega(w, side, s, r);
                if (w.A.Turn != default || w.Bm.Turn != default) beta += D3.Cross(TurnRate(w, side), d) * (inside ? .5 : TurnProfile(rho, w.Rho0));
                var dip = w.Dipole(side); if (dip != default) phi += D3.Dot(dip, n) / (r * r);
            }
        var gam = new double[3, 3]; double[] nv = [nd.X, nd.Y, nd.Z];
        for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) gam[i, j] = ((i == j ? 1 : 0) - e * nv[i] * nv[j]) / (omega * omega);
        var g = new double[4, 4]; g[0, 0] = -1 + 2 * phi;
        for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) g[i + 1, j + 1] = (1 + 2 * phi) * gam[i, j];
        // A Kerr–Schild term −f k^μ k^ν, k^μ = (−1, k), for a field whose flat-space null covector is (1, l), |l| = 1:
        // k^i = γ^{ij} l_j / √(γ^{ij} l_i l_j), the same covector made null under the mouths' space. So a body's field
        // keeps its form (g_TT = −(1 − f)) where the mouths stretch the chart.
        void Ks(double f, D3 l)
        {
            double[] lv = [l.X, l.Y, l.Z]; var k = new double[3]; double q = 0;
            for (var i = 0; i < 3; i++) { for (var j = 0; j < 3; j++) k[i] += gam[i, j] * lv[j]; q += k[i] * lv[i]; }
            q = 1 / Math.Sqrt(Math.Max(q, 1e-30));
            double[] kk = [-1, k[0] * q, k[1] * q, k[2] * q];
            for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) g[m, n] -= f * kk[m] * kk[n];
        }
        for (var wi = 0; wi < ws.Count; wi++)
            for (var side = 0; side < 2; side++)
            {
                var w = ws[wi]; var mo = w.Mouth(side); if (mo.Mass == 0 || (skip >> (2 * wi + side) & 1) != 0) continue;
                var d = x - mo.C; var rho = Math.Max(d.Length, 1e-12);
                Ks(MassF(w, side, rho, ball == 2 * wi + side), d * (1 / rho));
            }
        if (bodies.Count > 0)
        {
            var xb = ws.Count > 0 ? BodyPoint(ws, x, ball) : x;
            foreach (var b in bodies)
            {
                if (b.M <= 0) continue;
                var (f, l) = BodyKs(b, xb);
                Ks(f, l);
            }
        }
        double[] be = [beta.X, beta.Y, beta.Z];
        for (var i = 0; i < 3; i++)
        {
            g[0, i + 1] += be[i]; g[i + 1, 0] += be[i];
            for (var j = 0; j < 3; j++) g[i + 1, j + 1] -= be[i] * be[j];
        }
        return g;
    }

    /// <summary>f and the spatial part of l for one body at x (Gravity.Ks, in double precision throughout: the
    /// reference tracer differences the Hamiltonian over a millionth of a unit).</summary>
    public static (double F, D3 L) BodyKs(GravityBody b, D3 x)
    {
        D3 ex = D3.From(b.Ex), ey = D3.From(b.Ey), ez = D3.From(b.Ez); var d = x - D3.From(b.Centre);
        double qx = D3.Dot(d, ex), qy = D3.Dot(d, ey), qz = D3.Dot(d, ez), a = b.A, a2 = a * a;
        var w = qx * qx + qy * qy + qz * qz - a2;
        var r = Math.Sqrt(Math.Max(.5 * w + Math.Sqrt(.25 * w * w + a2 * qz * qz), 0)); if (r < 1e-9) r = 1e-9;
        var den = r * r + a2;
        var f = 2 * b.M * r * r * r / (r * r * r * r + a2 * qz * qz);
        if (!b.IsHole && r < b.R) f *= r * r * r / (b.R * b.R * b.R);
        return (f, ex * ((r * qx + a * qy) / den) + ey * ((r * qy - a * qx) / den) + ez * (qz / r));
    }

    /// <summary>The metric g_{μν} at x.</summary>
    public static double[,] Metric(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x) => Invert(InverseMetric(ws, bodies, x));

    /// <summary>g(v, v) for the 4-vector (vt, v) at x.</summary>
    public static double Norm(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, double vt, D3 v)
    {
        var g = Metric(ws, bodies, x); double[] u = [vt, v.X, v.Y, v.Z]; double s = 0;
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) s += g[m, n] * u[m] * u[n];
        return s;
    }

    internal static double[,] Invert(double[,] a)
    {
        const int n = 4; var m = new double[n, 2 * n];
        for (var i = 0; i < n; i++) { for (var j = 0; j < n; j++) m[i, j] = a[i, j]; m[i, n + i] = 1; }
        for (var c = 0; c < n; c++)
        {
            var piv = c; for (var r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[piv, c])) piv = r;
            if (piv != c) for (var j = 0; j < 2 * n; j++) (m[c, j], m[piv, j]) = (m[piv, j], m[c, j]);
            var d = m[c, c]; if (Math.Abs(d) < 1e-300) d = 1e-300;
            for (var j = 0; j < 2 * n; j++) m[c, j] /= d;
            for (var r = 0; r < n; r++) { if (r == c) continue; var k = m[r, c]; if (k == 0) continue; for (var j = 0; j < 2 * n; j++) m[r, j] -= k * m[c, j]; }
        }
        var o = new double[n, n];
        for (var i = 0; i < n; i++) for (var j = 0; j < n; j++) o[i, j] = m[i, n + j];
        return o;
    }

    /// <summary>The photon Hamiltonian ½ g^{μν} p_μ p_ν with p_T = −1 (zero on a light ray).</summary>
    public static double H(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, D3 p, int ball = Auto)
    {
        var g = InverseMetric(ws, bodies, x, ball); double[] P = [-1, p.X, p.Y, p.Z]; double s = 0;
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) s += g[m, n] * P[m] * P[n];
        return .5 * s;
    }

    /// <summary>Hamilton's equations for a photon: dx/dλ, dp/dλ and dT/dλ. ball: the ball x is taken to lie in.</summary>
    public static (D3 Dx, D3 Dp, double DT) Rhs(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, D3 p, int ball = Auto)
    {
        if (ball == Auto) ball = BallAt(ws, x);
        var g = InverseMetric(ws, bodies, x, ball); double[] P = [-1, p.X, p.Y, p.Z];
        var d = new double[4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) d[m] += g[m, n] * P[n];
        var h = 1e-6;
        foreach (var w in ws) for (var sd = 0; sd < 2; sd++) h = Math.Min(h, 1e-6 * Math.Max((x - w.Mouth(sd).C).Length, w.B * .05));
        double G(int ax) => (H(ws, bodies, x + D3.Axis(ax) * h, p, ball) - H(ws, bodies, x - D3.Axis(ax) * h, p, ball)) / (2 * h);
        return (new D3(d[1], d[2], d[3]), new D3(-G(0), -G(1), -G(2)), d[0]);
    }

    /// <summary>The covariant momentum (p_T = −1) of a photon that travels along `dir` at x.</summary>
    public static D3 NullMomentum(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, D3 dir)
    {
        var g = Metric(ws, bodies, x); double[] d = [0, dir.X, dir.Y, dir.Z];
        double a = g[0, 0], b = 0, c = 0;
        for (var i = 1; i < 4; i++) { b += g[0, i] * d[i]; for (var j = 1; j < 4; j++) c += g[i, j] * d[i] * d[j]; }
        d[0] = (-b - Math.Sqrt(Math.Max(b * b - a * c, 0))) / a;
        var P = new double[4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) P[m] += g[m, n] * d[n];
        var k = -1 / P[0];
        return new D3(P[1] * k, P[2] * k, P[3] * k);
    }

    // ── mid-throat ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A direction at a point of mouth `side`'s inner sphere, carried to the other mouth: the two spheres are
    /// joined point to opposite point (n ↔ −n in the mouths' frames), so a vector turns half a turn about the radius.
    /// Inward becomes outward, nothing is mirrored, and a spin about each mouth's own z axis is one rotation.</summary>
    public static D3 CrossVector(WormholeState w, int side, D3 xAtInner, D3 v)
    {
        var from = w.Mouth(side); var to = w.Mouth(1 - side);
        var d = xAtInner - from.C; var n = Local(from, d).Normalized; var vl = Local(from, v);
        return World(to, n * (2 * D3.Dot(vl, n)) - vl);
    }

    /// <summary>The point of the other mouth's inner sphere that a point of this one is.</summary>
    public static D3 CrossPoint(WormholeState w, int side, D3 xAtInner)
    {
        var from = w.Mouth(side); var to = w.Mouth(1 - side);
        return to.C + World(to, Local(from, xAtInner - from.C) * -1.0);
    }

    /// <summary>Whether the straight line from x0 to x1 goes into a mouth's mid-throat sphere from outside it: which
    /// (the first it meets), and where.</summary>
    public static bool Enters(IReadOnlyList<WormholeState> ws, D3 x0, D3 x1, out int wormhole, out int side, out D3 at)
    {
        wormhole = -1; side = 0; at = default; var best = double.MaxValue; var d = x1 - x0; var a = D3.Dot(d, d);
        if (!(a > 0)) return false;
        for (var i = 0; i < ws.Count; i++)
            for (var sd = 0; sd < 2; sd++)
            {
                var o = x0 - ws[i].Mouth(sd).C; var rin = ws[i].RhoIn;
                var c = D3.Dot(o, o) - rin * rin; if (c < 0) continue;          // already inside: nothing to go into
                var b = D3.Dot(o, d); var disc = b * b - a * c; if (b >= 0 || disc < 0) continue;
                var u = (-b - Math.Sqrt(disc)) / a;
                if (u <= 1 && u < best) { best = u; wormhole = i; side = sd; at = x0 + d * u; }
            }
        return wormhole >= 0;
    }

    /// <summary>The rotation that carries directions through mid-throat at that point (see CrossVector).</summary>
    public static Matrix4x4 CrossRotation(WormholeState w, int side, D3 xAtInner)
    {
        D3 c0 = CrossVector(w, side, xAtInner, D3.Axis(0)), c1 = CrossVector(w, side, xAtInner, D3.Axis(1)), c2 = CrossVector(w, side, xAtInner, D3.Axis(2));
        return new Matrix4x4((float)c0.X, (float)c0.Y, (float)c0.Z, 0, (float)c1.X, (float)c1.Y, (float)c1.Z, 0, (float)c2.X, (float)c2.Y, (float)c2.Z, 0, 0, 0, 0, 1);
    }

    static int IndexOf(IReadOnlyList<WormholeState> ws, WormholeState w) { for (var i = 0; i < ws.Count; i++) if (ReferenceEquals(ws[i], w)) return i; return 0; }
    static D3 Local(MouthState m, D3 v) => new(D3.Dot(v, m.Ex), D3.Dot(v, m.Ey), D3.Dot(v, m.Ez));
    static D3 World(MouthState m, D3 v) => m.Ex * v.X + m.Ey * v.Y + m.Ez * v.Z;

    /// <summary>The frame of the observer riding a mouth at x: its 4-velocity and three unit legs made from the given
    /// directions, in order, all orthonormal under the metric g at x.</summary>
    static double[][] Tetrad(double[,] g, double[,] gi, D3 v, D3[] axes, D3 drift = default)
    {
        double Dot(double[] a, double[] b) { double s = 0; for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) s += g[m, n] * a[m] * b[n]; return s; }
        double[][] Frame(double[] u, D3[] ax)
        {
            var e = new double[4][]; e[0] = u;
            for (var i = 0; i < 3; i++)
            {
                double[] a = [0, ax[i].X, ax[i].Y, ax[i].Z];
                var q = Dot(a, u); for (var m = 0; m < 4; m++) a[m] += q * u[m];
                for (var j = 1; j <= i; j++) { q = Dot(a, e[j]); for (var m = 0; m < 4; m++) a[m] -= q * e[j][m]; }
                var k = 1 / Math.Sqrt(Math.Max(Dot(a, a), 1e-30)); for (var m = 0; m < 4; m++) a[m] *= k;
                e[i + 1] = a;
            }
            return e;
        }
        // at rest here: ∂_T where that is timelike, else the fall along the normals of the T = const slices
        double[] u0 = [1, 0, 0, 0]; var nn = Dot(u0, u0);
        if (nn > -1e-9) { u0 = [-gi[0, 0], -gi[1, 0], -gi[2, 0], -gi[3, 0]]; nn = Dot(u0, u0); }
        var k0 = 1 / Math.Sqrt(Math.Max(-nn, 1e-30)); for (var m = 0; m < 4; m++) u0[m] *= k0;
        if (drift != default)
        {
            // the observer that moves at the coordinate velocity `drift` (dx/dT): u ∝ (1, drift)
            double[] ud = [1, drift.X, drift.Y, drift.Z]; var nd = Dot(ud, ud);
            if (nd < -1e-9) { var kd = 1 / Math.Sqrt(-nd); for (var m = 0; m < 4; m++) ud[m] *= kd; u0 = ud; }
        }
        var v2 = D3.Dot(v, v);
        if (v2 > 1e-18)
        {
            // the mouth moves at v (a fraction of c) past that observer: u = γ(u₀ + v·ê), ê the observer's own axes
            v2 = Math.Min(v2, .999999); var gam = 1 / Math.Sqrt(1 - v2);
            var rest = Frame(u0, [D3.Axis(0), D3.Axis(1), D3.Axis(2)]);
            var u = new double[4];
            for (var m = 0; m < 4; m++) u[m] = gam * (u0[m] + v.X * rest[1][m] + v.Y * rest[2][m] + v.Z * rest[3][m]);
            u0 = u;
        }
        return Frame(u0, axes);
    }

    /// <summary>
    /// Carry a 4-vector at mouth `side`'s inner sphere through mid-throat. The throat joins what the observers riding the
    /// two mouths measure: the vector's components in the first mouth's frame (time, radius, two directions across) are
    /// its components in the second's, the legs carried by CrossVector. So energies measured on the spot are continuous,
    /// and anything that makes the two mouths' clocks differ (a mouth's speed, a mass near one of them) shows up as a
    /// change of the vector's T component: the Doppler and gravitational shift of whatever passes through.
    /// </summary>
    public static (D3 X, double[] K) CrossFourVector(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, WormholeState w, int side, D3 x, double[] k, double t = 0)
    {
        // turning mouths: the identification as it is at t after the state; the observer at rest here is carried to one
        // that moves with the image of its place (the identification's own motion)
        var wi = IndexOf(ws, w); var w0 = w; w = TurnedBy(w0, t);
        D3 drift = default;
        if (!ReferenceEquals(w, w0)) { const double dt = 1e-4; drift = (CrossPoint(TurnedBy(w0, t + dt), side, x) - CrossPoint(TurnedBy(w0, t - dt), side, x)) * (1 / (2 * dt)); }
        var from = w.Mouth(side); var to = w.Mouth(1 - side);
        var n = (x - from.C).Normalized;
        var t1 = D3.Cross(n, Math.Abs(n.Z) < .9 ? new D3(0, 0, 1) : new D3(1, 0, 0)).Normalized; var t2 = D3.Cross(n, t1);
        D3[] axes = [n, t1, t2];
        var gi = InverseMetric(ws, bodies, x, w.Shell > 0 ? 2 * wi + side : -1); var g = Invert(gi);
        var e = Tetrad(g, gi, from.V, axes);
        var c = new double[4];
        for (var a = 0; a < 4; a++)
        {
            double sum = 0; for (var m = 0; m < 4; m++) for (var q = 0; q < 4; q++) sum += g[m, q] * k[m] * e[a][q];
            c[a] = a == 0 ? -sum : sum;
        }
        var y = CrossPoint(w, side, x);
        var gi2 = InverseMetric(ws, bodies, y, w.Shell > 0 ? 2 * wi + (1 - side) : -1); var g2 = Invert(gi2);
        var e2 = Tetrad(g2, gi2, to.V, [CrossVector(w, side, x, n), CrossVector(w, side, x, t1), CrossVector(w, side, x, t2)], drift);
        var o = new double[4];
        for (var a = 0; a < 4; a++) for (var m = 0; m < 4; m++) o[m] += c[a] * e2[a][m];
        return (y, o);
    }

    /// <summary>Carry a photon at mouth `side`'s inner sphere through mid-throat: its position and covariant momentum on
    /// the other mouth's inner sphere, rescaled to p_T = −1. Returns the factor its energy at infinity changed by.</summary>
    public static double Cross(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, WormholeState w, int side, ref D3 x, ref D3 p, double t = 0)
    {
        var wi = IndexOf(ws, w); int b0 = w.Shell > 0 ? 2 * wi + side : -1, b1 = w.Shell > 0 ? 2 * wi + (1 - side) : -1;
        var gi = InverseMetric(ws, bodies, x, b0); double[] P = [-1, p.X, p.Y, p.Z]; var k = new double[4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) k[m] += gi[m, n] * P[n];
        var (y, k2) = CrossFourVector(ws, bodies, w, side, x, k, t);
        var g2 = Invert(InverseMetric(ws, bodies, y, b1)); var q = new double[4];
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) q[m] += g2[m, n] * k2[n];
        var e = Math.Max(-q[0], 1e-9);
        x = y; p = new D3(q[1] / e, q[2] / e, q[3] / e);
        return e;
    }

    // ── what a body does to a wormhole: clocks and the dipole that leaks through ────────────────────────────────────

    /// <summary>How fast a mouth's clock runs against coordinate time: an observer riding the mouth at mid-throat, under
    /// the bodies' potential there and the mouth's own.</summary>
    public static double ClockRate(WormholeState w, int side, IReadOnlyList<GravityBody> bodies)
    {
        var m = w.Mouth(side); var n = -1 + D3.Dot(m.V, m.V) + Math.PI * m.Mass / w.B;
        foreach (var b in bodies)
        {
            if (b.M <= 0) continue;
            var (f, l) = BodyKs(b, m.C);
            var lu = 1 + D3.Dot(l, m.V); n += f * lu * lu;
        }
        return Math.Sqrt(Math.Max(-n, 0));
    }

    /// <summary>The dipole a uniform field leaves on the near and far sides of a throat, in units of b³ × the field: the
    /// l = 1 solution of Laplace's equation, a·s + c·(s atan(s/b) + b) outside each mouth and cosh/sinh(√2 l/b) on the
    /// cylinder, matched at both mouths and decaying on the far side.</summary>
    public static (double Near, double Far) DipoleFactors(double b, double l)
    {
        var q = Math.Sqrt(2) * l / b; q = Math.Min(q, 300);
        double ch = Math.Cosh(q), sh = Math.Sinh(q), r2 = Math.Sqrt(2);
        var far = 1 / (3 * (Math.PI * ch + (r2 + Math.PI * Math.PI / (4 * r2)) * sh));
        return (far * (ch + Math.PI * sh / (2 * r2)), far);
    }

    /// <summary>The mouths' dipoles for the potential gradients gA, gB of everything else at the two mouths.</summary>
    public static (D3 DA, D3 DB) Dipoles(WormholeState w, D3 gA, D3 gB)
    {
        var (near, far) = DipoleFactors(w.B, w.L); var b3 = w.B * w.B * w.B;
        D3 AtoB(D3 v) => World(w.Bm, Local(w.A, v)); D3 BtoA(D3 v) => World(w.A, Local(w.Bm, v));
        return ((gA * near - BtoA(gB) * far) * b3, (gB * near - AtoB(gA) * far) * b3);
    }

    /// <summary>∇φ at a mouth from the bodies and the other mouths' masses (φ = −Σ M/|x − x_i|).</summary>
    public static D3 ExternalGradient(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, int index, int side)
    {
        var x = ws[index].Mouth(side).C; D3 g = default;
        void Add(D3 c, double m) { var d = x - c; var r = d.Length; if (m != 0 && r > 1e-9) g += d * (m / (r * r * r)); }
        foreach (var b in bodies) if (b.M > 0) Add(D3.From(b.Centre), b.M);
        for (var i = 0; i < ws.Count; i++)
            for (var sd = 0; sd < 2; sd++)
                if (i != index || sd != side) Add(ws[i].Mouth(sd).C, ws[i].Mouth(sd).Mass);
        return g;
    }

    /// <summary>The wormholes with their dipoles set for these bodies.</summary>
    public static List<WormholeState> WithDipoles(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies)
    {
        var o = new List<WormholeState>(ws.Count);
        for (var i = 0; i < ws.Count; i++)
        {
            var (da, db) = Dipoles(ws[i], ExternalGradient(ws, bodies, i, 0), ExternalGradient(ws, bodies, i, 1));
            o.Add(ws[i] with { DipA = da, DipB = db });
        }
        return o;
    }

    /// <summary>Wormholes that can be traced: mouths apart from each other and from every other mouth. The rest are
    /// returned in `dropped` (their layer ids).</summary>
    public static List<WormholeState> Usable(IReadOnlyList<WormholeState> ws, List<string>? dropped = null)
    {
        var o = new List<WormholeState>();
        foreach (var w in ws)
        {
            var ok = w.B > 0 && (w.A.C - w.Bm.C).Length > 2.5 * w.Rho0 && o.Count < MaxOnGpu;
            foreach (var k in o)
                for (var a = 0; a < 2 && ok; a++)
                    for (var b = 0; b < 2 && ok; b++)
                        if ((w.Mouth(a).C - k.Mouth(b).C).Length < 1.25 * (w.Rho0 + k.Rho0)) ok = false;
            if (ok) o.Add(w); else dropped?.Add(w.LayerId);
        }
        return o;
    }

    // ── a reference ray tracer (double precision; the kernel's gravTrace does the same in single) ───────────────────

    /// <summary>The covariant momentum (p_T = −1) of the photon a camera at rest at x receives from the direction
    /// forward + sx·right + sy·up, its axes made orthonormal under the metric as the kernel does.</summary>
    public static D3 CameraRay(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, D3 forward, D3 up, D3 right, double sx, double sy)
    {
        var gi = InverseMetric(ws, bodies, x); var g = Invert(gi);
        var e = Tetrad(g, gi, default, [forward, up, right]);
        var k = 1 / Math.Sqrt(1 + sx * sx + sy * sy); var P = new double[4]; var v = new double[4];
        for (var m = 0; m < 4; m++) v[m] = e[0][m] - (e[1][m] + sx * e[3][m] + sy * e[2][m]) * k;
        for (var m = 0; m < 4; m++) for (var n = 0; n < 4; n++) P[m] += g[m, n] * v[n];
        var en = 1 / Math.Max(-P[0], 1e-9);
        return new D3(P[1] * en, P[2] * en, P[3] * en);
    }

    /// <summary>The sphere a ray has to leave to count as escaped, as the kernel sets it.</summary>
    public static (D3 Centre, double Radius) EscapeSphere(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 camera)
    {
        double rc = 0, mx = 0, mt = 0; D3 cm = default;
        foreach (var b in bodies) { var c = D3.From(b.Centre); rc = Math.Max(rc, (camera - c).Length); mx = Math.Max(mx, b.M); mt += b.M; cm += c * b.M; }
        var r = Math.Max(Math.Max(rc * 1.25 + 15, 60 * mx), 60);
        if (mt > 0) cm = cm * (1 / mt);
        else if (ws.Count > 0) { foreach (var w in ws) cm += w.A.C + w.Bm.C; cm = cm * (1.0 / (2 * ws.Count)); }
        foreach (var w in ws)
            for (var sd = 0; sd < 2; sd++)
                r = Math.Max(r, Math.Max((w.Mouth(sd).C - cm).Length, (w.Mouth(sd).C - camera).Length) * 1.25 + 15 + 20 * w.B);
        return (cm, r);
    }

    // ── turning mouths ───────────────────────────────────────────────────────────────────────────────────────────
    // Turning a mouth turns how the throat joins the two sides, and a throat cannot be twisted without spinning: about
    // each mouth the shift P(ρ) Ω̃ × d drags frames (Ω̃ the other mouth's turning seen through the throat less this
    // one's; P the slowly rotating throat's profile, ½ at mid-throat), as the Julia solver's turning mouths have it. The
    // geometry stays put; the identification at mid-throat turns with the mouths' frames.

    /// <summary>The share of Ω̃ by which frames turn at isotropic radius ρ from a mouth whose throat is at a: the
    /// frame dragging of a slowly rotating Ellis throat, (ψ⁶ρ⁴P′)′ = 0 (0 far out, ½ at the throat).</summary>
    public static double TurnProfile(double rho, double a) =>
        1 - 2 / Math.PI * (Math.Atan(rho / a) + a * rho * (rho * rho - a * a) / Math.Pow(rho * rho + a * a, 2));

    /// <summary>Ω̃ for mouth `side`: the other mouth's turning carried through the throat, less its own.</summary>
    public static D3 TurnRate(WormholeState w, int side)
    {
        var m = w.Mouth(side); var o = w.Mouth(1 - side);
        return World(m, Local(o, o.Turn)) - m.Turn;
    }

    static MouthState Turned(MouthState m, double t)
    {
        var ang = m.Turn.Length * t; if (Math.Abs(ang) < 1e-300) return m;
        var k = m.Turn * (1 / m.Turn.Length); double c = Math.Cos(ang), s = Math.Sin(ang);
        D3 R(D3 v) => v * c + D3.Cross(k, v) * s + k * (D3.Dot(k, v) * (1 - c));
        return m with { Ex = R(m.Ex), Ey = R(m.Ey), Ez = R(m.Ez) };
    }

    /// <summary>The wormhole t after its state: turning mouths' axes turned.</summary>
    public static WormholeState TurnedBy(WormholeState w, double t) =>
        w.A.Turn == default && w.Bm.Turn == default ? w : w with { A = Turned(w.A, t), Bm = Turned(w.Bm, t) };

    // ── moving mouths: the whole mouth moves ────────────────────────────────────────────────────────────────────────
    // A mouth that moves carries its throat with it: about it the geometry is the static throat's, in the mouth's rest
    // frame. So a ray is followed in that frame inside a sphere of a few throats about the mouth (where space is nearly
    // flat, so the change of frame is a Lorentz transformation of the event and of the photon's momentum), the throat
    // static and its identification between the two mouths' rest frames; outside, in the world's. (Boosting only at
    // mid-throat, as before, applied the aberration where the throat's lensing magnifies it and turns it about.)

    /// <summary>The radius of the sphere about a moving mouth inside which rays are followed in its rest frame.</summary>
    public static double MotionRadius(WormholeState w) => 4 * w.B;
    static double MotionOut(WormholeState w, int side)
    {
        var v = w.Mouth(side).V; return MotionRadius(w) * (1.01 / Math.Sqrt(1 - Math.Min(D3.Dot(v, v), .999999)));
    }

    /// <summary>The sphere about a moving mouth that holds x, at world time T (mouths are where ws says at `epoch`): 2 ×
    /// wormhole + side, or −1.</summary>
    static int MotionSphereAt(IReadOnlyList<WormholeState> ws, D3 x, double T, double epoch)
    {
        for (var i = 0; i < ws.Count; i++)
            for (var sd = 0; sd < 2; sd++)
            {
                var m = ws[i].Mouth(sd); if (D3.Dot(m.V, m.V) < 1e-18) continue;
                if ((x - (m.C + m.V * (T - epoch))).Length < MotionRadius(ws[i])) return 2 * i + sd;
            }
        return -1;
    }

    /// <summary>
    /// Carry a photon (event x at time T, covector p with p_T = −1) between the world's frame and the rest frame of a mouth
    /// that moves at v (into: world → rest). The mouth is at its state's centre C at world time `epoch`, and its rest
    /// frame's clock reads `epoch` there then. The momentum is boosted in the frame of the observer at rest at the point
    /// (Tetrad); the event by the Lorentz transformation about the mouth's worldline.
    /// </summary>
    public static void MotionFrame(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, MouthState m, double epoch, bool into, ref D3 x, ref D3 p, ref double T)
    {
        var v = into ? m.V : m.V * -1.0; var v2 = Math.Min(D3.Dot(v, v), .999999); var gam = 1 / Math.Sqrt(1 - v2); var vh = v * (1 / Math.Sqrt(v2));
        // the event: separation from the mouth's worldline, contracted or stretched along v, and the clock's tilt
        D3 x2; double T2;
        if (into)
        {
            var d = x - (m.C + m.V * (T - epoch));
            T2 = epoch + (T - epoch) / gam - gam * D3.Dot(m.V, d);              // γ(t − v·(d + v t)), d from the mouth then
            x2 = m.C + d + vh * ((gam - 1) * D3.Dot(d, vh));
        }
        else
        {
            var d = x - m.C;
            var tl = gam * ((T - epoch) + D3.Dot(m.V, d));
            T2 = epoch + tl;
            x2 = m.C + m.V * tl + d - vh * ((1 - 1 / gam) * D3.Dot(d, vh));
        }
        // the momentum: components in the static observer's frame here, boosted by v, rebuilt in the frame there
        D3[] axes = [D3.Axis(0), D3.Axis(1), D3.Axis(2)];
        var gi = InverseMetric(ws, bodies, x); var g = Invert(gi); var e = Tetrad(g, gi, default, axes);
        double[] P = [-1, p.X, p.Y, p.Z]; var k = new double[4];
        for (var a = 0; a < 4; a++) for (var b = 0; b < 4; b++) k[a] += gi[a, b] * P[b];
        var c = new double[4];
        for (var a = 0; a < 4; a++)
        {
            double s = 0; for (var q = 0; q < 4; q++) for (var r = 0; r < 4; r++) s += g[q, r] * k[q] * e[a][r];
            c[a] = a == 0 ? -s : s;
        }
        var cv = new D3(c[1], c[2], c[3]); var cp = D3.Dot(cv, vh);
        var c0 = gam * (c[0] - Math.Sqrt(v2) * cp);
        var cv2 = cv + vh * ((gam - 1) * cp - gam * Math.Sqrt(v2) * c[0]);
        var gi2 = InverseMetric(ws, bodies, x2); var g2 = Invert(gi2); var e2 = Tetrad(g2, gi2, default, axes);
        var k2 = new double[4]; double[] c2 = [c0, cv2.X, cv2.Y, cv2.Z];
        for (var a = 0; a < 4; a++) for (var q = 0; q < 4; q++) k2[q] += c2[a] * e2[a][q];
        var q2 = new double[4];
        for (var a = 0; a < 4; a++) for (var b = 0; b < 4; b++) q2[a] += g2[a, b] * k2[b];
        var en = Math.Max(-q2[0], 1e-12);
        x = x2; p = new D3(q2[1] / en, q2[2] / en, q2[3] / en); T = T2;
    }

    /// <summary>Follow a photon from x with momentum p until it leaves the sphere of radius `escape` about `centre`
    /// (the last step is cut there), falls to a black hole's horizon, or the step or crossing limit is reached.
    /// backward: follow it back in time, as the renderer does from the camera. epoch: the time (on the ray's clock,
    /// 0 at x) at which moving mouths are where ws says.</summary>
    public static TraceResult Trace(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x, D3 p, int maxSteps, double escape,
        D3 centre = default, List<(D3 X, D3 P, int Crossings)>? path = null, bool backward = false, double stepScale = 1, double epoch = 0)
    {
        double T = 0; var crossings = 0; var sign = backward ? -1.0 : 1.0;
        // a moving mouth's geometry and identification are its rest frame's: the static snapshot, the crossing unboosted
        var moving = false; foreach (var w0 in ws) moving |= D3.Dot(w0.A.V, w0.A.V) > 1e-18 || D3.Dot(w0.Bm.V, w0.Bm.V) > 1e-18;
        var all = ws;
        if (moving) ws = ws.Select(w0 => w0 with { A = w0.A with { V = default }, Bm = w0.Bm with { V = default } }).ToList();
        var frame = moving ? MotionSphereAt(all, x, 0, epoch) : -1;
        if (frame >= 0) MotionFrame(ws, bodies, all[frame >> 1].Mouth(frame & 1), epoch, true, ref x, ref p, ref T);
        var ball = BallAt(ws, x);                          // each step is taken wholly in one form of the chart
        (D3 X, D3 P, double T) Step(D3 x0, D3 p0, double h)
        {
            var k1 = Rhs(ws, bodies, x0, p0, ball);
            var k2 = Rhs(ws, bodies, x0 + k1.Dx * (h / 2), p0 + k1.Dp * (h / 2), ball);
            var k3 = Rhs(ws, bodies, x0 + k2.Dx * (h / 2), p0 + k2.Dp * (h / 2), ball);
            var k4 = Rhs(ws, bodies, x0 + k3.Dx * h, p0 + k3.Dp * h, ball);
            return (x0 + (k1.Dx + k2.Dx * 2 + k3.Dx * 2 + k4.Dx) * (h / 6), p0 + (k1.Dp + k2.Dp * 2 + k3.Dp * 2 + k4.Dp) * (h / 6),
                (k1.DT + 2 * k2.DT + 2 * k3.DT + k4.DT) * (h / 6));
        }
        for (var n = 0; n < maxSteps; n++)
        {
            path?.Add((x, p, crossings));
            var ds = Math.Max(.03 * (x - centre).Length, .02);
            foreach (var w in ws)
                for (var sd = 0; sd < 2; sd++)
                {
                    var rho = (x - w.Mouth(sd).C).Length;
                    ds = Math.Min(ds, rho >= w.Rho0 ? Math.Max(.05 * (rho - w.Rho0), .004 * w.B) : Math.Max(.03 * w.Shell, 1e-5 * w.B));
                }
            foreach (var b in bodies)
            {
                if (b.M <= 0) continue;
                var rb = (x - D3.From(b.Centre)).Length;
                if (b.IsHole && rb < 1.03 * b.RPlus) return new TraceResult(x, p, T, crossings, n, false);
                ds = Math.Min(ds, Math.Max(.03 * rb, .002 * b.M));
            }
            var speed = Rhs(ws, bodies, x, p, ball).Dx.Length; if (!(speed > 1e-12) || speed > 1e3) break;
            var h = sign * stepScale * ds / speed;
            var (x1, p1, dT) = Step(x, p, h);
            // through mid-throat: cut the step at the inner sphere, then continue from the other mouth's
            var hit = false;
            for (var i = 0; i < ws.Count && !hit; i++)
                for (var sd = 0; sd < 2 && !hit; sd++)
                {
                    var w = ws[i]; var c = w.Mouth(sd).C;
                    if ((x1 - c).Length >= w.RhoIn || (x - c).Length < w.RhoIn) continue;
                    double lo = 0, hi = h;
                    for (var it = 0; it < 50; it++) { var mid = (lo + hi) / 2; if ((Step(x, p, mid).X - c).Length >= w.RhoIn) lo = mid; else hi = mid; }
                    (x1, p1, dT) = Step(x, p, lo);
                    Cross(ws, bodies, w, sd, ref x1, ref p1, T + dT - epoch);
                    dT += (sd == 0 ? 1 : -1) * w.Offset; crossings++; hit = true;
                    ball = w.Shell > 0 ? 2 * i + (1 - sd) : -1;
                    // now in the other mouth's rest frame (the world's, if it stands still)
                    if (moving) frame = D3.Dot(all[i].Mouth(1 - sd).V, all[i].Mouth(1 - sd).V) > 1e-18 ? 2 * i + (1 - sd) : -1;
                }
            // across a mouth's surface the chart changes form, and a mouth's mass sits on it (the force jumps): end the
            // step on the surface, taken wholly in the form it started in, and go on in the other
            for (var i = 0; i < ws.Count && !hit; i++)
                for (var sd = 0; sd < 2 && !hit; sd++)
                {
                    var w = ws[i]; var c = w.Mouth(sd).C; if (w.Shell <= 0) continue;
                    var inside = ball == 2 * i + sd;
                    if (((x1 - c).Length < w.Rho0) == inside) continue;
                    double lo = 0, hi = h;
                    for (var it = 0; it < 50; it++) { var mid = (lo + hi) / 2; if (((Step(x, p, mid).X - c).Length < w.Rho0) == inside) lo = mid; else hi = mid; }
                    (x1, p1, dT) = Step(x, p, hi);
                    ball = inside ? -1 : 2 * i + sd; hit = true;
                }
            if (hit) { x = x1; p = p1; T += dT; if (crossings > MaxCrossings) break; continue; }
            // into or out of a moving mouth's sphere: change frames there
            if (moving)
            {
                // (out beyond γR and a little: the way in stretched the separation by up to γ)
                bool Stays(D3 xs, double Ts) => frame < 0 ? MotionSphereAt(all, xs, Ts, epoch) < 0
                    : (xs - all[frame >> 1].Mouth(frame & 1).C).Length <= MotionOut(all[frame >> 1], frame & 1);
                if (!Stays(x1, T + dT))
                {
                    // end the step on the sphere (where frames change is then the same whatever the step), then change
                    double lo = 0, hi = h;
                    for (var it = 0; it < 50; it++) { var mid = (lo + hi) / 2; var sm = Step(x, p, mid); if (Stays(sm.X, T + sm.T)) lo = mid; else hi = mid; }
                    (x1, p1, dT) = Step(x, p, hi); var T1 = T + dT;
                    if (frame < 0) { var f = MotionSphereAt(all, x1, T1, epoch); MotionFrame(ws, bodies, all[f >> 1].Mouth(f & 1), epoch, true, ref x1, ref p1, ref T1); frame = f; }
                    else { MotionFrame(ws, bodies, all[frame >> 1].Mouth(frame & 1), epoch, false, ref x1, ref p1, ref T1); frame = -1; }
                    x = x1; p = p1; T = T1; ball = BallAt(ws, x); continue;
                }
            }
            double r0 = (x - centre).Length, r1 = (x1 - centre).Length;
            if (r1 > escape && r0 <= escape)
            {
                var u = (escape - r0) / (r1 - r0);
                return new TraceResult(x + (x1 - x) * u, p + (p1 - p) * u, T + dT * u, crossings, n + 1, true);
            }
            x = x1; p = p1; T += dT;
            if (crossings > MaxCrossings) break;
        }
        return new TraceResult(x, p, T, crossings, maxSteps, false);
    }
}

/// <summary>A rigid motion x ↦ X x₁ + Y x₂ + Z x₃ + T (X, Y, Z: where the axes go).</summary>
public readonly record struct Rigid(D3 X, D3 Y, D3 Z, D3 T)
{
    public static Rigid Identity => new(D3.Axis(0), D3.Axis(1), D3.Axis(2), default);
    public bool IsIdentity => this == Identity;
    public D3 Vector(D3 v) => X * v.X + Y * v.Y + Z * v.Z;
    public D3 Point(D3 p) => Vector(p) + T;
    /// <summary>This motion applied after another.</summary>
    public Rigid After(Rigid first) => new(Vector(first.X), Vector(first.Y), Vector(first.Z), Point(first.T));
    /// <summary>The motion that undoes this one. The axes are inverted as a general 3×3 matrix (its adjugate over its
    /// determinant), so a crossing's rotation that is orthonormal only to rounding is still undone exactly.</summary>
    public Rigid Inverse()
    {
        // the matrix's columns are X, Y, Z; the inverse's rows are the cross products of pairs of them over det
        D3 r0 = D3.Cross(Y, Z), r1 = D3.Cross(Z, X), r2 = D3.Cross(X, Y);
        var det = D3.Dot(X, r0);
        r0 *= 1 / det; r1 *= 1 / det; r2 *= 1 / det;
        var inv = new Rigid(new D3(r0.X, r1.X, r2.X), new D3(r0.Y, r1.Y, r2.Y), new D3(r0.Z, r1.Z, r2.Z), default);
        return inv with { T = -inv.Vector(T) };
    }
    /// <summary>The motion that carries a point of mouth `side`'s mid-throat sphere, and the directions there, to the
    /// point and directions of the other mouth's that they are joined to.</summary>
    public static Rigid Through(WormholeState w, int side, D3 at)
    {
        D3 x = Wormholes.CrossVector(w, side, at, D3.Axis(0)), y = Wormholes.CrossVector(w, side, at, D3.Axis(1)), z = Wormholes.CrossVector(w, side, at, D3.Axis(2));
        var r = new Rigid(x, y, z, default);
        return r with { T = Wormholes.CrossPoint(w, side, at) - r.Vector(at) };
    }
    /// <summary>As a matrix for Vector3.Transform (rows are where the axes go).</summary>
    public Matrix4x4 ToMatrix() => IsIdentity ? Matrix4x4.Identity : new((float)X.X, (float)X.Y, (float)X.Z, 0, (float)Y.X, (float)Y.Y, (float)Y.Z, 0, (float)Z.X, (float)Z.Y, (float)Z.Z, 0, (float)T.X, (float)T.Y, (float)T.Z, 1);
}
