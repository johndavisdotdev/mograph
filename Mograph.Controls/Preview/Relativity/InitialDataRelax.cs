namespace Mograph.Controls.Preview.Relativity;

/// <summary>
/// Starting data for a space with wormholes, relaxed on the solver's own grids with its own joins: the conformal factor
/// ψ = ψ_p + u and the phantom field φ together, for mouths at rest (Π = 0) and K_ij from the holes only:
///   ∇²u = π|∂φ|²ψ − ⅛ Ā_ijĀ^ij ψ⁻⁷ − 2π ρ̃ ψ⁻³,   ∇·(ψ²∇φ) = 0,
/// with ψ(x) = (a/ρ) ψ(T x) and φ(x) = φ(T x) ∓ P at the joined nodes. P (Atlas.Period) is what fixes the solution:
/// it is the Ellis field's total change, and with it a lone wormhole comes out as the Ellis wormhole of radius b = 2a.
/// The field's gradient enters the first equation with the sign that makes it well-posed (a maximum principle holds).
/// </summary>
internal static unsafe class WormholeData
{
    /// <summary>The Ellis field about one mouth as a function of conformal radius (→ 0 far away, −P/2 at the join).</summary>
    public static double EllisPhi(double rho, double a) => (Math.Atan((rho - a * a / rho) / (2 * a)) - Math.PI / 2) / Math.Sqrt(4 * Math.PI);

    /// <summary>The first guess: Ellis conformal factors and fields about every mouth, added up.</summary>
    public static (double U, double Phi) Seed(Atlas at, D3 x)
    {
        double s = 0, f = 0;
        foreach (var m in at.Mouths)
        {
            var rho = Math.Max((x - m.C).Length, .25 * m.A);
            s += m.A * m.A / (rho * rho);
            f += (m.Side == 0 ? 1 : -1) * EllisPhi(rho, m.A);
        }
        return (Math.Sqrt(1 + s) - 1, f);
    }

    /// <summary>
    /// The period of each wormhole's field for which the first guess closes up across its join: minus the mean, over
    /// mouth A's join sphere, of φ_seed(x) − φ_seed(T x). (The Ellis period plus twice the other mouth's far field.)
    /// </summary>
    public static double[] SeedPeriods(Atlas at)
    {
        var p = new double[at.Mouths.Count / 2];
        for (var w = 0; w < p.Length; w++)
        {
            var m = at.Mouths[2 * w]; double sum = 0; var n = 0;
            for (var i = 0; i < 8; i++) for (var j = 0; j < 16; j++)
            {
                double ct = -1 + (i + .5) / 4, st = Math.Sqrt(1 - ct * ct), ph = 2 * Math.PI * (j + .5) / 16;
                // a hair outside the sphere on A's side, so that the seed's own clamp inside the ball plays no part
                var x = m.C + new D3(st * Math.Cos(ph), st * Math.Sin(ph), ct) * (m.A * 1.0000001);
                sum += Seed(at, x).Phi - Seed(at, at.Map(2 * w, x)).Phi; n++;
            }
            p[w] = -sum / n;
        }
        return p;
    }

    public sealed record Result(float[][] U, float[][] Phi, double Before, double After, int Sweeps, double Momentum);

    /// <summary>
    /// Relax u and φ. psiP: the holes' part of ψ (1 + Σ m/2r) and its gradient; abar2: Ā_ijĀ^ij of the holes' momenta
    /// and spins (with their images through the mouths); rho: the stars' conformal density; seedExtra: added to the
    /// first guess of u; within: where the residual is measured. The residual is the rms of both equations' residuals.
    /// Sets the atlas's periods (SeedPeriods) first.
    /// </summary>
    public static Result Relax(GridSet gs, Atlas at, Func<D3, double> psiP, Func<D3, D3> gradPsiP, Func<D3, double> abar2,
        Func<D3, double> rho, Func<D3, double>? seedExtra, Func<D3, bool> within, CancellationToken ct, int maxSweeps = 4000)
    {
        var M = gs.M; var grids = gs.Grids;
        var w = new nint[grids.Count]; var st = new nint[grids.Count]; var uni = new RLU[grids.Count];
        SeedPeriods(at).CopyTo(at.Periods, 0);
        var (joins, holds, insides) = JoinTable.Make(gs, at);
        try
        {
            for (var gi = 0; gi < grids.Count; gi++)
            {
                var g = grids[gi]; int n = g.N; long N = g.N3;
                w[gi] = M.Buffer(6 * N * 4); st[gi] = M.Buffer(6 * N * 4);
                float* wp = MetalCompute.Ptr<float>(w[gi]), sp = MetalCompute.Ptr<float>(st[gi]);
                Parallel.For(0, n, k =>
                {
                    for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
                    {
                        long p = ((long)k * n + j) * n + i; var x = g.Node(i, j, k);
                        var (u, f) = Seed(at, x); var gp = gradPsiP(x);
                        wp[p] = (float)(u + (seedExtra?.Invoke(x) ?? 0)); wp[N + p] = (float)f; for (var v = 2; v < 6; v++) wp[v * N + p] = 0;
                        sp[p] = (float)Math.Min(psiP(x), 1e30); sp[N + p] = (float)Math.Min(abar2(x), 1e30); sp[2 * N + p] = (float)rho(x);
                        sp[3 * N + p] = (float)Math.Clamp(gp.X, -1e30, 1e30); sp[4 * N + p] = (float)Math.Clamp(gp.Y, -1e30, 1e30); sp[5 * N + p] = (float)Math.Clamp(gp.Z, -1e30, 1e30);
                    }
                });
                uni[gi] = new RLU { n = n, N = (int)N, omega = .7f, mu = .9f };
            }
            void Tie(MetalCompute.Batch bt)
            {
                foreach (var j in joins)
                    bt.Run("wh_join", j.Count, new JNU { count = j.Count, Nd = grids[j.Dst].N3, Ns = grids[j.Src].N3, ns = grids[j.Src].N }, w[j.Dst], w[j.Src], st[j.Dst], st[j.Src], j.Table);
                for (var i = grids.Count - 1; i >= 1; i--) { var g = grids[i]; var p = grids[g.Parent]; Transfer.Run(bt, 4, p.Box, w[g.Parent], g.Box, w[i], g.CoverTab, false); }
                for (var i = 1; i < grids.Count; i++) { var g = grids[i]; var p = grids[g.Parent]; Transfer.Run(bt, 2, g.Box, w[i], p.Box, w[g.Parent], g.EdgeTab, true); }
            }
            void Sweep(MetalCompute.Batch bt, bool move)
            {
                for (var gi = 0; gi < grids.Count; gi++) bt.Run("wh_res", grids[gi].N3, uni[gi], w[gi], st[gi], grids[gi].MapBuf);
                if (!move) return;
                // no step inside the mouths: those nodes are the joins' to set, and the other mouth's joins read them
                foreach (var h in insides) bt.Run("zero_nodes", h.Count, new JNU { count = h.Count, nv = 2, Nd = grids[h.Grid].N3, pad = 2 }, w[h.Grid], h.List);
                for (var gi = 0; gi < grids.Count; gi++) bt.Run("wh_add", 2L * grids[gi].N3, uni[gi], w[gi]);
                Tie(bt);
            }
            double Residual()
            {
                double s = 0, vol = 0;
                for (var gi = 0; gi < grids.Count; gi++)
                {
                    var g = grids[gi]; int n = g.N; long N = g.N3; var r = MetalCompute.Ptr<float>(w[gi]);
                    double wu = 0, wf = 0; D3 xu = default, xf = default;
                    for (var k = 3; k < n - 3; k++) for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
                    {
                        var x = g.Node(i, j, k);
                        if (!within(x) || at.InsideAIn(x) >= 0 || gs.Covered(gi, x)) continue;
                        long p = ((long)k * n + j) * n + i; var q = g.Cell(i, j, k); double a = r[4 * N + p], b = r[5 * N + p];
                        s += q * (a * a + b * b); vol += q;
                        if (Math.Abs(a) > wu) { wu = Math.Abs(a); xu = x; }
                        if (Math.Abs(b) > wf) { wf = Math.Abs(b); xf = x; }
                    }
                    if (SolvedSpacetime.Debug && wu + wf > 0) Console.Error.WriteLine($"[dbg]   level {g.Box.Level}: worst ψ residual {wu:0.0e0} at ρ = {at.Mouths.Min(m => (xu - m.C).Length):0.000}, worst φ residual {wf:0.0e0} at ρ = {at.Mouths.Min(m => (xf - m.C).Length):0.000}");
                }
                return Math.Sqrt(s / Math.Max(vol, 1e-300));
            }
            { var bt = M.Begin(); Tie(bt); Sweep(bt, false); bt.Commit(); }
            double before = Residual(), after = before; var sweeps = 0; double used = 0;
            var first = new float[grids.Count][];
            for (var gi = 0; gi < grids.Count; gi++) { first[gi] = new float[2 * grids[gi].N3]; new ReadOnlySpan<float>(MetalCompute.Ptr<float>(w[gi]), first[gi].Length).CopyTo(first[gi]); }
            const int chunk = 50;
            foreach (var (mu, most) in new[] { (.9f, maxSweeps), (.5f, maxSweeps / 2), (0f, 100) })
            {
                for (var gi = 0; gi < grids.Count; gi++)
                {
                    uni[gi].mu = mu; var wp = MetalCompute.Ptr<float>(w[gi]); long N = grids[gi].N3;
                    first[gi].AsSpan().CopyTo(new Span<float>(wp, first[gi].Length)); new Span<float>(wp + 2 * N, (int)(2 * N)).Clear();
                }
                double best = before, last = before; var settled = true; sweeps = 0; after = before; used = mu;
                while (sweeps < most)
                {
                    ct.ThrowIfCancellationRequested();
                    var bt = M.Begin(); for (var i = 0; i < chunk; i++) Sweep(bt, true); Sweep(bt, false); bt.Commit();
                    sweeps += chunk; after = Residual();
                    if (SolvedSpacetime.Debug) Console.Error.WriteLine($"[dbg] wormhole starting data (momentum {mu}): residual {after:0.00e0} after {sweeps} sweeps");
                    if (!double.IsFinite(after) || after > 4 * best) { settled = false; break; }
                    best = Math.Min(best, after);
                    if (after < 1e-3 * before || after < 2e-6 || (sweeps >= 6 * chunk && after > .98 * last)) break;
                    last = after;
                }
                if (settled && after <= before) break;
                after = double.NaN;
            }
            var ur = new float[grids.Count][]; var fr = new float[grids.Count][];
            for (var gi = 0; gi < grids.Count; gi++)
            {
                var N = grids[gi].N3; ur[gi] = new float[N]; fr[gi] = new float[N];
                new ReadOnlySpan<float>(MetalCompute.Ptr<float>(w[gi]), N).CopyTo(ur[gi]);
                new ReadOnlySpan<float>(MetalCompute.Ptr<float>(w[gi]) + N, N).CopyTo(fr[gi]);
            }
            return new Result(ur, fr, before, after, sweeps, used);
        }
        finally
        {
            foreach (var b in w) M.Free(b);
            foreach (var b in st) M.Free(b);
            foreach (var j in joins) M.Free(j.Table);
            foreach (var h in holds) M.Free(h.List);
            foreach (var h in insides) M.Free(h.List);
        }
    }
}
