namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// Where chlorine stands on a halogen world. Every closed hollow in the terrain fills to the height of its lowest rim,
/// the way water does, and the overflow runs on into the next hollow down; what is left is a map of pool surfaces. The
/// filling is Barnes, Lehman and Mulla's priority-flood (2014), which is the same thing stated as an algorithm: start
/// from the outlet, always step to the lowest cell seen so far, and raise every cell behind you to the height you had to
/// climb to reach it.
///
/// The shader turns a level into liquid or frost by the air temperature at that level, not this class (see
/// <see cref="HalogenAir.FrostLineKm"/>); the map is geometry.
/// </summary>
public static class HalogenLakes
{
    /// <summary>What the shader reads where a world carries no map at all: the GPU must not be handed a NaN, because the
    /// kernel is built with fast math and may fold a NaN test away (Ruling B). In C# a cell with no lake is NaN.</summary>
    public const float NoLake = -1e30f;

    /// <summary>
    /// A world's chlorine, cell by cell, on a longitude–latitude grid: rows from the south pole up, z the pole axis, as
    /// <c>groundAlbedo</c>'s <c>q.z</c>.
    /// <para><see cref="Level"/> is the pool's surface in km above the datum, NaN where nothing stands.</para>
    /// <para><see cref="Spill"/> is the height the cell's basin fills to before it overflows — the filled surface, which is
    /// the ground itself wherever the ground drains freely. <see cref="Depth"/> is how far the ground lies under that, so
    /// <c>Spill - Depth</c> is the terrain and <c>Depth</c> is the cell's height below its local base level. Both come
    /// out of the same flood as <see cref="Level"/> (Ruling AW), for the gas pools and the erosion filter to use without
    /// flooding the planet a second time.</para>
    /// </summary>
    public sealed record Map(int Width, int Height, float[] Level, float[] Spill, float[] Depth)
    {
        float[]? _shader;
        /// <summary>What the shader reads: the pool's surface in each cell, <see cref="NoLake"/> where the cell drains
        /// freely. Not the spill surface — on free-draining ground that is the height field at this grid's own 5.92 km
        /// footprint, and comparing it against the metre-footprint height the march hits compares a field with itself:
        /// the difference is the detail the coarse copy dropped, which is zero-mean, so half of the free-draining
        /// planet reads wet. The sentinel says "no pool here" and says it exactly, because the flood leaves
        /// <see cref="Depth"/> at 0 for those cells and nothing else.
        /// <para>The shader still gets a shoreline that follows the ground rather than the cells: it gathers the four
        /// cells round a direction and renormalises over the ones that hold a pool, so a basin's own level carries
        /// unchanged into the dry cells beside it (every wet cell of one basin holds the same number, so the weighted
        /// mean of any subset of them is that number) and the shore is where that level crosses the ground.</para></summary>
        public float[] Shader => _shader ??= Packed(this);
    }

    /// <summary>The direction of a cell's centre: column i east from the prime meridian, row j north from the south pole.</summary>
    public static D3 Direction(int width, int height, int i, int j)
    {
        var lat = -Math.PI / 2 + (j + .5) * Math.PI / height;
        var lon = (i + .5) * 2 * Math.PI / width;
        return new D3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
    }

    /// <summary>The lake surface over unit direction q (km above the datum), as the shader reads it (halLevelAt, the twin):
    /// the levels of the four cells round q, bilinear, over those of them that hold a lake; NaN where none does.</summary>
    public static double LevelAt(Map m, D3 q)
    {
        int wid = m.Width, hgt = m.Height;
        double lat = Math.Asin(Math.Clamp(q.Z, -1, 1)), lon = Math.Atan2(q.Y, q.X);
        if (lon < 0) lon += 2 * Math.PI;
        double x = lon * (wid / (2 * Math.PI)) - .5, y = (lat + Math.PI / 2) * (hgt / Math.PI) - .5;
        double xf = Math.Floor(x), yf = Math.Floor(y), fx = x - xf, fy = y - yf;
        int i0 = (((int)xf % wid) + wid) % wid, i1 = (i0 + 1) % wid;
        int j0 = Math.Clamp((int)yf, 0, hgt - 1), j1 = Math.Clamp((int)yf + 1, 0, hgt - 1);
        double sum = 0, ws = 0;
        void Add(int j, int i, double w) { var v = m.Level[j * wid + i]; if (!float.IsNaN(v)) { sum += w * v; ws += w; } }
        Add(j0, i0, (1 - fx) * (1 - fy)); Add(j0, i1, fx * (1 - fy)); Add(j1, i0, (1 - fx) * fy); Add(j1, i1, fx * fy);
        return ws > 0 ? sum / ws : double.NaN;
    }

    /// <summary>A cell's footprint, in planet radii: one cell across. The rows are <c>pi / height</c> apart everywhere,
    /// which at the usual 2:1 grid is also the width of a cell on the equator.</summary>
    public static double Footprint(int height) => Math.PI / height;

    /// <summary>
    /// Barnes, Lehman and Mulla's priority-flood: the depression-filled surface of a height grid. Every cell comes back at
    /// its own height or at the height of the lowest rim that encloses it, whichever is greater.
    /// <para>The flood starts at the grid's open edge, where the liquid leaves: the top and bottom rows always, and the
    /// left and right columns unless <paramref name="wrapX"/> joins them.</para>
    /// </summary>
    public static float[] Fill(float[] heights, int w, int h, bool wrapX) => Fill(heights, w, h, wrapX, null);

    /// <summary>
    /// The priority-flood with the outlets named. A planet's longitude–latitude map has no edge to leave by — longitude
    /// wraps and each polar row is a ring around its pole, so the grid is closed — and what stands in for one is the
    /// planet's own base level: the single lowest cell, which everything drains towards and which holds no pool itself.
    /// Pass it as the only outlet. (Seeding the polar rows instead would make the lowest of them a global sill and drown
    /// every rift on the planet under one sea at that height.)
    /// </summary>
    public static float[] Fill(float[] heights, int w, int h, bool wrapX, IReadOnlyList<int>? outlets)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(w, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(h, 2);
        if (heights.Length != w * h) throw new ArgumentException($"a {w}x{h} grid wants {w * h} heights, not {heights.Length}", nameof(heights));

        var filled = new float[w * h];
        var closed = new bool[w * h];
        var open = new PriorityQueue<int, float>();

        void Push(int c, float at)
        {
            if (closed[c]) return;
            closed[c] = true;
            open.Enqueue(c, at);
        }

        if (outlets is null)
        {
            for (var x = 0; x < w; x++) { Push(x, heights[x]); Push((h - 1) * w + x, heights[(h - 1) * w + x]); }
            if (!wrapX)
                for (var y = 0; y < h; y++) { Push(y * w, heights[y * w]); Push(y * w + w - 1, heights[y * w + w - 1]); }
        }
        else foreach (var c in outlets) Push(c, heights[c]);

        while (open.TryDequeue(out var c, out var level))
        {
            filled[c] = level;
            int x0 = c % w, y0 = c / w;
            for (var d = 0; d < 8; d++)
            {
                var dx = d switch { 0 or 4 or 5 => 1, 1 or 6 or 7 => -1, _ => 0 };
                var dy = d switch { 2 or 4 or 6 => 1, 3 or 5 or 7 => -1, _ => 0 };
                var y = y0 + dy;
                if (y < 0 || y >= h) continue;
                var x = x0 + dx;
                if (x < 0 || x >= w) { if (!wrapX) continue; x = (x + w) % w; }
                var nb = y * w + x;
                if (!closed[nb]) Push(nb, Math.Max(heights[nb], level));
            }
        }
        return filled;
    }

    /// <summary>The pool surface in each cell: the filled surface where it stands above the ground, NaN where it does not.</summary>
    public static float[] LevelOf(float[] heights, float[] filled)
    {
        var level = new float[heights.Length];
        for (var i = 0; i < level.Length; i++) level[i] = filled[i] > heights[i] ? filled[i] : float.NaN;
        return level;
    }

    /// <summary>The world's heights on the grid, at a footprint of one cell, from the twin — the same numbers the shader
    /// marches at that footprint, the eroded field and all (see <see cref="HalogenTerrain.GroundAt"/>). At the default
    /// grid's cell, 5.9 km, the band limit has closed every gully octave (they close from 4.6 km), so the lakes stand in
    /// the field the gullies are cut into and not in the gullies — and the map's <see cref="Map.Depth"/> is the
    /// un-eroded field's, which is what the erosion fade reads (<see cref="HalogenErosion.Plane"/>). A grid fine enough to
    /// open a gully band would flood a field the fade had already cut, so it is refused.</summary>
    public static float[] Heights(HalogenWorld w, int width, int height)
    {
        var fp = Footprint(height);
        if (HalogenErosion.Band(0, fp) > 0)
            throw new ArgumentOutOfRangeException(nameof(height), $"{height} rows is a {fp * w.RadiusKm:0.0} km footprint, under "
                + "the 4.6 km at which the gully bands close: the lake map would flood the field its own depth erodes");
        var hs = new float[width * height];
        Parallel.For(0, height, j =>
        {
            for (var i = 0; i < width; i++) hs[j * width + i] = (float)HalogenTerrain.GroundAt(w, Direction(width, height, i, j), fp, true).Km;
        });
        return hs;
    }

    /// <summary>The world's chlorine: heights at a footprint of one cell, flooded with longitude wrapping.</summary>
    public static Map Build(HalogenWorld w, int width = 3600, int height = 1800)
    {
        var hs = Heights(w, width, height);
        var low = 0;
        for (var i = 1; i < hs.Length; i++) if (hs[i] < hs[low]) low = i;
        var filled = Fill(hs, width, height, true, [low]);
        var depth = new float[hs.Length];
        for (var i = 0; i < hs.Length; i++) depth[i] = filled[i] - hs[i];
        return new Map(width, height, LevelOf(hs, filled), filled, depth);
    }

    /// <summary>The lake surface in each cell, in km above the datum, or NaN where there is none.</summary>
    public static float[] Levels(HalogenWorld w, int width = 3600, int height = 1800) => Build(w, width, height).Level;

    /// <summary>The map as the shader reads it: <see cref="Map.Level"/> with <see cref="NoLake"/> in place of NaN.</summary>
    public static float[] Packed(Map m)
    {
        var p = new float[m.Level.Length];
        for (var i = 0; i < p.Length; i++) p[i] = float.IsNaN(m.Level[i]) ? NoLake : m.Level[i];
        return p;
    }


    static readonly Lock Gate = new();
    static readonly Dictionary<HalogenWorld, Map> Cached = [];
    static readonly Queue<HalogenWorld> Order = new();

    /// <summary>
    /// The map for a world, built once. A world is its own key — <see cref="HalogenWorld"/> is a value, seed and all — so
    /// the whole scene's worth of marching the twin 6.5 million times is paid on the first frame that shows the planet and
    /// never again. Four worlds are kept. The erosion switch is not part of the key: the map is the same with the filter
    /// on or off, since at its footprint the filter lays nothing (see <see cref="Heights"/>).
    /// </summary>
    public static Map Of(HalogenWorld w, int width = 3600, int height = 1800)
    {
        if (w.Erosion != 1) w = w with { Erosion = 1 };
        lock (Gate)
        {
            if (Cached.TryGetValue(w, out var hit) && hit.Width == width && hit.Height == height) return hit;
            var map = Build(w, width, height);
            Cached[w] = map;
            Order.Enqueue(w);
            while (Order.Count > 4) Cached.Remove(Order.Dequeue());
            return map;
        }
    }

    /// <summary>The one float the shader reads when a scene holds no halogen planet, the same array every time, so that
    /// nothing counts it as a change and re-uploads it.</summary>
    public static readonly float[] None = [0f];

    static float[]? _joined;
    static float[][] _joinedOf = [];

    /// <summary>Several worlds' maps end to end for the one lakes buffer, the same array again while the parts are the
    /// same arrays — the buffer is 26 MB a world, and a frame that changed nothing must not upload it again.</summary>
    public static float[] Join(IReadOnlyList<float[]> parts)
    {
        if (parts.Count == 0) return None;
        if (parts.Count == 1) return parts[0];
        lock (Gate)
        {
            if (_joined is not null && _joinedOf.Length == parts.Count)
            {
                var same = true;
                for (var i = 0; i < parts.Count && same; i++) same = ReferenceEquals(_joinedOf[i], parts[i]);
                if (same) return _joined;
            }
            var all = new float[parts.Sum(p => p.Length)];
            var at = 0;
            foreach (var p in parts) { p.CopyTo(all, at); at += p.Length; }
            _joinedOf = [.. parts];
            return _joined = all;
        }
    }
}
