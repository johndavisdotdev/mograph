using System.Runtime.InteropServices;

namespace Mograph.Controls.Preview.Relativity;

[StructLayout(LayoutKind.Sequential)]
struct TRU { public int nd, Nd, ns, Ns, nv, edges, pad0, pad1; }

[StructLayout(LayoutKind.Sequential)]
struct RLU { public int n, N, pad0, pad1; public float omega, mu, pad3, pad4; }

[StructLayout(LayoutKind.Sequential)]
struct JNU { public int count, nv, Nd, Ns, ns, hydro, phantom, pad; }

/// <summary>Runs the transfer kernel: fills one grid's nodes from another's by a TransferTable.</summary>
internal static unsafe class Transfer
{
    /// <summary>Queue a transfer of nv variables from src to dst in a batch (the table is made and uploaded here).</summary>
    public static void Run(MetalCompute M, MetalCompute.Batch bt, int nv, Box dst, GridMap? dstMap, nint dstBuf, Box src, GridMap? srcMap, nint srcBuf, TransferKind kind)
        => Run(bt, nv, dst, dstBuf, src, srcBuf, Table(M, dst, dstMap, src, srcMap, kind), kind == TransferKind.Edges);

    public static nint Table(MetalCompute M, Box dst, GridMap? dstMap, Box src, GridMap? srcMap, TransferKind kind)
    {
        var t = TransferTable.Make(dst, dstMap, src, srcMap, kind);
        var buf = M.Buffer(t.Length * 4L);
        t.AsSpan().CopyTo(new Span<float>(MetalCompute.Ptr<float>(buf), t.Length));
        return buf;
    }

    public static void Run(MetalCompute.Batch bt, int nv, Box dst, nint dstBuf, Box src, nint srcBuf, nint table, bool edgesOnly)
    {
        int nd = dst.N, ns = src.N;
        var u = new TRU { nd = nd, Nd = nd * nd * nd, ns = ns, Ns = ns * ns * ns, nv = nv, edges = edgesOnly ? 1 : 0 };
        bt.Run("transfer", (long)nd * nd * nd, u, dstBuf, srcBuf, table);
    }
}

/// <summary>One grid of the solver: a box, its state and work buffers, and the tables that tie it to its parent.</summary>
internal sealed unsafe class Grid
{
    public required Box Box; public GridMap? Map; public int N, N3, Parent = -1;
    public nint U, U0, T, K, Acc, Prim, Mat, Ham, MapBuf;
    /// <summary>EdgeTab fills this grid's edge nodes from its parent; CoverTab fills the parent's nodes under this grid.</summary>
    public nint EdgeTab, CoverTab;
    public NRU Uni; public float* u;

    public D3 Node(int i, int j, int k) => Map is { } m ? m.Center + new D3(m.X[i], m.X[j], m.X[k]) : Box.Origin + new D3(i, j, k) * Box.H;
    /// <summary>Volume of the cell around node (i, j, k).</summary>
    public double Cell(int i, int j, int k) => Map is { } m ? m.J[i] * m.J[j] * m.J[k] : Box.H * Box.H * Box.H;
    /// <summary>Fractional node index of x.</summary>
    public (double I, double J, double K) Index(D3 x)
    {
        if (Map is { } m) { var d = x - m.Center; return (m.Xi(d.X), m.Xi(d.Y), m.Xi(d.Z)); }
        var e = (x - Box.Origin) * (1 / Box.H); return (e.X, e.Y, e.Z);
    }
    /// <summary>Whether x is at least `margin` nodes inside every face.</summary>
    public bool Holds(D3 x, double margin = 3)
    {
        var (i, j, k) = Index(x); var hi = N - 1 - margin;
        return i >= margin && j >= margin && k >= margin && i <= hi && j <= hi && k <= hi;
    }
    /// <summary>Node spacing at x along the first axis.</summary>
    public double Spacing(D3 x) => Map is { } m ? m.J[Math.Clamp((int)m.Xi((x - m.Center).X), 0, N - 1)] : Box.H;
    public void Free(MetalCompute m) { foreach (var b in new[] { U, U0, T, K, Acc, Prim, Mat, Ham, MapBuf, EdgeTab, CoverTab }) m.Free(b); }
}

/// <summary>
/// The solver's grids and how they step together. Level 0 (stretched, with outgoing-wave edges) holds everything; each
/// refinement box is filled at its edge nodes from its parent, and its parent's nodes under it are overwritten from it.
/// All grids take the same time step (the finest grid's), so no interpolation in time is needed: at every Runge–Kutta
/// stage the grids are tied together (covered nodes, finest first; then edges, coarsest first) before the right-hand
/// sides are evaluated.
/// </summary>
internal sealed unsafe class GridSet
{
    public readonly MetalCompute M; public readonly List<Grid> Grids = []; public readonly bool Hydro; public readonly int Nv;
    /// <summary>Nodes a child's data must be inside the child before the parent takes it.</summary>
    public const int Inset = 6;
    static readonly float[] B0 = [1 / 6f, 1 / 3f, 1 / 3f, 1 / 6f], A1 = [.5f, .5f, 1f, 0f];

    readonly NRU _uni;
    IReadOnlyList<Centre> _laid = [];                     // the centres the present boxes were laid out for
    public int Regrids { get; private set; }

    readonly D3? _anchor;

    public GridSet(MetalCompute m, GridMap level0, IReadOnlyList<Box> boxes, NRU uni, bool hydro, int nv, IReadOnlyList<Centre>? centres = null, D3? anchor = null)
    {
        M = m; Hydro = hydro; Nv = nv; _laid = centres ?? []; _anchor = anchor;
        if (nv >= 32) uni.flags |= 32;                      // the phantom field's two variables are present
        _uni = uni;
        for (var i = 0; i < boxes.Count; i++) Grids.Add(Make(boxes[i], i == 0 ? level0 : null, uni, boxes[i].Parent >= 0 ? Grids[boxes[i].Parent] : null));
    }

    Grid Make(Box b, GridMap? map, NRU uni, Grid? parent)
    {
        int n = b.N, N = n * n * n; long bytes = (long)Nv * N * 4;
        var g = new Grid { Box = b, Map = map, N = n, N3 = N, Parent = b.Parent };
        g.U = M.Buffer(bytes); g.U0 = M.Buffer(bytes); g.T = M.Buffer(bytes); g.K = M.Buffer(bytes); g.Acc = M.Buffer(bytes);
        g.Prim = M.Buffer(Hydro ? 9L * N * 4 : 16); g.Mat = M.Buffer(Hydro ? 10L * N * 4 : 16); g.Ham = M.Buffer((long)N * 4);
        g.MapBuf = M.Buffer(3 * n * 16);                    // one table per axis: offset from the centre, 1/J, the second-derivative term, J
        var mp = MetalCompute.Ptr<float>(g.MapBuf);
        for (var a = 0; a < 3; a++)
            for (var i = 0; i < n; i++)
            {
                var o = 4 * (a * n + i);
                if (map is not null) { mp[o] = (float)map.X[i]; mp[o + 1] = (float)(1 / map.J[i]); mp[o + 2] = (float)map.C2[i]; mp[o + 3] = (float)map.J[i]; }
                else { mp[o] = (float)(b.Origin[a] + i * b.H); mp[o + 1] = (float)(1 / b.H); mp[o + 2] = 0; mp[o + 3] = (float)b.H; }
            }
        g.u = MetalCompute.Ptr<float>(g.U);
        g.Uni = uni; g.Uni.n = n; g.Uni.N = N;
        if (parent is { } p)
        {
            g.Uni.flags |= 8;
            g.EdgeTab = Transfer.Table(M, b, null, p.Box, p.Map, TransferKind.Edges);
            g.CoverTab = Transfer.Table(M, p.Box, p.Map, b, null, TransferKind.Covered);
        }
        return g;
    }

    /// <summary>
    /// Move the boxes to where the bodies are now. Nothing happens until a body is 4 parent cells (8 of its finest) from
    /// where its boxes were laid out, or the set of bodies changes. Boxes that come out the same are kept; a new box is
    /// filled from its parent everywhere, then from the old boxes of its level wherever they held data.
    /// </summary>
    public bool Regrid(IReadOnlyList<Centre> centres, int boxN, int maxLevels, long maxBytesPerVar, List<string> notes)
    {
        var moved = centres.Count != _laid.Count;
        for (var i = 0; i < centres.Count && !moved; i++)
        {
            var d = centres[i].X - _laid[i].X; var far = Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)));
            moved = far > 8 * (Finest(_laid[i].X) ?? Grids[0]).Box.H || centres[i].Spacing != _laid[i].Spacing || centres[i].Reach != _laid[i].Reach;
        }
        if (!moved) return false;
        _laid = [.. centres];
        var said = new List<string>();
        var boxes = GridLayout.Make(Grids[0].Map!, centres, boxN, maxLevels, maxBytesPerVar, said, _anchor);
        foreach (var x in said) if (!notes.Contains(x)) notes.Add(x);
        static bool Same(Box a, Box b) => a.Level == b.Level && a.N == b.N && (a.Origin - b.Origin).Length < 1e-9 * a.H;
        var old = Grids.ToList(); var kept = new Dictionary<Grid, int>(); var fresh = new List<Grid>();
        var next = new List<Grid> { old[0] }; kept[old[0]] = 0;
        for (var i = 1; i < boxes.Count; i++)
        {
            var b = boxes[i]; var parent = next[b.Parent];
            var same = old.FirstOrDefault(o => o.Parent >= 0 && !kept.ContainsKey(o) && Same(o.Box, b) && kept.TryGetValue(old[o.Parent], out var pi) && pi == b.Parent);
            if (same is not null) { same.Box = b; kept[same] = i; next.Add(same); continue; }
            var g = Make(b, null, _uni, parent); fresh.Add(g); next.Add(g);
        }
        if (fresh.Count == 0 && next.Count == old.Count) return false;       // the same boxes
        foreach (var (g, i) in kept) g.Parent = i == 0 ? -1 : boxes[i].Parent;
        var temp = new List<nint>();
        var bt = M.Begin();
        foreach (var g in fresh)                                              // coarsest first: a new box's parent is ready before it
        {
            var p = next[g.Parent];
            var all = Transfer.Table(M, g.Box, null, p.Box, p.Map, TransferKind.All); temp.Add(all);
            Transfer.Run(bt, Nv, g.Box, g.U, p.Box, p.U, all, false);
            foreach (var o in old.Where(o => o.Box.Level == g.Box.Level))
            {
                var t = Transfer.Table(M, g.Box, null, o.Box, null, TransferKind.All); temp.Add(t);
                Transfer.Run(bt, Nv, g.Box, g.U, o.Box, o.U, t, false);
            }
        }
        Grids.Clear(); Grids.AddRange(next);
        if (Atlas is not null) SetAtlas(Atlas);                               // the joins' tables name grids and nodes
        if (Grids.Count > 1 || Atlas is not null) Sync(bt, g => g.U);
        if (Hydro) foreach (var g in fresh) bt.Run("hydro_c2p", g.N3, g.Uni, g.U, g.Prim, g.Mat);
        bt.Commit();
        foreach (var t in temp) M.Free(t);
        foreach (var o in old.Where(o => !kept.ContainsKey(o))) o.Free(M);
        Regrids++;
        return true;
    }

    /// <summary>Tie the grids together in the buffers `buf` picks: parents take their children's interiors (finest
    /// first), then boxes take their edges from their parents (coarsest first).</summary>
    /// <summary>The wormholes' joins (null: none), and the tables that fill the nodes inside the mouths' balls.</summary>
    public Atlas? Atlas { get; private set; }
    List<JoinTable.Group> _joins = []; List<JoinTable.Held> _holds = [], _insides = [];
    /// <summary>How many times the joins are applied each time the grids are tied: each pass closes in on the values
    /// at which the two mouths' fills agree, if the cuts are set so that they read each other (AIn = A). With the usual
    /// cuts the fill is explicit and one pass is exact.</summary>
    public int JoinPasses { get; set; } = 1;
    nint _soft, _mouths;
    /// <summary>The mouths as the evolution kernel wants them (for the shift's driver near a mouth): count, then centre,
    /// join radius a and ln(a/a_in) for each.</summary>
    public nint Mouths { get { if (_mouths == 0) { _mouths = M.Buffer(4 * 41); MetalCompute.Ptr<float>(_mouths)[0] = 0; } return _mouths; } }
    nint Soft { get { if (_soft == 0) { _soft = M.Buffer(4 * 33); MetalCompute.Ptr<float>(_soft)[0] = 0; } return _soft; } }
    /// <summary>Where the joins fill by linear interpolation: within each radius of each point (black holes' centres
    /// near a mouth, and their images through it). At most 8; set between batches.</summary>
    public void SetSoftPoints(IReadOnlyList<(D3 X, double R)> points)
    {
        var f = MetalCompute.Ptr<float>(Soft); var n = Math.Min(points.Count, 8); f[0] = n;
        for (var i = 0; i < n; i++) { f[1 + 4 * i] = (float)points[i].X.X; f[2 + 4 * i] = (float)points[i].X.Y; f[3 + 4 * i] = (float)points[i].X.Z; f[4 + 4 * i] = (float)points[i].R; }
    }

    /// <summary>Set or move the joins: the tables are made again for the present grids and mouths.</summary>
    public void SetAtlas(Atlas? atlas)
    {
        foreach (var j in _joins) M.Free(j.Table);
        foreach (var h in _holds) M.Free(h.List);
        foreach (var h in _insides) M.Free(h.List);
        _joins = []; _holds = []; _insides = []; Atlas = atlas;
        var mo = MetalCompute.Ptr<float>(Mouths); var nm = Math.Min(atlas?.Mouths.Count ?? 0, 8); mo[0] = nm;
        for (var i = 0; i < nm; i++)
        {
            var c = atlas!.Mouths[i];
            mo[1 + 5 * i] = (float)c.C.X; mo[2 + 5 * i] = (float)c.C.Y; mo[3 + 5 * i] = (float)c.C.Z; mo[4 + 5 * i] = (float)c.A; mo[5 + 5 * i] = atlas.IsSevered(i) ? -1e9f : (float)Math.Log(c.A / c.AIn);
        }
        if (atlas is not null) (_joins, _holds, _insides) = JoinTable.Make(this, atlas);
    }

    /// <summary>Fill the nodes inside the mouths' balls from the other mouth's surroundings.</summary>
    /// <summary>After a closing join (and before the atlas is set again): the few nodes the last fill could not reach
    /// (a mouth's very centre, and nodes whose far side lies off the grids) take the values of the nearest filled node
    /// along +x. They are deep inside a horizon; only smoothness matters.</summary>
    public unsafe void PatchHeld()
    {
        foreach (var h in _holds)
        {
            var g = Grids[h.Grid]; var list = new Span<int>(MetalCompute.Ptr<int>(h.List), h.Count); var set = new HashSet<int>(list.ToArray());
            foreach (var p in list)
            {
                var q = p; var i = p % g.N; while (set.Contains(q) && i < g.N - 1) { q++; i++; }
                if (set.Contains(q)) { q = p; i = p % g.N; while (set.Contains(q) && i > 0) { q--; i--; } }
                if (q == p || set.Contains(q)) continue;
                for (var v = 0; v < Nv; v++) g.u[(long)v * g.N3 + p] = g.u[(long)v * g.N3 + q];
            }
        }
    }

    public void Join(MetalCompute.Batch bt, Func<Grid, nint> buf)
    {
        for (var pass = 0; pass < JoinPasses; pass++)
        foreach (var j in _joins)
        {
            Grid d = Grids[j.Dst], s = Grids[j.Src];
            bt.Run("join", j.Count, new JNU { count = j.Count, nv = Nv, Nd = d.N3, Ns = s.N3, ns = s.N, hydro = Hydro ? 1 : 0, phantom = Nv >= 32 ? 1 : 0 }, buf(d), buf(s), j.Table, Soft);
        }
        foreach (var h in _holds) bt.Run("hold", h.Count, new JNU { count = h.Count, nv = Nv, Nd = Grids[h.Grid].N3 }, buf(Grids[h.Grid]), h.List);
    }

    public void Sync(MetalCompute.Batch bt, Func<Grid, nint> buf)
    {
        if (Atlas is not null) Join(bt, buf);
        for (var i = Grids.Count - 1; i >= 1; i--) { var g = Grids[i]; var p = Grids[g.Parent]; Transfer.Run(bt, Nv, p.Box, buf(p), g.Box, buf(g), g.CoverTab, false); }
        for (var i = 1; i < Grids.Count; i++) { var g = Grids[i]; var p = Grids[g.Parent]; Transfer.Run(bt, Nv, g.Box, buf(g), p.Box, buf(p), g.EdgeTab, true); }
    }

    /// <summary>Queue `count` time steps (classical Runge–Kutta, all grids together).</summary>
    public void Step(MetalCompute.Batch bt, int count)
    {
        for (var s = 0; s < count; s++)
        {
            foreach (var g in Grids) { bt.Run("copy_buf", (long)Nv * g.N3, g.Uni, g.U, g.U0); bt.Run("copy_buf", (long)Nv * g.N3, g.Uni, g.U, g.Acc); }
            for (var st = 0; st < 4; st++)
            {
                if (st > 0 && (Grids.Count > 1 || Atlas is not null)) Sync(bt, g => g.T);
                foreach (var g in Grids)
                {
                    var cur = st == 0 ? g.U : g.T;
                    if (Hydro && st > 0) bt.Run("hydro_c2p", g.N3, g.Uni, cur, g.Prim, g.Mat);
                    bt.Run("bssn_rhs", g.N3, g.Uni, cur, g.K, g.MapBuf, g.Mat, g.Ham, Mouths);
                    if (Hydro) bt.Run("hydro_rhs", g.N3, g.Uni, cur, g.Prim, g.Mat, g.K, g.MapBuf);
                    foreach (var h in _insides) if (Grids[h.Grid] == g) bt.Run("zero_nodes", h.Count, new JNU { count = h.Count, nv = Nv, Nd = g.N3 }, g.K, h.List);
                    var us = g.Uni; us.a = A1[st]; us.b = B0[st];
                    bt.Run("rk_update", (long)Nv * g.N3, us, g.K, g.U0, g.T, g.Acc);
                }
            }
            foreach (var g in Grids) bt.Run("copy_buf", (long)Nv * g.N3, g.Uni, g.Acc, g.U);
            if (Grids.Count > 1 || Atlas is not null) Sync(bt, g => g.U);
            foreach (var g in Grids)
            {
                bt.Run("enforce", g.N3, g.Uni, g.U);
                if (Hydro) bt.Run("hydro_c2p", g.N3, g.Uni, g.U, g.Prim, g.Mat);
            }
        }
    }

    /// <summary>The finest grid holding x at least `margin` nodes inside its faces (null: outside every grid).</summary>
    public Grid? Finest(D3 x, double margin = 3)
    {
        for (var i = Grids.Count - 1; i >= 0; i--) if (Grids[i].Holds(x, margin)) return Grids[i];
        return null;
    }

    /// <summary>The finest uniform grid holding the whole cube of half-width r about c (null: none does). A mouth's
    /// grid: the joins are laid out on it and on every finer grid that reaches into the mouth.</summary>
    public Grid? Holding(D3 c, double r)
    {
        for (var i = Grids.Count - 1; i >= 0; i--)
        {
            var g = Grids[i]; if (g.Map is not null) continue;
            var all = true;
            for (var q = 0; q < 8 && all; q++) all = g.Holds(c + new D3((q & 1) == 0 ? -r : r, (q & 2) == 0 ? -r : r, (q & 4) == 0 ? -r : r), 3);
            if (all) return g;
        }
        return null;
    }

    /// <summary>Whether a finer grid has the say at x (so grid `index`'s value there is a copy).</summary>
    public bool Covered(int index, D3 x)
    {
        for (var i = index + 1; i < Grids.Count; i++) if (Grids[i].Parent == index && Grids[i].Holds(x, Inset)) return true;
        return false;
    }

    /// <summary>The Hamiltonian constraint, rms over the nodes `within` picks (given the node's place and its offset from
    /// level 0's centre) that `skip` does not exclude, each point counted on the finest grid that has the say there. With one grid every node
    /// counts the same; with several, by its cell's volume.</summary>
    public double HamNorm(Func<D3, D3, bool> within, Func<D3, bool> skip)
    {
        var bt = M.Begin();
        foreach (var g in Grids) { var us = g.Uni; us.flags = (g.Uni.flags & (8 | 32 | 64)) | 1; bt.Run("bssn_rhs", g.N3, us, g.U, g.K, g.MapBuf, g.Mat, g.Ham, Mouths); }
        bt.Commit();
        var c = Grids[0].Map!.Center; var byVolume = Grids.Count > 1;
        double s = 0, w = 0;
        for (var gi = 0; gi < Grids.Count; gi++)
        {
            var g = Grids[gi]; int n = g.N; var hp = MetalCompute.Ptr<float>(g.Ham);
            double s0 = s, w0 = w, worst = 0; D3 at = default;
            for (var k = 3; k < n - 3; k++) for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
            {
                var x = g.Node(i, j, k);
                if (!within(x, x - c)) continue;
                if (byVolume && Covered(gi, x)) continue;
                if (skip(x)) continue;
                var v = hp[(k * n + j) * n + i]; if (!float.IsFinite(v)) return double.NaN;
                var q = byVolume ? g.Cell(i, j, k) : 1;
                s += q * v * v; w += q;
                if (Math.Abs(v) > worst) { worst = Math.Abs(v); at = x; }
            }
            if (SolvedSpacetime.Debug && byVolume)
                Console.Error.WriteLine($"[dbg] constraint on level {g.Box.Level} ({n}³): rms {Math.Sqrt((s - s0) / Math.Max(w - w0, 1e-300)):0.0e0} over volume {w - w0:0.#}, worst {worst:0.0e0} at ({at.X:0.00}, {at.Y:0.00}, {at.Z:0.00})");
        }
        return Math.Sqrt(s / Math.Max(w, 1e-300));
    }

    /// <summary>
    /// The regular part u of the starting conformal factor, solved on the grids themselves: the CPU solve's u (one
    /// uniform box, blind to sources outside it) is the first guess; sampling it onto grids of other spacings leaves a
    /// constraint error that this removes. A damped wave in a made-up time, each node with its own step (Jacobi sweeps
    /// with momentum), the step passed between grids along with u. Returns u per grid, and the residual's rms within
    /// `reach` of level 0's centre before and after. If a momentum does not settle, a smaller one is tried from the
    /// first guess again (0 is plain smoothing, which cannot grow).
    /// </summary>
    public (float[][] U, double Before, double After, int Sweeps) RelaxStartingData(InitialData id, Func<D3, D3, bool> within, CancellationToken ct, int maxSweeps = 2000)
    {
        var w = new nint[Grids.Count]; var st = new nint[Grids.Count]; var uni = new RLU[Grids.Count];
        for (var gi = 0; gi < Grids.Count; gi++)
        {
            var g = Grids[gi]; int n = g.N, N = g.N3;
            w[gi] = M.Buffer(3L * N * 4); st[gi] = M.Buffer(3L * N * 4);
            float* wp = MetalCompute.Ptr<float>(w[gi]), sp = MetalCompute.Ptr<float>(st[gi]);
            Parallel.For(0, n, k =>
            {
                for (var j = 0; j < n; j++) for (var i = 0; i < n; i++)
                {
                    var p = (k * n + j) * n + i; var x = g.Node(i, j, k);
                    wp[p] = (float)id.SampleU(x); wp[N + p] = 0; wp[2 * N + p] = 0;
                    sp[p] = (float)Math.Min(id.Psi0(x), 1e30); sp[N + p] = (float)Math.Min(id.AbarSquared(x), 1e30); sp[2 * N + p] = (float)id.StarRho(x, out _, 1);
                }
            });
            uni[gi] = new RLU { n = n, N = N, omega = .7f };
        }
        var c0 = Grids[0].Map!.Center;
        double Residual()
        {
            double s = 0, vol = 0;
            for (var gi = 0; gi < Grids.Count; gi++)
            {
                var g = Grids[gi]; int n = g.N; var r = MetalCompute.Ptr<float>(w[gi]) + 2L * g.N3;
                double s0 = s, v0 = vol, worst = 0; D3 at = default;
                for (var k = 3; k < n - 3; k++) for (var j = 3; j < n - 3; j++) for (var i = 3; i < n - 3; i++)
                {
                    var x = g.Node(i, j, k); var d = x - c0;
                    if (!within(x, d)) continue;
                    if (Grids.Count > 1 && Covered(gi, x)) continue;
                    var q = g.Cell(i, j, k); double v = r[(k * n + j) * n + i];
                    s += q * v * v; vol += q;
                    if (Math.Abs(v) > worst) { worst = Math.Abs(v); at = x; }
                }
                if (SolvedSpacetime.Debug) Console.Error.WriteLine($"[dbg]   level {g.Box.Level}: residual {Math.Sqrt((s - s0) / Math.Max(vol - v0, 1e-300)):0.0e0}, worst {worst:0.0e0} at ({at.X:0.00}, {at.Y:0.00}, {at.Z:0.00})");
            }
            return Math.Sqrt(s / Math.Max(vol, 1e-300));
        }
        void Sweep(MetalCompute.Batch bt, bool move)
        {
            for (var gi = 0; gi < Grids.Count; gi++) bt.Run("relax_res", Grids[gi].N3, uni[gi], w[gi], st[gi], Grids[gi].MapBuf);
            if (!move) return;
            for (var gi = 0; gi < Grids.Count; gi++) bt.Run("relax_add", Grids[gi].N3, uni[gi], w[gi]);
            for (var i = Grids.Count - 1; i >= 1; i--) { var g = Grids[i]; var p = Grids[g.Parent]; Transfer.Run(bt, 2, p.Box, w[g.Parent], g.Box, w[i], g.CoverTab, false); }
            for (var i = 1; i < Grids.Count; i++) { var g = Grids[i]; var p = Grids[g.Parent]; Transfer.Run(bt, 1, g.Box, w[i], p.Box, w[g.Parent], g.EdgeTab, true); }
        }
        { var bt = M.Begin(); Sweep(bt, false); bt.Commit(); }
        double before = Residual(), after = before; var sweeps = 0;
        if (before > 0)
        {
            // the first guess, to start over from
            var first = new float[Grids.Count][];
            for (var gi = 0; gi < Grids.Count; gi++) { first[gi] = new float[Grids[gi].N3]; new ReadOnlySpan<float>(MetalCompute.Ptr<float>(w[gi]), Grids[gi].N3).CopyTo(first[gi]); }
            const int chunk = 50;
            foreach (var (mu, most) in new[] { (.9f, maxSweeps), (.5f, maxSweeps / 4), (0f, 50) })
            {
                for (var gi = 0; gi < Grids.Count; gi++)
                {
                    uni[gi].mu = mu; var wp = MetalCompute.Ptr<float>(w[gi]);
                    first[gi].AsSpan().CopyTo(new Span<float>(wp, Grids[gi].N3)); new Span<float>(wp + Grids[gi].N3, Grids[gi].N3).Clear();
                }
                double best = before, last = before; var settled = true; sweeps = 0; after = before;
                while (sweeps < most)
                {
                    ct.ThrowIfCancellationRequested();
                    var bt = M.Begin(); for (var i = 0; i < chunk; i++) Sweep(bt, true); Sweep(bt, false); bt.Commit();
                    sweeps += chunk; after = Residual();
                    if (SolvedSpacetime.Debug) Console.Error.WriteLine($"[dbg] starting data (momentum {mu}): residual {after:0.00e0} after {sweeps} sweeps");
                    if (!double.IsFinite(after) || after > 4 * best) { settled = false; break; }
                    best = Math.Min(best, after);
                    if (after < 2e-2 * before || (sweeps >= 6 * chunk && after > .98 * last)) break;
                    last = after;
                }
                if (settled && after <= before) break;
                after = double.NaN;
            }
        }
        var result = new float[Grids.Count][];
        for (var gi = 0; gi < Grids.Count; gi++) { result[gi] = new float[Grids[gi].N3]; new ReadOnlySpan<float>(MetalCompute.Ptr<float>(w[gi]), Grids[gi].N3).CopyTo(result[gi]); }
        return (result, before, after, sweeps);
    }
}
