using System.Numerics;

namespace Mograph.Controls.Layers;

/// <summary>
/// A bounding-volume hierarchy over one mesh's triangles (binned SAH, up to four triangles a leaf), flattened for the GPU.
/// The tree is built once per mesh; a skinned mesh keeps the tree and refits the boxes after each pose.
/// </summary>
public sealed class Bvh
{
    public struct Node { public Vector3 Lo; public int LeftOrFirst; public Vector3 Hi; public int Count; }

    public Node[] Nodes { get; private set; } = [];
    /// <summary>The triangles in leaf order: entry i is the source triangle index.</summary>
    public int[] Order { get; private set; } = [];
    public int NodeCount { get; private set; }

    const int Bins = 12, LeafSize = 4;

    public static Bvh Build(Vector3[] pos, int[] idx, int leafSize = 4)
    {
        var n = idx.Length / 3;
        var bvh = new Bvh { Order = Enumerable.Range(0, n).ToArray(), Nodes = new Node[Math.Max(1, 2 * n)] };
        var lo = new Vector3[n]; var hi = new Vector3[n]; var c = new Vector3[n];
        for (var t = 0; t < n; t++)
        {
            Vector3 a = pos[idx[t * 3]], b = pos[idx[t * 3 + 1]], d = pos[idx[t * 3 + 2]];
            lo[t] = Vector3.Min(a, Vector3.Min(b, d)); hi[t] = Vector3.Max(a, Vector3.Max(b, d)); c[t] = (lo[t] + hi[t]) * .5f;
        }
        bvh.NodeCount = 1;
        bvh.Nodes[0] = new Node { LeftOrFirst = 0, Count = n };
        if (n == 0) { bvh.Nodes[0].Lo = bvh.Nodes[0].Hi = Vector3.Zero; return bvh; }
        var stack = new Stack<int>(); stack.Push(0);
        // the bins, once for the whole build (a stackalloc inside the loop would grow the stack with every node)
        Span<int> cnt = stackalloc int[Bins];
        Span<Vector3> blo = stackalloc Vector3[Bins], bhi = stackalloc Vector3[Bins];
        Span<float> leftArea = stackalloc float[Bins]; Span<int> leftCount = stackalloc int[Bins];
        while (stack.Count > 0)
        {
            var ni = stack.Pop();
            ref var node = ref bvh.Nodes[ni];
            Vector3 nlo = new(float.MaxValue), nhi = new(float.MinValue), clo = new(float.MaxValue), chi = new(float.MinValue);
            for (var i = node.LeftOrFirst; i < node.LeftOrFirst + node.Count; i++)
            {
                var t = bvh.Order[i];
                nlo = Vector3.Min(nlo, lo[t]); nhi = Vector3.Max(nhi, hi[t]); clo = Vector3.Min(clo, c[t]); chi = Vector3.Max(chi, c[t]);
            }
            node.Lo = nlo; node.Hi = nhi;
            if (node.Count <= leafSize) continue;
            // best split over three axes by the surface-area heuristic
            var bestCost = float.MaxValue; int bestAxis = -1, bestBin = 0;
            for (var axis = 0; axis < 3; axis++)
            {
                float mn = clo[axis], mx = chi[axis];
                if (mx - mn < 1e-9f) continue;
                cnt.Clear(); blo.Fill(new Vector3(float.MaxValue)); bhi.Fill(new Vector3(float.MinValue));
                var k = Bins / (mx - mn);
                for (var i = node.LeftOrFirst; i < node.LeftOrFirst + node.Count; i++)
                {
                    var t = bvh.Order[i]; var b = Math.Min(Bins - 1, (int)((c[t][axis] - mn) * k));
                    cnt[b]++; blo[b] = Vector3.Min(blo[b], lo[t]); bhi[b] = Vector3.Max(bhi[b], hi[t]);
                }
                Vector3 alo = new(float.MaxValue), ahi = new(float.MinValue); var acc = 0;
                for (var b = 0; b < Bins - 1; b++)
                {
                    acc += cnt[b]; leftCount[b] = acc;
                    if (cnt[b] > 0) { alo = Vector3.Min(alo, blo[b]); ahi = Vector3.Max(ahi, bhi[b]); }
                    leftArea[b] = acc > 0 ? Area(alo, ahi) : 0;
                }
                alo = new(float.MaxValue); ahi = new(float.MinValue); acc = 0;
                for (var b = Bins - 1; b > 0; b--)
                {
                    acc += cnt[b];
                    if (cnt[b] > 0) { alo = Vector3.Min(alo, blo[b]); ahi = Vector3.Max(ahi, bhi[b]); }
                    var cost = leftCount[b - 1] * leftArea[b - 1] + acc * (acc > 0 ? Area(alo, ahi) : 0);
                    if (leftCount[b - 1] > 0 && acc > 0 && cost < bestCost) { bestCost = cost; bestAxis = axis; bestBin = b; }
                }
            }
            if (bestAxis < 0 || bestCost >= node.Count * Area(nlo, nhi)) { if (node.Count <= 16 || bestAxis < 0) continue; }
            // partition
            float pmn = clo[bestAxis], pk = Bins / (chi[bestAxis] - clo[bestAxis]);
            int l = node.LeftOrFirst, r = node.LeftOrFirst + node.Count - 1;
            while (l <= r)
            {
                var t = bvh.Order[l];
                if (Math.Min(Bins - 1, (int)((c[t][bestAxis] - pmn) * pk)) < bestBin) l++;
                else { (bvh.Order[l], bvh.Order[r]) = (bvh.Order[r], bvh.Order[l]); r--; }
            }
            var leftN = l - node.LeftOrFirst;
            if (leftN == 0 || leftN == node.Count) continue;
            var li = bvh.NodeCount; bvh.NodeCount += 2;
            bvh.Nodes[li] = new Node { LeftOrFirst = node.LeftOrFirst, Count = leftN };
            bvh.Nodes[li + 1] = new Node { LeftOrFirst = l, Count = node.Count - leftN };
            node.LeftOrFirst = li; node.Count = 0;
            stack.Push(li); stack.Push(li + 1);
        }
        return bvh;
    }

    static float Area(Vector3 lo, Vector3 hi) { var d = hi - lo; return d.X * d.Y + d.Y * d.Z + d.Z * d.X; }

    /// <summary>Recompute every box bottom-up for moved vertices (children always follow their parent in the array).</summary>
    public void Refit(Vector3[] pos, int[] idx)
    {
        for (var ni = NodeCount - 1; ni >= 0; ni--)
        {
            ref var node = ref Nodes[ni];
            if (node.Count > 0)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                for (var i = node.LeftOrFirst; i < node.LeftOrFirst + node.Count; i++)
                {
                    var t = Order[i];
                    for (var k = 0; k < 3; k++) { var p = pos[idx[t * 3 + k]]; lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
                }
                node.Lo = lo; node.Hi = hi;
            }
            else
            {
                var a = Nodes[node.LeftOrFirst]; var b = Nodes[node.LeftOrFirst + 1];
                node.Lo = Vector3.Min(a.Lo, b.Lo); node.Hi = Vector3.Max(a.Hi, b.Hi);
            }
        }
    }
}
