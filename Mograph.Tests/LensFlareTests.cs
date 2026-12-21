using System.Numerics;
using System.Reflection;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The lens flare from traced star images (RHI-2044): it dims as a ridge covers the star's disc (the halogen planet's
/// massif view of <see cref="HalogenRenderTests"/>, its silhouette from the same twin), turns bluer and stronger for a
/// camera rushing at the star, finds a star just out of frame, and splits into the two images a hole makes of one star.
/// Headless, nothing on screen.
/// </summary>
public class LensFlareTests(ITestOutputHelper log)
{
    static readonly double ObjR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
    static readonly D3 Peak = new(-0.8267014730440557, 0.20830145869919395, -0.522661627413546);
    const double PlanetScale = 4, StarScale = 20, StarDistance = 2000;

    static MetalKerrRenderer Metal(FrameRenderer r) =>
        (MetalKerrRenderer)typeof(FrameRenderer).GetField("_metal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(r)!;

    static async Task<(byte[] Bgra, FlareSource[] Sources, int Dispatches)> Frame(FrameRenderer r, HeadlessScene s, int w, int h)
    {
        var f = await r.RenderAsync(s, new FrameSettings(w, h, Final: true, Numerical: false));
        var m = Metal(r);
        return (f.Bgra, m.LastFlareSources, m.LastProbeDispatches);
    }

    static void Set(Layer l, string id, double v) => l.Params().First(p => p.Id == id).Set(v);

    static Vector3 Phi(FlareSource[] s) => s.Aggregate(Vector3.Zero, (a, x) => a + x.Phi);

    // ── a ridge in front of the star ──

    /// <summary>The massif view (120 km from the 22.5 km massif, 10 km up, level, a 20° field) with the star (radius 20,
    /// 2000 away: 0.57°) seen at <paramref name="above"/> star radii above the silhouette of the middle column.</summary>
    static HeadlessScene Ridge(double above, double flare = 1)
    {
        var scene = new HeadlessScene { Time = 0, ShowGuides = false, Grade = false, Exposure = -6 };
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        Set(planet, "scale", PlanetScale);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", 3390), ("relief", 25), ("riftKm", 9), ("seed", 1), ("atmosphereKm", 0), ("clouds", 0) })
            Set(p, id, v);
        var w = HalogenPack.WorldOf(p);
        var R = w.RadiusKm;
        var e1 = D3.Cross(Peak, new D3(0, 0, 1)).Normalized;
        var q0 = (Peak * Math.Cos(120 / R) + e1 * Math.Sin(120 / R)).Normalized;
        var fwd = (Peak - q0 * D3.Dot(Peak, q0)).Normalized;
        D3 World(D3 radii) => radii * (ObjR * PlanetScale);
        var camAt = World(q0 * (1 + 10 / R));
        var cam = Camera(new Vec3(camAt.X, camAt.Y, camAt.Z), fwd, q0, 20);
        scene.Camera = cam;
        var tanY = Math.Tan(10 * Math.PI / 180);
        var sil = Silhouette(w, q0, 10, fwd, tanY, 360);
        var rho = Math.Asin(StarScale * ObjR / StarDistance);
        var th = sil + above * rho;
        var dir = fwd * Math.Cos(th) + q0 * Math.Sin(th);
        var at = camAt + dir * StarDistance;
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        Set(star, "scale", StarScale);
        star.SetTranslate(new Vector3((float)at.X, (float)at.Y, (float)at.Z));
        var s = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id };
        Set(s, "flare", flare);
        scene.Layers.Add(star); scene.Layers.Add(planet); scene.Layers.Add(s); scene.Layers.Add(p);
        return scene;
    }

    /// <summary>The silhouette's elevation (rad) straight ahead, from the twin (as HalogenRenderTests.PredictedRow).</summary>
    static double Silhouette(HalogenWorld w, D3 q0, double altitudeKm, D3 h, double tanY, int rows)
    {
        double R = w.RadiusKm, pix = 2 * tanY / rows;
        var C = q0 * (1 + altitudeKm / R);
        var best = double.NegativeInfinity;
        for (var al = .02 / R; al < 700 / R;)
        {
            var q = q0 * Math.Cos(al) + h * Math.Sin(al);
            var v = q * (1 + HalogenTerrain.HeightKm(w, q, pix * (q - C).Length) / R) - C;
            best = Math.Max(best, Math.Atan2(D3.Dot(v, q0), D3.Dot(v, h)));
            al += Math.Max(.02, .2 * pix * v.Length * R) / R;
        }
        return best;
    }

    static KerrCamera Camera(Vec3 at, D3 forward, D3 up, double fov)
    {
        var f = forward.Normalized;
        var u = (up - f * D3.Dot(up, f)).Normalized;
        var c = new KerrCamera(at, Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI, 0, fov);
        var (_, rt, up0) = KerrMath.Basis(c);
        var roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z);
        return c with { Roll = roll * 180 / Math.PI };
    }

    [Fact]
    public async Task StarWhollyBehindARidge_GivesNoFlare()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        var (hidden, sources, n) = await Frame(r, Ridge(-3), 640, 360);
        log.WriteLine($"{n} probe dispatches, {sources.Length} sources");
        Assert.True(n > 0, "the star has a lens flare: the probe ran");
        Assert.Empty(sources);
        var (noFlare, _, _) = await Frame(r, Ridge(-3, flare: 0), 640, 360);
        Assert.Equal(noFlare, hidden);
    }

    [Fact]
    public async Task HalfHiddenStar_GivesAboutHalfTheFlare()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        var (_, clear, _) = await Frame(r, Ridge(3), 640, 360);
        var (_, half, _) = await Frame(r, Ridge(0), 640, 360);
        Vector3 a = Phi(clear), b = Phi(half);
        log.WriteLine($"clear {clear.Length} sources Φ {a}; half {half.Length} sources Φ {b}: ratio {b.Y / a.Y:0.000}");
        Assert.Single(clear);
        Assert.InRange(b.Y / a.Y, .38, .62);
        // the frame's flare (with minus without) is dimmer too
        var (withF, _, _) = await Frame(r, Ridge(0), 640, 360);
        Assert.NotEqual((await Frame(r, Ridge(0, flare: 0), 640, 360)).Bgra, withF);
    }

    // ── an empty sky: a moving camera, a star out of frame, a hole ──

    /// <summary>A star (radius 20) at <paramref name="at"/>; the camera at (0, −200, 0) looking along +y with a 40° field,
    /// moving along +y at <paramref name="beta"/> c (light speed 10 units/s).</summary>
    static HeadlessScene Sky(Vector3 at, double beta = 0, double flare = 1, bool hole = false, double exposure = -8)
    {
        var cam = new KerrCamera(new Vec3(0, hole ? -30 : -200, 0), 90, 0, 0, hole ? 50 : 40);
        var scene = new HeadlessScene { Camera = cam, Time = 0, ShowGuides = false, Grade = false, Exposure = exposure, LightSpeed = 10 };
        if (beta > 0) scene.CameraAt = t => cam with { Position = new Vec3(0, cam.Position.Y + beta * 10 * t, 0) };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        Set(star, "scale", hole ? 2 : StarScale); star.SetTranslate(at);
        var s = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id };
        Set(s, "flare", flare);
        scene.Layers.Add(star); scene.Layers.Add(s);
        if (hole)
        {
            var h = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Hole" };
            Set(h, "scale", .5); Set(h, "mass", 1);
            scene.Layers.Add(h);
        }
        return scene;
    }

    /// <summary>Sum of (r, g, b) over the left half of the frame (away from the star at the right): the flare's ghosts and
    /// skirts, less the same frame without the flare.</summary>
    static Vector3 LeftFlare(byte[] with, byte[] without, int w, int h)
    {
        var s = Vector3.Zero;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w / 2; x++)
            {
                var i = 4 * (y * w + x);
                s += new Vector3(with[i + 2] - without[i + 2], with[i + 1] - without[i + 1], with[i] - without[i]);
            }
        return s;
    }

    [Fact]
    public async Task DopplerBoostedStar_GivesABluerStrongerFlare()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        var at = new Vector3(500, 2000, 0);
        var (rest, rs, _) = await Frame(r, Sky(at, exposure: 0), 320, 240);
        var (rest0, _, _) = await Frame(r, Sky(at, flare: 0, exposure: 0), 320, 240);
        var (fast, fs, _) = await Frame(r, Sky(at, beta: .6, exposure: 0), 320, 240);
        var (fast0, _, _) = await Frame(r, Sky(at, beta: .6, flare: 0, exposure: 0), 320, 240);
        Vector3 a = Phi(rs), b = Phi(fs);
        log.WriteLine($"at rest {rs.Length} sources Φ {a} at ({rs[0].Sx:0.000}, {rs[0].Sy:0.000}); at 0.6c {fs.Length} sources Φ {b} at ({fs[0].Sx:0.000}, {fs[0].Sy:0.000})");
        Assert.Single(rs); Assert.Single(fs);
        Assert.True(b.Y > 2 * a.Y, $"Φ at rest {a}, at 0.6c {b}: not stronger");
        Assert.True(b.Z / b.X > 1.5 * (a.Z / a.X), $"Φ at rest {a}, at 0.6c {b}: not bluer");
        Assert.True(Math.Abs(fs[0].Sx) < Math.Abs(rs[0].Sx), "aberration moves the image toward the direction of motion");
        var lr = LeftFlare(rest, rest0, 320, 240); var lf = LeftFlare(fast, fast0, 320, 240);
        log.WriteLine($"the flare's light in the left half: at rest {lr}, at 0.6c {lf}");
        Assert.True(lf.Z > lr.Z && lf.Z + lf.Y + lf.X > lr.Z + lr.Y + lr.X, $"left half: at rest {lr}, at 0.6c {lf}");
    }

    [Fact]
    public async Task Probe_FindsAStarOutOfFrame()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        // 32.5° off the axis from the camera (1400 across, 2200 ahead): outside the frame (half-width tan 25.9°) and the
        // coarse pass (tan 31.3°)
        var at = new Vector3(1400, 2000, 0);
        var (f, s, n) = await Frame(r, Sky(at), 320, 240);
        var (f0, _, _) = await Frame(r, Sky(at, flare: 0), 320, 240);
        log.WriteLine($"{n} dispatches; sources: {string.Join("; ", s.Select(x => $"({x.Sx:0.000}, {x.Sy:0.000}) r {x.Radius:0.0000} Φ {x.Phi}"))}");
        var only = Assert.Single(s);
        Assert.InRange(Math.Abs(only.Sx), 1400.0 / 2200 - .005, 1400.0 / 2200 + .005);
        Assert.NotEqual(f0, f);
    }

    [Fact]
    public async Task BentImages_GiveTwoSources()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        // a hole (M = 1) 30 from the camera, the star 40 behind it and 4 to the side: two images, ±0.3 rad
        var (_, s, n) = await Frame(r, Sky(new Vector3(4, 40, 0), hole: true), 320, 240);
        log.WriteLine($"{n} dispatches; sources: {string.Join("; ", s.Select(x => $"({x.Sx:0.000}, {x.Sy:0.000}) r {x.Radius:0.0000} Φ {x.Phi}"))}");
        Assert.True(s.Length >= 2, $"{s.Length} sources");
        var two = s.OrderByDescending(x => x.Phi.Y).Take(2).ToArray();
        Assert.True(two[0].Sx * two[1].Sx < 0, "the two images are on opposite sides of the hole");
    }

    [Fact]
    public async Task AStarFarFromTheMassCentre_IsStillReached()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        // the film's layout: a light star (a body: it has mass) on one side of the camera, a heavy hole far on the other,
        // so the mass centre sits by the hole and the star is farther from it than the camera's farthest body × 1.25
        var scene = Sky(new Vector3(0, 2000, 0));
        var star = scene.Layers.Items.OfType<MeshLayer>().Single(l => l.Name == "Star");
        Set(star, "mass", 1e-4);
        var h = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Hole" };
        Set(h, "scale", .5); Set(h, "mass", 1);
        h.SetTranslate(new Vector3(0, -3000, 0));
        scene.Layers.Add(h);
        var (f, s, n) = await Frame(r, scene, 160, 120);
        log.WriteLine($"{n} dispatches; sources: {string.Join("; ", s.Select(x => $"({x.Sx:0.000}, {x.Sy:0.000}) r {x.Radius:0.0000} Φ {x.Phi}"))}");
        var only = Assert.Single(s);
        Assert.InRange(only.Sx, -.01, .01);
        // the disc itself is drawn: the frame without the lens flare still has the star at its centre
        Set(scene.Layers.Items.OfType<StarLayer>().Single(), "flare", 0);
        var (bare, _, _) = await Frame(r, scene, 160, 120);
        var c = 4 * (60 * 160 + 80);
        Assert.True(bare[c] + bare[c + 1] + bare[c + 2] > 30, $"the star's centre pixel: {bare[c + 2]}, {bare[c + 1]}, {bare[c]}");
    }

    [Fact]
    public async Task NoFlare_NoProbe()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var r = new FrameRenderer();
        var (_, s, n) = await Frame(r, Sky(new Vector3(0, 2000, 0), flare: 0), 160, 120);
        Assert.Equal(0, n); Assert.Empty(s);
        var bare = new HeadlessScene { Camera = new KerrCamera(new Vec3(0, -200, 0), 90, 0, 0, 40), ShowGuides = false };
        var (_, s2, n2) = await Frame(r, bare, 160, 120);
        Assert.Equal(0, n2); Assert.Empty(s2);
    }
}
