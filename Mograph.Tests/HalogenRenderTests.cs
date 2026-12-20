using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;
using Mograph.Controls.Project;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The halogen planet's terrain in whole frames (headless, 640×360): its silhouettes where the twin puts them, the same
/// frame wherever the planet is in the world (the camera-relative anchor), a finite frame from inside the rock, the limb
/// where the terrain's shell is, and earth-like planets as they were. The scenes have no masses (straight rays), no air
/// or clouds, and the empty stage's dark sky (told apart by rendering the view again without the planet), so what is
/// drawn is the terrain, grey and lit by its star.
/// </summary>
public class HalogenRenderTests(ITestOutputHelper log)
{
    const int Wd = 640, Ht = 360;
    const double PlanetScale = 4, StarDistance = 300;
    /// <summary>The primitive sphere's object radius (its farthest vertex): the radius a look draws, in object units.</summary>
    static readonly double ObjR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
    /// <summary>The highest of 6000 random directions (seed 5) at a 1e-3 footprint: a 22.5 km massif.</summary>
    static readonly D3 Peak = new(-0.8267014730440557, 0.20830145869919395, -0.522661627413546);

    /// <summary>The scene: a halogen planet (3390 km, peaks 25 km, rifts 9 km, seed 1, no air or clouds) of radius
    /// <see cref="PlanetScale"/> at <paramref name="centre"/>, its star (a red dwarf look on a sphere of radius 20)
    /// <see cref="StarDistance"/> away along <paramref name="toStar"/>, nothing massive, and the camera.</summary>
    static (HeadlessScene Scene, PlanetLayer P, MeshLayer Planet) Scene(Vector3 centre, D3 toStar, KerrCamera camera)
    {
        var scene = new HeadlessScene { Camera = camera, Time = 0, ShowGuides = false, Grade = false };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        star.Params().First(p => p.Id == "scale").Set(20);
        star.SetTranslate(centre + new Vector3((float)(toStar.X * StarDistance), (float)(toStar.Y * StarDistance), (float)(toStar.Z * StarDistance)));
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        planet.Params().First(p => p.Id == "scale").Set(PlanetScale); planet.SetTranslate(centre);
        scene.Layers.Add(star); scene.Layers.Add(planet);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", 3390), ("relief", 25), ("riftKm", 9), ("seed", 1), ("atmosphereKm", 0), ("clouds", 0) })
            p.Params().First(q => q.Id == id).Set(v);
        scene.Layers.Add(new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id });
        scene.Layers.Add(p);
        return (scene, p, planet);
    }

    /// <summary>A point in planet radii about the planet's centre, in the world.</summary>
    static Vec3 World(Vector3 centre, D3 radii) => new(centre.X + radii.X * ObjR * PlanetScale, centre.Y + radii.Y * ObjR * PlanetScale, centre.Z + radii.Z * ObjR * PlanetScale);

    /// <summary>A camera at <paramref name="at"/> looking along <paramref name="forward"/> with <paramref name="up"/> up
    /// (made perpendicular to it): yaw and pitch from the forward axis, roll to bring the camera's up to <paramref name="up"/>.</summary>
    static KerrCamera Camera(Vec3 at, D3 forward, D3 up, double fov)
    {
        var f = forward.Normalized;
        var u = (up - f * D3.Dot(up, f)).Normalized;
        var c = new KerrCamera(at, Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI, 0, fov);
        var (_, rt, up0) = KerrMath.Basis(c);
        var roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z);
        return c with { Roll = roll * 180 / Math.PI };
    }

    static D3 D(Vec3 v) => new(v.X, v.Y, v.Z);

    static async Task<(byte[] Bgra, string Summary)> Render(FrameRenderer r, HeadlessScene s)
    {
        var f = await r.RenderAsync(s, new FrameSettings(Wd, Ht, Final: true, Numerical: false));
        return (f.Bgra, f.Summary);
    }

    static int Lum(byte[] bgra, int x, int y) { var i = 4 * (y * Wd + x); return Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2])); }

    /// <summary>The same view without the planet: the sky (the stage's dark grey), to tell the ground from.</summary>
    static async Task<byte[]> SkyOf(FrameRenderer r, HeadlessScene s, PlanetLayer p, MeshLayer planet)
    {
        s.Layers.Remove(p); s.Layers.Remove(planet);
        var (bgra, _) = await Render(r, s);
        s.Layers.Add(planet); s.Layers.Add(p);
        return bgra;
    }

    /// <summary>Whether a pixel shows something other than the sky (more than 4/255 from it in a channel).</summary>
    static bool Ground(byte[] frame, byte[] sky, int x, int y)
    {
        var i = 4 * (y * Wd + x);
        for (var c = 0; c < 3; c++) if (Math.Abs(frame[i + c] - sky[i + c]) > 4) return true;
        return false;
    }

    // ── the silhouette of a massif on the horizon, from 10 km up ──

    /// <summary>The view: 120 km from the massif's top, 10 km above the datum (the ground under it is at 0.6 km),
    /// looking level at the massif, a 20° field; the star overhead the massif, so every slope facing the camera is lit.</summary>
    static (D3 Q0, D3 Forward, double Fov) MassifView(double R)
    {
        var e1 = D3.Cross(Peak, new D3(0, 0, 1)).Normalized;
        var a = 120 / R;
        var q0 = (Peak * Math.Cos(a) + e1 * Math.Sin(a)).Normalized;
        return (q0, (Peak - q0 * D3.Dot(Peak, q0)).Normalized, 20);
    }

    /// <summary>The first row of column x the ground covers, from the twin: the column's rays lie in a vertical plane
    /// (the camera is level, up the local vertical), and a ray meets the ground when some ground point in that plane is
    /// at least as high as it as seen from the camera (heights faded at the march's footprint, pix·distance). Also the
    /// distance (km) of the point that makes the silhouette.</summary>
    static (int Row, double SilhouetteDeg, double AtKm) PredictedRow(HalogenWorld w, D3 q0, double altitudeKm, D3 forward, D3 right, double tanY, int x)
    {
        double R = w.RadiusKm, pix = 2 * tanY / Ht;
        var sx = ((x + .5) / Wd * 2 - 1) * tanY * Wd / Ht;
        var h = (forward + right * sx).Normalized;
        var C = q0 * (1 + altitudeKm / R);
        double best = double.NegativeInfinity, at = 0;
        for (var al = .02 / R; al < 700 / R;)
        {
            var q = q0 * Math.Cos(al) + h * Math.Sin(al);
            var v = q * (1 + HalogenTerrain.HeightKm(w, q, pix * (q - C).Length) / R) - C;
            var th = Math.Atan2(D3.Dot(v, q0), D3.Dot(v, h));
            if (th > best) { best = th; at = al * R; }
            al += Math.Max(.02, .2 * pix * v.Length * R) / R;
        }
        var sy = Math.Tan(best) * Math.Sqrt(1 + sx * sx);
        return ((int)Math.Ceiling((1 - sy / tanY) * Ht / 2 - .5), best * 180 / Math.PI, at);
    }

    /// <summary>The first row of column x, from the top, that isn't sky.</summary>
    static int FirstGroundRow(byte[] frame, byte[] sky, int x)
    {
        for (var y = 0; y < Ht; y++) if (Ground(frame, sky, x, y)) return y;
        return Ht;
    }

    [Fact]
    public async Task Silhouettes()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var centre = Vector3.Zero;
        var (scene, p, planet) = Scene(centre, Peak, default);
        var w = HalogenPack.WorldOf(p);
        var (q0, fwd, fov) = MassifView(w.RadiusKm);
        var cam = Camera(World(centre, q0 * (1 + 10 / w.RadiusKm)), fwd, q0, fov);
        scene.Camera = cam;
        var (F, Rt, _) = KerrMath.Basis(cam);
        var tanY = Math.Tan(fov * Math.PI / 360);
        using var r = new FrameRenderer();
        var (bgra, summary) = await Render(r, scene);
        var sky = await SkyOf(r, scene, p, planet);
        log.WriteLine(summary);
        // the column through the massif's top: the highest silhouette within 80 columns of the middle
        var cols = Enumerable.Range(Wd / 2 - 80, 161).Where(x => x % 4 == 0).Select(x => (x, P: PredictedRow(w, q0, 10, D(F), D(Rt), tanY, x))).ToList();
        var top = cols.MinBy(c => c.P.Row).x;
        var bad = new List<string>();
        foreach (var x in new[] { top - 6, top - 3, top, top + 3, top + 6 })
        {
            var (row, deg, at) = PredictedRow(w, q0, 10, D(F), D(Rt), tanY, x);
            var seen = FirstGroundRow(bgra, sky, x);
            log.WriteLine($"column {x}: ground from row {seen}; the twin's silhouette {deg:0.0000}° ({at:0.0} km away) puts it at row {row}");
            if (Math.Abs(seen - row) > 2) bad.Add($"column {x}: row {seen}, predicted {row}");
        }
        Assert.True(bad.Count == 0, string.Join("; ", bad));
    }

    // ── the planet far from the origin: the same frame ──

    /// <summary><paramref name="altitudeKm"/> above the massif's flank, 15 km from its top on the camera side of
    /// <see cref="MassifView"/>, looking up the slope and 25° down, a 50° field.</summary>
    static KerrCamera SlopeCamera(HalogenWorld w, Vector3 centre, double altitudeKm)
    {
        var R = w.RadiusKm;
        var e1 = D3.Cross(Peak, new D3(0, 0, 1)).Normalized;
        var qs = (Peak * Math.Cos(15 / R) + e1 * Math.Sin(15 / R)).Normalized;
        var hs = HalogenTerrain.HeightKm(w, qs, 1e-6);
        var level = (Peak - qs * D3.Dot(Peak, qs)).Normalized;
        var f = level * Math.Cos(25 * Math.PI / 180) - qs * Math.Sin(25 * Math.PI / 180);
        return Camera(World(centre, qs * (1 + (hs + altitudeKm) / R)), f, qs, 50);
    }

    /// <summary>
    /// A ray that goes into a pool and comes out the far side before it meets any ground still draws the chlorine. The
    /// chlorine it looks through ends where it leaves the pool, not where the ray finally hits: run the column on past
    /// the exit and the bed the shading reads lands on dry ground beyond the lake, whose height is above the level, so
    /// the depth comes out zero and the pool's own surface is drawn as that far ground's bare rock, undimmed — and the
    /// path handed to the absorption is that much too long with it.
    /// <para>Only a grazing ray does this, and the geometry says how grazing. A ray tipped θ under the horizontal from
    /// H over the level reaches the water once θ² &gt; 2H/R, bottoms out about θ²R/2 under it and comes back up a chord
    /// 2θR long. So θ has to clear √(2H/R) for the ray to go in at all, and stay under √(2(H+d)/R) for it to miss a bed
    /// d down — and the chord has to be shorter than the water, or the ray meets the far shore while it is still under
    /// the level and the pool is drawn correctly from its bed. That puts the camera a few metres up: at a hundred it
    /// would need a hundred km of water, and over that much of it a ray holding within metres of the surface catches on
    /// terrain inside the lake long before it comes out.</para>
    /// <para>So: the longest reach of water on one row of the map that ends at ground standing a km over it; the camera
    /// metres above the level at the near end, looking along it; a sweep of θ with the twin's own march to find where
    /// those rays are, the camera aimed down the middle of that band and the field opened to hold it. If the band comes
    /// out empty the test says so and fails rather than passing on a frame with nothing in it. Then every eighth pixel
    /// is classified against the same march, and a pixel whose ray leaves the pool before it hits ground must not read
    /// as rock — bright and near-neutral. Chlorine of any thickness reads red (green and blue go first) or black.</para>
    /// </summary>
    [Fact]
    public async Task ARayThatLeavesAPoolBeforeItHitsGroundStillDrawsTheChlorine()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var centre = Vector3.Zero;
        var (scene, p, _) = Scene(centre, Peak, default);
        var w = HalogenPack.WorldOf(p); double R = w.RadiusKm;
        var m = HalogenLakes.Of(w);

        // A short reach of water east along a row that ends at ground standing only a little over the pool. Short,
        // because the crossing and the ground beyond it have to fall inside ONE step of the integrator: `twOut` is
        // already `min(w1, sb)`, so a chord that outruns the step is clipped to the step's end and the ray's own hit
        // lands in a later step, where there is no pool to draw and so nothing to cap. Only a little over, because the
        // ray leaves the water climbing at about the shallow angle it went in at, and a shore a km high would take it
        // 200 km to reach. The map's own heights are Spill − Depth, so finding this costs no terrain at all.
        float Coarse(int c) => m.Spill[c] - m.Depth[c];
        int c0 = -1, wall = -1; double runKm = 0, cellKm = 0, shoreKm = 0, best = 0;
        for (var j = 1; j < m.Height - 1; j++)
        {
            double wide = 2 * Math.PI * R * Math.Cos(-Math.PI / 2 + (j + .5) * Math.PI / m.Height) / m.Width;
            if (wide < 1) continue;                                    // the polar rows: cells too small to look along
            for (var i = 0; i < m.Width; i++)
            {
                int c = j * m.Width + i;
                if (float.IsNaN(m.Level[c]) || m.Depth[c] < .3f) continue;
                int d = 1;
                while (d < 18 && !float.IsNaN(m.Level[j * m.Width + (i + d) % m.Width])) d++;
                int n = j * m.Width + (i + d) % m.Width;
                if (d < 5 || d > 9) continue;                       // 30-55 km: the whole event has to fit in one step
                double over = Coarse(n) - m.Level[c];
                double up2 = Coarse(j * m.Width + (i + d + 2) % m.Width) - m.Level[c];
                if (over < .02 || up2 < .6) continue;              // and the bank past it has to be steep, not a ramp
                if (up2 > best) { best = up2; runKm = d * wide; cellKm = wide; c0 = c; wall = n; shoreKm = up2; }
            }
        }
        Assert.True(c0 >= 0, "no pool on this world has a short reach of water running east into ground just over it");
        var qc = HalogenLakes.Direction(m.Width, m.Height, c0 % m.Width, c0 / m.Width);
        var qw = HalogenLakes.Direction(m.Width, m.Height, wall % m.Width, wall / m.Width);
        double level = m.Level[c0], depth = m.Depth[c0];
        // Ten metres up. The chord is then the sweep's to choose — it is 2R√(θ²−θmin²), which runs from nothing to past
        // the whole lake over the dips swept — and what the sweep is looking for is the dip whose chord puts the ray
        // back through the surface right at the far bank. Out there the bank climbs far faster than the ray does
        // (tenths of a degree), so the ground is met within a km or two of the crossing and the whole event stays
        // inside one step of the integrator. That is what this test needs: `twOut` is already `min(w1, sb)`, so a
        // crossing whose ground lies in the NEXT step is clipped to the step's end and there is nothing to cap.
        double camUpKm = .01, dipMin = Math.Sqrt(2 * camUpKm / R);
        var camQ = qc * (1 + (level + camUpKm) / R);
        log.WriteLine($"the pool at cell {c0}: surface {level:0.000} km, {depth:0.000} km deep, {cellKm:0.00} km a cell; " +
            $"{runKm:0.0} km of water east of it into a bank {shoreKm:0.000} km over the level. The camera is " +
            $"{camUpKm * 1000:0.0} m up (dips from {dipMin * 180 / Math.PI:0.000}°).");

        // the twin's own march, in km along the ray, at the footprint the shader's march would use
        double? Hit(D3 dir, double pix)
        {
            var o = camQ * R;
            for (double t = 0; t < 600;)
            {
                var pt = o + dir * t;
                double rad = pt.Length, alt = rad - R;
                var h = HalogenTerrain.HeightKm(w, pt * (1 / rad), Math.Max(pix * t / R, 1e-9));
                if (alt <= h) return t;
                t += Math.Max(.002, (alt - h) * .5);
            }
            return null;
        }
        // where the ray goes under the pool's own surface and comes back out: the sphere at its level
        (double In, double Out)? Pool(D3 dir)
        {
            var o = camQ * R; double rl = R + level;
            double b = D3.Dot(o, dir), cc = D3.Dot(o, o) - rl * rl, disc = b * b - cc;
            if (disc <= 0) return null;
            double sq = Math.Sqrt(disc), t0 = -b - sq, t1 = -b + sq;
            return t1 <= 0 ? null : (Math.Max(t0, 0), t1);
        }
        // 0 nothing at issue, 1 the bed, reached without leaving the pool, 2 out of the pool and on to ground that stands
        // above the level — the case at issue, and the height matters: it is what makes the depth come out zero when the
        // column runs past the exit, and so what draws the pool's surface as that ground's bare rock.
        int Classify(D3 dir, double pix)
        {
            if (Pool(dir) is not { } q || Hit(dir, pix) is not { } t || t <= q.In) return 0;
            if (t <= q.Out) return 1;
            var pt = camQ * R + dir * t;
            return HalogenTerrain.HeightKm(w, pt * (1 / pt.Length), Math.Max(pix * t / R, 1e-9)) > level + .05 ? 2 : 0;
        }

        var up = qc;
        var fwd0 = (qw - qc * D3.Dot(qw, qc)).Normalized;              // along the water, level with the surface
        var right = D3.Cross(fwd0, up).Normalized;
        D3 Dir(double dip, double yaw) => (fwd0 * Math.Cos(dip) - up * Math.Sin(dip) + right * Math.Tan(yaw)).Normalized;
        var dips = Enumerable.Range(0, 600).Select(k => k * 1.4 * Math.PI / 180 / 600).ToArray();
        var sweep = new int[dips.Length];
        Parallel.For(0, dips.Length, k => sweep[k] = Classify(Dir(dips[k], 0), 1e-6));
        int lo = Array.IndexOf(sweep, 2), hi = Array.LastIndexOf(sweep, 2);
        log.WriteLine($"the dip sweep, 0° to 1.400°: " + string.Join("", sweep.Select(v => (char)('0' + v))));
        Assert.True(lo >= 0 && hi > lo, "no ray in the sweep leaves the pool before it hits ground: there is nothing here to test");
        double mid = (dips[lo] + dips[hi]) / 2, width = dips[hi] - dips[lo];
        double fovRad = Math.Max(width * 2.5, 2e-3);
        log.WriteLine($"rays that leave the pool first: {dips[lo] * 180 / Math.PI:0.000}° to {dips[hi] * 180 / Math.PI:0.000}° " +
            $"({width * 180 / Math.PI:0.000}° wide); aimed {mid * 180 / Math.PI:0.000}° down, field {fovRad * 180 / Math.PI:0.000}°");

        var f = Dir(mid, 0);
        scene.Camera = Camera(World(centre, camQ), f, up, fovRad * 180 / Math.PI);
        // the star 40° up and square to the view, so the ground is lit and the colours mean something while the star
        // itself, its glare and its lens flare stay out of frame
        var toStar = right * Math.Cos(65 * Math.PI / 180) + up * Math.Sin(65 * Math.PI / 180);
        var camW = World(centre, camQ);
        scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Star").SetTranslate(
            new Vector3((float)(camW.X + toStar.X * StarDistance), (float)(camW.Y + toStar.Y * StarDistance),
                (float)(camW.Z + toStar.Z * StarDistance)));
        // a white star, not the scene's red dwarf: under that one the rock comes out as red as the chlorine and the two
        // cannot be told apart by colour at all
        scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(6500);
        using var r = new FrameRenderer();
        var (bgra, summary) = await Render(r, scene);
        log.WriteLine(summary);

        // the shader's own pixel: dir ∝ F + right·(u·tanY·aspect) + up·(v·tanY), u and v over the frame
        double tanY = Math.Tan(fovRad / 2), aspect = (double)Wd / Ht, pix = 2 * tanY / Ht;
        var ru = D3.Cross(f, up).Normalized; var uu = D3.Cross(ru, f).Normalized;
        const int Step = 8;
        int gw = Wd / Step, gh = Ht / Step;
        var cls = new int[gw * gh];
        Parallel.For(0, cls.Length, k =>
        {
            int x = k % gw * Step + Step / 2, y = k / gw * Step + Step / 2;
            double u = (x + .5) / Wd * 2 - 1, v = 1 - (y + .5) / Ht * 2;
            cls[k] = Classify((f + ru * (u * tanY * aspect) + uu * (v * tanY)).Normalized, pix);
        });

        // rock reads bright and near-neutral; chlorine of any thickness reads red or black, never both
        bool Rocky(int x, int y)
        {
            int b = bgra[4 * (y * Wd + x)], g = bgra[4 * (y * Wd + x) + 1], rr = bgra[4 * (y * Wd + x) + 2];
            return rr >= 25 && g >= .70 * rr && b >= .35 * rr;
        }
        int bed = 0, outOfIt = 0, bad = 0, rocky = 0;
        var first = new List<string>();
        for (var k = 0; k < cls.Length; k++)
        {
            int gx = k % gw, gy = k / gw, x = gx * Step + Step / 2, y = gy * Step + Step / 2;
            if (Rocky(x, y)) rocky++;
            if (cls[k] == 1) bed++;
            if (cls[k] != 2) continue;
            // only where the whole 3×3 of the sample grid agrees, so a silhouette the twin and the march place a pixel
            // apart is never the thing that fails
            bool solid = true;
            for (var dy = -1; dy <= 1 && solid; dy++)
                for (var dx = -1; dx <= 1 && solid; dx++)
                {
                    int nx = gx + dx, ny = gy + dy;
                    solid = nx < 0 || nx >= gw || ny < 0 || ny >= gh || cls[ny * gw + nx] == 2;
                }
            if (!solid) continue;
            outOfIt++;
            if (!Rocky(x, y)) continue;
            bad++;
            if (first.Count < 6)
                first.Add($"({x},{y}) rgb({bgra[4 * (y * Wd + x) + 2]},{bgra[4 * (y * Wd + x) + 1]},{bgra[4 * (y * Wd + x)]})");
        }
        long[] sum = new long[3]; long n2 = 0;
        for (var k = 0; k < cls.Length; k++)
        {
            if (cls[k] != 2) continue;
            int x = k % gw * Step + Step / 2, y = k / gw * Step + Step / 2;
            n2++; for (var cc = 0; cc < 3; cc++) sum[cc] += bgra[4 * (y * Wd + x) + 2 - cc];
        }
        log.WriteLine($"of {cls.Length} sampled pixels: {bed} reach the bed without leaving the pool, {outOfIt} leave it " +
            $"before they hit ground (3×3 solid), {rocky} read as rock; {bad} of the {outOfIt} read as rock. Mean RGB over " +
            $"all {n2} that leave it: ({(n2 > 0 ? sum[0] / n2 : 0)}, {(n2 > 0 ? sum[1] / n2 : 0)}, {(n2 > 0 ? sum[2] / n2 : 0)})");
        Assert.True(outOfIt >= 100, $"only {outOfIt} sampled pixels leave the pool before they hit ground: too few to test");
        Assert.True(bad == 0, $"{bad} of {outOfIt} pixels whose ray crosses the pool and leaves it before it hits ground are " +
            $"drawn as dry rock, not as the chlorine they look through: {string.Join(", ", first)}");
    }

    /// <summary>How far a pixel may have slid between the two frames: the camera's own world float, 6e-5 units at 1000
    /// units out, is 52 m across the ground 15 km off, and 52 m / 15 km is 3.5 mrad against the 1.4 mrad a pixel covers
    /// over a 50 degree field at 640 wide — so two and a half pixels, rounded up. Derived, not fitted.</summary>
    const int Slide = 3;

    /// <summary>The planet at the origin and 1000 units out: the frames agree where the anchor reaches. The scene's unit
    /// is the primitive sphere's radius times <see cref="PlanetScale"/>, so this world's 3390 km is 4 units and 1 unit is
    /// 847.5 km; a float's ulp at 1000 units is 6.1e-5 of one, which is 52 m on the ground — 1.5e-5 of the planet's own
    /// radius, and the figure <see cref="Slide"/> is derived from. The anchor — the camera taken to the planet in double
    /// — puts the march's first step on the exact camera, so ground hit inside that step is the same ground in both
    /// frames. Beyond it the integrator hands the march a world float again, and the pair of them round to those tens of
    /// metres; the ray also leaves the camera about 1e-4 rad off, which is a couple of pixels at the massif.
    /// <para>So two bounds at each altitude, and they are a reading of the anchor's reach, not a tolerance to tune: each
    /// is the figure measured when it was set, less a percentage point — 2304 pixels at this size, which covers the
    /// whole-percent moves the shading experiments behind <see cref="Slide"/> showed, and nothing like the tens of
    /// percent a real loss of the anchor costs. From 100 m up, where everything in frame is hit in the first step, the
    /// frames are the same frame up to that couple of pixels: 99.954% of pixels match one within <see cref="Slide"/> of
    /// them to 2/255, and 99.385% match pixel for pixel. From 2 km up the far ground is hit in later steps and is read
    /// tens of metres away, so those pixels show different ground and no amount of slide recovers them: 98.197% and
    /// 91.247%, against 99.956% and 100.000% when the ground was a flat grey, which hid it. The far field's precision is
    /// the march's to fix, not the shading's — and both figures are asserted, so a later change that trades the exact
    /// agreement for slide cannot pass quietly.</para>
    /// <para><b>Which frame each bound reads (Ruling BO).</b> The pixel-for-pixel figure is a share of pixels within
    /// 2/255, so for one fixed misplacement it scales with the image's contrast — and the erosion filter legitimately
    /// multiplied the high-contrast pixels (at 100 m up, the share at 8/255 or more a pixel went from 1.9% to 11.5%). So
    /// the pixel bound runs on the pair rendered with the planet's erosion switched off, where it measures what it was
    /// set to measure, the camera ray's and the march's placement, unchanged; and the slide bound runs on the eroded
    /// pair, where Slide pixels of give absorb the contrast and it pins that erosion moves nothing further than that.
    /// Erosion's own placement invariance is pinned at the millimetre by TwoAnchors_GiveTheSameHeights and
    /// GpuHeights_MatchTheTwin. All four figures are logged.</para></summary>
    [Theory]
    [InlineData(2.0, .971, .902)]
    [InlineData(0.1, .989, .983)]
    public async Task MovingThePlanetFarAway_ChangesNothing(double altitudeKm, double bound, double strictBound)
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        var (exactOff, slideOff) = await MovedPair(r, altitudeKm, erosion: false);
        var (exactOn, slideOn) = await MovedPair(r, altitudeKm, erosion: true);
        log.WriteLine($"{altitudeKm} km up, erosion off: {exactOff:P3} pixel for pixel, {slideOff:P3} within {Slide} px; "
            + $"eroded: {exactOn:P3} pixel for pixel, {slideOn:P3} within {Slide} px");
        Assert.True(slideOn >= bound, $"eroded: {slideOn:P3} of pixels agree within 2/255 of {Slide} px of the near frame");
        Assert.True(exactOff >= strictBound, $"erosion off: only {exactOff:P3} of pixels agree pixel for pixel within 2/255, "
            + $"against the {strictBound:P3} measured when this bound was set");
    }

    /// <summary>The planet at the origin and 1000 units out, its erosion switched on or off, the camera placed by the twin
    /// over the same ground: the share of pixels that agree within 2/255 pixel for pixel, and allowing
    /// <see cref="Slide"/> pixels of slide.</summary>
    async Task<(double Exact, double Slide)> MovedPair(FrameRenderer r, double altitudeKm, bool erosion)
    {
        byte[]? near = null, sky = null;
        foreach (var centre in new[] { Vector3.Zero, new Vector3(1000, 0, 0) })
        {
            var (scene, p, planet) = Scene(centre, Peak, default);
            p.Params().First(q => q.Id == "erosion").Set(erosion ? 1 : 0);
            scene.Camera = SlopeCamera(HalogenPack.WorldOf(p), centre, altitudeKm);
            var (bgra, summary) = await Render(r, scene);
            log.WriteLine($"erosion {(erosion ? "on" : "off")}, planet at {centre}: {summary}");
            if (near is null) { near = bgra; sky = await SkyOf(r, scene, p, planet); continue; }
            int over = 0, max = 0, lit = 0, strict = 0, strictMax = 0;
            for (var i = 0; i < Wd * Ht; i++)
            {
                // Pixel for pixel, and then allowing Slide pixels of it.
                int d = 0, slide = int.MaxValue;
                for (var c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(near[4 * i + c] - bgra[4 * i + c]));
                for (var dy = -Slide; dy <= Slide; dy++)
                    for (var dx = -Slide; dx <= Slide; dx++)
                    {
                        int x = i % Wd + dx, y = i / Wd + dy;
                        if (x < 0 || x >= Wd || y < 0 || y >= Ht) continue;
                        var e = 0;
                        for (var c = 0; c < 3; c++) e = Math.Max(e, Math.Abs(near[4 * i + c] - bgra[4 * (y * Wd + x) + c]));
                        slide = Math.Min(slide, e);
                    }
                if (d > 2) strict++;
                strictMax = Math.Max(strictMax, d);
                if (slide > 2) over++;
                max = Math.Max(max, slide);
                if (Ground(near, sky!, i % Wd, i / Wd)) lit++;
            }
            log.WriteLine($"erosion {(erosion ? "on" : "off")}: {lit} of {Wd * Ht} pixels show the ground; largest difference "
                + $"{strictMax}/255 pixel for pixel, {max}/255 within {Slide} px");
            Assert.True(lit > Wd * Ht / 2, $"only {lit} pixels show the ground");
            return (1 - (double)strict / (Wd * Ht), 1 - (double)over / (Wd * Ht));
        }
        throw new InvalidOperationException("two frames were rendered");
    }

    // ── a camera inside the rock ──

    [Fact]
    public async Task CameraUnderground_GivesAFiniteFrame()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var centre = Vector3.Zero;
        var (scene, p, _) = Scene(centre, Peak, default);
        var w = HalogenPack.WorldOf(p);
        var h = HalogenTerrain.HeightKm(w, Peak, 1e-6);
        // half way up inside the massif, looking level
        var e1 = D3.Cross(Peak, new D3(0, 0, 1)).Normalized;
        var camAt = Peak * (1 + h / 2 / w.RadiusKm);
        scene.Camera = Camera(World(centre, camAt), e1, Peak, 50);
        using var r = new FrameRenderer();
        var (bgra, summary) = await Render(r, scene);
        log.WriteLine($"the massif's top {h:0.00} km, the camera at {h / 2:0.00} km: {summary}");
        var max = Enumerable.Range(0, Wd * Ht).Max(i => Lum(bgra, i % Wd, i / Wd));
        log.WriteLine($"brightest pixel {max}/255");
        Assert.True(max <= 2, $"the rock seen from inside is black, but a pixel is {max}/255");
        // the march's first sample is inside: every ray from the camera hits at once (no steps), at a finite t
        var d = new SceneCompiler().Compile(scene.Layers, scene.Camera, 0, false);
        var world = d.Worlds[d.Looks.Single(l => l.Info.Y == BodyLook.Planet).Info.W];
        var rng = new Random(3);
        var input = new List<Vector4>();
        for (var i = 0; i < 64; i++)
        {
            var dir = new D3(2 * rng.NextDouble() - 1, 2 * rng.NextDouble() - 1, 2 * rng.NextDouble() - 1).Normalized;
            input.Add(world.CamRel with { W = 0 }); input.Add(new Vector4((float)dir.X, (float)dir.Y, (float)dir.Z, .1f)); input.Add(new Vector4(1e-3f, 1, 0, 0));
        }
        foreach (var probe in new[] { new HalogenTerrainTests.Probe(false), new HalogenTerrainTests.Probe(true) })
            using (probe)
            {
                GpuWorld[] mw = [world, default];
                var res = probe.March(mw, HalogenTerrainTests.Plane(mw), [.. input]);
                log.WriteLine($"{probe}: {res.Count(x => x.Y > .5f)} of {res.Length} rays hit, most steps {res.Max(x => x.Z)}, t from {res.Min(x => x.X)} to {res.Max(x => x.X)}");
                Assert.All(res, x => { Assert.Equal(1f, x.Y); Assert.Equal(0f, x.Z); Assert.Equal(0f, x.X); });
            }
    }

    // ── the limb from three radii ──

    [Fact]
    public async Task FromThreeRadii_TheLimbIsWhereTheShellIs()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var centre = Vector3.Zero;
        var c = new D3(.3, -.8, .5).Normalized;
        var (scene, p, planet) = Scene(centre, c, default);
        var w = HalogenPack.WorldOf(p);
        const double fov = 45;
        var tanY = Math.Tan(fov * Math.PI / 360);
        var e1 = D3.Cross(c, new D3(0, 0, 1)).Normalized;
        scene.Camera = Camera(World(centre, c * 3), c * -1, D3.Cross(e1, c), fov);
        using var r = new FrameRenderer();
        var (bgra, summary) = await Render(r, scene);
        var sky = await SkyOf(r, scene, p, planet);
        log.WriteLine(summary);
        // the twin's mean height round the limb (where q·c = 1/3), at the footprint there
        var pix = 2 * tanY / Ht; var e2 = D3.Cross(c, e1);
        double sum = 0; const int n = 3600;
        for (var i = 0; i < n; i++)
        {
            var a = 2 * Math.PI * i / n;
            var q = c * (1.0 / 3) + (e1 * Math.Cos(a) + e2 * Math.Sin(a)) * Math.Sqrt(8.0 / 9);
            sum += HalogenTerrain.HeightKm(w, q, pix * Math.Sqrt(8));
        }
        var mean = sum / n;
        double Px(double rho) => Math.Tan(Math.Asin(rho / 3)) / tanY * Ht / 2;
        var lit = 0;
        for (var i = 0; i < Wd * Ht; i++) if (Ground(bgra, sky, i % Wd, i / Wd)) lit++;
        var measured = Math.Sqrt(lit / Math.PI);
        var want = Px(1 + mean / w.RadiusKm);
        log.WriteLine($"disk radius {measured:0.00} px; a sphere of 1 + mean height ({mean:0.00} km) is {want:0.00} px, the datum sphere {Px(1):0.00} px, the shell's top {Px(HalogenTerrain.Shell(w).Outer):0.00} px");
        // nothing dark inside the disk (a NaN would draw black)
        var dark = 0;
        for (var y = 0; y < Ht; y++)
            for (var x = 0; x < Wd; x++)
                if (Math.Sqrt((x + .5 - Wd / 2.0) * (x + .5 - Wd / 2.0) + (y + .5 - Ht / 2.0) * (y + .5 - Ht / 2.0)) < want - 3 && Lum(bgra, x, y) <= 2) dark++;
        log.WriteLine($"{dark} dark pixels inside the disk");
        Assert.Equal(0, dark);
        Assert.True(Math.Abs(measured - want) <= 1, $"the disk's radius is {measured:0.00} px, a sphere of 1 + mean height {want:0.00} px");
    }

    // ── earth-like planets: as they were ──

    static string Looks([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Headless", "looks");

    [Fact]
    public async Task EarthLikePlanets_Unchanged()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // c-skim.json (an earth-like planet skimmed from 8 km) at 0 s, rendered as the CLI renders it; c-skim.png is that
        // frame from the build before the halogen geometry
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var load = ProjectFile.Read(JsonNode.Parse(File.ReadAllText(Path.Combine(Looks(), "c-skim.json")))!, scene, anim);
        Assert.Empty(load.Problems);
        _ = new SceneSimulation(scene, anim);
        scene.Time = 0; anim.Apply(0, scene);
        using var r = new FrameRenderer();
        var f = await r.RenderAsync(scene, new FrameSettings(Wd, Ht, Final: true, Numerical: scene.RenderNumerical));
        log.WriteLine(f.Summary);
        var before = TextureDecoder.FromFile(Path.Combine(Looks(), "c-skim.png"), int.MaxValue);
        Assert.Equal((Wd, Ht), (before.Width, before.Height));
        var max = 0;
        for (var i = 0; i < Wd * Ht; i++)
            for (var c = 0; c < 3; c++) max = Math.Max(max, Math.Abs(f.Bgra[4 * i + 2 - c] - before.Rgba[4 * i + c]));
        log.WriteLine($"largest difference from the frame before {max}/255");
        Assert.True(max <= 2, $"the earth-like frame changed by up to {max}/255");
    }

    // TEMP-T5C: Task 5b's still harness (HalogenRenderTests.cs.withstills), restored for Task 5c's re-baseline. T5B_ERO = 0
    // turns the planet layer's erosion switch off (Ruling BO). T5B_VIEW for the lake still =
    // depthKm,offKm,altKm,fovDeg,starAzDeg,starElDeg,rimKm: the pool is the wet shore cell whose depth is nearest depthKm;
    // the camera goes out along the tangent from offKm until the ground stands rimKm over the pool, sits altKm above it
    // and aims back at that cell.
    [Fact]
    public async Task T5bStill()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("T5B_STILL") is not { } dir) return;
        var v = (Environment.GetEnvironmentVariable("T5B_VIEW") ?? "0.05,2,1.2,50,70,20,0.4").Split(',').Select(double.Parse).ToArray();
        var centre = Vector3.Zero;
        var (scene, p, _) = Scene(centre, Peak, default);
        if (Environment.GetEnvironmentVariable("T5B_ERO") is { } ero) p.Params().First(x => x.Id == "erosion").Set(double.Parse(ero));
        var w = HalogenPack.WorldOf(p); double R = w.RadiusKm;
        var m = HalogenLakes.Of(w);
        bool Wet(int i, int j) => !float.IsNaN(m.Level[((j % m.Height) + m.Height) % m.Height * m.Width + (((i % m.Width) + m.Width) % m.Width)]);
        double LevelAt(D3 d)
        {
            var lat = Math.Asin(Math.Clamp(d.Z, -1, 1)); var lon = Math.Atan2(d.Y, d.X); if (lon < 0) lon += 2 * Math.PI;
            int i = Math.Clamp((int)(lon / (2 * Math.PI) * m.Width), 0, m.Width - 1), j = Math.Clamp((int)((lat + Math.PI / 2) / Math.PI * m.Height), 0, m.Height - 1);
            return m.Level[j * m.Width + i];
        }
        if (Environment.GetEnvironmentVariable("T5B_POSE") is { } poseS)
        {
            // a camera pose given whole (q, height km, aim direction, aim height km, the tangent it was laid out along):
            // Task 5b's own camera, recovered on the field it was set on, put over this field
            var a = poseS.Split(',').Select(double.Parse).ToArray();
            var pq = new D3(a[0], a[1], a[2]).Normalized; var pqc = new D3(a[4], a[5], a[6]).Normalized; var pe1 = new D3(a[8], a[9], a[10]);
            var phg = HalogenTerrain.HeightKm(w, pq, 1e-6); var plv = LevelAt(pq);
            var pcam = World(centre, pq * (1 + a[3] / R));
            var paim = World(centre, pqc * (1 + a[7] / R));
            var pfwd = new D3(paim.X - pcam.X, paim.Y - pcam.Y, paim.Z - pcam.Z).Normalized;
            D3 pE = (pe1 - pq * D3.Dot(pe1, pq)).Normalized; var pN = D3.Cross(pq, pE).Normalized;
            double PRad(double d) => d * Math.PI / 180;
            var ptoStar = (pE * Math.Cos(PRad(v[4])) + pN * Math.Sin(PRad(v[4]))) * Math.Cos(PRad(v[5])) + pq * Math.Sin(PRad(v[5]));
            scene.Camera = Camera(pcam, pfwd, pq, v[3]);
            var pstar = scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Star");
            pstar.SetTranslate(new Vector3((float)(pcam.X + ptoStar.X * StarDistance), (float)(pcam.Y + ptoStar.Y * StarDistance), (float)(pcam.Z + ptoStar.Z * StarDistance)));
            scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(6500);
            double phigh = double.IsNaN(plv) ? phg : Math.Max(phg, plv);
            var pe2 = D3.Cross(pq, pE);
            for (var k = 0; k < 64; k++)
            {
                double rr = 2.0 * (k / 8 + 1) / 8, th = 2 * Math.PI * (k % 8) / 8;
                var qq = (pq + (pE * Math.Cos(th) + pe2 * Math.Sin(th)) * (rr / R)).Normalized;
                var lq = LevelAt(qq);
                phigh = Math.Max(phigh, Math.Max(HalogenTerrain.HeightKm(w, qq, 1e-6), double.IsNaN(lq) ? double.MinValue : lq));
            }
            log.WriteLine($"given pose: camera at {a[3]:0.000} km, ground under it {phg:0.000} km, pool there {(double.IsNaN(plv) ? "none" : $"{plv:0.000} km")}, aim level {a[7]:0.000} km (pool at the aim now {(double.IsNaN(LevelAt(pqc)) ? "none" : $"{LevelAt(pqc):0.000} km")}): clearance {a[3] - (double.IsNaN(plv) ? phg : Math.Max(phg, plv)):0.000} km at the nadir, {a[3] - phigh:0.000} km over the highest ground or pool within 2 km");
            using var pr = new FrameRenderer();
            await pr.RenderAsync(scene, new FrameSettings(1920, 1080, Final: true, Numerical: false));
            var pf = await pr.RenderAsync(scene, new FrameSettings(1920, 1080, Final: true, Numerical: false));
            var pname = Environment.GetEnvironmentVariable("T5B_NAME") ?? "task5b-pose.png";
            File.WriteAllBytes(Path.Combine(dir, pname), Mograph.Controls.Imaging.PngWriter.Encode(pf.Bgra, 1920, 1080));
            log.WriteLine($"{pname}: {pf.Summary}");
            return;
        }
        bool Shore(int c)
        {
            int ci = c % m.Width, cj = c / m.Width;
            for (var dj = -3; dj <= 3; dj++)
                for (var di = -3; di <= 3; di++)
                    if (cj + dj >= 0 && cj + dj < m.Height && !Wet(ci + di, cj + dj)) return true;
            return false;
        }
        var at = Enumerable.Range(0, m.Width * m.Height).Where(i => !float.IsNaN(m.Level[i]) && Shore(i))
            .OrderBy(i => Math.Abs(m.Depth[i] - v[0])).First();
        var qc = HalogenLakes.Direction(m.Width, m.Height, at % m.Width, at / m.Width);
        double level = m.Level[at], depth = m.Depth[at], bed = level - depth;
        int ai = at % m.Width, aj = at / m.Width, bi = ai, bj = aj;
        for (var rad = 1; rad <= 12 && bi == ai && bj == aj; rad++)
            for (var dj = -rad; dj <= rad && bi == ai && bj == aj; dj++)
                for (var di = -rad; di <= rad && bi == ai && bj == aj; di++)
                    if (aj + dj >= 0 && aj + dj < m.Height && !Wet(ai + di, aj + dj)) { bi = ai + di; bj = aj + dj; }
        var qd = HalogenLakes.Direction(m.Width, m.Height, ((bi % m.Width) + m.Width) % m.Width, Math.Clamp(bj, 0, m.Height - 1));
        var e1 = (qd - qc * D3.Dot(qd, qc)).Normalized;
        D3 Away(double km) => (qc * Math.Cos(km / R) + e1 * Math.Sin(km / R)).Normalized;
        var off = v[1];
        if (v[6] > 0)
            for (; off < 400; off += .5)
                if (HalogenTerrain.HeightKm(w, Away(off), 1e-6) > level + v[6]) break;
        var q = Away(off);
        var hg = HalogenTerrain.HeightKm(w, q, 1e-6);
        var cam = World(centre, q * (1 + (Math.Max(hg, level) + v[2]) / R));
        var aim = World(centre, qc * (1 + level / R));
        var fwd = new D3(aim.X - cam.X, aim.Y - cam.Y, aim.Z - cam.Z).Normalized;
        D3 E = (e1 - q * D3.Dot(e1, q)).Normalized; var N = D3.Cross(q, E).Normalized;
        double Rad(double d) => d * Math.PI / 180;
        var toStar = (E * Math.Cos(Rad(v[4])) + N * Math.Sin(Rad(v[4]))) * Math.Cos(Rad(v[5])) + q * Math.Sin(Rad(v[5]));
        scene.Camera = Camera(cam, fwd, q, v[3]);
        var star = scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Star");
        star.SetTranslate(new Vector3((float)(cam.X + toStar.X * StarDistance), (float)(cam.Y + toStar.Y * StarDistance), (float)(cam.Z + toStar.Z * StarDistance)));
        scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(6500);
        // the camera's clearance: its height over the highest ground or pool within 2 km of it, on the twin
        double highest = Math.Max(hg, level);
        for (var k = 0; k < 64; k++)
        {
            var e2 = D3.Cross(q, E);
            double rr = 2.0 * (k / 8 + 1) / 8, th = 2 * Math.PI * (k % 8) / 8;
            var qq = (q + (E * Math.Cos(th) + e2 * Math.Sin(th)) * (rr / R)).Normalized;
            highest = Math.Max(highest, HalogenTerrain.HeightKm(w, qq, 1e-6));
        }
        log.WriteLine($"lake cell {at % m.Width},{at / m.Width}: level {level:0.000} km, depth {depth:0.000} km, bed {bed:0.000} km; camera {off:0.0} km away, ground there {hg:0.000} km, {v[2]} km up: clearance {Math.Max(hg, level) + v[2] - hg:0.000} km at the nadir, {Math.Max(hg, level) + v[2] - highest:0.000} km over the highest ground within 2 km; fov {v[3]}°");
        using var r = new FrameRenderer();
        var sizes = (Environment.GetEnvironmentVariable("T5B_SIZES") ?? "1920x1080").Split(',').Select(t => t.Split('x').Select(int.Parse).ToArray());
        foreach (var sz in sizes)
        {
            int wd = sz[0], ht = sz[1];
            await r.RenderAsync(scene, new FrameSettings(wd, ht, Final: true, Numerical: false));
            var f = await r.RenderAsync(scene, new FrameSettings(wd, ht, Final: true, Numerical: false));
            var name = wd == 1920 ? $"task5b-{string.Join("_", v)}.png" : $"t5b-{wd}-{string.Join("_", v)}.png";
            File.WriteAllBytes(Path.Combine(dir, name), Mograph.Controls.Imaging.PngWriter.Encode(f.Bgra, wd, ht));
            log.WriteLine($"{name}: {f.Summary}");
        }
    }

    // TEMP-T5C: the wide view down a steep flank (Task 5b's T5bDrainage). T5B_VIEW = altKm,fovDeg,starAzDeg,starElDeg,pitchDeg:
    // the place is the steepest dry mid-latitude cell of a coarse scan; the camera sits altKm over it and looks down the
    // slope, pitched pitchDeg below the horizon. T5B_ERO = 0 turns erosion off; T5B_AT = x,y,z holds the place fixed.
    [Fact]
    public async Task T5bDrainage()
    {
        if (!OperatingSystem.IsMacOS() || Environment.GetEnvironmentVariable("T5B_WIDE") is not { } dir) return;
        var v = (Environment.GetEnvironmentVariable("T5B_VIEW") ?? "4,55,130,35,22").Split(',').Select(double.Parse).ToArray();
        var centre = Vector3.Zero;
        var (scene, p, _) = Scene(centre, Peak, default);
        if (Environment.GetEnvironmentVariable("T5B_ERO") is { } ero) p.Params().First(x => x.Id == "erosion").Set(double.Parse(ero));
        var w = HalogenPack.WorldOf(p); double R = w.RadiusKm;
        D3 qc; double bestS = -1;
        if (Environment.GetEnvironmentVariable("T5B_AT") is { } atS)
        {
            var a = atS.Split(',').Select(double.Parse).ToArray(); qc = new D3(a[0], a[1], a[2]).Normalized;
        }
        else
        {
            const int W = 720, H = 360;
            var hs = new double[W * H];
            Parallel.For(0, H, j =>
            {
                for (var i = 0; i < W; i++)
                    hs[j * W + i] = HalogenTerrain.HeightKm(w, HalogenLakes.Direction(W, H, i, j), 1e-4);
            });
            var m = HalogenLakes.Of(w);
            bool Wet(int i, int j)
            {
                for (var dj = -14; dj <= 14; dj++)
                    for (var di = -14; di <= 14; di++)
                    {
                        int jj = Math.Clamp(j * m.Height / H + dj, 0, m.Height - 1);
                        int ii = (((i * m.Width / W + di) % m.Width) + m.Width) % m.Width;
                        if (!float.IsNaN(m.Level[jj * m.Width + ii])) return true;
                    }
                return false;
            }
            int best = -1;
            for (var j = 1; j < H - 1; j++)
                for (var i = 0; i < W; i++)
                {
                    double dx = hs[j * W + (i + 1) % W] - hs[j * W + (i + W - 1) % W], dy = hs[(j + 1) * W + i] - hs[(j - 1) * W + i];
                    var s = Math.Sqrt(dx * dx + dy * dy);
                    if (s > bestS && hs[j * W + i] > 3 && Math.Abs(HalogenLakes.Direction(W, H, i, j).Z) < .55 && !Wet(i, j)) { bestS = s; best = j * W + i; }
                }
            qc = HalogenLakes.Direction(W, H, best % W, best / W);
            bestS /= 2 * Math.PI * R / W;
        }
        var g = HalogenTerrain.LandGradient(w, qc, 1e-4, out _);
        var down = -(g - qc * D3.Dot(g, qc)).Normalized;
        var hc = HalogenTerrain.HeightKm(w, qc, 1e-6);
        var cam = World(centre, qc * (1 + (hc + v[0]) / R));
        double Rad(double d) => d * Math.PI / 180;
        var fwd = (down * Math.Cos(Rad(v[4])) - qc * Math.Sin(Rad(v[4]))).Normalized;
        var E = down; var N = D3.Cross(qc, E).Normalized;
        var toStar = (E * Math.Cos(Rad(v[2])) + N * Math.Sin(Rad(v[2]))) * Math.Cos(Rad(v[3])) + qc * Math.Sin(Rad(v[3]));
        scene.Camera = Camera(cam, fwd, qc, v[1]);
        var star = scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Star");
        star.SetTranslate(new Vector3((float)(cam.X + toStar.X * StarDistance), (float)(cam.Y + toStar.Y * StarDistance), (float)(cam.Z + toStar.Z * StarDistance)));
        scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(6500);
        log.WriteLine($"place q = ({qc.X:R}, {qc.Y:R}, {qc.Z:R}): ground {hc:0.000} km, scan slope {bestS:0.0000}, analytic |grad|/R {g.Length / R:0.0000}; camera {v[0]} km up, fov {v[1]}°, pitch {v[4]}°");
        using var r = new FrameRenderer();
        var sizes = (Environment.GetEnvironmentVariable("T5B_SIZES") ?? "1920x1080").Split(',').Select(t => t.Split('x').Select(int.Parse).ToArray());
        foreach (var sz in sizes)
        {
            int wd = sz[0], ht = sz[1];
            if (Environment.GetEnvironmentVariable("T5B_ONCE") is null) await r.RenderAsync(scene, new FrameSettings(wd, ht, Final: true, Numerical: false));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var f = await r.RenderAsync(scene, new FrameSettings(wd, ht, Final: true, Numerical: false));
            var ms = sw.Elapsed.TotalMilliseconds;
            var name = (Environment.GetEnvironmentVariable("T5B_NAME") is { } nm ? nm + "-" : "") + $"t5b-drainage-{wd}-{string.Join("_", v)}.png";
            File.WriteAllBytes(Path.Combine(dir, name), Mograph.Controls.Imaging.PngWriter.Encode(f.Bgra, wd, ht));
            log.WriteLine($"{name}: {f.Summary}; wall {ms:0} ms");
        }
    }
}
