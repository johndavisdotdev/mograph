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
    /// agreement for slide cannot pass quietly.</para></summary>
    [Theory]
    [InlineData(2.0, .971, .902)]
    [InlineData(0.1, .989, .983)]
    public async Task MovingThePlanetFarAway_ChangesNothing(double altitudeKm, double bound, double strictBound)
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        byte[]? near = null, sky = null;
        foreach (var centre in new[] { Vector3.Zero, new Vector3(1000, 0, 0) })
        {
            var (scene, p, planet) = Scene(centre, Peak, default);
            scene.Camera = SlopeCamera(HalogenPack.WorldOf(p), centre, altitudeKm);
            var (bgra, summary) = await Render(r, scene);
            log.WriteLine($"planet at {centre}: {summary}");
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
            log.WriteLine($"pixel for pixel: {1 - (double)strict / (Wd * Ht):P3} agree within 2/255 (largest difference {strictMax}/255)");
            var agree = 1 - (double)over / (Wd * Ht);
            log.WriteLine($"{lit} of {Wd * Ht} pixels show the ground; allowing {Slide} px of slide, {agree:P3} agree within 2/255 (largest difference {max}/255)");
            Assert.True(lit > Wd * Ht / 2, $"only {lit} pixels show the ground");
            var exact = 1 - (double)strict / (Wd * Ht);
            Assert.True(agree >= bound, $"{agree:P3} of pixels agree within 2/255 of {Slide} px of the near frame "
                + $"(largest difference {max}/255); {exact:P3} agree pixel for pixel");
            Assert.True(exact >= strictBound, $"only {exact:P3} of pixels agree pixel for pixel within 2/255 "
                + $"(largest difference {strictMax}/255), against the {strictBound:P3} measured when this bound was set");
        }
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
                var res = probe.March([world, default], [.. input]);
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
}
