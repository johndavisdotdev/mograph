using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The valley gas pools (Task 6c, Ruling CY): a designed render layer for a still scene — a thin, level-topped, optically
/// thick Cl₂ layer lying in the basins the lake map already holds, its top a lake's flat surface, its density constant
/// under a smooth top over the last tenth of its thickness. No release, dispersion or flow model is involved: the shape
/// is set by design from the basin-depth field (Rulings AO, AY, BP) and only the optics are physical (Task 1's k-terms,
/// Task 6's phase and source path). Colour is measured as linear radiance through a probe (Ruling DA).
/// </summary>
public class HalogenPoolTests(ITestOutputHelper log)
{
    const double Teff = 3100;
    static readonly HalogenWorld W = new(StormCover: 0);   // Task 7's storms off: the pools' contract is the clear air's
    static double R => W.RadiusKm;

    /// <summary>A halogen planet and its star packed as the renderer packs them, pools on or off.</summary>
    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) Scene(bool pools = true, double teff = Teff)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        star.Params().First(q => q.Id == "temperature").Set(teff);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("multiScatter", 1.0),
            ("pools", pools ? 1.0 : 0.0), ("stormCover", 0.0) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }

    static Vector4 V(D3 q, double w) => new((float)q.X, (float)q.Y, (float)q.Z, (float)w);

    /// <summary>A random direction inside cell c of the map (the cell's own lon–lat rectangle).</summary>
    static D3 InCell(HalogenLakes.Map m, int c, Random rng, double margin = 0)
    {
        int i = c % m.Width, j = c / m.Width;
        var lat = -Math.PI / 2 + (j + margin + (1 - 2 * margin) * rng.NextDouble()) * Math.PI / m.Height;
        var lon = (i + margin + (1 - 2 * margin) * rng.NextDouble()) * 2 * Math.PI / m.Width;
        return new D3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
    }

    /// <summary>The biggest basin whose pool is a full <see cref="HalogenPool.MaxKm"/> thick, and its cells whose eight
    /// neighbours are all in it (so every direction inside one gathers that basin's cells only).</summary>
    static (int[] Cells, float Level, float Thick) Basin(HalogenLakes.Map m, Func<float, bool>? atLevel = null)
    {
        var id = HalogenPool.Basins(m);
        var size = new Dictionary<int, int>();
        foreach (var b in id) if (b >= 0) size[b] = size.GetValueOrDefault(b) + 1;
        var th = HalogenPool.Of(m);
        foreach (var (b, _) in size.OrderByDescending(kv => kv.Value))
        {
            var cells = Enumerable.Range(0, id.Length).Where(c => id[c] == b).ToArray();
            if (th[cells[0]] < HalogenPool.MaxKm * .999f) continue;
            if (atLevel is not null && !atLevel(m.Level[cells[0]])) continue;
            var inner = cells.Where(c =>
            {
                int i = c % m.Width, j = c / m.Width;
                if (j == 0 || j == m.Height - 1) return false;
                for (var dj = -1; dj <= 1; dj++)
                    for (var di = -1; di <= 1; di++)
                        if (id[(j + dj) * m.Width + (i + di + m.Width) % m.Width] != b) return false;
                return true;
            }).ToArray();
            if (inner.Length >= 50) return (inner, m.Level[cells[0]], th[cells[0]]);
        }
        throw new InvalidOperationException("no full-thickness basin with 50 inner cells");
    }

    [Fact]
    public void Thickness_IsTheBasinsDepth_CappedAtTheMax()
    {
        // the twin, on a small grid: every cell of a basin carries the same thickness, the basin's own depth (its level
        // over its lowest cell) or POOL_MAX_M, whichever is less; a cell with no lake carries none
        var m = HalogenLakes.Build(W, 360, 180);
        var id = HalogenPool.Basins(m);
        var th = HalogenPool.Thickness(m);
        var depth = new Dictionary<int, float>();
        for (var c = 0; c < id.Length; c++)
        {
            if (id[c] < 0) { Assert.Equal(HalogenLakes.NoLake, th[c]); continue; }
            depth[id[c]] = Math.Max(depth.GetValueOrDefault(id[c]), m.Depth[c]);
        }
        Assert.True(depth.Count > 3, $"only {depth.Count} basins on a 360x180 grid");
        for (var c = 0; c < id.Length; c++)
            if (id[c] >= 0) Assert.Equal((float)Math.Min(depth[id[c]], HalogenPool.MaxKm), th[c]);
        log.WriteLine($"{depth.Count} basins; {depth.Values.Count(d => d >= HalogenPool.MaxKm)} at full thickness");
    }

    [Fact]
    public void Top_IsLevel_AcrossABasin()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, _, lakes) = Scene();
        var m = HalogenLakes.Of(W);
        var (cells, level, thick) = Basin(m);
        var rng = new Random(3);
        var input = new List<Vector4>();
        for (var k = 0; k < 2000; k++) { input.Add(V(InCell(m, cells[rng.Next(cells.Length)], rng), level - 1)); input.Add(new(0, 0, 0, 0)); }
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var res = probe.Pools(worlds, lakes, [.. input]);
                double lo = res.Min(r => r.X), hi = res.Max(r => r.X);
                log.WriteLine($"{probe}: {cells.Length} inner cells of a basin at {level:0.000} km, thickness {thick * 1000:0} m: tops {lo:0.000000} to {hi:0.000000} km ({(hi - lo) * 1e3:0.000} m)");
                Assert.All(res, r => Assert.True(r.W > .5, "every direction inside the basin reads a pool"));
                Assert.True((hi - lo) * 1e3 < 1, $"{probe}: the top varies by {(hi - lo) * 1e3:0.000} m across one basin");
                Assert.True(Math.Abs(lo - (level + thick)) * 1e3 < 1, $"{probe}: the top is {lo:0.0000} km, not the level plus the thickness ({level + thick:0.0000})");
            }
    }

    [Fact]
    public void Pool_AbsentOnRidges()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, _, lakes) = Scene();
        var m = HalogenLakes.Of(W);
        var rng = new Random(5);
        // cells whose depth is 0, at their centres (where the gather reads that cell alone), and cells whose depth and
        // whose eight neighbours' depths are all 0, anywhere inside: no pool, and no column of it
        var input = new List<Vector4>(); var at = new List<double>();
        int centres = 0, inside = 0;
        while (centres + inside < 4000)
        {
            var c = rng.Next(m.Depth.Length);
            if (m.Depth[c] != 0) continue;
            int i = c % m.Width, j = c / m.Width;
            var dry = j > 0 && j < m.Height - 1;
            for (var dj = -1; dj <= 1 && dry; dj++)
                for (var di = -1; di <= 1 && dry; di++) dry = m.Depth[(j + dj) * m.Width + (i + di + m.Width) % m.Width] == 0;
            var q = centres <= inside || !dry ? HalogenLakes.Direction(m.Width, m.Height, i, j) : InCell(m, c, rng);
            if (centres <= inside || !dry) centres++; else inside++;
            var g = m.Spill[c] - m.Depth[c];
            input.Add(V(q, g - .05)); input.Add(new(0, 0, 0, 0));
        }
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var res = probe.Pools(worlds, lakes, [.. input]);
                var wet = res.Count(r => r.W > 0 || r.Z != 0);
                log.WriteLine($"{probe}: {centres} dry cell centres and {inside} points inside wholly dry neighbourhoods: {wet} read a pool");
                Assert.Equal(0, wet);
            }
    }

    [Fact]
    public void Pool_OpticalDepth_MatchesDesign()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, _, lakes) = Scene();
        var m = HalogenLakes.Of(W);
        var (cells, level, thick) = Basin(m, lv => Math.Abs(lv) < 3);
        var rng = new Random(9);
        var q = InCell(m, cells[cells.Length / 2], rng, .25);
        var t = HalogenTables.RgbFlat(Teff); var kn = HalogenTables.Kn;
        double Tau(double n)
        {
            double tr = 0, tauR = HalogenAir.Cl2Rayleigh550 * n;
            for (var j = 0; j < kn; j++) tr += t.W[kn + j] * Math.Exp(-t.K[kn + j] * n - t.R[kn + j] * tauR);
            return -Math.Log(tr);
        }
        var twin = HalogenPool.ColumnAbove(W, level + thick, thick, level);
        log.WriteLine($"n_pool = {HalogenPool.DensityCm3:E5} cm⁻³ ({HalogenPool.DensityCm3 / HalogenAir.Cl2Density(W, 0):0} times the datum's Cl₂); " +
            $"twin column at full thickness {twin:R} (10²⁰ cm⁻²), green τ {Tau(twin):0.0000}");
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                // from the floor, top − thickness, straight up to the top: the layer's whole vertical column
                var res = probe.Pools(worlds, lakes, [V(q, level), new(0, 0, 0, 0)]);
                var tau = Tau(res[0].Z);
                log.WriteLine($"{probe}: basin at {level:0.000} km, top {res[0].X:0.0000} km, thickness {res[0].Y * 1e3:0.0} m: column {res[0].Z:R}, green τ {tau:0.0000}");
                Assert.True(Math.Abs(res[0].Y - HalogenPool.MaxKm) < 1e-5, $"{probe}: the basin is {res[0].Y * 1e3:0.0} m thick, not full");
                Assert.True(Math.Abs(res[0].Z - twin) <= 1e-3 * twin, $"{probe}: the column {res[0].Z:R} is not the twin's {twin:R}");
                Assert.True(Math.Abs(tau - HalogenPool.DesignTau) <= .05 * HalogenPool.DesignTau, $"{probe}: green τ {tau:0.0000}, designed {HalogenPool.DesignTau}");
            }
    }

    // ── colour, as linear radiance through the probe (Ruling DA) ─────────────────────────────────────────────

    static D3 Tangent(D3 q) => D3.Cross(q, Math.Abs(q.Z) < .9 ? new D3(0, 0, 1) : new D3(1, 0, 0)).Normalized;

    /// <summary>One ray from <paramref name="altKm"/> over q along <paramref name="d"/> onto the basin's lake, with the star
    /// along <paramref name="sun"/>, for world block <paramref name="world"/> (0 pools on, 1 the same world with them off).</summary>
    static Vector4[] Ray(D3 q, double altKm, D3 d, D3 sun, int world, double levelKm, double deepKm, double teff = Teff)
    {
        var o = q * (1 + altKm / R);
        var mean = BodyLook.StarAt(teff).Mean;
        return [V(o, 1), V(d.Normalized, world), V(sun.Normalized, .02), new Vector4(mean, 0), new((float)levelKm, (float)deepKm, 0, 0)];
    }

    static double GR(Vector3 c) => c.Y / c.X;

    /// <summary>A point well inside the biggest full-thickness basin between 8 and 12 km, its level and the liquid under
    /// it. High ground on purpose: at the datum a 3100 K star 4° up reaches the ground with no green left in it at all,
    /// pool or no pool (the lowland air alone takes it), so the edge-on comparison would be 0 against 0 there.</summary>
    (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes, D3 Q, double Level, double Top, double Deep) PoolPlace()
    {
        var (worlds, looks, lakes) = Scene();
        var off = worlds.ToArray(); var ph = off[0].GetPhys(4); ph.W = 0; off[0].SetPhys(4, ph);
        var m = HalogenLakes.Of(W);
        var (cells, level, thick) = Basin(m, lv => lv >= 8 && lv < 12);
        var q = InCell(m, cells[cells.Length / 2], new Random(11), .4);
        var ground = HalogenTerrain.HeightKm(W, q, 1e-6);
        log.WriteLine($"the basin at {level:0.000} km, top {level + thick:0.000} km; the lake {(level - ground) * 1e3:0} m deep there");
        return ([worlds[0], off[0], default], looks, lakes, q, level, level + thick, Math.Max(level - ground, 0));
    }

    // ── the pool against Julia's twin (Ruling DG) ────────────────────────────────────────────────────────────

    /// <summary>
    /// Julia's MographLook for the same rays, an infinite level layer over a sphere, finely marched (4000 samples, the
    /// star-side pool column by Simpson along the path):
    /// <code>
    ///   const M = MographLook; w = M.HalogenWorld(); R = w.radius_km; lv = JuliaLevel; top = lv + .1
    ///   pool = M.Pool(top_km = top)                      # n_cm3 = 4.28184e18, HalogenPool.DensityCm3
    ///   sun(el, az) = [cosd(el) * cosd(az), cosd(el) * sind(az), sind(el)]
    ///   M.pool_pass(w, 3100.0, [0, 0, 1 + (top + 2) / R], [0, 0, -1], sun(60, 0), lv; pool)                   # from above
    ///   M.pool_pass(w, 3100.0, [0, 0, 1 + (top + .05) / R], [cosd(1.5), 0, -sind(1.5)], sun(4, 90), lv; pool)  # edge-on
    /// </code>
    /// L the signed in-scatter, T the camera side's transmittance at the ground (rgb flat); and for the surface,
    /// <c>M.pool_ground(…same arguments…)</c>, the flat-XYZ transmittance of the joint column (camera side plus the star
    /// side at the ground, the pool's in both) with the star's disk and haze factor, which lights the bare ground as
    /// SRGB (t ⊙ SRGB⁻¹ c).
    /// </summary>
    const double JuliaLevel = 9.436935f;                // lv = Float64(9.436935f0): the basin's level as the map stores it
    static readonly (Vector3 L, Vector3 T) JuliaAbove = (new(0.002083099181262274f, 0.0007896554025883803f, -0.0001412262077821164f),
                                                         new(0.9654539793131607f, 0.5609660402485243f, 2.6577635312273716e-10f));
    static readonly (Vector3 L, Vector3 T) JuliaEdge = (new(0.003764042160513017f, 0.00032496894520182634f, -3.72086975195823e-5f),
                                                        new(0.852412544099197f, 0.18781684326182635f, 0f));
    static readonly Vector3 JuliaAboveGround = new(0.7800827348232237f, 0.5919171537651247f, 2.2724116013844644e-8f);
    static readonly Vector3 JuliaEdgeGround = new(0.3322902451734736f, 0.1919295210613692f, 0f);    // Z 6.3e-100
    /// <summary>MographLook's XYZ → linear sRGB (<c>M.SRGB</c>).</summary>
    static readonly double[,] Srgb = { { 3.2406, -1.5372, -.4986 }, { -.9689, 1.8758, .0415 }, { .0557, -.2040, 1.0570 } };
    static Vector3 Mul(double[,] m, Vector3 v) => new((float)(m[0, 0] * v.X + m[0, 1] * v.Y + m[0, 2] * v.Z),
        (float)(m[1, 0] * v.X + m[1, 1] * v.Y + m[1, 2] * v.Z), (float)(m[2, 0] * v.X + m[2, 1] * v.Y + m[2, 2] * v.Z));
    static double[,] Inverse(double[,] a)
    {
        double det = a[0, 0] * (a[1, 1] * a[2, 2] - a[1, 2] * a[2, 1]) - a[0, 1] * (a[1, 0] * a[2, 2] - a[1, 2] * a[2, 0])
                   + a[0, 2] * (a[1, 0] * a[2, 1] - a[1, 1] * a[2, 0]);
        var r = new double[3, 3];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
            {
                int i1 = (j + 1) % 3, i2 = (j + 2) % 3, j1 = (i + 1) % 3, j2 = (i + 2) % 3;
                r[i, j] = (a[i1, j1] * a[i2, j2] - a[i1, j2] * a[i2, j1]) / det;
            }
        return r;
    }
    // The same rays with no pool, for the log: above L (0.0019030915, 0.00073802888, −0.00013109814), T (0.96819576,
    // 0.64589333, 3.2845e-6); edge-on L (0.0017777060, 0.00019833257, −6.0961e-5), T (0.94241013, 0.45878129, 8.2e-19).
    // 2000 samples agree with 4000 to 1e-7.

    /// <summary>A ray in the frame of its own start: o over the ground point g at <paramref name="altKm"/>, the view
    /// <paramref name="elDeg"/> from level along the tangent h, the star <paramref name="sunEl"/> up and
    /// <paramref name="sunAz"/> round from h towards up × h — Julia's x, y, z with z up.</summary>
    static (D3 O, D3 D, D3 Sun) Frame(D3 g, D3 h, double altKm, double elDeg, double sunEl, double sunAz)
    {
        static double Rd(double deg) => deg * Math.PI / 180;
        var y = D3.Cross(g, h).Normalized;
        var d = h * Math.Cos(Rd(elDeg)) + g * Math.Sin(Rd(elDeg));
        var sun = (h * Math.Cos(Rd(sunAz)) + y * Math.Sin(Rd(sunAz))) * Math.Cos(Rd(sunEl)) + g * Math.Sin(Rd(sunEl));
        return (g * (1 + altKm / R), d.Normalized, sun.Normalized);
    }

    /// <summary>A start over the basin, and a heading, from which a ray at <paramref name="elDeg"/> from
    /// <paramref name="altKm"/> over the lake stays over the full
    /// pool all the way to the lake: the probe reads the same top and a whole layer (fade 1) at 33 points along its track
    /// and 2 km to either side — Julia's layer has no edge.</summary>
    (D3 G, D3 H) Footprint(GpuWorld[] worlds, float[] lakes, HalogenLakes.Map m, int[] cells, double top, double altKm, double elDeg)
    {
        var run = altKm / Math.Tan(-elDeg * Math.PI / 180) / R;      // radians of track, to first order (the curvature adds little)
        var rng = new Random(5);
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        for (var tries = 0; tries < 400; tries++)
        {
            var g = InCell(m, cells[rng.Next(cells.Length)], rng, .3);
            var h = Tangent(g); var a = rng.NextDouble() * 2 * Math.PI;
            var y0 = D3.Cross(g, h).Normalized;
            h = (h * Math.Cos(a) + y0 * Math.Sin(a)).Normalized;
            var y = D3.Cross(g, h).Normalized;
            var inp = new List<Vector4>();
            for (var k = 0; k <= 32; k++)
                foreach (var side in new[] { -2.0, 0, 2.0 })
                {
                    var t = run * k / 32;
                    var pt = (g * Math.Cos(t) + h * Math.Sin(t) + y * (side / R)).Normalized;
                    inp.Add(V(pt, top - .2)); inp.Add(new(0, 0, 0, 0));
                }
            var res = p.Pools(worlds, lakes, [.. inp]);
            if (res.All(v => v.W >= 1f && Math.Abs(v.X - top) < 1e-4)) return (g, h);
        }
        throw new InvalidOperationException("no stretch of the basin holds the whole track");
    }

    /// <summary>
    /// Ruling DG: the pool's look is whatever the k-terms give it, so what is tested is that the renderer draws the
    /// physics — its radiance from above, and edge-on at low sun, within 5% of Julia's transmittance and single scatter
    /// for the same column and geometry. Only the bare ground's reflectance comes from the renderer (the probe's surface
    /// with no air at all, which no pool touches); Julia's columns light it: L⁺ + SRGB (t ⊙ SRGB⁻¹ bare), clamped as the
    /// renderer clamps. The radiance must agree channel by channel wherever a channel carries 1% of the brightest, and so
    /// must the in-scatter on its own, where the pool's own scattering and its star-side column live.
    /// </summary>
    [Fact]
    public void Pool_Radiance_MatchesJulia()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = Scene();
        var m = HalogenLakes.Of(W);
        var (cells, level, thick) = Basin(m, lv => lv >= 8 && lv < 12);
        var top = (double)level + thick;
        log.WriteLine($"the basin: level {level:R} km (Julia's JuliaLevel {JuliaLevel:R}), top {top:R} km");
        Assert.True(Math.Abs(level - JuliaLevel) < 1e-6, $"Julia's numbers are for a level of {JuliaLevel:R} km, the basin's is {level:R}");

        var (ga, ha) = Footprint(worlds, lakes, m, cells, top, 2, -89);
        var (ge, he) = Footprint(worlds, lakes, m, cells, top, .05 + thick, -1.5);   // to the lake, 0.15 km under the camera
        var above = Frame(ga, ha, top + 2, -90, 60, 0);
        var edge = Frame(ge, he, top + .05, -1.5, 4, 90);
        var mean = BodyLook.StarAt(Teff).Mean;
        Vector4[] Ray5((D3 O, D3 D, D3 Sun) f) =>
            [V(f.O, 1), V(f.D, 0), V(f.Sun, .02), new Vector4(mean, 0), new((float)level, 0, 0, 0)];   // bare rock at the level
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var r = p.PoolView([worlds[0], default], looks, lakes, [.. Ray5(above), .. Ray5(edge)]);

        var bad = new List<string>();
        var inv = Inverse(Srgb);
        void Check(string what, Vector3 g3, Vector3 j3)
        {
            var floor = .01f * Math.Max(j3.X, Math.Max(j3.Y, j3.Z));
            for (var c = 0; c < 3; c++)
            {
                float g = g3[c], j = j3[c];
                if (j <= floor && g <= floor) continue;
                var rel = Math.Abs(g - j) / Math.Max(Math.Abs(j), 1e-30f);
                log.WriteLine($"  {what} {"RGB"[c]}: {g:R} against {j:R} ({rel * 100:0.00}%)");
                if (!(rel <= .05)) bad.Add($"{what} {"RGB"[c]}: {g:R} against Julia's {j:R} ({rel * 100:0.0}%)");
            }
        }
        foreach (var (name, got, want, tg) in new[] { ("from 2 km above, star 60° up", r[0], JuliaAbove, JuliaAboveGround),
                                                     ("edge-on, star 4° up", r[1], JuliaEdge, JuliaEdgeGround) })
        {
            var lp = Vector3.Max(want.L, Vector3.Zero);
            var surf = Vector3.Max(Mul(Srgb, tg * Mul(inv, got.Bare)), Vector3.Zero);
            var jr = lp + surf;
            var ts = new Vector3(got.Surface.X > 0 ? (got.Radiance.X - got.InScatter.X) / got.Surface.X : float.NaN,
                                 got.Surface.Y > 0 ? (got.Radiance.Y - got.InScatter.Y) / got.Surface.Y : float.NaN,
                                 got.Surface.Z > 0 ? (got.Radiance.Z - got.InScatter.Z) / got.Surface.Z : float.NaN);
            log.WriteLine($"{name}: renderer {got.Radiance} (in-scatter {got.InScatter}, T {ts}, surface {got.Surface}, bare {got.Bare}); " +
                          $"Julia {jr} (in-scatter {lp}, T {want.T}, the ground's light {surf})");
            Check($"{name}, radiance", got.Radiance, jr);
            Check($"{name}, in-scatter", got.InScatter, lp);
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    /// <summary>
    /// Ruling O inside a pool (review of Task 6c, Important 1): with the star below the horizon the multiple-scatter glow
    /// takes the horizontal star-side path, and the pool's share of that path must be the horizontal one too — not the
    /// slant out through the far side of the planet (≈ 5,800 vertical columns), which leaves the layer black at dusk.
    /// The star is 6° down: from 9.5 km the horizon dips 4.3°, so at the review's −4° part of the disk is still up and
    /// its direct single scatter (on the grazing path's own column, a Task 6 matter, 40% off Julia there with no pool)
    /// would swamp the glow; at −6° the disk is gone and the glow is all the in-scatter there is. Compared with Julia's,
    /// fixed the same way, and with no pool as the control:
    /// <code>
    ///   dusk = sun(-6, 90)
    ///   M.pool_pass(w, 3100.0, [0, 0, 1 + (top + .05) / R], [cosd(1.5), 0, -sind(1.5)], dusk, lv; pool)   # edge-on
    ///   M.pool_pass(w, 3100.0, [0, 0, 1 + (lv + .05) / R], [cosd(.5), 0, -sind(.5)], dusk, lv; pool)      # inside
    /// </code>
    /// </summary>
    [Fact]
    public void Pool_AtDusk_GlowTakesTheHorizontalPath()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = Scene();
        var m = HalogenLakes.Of(W);
        var (cells, level, thick) = Basin(m, lv => lv >= 8 && lv < 12);
        var top = (double)level + thick;
        Assert.True(Math.Abs(level - JuliaLevel) < 1e-6, $"Julia's numbers are for a level of {JuliaLevel:R} km, the basin's is {level:R}");
        var (ge, he) = Footprint(worlds, lakes, m, cells, top, .05 + thick, -1.5);
        var (gi, hi) = Footprint(worlds, lakes, m, cells, top, .05, -.5);
        var edge = Frame(ge, he, top + .05, -1.5, -6, 90);
        var inside = Frame(gi, hi, (double)level + .05, -.5, -6, 90);
        var mean = BodyLook.StarAt(Teff).Mean;
        Vector4[] Ray5((D3 O, D3 D, D3 Sun) f, int world) =>
            [V(f.O, 1), V(f.D, world), V(f.Sun, .02), new Vector4(mean, 0), new((float)level, 0, 0, 0)];
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var off = worlds.ToArray(); var ph = off[0].GetPhys(4); ph.W = 0; off[0].SetPhys(4, ph);
        var r = p.PoolView([worlds[0], off[0], default], looks, lakes, [.. Ray5(edge, 0), .. Ray5(inside, 0), .. Ray5(edge, 1), .. Ray5(inside, 1)]);
        var bad = new List<string>();
        foreach (var (name, got, want) in new[] {
            ("edge-on, star 6° down", r[0], JuliaDuskEdge), ("inside the layer, star 6° down", r[1], JuliaDuskInside),
            ("edge-on, star 6° down, no pool", r[2], JuliaDuskEdgeClear), ("inside the layer, star 6° down, no pool", r[3], JuliaDuskInsideClear) })
        {
            var j = want;
            log.WriteLine($"{name}: renderer red in-scatter {got.InScatter.X:R} (all {got.InScatter}), Julia {j:R} ({(got.InScatter.X / j - 1) * 100:+0.0;-0.0}%)");
            Assert.True(j > 0 && got.InScatter.X > 0, $"{name}: the glow carries red");
            var rel = Math.Abs(got.InScatter.X - j) / j;
            if (!(rel <= .05)) bad.Add($"{name}: red in-scatter {got.InScatter.X:R} against Julia's {j:R} ({rel * 100:0.0}%)");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    /// <summary>Julia's red in-scatter for the dusk rays (4000 samples; 2000 agree to 1e-8). Green and blue are out of
    /// gamut (≤ 0) in all four, so the red is what the pixel gets.</summary>
    const float JuliaDuskEdge = 3.929492078093418e-6f, JuliaDuskInside = 3.469747711817506e-6f;
    const float JuliaDuskEdgeClear = 4.6679454320470835e-6f, JuliaDuskInsideClear = 5.0631871089933845e-6f;

    [Fact]
    public void Pool_EdgeOnAtLowSun_IsAmber()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes, q, level, top, deep) = PoolPlace();
        var e = Tangent(q); var f = D3.Cross(q, e).Normalized;
        // the star 4° up, off to the side of the view so the lake's glint is not what is seen; the ray comes in from
        // 50 m over the top, 1.5° down, and crosses some 3.8 km of the layer before it reaches the lake
        var sun = q * Math.Sin(4 * Math.PI / 180) + f * Math.Cos(4 * Math.PI / 180);
        var el = -1.5 * Math.PI / 180;
        var back = 3.8 / R + .05 / Math.Tan(-el) / R;                            // start back along the view so the ray lands near q
        var o = (q * Math.Cos(back) - e * Math.Sin(back)).Normalized;
        var eo = D3.Cross(f, o).Normalized;                                      // the direction towards q, level at o
        var d = eo * Math.Cos(el) + o * Math.Sin(el);
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var r = p.PoolView(worlds, looks, lakes, [.. Ray(o, top + .05, d, sun, 0, level, deep), .. Ray(o, top + .05, d, sun, 1, level, deep)]);
        var (on, clear) = (r[0], r[1]);
        log.WriteLine($"edge-on, the star 4° up: pool {on.Radiance} (G/R {GR(on.Radiance):0.0000}; in-scatter {on.InScatter}, surface {on.Surface}); "
            + $"clear {clear.Radiance} (G/R {GR(clear.Radiance):0.0000}; in-scatter {clear.InScatter}, surface {clear.Surface})");
        Assert.True(on.Radiance.X > 0 && clear.Radiance.X > 0, "both carry light");
        Assert.True(clear.Radiance.Y > 0, "the clear view keeps some green, so the comparison is not 0 against 0");
        Assert.True(GR(on.Radiance) < GR(clear.Radiance), $"edge-on at low sun the pool is more amber than the clear ground: G/R {GR(on.Radiance):0.0000} against {GR(clear.Radiance):0.0000}");
    }

    // ── cost (Ruling AQ) ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The primitive sphere's object radius (its farthest vertex): the radius a look draws, in object units.</summary>
    static readonly double ObjR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
    const double PlanetScale = 4, StarDistance = 300;

    /// <summary>A whole frame's scene: the halogen planet with its air (as <see cref="Scene"/>), radius
    /// <see cref="PlanetScale"/> at the origin, its 3100 K star along <paramref name="toStar"/>, the camera at
    /// <paramref name="altKm"/> over q looking along <paramref name="forward"/>.</summary>
    internal static (HeadlessScene Scene, PlanetLayer P) FrameScene(D3 toStar, D3 q, double altKm, D3 forward, double fov, bool pools)
    {
        var scene = new HeadlessScene { Time = 0, ShowGuides = false, Grade = false };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        star.Params().First(p => p.Id == "scale").Set(20);
        star.SetTranslate(new Vector3((float)(toStar.X * StarDistance), (float)(toStar.Y * StarDistance), (float)(toStar.Z * StarDistance)));
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        planet.Params().First(p => p.Id == "scale").Set(PlanetScale);
        scene.Layers.Add(star); scene.Layers.Add(planet);
        var sl = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id };
        sl.Params().First(x => x.Id == "temperature").Set(Teff);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("pools", pools ? 1.0 : 0.0),
            ("stormCover", 0.0) })
            p.Params().First(x => x.Id == id).Set(v);
        scene.Layers.Add(sl); scene.Layers.Add(p);
        var at = q * (1 + altKm / W.RadiusKm) * (ObjR * PlanetScale);
        var f = forward.Normalized;
        var u = (q - f * D3.Dot(q, f)).Normalized;
        var c = new KerrCamera(new Vec3(at.X, at.Y, at.Z), Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI, 0, fov);
        var (_, rt, up0) = KerrMath.Basis(c);
        var roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z);
        scene.Camera = c with { Roll = roll * 180 / Math.PI };
        return (scene, p);
    }

    internal static double GpuMs(string summary) =>
        double.Parse(System.Text.RegularExpressions.Regex.Match(summary, @"GPU (\d+) ms").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task Pool_ShellMiss_CostsNothing()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // a sky-only frame: the camera 3 km over open ground, looking up — no ray comes near a pool's top, so the frame
        // with the pools on must cost what the frame with them off (Task 6's) does, within 2%
        var m = HalogenLakes.Of(W);
        var rng = new Random(13);
        D3 q;
        do q = InCell(m, rng.Next(m.Depth.Length), rng); while (HalogenTerrain.HeightKm(W, q, 1e-4) > 1 || !(m.Depth[Cell(m, q)] == 0));
        var e = Tangent(q);
        var toStar = q * Math.Sin(30 * Math.PI / 180) + e * Math.Cos(30 * Math.PI / 180);
        var up = q * Math.Cos(30 * Math.PI / 180) - e * Math.Sin(30 * Math.PI / 180);   // 60° up, away from the star
        using var r = new FrameRenderer();
        var best = new Dictionary<bool, double> { [true] = double.MaxValue, [false] = double.MaxValue };
        foreach (var on in new[] { false, true }) await r.RenderAsync(FrameScene(toStar, q, 3, up, 50, on).Scene, new FrameSettings(960, 540, Final: true, Numerical: false));
        for (var k = 0; k < 5; k++)
            foreach (var on in new[] { false, true })
            {
                var f = await r.RenderAsync(FrameScene(toStar, q, 3, up, 50, on).Scene, new FrameSettings(960, 540, Final: true, Numerical: false));
                best[on] = Math.Min(best[on], GpuMs(f.Summary));
            }
        log.WriteLine($"sky-only 960×540, best of 5: pools off {best[false]:0} ms, on {best[true]:0} ms ({(best[true] / best[false] - 1) * 100:+0.0;-0.0}%)");
        Assert.True(best[true] <= best[false] * 1.02, $"a frame with no pool in it costs {best[true]:0} ms with the pools on against {best[false]:0} ms off");
    }

    static int Cell(HalogenLakes.Map m, D3 q)
    {
        double lat = Math.Asin(Math.Clamp(q.Z, -1, 1)), lon = Math.Atan2(q.Y, q.X);
        if (lon < 0) lon += 2 * Math.PI;
        int i = Math.Clamp((int)(lon * m.Width / (2 * Math.PI)), 0, m.Width - 1), j = Math.Clamp((int)((lat + Math.PI / 2) * m.Height / Math.PI), 0, m.Height - 1);
        return j * m.Width + i;
    }
}
