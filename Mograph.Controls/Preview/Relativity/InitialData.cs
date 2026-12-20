namespace Mograph.Controls.Preview.Relativity;

// Initial data that satisfies Einstein's constraint equations, in the conformal transverse-traceless (York) approach
// on a conformally flat slice: γ_ij = ψ⁴ δ_ij, K = 0, A^ij = ψ⁻¹⁰ Ā^ij.
//
//   momentum constraint  ∂_j Ā^ij = 8π S̃^i              (S̃^i = ψ¹⁰ S^i)
//   Hamiltonian          ∇²ψ + ⅛ ψ⁻⁷ Ā_ij Ā^ij + 2π ψ⁻³ ρ̃ = 0    (ρ̃ = ψ⁸ E: this scaling makes the solution unique)
//
// Black holes are punctures (Brandt–Brügmann): ψ = 1 + Σ m/2r + u with u regular, and Bowen–York extrinsic curvature
// for each hole's momentum P and spin S, which solves the momentum constraint in closed form. Moving stars get theirs
// from the vector Laplacian, Ā^ij = (LW)^ij, with W = V − ¼∇U, ∇²V = 8πS̃, ∇²U = ∂_iV^i. The equations are solved by
// multigrid on a uniform box around the bodies; beyond it the fields take their asymptotic forms.

public sealed record Puncture(D3 X, double Mass, D3 P, D3 S);
public sealed record StarData(D3 X, double Radius, double Mass, D3 V, int Tag, double Gamma);

internal sealed class InitialData
{
    public double[] U = [];          // ψ − ψ_punctures on the box
    public double[][] Abar = [];     // stars' Ā^ij (6) on the box, or empty
    public int Nb; public double Hb; public D3 Lo, Center;
    public double MonopoleC;         // u ≈ C / r outside the box
    public D3 StarP;                 // the stars' total conformal momentum
    public double[] BareMass = [];   // the punctures' mass parameters
    public List<string> Notes = [];

    readonly IReadOnlyList<Puncture> _holes;
    readonly IReadOnlyList<StarData> _stars;
    double[] _m;

    InitialData(IReadOnlyList<Puncture> holes, IReadOnlyList<StarData> stars) { _holes = holes; _stars = stars; _m = holes.Select(h => h.Mass).ToArray(); }

    public static InitialData Solve(IReadOnlyList<Puncture> holes, IReadOnlyList<StarData> stars, D3 center, double halfWidth, double hTarget, CancellationToken ct)
    {
        var id = new InitialData(holes, stars) { Center = center };
        id.Nb = 65;
        while (id.Nb < 257 && 2 * halfWidth / (id.Nb - 1) > 1.25 * hTarget) id.Nb = 2 * id.Nb - 1;
        id.Hb = 2 * halfWidth / (id.Nb - 1);
        // keep nodes off the punctures
        id.Lo = center - new D3(halfWidth, halfWidth, halfWidth) + new D3(.31, .17, .23) * id.Hb;
        id.SolveMomentum(ct);
        id.U = new double[id.Nb * id.Nb * id.Nb];
        for (var pass = 0; pass < 3; pass++)
        {
            id.SolveHamiltonian(ct, pass == 0 ? 10 : 5);
            if (holes.Count == 0) break;
            // tune the bare masses so each hole's ADM mass is the one asked for: M_i = m_i (1 + u_i + Σ_j m_j / 2d_ij)
            var mNew = new double[holes.Count];
            for (var i = 0; i < holes.Count; i++)
            {
                var s = 1 + id.SampleU(holes[i].X);
                for (var j = 0; j < holes.Count; j++) if (j != i) s += id._m[j] / (2 * (holes[i].X - holes[j].X).Length);
                mNew[i] = holes[i].Mass / s;
            }
            id._m = mNew;
        }
        id.BareMass = id._m;
        return id;
    }

    int Idx(int i, int j, int k) => (k * Nb + j) * Nb + i;
    D3 Node(int i, int j, int k) => Lo + new D3(i, j, k) * Hb;

    public double Psi0(D3 x)
    {
        var s = 1.0;
        for (var i = 0; i < _holes.Count; i++) s += _m[i] / (2 * Math.Max((x - _holes[i].X).Length, 1e-9));
        return s;
    }

    /// <summary>∇ of <see cref="Psi0"/> (analytic: it is singular at the punctures).</summary>
    public D3 GradPsi0(D3 x)
    {
        var s = default(D3);
        for (var i = 0; i < _holes.Count; i++) { var d = x - _holes[i].X; var r = Math.Max(d.Length, 1e-9); s = s - d * (_m[i] / (2 * r * r * r)); }
        return s;
    }

    /// <summary>Bowen–York Ā^ij of every hole at x (xx xy xz yy yz zz).</summary>
    public void HoleAbar(D3 x, Span<double> A)
    {
        A.Clear();
        foreach (var h in _holes) AddBY(x - h.X, h.P, h.S, A);
    }
    static void AddBY(D3 d, D3 P, D3 S, Span<double> A)
    {
        var r = Math.Max(d.Length, 1e-9); var nv = d * (1 / r);
        double pn = D3.Dot(P, nv);
        var c1 = 1.5 / (r * r); var c2 = 3 / (r * r * r);
        var nxS = D3.Cross(S, nv);   // ε^ikl S_k n_l
        for (var q = 0; q < 6; q++)
        {
            int i = Pa[q], j = Pb[q];
            double dij = i == j ? 1 : 0;
            A[q] += c1 * (P[i] * nv[j] + P[j] * nv[i] - (dij - nv[i] * nv[j]) * pn) + c2 * (nxS[i] * nv[j] + nxS[j] * nv[i]);
        }
    }
    static readonly int[] Pa = [0, 0, 0, 1, 1, 2], Pb = [0, 1, 2, 1, 2, 2];

    // ── stars: densities on the conformal grid ──────────────────────────────────────────────
    /// <summary>ρ̃ (conformal energy density) and S̃^i of the stars at x, given a guess of ψ there.</summary>
    public double StarRho(D3 x, out D3 St, double psiGuess)
    {
        double rho = 0; St = default;
        foreach (var s in _stars)
        {
            var w = StarProfile((x - s.X).Length, s.Radius, Hb);
            if (w <= 0) continue;
            var E0 = 3 * s.Mass / (4 * Math.PI * s.Radius * s.Radius * s.Radius);
            var r = w * E0; rho += r;
            var v2 = D3.Dot(s.V, s.V); var W2 = 1 / Math.Max(1 - v2, 1e-6);
            St += s.V * (Math.Pow(psiGuess, -2) * r * W2);
        }
        return rho;
    }
    /// <summary>A uniform ball with its edge smoothed over about a grid cell.</summary>
    public static double StarProfile(double r, double R, double h) => .5 * (1 - Math.Tanh((r - R) / Math.Max(.75 * h, 1e-9)));

    double PsiGuess(D3 x)
    {
        var p = Psi0(x);
        foreach (var s in _stars) p += s.Mass / (2 * Math.Max((x - s.X).Length, s.Radius));
        return p;
    }

    void SolveMomentum(CancellationToken ct)
    {
        if (_stars.All(s => s.V.Length < 1e-9)) return;
        int n = Nb, N = n * n * n;
        var Sx = new double[3][]; for (var a = 0; a < 3; a++) Sx[a] = new double[N];
        Parallel.For(0, n, k =>
        {
            for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
            {
                var x = Node(i, j, k); StarRho(x, out var St, PsiGuess(x));
                var p = Idx(i, j, k); Sx[0][p] = St.X; Sx[1][p] = St.Y; Sx[2][p] = St.Z;
            }
        });
        var dv = Hb * Hb * Hb;
        StarP = new D3(Sx[0].Sum() * dv, Sx[1].Sum() * dv, Sx[2].Sum() * dv);
        var cm = _stars.Aggregate(default(D3), (a, s) => a + s.X * s.Mass) * (1 / Math.Max(_stars.Sum(s => s.Mass), 1e-12));
        var V = new double[3][];
        for (var a = 0; a < 3; a++)
        {
            V[a] = new double[N]; var f = new double[N];
            for (var p = 0; p < N; p++) f[p] = 8 * Math.PI * Sx[a][p];
            var comp = a;
            SetBoundary(V[a], x => -2 * StarP[comp] / Math.Max((x - cm).Length, 1e-9));
            Multigrid.Solve(V[a], f, null, n, Hb, 1e-9, ct);
        }
        var div = new double[N];
        Parallel.For(1, n - 1, k =>
        {
            for (var j = 1; j < n - 1; j++) for (var i = 1; i < n - 1; i++)
            {
                var p = Idx(i, j, k);
                div[p] = (V[0][p + 1] - V[0][p - 1] + V[1][p + n] - V[1][p - n] + V[2][p + n * n] - V[2][p - n * n]) / (2 * Hb);
            }
        });
        var Uf = new double[N];
        SetBoundary(Uf, x => -D3.Dot(StarP, (x - cm).Normalized));
        Multigrid.Solve(Uf, div, null, n, Hb, 1e-9, ct);
        // W = V − ¼∇U, Ā^ij = ∂_iW_j + ∂_jW_i − ⅔ δ_ij ∂_kW^k
        var W = new double[3][];
        for (var a = 0; a < 3; a++)
        {
            W[a] = new double[N]; var st = a == 0 ? 1 : a == 1 ? n : n * n;
            var Wa = W[a]; var Va = V[a];
            Parallel.For(1, n - 1, k =>
            {
                for (var j = 1; j < n - 1; j++) for (var i = 1; i < n - 1; i++) { var p = Idx(i, j, k); Wa[p] = Va[p] - .25 * (Uf[p + st] - Uf[p - st]) / (2 * Hb); }
            });
        }
        Abar = new double[6][]; for (var q = 0; q < 6; q++) Abar[q] = new double[N];
        int[] strides = [1, n, n * n];
        Parallel.For(2, n - 2, k =>
        {
            for (var j = 2; j < n - 2; j++) for (var i = 2; i < n - 2; i++)
            {
                var p = Idx(i, j, k);
                double D(int comp, int axis) => (W[comp][p + strides[axis]] - W[comp][p - strides[axis]]) / (2 * Hb);
                var dv2 = D(0, 0) + D(1, 1) + D(2, 2);
                for (var q = 0; q < 6; q++) { int a = Pa[q], b = Pb[q]; Abar[q][p] = D(b, a) + D(a, b) - (a == b ? 2.0 / 3 * dv2 : 0); }
            }
        });
    }

    void SetBoundary(double[] f, Func<D3, double> value)
    {
        int n = Nb;
        for (var k = 0; k < n; k++) for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
            if (i == 0 || j == 0 || k == 0 || i == n - 1 || j == n - 1 || k == n - 1) f[Idx(i, j, k)] = value(Node(i, j, k));
    }

    double AA(int p, D3 x, Span<double> buf)
    {
        HoleAbar(x, buf);
        if (Abar.Length == 6) for (var q = 0; q < 6; q++) buf[q] += Abar[q][p];
        double s = 0; for (var q = 0; q < 6; q++) s += (Pa[q] == Pb[q] ? 1 : 2) * buf[q] * buf[q];
        return s;
    }

    void SolveHamiltonian(CancellationToken ct, int iterations)
    {
        int n = Nb, N = n * n * n;
        var aa = new double[N]; var rt = new double[N]; var psi0 = new double[N];
        Parallel.For(0, n, k =>
        {
            Span<double> buf = stackalloc double[6];
            for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
            {
                var p = Idx(i, j, k); var x = Node(i, j, k);
                aa[p] = AA(p, x, buf); psi0[p] = Psi0(x); rt[p] = StarRho(x, out _, 1);
            }
        });
        var res = new double[N]; var c = new double[N]; var du = new double[N];
        var dv = Hb * Hb * Hb;
        for (var it = 0; it < iterations; it++)
        {
            ct.ThrowIfCancellationRequested();
            // monopole: u ≈ C/r with 4πC = ∫ (2π ψ⁻³ ρ̃ + ⅛ ψ⁻⁷ ĀĀ)
            double src = 0;
            for (var p = 0; p < N; p++) { var ps = psi0[p] + U[p]; src += 2 * Math.PI * Math.Pow(ps, -3) * rt[p] + .125 * Math.Pow(ps, -7) * aa[p]; }
            MonopoleC = src * dv / (4 * Math.PI);
            var C = MonopoleC;
            SetBoundary(U, x => C / Math.Max((x - Center).Length, 1e-9));
            Parallel.For(1, n - 1, k =>
            {
                for (var j = 1; j < n - 1; j++) for (var i = 1; i < n - 1; i++)
                {
                    var p = Idx(i, j, k); var ps = Math.Max(psi0[p] + U[p], 1e-6);
                    var lap = (U[p + 1] + U[p - 1] + U[p + n] + U[p - n] + U[p + n * n] + U[p - n * n] - 6 * U[p]) / (Hb * Hb);
                    var F = lap + 2 * Math.PI * Math.Pow(ps, -3) * rt[p] + .125 * Math.Pow(ps, -7) * aa[p];
                    res[p] = -F;
                    c[p] = 6 * Math.PI * Math.Pow(ps, -4) * rt[p] + .875 * Math.Pow(ps, -8) * aa[p];
                }
            });
            Array.Clear(du);
            Multigrid.Solve(du, res, c, n, Hb, 1e-10, ct, maxCycles: 6);
            double change = 0;
            for (var p = 0; p < N; p++) { U[p] += du[p]; change = Math.Max(change, Math.Abs(du[p])); }
            if (change < 1e-8) break;
        }
    }

    /// <summary>u (the regular part of ψ) at x: trilinear on the box, C/r outside it.</summary>
    public double SampleU(D3 x) => Sample(U, x, out var inside) is var v && inside ? v : MonopoleC / Math.Max((x - Center).Length, 1e-9);

    /// <summary>Ā_ij Ā^ij (flat metric) of holes and stars together at x.</summary>
    public double AbarSquared(D3 x)
    {
        Span<double> A = stackalloc double[6];
        TotalAbar(x, A);
        return A[0] * A[0] + A[3] * A[3] + A[5] * A[5] + 2 * (A[1] * A[1] + A[2] * A[2] + A[4] * A[4]);
    }

    public double Sample(double[] f, D3 x, out bool inside)
    {
        var q = (x - Lo) * (1 / Hb);
        inside = q.X >= 0 && q.Y >= 0 && q.Z >= 0 && q.X <= Nb - 1 && q.Y <= Nb - 1 && q.Z <= Nb - 1;
        if (!inside || f.Length == 0) return 0;
        int i = Math.Min((int)q.X, Nb - 2), j = Math.Min((int)q.Y, Nb - 2), k = Math.Min((int)q.Z, Nb - 2);
        double tx = q.X - i, ty = q.Y - j, tz = q.Z - k;
        double L(int a, int b, int c) => f[Idx(i + a, j + b, k + c)];
        double c00 = L(0, 0, 0) * (1 - tx) + L(1, 0, 0) * tx, c10 = L(0, 1, 0) * (1 - tx) + L(1, 1, 0) * tx;
        double c01 = L(0, 0, 1) * (1 - tx) + L(1, 0, 1) * tx, c11 = L(0, 1, 1) * (1 - tx) + L(1, 1, 1) * tx;
        return (c00 * (1 - ty) + c10 * ty) * (1 - tz) + (c01 * (1 - ty) + c11 * ty) * tz;
    }

    /// <summary>Total Ā^ij at x: the holes' Bowen–York terms and the stars' solved part (Bowen–York of their total
    /// momentum outside the box).</summary>
    public void TotalAbar(D3 x, Span<double> A)
    {
        HoleAbar(x, A);
        if (Abar.Length != 6) return;
        Sample(Abar[0], x, out var inside);
        if (inside) { for (var q = 0; q < 6; q++) A[q] += Sample(Abar[q], x, out _); }
        else
        {
            var cm = _stars.Aggregate(default(D3), (a, s) => a + s.X * s.Mass) * (1 / Math.Max(_stars.Sum(s => s.Mass), 1e-12));
            AddBY(x - cm, StarP, default, A);
        }
    }

    /// <summary>The star pressure needed for hydrostatic balance: Schwarzschild's interior solution for a ball of uniform
    /// energy density E0, mass M, radius R (compactness 2M/R &lt; 8/9; beyond that no pressure can hold it up).</summary>
    public static double TovPressure(double r, double R, double M, double E0, out bool collapses)
    {
        var C = 2 * M / R; collapses = C >= 8.0 / 9;
        C = Math.Min(C, .87);
        var x = Math.Min(r / R, 1);
        double a = Math.Sqrt(1 - C * x * x), b = Math.Sqrt(1 - C);
        return Math.Max(E0 * (a - b) / (3 * b - a), 0);
    }
}

/// <summary>Multigrid V-cycles for ∇²u − c u = f on a uniform cube with fixed (Dirichlet) boundary values.</summary>
internal static class Multigrid
{
    public static void Solve(double[] u, double[] f, double[]? c, int n, double h, double tol, CancellationToken ct, int maxCycles = 30)
    {
        var cc = c ?? new double[u.Length];
        var r0 = ResidualNorm(u, f, cc, n, h);
        for (var cyc = 0; cyc < maxCycles; cyc++)
        {
            ct.ThrowIfCancellationRequested();
            VCycle(u, f, cc, n, h);
            var r = ResidualNorm(u, f, cc, n, h);
            if (r < tol || r < 1e-7 * r0) break;
        }
    }

    static double ResidualNorm(double[] u, double[] f, double[] c, int n, double h)
    {
        var res = new double[u.Length]; Residual(u, f, c, n, h, res);
        double s = 0; foreach (var v in res) s = Math.Max(s, Math.Abs(v));
        return s;
    }

    static void Residual(double[] u, double[] f, double[] c, int n, double h, double[] r)
    {
        var ih2 = 1 / (h * h); var nn = n * n;
        Parallel.For(1, n - 1, k =>
        {
            for (var j = 1; j < n - 1; j++)
            {
                var p = (k * n + j) * n + 1;
                for (var i = 1; i < n - 1; i++, p++)
                    r[p] = f[p] - ((u[p + 1] + u[p - 1] + u[p + n] + u[p - n] + u[p + nn] + u[p - nn] - 6 * u[p]) * ih2 - c[p] * u[p]);
            }
        });
    }

    static void Smooth(double[] u, double[] f, double[] c, int n, double h, int sweeps)
    {
        var h2 = h * h; var nn = n * n;
        for (var s = 0; s < sweeps; s++)
            for (var color = 0; color < 2; color++)
            {
                var col = color;
                Parallel.For(1, n - 1, k =>
                {
                    for (var j = 1; j < n - 1; j++)
                    {
                        var i0 = 1 + ((j + k + col + 1) & 1);
                        var p = (k * n + j) * n + i0;
                        for (var i = i0; i < n - 1; i += 2, p += 2)
                            u[p] = (u[p + 1] + u[p - 1] + u[p + n] + u[p - n] + u[p + nn] + u[p - nn] - h2 * f[p]) / (6 + h2 * c[p]);
                    }
                });
            }
    }

    static void VCycle(double[] u, double[] f, double[] c, int n, double h)
    {
        if (n <= 5) { Smooth(u, f, c, n, h, 40); return; }
        Smooth(u, f, c, n, h, 3);
        var r = new double[u.Length]; Residual(u, f, c, n, h, r);
        int nc = (n - 1) / 2 + 1, ncc = nc * nc;
        var rc = new double[nc * ncc]; var cc = new double[nc * ncc]; var ec = new double[nc * ncc];
        var nn = n * n;
        Parallel.For(1, nc - 1, K =>
        {
            for (var J = 1; J < nc - 1; J++) for (var I = 1; I < nc - 1; I++)
            {
                int i = 2 * I, j = 2 * J, k = 2 * K, p = (k * n + j) * n + i;
                double s = 0, w = 0;
                for (var dz = -1; dz <= 1; dz++) for (var dy = -1; dy <= 1; dy++) for (var dx = -1; dx <= 1; dx++)
                {
                    var wt = (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1) * (dz == 0 ? 2 : 1);
                    s += wt * r[p + dx + dy * n + dz * nn]; w += wt;
                }
                var q = (K * nc + J) * nc + I;
                rc[q] = s / w; cc[q] = c[p];
            }
        });
        VCycle(ec, rc, cc, nc, 2 * h);
        Parallel.For(1, n - 1, k =>
        {
            for (var j = 1; j < n - 1; j++) for (var i = 1; i < n - 1; i++)
            {
                int I = i / 2, J = j / 2, K = k / 2;
                double fx = (i & 1) * .5, fy = (j & 1) * .5, fz = (k & 1) * .5;
                int I1 = Math.Min(I + 1, nc - 1), J1 = Math.Min(J + 1, nc - 1), K1 = Math.Min(K + 1, nc - 1);
                double E(int a, int b, int d) => ec[(d * nc + b) * nc + a];
                var v = ((E(I, J, K) * (1 - fx) + E(I1, J, K) * fx) * (1 - fy) + (E(I, J1, K) * (1 - fx) + E(I1, J1, K) * fx) * fy) * (1 - fz)
                      + ((E(I, J, K1) * (1 - fx) + E(I1, J, K1) * fx) * (1 - fy) + (E(I, J1, K1) * (1 - fx) + E(I1, J1, K1) * fx) * fy) * fz;
                u[(k * n + j) * n + i] += v;
            }
        });
        Smooth(u, f, c, n, h, 3);
    }
}
