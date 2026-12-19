namespace Mograph.Controls.Preview.Relativity;

/// <summary>An apparent horizon: where it is, its area, and the mass and spin of the Kerr hole with that area and that
/// shape (polar over equatorial circumference).</summary>
public sealed record Horizon(D3 Centre, double Area, double Mass, double Spin, double MeanRadius, double PolarToEquator)
{
    /// <summary>The surface's harmonic coefficients, to start the next search from.</summary>
    internal double[] Shape { get; init; } = [];
}

/// <summary>
/// Finds apparent horizons: closed surfaces r = h(θ, ϕ) about a centre on which outgoing light neither spreads nor
/// converges, Θ = D_i s^i + K_ij s^i s^j − K = 0 (s: the outward unit normal). h is a sum of real spherical harmonics
/// to l = 6; the search is Gundlach's flow in harmonic space, h_lm ← h_lm − A (ρΘ)_lm / (1 + B l(l+1)). The slice is
/// given by a sampler returning γ_ij (xx xy xz yy yz zz) and K_ij at a point, or null where it has no data.
/// </summary>
public static class HorizonFinder
{
    const int LMax = 6, NCoef = (LMax + 1) * (LMax + 1), NTheta = 14, NPhi = 28;
    static readonly double[] Mu = new double[NTheta], Wt = new double[NTheta];
    static readonly int[,] S = { { 0, 1, 2 }, { 1, 3, 4 }, { 2, 4, 5 } };

    static HorizonFinder()
    {
        // Gauss–Legendre nodes and weights in cos θ
        for (var i = 0; i < NTheta; i++)
        {
            var x = Math.Cos(Math.PI * (i + .75) / (NTheta + .5)); double dp = 1;
            for (var it = 0; it < 50; it++)
            {
                double p0 = 1, p1 = x;
                for (var l = 2; l <= NTheta; l++) { var p2 = ((2 * l - 1) * x * p1 - (l - 1) * p0) / l; p0 = p1; p1 = p2; }
                dp = NTheta * (x * p1 - p0) / (x * x - 1);
                var dx = p1 / dp; x -= dx; if (Math.Abs(dx) < 1e-15) break;
            }
            Mu[i] = x; Wt[i] = 2 / ((1 - x * x) * dp * dp);
        }
    }

    /// <summary>The real orthonormal spherical harmonics at unit vector n (index l² + l + m).</summary>
    static void Harmonics(double nx, double ny, double nz, Span<double> y)
    {
        var rho = Math.Sqrt(nx * nx + ny * ny); double c1 = rho > 1e-14 ? nx / rho : 1, s1 = rho > 1e-14 ? ny / rho : 0;
        var z = Math.Clamp(nz, -1, 1); var st = Math.Sqrt(Math.Max(0, 1 - z * z));
        double cm = 1, sm = 0, pmm = 1;
        for (var m = 0; m <= LMax; m++)
        {
            if (m > 0) { (cm, sm) = (cm * c1 - sm * s1, sm * c1 + cm * s1); pmm *= -(2 * m - 1) * st; }
            double pa = pmm, pb = 0;
            for (var l = m; l <= LMax; l++)
            {
                double p;
                if (l == m) p = pmm; else if (l == m + 1) p = z * (2 * m + 1) * pmm; else p = ((2 * l - 1) * z * pa - (l + m - 1) * pb) / (l - m);
                pb = pa; pa = p;
                double f = (2 * l + 1) / (4 * Math.PI); for (var k = l - m + 1; k <= l + m; k++) f /= k;
                var nrm = Math.Sqrt(f);
                if (m == 0) y[l * l + l] = nrm * p;
                else { y[l * l + l + m] = Math.Sqrt(2) * nrm * p * cm; y[l * l + l - m] = Math.Sqrt(2) * nrm * p * sm; }
            }
        }
    }

    static double Radius(double[] c, double nx, double ny, double nz)
    {
        Span<double> y = stackalloc double[NCoef]; Harmonics(nx, ny, nz, y);
        double h = 0; for (var k = 0; k < NCoef; k++) h += c[k] * y[k]; return h;
    }

    /// <param name="sample">γ_ij and K_ij at a point (12 numbers), or null.</param>
    /// <param name="centre">A point inside the surface.</param>
    /// <param name="guessRadius">A coordinate radius to start from (outside the horizon is safest: the flow shrinks onto the outermost surface).</param>
    /// <param name="axis">The spin axis (for the polar and equatorial circumferences).</param>
    /// <param name="spacing">The step for the metric's derivatives (the grid spacing, for grid data).</param>
    /// <param name="start">A previous surface to start from instead of a sphere.</param>
    public static Horizon? Find(Func<D3, double[]?> sample, D3 centre, double guessRadius, D3 axis, double spacing, double tolerance = 1e-7, Horizon? start = null, int maxIterations = 400)
    {
        // The equator and the poles are taken about the centre, so a surface found about an off-centre point is found
        // again about its own middle before it is measured.
        var h = Search(sample, centre, guessRadius, axis, spacing, tolerance, start, maxIterations);
        for (var pass = 0; pass < 3 && h is not null && (h.Centre - centre).Length > 1e-3 * h.MeanRadius; pass++)
        {
            centre = h.Centre;
            h = Search(sample, centre, h.MeanRadius * 1.05, axis, spacing, tolerance, null, maxIterations);
        }
        return h;
    }

    static Horizon? Search(Func<D3, double[]?> sample, D3 centre, double guessRadius, D3 axis, double spacing, double tolerance, Horizon? start, int maxIterations)
    {
        var ez = axis.Length > 0 ? axis.Normalized : new D3(0, 0, 1);
        var ex = (Math.Abs(ez.Z) < .9 ? D3.Cross(new D3(0, 0, 1), ez) : D3.Cross(new D3(1, 0, 0), ez)).Normalized; var ey = D3.Cross(ez, ex);
        D3 World(double nx, double ny, double nz) => ex * nx + ey * ny + ez * nz;
        var c = new double[NCoef];
        if (start is { Shape.Length: NCoef }) start.Shape.CopyTo(c, 0); else c[0] = guessRadius * Math.Sqrt(4 * Math.PI);
        int np = NTheta * NPhi;
        var dir = new (double X, double Y, double Z)[np]; var wq = new double[np]; var yq = new double[np][];
        for (var i = 0; i < NTheta; i++) for (var j = 0; j < NPhi; j++)
        {
            var p = i * NPhi + j; double st = Math.Sqrt(1 - Mu[i] * Mu[i]), ph = 2 * Math.PI * (j + .5) / NPhi;
            dir[p] = (st * Math.Cos(ph), st * Math.Sin(ph), Mu[i]); wq[p] = Wt[i] * 2 * Math.PI / NPhi;
            yq[p] = new double[NCoef]; Harmonics(dir[p].X, dir[p].Y, dir[p].Z, yq[p]);
        }
        double F(double[] cf, D3 d)                           // r − h, at offset d from the centre (in the surface's frame)
        {
            var r = d.Length; return r - Radius(cf, d.X / r, d.Y / r, d.Z / r);
        }
        var rt = new double[np]; var ok = true; var done = false;
        double A = 1.0 / (LMax * (LMax + 1)) + .5, B = .5;
        for (var it = 0; it < maxIterations && !done; it++)
        {
            var cf = c;
            Parallel.For(0, np, p =>
            {
                var (nx, ny, nz) = dir[p];
                var h = 0.0; for (var k = 0; k < NCoef; k++) h += cf[k] * yq[p][k];
                if (!(h > 0)) { ok = false; return; }
                var d = new D3(nx, ny, nz) * h;                // in the surface's frame
                // F's first and second derivatives in the frame's Cartesian axes
                var e = 1e-3 * h; Span<double> m = stackalloc double[3]; Span<double> Fij = stackalloc double[6];
                var f0 = F(cf, d);
                Span<double> fp = stackalloc double[3], fm = stackalloc double[3];
                for (var a = 0; a < 3; a++) { fp[a] = F(cf, d + D3.Axis(a) * e); fm[a] = F(cf, d - D3.Axis(a) * e); m[a] = (fp[a] - fm[a]) / (2 * e); Fij[S[a, a]] = (fp[a] - 2 * f0 + fm[a]) / (e * e); }
                for (var a = 0; a < 3; a++) for (var b = a + 1; b < 3; b++)
                    Fij[S[a, b]] = (F(cf, d + D3.Axis(a) * e + D3.Axis(b) * e) - F(cf, d + D3.Axis(a) * e - D3.Axis(b) * e) - F(cf, d - D3.Axis(a) * e + D3.Axis(b) * e) + F(cf, d - D3.Axis(a) * e - D3.Axis(b) * e)) / (4 * e * e);
                // the slice there, in the frame's axes
                var x = centre + World(d.X, d.Y, d.Z);
                var g = Local(sample, x, ex, ey, ez); if (g is null) { ok = false; return; }
                Span<double> dg = stackalloc double[18];
                for (var k = 0; k < 3; k++)
                {
                    var o = World(k == 0 ? 1 : 0, k == 1 ? 1 : 0, k == 2 ? 1 : 0) * spacing;
                    double[]? gp = Local(sample, x + o, ex, ey, ez), gm = Local(sample, x - o, ex, ey, ez);
                    if (gp is null || gm is null) { ok = false; return; }
                    for (var q = 0; q < 6; q++) dg[k * 6 + q] = (gp[q] - gm[q]) / (2 * spacing);
                }
                Span<double> gu = stackalloc double[6]; Inverse(g, gu);
                double u2 = 0; for (var a = 0; a < 3; a++) for (var b = 0; b < 3; b++) u2 += gu[S[a, b]] * m[a] * m[b];
                var u = Math.Sqrt(u2); Span<double> s = stackalloc double[3];
                for (var a = 0; a < 3; a++) { s[a] = 0; for (var b = 0; b < 3; b++) s[a] += gu[S[a, b]] * m[b]; s[a] /= u; }
                double theta = 0, flat = 0, trK = 0, Kss = 0;
                for (var a = 0; a < 3; a++) for (var b = 0; b < 3; b++)
                {
                    double conn = 0;                         // Γ^k_ab ∂_k F
                    for (var k = 0; k < 3; k++)
                    {
                        double gam = 0;
                        for (var l = 0; l < 3; l++) gam += .5 * gu[S[k, l]] * (dg[a * 6 + S[l, b]] + dg[b * 6 + S[l, a]] - dg[l * 6 + S[a, b]]);
                        conn += gam * m[k];
                    }
                    var proj = gu[S[a, b]] - s[a] * s[b];
                    theta += proj * (Fij[S[a, b]] - conn) / u;
                    var na = a == 0 ? nx : a == 1 ? ny : nz; var nb = b == 0 ? nx : b == 1 ? ny : nz;
                    flat += proj * ((a == b ? 1 : 0) - na * nb);
                    trK += gu[S[a, b]] * g[6 + S[a, b]]; Kss += g[6 + S[a, b]] * s[a] * s[b];
                }
                theta += Kss - trK;
                rt[p] = 2 * h * h * u / flat * theta;
            });
            if (!ok) return null;
            double change = 0;
            var cn = (double[])c.Clone();
            for (var k = 0; k < NCoef; k++)
            {
                double proj = 0; for (var p = 0; p < np; p++) proj += wq[p] * yq[p][k] * rt[p];
                var l = (int)Math.Sqrt(k);
                var dc = A / (1 + B * l * (l + 1)) * proj;
                cn[k] -= dc; change += dc * dc;
            }
            c = cn;
            var mean = c[0] / Math.Sqrt(4 * Math.PI);
            if (!double.IsFinite(mean) || mean < .05 * guessRadius || mean > 6 * guessRadius) return null;
            done = Math.Sqrt(change) < tolerance * Math.Abs(c[0]);
        }
        if (!done) return null;
        return Measure(sample, centre, c, ex, ey, ez);
    }

    /// <summary>The slice's 12 numbers at x, turned into the frame (ex, ey, ez).</summary>
    static double[]? Local(Func<D3, double[]?> sample, D3 x, D3 ex, D3 ey, D3 ez)
    {
        var w = sample(x); if (w is null) return null;
        for (var q = 0; q < 12; q++) if (!double.IsFinite(w[q])) return null;
        if (ex.X == 1 && ey.Y == 1 && ez.Z == 1) return w;
        D3[] e = [ex, ey, ez]; var r = new double[12];
        for (var part = 0; part < 2; part++)
            for (var a = 0; a < 3; a++) for (var b = a; b < 3; b++)
            {
                double v = 0;
                for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) v += e[a][i] * e[b][j] * w[part * 6 + S[i, j]];
                r[part * 6 + S[a, b]] = v;
            }
        return r;
    }

    static void Inverse(ReadOnlySpan<double> g, Span<double> u)
    {
        double c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
        var id = 1 / (g[0] * c0 + g[1] * c1 + g[2] * c2);
        u[0] = c0 * id; u[1] = c1 * id; u[2] = c2 * id; u[3] = (g[0] * g[5] - g[2] * g[2]) * id; u[4] = (g[1] * g[2] - g[0] * g[4]) * id; u[5] = (g[0] * g[3] - g[1] * g[1]) * id;
    }

    static Horizon? Measure(Func<D3, double[]?> sample, D3 centre, double[] c, D3 ex, D3 ey, D3 ez)
    {
        D3 At(double th, double ph)
        {
            double st = Math.Sin(th), nx = st * Math.Cos(ph), ny = st * Math.Sin(ph), nz = Math.Cos(th);
            return new D3(nx, ny, nz) * Radius(c, nx, ny, nz);
        }
        double Dot(double[] g, D3 a, D3 b) => g[0] * a.X * b.X + g[3] * a.Y * b.Y + g[5] * a.Z * b.Z + g[1] * (a.X * b.Y + a.Y * b.X) + g[2] * (a.X * b.Z + a.Z * b.X) + g[4] * (a.Y * b.Z + a.Z * b.Y);
        double[]? G(D3 d) => Local(sample, centre + ex * d.X + ey * d.Y + ez * d.Z, ex, ey, ez);
        const double e = 1e-4;
        // area, and the centroid of the surface (by area)
        double area = 0; D3 cen = default;
        for (var i = 0; i < NTheta; i++) for (var j = 0; j < NPhi; j++)
        {
            double th = Math.Acos(Mu[i]), ph = 2 * Math.PI * (j + .5) / NPhi;
            var d = At(th, ph); var g = G(d); if (g is null) return null;
            D3 et = (At(th + e, ph) - At(th - e, ph)) * (1 / (2 * e)), ep = (At(th, ph + e) - At(th, ph - e)) * (1 / (2 * e));
            double qtt = Dot(g, et, et), qpp = Dot(g, ep, ep), qtp = Dot(g, et, ep);
            var dA = Math.Sqrt(Math.Max(qtt * qpp - qtp * qtp, 0)) / Math.Sin(th) * Wt[i] * 2 * Math.PI / NPhi;
            area += dA; cen += d * dA;
        }
        cen *= 1 / area;
        // circumferences: the equator, and the two great circles through the poles
        const int nc = 256; double ce = 0, cp = 0;
        for (var j = 0; j < nc; j++)
        {
            var ph = 2 * Math.PI * (j + .5) / nc;
            var d = At(Math.PI / 2, ph); var g = G(d); if (g is null) return null;
            var ep = (At(Math.PI / 2, ph + e) - At(Math.PI / 2, ph - e)) * (1 / (2 * e));
            ce += Math.Sqrt(Dot(g, ep, ep)) * 2 * Math.PI / nc;
            for (var mer = 0; mer < 4; mer++)
            {
                double th = Math.PI * (j + .5) / nc, pm = mer * Math.PI / 2;
                var dm = At(th, pm); var gm = G(dm); if (gm is null) return null;
                var et = (At(th + e, pm) - At(th - e, pm)) * (1 / (2 * e));
                cp += Math.Sqrt(Dot(gm, et, et)) * Math.PI / nc / 2;       // four half circles = two great circles; their mean
            }
        }
        var ratio = cp / ce;
        var chi = SpinFromShape(ratio);
        var mass = Math.Sqrt(area / (8 * Math.PI * (1 + Math.Sqrt(1 - chi * chi))));
        return new Horizon(centre + ex * cen.X + ey * cen.Y + ez * cen.Z, area, mass, chi, c[0] / Math.Sqrt(4 * Math.PI), ratio) { Shape = c };
    }

    /// <summary>Kerr's polar over equatorial horizon circumference at spin χ = a/M.</summary>
    internal static double ShapeOfSpin(double chi)
    {
        var rp = 1 + Math.Sqrt(1 - chi * chi); var mm = chi * chi / (2 * rp);
        const int n = 400; double E = 0;                    // the complete elliptic integral of the second kind
        for (var i = 0; i < n; i++) { var t = Math.PI / 2 * (i + .5) / n; E += Math.Sqrt(1 - mm * Math.Sin(t) * Math.Sin(t)) * Math.PI / 2 / n; }
        return 4 * Math.Sqrt(2 * rp) * E / (4 * Math.PI);
    }

    internal static double SpinFromShape(double ratio)
    {
        if (ratio >= 1) return 0;
        if (ratio <= ShapeOfSpin(1)) return 1;
        double lo = 0, hi = 1;
        for (var i = 0; i < 60; i++) { var mid = .5 * (lo + hi); if (ShapeOfSpin(mid) > ratio) lo = mid; else hi = mid; }
        return .5 * (lo + hi);
    }
}
