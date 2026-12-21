using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

/// <summary>
/// The red dwarf's flare in frames (RHI-2044): its disc brightens and turns bluer, the planet it lights does too, each
/// when the flare's light gets there (light speed 10 units/s), and a star with no flare event draws as before. Scenes
/// have no masses; the lens flare is off so the star's own light is what is measured.
/// </summary>
public class StellarFlareRenderTests
{
    const int W = 160, H = 120;

    /// <summary>A red dwarf look on a sphere of radius 20 at the origin, its flare's kernel facing −y (towards the camera
    /// and the planet), peak <paramref name="peak"/> at film time 0 with t½ = 5 s; optionally a bare planet of radius 4 at
    /// (0, −100, 0).</summary>
    static (HeadlessScene Scene, StarLayer Star) Scene(double peak, bool planet, KerrCamera cam)
    {
        var scene = new HeadlessScene { Camera = cam, ShowGuides = false, Grade = false, Exposure = -10 };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        star.Params().First(p => p.Id == "scale").Set(20);
        scene.Layers.Add(star);
        var s = new StarLayer { Name = "Red dwarf", TargetLayerId = star.Id };
        foreach (var (id, v) in new[] { ("flare", 0.0), ("flarePeak", peak), ("flareTime", 0.0), ("flareHalf", 5.0), ("flareLat", 0.0), ("flareLon", -90.0) })
            s.Params().First(q => q.Id == id).Set(v);
        scene.Layers.Add(s);
        if (planet)
        {
            var m = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
            m.Params().First(p => p.Id == "scale").Set(4); m.SetTranslate(new Vector3(0, -100, 0));
            scene.Layers.Add(m);
            var p = new PlanetLayer { Name = "Planet look", TargetLayerId = m.Id };
            foreach (var (id, v) in new[] { ("atmosphereKm", 0.0), ("clouds", 0.0), ("ocean", 0.0) }) p.Params().FirstOrDefault(q => q.Id == id)?.Set(v);
            scene.Layers.Add(p);
            scene.Exposure = -4;
        }
        return (scene, s);
    }

    static readonly KerrCamera AtStar = new(new Vec3(0, -200, 0), 90, 0, 0, 30);      // the star's disc fills the middle
    static readonly KerrCamera AtPlanet = new(new Vec3(0, -60, 0), -90, 0, 0, 20);   // the planet's day side, star behind

    static async Task<byte[]> Frame(HeadlessScene s, double t)
    {
        using var r = new FrameRenderer();
        s.Time = t;
        return (await r.RenderAsync(s, new FrameSettings(W, H, Final: true, Numerical: false))).Bgra;
    }

    /// <summary>Mean (r, g, b) over the middle 20×20 pixels.</summary>
    static Vector3 Middle(byte[] f)
    {
        var sum = Vector3.Zero;
        for (var y = H / 2 - 10; y < H / 2 + 10; y++) for (var x = W / 2 - 10; x < W / 2 + 10; x++) { var i = 4 * (y * W + x); sum += new Vector3(f[i + 2], f[i + 1], f[i]); }
        return sum / 400;
    }

    [Fact]
    public async Task NoEvent_DrawsTheStarAsBefore()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // an event a day away from the frame leaves it as a star with no event draws it
        var (off, _) = Scene(0, false, AtStar);
        var (far, s) = Scene(1, false, AtStar);
        s.Params().First(q => q.Id == "flareTime").Set(86400);
        Assert.Equal(await Frame(off, 18), await Frame(far, 18));
    }

    [Fact]
    public async Task AtThePeak_TheDiscIsBrighterAndBluer()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (off, _) = Scene(0, false, AtStar);
        var (on, _) = Scene(1, false, AtStar);
        // the light reaching the camera at 20 s left the star at its peak (200 − 20 units at 10 units/s ≈ 18 s ago)
        var a = Middle(await Frame(off, 18)); var b = Middle(await Frame(on, 18));
        Assert.True(b.Y > a.Y + 2 && b.Z > a.Z + 2, $"quiet {a}, at the peak {b}");
        Assert.True(b.Z / b.X > a.Z / a.X * 1.02, $"quiet {a}, at the peak {b}: not bluer");
    }

    [Fact]
    public async Task AtThePeak_ThePlanetIsLitBrighterAndBluer_WhenTheLightGetsThere()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var (off, _) = Scene(0, true, AtPlanet);
        var (on, _) = Scene(1, true, AtPlanet);
        // the planet's lit face is ≈ 96 units from the star and ≈ 36 from the camera: the peak lights what the camera
        // sees at ≈ 13 s, and before about 13 − 5 = 8 s the flare's light had not reached the ground the camera sees
        var quiet = Middle(await Frame(off, 13.2)); var lit = Middle(await Frame(on, 13.2));
        Assert.True(quiet.Y > 10, $"the planet is not lit: {quiet}");
        Assert.True(lit.Y > quiet.Y * 1.2 && lit.Z > quiet.Z * 1.2, $"quiet {quiet}, at the peak {lit}");
        Assert.True(lit.Z / Math.Max(lit.X, 1) > quiet.Z / Math.Max(quiet.X, 1), $"quiet {quiet}, at the peak {lit}: not bluer");
        Assert.Equal(await Frame(off, 6), await Frame(on, 6));
    }
}
