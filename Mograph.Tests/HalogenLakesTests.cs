using System.Numerics;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The halogen planet's chlorine lakes: the priority-flood (Barnes, Lehman and Mulla 2014) on synthetic grids, the
/// longitude–latitude map of the real world's basin levels, and the shader's reading of that map — where a level renders
/// as liquid and where as frost.
/// </summary>
public class HalogenLakesTests(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();            // 3390 km, peaks 25 km, rifts 9 km, seed 1

    /// <summary>A grid printed small enough to read in a failure.</summary>
    static string Show(float[] v, int w, int h, int step = 1)
    {
        var s = new System.Text.StringBuilder();
        for (var y = h - 1; y >= 0; y -= step)
        {
            for (var x = 0; x < w; x += step) s.Append(float.IsNaN(v[y * w + x]) ? "   ." : $"{v[y * w + x],4:0.0}");
            s.Append('\n');
        }
        return s.ToString();
    }

    // ── the pure priority-flood on synthetic grids ──

    [Fact]
    public void Fill_Bowl_FillsToTheRim()
    {
        // A 32×32 bowl: the rim (the grid's edge ring) at 5, the floor dipping to 0 at the centre. The flood starts at
        // the grid's open edge, which is the rim itself, so every cell under 5 fills to 5 and the rim holds no lake.
        const int n = 32;
        var h = new float[n * n];
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var r = Math.Max(Math.Abs(x - (n - 1) / 2.0), Math.Abs(y - (n - 1) / 2.0)) / ((n - 1) / 2.0);
                h[y * n + x] = (float)(5 * r * r);
            }
        var filled = HalogenLakes.Fill(h, n, n, false);
        var level = HalogenLakes.LevelOf(h, filled);
        for (var i = 0; i < h.Length; i++)
        {
            if (h[i] >= 5f) Assert.True(float.IsNaN(level[i]), $"cell {i % n},{i / n} at {h[i]} is at or above the rim but holds a lake at {level[i]}");
            else Assert.True(Math.Abs(level[i] - 5f) < 1e-5f, $"cell {i % n},{i / n} at {h[i]} holds {level[i]}, not the rim's 5");
        }
        log.WriteLine($"bowl levels (every 4th cell):\n{Show(level, n, n, 4)}");
    }

    [Fact]
    public void Fill_TwoBasins_DifferentLevels()
    {
        // Two square basins in one grid, their rims at 5 and 3, the ground between them and the grid's edge at 0.
        const int w = 64, h = 32;
        var g = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                g[y * w + x] = 0f;
                if (x >= 4 && x < 28 && y >= 4 && y < 28) g[y * w + x] = x is >= 5 and < 27 && y is >= 5 and < 27 ? 1f : 5f;
                if (x >= 36 && x < 60 && y >= 4 && y < 28) g[y * w + x] = x is >= 37 and < 59 && y is >= 5 and < 27 ? 2f : 3f;
            }
        var filled = HalogenLakes.Fill(g, w, h, false);
        var level = HalogenLakes.LevelOf(g, filled);
        Assert.True(Math.Abs(level[12 * w + 12] - 5f) < 1e-5f, $"the left basin holds {level[12 * w + 12]}, not 5");
        Assert.True(Math.Abs(level[12 * w + 48] - 3f) < 1e-5f, $"the right basin holds {level[12 * w + 48]}, not 3");
        Assert.True(float.IsNaN(level[1 * w + 1]), $"the ground outside holds a lake at {level[1 * w + 1]}");
        log.WriteLine($"two basins (every 2nd cell):\n{Show(level, w, h, 2)}");
    }

    [Fact]
    public void Fill_SpillChain()
    {
        // A high basin (floor 6) spills over a saddle at 10 into a lower one (floor 1), which spills over a saddle at 4
        // to the open edge. Each fills to its own spill height, not to the other's.
        const int w = 48, h = 16;
        var g = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                // a wall of 20 everywhere, cut by the chain below
                g[y * w + x] = 20f;
                if (y is < 2 or >= 14) continue;
                if (x < 8) g[y * w + x] = 0f;                           // the plain at the open edge
                else if (x < 10) g[y * w + x] = 4f;                      // the lower basin's saddle
                else if (x < 24) g[y * w + x] = 1f;                      // the lower basin
                else if (x < 26) g[y * w + x] = 10f;                     // the higher basin's saddle
                else if (x < 46) g[y * w + x] = 6f;                      // the higher basin
            }
        var filled = HalogenLakes.Fill(g, w, h, false);
        var level = HalogenLakes.LevelOf(g, filled);
        Assert.True(Math.Abs(level[8 * w + 16] - 4f) < 1e-5f, $"the lower basin holds {level[8 * w + 16]}, not its saddle's 4");
        Assert.True(Math.Abs(level[8 * w + 36] - 10f) < 1e-5f, $"the higher basin holds {level[8 * w + 36]}, not its saddle's 10");
        Assert.True(float.IsNaN(level[8 * w + 4]), $"the plain holds a lake at {level[8 * w + 4]}");
        log.WriteLine($"spill chain, row 8: " + string.Join(" ", Enumerable.Range(0, w).Select(x => float.IsNaN(level[8 * w + x]) ? "." : $"{level[8 * w + x]:0}")));
    }

    [Fact]
    public void Fill_WrapsInLongitude()
    {
        // Two chambers either side of a wall, joined only across the seam at x = 0, each enclosed on its own non-seam
        // sides by a rim of its own: 7 east of the seam, 5 west. Wrapping, they are one basin and fill to the lower rim,
        // 5 on both sides. With the neighbour step not wrapping, each is closed by its own rim and fills to it: 7 east,
        // 5 west. The outlets are named and identical in both runs, so what the two differ in is the wrap itself and not
        // which cells the flood starts from.
        const int w = 32, h = 16;
        var g = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                g[y * w + x] =
                    y is 0 or h - 1 ? 0f                          // the open edge, outside both rims: where it drains
                    : x is 15 or 16 ? 20f                         // the wall, two cells wide so no diagonal slips past
                    : y is 1 or h - 2 ? (x < 15 ? 7f : 5f)        // the rims
                    : x < 15 ? 1f : 2f;                           // the floors
        int[] outlets = [.. Enumerable.Range(0, w).Concat(Enumerable.Range(0, w).Select(x => (h - 1) * w + x))];
        var wrapped = HalogenLakes.LevelOf(g, HalogenLakes.Fill(g, w, h, true, outlets));
        var cut = HalogenLakes.LevelOf(g, HalogenLakes.Fill(g, w, h, false, outlets));
        const int row = 8;
        log.WriteLine("wrapped row 8: " + string.Join(" ", Enumerable.Range(0, w).Select(x => float.IsNaN(wrapped[row * w + x]) ? "." : $"{wrapped[row * w + x]:0}")));
        log.WriteLine("cut row 8:     " + string.Join(" ", Enumerable.Range(0, w).Select(x => float.IsNaN(cut[row * w + x]) ? "." : $"{cut[row * w + x]:0}")));
        foreach (var x in new[] { 0, 7, 14 })
            Assert.True(Math.Abs(wrapped[row * w + x] - 5f) < 1e-5f,
                $"wrapping, the east chamber at x={x} holds {wrapped[row * w + x]}, not the west rim's 5 reached through the seam");
        foreach (var x in new[] { 17, 24, 31 })
            Assert.True(Math.Abs(wrapped[row * w + x] - 5f) < 1e-5f,
                $"wrapping, the west chamber at x={x} holds {wrapped[row * w + x]}, not its own rim's 5");
        foreach (var x in new[] { 0, 7, 14 })
            Assert.True(Math.Abs(cut[row * w + x] - 7f) < 1e-5f,
                $"without the wrap the east chamber is closed by its own rim, so x={x} should hold 7, not {cut[row * w + x]}");
        foreach (var x in new[] { 17, 24, 31 })
            Assert.True(Math.Abs(cut[row * w + x] - 5f) < 1e-5f,
                $"without the wrap the west chamber still holds 5, not {cut[row * w + x]}, at x={x}");
    }

    // ── the real world's map ──

    [Fact]
    public void Levels_AreFlatWithinABasin()
    {
        // On the real world, every cell of one connected lake shares one level: flood the level map itself (4-connected
        // over cells that hold a lake, wrapping in longitude) and check each component's spread.
        var map = HalogenLakes.Build(W, 900, 450);
        var (w, h) = (map.Width, map.Height);
        var seen = new bool[w * h];
        var comps = new List<(int Cells, double Lo, double Hi)>();
        for (var s = 0; s < w * h; s++)
        {
            if (seen[s] || float.IsNaN(map.Level[s])) continue;
            var stack = new Stack<int>(); stack.Push(s); seen[s] = true;
            int cells = 0; double lo = double.MaxValue, hi = double.MinValue;
            while (stack.Count > 0)
            {
                var c = stack.Pop(); cells++;
                lo = Math.Min(lo, map.Level[c]); hi = Math.Max(hi, map.Level[c]);
                int x = c % w, y = c / w;
                foreach (var (nx, ny) in new[] { ((x + 1) % w, y), ((x + w - 1) % w, y), (x, y - 1), (x, y + 1) })
                {
                    if (ny < 0 || ny >= h) continue;
                    var nb = ny * w + nx;
                    if (seen[nb] || float.IsNaN(map.Level[nb])) continue;
                    seen[nb] = true; stack.Push(nb);
                }
            }
            comps.Add((cells, lo, hi));
        }
        var big = comps.Where(c => c.Cells >= 20).OrderByDescending(c => c.Cells).ToList();
        log.WriteLine($"{comps.Count} lakes over {w}×{h} cells ({comps.Sum(c => c.Cells)} cells hold chlorine, " +
            $"{100.0 * comps.Sum(c => c.Cells) / (w * h):0.00}% of the planet); {big.Count} of 20 cells or more");
        foreach (var c in big.Take(8)) log.WriteLine($"  {c.Cells,6} cells, level {c.Lo:0.0000} to {c.Hi:0.0000} km (spread {(c.Hi - c.Lo) * 1000:0.000} m)");
        Assert.True(big.Count > 0, "no lake of 20 cells or more on the whole planet");
        foreach (var c in big) Assert.True(c.Hi - c.Lo < 1e-4, $"a lake of {c.Cells} cells spans {c.Lo:0.0000} to {c.Hi:0.0000} km");
    }

    [Fact]
    public void Build_EmitsTheSpillLevelAndTheDepthUnderIt()
    {
        // Ruling AW: the flood also emits the basin's spill level per cell and the depth under it, for the gas-pool and
        // erosion work, instead of a second flood being written. The spill is the surface the flood filled to (the ground
        // itself where nothing ponds) and the depth is how far the ground lies under it.
        var map = HalogenLakes.Build(W, 360, 180);
        Assert.Equal(360 * 180, map.Level.Length);
        Assert.Equal(map.Level.Length, map.Spill.Length);
        Assert.Equal(map.Level.Length, map.Depth.Length);
        var ponded = 0;
        for (var i = 0; i < map.Level.Length; i++)
        {
            Assert.True(map.Depth[i] >= 0, $"cell {i} has a negative depth {map.Depth[i]}");
            Assert.True(float.IsFinite(map.Spill[i]), $"cell {i} has a spill level of {map.Spill[i]}");
            if (map.Depth[i] > 0) { ponded++; Assert.Equal(map.Spill[i], map.Level[i]); }
            else Assert.True(float.IsNaN(map.Level[i]), $"cell {i} has no depth but holds a lake at {map.Level[i]}");
        }
        var deep = map.Depth.Where(d => d > 0).OrderBy(d => d).ToArray();
        log.WriteLine($"{ponded} of {map.Level.Length} cells pond; deepest {map.Depth.Max() * 1000:0} m, spill {map.Spill.Min():0.00} to {map.Spill.Max():0.00} km");
        log.WriteLine($"  depth of a ponded cell: 10th {deep[deep.Length / 10] * 1000:0.000} m, median {deep[deep.Length / 2] * 1000:0.0} m, " +
            $"90th {deep[deep.Length * 9 / 10] * 1000:0} m; under 2 m: {deep.Count(d => d < .002f)} ({100.0 * deep.Count(d => d < .002f) / deep.Length:0}%)");
        Assert.True(ponded > 0, "nothing ponds anywhere on the planet");
    }

    [Fact]
    public void Levels_IsTheMapsLevels()
    {
        var map = HalogenLakes.Build(W, 180, 90);
        Assert.Equal(map.Level, HalogenLakes.Levels(W, 180, 90));
    }

    // ── the shader reads the map, and decides liquid or frost ──

    [Fact]
    public void Sentinel_ReadsAsNoLake_AndABasinsLevelCarriesIntoTheDryCellsBesideIt()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // The two halves of the fix to the map the shader reads. A cell with no pool holds NoLake, and the shader reads
        // it as no pool and shades dry rock. A cell beside a pool is dry too, but the shore between them is a contour of
        // the ground, not the edge of a 5.92 km cell: the gather renormalises over the corners that hold a pool, so the
        // basin's own level carries unchanged into the cell beside it and the shore is where that level crosses the
        // ground. Both are pinned on the GPU, because both are the shader's arithmetic and not the twin's.
        const int gw = 8, gh = 4;
        var level = new float[gw * gh];
        for (var c = 0; c < level.Length; c++) level[c] = HalogenLakes.NoLake;
        const float lake = 2.5f;
        int[] wet = [1 * gw + 2, 1 * gw + 3, 2 * gw + 2, 2 * gw + 3];     // one basin, four cells, one level
        foreach (var c in wet) level[c] = lake;

        var g = HalogenPack.Pack(W, 11);
        g.Lake = new LookInfo { X = 0, Y = gw, Z = gh, W = -1 };                // levels only: no basin-depth plane
        // the four cells' own centres, a dry cell's centre two cells away, and the point halfway between a wet centre
        // and the dry cell east of it — on the boundary of the map's cells, where a plain bilinear would halve the level
        var pts = new List<(string what, D3 q, bool pool)>();
        foreach (var c in wet) pts.Add(($"wet cell {c}", HalogenLakes.Direction(gw, gh, c % gw, c / gw), true));
        pts.Add(("a cell with no pool, two cells east", HalogenLakes.Direction(gw, gh, 5, 1), false));
        pts.Add(("a cell no pool reaches at all", HalogenLakes.Direction(gw, gh, 6, 3), false));
        var a = HalogenLakes.Direction(gw, gh, 3, 1);
        var b = HalogenLakes.Direction(gw, gh, 4, 1);
        pts.Add(("the cell edge east of the basin", (a + b).Normalized, true));

        var input = new List<Vector4>();
        foreach (var (_, q, _) in pts)
        {
            var p = q * (1 + lake / W.RadiusKm) * (1 - 1e-4);              // just under the level, so a pool reads wet
            input.Add(new Vector4((float)p.X, (float)p.Y, (float)p.Z, 0));
            input.Add(new Vector4(0, 0, 0, 0));
        }

        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var res = probe.Lakes([g], HalogenLakes.Packed(new HalogenLakes.Map(gw, gh, level, level, level)), [.. input]);
                for (var k = 0; k < pts.Count; k++)
                {
                    var (what, _, hasPool) = pts[k];
                    log.WriteLine($"{probe}: {what} -> level {res[k].X:0.0000}, wet {res[k].Z:0}");
                    Assert.True((res[k].Z > .5f) == hasPool, $"{probe}: {what} reads {(res[k].Z > .5f ? "wet" : "dry")}");
                    if (hasPool)
                        Assert.True(Math.Abs(res[k].X - lake) < 1e-4f,
                            $"{probe}: {what} reads its surface at {res[k].X}, not the basin's own {lake} — the gather is not renormalising");
                }
            }
    }

    [Fact]
    public void FreeDrainingGroundHoldsNoChlorine()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // The map is a 5.92 km grid; the ground the march hits is sampled at a metre. Ground that drains freely must
        // read dry, and read dry for a reason — not because a coarse copy of the height field happened to land under a
        // fine sample of the same field, which is half the time by construction, the dropped detail having zero mean.
        // Two bounds, both exact, over 4000 random places:
        //   · a place no pool's cell touches (none of the four the shader gathers) must read dry. No tolerance.
        //   · a place beside a pool may read wet — that is the one-cell carry that makes the shore a contour of the
        //     ground rather than of the map — but only where the ground really is under the surface the basin holds.
        var m = HalogenLakes.Of(W);
        var rng = new Random(71);
        double R = W.RadiusKm, fp = 1.5e-6;                       // a metre at 3390 km, the march's own near field

        // the four cells the shader gathers at a direction, and its own x and y, so the twin reads the same corners
        (int[] cells, int cell) Corners(D3 q)
        {
            double lat = Math.Asin(Math.Clamp(q.Z, -1, 1)), lon = Math.Atan2(q.Y, q.X);
            if (lon < 0) lon += 2 * Math.PI;
            double x = lon * (m.Width / (2 * Math.PI)) - .5, y = (lat + Math.PI / 2) * (m.Height / Math.PI) - .5;
            int i0 = (((int)Math.Floor(x) % m.Width) + m.Width) % m.Width, i1 = (i0 + 1) % m.Width;
            int j0 = Math.Clamp((int)Math.Floor(y), 0, m.Height - 1), j1 = Math.Clamp((int)Math.Floor(y) + 1, 0, m.Height - 1);
            var own = Math.Clamp((int)(y + .5), 0, m.Height - 1) * m.Width + Math.Clamp((int)(x + .5), 0, m.Width - 1) % m.Width;
            return ([j0 * m.Width + i0, j0 * m.Width + i1, j1 * m.Width + i0, j1 * m.Width + i1], own);
        }

        var qs = new List<D3>(); var hs = new List<double>(); var corners = new List<(int[] cells, int cell)>();
        for (var k = 0; k < 4000; k++)
        {
            double z = rng.NextDouble() * 2 - 1, lon = rng.NextDouble() * 2 * Math.PI, r = Math.Sqrt(1 - z * z);
            var q = new D3(r * Math.Cos(lon), r * Math.Sin(lon), z);
            qs.Add(q); hs.Add(HalogenTerrain.HeightKm(W, q, fp)); corners.Add(Corners(q));
        }

        // the magnitude of the finding this test was written for: on free-draining ground the spill surface — which the
        // shader used to be handed — is a copy of the height field at the grid's own footprint, so it stands above a
        // metre-footprint sample of the same field about half the time, and that half rendered as chlorine
        int freeCells = corners.Count(c => m.Depth[c.cell] == 0), wrong = 0;
        var gap = new List<double>();
        for (var k = 0; k < qs.Count; k++)
        {
            if (m.Depth[corners[k].cell] != 0) continue;
            var d = m.Spill[corners[k].cell] - hs[k];
            gap.Add(d);
            if (d > 0) wrong++;
        }
        gap.Sort();
        log.WriteLine($"{freeCells} of {qs.Count} places are free-draining (Depth == 0). Spill − h(1.5e-6) there: " +
            $"median {gap[gap.Count / 2] * 1000:0.0} m, 10th {gap[gap.Count / 10] * 1000:0.0} m, 90th {gap[gap.Count * 9 / 10] * 1000:0.0} m; " +
            $"{wrong} of {freeCells} ({100.0 * wrong / Math.Max(freeCells, 1):0.0}%) stand above the fine ground");

        var g = HalogenPack.Pack(W, 3100);
        g.Lake = new LookInfo { X = 0, Y = m.Width, Z = m.Height, W = -1 };    // levels only: no basin-depth plane
        // the ground's altitude handed over as it is: a float point at the surface carries its own only to 0.40 m, an
        // ulp of its length, and the bound below is a tenth of a metre
        var input = new List<Vector4>();
        for (var k = 0; k < qs.Count; k++)
        {
            input.Add(new Vector4((float)qs[k].X, (float)qs[k].Y, (float)qs[k].Z, (float)hs[k]));
            input.Add(new Vector4(0, 1, 0, 0));
        }

        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var res = probe.Lakes([g], m.Shader, [.. input]);
                var bad = new List<string>();
                int wet = 0, touching = 0, carried = 0;
                for (var k = 0; k < res.Length; k++)
                {
                    var (cs, cell) = corners[k];
                    var reach = cs.Where(c => !float.IsNaN(m.Level[c])).ToArray();
                    if (reach.Length > 0) touching++;
                    if (res[k].Z <= .5f) continue;
                    wet++;
                    if (m.Depth[cell] == 0) carried++;
                    if (reach.Length == 0)
                    {
                        if (bad.Count < 6)
                            bad.Add($"cell {cell} and all four the gather reads hold no pool, yet the shader finds chlorine " +
                                $"over ground at {hs[k]:0.000} km, surface {res[k].X:0.000} km");
                        continue;
                    }
                    var top = reach.Max(c => m.Level[c]);
                    if (hs[k] > top + 1e-4 && bad.Count < 6)
                        bad.Add($"cell {cell}: ground at {hs[k]:0.000} km reads wet, but the highest pool any cell the " +
                            $"gather reads holds stands at {top:0.000} km");
                }
                log.WriteLine($"{probe}: {wet} of {res.Length} places render wet, {carried} of them on free-draining cells " +
                    $"beside a pool ({touching} places have a pooled cell among the four the gather reads)");
                Assert.True(bad.Count == 0, $"{probe}: {string.Join("; ", bad)}");
            }
    }

    [Fact]
    public void NoLiquidAboveTheFrostLine()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Frost where the air at the pool's own surface is below chlorine's triple point, 172.17 K — that is, where the
        // surface is above the world's frost line (phys[1].w, +Inf when the air never gets that cold). Three worlds: the
        // default (frost line 9.28 km, so every rift lake is liquid), a cold one whose frost line is under the datum, and
        // a warm one that never freezes. The probe does not carry a copy of that rule: it calls halFrozen, which is the
        // one halogenGround's own frost branch calls, so changing the threshold, the sign or the quantity in either
        // changes both and this test sees it. The map holds a surface in every cell, so whether a place is wet is the
        // comparison the march makes — the surface against the ground under it — and the probe's sample points stand in
        // for that ground: half a km under the surface for the wet ones, half a km over it for the dry. The surfaces are
        // put in by hand so they straddle each frost line.
        HalogenWorld[] ws = [W, W with { DatumK = 160 }, W with { DatumK = 260 }];
        var frost = ws.Select(HalogenAir.FrostLineKm).ToArray();
        log.WriteLine($"frost lines: {string.Join(", ", frost.Select(f => $"{f:0.000} km"))}");

        const int gw = 16, gh = 8;
        double[] levels = [-9, -6, -3, -1, 0, 1, 3, 6, 9, 9.2, 9.3, 12, 20, 25];
        double Spill(int c) => levels[c % levels.Length];
        bool Wet(int c) => c % 2 == 0;
        var gs = new GpuWorld[ws.Length];
        var lakes = new List<float>();
        for (var k = 0; k < ws.Length; k++)
        {
            gs[k] = HalogenPack.Pack(ws[k], 3100);
            gs[k].Lake = new LookInfo { X = lakes.Count, Y = gw, Z = gh, W = -1 };   // levels only
            for (var c = 0; c < gw * gh; c++) lakes.Add((float)Spill(c));
        }

        // one point per cell, on the cell's own centre direction, at the altitude that makes it wet or dry
        var input = new List<Vector4>();
        var want = new List<(int World, int Cell)>();
        for (var k = 0; k < ws.Length; k++)
            for (var c = 0; c < gw * gh; c++)
            {
                var r = 1 + (Spill(c) + (Wet(c) ? -.5 : .5)) / ws[k].RadiusKm;
                var q = HalogenLakes.Direction(gw, gh, c % gw, c / gw) * r;
                input.Add(new Vector4((float)q.X, (float)q.Y, (float)q.Z, 0));
                input.Add(new Vector4(k, 0, 0, 0));
                want.Add((k, c));
            }

        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var res = probe.Lakes(gs, [.. lakes], [.. input]);
                for (var i = 0; i < res.Length; i++)
                {
                    var (k, c) = want[i];
                    Assert.Equal(c, (int)res[i].W);                       // the cell the shader read: the lon-lat indexing agrees
                    Assert.True(Math.Abs(res[i].X - Spill(c)) < 2e-3,
                        $"{probe}: world {k} cell {c}: the bilinear reads {res[i].X} at the cell's centre, the map holds {Spill(c)}");
                    Assert.True((res[i].Z > .5f) == Wet(c),
                        $"{probe}: world {k} cell {c}: the shader finds the ground at {Spill(c) + (Wet(c) ? -.5 : .5)} km " +
                        $"{(res[i].Z > .5f ? "under" : "over")} a surface at {Spill(c)} km");
                    var frozen = Spill(c) > frost[k];
                    Assert.True((res[i].Y > .5f) == frozen,
                        $"{probe}: world {k} ({ws[k].DatumK} K datum, frost line {frost[k]:0.000} km): a pool at {Spill(c)} km renders as " +
                        $"{(res[i].Y > .5f ? "frost" : "liquid")}, but the air there is {HalogenAir.TemperatureK(ws[k], Spill(c)):0.00} K");
                }
                var froze = res.Count(r => r.Y > .5f && r.Z > .5f);
                log.WriteLine($"{probe}: {res.Count(r => r.Z > .5f)} wet places read, {froze} render as frost");
            }
    }

    // ── Task 8, Ruling DZ: a frame's ray step that ends inside the chlorine ──

    /// <summary>The camera of Task 5's pose (HalogenDeterminismTests.T5Pose) in the planet's object space (planet radii),
    /// and the direction through pixel (60, 290) of a 1920×1080 frame: a ray onto the lake whose surface it crosses
    /// 37 km out and whose bed it meets 77 km out (the twin's march, below). That pixel is inside the red, vertically
    /// streaked patch on the lake's left (x ≈ 25–160, y ≈ 262–318 in reports/stills/task8a-t5-metered.png).</summary>
    static (D3 O, D3 D, double Pix, double FirstStepKm) T5Ray()
    {
        var (scene, _) = HalogenDeterminismTests.T5Pose();
        var cam = scene.Camera;
        double objR = Mograph.Controls.Layers.MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
        var o = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z) * (1 / (4 * objR));
        var (f, rt, up) = KerrMath.Basis(cam);
        const int Wd = 1920, Ht = 1080; const double x = 60, y = 290;
        var tanY = Math.Tan(cam.Fov * Math.PI / 360);
        double sx = ((x + .5) / Wd * 2 - 1) * tanY * Wd / Ht, sy = (1 - (y + .5) / Ht * 2) * tanY;
        var d = new D3(f.X + sx * rt.X + sy * up.X, f.Y + sx * rt.Y + sy * up.Y, f.Z + sx * rt.Z + sy * up.Z).Normalized;
        // Kerr.metal's flatTrace: the camera's first straight step is 0.05 world units (ds = clamp(0.06·0 + 0.05, ...));
        // the planet is the unit sphere's mesh at scale 4
        return (o, d, 2 * tanY / Ht, .05 / (4 * objR) * W.RadiusKm);
    }

    /// <summary>
    /// Ruling DZ, the T5 lake's streaked patch. A frame traces a ray in straight steps (Kerr.metal's flatTrace: 0.05
    /// world units first, 42.4 km at this planet's scale, then growing), and draws a halogen planet on each step's piece
    /// with halSegHit. A ray whose first step ends after it has gone into the lake but before it reaches the bed found
    /// the pool's surface on that step with no bed in it, so it measured the chlorine to the step's end and the shading
    /// read the "bed" there — kilometres short, in the middle of the liquid, the ground under that point standing in
    /// for it. The patch is those rays: its edges are where the step's end meets the surface and the bed.
    /// <para>On one ray of the patch (T5Ray), the whole segment and the segment cut at the first step's end must give
    /// the same surface and the same chlorine: the twin's crossing and bed (in double, its own march) fix both.</para>
    /// </summary>
    [Fact]
    public void SegHit_StepEndingInTheLiquid_StillFindsTheBed()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (o, d, pix, step) = T5Ray();
        double R = W.RadiusKm;
        var m = HalogenLakes.Of(W);
        // the twin: the bed along the ray (marched, then bisected) and the lake surface the shader crosses there
        double Clear(double km) { var p = o + d * (km / R); var r = p.Length; return (r - 1) * R - HalogenTerrain.HeightKm(W, p * (1 / r), Math.Max(pix * km / R, 1e-9)); }
        double t = 0, g = Clear(0), bed = double.NaN;
        while (t < 300)
        {
            var tn = t + Math.Max(g / 3, pix * t * .5 + 1e-4); var gn = Clear(tn);
            if (gn <= 0) { double lo = t, hi = tn; for (var i = 0; i < 50; i++) { var mid = (lo + hi) / 2; if (Clear(mid) > 0) lo = mid; else hi = mid; } bed = lo; break; }
            t = tn; g = gn;
        }
        var bq = (o + d * (bed / R)).Normalized;
        double lat = Math.Asin(bq.Z), lon = Math.Atan2(bq.Y, bq.X); if (lon < 0) lon += 2 * Math.PI;
        int ci = (int)(lon / (2 * Math.PI) * m.Width), cj = (int)((lat + Math.PI / 2) / Math.PI * m.Height);
        double level = m.Level[cj * m.Width + ci];
        double b = D3.Dot(o, d), c = D3.Dot(o, o) - Math.Pow(1 + level / R, 2);
        var surface = (-b - Math.Sqrt(b * b - c)) * R;
        log.WriteLine($"twin: surface {level:0.000} km crossed {surface:0.00} km out, bed {bed:0.00} km out; the first step ends {step:0.00} km out");
        Assert.InRange(step, surface + 1, bed - 1);                      // the step ends in the liquid: the case at issue

        var bodyScene = PackedScene();
        Vector4 V(D3 v, double w) => new((float)v.X, (float)v.Y, (float)v.Z, (float)w);
        var full = 120.0;
        var cases = new List<Vector4>();
        foreach (var end in new[] { full, step, .5 * (surface + bed) })
        {
            cases.Add(V(o, 1)); cases.Add(V(o + d * (end / R), 0)); cases.Add(V(o, pix)); cases.Add(new(0, 1, 1, 0));
        }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var r = p.SegHit([bodyScene.Worlds[0], default], bodyScene.Looks, bodyScene.Lakes, [.. cases]);
        var ends = new[] { full, step, .5 * (surface + bed) };
        for (var k = 0; k < r.Length; k++)
            log.WriteLine($"segment to {ends[k]:0.00} km: hit {r[k].Hit}, surface {r[k].Th * ends[k]:0.00} km out, chlorine {r[k].WetKm:0.00} km");
        Assert.True(r[0].Hit);
        Assert.Equal(surface, r[0].Th * full, .3);
        Assert.Equal(bed - surface, r[0].WetKm, .5);
        for (var k = 1; k < r.Length; k++)
        {
            Assert.True(r[k].Hit, $"the segment to {ends[k]:0.00} km found nothing");
            Assert.Equal(surface, r[k].Th * ends[k], .3);
            Assert.True(Math.Abs(r[k].WetKm - r[0].WetKm) < .5,
                $"the segment to {ends[k]:0.00} km measured {r[k].WetKm:0.00} km of chlorine, the whole ray {r[0].WetKm:0.00}: it stopped at the step's end");
        }
    }

    /// <summary>The default world's looks, packed as a frame packs them: a star (look 0) and the planet (look 1, world 0),
    /// both of object radius 1, pools and storms off.</summary>
    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) PackedScene()
    {
        var starMesh = new Mograph.Controls.Layers.MeshLayer(Mograph.Controls.Layers.MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new Mograph.Controls.Layers.MeshLayer(Mograph.Controls.Layers.MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new Mograph.Controls.Layers.StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        var pl = new Mograph.Controls.Layers.PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("pools", 0.0), ("stormCover", 0.0) })
            pl.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, pl], mm => Array.IndexOf(meshes, mm), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }
}
