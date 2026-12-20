namespace Mograph.Controls.Preview.Relativity;

/// <summary>
/// One mouth of a solved wormhole: the ball cut out of the outer chart. C: centre, V: its velocity (solver units),
/// Ex/Ey/Ez: the mouth's frame, A: the conformal radius of the join sphere (b/2), AIn: the radius down to which
/// nodes are evolved (below it they are filled from the other mouth), Depth: how far below AIn nodes are filled.
/// AIn is 4 cells inside A, so that a filled node's donors, and their stencils, are all nodes the other mouth's chart
/// evolves outside its own sphere: the fill is explicit. Each chart therefore also evolves a strip of the other's side
/// (AIn ≤ ρ &lt; A), squeezed by the inversion. Two things were tried and measured before settling on this:
/// with no strip (AIn = A) filled nodes read each other, and that iteration, with a six-point rule, grows grid-scale
/// ripples once the throat is moving (Γ̃ swinging ±40 at the sphere); and with the strip but nothing more, a black
/// hole's image in the strip has too few cells, stalls there, and wrecks the throat after the hole has gone through.
/// Hence <see cref="Atlas.Bulges"/>: near a black hole the cut bends so that neither the hole nor its image is ever
/// in a strip.
/// </summary>
public readonly record struct MouthCut(D3 C, D3 V, D3 Ex, D3 Ey, D3 Ez, double A, double AIn, double Depth, int Wormhole, int Side)
{
    /// <summary>The largest radius, about the other mouth, that this mouth's filled nodes read from.</summary>
    public double DonorReach => A * A / (AIn - Depth);
    public D3 Local(D3 v) => new(D3.Dot(v, Ex), D3.Dot(v, Ey), D3.Dot(v, Ez));
    public D3 World(D3 v) => Ex * v.X + Ey * v.Y + Ez * v.Z;
}

/// <summary>
/// Space with wormholes as the solver holds it: the outer Cartesian chart minus a ball around every mouth, the
/// surroundings of a wormhole's two balls identified by an inversion in the join sphere composed with the antipodal
/// map (the engine tier's join: point to opposite point in the mouths' frames):
///   T(x) = c_o + F_o ( −(a²/ρ²) F_mᵀ (x − c_m) ),  ρ = |x − c_m|.
/// T is conformal (factor Ω = a²/ρ²), keeps orientation, and with the mouths exchanged is its own inverse.
/// </summary>
public sealed class Atlas
{
    /// <summary>What φ gains going once round a wormhole's handle: the Ellis field's total change, π/√(4π).</summary>
    public const double Period = 0.886226925452758014;
    public IReadOnlyList<MouthCut> Mouths { get; }
    /// <summary>Per wormhole, what φ gains going once round its handle. A lone wormhole between two spaces has
    /// <see cref="Period"/>; with both mouths in one space each mouth's field reaches the other (as b/distance), and
    /// the period that keeps the throat at the radius asked for is a little less (WormholeData.SeedPeriods). It is
    /// fixed for the whole solve: nothing local can change it.</summary>
    public double[] Periods { get; }
    /// <summary>
    /// Where the cut bends round a black hole near a mouth: the ball of radius R about X is evolved in the chart of
    /// the mouth the hole is at (Mouth), all of it, including the part inside that mouth's join sphere; the image of
    /// the ball 4 cells smaller is filled at the other mouth instead (so that the fill stays explicit; the rim between
    /// is evolved by both). So the hole's centre is never within R less 4 cells of a filled node, and its image is never
    /// evolved: filling across a puncture every stage is what a join cannot do (a hole straddling the sphere
    /// wrecked the throat), while handing the whole ball to the other chart once, when the centre crosses, is no worse
    /// than moving a refinement box.
    /// </summary>
    public List<(int Mouth, D3 X, double R)> Bulges { get; } = [];
    /// <summary>Wormholes whose join has been cut for good. Once the throat is trapped and a horizon stands round each
    /// mouth, nothing that happens inside can reach either outside, and what the join would have to carry is a
    /// collapsing throat. So each mouth is filled one last time, all the way in (<see cref="Closing"/>: the far side,
    /// turned inside out, is what a puncture is), and from then on evolves by itself as an ordinary black hole.</summary>
    public bool[] Severed { get; private set; } = [];
    /// <summary>Wormholes being filled for the last time: every filled node is kept valid.</summary>
    public bool[] Closing { get; private set; } = [];
    public bool IsSevered(int mouth) => Severed[Mouths[mouth].Wormhole];
    /// <summary>Is the node at x, at distance rho from mouth m's centre, filled from the other mouth (not evolved)?</summary>
    public bool Filled(int m, D3 x, double rho)
    {
        var mc = Mouths[m]; var inside = rho < mc.AIn; if (IsSevered(m)) return false;
        foreach (var b in Bulges)
        {
            if (b.Mouth == m) { if (inside && (x - b.X).Length < b.R) return false; }
            else if (b.Mouth == Other(m) && rho < 3 * mc.A && (Map(m, x) - b.X).Length < b.R - (mc.A - mc.AIn)) return true;
        }
        return inside;
    }
    /// <summary>Among filled nodes: is this one kept valid (filled by the join), rather than held flat? Those within
    /// Depth of the join sphere, of a bulge, or of where a bulge will be once its hole has crossed.</summary>
    public bool KeptValid(int m, D3 x, double rho)
    {
        var mc = Mouths[m];
        if (rho >= mc.AIn - mc.Depth || Closing[mc.Wormhole]) return true;
        foreach (var b in Bulges)
        {
            if (b.Mouth == m && (x - b.X).Length < b.R + mc.Depth) return true;
            if (b.Mouth == Other(m) && (x - Map(b.Mouth, b.X)).Length < b.R + mc.Depth) return true;
        }
        return false;
    }

    public Atlas(IReadOnlyList<MouthCut> mouths)
    {
        Mouths = mouths; Periods = Enumerable.Repeat(Period, mouths.Count / 2).ToArray(); Severed = new bool[mouths.Count / 2]; Closing = new bool[mouths.Count / 2];
        if (Check(mouths) is { } why) throw new InvalidOperationException(why);
    }

    /// <summary>The mouth joined to mouth m (mouths come in pairs: 2w and 2w + 1).</summary>
    public int Other(int m) => m ^ 1;

    /// <summary>Null, or why these mouths cannot be held.</summary>
    public static string? Check(IReadOnlyList<MouthCut> mouths)
    {
        if (mouths.Count % 2 != 0) return "Mouths come in pairs.";
        for (var i = 0; i < mouths.Count; i++)
        {
            var m = mouths[i];
            if (m.Wormhole != i / 2 || m.Side != i % 2) return "Mouths must be listed wormhole by wormhole, side A then side B.";
            if (!(m.AIn - m.Depth > .25 * m.A) || !(m.AIn <= m.A)) return "A mouth is too coarsely resolved to be joined: use a higher quality.";
            for (var j = i + 1; j < mouths.Count; j++)
            {
                var o = mouths[j]; var d = (m.C - o.C).Length; var need = 1.25 * (m.DonorReach + o.DonorReach);
                if (d < need)
                    return $"Two wormhole mouths are too close to solve: {d:0.###} apart, and they need {need:0.###} (about {need / (m.A + o.A):0.#} throat radii each side) for the regions that join them not to overlap.";
            }
        }
        return null;
    }

    /// <summary>T: the point about the other mouth that x (near mouth m) is.</summary>
    public D3 Map(int m, D3 x)
    {
        var a = Mouths[m]; var o = Mouths[Other(m)];
        var d = x - a.C; var om = a.A * a.A / D3.Dot(d, d);
        return o.C + o.World(a.Local(d) * -om);
    }

    /// <summary>J = ∂T/∂x (row-major, J[3 i + k] = ∂T^i/∂x^k) = −Ω F_o F_mᵀ (1 − 2 n nᵀ).</summary>
    public void Jacobian(int m, D3 x, Span<double> j)
    {
        var a = Mouths[m]; var o = Mouths[Other(m)];
        var d = x - a.C; var r2 = D3.Dot(d, d); var om = a.A * a.A / r2;
        Span<double> e = stackalloc double[3];
        for (var k = 0; k < 3; k++)
        {
            e.Clear(); e[k] = 1; var v = new D3(e[0], e[1], e[2]);
            var w = v - d * (2 * D3.Dot(d, v) / r2);              // (1 − 2 n nᵀ) e_k
            var t = o.World(a.Local(w) * -om);
            j[k] = t.X; j[3 + k] = t.Y; j[6 + k] = t.Z;
        }
    }

    /// <summary>The map's second derivatives, h[9 m + 3 j + k] = ∂²T^m/∂x^j∂x^k.</summary>
    public void Hessian(int m, D3 x, Span<double> h)
    {
        var a = Mouths[m]; var o = Mouths[Other(m)];
        var d = x - a.C; var r2 = D3.Dot(d, d); var a2 = a.A * a.A;
        Span<double> dd = [d.X, d.Y, d.Z];
        for (var j = 0; j < 3; j++) for (var k = 0; k < 3; k++)
        {
            // ∂_j∂_k (d_p/ρ²) = −2(δ_pk d_j + δ_pj d_k + δ_jk d_p)/ρ⁴ + 8 d_p d_j d_k/ρ⁶
            var v = new D3(
                -2 * ((0 == k ? dd[j] : 0) + (0 == j ? dd[k] : 0) + (j == k ? dd[0] : 0)) / (r2 * r2) + 8 * dd[0] * dd[j] * dd[k] / (r2 * r2 * r2),
                -2 * ((1 == k ? dd[j] : 0) + (1 == j ? dd[k] : 0) + (j == k ? dd[1] : 0)) / (r2 * r2) + 8 * dd[1] * dd[j] * dd[k] / (r2 * r2 * r2),
                -2 * ((2 == k ? dd[j] : 0) + (2 == j ? dd[k] : 0) + (j == k ? dd[2] : 0)) / (r2 * r2) + 8 * dd[2] * dd[j] * dd[k] / (r2 * r2 * r2));
            var t = o.World(a.Local(v) * -a2);
            h[3 * j + k] = t.X; h[9 + 3 * j + k] = t.Y; h[18 + 3 * j + k] = t.Z;
        }
    }

    /// <summary>∂T/∂t at fixed x, from the mouths' velocities (their frames do not turn).</summary>
    public D3 MapRate(int m, D3 x)
    {
        Span<double> j = stackalloc double[9]; Jacobian(m, x, j);
        var v = Mouths[m].V; var o = Mouths[Other(m)].V;
        return o - new D3(j[0] * v.X + j[1] * v.Y + j[2] * v.Z, j[3] * v.X + j[4] * v.Y + j[5] * v.Z, j[6] * v.X + j[7] * v.Y + j[8] * v.Z);
    }

    /// <summary>The mouth whose ball of radius `factor(mouth)` holds x, or −1.</summary>
    public int Inside(D3 x, Func<MouthCut, double> radius)
    {
        for (var i = 0; i < Mouths.Count; i++) { if (IsSevered(i)) continue; var d = x - Mouths[i].C; var r = radius(Mouths[i]); if (D3.Dot(d, d) < r * r) return i; }
        return -1;
    }
    /// <summary>The mouth whose join sphere holds x, or −1.</summary>
    public int InsideA(D3 x) => Inside(x, m => m.A);
    /// <summary>The mouth below whose evolved radius x lies, or −1.</summary>
    public int InsideAIn(D3 x) => Inside(x, m => m.AIn);

    /// <summary>x moved through joins until it is where nodes are evolved; how many joins it went through.</summary>
    public (D3 X, int Crossings) Resolve(D3 x)
    {
        for (var c = 0; c < 4; c++)
        {
            var m = InsideAIn(x); if (m < 0) return (x, c);
            x = Map(m, x);
        }
        return (x, 4);
    }
}

/// <summary>
/// The nodes inside the mouths' balls, on the finest grid at each mouth (coarser grids under it are overwritten from
/// it). Joined nodes (AIn − Depth ≤ ρ &lt; AIn) are filled from the other mouth's surroundings: per node 64 floats:
/// [0] node index, [1–3] first donor node per axis (integers, bit for bit), [4–21] six weights per axis, [22–30] J,
/// [31–33] ∂T/∂t, [34] what φ gains, [35–52] ∂²T^m/∂x^j∂x^k for (jk) = xx xy xz yy yz zz, [53–55] ∂_l ln ρ² (the
/// gradient of the conformal weight), [56] Ω. Deeper nodes are held at flat values and never read.
/// </summary>
internal static unsafe class JoinTable
{
    public const int Row = 64;
    public sealed record Group(int Dst, int Src, int Count, nint Table);
    public sealed record Held(int Grid, int Count, nint List);

    public static (List<Group> Joins, List<Held> Holds, List<Held> Insides) Make(GridSet gs, Atlas atlas)
    {
        var joins = new List<Group>(); var holds = new List<Held>(); var insides = new List<Held>();
        Span<double> jac = stackalloc double[9]; Span<double> hes = stackalloc double[27];
        Span<int> pairJ = [0, 0, 0, 1, 1, 2], pairK = [0, 1, 2, 1, 2, 2];
        for (var m = 0; m < atlas.Mouths.Count; m++)
        {
            var mc = atlas.Mouths[m]; if (atlas.IsSevered(m)) continue;
            var closing = atlas.Closing[mc.Wormhole];
            // the mouth's own grid holds the whole join sphere; finer grids (a passing body's boxes) that reach into
            // the mouth are joined as well, node for node by the same rule
            var gm = gs.Holding(mc.C, 1.05 * mc.A) ?? throw new InvalidOperationException(gs.Finest(mc.C)?.Map is null && gs.Finest(mc.C) is not null ? "A wormhole mouth is not inside one refinement box." : "A wormhole mouth has no refinement box: use a quality with boxes.");
            var hm = gm.Box.H;
            if (mc.Depth < 3 * hm - 1e-9 || mc.A - mc.AIn < 3.5 * hm) throw new InvalidOperationException($"A wormhole mouth is too coarsely resolved to be joined (grid spacing {hm:0.####} at level {gm.Box.Level}, join radius {mc.A:0.###}).");
            // a bulge at the other mouth has its image here, outside the sphere: within a²/(a − R) of the centre
            var span = mc.AIn; foreach (var b in atlas.Bulges) if (b.Mouth == atlas.Other(m)) span = Math.Max(span, Math.Min(3 * mc.A, mc.A * mc.A / Math.Max(mc.A - b.R, mc.A / 3)) + hm);
          for (var gi = 0; gi < gs.Grids.Count; gi++)
          {
            var g = gs.Grids[gi]; if (g.Map is not null || g.Box.Level < gm.Box.Level) continue;
            var h = g.Box.H;
            var rows = new Dictionary<int, List<float>>(); var held = new List<int>(); var inside = new List<int>();
            var rel = mc.C - g.Box.Origin;
            int Lo(double c) => Math.Max(0, (int)Math.Floor((c - span) / h)); int Hi(double c) => Math.Min(g.N - 1, (int)Math.Ceiling((c + span) / h));
            for (var k = Lo(rel.Z); k <= Hi(rel.Z); k++) for (var j = Lo(rel.Y); j <= Hi(rel.Y); j++) for (var i = Lo(rel.X); i <= Hi(rel.X); i++)
            {
                var x = g.Node(i, j, k); var d = x - mc.C; var rho = d.Length;
                if (!atlas.Filled(m, x, rho)) continue;
                var p = (k * g.N + j) * g.N + i; inside.Add(p);
                if (!atlas.KeptValid(m, x, rho) || (closing && rho < .5 * h)) { held.Add(p); continue; }
                var y = atlas.Map(m, x);
                var src = gs.Finest(y, 3);
                if (src is null) { if (closing) { held.Add(p); continue; } throw new InvalidOperationException("A wormhole's join reaches outside the grids."); }
                var si = gs.Grids.IndexOf(src);
                var other = atlas.Mouths[atlas.Other(m)]; var outward = (y - other.C).Normalized; var near = (y - other.C).Length < other.A + 4 * src.Box.H;
                if (!rows.TryGetValue(si, out var list)) rows[si] = list = [];
                var e = new float[Row];
                e[0] = BitConverter.Int32BitsToSingle(p);
                for (var a = 0; a < 3; a++)
                {
                    var q = TransferTable.IndexOf(src.Box, src.Map, a, y[a]);
                    // Near the other join sphere the stencil is moved outward (up to 2 cells along each axis, by the
                    // outward normal), so that as few of its nodes as possible are that mouth's own filled nodes:
                    // those are what make the two mouths' joins depend on each other (see MouthCut).
                    var shift = !near ? 0 : Math.Sign(outward[a]) * (Math.Abs(outward[a]) > .3 ? 2 : Math.Abs(outward[a]) > .12 ? 1 : 0);
                    var b0 = (int)Math.Clamp(Math.Floor(q) - 2 + shift, 0, src.N - 6);
                    e[1 + a] = BitConverter.Int32BitsToSingle(b0);
                    for (var c = 0; c < 6; c++) { double w = 1; for (var n = 0; n < 6; n++) if (n != c) w *= (q - (b0 + n)) / (c - n); e[4 + 6 * a + c] = (float)w; }
                    // [57–59] where the donor is within its stencil (cells from its first node), [60–62] the donor's place
                    e[57 + a] = (float)(q - b0); e[60 + a] = (float)y[a];
                }
                atlas.Jacobian(m, x, jac); atlas.Hessian(m, x, hes); var rate = atlas.MapRate(m, x);
                for (var c = 0; c < 9; c++) e[22 + c] = (float)jac[c];
                e[31] = (float)rate.X; e[32] = (float)rate.Y; e[33] = (float)rate.Z;
                e[34] = (float)(mc.Side == 0 ? -atlas.Periods[mc.Wormhole] : atlas.Periods[mc.Wormhole]);
                for (var c = 0; c < 3; c++) for (var q = 0; q < 6; q++) e[35 + 6 * c + q] = (float)hes[9 * c + 3 * pairJ[q] + pairK[q]];
                var r2 = rho * rho; e[53] = (float)(2 * d.X / r2); e[54] = (float)(2 * d.Y / r2); e[55] = (float)(2 * d.Z / r2);
                e[56] = (float)(mc.A * mc.A / r2);
                list.AddRange(e);
            }
            foreach (var (si, list) in rows)
            {
                var buf = gs.M.Buffer(list.Count * 4L);
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list).CopyTo(new Span<float>(MetalCompute.Ptr<float>(buf), list.Count));
                joins.Add(new Group(gi, si, list.Count / Row, buf));
            }
            if (held.Count > 0)
            {
                var buf = gs.M.Buffer(held.Count * 4L);
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(held).CopyTo(new Span<int>(MetalCompute.Ptr<int>(buf), held.Count));
                holds.Add(new Held(gi, held.Count, buf));
            }
            if (inside.Count > 0)
            {
                var buf = gs.M.Buffer(inside.Count * 4L);
                System.Runtime.InteropServices.CollectionsMarshal.AsSpan(inside).CopyTo(new Span<int>(MetalCompute.Ptr<int>(buf), inside.Count));
                insides.Add(new Held(gi, inside.Count, buf));
            }
          }
        }
        return (joins, holds, insides);
    }
}
