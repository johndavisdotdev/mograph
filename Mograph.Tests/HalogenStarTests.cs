using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// Task 8a (Ruling DP): the star at the horizon and what the halogen world does to it — the star's direct single scatter
/// at star-rise (Ruling DK), the lens's glare and flare through the Cl₂ (Ruling DD) and behind the terrain (Ruling AV),
/// the ground's albedos and the metered exposure (Ruling BG), and the dark rectangle in the storm-front still (Ruling DM).
/// Colour is measured as linear radiance through the probes (Ruling DA).
/// </summary>
public class HalogenStarTests(ITestOutputHelper log)
{
    const double Teff = 3100;
    static readonly HalogenWorld W = new(StormCover: 0);
    static double R => W.RadiusKm;
    static double Rd(double deg) => deg * Math.PI / 180;

    /// <summary>A halogen planet and its star packed as the renderer packs them: the twin's own air (no haze or ozone),
    /// no storms, the multiple-scatter glow at <paramref name="ms"/> (0 leaves the star's direct single scatter alone).</summary>
    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) Scene(double ms = 1, bool pools = false, double teff = Teff)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        star.Params().First(q => q.Id == "temperature").Set(teff);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("multiScatter", ms),
            ("pools", pools ? 1.0 : 0.0), ("stormCover", 0.0) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }

    static Vector3 Dir(double azDeg, double elDeg) =>
        new((float)(Math.Cos(Rd(elDeg)) * Math.Cos(Rd(azDeg))), (float)(Math.Cos(Rd(elDeg)) * Math.Sin(Rd(azDeg))), (float)Math.Sin(Rd(elDeg)));

    // ── AV: the terrain in front of the star, by the twin ─────────────────────────────────────────────────────────

    /// <summary>The terrain's smallest angular clearance (rad) under the line from <paramref name="pc"/> (planet radii)
    /// along <paramref name="dir"/>, from the C# twin in double (HalogenTerrain.HeightKm), its heights at the footprint
    /// half the disc spans at each distance, finely sampled: 4000 samples geometrically spaced out of the terrain's shell.
    /// Also the distance (km) of the sample that binds.</summary>
    internal static (double Clear, double AtKm) TwinClearance(D3 pc, D3 dir, double ang)
    {
        var (_, top) = HalogenTerrain.Shell(W);
        double b = D3.Dot(pc, dir), c = D3.Dot(pc, pc) - top * top, tmax = -b + Math.Sqrt(Math.Max(b * b - c, 0));
        const int n = 4000; double t0 = 2e-6, g = Math.Pow(tmax / t0, 1.0 / (n - 1)), t = t0, best = double.MaxValue, at = 0;
        for (var k = 0; k < n; k++, t *= g)
        {
            var p = pc + dir * t; double r = p.Length; var q = p * (1 / r);
            double h = HalogenTerrain.HeightKm(W, q, Math.Max(.5 * ang * t, 1e-7));
            double mu = D3.Dot(q, dir), a = ((r - 1) * R - h) / R * Math.Sqrt(Math.Max(1 - mu * mu, 1e-12)) / t;
            if (a < best) { best = a; at = t * R; }
        }
        return (best, at);
    }

    /// <summary>The skyline's elevation (rad) at azimuth <paramref name="az"/> (rad, from <paramref name="east"/> toward
    /// <paramref name="north"/>) seen from <paramref name="pc"/>: the elevation whose line just grazes the terrain.</summary>
    internal static double TwinSkyline(D3 pc, D3 east, D3 north, double az, double ang)
    {
        var up = pc.Normalized; double e = 0;
        for (var k = 0; k < 6; k++)
        {
            var d = (east * Math.Cos(az) + north * Math.Sin(az)) * Math.Cos(e) + up * Math.Sin(e);
            var (cl, _) = TwinClearance(pc, d, ang);
            e -= cl;
            if (Math.Abs(cl) < 1e-6) break;
        }
        return e;
    }

    /// <summary>A camera 20 m over a valley floor 1.46 km up, with a ridge 11 km off to the east (its skyline 2.6° up) and
    /// another 8 km to the west (1.4°).</summary>
    static readonly D3 RidgeQ = new D3(0.8458799907312349, 0.4905745885746156, -0.20934090456805823).Normalized;
    const double RidgeCamKm = .02, StarAng = .005;
    static (D3 Pc, D3 East, D3 North) RidgeCamera()
    {
        double h = HalogenTerrain.HeightKm(W, RidgeQ, 1e-7);
        var east = D3.Cross(RidgeQ, new D3(0, 0, 1)).Normalized;
        return (RidgeQ * (1 + (h + RidgeCamKm) / R), east, D3.Cross(RidgeQ, east));
    }
    static D3 Toward(D3 east, D3 north, D3 up, double az, double el) =>
        (east * Math.Cos(az) + north * Math.Sin(az)) * Math.Cos(el) + up * Math.Sin(el);
    static Vector3 F(D3 v) => new((float)v.X, (float)v.Y, (float)v.Z);

    /// <summary>The star probe's cases for <paramref name="dirs"/> from the ridge camera (look 1, world 0).</summary>
    static (Vector3 V, float Share, float Clear, float MuV, float Ns, float GroundKm)[] SeeStar(IEnumerable<(D3 Dir, bool Terrain)> dirs, double ang = StarAng)
    {
        var (worlds, looks, lakes) = Scene(ms: 0);
        var mean = BodyLook.StarAt(Teff).Mean;
        var inp = new List<Vector4>();
        foreach (var (d, terrain) in dirs)
        {
            inp.Add(new(F(RidgeQ), (float)RidgeCamKm)); inp.Add(new(F(d), (float)ang)); inp.Add(new(mean, terrain ? 1 : 0)); inp.Add(new(1, 0, 0, 0));
        }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        return p.Star([worlds[0], default], looks, lakes, [.. inp]);
    }

    /// <summary>
    /// Ruling AV: the star behind a ridge makes no glare and no flare, and over it does. Every term of lensFlare — the
    /// halo, the veiling glare, the skirt, the starburst and the ghosts — is the star's irradiance on the lens, Φ = mean ·
    /// π·sr² · V, times a shape, and lensFlare skips a star whose V is zero; so V (starVisible, whose halogen part is
    /// halStarSeen, here through halogen_star_probe) decides them all. The ridges are found by the C# twin in double,
    /// apart from the renderer: with the disc's upper limb 0.2° under the skyline V is 0 in every channel; with it 0.2°
    /// over, V > 0. The datum sphere alone, which is all the lens tested before, sees nothing of either ridge.
    /// </summary>
    [Fact]
    public void Star_BehindRidge_NoGlare()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (pc, east, north) = RidgeCamera();
        var up = pc.Normalized; double d02 = Rd(.2);
        var cases = new List<(D3, bool)>(); var names = new List<string>();
        foreach (var az in new[] { 0.0, 180.0 })
        {
            double sky = TwinSkyline(pc, east, north, Rd(az), StarAng);
            log.WriteLine($"azimuth {az}°: the twin's skyline {sky * 180 / Math.PI:0.000}° up, at {TwinClearance(pc, Toward(east, north, up, Rd(az), sky), StarAng).AtKm:0.0} km");
            cases.Add((Toward(east, north, up, Rd(az), sky - StarAng - d02), true)); names.Add($"az {az}°, the limb 0.2° under");
            cases.Add((Toward(east, north, up, Rd(az), sky - StarAng + d02), true)); names.Add($"az {az}°, the limb 0.2° over");
        }
        var r = SeeStar(cases);
        var bad = new List<string>();
        for (var i = 0; i < r.Length; i++)
        {
            log.WriteLine($"{names[i]}: V {r[i].V}, share {r[i].Share:0.000}, clearance {r[i].Clear * 180 / Math.PI:0.000}°, ground {r[i].GroundKm:0.000} km");
            bool under = i % 2 == 0;
            if (under && (r[i].V.X != 0 || r[i].V.Y != 0 || r[i].V.Z != 0)) bad.Add($"{names[i]}: V {r[i].V}, not 0");
            if (!under && !(r[i].V.X > 0)) bad.Add($"{names[i]}: V {r[i].V}, not > 0");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    /// <summary>
    /// Ruling AV: a disc half behind the skyline gives half the flare — 0.5 ± 0.1 of the same star's with nothing in front
    /// of it (the terrain left out, the same line of sight). Not exactly a half: the half that shows stands higher, so
    /// its light crosses a little less chlorine.
    /// </summary>
    [Fact]
    public void Star_PartialDisc_ScalesFlare()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (pc, east, north) = RidgeCamera();
        var up = pc.Normalized;
        var cases = new List<(D3, bool)>();
        foreach (var az in new[] { 0.0, 180.0 })
        {
            var d = Toward(east, north, up, Rd(az), TwinSkyline(pc, east, north, Rd(az), StarAng));
            cases.Add((d, true)); cases.Add((d, false));
        }
        var r = SeeStar(cases);
        var bad = new List<string>();
        for (var i = 0; i < r.Length; i += 2)
        {
            double ratio = r[i].V.X / r[i + 1].V.X;
            log.WriteLine($"case {i / 2}: half hidden {r[i].V}, share {r[i].Share:0.000}; clear {r[i + 1].V}: {ratio:0.000} of it");
            if (!(Math.Abs(ratio - .5) <= .1)) bad.Add($"case {i / 2}: {ratio:0.000} of the full flare");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // ── DD: the flare through the chlorine ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Ruling DD: the lens's star is dimmed as the ground's direct beam is — the slant Cl₂ column (halCl2Column) and the
    /// same flat XYZ k-terms (halCl2Light), the Rayleigh of both gases, the haze and ozone — not by the O₂ Rayleigh alone.
    /// At 5°, 15° and 45° from the ridge camera's valley floor (the camera on the ground, the terrain left out) the flare's
    /// colour, V's green and blue over its red, is the beam's at the same point (halogen_light_probe's irradiance square
    /// to the star, per unit of the star's mean colour) to 2%.
    /// </summary>
    [Fact]
    public void Flare_DimsLikeTheBeam()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = Scene(ms: 0);
        var mean = BodyLook.StarAt(Teff).Mean;
        var (_, east, north) = RidgeCamera();
        var els = new[] { 5.0, 15.0, 45.0 };
        var star = new List<Vector4>(); var light = new List<Vector4>();
        foreach (var el in els)
        {
            var l = F(Toward(east, north, RidgeQ, Rd(30), Rd(el)));
            star.Add(new(F(RidgeQ), 0)); star.Add(new(l, (float)StarAng)); star.Add(new(mean, 0)); star.Add(new(1, 0, 0, 0));
            light.Add(new(F(RidgeQ), 1)); light.Add(new(F(RidgeQ), 0)); light.Add(new(l, (float)StarAng)); light.Add(new(mean, 0)); light.Add(new(1e-7f, 0, 0, 0));
        }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var s = p.Star([worlds[0], default], looks, lakes, [.. star]);
        var b = p.Light([worlds[0], default], looks, lakes, [.. light]);
        var bad = new List<string>();
        for (var i = 0; i < els.Length; i++)
        {
            var V = s[i].V; var T = b[i].EPerp / mean;
            log.WriteLine($"{els[i]}°: flare V {V} (G/R {V.Y / V.X:0.0000}, B/R {V.Z / V.X:0.0000}); beam {T} (G/R {T.Y / T.X:0.0000}, B/R {T.Z / T.X:0.0000})");
            foreach (var (name, f, t) in new[] { ("G/R", V.Y / V.X, T.Y / T.X), ("B/R", V.Z / V.X, T.Z / T.X) })
            {
                bool ok = Math.Abs(t) > .01 ? Math.Abs(f / t - 1) <= .02 : Math.Abs(f - t) <= 2e-4;
                if (!ok) bad.Add($"{els[i]}°: the flare's {name} {f:0.0000} against the beam's {t:0.0000}");
            }
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // ── BG: the ground's albedos and the metered exposure ───────────────────────────────────────────────────────

    /// <summary>
    /// Ruling BG: the ground's albedos lie in measured ranges. At 400 points over the planet (the light probe's albedo,
    /// halRock), the rock and its dust below the frost line (where no frost can form) are 0.10–0.25 in luminance — Mars's
    /// basaltic plains ≤ 0.15 and dusty regions ≥ 0.2 by MGS-TES (the sources are cited at halRock). Before Task 8a the
    /// fresh basalt went down to 0.047 and the dust up to 0.31 (here 0.096–0.244 over the same points). Frost, on gentle ground well over the frost line,
    /// is brighter than any rock: ≥ 0.5.
    /// </summary>
    [Fact]
    public void Albedo_InPhysicalRange()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = Scene(ms: 0);
        var mean = BodyLook.StarAt(Teff).Mean;
        double fl = HalogenAir.FrostLineKm(W);
        var rnd = new Random(8);
        var inp = new List<Vector4>();
        for (var k = 0; k < 400; k++)
        {
            var q = F(new D3(rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1, rnd.NextDouble() * 2 - 1).Normalized);
            inp.Add(new(q, 1)); inp.Add(new(q, 0)); inp.Add(new(q, (float)StarAng)); inp.Add(new(mean, 0)); inp.Add(new(1e-6f, 0, 0, 0));
        }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var r = p.Light([worlds[0], default], looks, lakes, [.. inp]);
        double lo = 1, hi = 0, frostLo = 1; int rock = 0, frost = 0;
        var bad = new List<string>();
        foreach (var x in r)
        {
            double y = ExposureMeter.Luminance(x.Rho.X, x.Rho.Y, x.Rho.Z);
            if (x.HKm < fl - .5) { rock++; lo = Math.Min(lo, y); hi = Math.Max(hi, y); if (y < .10 || y > .25) bad.Add($"rock at {x.HKm:0.00} km: {y:0.000}"); }
            else if (x.HKm > fl + 1 && y > .4) { frost++; frostLo = Math.Min(frostLo, y); }
        }
        log.WriteLine($"rock and dust: {rock} points, luminance {lo:0.000}–{hi:0.000}; frost: {frost} points, from {frostLo:0.000}; the frost line {fl:0.00} km");
        Assert.True(rock > 100, $"only {rock} points under the frost line");
        Assert.True(bad.Count == 0, string.Join("; ", bad.Take(10)));
        if (frost > 0) Assert.True(frostLo >= .5, $"frost at {frostLo:0.000}");
    }

    // ── Ruling DQ: the metered, filmic frame ─────────────────────────────────────────────────────────────────────

    /// <summary>Task 8a's star-rise poses: the camera 50 m over the valley floor at <see cref="RidgeQ"/>, fov 30°, looking
    /// east 1.5° over the ridge's skyline (the twin's, 2.44°); the 6500 K star (mesh scale 1.5, 300 units off, a disc
    /// 0.286° in radius) wholly behind the ridge ("before"), its centre on the skyline ("at"), and wholly clear
    /// ("after"), 0.2° from the limb each side. Metered, filmic (HalogenDeterminismTests.Scene).</summary>
    internal static (HeadlessScene Scene, D3 Pc, string Name)[] StarRise()
    {
        const double scale = 1.5, camKm = .05;
        double objR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
        double h = HalogenTerrain.HeightKm(W, RidgeQ, 1e-7);
        var pc = RidgeQ * (1 + (h + camKm) / R);
        var east = D3.Cross(RidgeQ, new D3(0, 0, 1)).Normalized; var north = D3.Cross(RidgeQ, east);
        double ang = scale * objR / 300, sky = TwinSkyline(pc, east, north, 0, ang);
        D3 Dir(double el) => east * Math.Cos(el) + RidgeQ * Math.Sin(el);
        var fwd = Dir(sky + Rd(1.5));
        var cw = HalogenDeterminismTests.World(pc);
        return [.. new[] { ("before", sky - ang - Rd(.2)), ("at", sky), ("after", sky + ang + Rd(.2)) }.Select(t =>
        {
            var (scene, _) = HalogenDeterminismTests.Scene(0, scale);
            scene.Camera = HalogenDeterminismTests.Camera(cw, fwd, RidgeQ, 30);
            HalogenDeterminismTests.PlaceStar(scene, cw, Dir(t.Item2), 6500);
            return (scene, pc, t.Item1);
        })];
    }

    /// <summary>Which of a frame's pixels see the sky: each pixel's ray, as the kernel makes it (KerrMath.Basis, uv at the
    /// pixel's centre, tan of half the vertical fov), marched over the terrain by the view probe from the anchored camera.
    /// A pixel whose ray meets no ground is sky.</summary>
    static bool[] SkyMask(HeadlessScene scene, D3 pc, int w, int h)
    {
        var (worlds, looks, lakes) = Scene(ms: 1, teff: 6500);
        HalogenTerrain.AnchorInto(ref worlds[0], W, pc);
        var (f, rt, up) = KerrMath.Basis(scene.Camera);
        double ty = Math.Tan(Rd(scene.Camera.Fov / 2)), tx = ty * w / h;
        var inp = new List<Vector4>(w * h * 4);
        for (var j = 0; j < h; j++)
            for (var i = 0; i < w; i++)
            {
                double sx = ((i + .5) / w * 2 - 1) * tx, sy = (1 - (j + .5) / h * 2) * ty;
                var d = new D3(f.X + rt.X * sx + up.X * sy, f.Y + rt.Y * sx + up.Y * sy, f.Z + rt.Z * sx + up.Z * sy).Normalized;
                inp.Add(new(F(pc), 1)); inp.Add(new(F(d), 0)); inp.Add(new(1, 0, 0, .005f)); inp.Add(new(0, 0, 0, -(float)(2 * ty / h)));
            }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        return [.. p.View([worlds[0], default], looks, lakes, [.. inp]).Select(x => !x.Ground)];
    }

    /// <summary>
    /// Ruling DQ (review I2): the star-rise shot can be filmed. Each of the three star-rise poses, rendered as a product
    /// frame (auto-exposure, filmic curve) at 640 × 360. Pixels the view probe finds sky are counted, less those beside a
    /// ground pixel, so the skyline's own pixels are left out.
    /// <list type="bullet">
    /// <item>Under 1% of them sit at 255 in any channel. Task 8a's ground-only meter clipped nearly all of them: about 10
    /// stops over, (255, 255, 0).</item>
    /// <item>The sky keeps a hue gradient. Its light crosses more Cl₂ the lower it comes in, so the linear sky reddens
    /// toward the skyline: its g/r falls by half between the frame's top and the ridge. On screen, the mean
    /// rg-chromaticity (r, g over r + g + b, 8-bit) of the lowest quarter of the sky pixels by elevation and of the highest
    /// quarter must differ by more than 0.02. Task 8a's clipped (255, 255, 0) sky differs by nothing.</item>
    /// </list>
    /// This reads the 8-bit display frame: clipping and hue on screen are its subject, not the light's colour (Ruling DA
    /// keeps colour tests on linear radiance).
    /// </summary>
    [Fact]
    public async Task StarRise_SkyNotClipped()
    {
        if (!OperatingSystem.IsMacOS()) return;
        const int Wd = 640, Ht = 360;
        using var r = new FrameRenderer();
        var fails = new List<string>();
        foreach (var (scene, pc, name) in StarRise())
        {
            scene.Exposure = 12.939;                     // Task 8a's ground-only metering; the meter must override it
            var f = (await r.RenderAsync(scene, new FrameSettings(Wd, Ht, Final: true, Numerical: false))).Bgra;
            var sky = SkyMask(scene, pc, Wd, Ht);
            var (fw, fr, upv) = KerrMath.Basis(scene.Camera);
            var zenith = pc.Normalized;
            double ty = Math.Tan(Rd(scene.Camera.Fov / 2)), tx = ty * Wd / Ht;
            var px = new List<(double El, double Cr, double Cg)>();
            int clipped = 0;
            for (var j = 1; j < Ht - 1; j++)
                for (var i = 1; i < Wd - 1; i++)
                {
                    int k = j * Wd + i;
                    if (!sky[k] || !sky[k - 1] || !sky[k + 1] || !sky[k - Wd] || !sky[k + Wd]) continue;
                    byte b = f[4 * k], g = f[4 * k + 1], rr = f[4 * k + 2];
                    if (rr == 255 || g == 255 || b == 255) clipped++;
                    double sx = ((i + .5) / Wd * 2 - 1) * tx, sy = (1 - (j + .5) / Ht * 2) * ty;
                    var d = new D3(fw.X + fr.X * sx + upv.X * sy, fw.Y + fr.Y * sx + upv.Y * sy, fw.Z + fr.Z * sx + upv.Z * sy).Normalized;
                    double s = Math.Max(rr + g + b, 1);
                    px.Add((D3.Dot(d, zenith), rr / s, g / s));
                }
            px.Sort((a, c) => a.El.CompareTo(c.El));
            var near = px.Take(px.Count / 4).ToList(); var far = px.Skip(px.Count - px.Count / 4).ToList();
            double dc = Math.Sqrt(Math.Pow(near.Average(x => x.Cr) - far.Average(x => x.Cr), 2) + Math.Pow(near.Average(x => x.Cg) - far.Average(x => x.Cg), 2));
            double frac = (double)clipped / Math.Max(px.Count, 1);
            log.WriteLine($"{name}: metered {r.LastMeter?.Stops:0.000} stops (log-average {r.LastMeter?.LogAverage:0.000e0}, 99.5th pct {r.LastMeter?.Highlight:0.000e0}, " +
                          $"limited {r.LastMeter?.HighlightLimited}); sky pixels {px.Count}, at 255 {clipped} ({frac:P2}); rg-chromaticity low " +
                          $"({near.Average(x => x.Cr):0.000}, {near.Average(x => x.Cg):0.000}), high ({far.Average(x => x.Cr):0.000}, {far.Average(x => x.Cg):0.000}), apart {dc:0.0000}");
            if (px.Count < Wd * Ht / 10) fails.Add($"{name}: only {px.Count} sky pixels");
            if (frac >= .01) fails.Add($"{name}: {frac:P2} of the sky at 255");
            if (dc <= .02) fails.Add($"{name}: the sky's hue is flat ({dc:0.0000})");
        }
        Assert.True(fails.Count == 0, string.Join("; ", fails));
    }

    /// <summary>
    /// Ruling DQ, replacing Task 8a's ground-only check (review I1, M3). Task 5's pose is rendered as a product frame:
    /// HeadlessScene.AutoExposure, with the meter's pass at half size. The test pins that the exposure the renderer chose
    /// is the one the frame it draws calls for: lake, ground and sky, as the kernel draws them.
    /// The check does not reuse the meter's reading. It takes the renderer's own linear frame at full size (four times the
    /// meter's rays, at other places), and works out both rules on it here:
    /// <list type="bullet">
    /// <item>the key: log₂(0.18 / (0.9 · L̄)), with L̄ this test's own log-average;</item>
    /// <item>the highlights: the exposure at which the nearest-rank 99.5th percentile of the pixels' brightest channel
    /// through the curve (ExposureMeter.Filmic, which FilmicCurve_HandComputed holds to the kernel's) reaches 0.9, by
    /// bisection.</item>
    /// </list>
    /// The renderer's exposure must be the lower of the two within 0.05 stops. Task 5's frame is held by its highlights,
    /// 0.12 stops under its key. The test also logs the lower half's mean (ground and lake), the old test's quantity.
    /// </summary>
    [Fact]
    public async Task MeteredExposure_FrameOnKey()
    {
        if (!OperatingSystem.IsMacOS()) return;
        const int Wd = 480, Ht = 270;
        var (scene, _) = HalogenDeterminismTests.T5Pose();
        using var r = new FrameRenderer();
        await r.RenderAsync(scene, new FrameSettings(Wd, Ht, Final: true, Numerical: false));
        var m = r.LastMeter ?? throw new InvalidOperationException("the frame was not metered");
        var (lin, w, h) = await r.RenderLinearAsync(scene, new FrameSettings(Wd, Ht, Final: true, Numerical: false));
        Assert.Equal(Wd * Ht * 4, lin.Length);
        int n = w * h;
        double s = 0, lower = 0; int nl = 0;
        for (var i = 0; i < n; i++)
        {
            double y = .2126 * lin[4 * i] + .7152 * lin[4 * i + 1] + .0722 * lin[4 * i + 2];
            s += Math.Log(1e-9 + y);
            if (i / w >= h / 2) { lower += y; nl++; }
        }
        double key = Math.Log2(.18 / (.9 * Math.Exp(s / n)));
        double Peak(double stops)
        {
            double k = Math.Pow(2, stops) * .9;
            var d = new double[n];
            for (var i = 0; i < n; i++)
            {
                var (pr, pg, pb) = ExposureMeter.Filmic(lin[4 * i] * k, lin[4 * i + 1] * k, lin[4 * i + 2] * k);
                d[i] = Math.Max(pr, Math.Max(pg, pb));
            }
            Array.Sort(d);
            return d[(int)Math.Ceiling(.995 * n) - 1];
        }
        double lo = key - 20, hi = key;
        if (Peak(key) <= .9) lo = key;
        else for (var it = 0; it < 40; it++) { var mid = (lo + hi) / 2; if (Peak(mid) > .9) hi = mid; else lo = mid; }
        double k0 = Math.Pow(2, m.Stops) * .9;
        log.WriteLine($"renderer: {m.Stops:0.000} stops, highlight-limited {m.HighlightLimited} (Task 5 set .76 by hand; Task 8a's ground-only meter 2.751). " +
                      $"Full-size frame: key {key:0.000}, the highlights' cap {(lo < key ? $"{lo:0.000}" : "none")}; after the renderer's exposure its log-average " +
                      $"{Math.Exp(s / n) * k0:0.0000}, the lower half's mean {lower / nl * k0:0.0000}");
        Assert.InRange(m.Stops, Math.Min(key, lo) - .05, Math.Min(key, lo) + .05);
    }

    // ── DK: the star's direct single scatter at star-rise ─────────────────────────────────────────────────────────

    /// <summary>Julia's red direct single scatter (the glow off) for a ray from <c>alt</c> km over the datum at azimuth
    /// <c>vaz</c> and elevation <c>vel</c> down to the datum, the star at azimuth 0 and elevation <c>el</c> (its disc
    /// 0.02 rad, the twin's star_angle), 4000 samples:
    /// <code>
    ///   M.pool_pass(w, 3100.0, [0, 0, 1 + alt / R], [cosd(vel)cosd(vaz), cosd(vel)sind(vaz), sind(vel)],
    ///               [cosd(el), 0, sind(el)], 0.0; glow = false)[1][1]
    /// </code>
    /// The star side is the disc's visible part (MographLook's <c>disk_up</c>): its share over the horizon, and the column
    /// toward its centroid. Green and blue are out of gamut (≤ 0) on all of these, so the red is what the pixel gets.</summary>
    static readonly (double Alt, double Vaz, double Vel, double El, double Red)[] JuliaRise =
    [
        (0.5, 0.0, -3.0, -0.3, 0.0006716572005994971),
        (0.5, 0.0, -3.0, 0.0, 0.0009097874228857034),
        (0.5, 0.0, -3.0, 0.3, 0.0011699494745484069),
        (0.5, 0.0, -3.0, 1.0, 0.0018217704642005698),
        (0.5, 90.0, -3.0, -0.3, 0.00030623634578549365),
        (0.5, 90.0, -3.0, 0.0, 0.00042124578162674916),
        (0.5, 90.0, -3.0, 0.3, 0.0005488264136864784),
        (0.5, 90.0, -3.0, 1.0, 0.0008732812519882655),
        (0.5, 180.0, -3.0, -0.3, 0.0005552764706139294),
        (0.5, 180.0, -3.0, 0.0, 0.0007759859288980867),
        (0.5, 180.0, -3.0, 0.3, 0.0010241981090893782),
        (0.5, 180.0, -3.0, 1.0, 0.0016669373781768317),
        (0.1, 180.0, -0.5, -0.3, 0.0006042047421516196),
        (0.1, 180.0, -0.5, 0.0, 0.0009354037694630998),
        (0.1, 180.0, -0.5, 0.3, 0.001324393053923759),
        (0.1, 180.0, -0.5, 1.0, 0.0023674408704090094),
    ];

    /// <summary>
    /// Ruling DK: with the star partly over the horizon the clear air's direct single scatter must match Julia's to 5%,
    /// at star elevations −0.3°, 0°, +0.3° and +1°. The rays run low over the datum (0.5 km up, 3° down, toward the
    /// star, across it and away from it; and 0.1 km up, 0.5° down, away from it, where the far samples see the disc
    /// half set), through the renderer's own air piece (halogen_pool_view_probe, pools off) with the glow off.
    /// </summary>
    [Fact]
    public void StarRise_DirectScatter_MatchesJulia()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (worlds, looks, lakes) = Scene(ms: 0);
        var mean = BodyLook.StarAt(Teff).Mean;
        var inp = new List<Vector4>();
        foreach (var c in JuliaRise)
        {
            inp.Add(new(0, 0, (float)(1 + c.Alt / R), 1));
            inp.Add(new(Dir(c.Vaz, c.Vel), 0));
            inp.Add(new(Dir(0, c.El), .02f));
            inp.Add(new(mean, 0));
            inp.Add(new(0, 0, 0, 0));                                       // the datum, bare rock
        }
        using var p = HalogenTerrainTests.Probe.InKerrsLibrary();
        var r = p.PoolView([worlds[0], default], looks, lakes, [.. inp]);
        var bad = new List<string>();
        for (var i = 0; i < JuliaRise.Length; i++)
        {
            var c = JuliaRise[i];
            var got = r[i].InScatter.X;
            var rel = got / c.Red - 1;
            var name = $"{c.Alt} km up, view {c.Vaz}° round {c.Vel}°, star {c.El}°";
            log.WriteLine($"{name}: renderer {got:R}, Julia {c.Red:R} ({rel * 100:+0.00;-0.00}%)");
            if (!(Math.Abs(rel) <= .05)) bad.Add($"{name}: {got:R} against Julia's {c.Red:R} ({rel * 100:+0.0;-0.0}%)");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    /// <summary>Julia's marched Cl₂ column to the edge of the air (10²⁰ cm⁻²; 0.03% from a 5 m march) from an altitude
    /// (km) along an elevation (°): <c>M.star_column(w, M.bands(M.halogen_air(w), 3100.0), [0, 0, 1 + h / R],
    /// [cosd(el), 0, sind(el)])</c>.</summary>
    static readonly (double H, double El, double N)[] JuliaSlant =
    [
        (0.0, 0.0, 350267.57914309873), (0.0, 1.0, 249524.37163573803), (2.0, -1.0, 353197.5637524079),
        (2.0, 0.0, 230797.855613332), (9.5, -4.0, 535957.3180480059), (9.5, 0.0, 32439.38035171784),
        (12.0, 60.0, 336.21310764305036), (20.0, 0.0, 735.2291256152674), (20.0, 5.0, 287.0083291752204),
        (26.0, -1.0, 528.1352944655474), (26.0, 30.0, 33.783023211578524),
    ];

    /// <summary>The root of Ruling DK: the star side's slant column (halCl2Column) is the path's own, within 1% of Julia's
    /// marched column from the datum to 26 km and from 4° under the horizon to 60° up — grazing paths whose column is set
    /// by gas kilometres below or above the point included. Vertical times Chapman on the local scale height ran 4–11%
    /// under near the ground and up to 2.3× over at the tropopause.</summary>
    [Fact]
    public void SlantColumn_MatchesJuliasMarch()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var inp = new List<Vector4>();
        foreach (var c in JuliaSlant) { inp.Add(new((float)c.H, (float)Math.Sin(Rd(c.El)), 0, 0)); inp.Add(new(0, 1, 1, 1)); }
        var worlds = new[] { HalogenPack.Pack(W, Teff), default };
        var bad = new List<string>();
        foreach (var p in HalogenTerrainTests.Probes())
            using (p)
            {
                var got = p.Air(worlds, [.. inp]);
                for (var i = 0; i < JuliaSlant.Length; i++)
                {
                    var c = JuliaSlant[i];
                    var rel = got[i].Column / c.N - 1;
                    log.WriteLine($"{p}: {c.H} km, {c.El}°: {got[i].Column:R} against Julia's {c.N:R} ({rel * 100:+0.000;-0.000}%)");
                    if (!(Math.Abs(rel) <= .01)) bad.Add($"{p}: {c.H} km at {c.El}°: {got[i].Column:R} against {c.N:R} ({rel * 100:+0.0;-0.0}%)");
                }
            }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }
}
