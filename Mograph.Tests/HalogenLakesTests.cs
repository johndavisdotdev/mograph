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
        // A basin straddling the seam at x = 0: wrapping, it is one basin and fills to its rim; not wrapping, the seam
        // cuts it and the grid's open edge drains it away.
        const int w = 32, h = 16;
        var g = new float[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var dx = Math.Min(x, w - x);                             // distance from the seam, wrapping
                // the grid's own top and bottom rows are the open edge, where the liquid leaves; a rim of 7 between them
                // and a floor of 1 that straddles the seam
                g[y * w + x] = y is 0 or h - 1 ? 0f : y is >= 2 and <= h - 3 && dx < 4 ? 1f : 7f;
            }
        var wrapped = HalogenLakes.LevelOf(g, HalogenLakes.Fill(g, w, h, true));
        var cut = HalogenLakes.LevelOf(g, HalogenLakes.Fill(g, w, h, false));
        Assert.True(Math.Abs(wrapped[8 * w + 0] - 7f) < 1e-5f, $"wrapping, the seam cell holds {wrapped[8 * w + 0]}, not the rim's 7");
        Assert.True(Math.Abs(wrapped[8 * w + 2] - 7f) < 1e-5f, $"wrapping, a cell east of the seam holds {wrapped[8 * w + 2]}, not 7");
        Assert.True(Math.Abs(wrapped[8 * w + w - 2] - 7f) < 1e-5f, $"wrapping, a cell west of the seam holds {wrapped[8 * w + w - 2]}, not 7");
        Assert.True(float.IsNaN(cut[8 * w + 0]), $"not wrapping, the seam cell still holds a lake at {cut[8 * w + 0]}");
        log.WriteLine($"wrapped row 8: " + string.Join(" ", Enumerable.Range(0, w).Select(x => float.IsNaN(wrapped[8 * w + x]) ? "." : $"{wrapped[8 * w + x]:0}")));
        log.WriteLine($"cut row 8:     " + string.Join(" ", Enumerable.Range(0, w).Select(x => float.IsNaN(cut[8 * w + x]) ? "." : $"{cut[8 * w + x]:0}")));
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
    public void NoLiquidAboveTheFrostLine()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Frost where the air at the pool's own surface is below chlorine's triple point, 172.17 K — that is, where the
        // surface is above the world's frost line (phys[1].w, +Inf when the air never gets that cold). Three worlds: the
        // default (frost line 9.28 km, so every rift lake is liquid), a cold one whose frost line is under the datum, and
        // a warm one that never freezes. The map holds the spill surface in every cell, so whether a place is wet is the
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
            gs[k].Lake = new LookInfo { X = lakes.Count, Y = gw, Z = gh, W = 0 };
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
}
