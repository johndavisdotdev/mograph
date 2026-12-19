
namespace Mograph.Controls.Preview.Relativity;

// Refinement: the solver's outermost grid (level 0, stretched) is too coarse near the bodies, so every massive body
// ("centre") carries a tower of uniform cubes, each with half its parent's spacing. This file is the CPU side: where
// the cubes are, and the tables by which one grid's nodes are filled from another's.

/// <summary>A body the grids must resolve: where it is, the finest spacing it needs, and the radius around it that must
/// be covered at that spacing.</summary>
public sealed record Centre(D3 X, double Spacing, double Reach);

/// <summary>A cube of N nodes per side; node (i, j, k) is at Origin + (i, j, k)·H. Level 0 is the stretched outer grid
/// (its H is the core spacing and its nodes come from its GridMap, not from this formula). Parent indexes the layout's
/// list (−1 for level 0).</summary>
public sealed record Box(int Level, int N, double H, D3 Origin, int Parent)
{
    public D3 Lo => Origin;
    public D3 Hi => Origin + new D3(1, 1, 1) * ((N - 1) * H);
    public D3 Mid => Origin + new D3(1, 1, 1) * ((N - 1) * H / 2);
    /// <summary>Whether x lies at least `margin` cells inside every face.</summary>
    public bool Holds(D3 x, double margin = 0)
    {
        var m = margin * H; var (lo, hi) = (Lo, Hi);
        return x.X >= lo.X + m && x.Y >= lo.Y + m && x.Z >= lo.Z + m && x.X <= hi.X - m && x.Y <= hi.Y - m && x.Z <= hi.Z - m;
    }
}

public static class GridLayout
{
    /// <summary>Cells a box keeps between its faces and any child's, and the gap under which two boxes of one level are
    /// made one.</summary>
    public const int Margin = 8;

    /// <summary>
    /// The boxes for these centres: level 0 first, then each level's boxes. Level l has spacing (level 0's core spacing)
    /// / 2^l and its nodes lie on one lattice anchored at level 0's centre, so a box's nodes coincide with its parent's
    /// wherever the parent is a box. A centre's tower goes down to the first level whose spacing is no more than the
    /// centre asks for. Boxes of one level that touch are replaced by the smallest cube holding both. Every box lies
    /// inside its parent by Margin parent cells, and inside level 0's core.
    /// </summary>
    public static List<Box> Make(GridMap level0, IReadOnlyList<Centre> centres, int boxN, int maxLevels, long maxBytesPerVar, List<string> notes, D3? anchor = null)
    {
        // The boxes' common lattice: by default half a finest cell off level 0's centre, where a lone body sits, so that
        // the body is in the middle of a finest cell. A puncture on a node is singular there, and one placed unevenly
        // within its cell drifts and sheds noise at this resolution (measured: 0.01 M in 10 M, constraint 5× higher).
        var origin = anchor ?? level0.Center + new D3(.5, .5, .5) * (level0.H / Math.Pow(2, Math.Max(maxLevels, 1)));
        var top = new Box(0, level0.N, level0.H, level0.Center + new D3(1, 1, 1) * level0.X[0], -1);
        var depth = new int[centres.Count];
        for (var c = 0; c < centres.Count; c++)
            depth[c] = Math.Clamp((int)Math.Ceiling(Math.Log2(level0.H / Math.Max(centres[c].Spacing, 1e-300)) - 1e-9), 0, maxLevels);
        for (var cut = 0; ; cut++)
        {
            var d = depth.Select(x => Math.Max(0, Math.Min(x, maxLevels - cut))).ToArray();
            var boxes = Build(level0, top, centres, d, boxN, cut == 0 ? notes : null, origin);
            long bytes = boxes.Sum(b => 4L * b.N * b.N * b.N);
            if (bytes <= maxBytesPerVar || d.All(x => x == 0))
            {
                if (cut > 0)
                    notes.Add($"the finest {cut} level{(cut > 1 ? "s" : "")} of refinement would not fit in memory: bodies asking for spacing below {level0.H / Math.Pow(2, maxLevels - cut):0.####} are solved more coarsely than asked");
                return boxes;
            }
        }
    }

    sealed class Cube { public D3 Lo, Hi; public List<int> Centres = []; public int Index; }

    static List<Box> Build(GridMap g0, Box top, IReadOnlyList<Centre> centres, int[] depth, int boxN, List<string>? notes, D3 anchor)
    {
        var maxL = depth.Length == 0 ? 0 : depth.Max();
        var perLevel = new List<Cube>[maxL + 1];
        var core = g0.CoreCells * g0.H;                       // half-width of level 0's (nearly) uniform core
        for (var l = maxL; l >= 1; l--)
        {
            var h = g0.H / Math.Pow(2, l); var hp = 2 * h;
            var cubes = new List<Cube>();
            for (var c = 0; c < centres.Count; c++)
            {
                if (depth[c] < l) continue;
                var half = Math.Max(boxN / 2 * h, depth[c] == l ? centres[c].Reach + 4 * h : 0);
                cubes.Add(new Cube { Lo = centres[c].X - new D3(1, 1, 1) * half, Hi = centres[c].X + new D3(1, 1, 1) * half, Centres = [c] });
            }
            // hold the children with a margin
            if (l < maxL)
                foreach (var ch in perLevel[l + 1])
                {
                    var owner = cubes.First(q => q.Centres.Contains(ch.Centres[0]));
                    owner.Lo = Min(owner.Lo, ch.Lo - new D3(1, 1, 1) * (Margin * h)); owner.Hi = Max(owner.Hi, ch.Hi + new D3(1, 1, 1) * (Margin * h));
                }
            for (var changed = true; changed;)
            {
                changed = false;
                foreach (var q in cubes) Snap(q, anchor, hp, l == 1 ? core : double.MaxValue, g0.Center);
                for (var a = 0; a < cubes.Count && !changed; a++)
                    for (var b = a + 1; b < cubes.Count && !changed; b++)
                    {
                        if (Gap(cubes[a], cubes[b]) >= Margin * h) continue;
                        cubes[a].Lo = Min(cubes[a].Lo, cubes[b].Lo); cubes[a].Hi = Max(cubes[a].Hi, cubes[b].Hi);
                        cubes[a].Centres.AddRange(cubes[b].Centres); cubes.RemoveAt(b); changed = true;
                    }
            }
            perLevel[l] = cubes;
        }
        // Level-1 boxes may have been moved inward to stay in level 0's core; their children follow, so that every box
        // keeps its margin inside its parent (a body near the core's edge is then off-centre in its boxes).
        for (var l = 2; l <= maxL; l++)
        {
            var hp = g0.H / Math.Pow(2, l - 1);
            foreach (var q in perLevel[l])
            {
                var owner = perLevel[l - 1].First(o => o.Centres.Contains(q.Centres[0]));
                double[] lo = [q.Lo.X, q.Lo.Y, q.Lo.Z], hi = [q.Hi.X, q.Hi.Y, q.Hi.Z];
                for (var a = 0; a < 3; a++)
                {
                    var over = hi[a] - (owner.Hi[a] - Margin * hp); if (over > 1e-9 * hp) { var sft = Math.Ceiling(over / hp - 1e-9) * hp; lo[a] -= sft; hi[a] -= sft; }
                    var under = owner.Lo[a] + Margin * hp - lo[a]; if (under > 1e-9 * hp) { var sft = Math.Ceiling(under / hp - 1e-9) * hp; lo[a] += sft; hi[a] += sft; }
                }
                q.Lo = new D3(lo[0], lo[1], lo[2]); q.Hi = new D3(hi[0], hi[1], hi[2]);
            }
        }
        // a tower that does not fit inside level 0's core loses its levels (all of them: a box cannot hang over the edge)
        if (maxL >= 1)
        {
            var tooBig = perLevel[1].Where(q => q.Hi.X - q.Lo.X > 2 * core + 1e-9).SelectMany(q => q.Centres).ToHashSet();
            // … and a body so near the core's edge that some of its boxes, pushed inward, no longer hold it (3 cells
            // inside) keeps only the levels that do
            var keep = new Dictionary<int, int>();
            for (var l = maxL; l >= 1; l--)
            {
                var hl = g0.H / Math.Pow(2, l);
                foreach (var q in perLevel[l]) foreach (var c in q.Centres)
                {
                    var x = centres[c].X;
                    for (var a = 0; a < 3; a++) if (x[a] - 3 * hl < q.Lo[a] || x[a] + 3 * hl > q.Hi[a]) keep[c] = l - 1;
                }
            }
            if (keep.Count > 0 && tooBig.Count == 0)
            {
                notes?.Add($"{keep.Count} bod{(keep.Count > 1 ? "ies are" : "y is")} too far out for all the refinement boxes asked for to fit inside the outer grid's core: solved more coarsely there");
                var d2 = (int[])depth.Clone(); foreach (var (c, l) in keep) d2[c] = Math.Min(d2[c], l);
                return Build(g0, top, centres, d2, boxN, null, anchor);
            }
            if (tooBig.Count > 0)
            {
                notes?.Add($"{tooBig.Count} bod{(tooBig.Count > 1 ? "ies are" : "y is")} too far from the others for refinement boxes to fit inside the outer grid's core: solved at the outer grid's spacing");
                var d2 = (int[])depth.Clone(); foreach (var c in tooBig) d2[c] = 0;
                return Build(g0, top, centres, d2, boxN, null, anchor);
            }
        }
        var list = new List<Box> { top };
        for (var l = 1; l <= maxL; l++)
        {
            var h = g0.H / Math.Pow(2, l);
            foreach (var q in perLevel[l])
            {
                var parent = l == 1 ? 0 : perLevel[l - 1].First(p => p.Centres.Contains(q.Centres[0])).Index;
                q.Index = list.Count;
                list.Add(new Box(l, (int)Math.Round((q.Hi.X - q.Lo.X) / h) + 1, h, q.Lo, parent));
            }
        }
        return list;
    }

    /// <summary>Make q a cube whose faces lie on the lattice of spacing hp anchored at `anchor` (so its origin is a node of
    /// its parent and it has an even number of cells), moved inside ±limit of `mid` if it sticks out.</summary>
    static void Snap(Cube q, D3 anchor, double hp, double limit, D3 mid)
    {
        var side = Math.Max(q.Hi.X - q.Lo.X, Math.Max(q.Hi.Y - q.Lo.Y, q.Hi.Z - q.Lo.Z));
        var cells = Math.Ceiling(side / hp - 1e-9);
        double[] lo = new double[3], hi = new double[3];
        for (var a = 0; a < 3; a++)
        {
            double l = q.Lo[a], u = q.Hi[a], c = .5 * (l + u);
            var j = Math.Floor((c - .5 * cells * hp - anchor[a]) / hp + .5);
            // keep what the cube already held inside it
            if (anchor[a] + j * hp > l + 1e-9 * hp) j = Math.Floor((l - anchor[a]) / hp + 1e-9);
            lo[a] = anchor[a] + j * hp; hi[a] = lo[a] + cells * hp;
            if (hi[a] < u - 1e-9 * hp) { cells++; a = -1; continue; }                 // not wide enough once snapped: one more cell, start over
        }
        for (var a = 0; a < 3; a++)
        {
            hi[a] = lo[a] + cells * hp;
            if (limit < double.MaxValue && hi[a] - lo[a] <= 2 * limit)
            {
                var over = hi[a] - (mid[a] + limit); if (over > 0) { var s = Math.Ceiling(over / hp - 1e-9) * hp; lo[a] -= s; hi[a] -= s; }
                var under = mid[a] - limit - lo[a]; if (under > 0) { var s = Math.Ceiling(under / hp - 1e-9) * hp; lo[a] += s; hi[a] += s; }
            }
        }
        q.Lo = new D3(lo[0], lo[1], lo[2]); q.Hi = new D3(hi[0], hi[1], hi[2]);
    }

    static double Gap(Cube a, Cube b)
    {
        double g = double.MinValue;
        for (var k = 0; k < 3; k++) g = Math.Max(g, Math.Max(a.Lo[k] - b.Hi[k], b.Lo[k] - a.Hi[k]));
        return g;
    }
    static D3 Min(D3 a, D3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    static D3 Max(D3 a, D3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
}

public enum TransferKind
{
    /// <summary>Fill the destination's nodes within 3 of a face from the source (a box from its parent).</summary>
    Edges,
    /// <summary>Fill every destination node the source holds.</summary>
    All,
    /// <summary>Destination = parent, source = child: the parent's nodes well inside the child (6 child nodes from its
    /// faces) take the child's values.</summary>
    Covered,
}

/// <summary>How one grid's nodes are filled from another's: per axis and destination index, the first source index of
/// a six-node stencil (−1: this node is not filled) and its six weights. Where a destination node coincides with a
/// source node the weights are a single 1; elsewhere they are the sixth-order Lagrange weights in the source's index
/// space (which is how the stretched level 0 is read, and written).</summary>
public static class TransferTable
{
    public const int Row = 8;

    /// <summary>Position along axis a of node i of a box (level 0's nodes come from its map).</summary>
    public static double NodeX(Box b, GridMap? map, int a, int i) => map is not null ? map.Center[a] + map.X[i] : b.Origin[a] + i * b.H;

    /// <summary>Fractional node index in a box of position x along axis a.</summary>
    public static double IndexOf(Box b, GridMap? map, int a, double x) => map is not null ? map.XiSmooth(x - map.Center[a]) : (x - b.Origin[a]) / b.H;

    public static float[] Make(Box dst, GridMap? dstMap, Box src, GridMap? srcMap, TransferKind kind)
    {
        var t = new float[3 * dst.N * Row];
        for (var a = 0; a < 3; a++)
            for (var i = 0; i < dst.N; i++)
            {
                var o = (a * dst.N + i) * Row; t[o] = -1;
                var x = NodeX(dst, dstMap, a, i);
                if (srcMap is not null && (x <= srcMap.Center[a] + srcMap.X[0] || x >= srcMap.Center[a] + srcMap.X[^1])) continue;
                var q = IndexOf(src, srcMap, a, x);
                var inset = kind == TransferKind.Covered ? 6 : 0;
                if (q < inset - 1e-6 || q > src.N - 1 - inset + 1e-6) continue;
                var near = Math.Round(q);
                if (Math.Abs(q - near) < 1e-6)
                {
                    var b0 = (int)Math.Clamp(near - 2, 0, src.N - 6);
                    t[o] = b0; t[o + 1 + ((int)near - b0)] = 1;
                    continue;
                }
                var b = (int)Math.Clamp(Math.Floor(q) - 2, 0, src.N - 6);
                t[o] = b;
                for (var k = 0; k < 6; k++)
                {
                    double w = 1;
                    for (var m = 0; m < 6; m++) if (m != k) w *= (q - (b + m)) / (k - m);
                    t[o + 1 + k] = (float)w;
                }
            }
        return t;
    }
}
