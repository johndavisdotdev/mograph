using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// RHI-2167: the star field's exposure-relative floor (plan 2026-12-21-starfield-floor, Rulings S1–S8). The scale the
/// kernel gets is max(stars, floor · 2^(fade · expo) / (0.9 · 2^expo)), so a unit sky() star enters the tone map at
/// <c>floor</c> · 2^(fade · expo): a fixed display level for fade 0, dimming by fade stops per stop the camera closes.
/// With the floor off (0) it is the physical scale, bit for bit. No GPU.
/// </summary>
public class StarFloorTests
{
    static readonly double[] Exposures = [-24, -15.0822, -12.5, -6, 0, 1, 6.5, 14, 24.27];

    [Fact]
    public void Level_IsThePhysicalScale_WhenTheFloorIsOff()
    {
        foreach (var stars in new[] { 0f, 3.5e-7f, 1f, 1.4f })
            foreach (var e in Exposures)
                Assert.Equal(BitConverter.SingleToInt32Bits(stars), BitConverter.SingleToInt32Bits(StarFieldLayer.Level(stars, 0, .0625f, e)));
    }

    [Fact]
    public void Level_HoldsTheDisplayLevel_AcrossExposures()
    {
        foreach (var e in Exposures)
        {
            var level = StarFieldLayer.Level(1e-30f, .02f, 0, e);
            // what the kernel does next: col *= exp2(expo) * .9
            Assert.Equal(.02, level * Math.Pow(2, e) * .9, 6);
        }
    }

    [Fact]
    public void Level_LeavesBrighterPhysicalStarsAlone()
    {
        // at +20 the floor's scale is .02 / (0.9 · 2^20) = 2.1e-8, under the film's physical 3.5e-7
        Assert.Equal(3.5e-7f, StarFieldLayer.Level(3.5e-7f, .02f, 0, 20));
        // at +6.5 it is 2.5e-4, far over it
        Assert.Equal(.02 / (.9 * Math.Pow(2, 6.5)), StarFieldLayer.Level(3.5e-7f, .02f, 0, 6.5), 9);
    }

    [Fact]
    public void Fade_DimsTheFloor_AsTheCameraCloses()
    {
        // fade γ: the floor loses γ stops for each stop the camera closes (γ = 0 a fixed display level, γ = 1 the
        // physical sky's own fall); the floor is the display level at exposure 0
        foreach (var e in Exposures)
            Assert.Equal(.015 * Math.Pow(2, .0625 * e), StarFieldLayer.Level(1e-30f, .015f, .0625f, e) * Math.Pow(2, e) * .9, 6);
        var surface = StarFieldLayer.Level(0, .015f, .0625f, 6.5) * Math.Pow(2, 6.5);
        var hole = StarFieldLayer.Level(0, .015f, .0625f, -15.0822) * Math.Pow(2, -15.0822);
        Assert.Equal(Math.Pow(2, 21.5822 / 16), surface / hole, 4);   // 21.6 stops apart: 2.5× dimmer at the hole
        // γ = 1 is a constant physical scale: the floor then acts as a second brightness
        Assert.Equal(StarFieldLayer.Level(0, .015f, 1, -12), StarFieldLayer.Level(0, .015f, 1, 12), 9);
    }

    static string FilmV2Path([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));

    [Fact]
    public void Film_UsesBrightExposureStableFloor()
    {
        // RHI-2167 reopened (Rulings S6, S7): a much brighter floor whose display level does not move with exposure
        var path = FilmV2Path();
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        var (scene, anim, load) = Open(root);
        Assert.Empty(load.Problems);
        var stars = scene.Layers.Items.OfType<StarFieldLayer>().Single();
        Assert.True(stars.Floor >= .05, $"the film's floor is {stars.Floor}");
        Assert.Equal(0, stars.Fade);
        Assert.Equal(0, anim.LayerValue(stars, "fade", 12) ?? 0);
        // the film's own exposures: +6.5 on the sunlit surface, −15.0822 beside the hole (its physical sky never wins)
        var at = new[] { 6.5, -15.0822, -12.5, 0, 1 }.Select(e => StarFieldLayer.Level(
            (float)(stars.Brightness * stars.Opacity), (float)stars.Floor, (float)stars.Fade, e) * Math.Pow(2, e) * .9).ToArray();
        foreach (var v in at) Assert.Equal(at[0], v, 6);
    }

    static (HeadlessScene Scene, SceneAnimation Anim, ProjectLoad Load) Open(JsonNode root)
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        return (scene, anim, ProjectFile.Read(root, scene, anim));
    }

    static JsonNode HoleDisk() => JsonNode.Parse(File.ReadAllText(Golden.Project("hole-disk")))!;
    static JsonObject StarsParams(JsonNode root)
    {
        var layer = root["layers"]!.AsArray().First(l => (string?)l!["kind"] == "stars")!.AsObject();
        if (layer["params"] is not JsonObject p) layer["params"] = p = new JsonObject();
        return p;
    }

    [Fact]
    public void Floor_RoundTrips_AndDefaultsToZero()
    {
        var (scene, _, load) = Open(HoleDisk());
        Assert.Empty(load.Problems);
        Assert.Equal(0, scene.Layers.Items.OfType<StarFieldLayer>().Single().Floor);

        Assert.Equal(0, scene.Layers.Items.OfType<StarFieldLayer>().Single().Fade);
        var root = HoleDisk(); StarsParams(root)["floor"] = .02; StarsParams(root)["fade"] = .0625;
        var (s2, a2, l2) = Open(root);
        Assert.Empty(l2.Problems);
        Assert.Equal(.02, s2.Layers.Items.OfType<StarFieldLayer>().Single().Floor, 12);
        var written = ProjectFile.Write(s2, a2, null, FilmClock.Fps, FilmClock.Duration);
        Assert.Equal(.02, (double)StarsParams(written)["floor"]!, 12);
        Assert.Equal(.0625, (double)StarsParams(written)["fade"]!, 12);
        var (s3, _, _) = Open(written);
        Assert.Equal(.02, s3.Layers.Items.OfType<StarFieldLayer>().Single().Floor, 12);
        Assert.Equal(.0625, s3.Layers.Items.OfType<StarFieldLayer>().Single().Fade, 12);

        root = HoleDisk(); StarsParams(root)["floor"] = -1.0; StarsParams(root)["fade"] = 3.0;
        var clamped = Open(root).Scene.Layers.Items.OfType<StarFieldLayer>().Single();
        Assert.Equal(0, clamped.Floor); Assert.Equal(1, clamped.Fade);
    }

    [Fact]
    public void Floor_IsKeyable()
    {
        var (scene, anim, _) = Open(HoleDisk());
        var stars = scene.Layers.Items.OfType<StarFieldLayer>().Single();
        Assert.Contains(stars.Params(), p => p.Id == "floor");
        Assert.NotNull(anim[$"layer.{stars.Id}.floor"]);
    }

    static KerrUniforms Uniforms(JsonNode root, double exposure)
    {
        var (scene, anim, load) = Open(root);
        Assert.Empty(load.Problems);
        anim.Apply(0, scene);
        scene.Exposure = exposure;
        var data = new SceneCompiler().Compile(scene.Layers, scene.Camera, 0, true, FrameRenderer.GravityFor(scene, false));
        return FrameRenderer.Uniforms(scene, 64, 48, 100, data);
    }

    static byte[] Bytes(KerrUniforms u)
    {
        var b = new byte[Marshal.SizeOf<KerrUniforms>()];
        MemoryMarshal.Write(b, in u);
        return b;
    }

    [Fact]
    public void Uniforms_WithTheFloorOff_AreByteIdentical()
    {
        foreach (var e in new[] { 6.5, -15.0822 })
        {
            var off = HoleDisk(); StarsParams(off)["floor"] = 0.0;
            Assert.Equal(Bytes(Uniforms(HoleDisk(), e)), Bytes(Uniforms(off, e)));
            Assert.Equal(Uniforms(HoleDisk(), e).Stars, new SceneCompiler().Compile(Open(HoleDisk()).Scene.Layers, new KerrCamera(default, 0, 0, 0, 50), 0, true).Stars);
        }
    }

    [Fact]
    public void Uniforms_CarryTheFloor_AtTheCamerasExposure()
    {
        // the film's physical sky (make_v2.py STARS_BRIGHTNESS), far under the floor at the sunlit surface's +6.5
        var root = HoleDisk(); StarsParams(root)["floor"] = .02; StarsParams(root)["brightness"] = 3.5e-7;
        var u = Uniforms(root, 6.5);
        // negative: the floor is on, and background() draws the fine, narrow-field octaves (Ruling S8)
        Assert.Equal(-.02 / (.9 * Math.Pow(2, 6.5)), u.Stars, 7);
        StarsParams(root)["fade"] = .0625;
        Assert.Equal(-.02 * Math.Pow(2, .0625 * -15) / (.9 * Math.Pow(2, -15)), Uniforms(root, -15).Stars, 3);
        // a hidden star layer gives neither stars nor a floor
        var hidden = HoleDisk(); StarsParams(hidden)["floor"] = .02;
        hidden["layers"]!.AsArray().First(l => (string?)l!["kind"] == "stars")!["visible"] = false;
        Assert.Equal(0, Uniforms(hidden, 6.5).Stars);
    }
}
