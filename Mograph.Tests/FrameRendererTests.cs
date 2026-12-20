using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

/// <summary>Frames rendered with no window: the same compile, uniforms and kernel as the preview, read back as BGRA.</summary>
public class FrameRendererTests
{
    /// <summary>A black hole of mass 1 and spin 0.6 (a sphere inside its horizon), its accretion disk and a star field.</summary>
    static HeadlessScene HoleScene()
    {
        var scene = new HeadlessScene { Camera = KerrMath.LookAt(new KerrCamera(new Vec3(31, -28, 7), 0, 0, 0, 50)), ShowGuides = false, Time = 2 };
        var hole = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Black hole", Motion = MeshMotion.Keyframed, Mass = 1, Spin = .6 };
        hole.Params().First(p => p.Id == "scale").Set(.5);
        scene.Layers.Add(hole);
        scene.Layers.Add(new AccretionDiskLayer { Name = "Accretion disk", TargetLayerId = hole.Id });
        scene.Layers.Add(new StarFieldLayer { Name = "Stars" });
        return scene;
    }

    [Fact]
    public async Task HoleDiskAndStars_RenderTheSameTwice()
    {
        using var r = new FrameRenderer();
        var scene = HoleScene();
        var a = await r.RenderAsync(scene, new FrameSettings(320, 180, Final: true, Numerical: false));
        var b = await r.RenderAsync(scene, new FrameSettings(320, 180, Final: true, Numerical: false));
        Assert.Equal(320 * 180 * 4, a.Bgra.Length);
        Assert.Equal(a.Bgra, b.Bgra);
        var lit = 0;
        for (var i = 0; i < a.Bgra.Length; i += 4) if (a.Bgra[i] + a.Bgra[i + 1] + a.Bgra[i + 2] > 0) lit++;
        Assert.True(lit > 320 * 180 / 10, $"only {lit} of {320 * 180} pixels are not black");
        Assert.Contains("superposed", a.Summary);
        Assert.Contains("1400 steps", a.Summary);
    }

    [Fact]
    public async Task FrameSize_IsTheSettings()
    {
        using var r = new FrameRenderer();
        var f = await r.RenderAsync(HoleScene(), new FrameSettings(64, 36, Final: false, Numerical: false));
        Assert.Equal((64, 36), (f.Width, f.Height));
        Assert.Equal(64 * 36 * 4, f.Bgra.Length);
        Assert.All(Enumerable.Range(0, 64 * 36), i => Assert.Equal(255, f.Bgra[i * 4 + 3]));
    }

    [Fact]
    public async Task CustomShader_IsInTheFirstFrame()
    {
        // a screen layer that paints the whole frame green: present only if its shader was built before the frame
        var path = Path.Combine(Path.GetTempPath(), $"mograph-green-{Guid.NewGuid():N}.metal");
        File.WriteAllText(path, """
            struct Params {
                float3 tint;   // @param color default=0,1,0 label="Tint"
            };
            float4 screen(ScreenIn in, constant Params& p) { return float4(p.tint, 1); }
            """);
        try
        {
            using var r = new FrameRenderer();
            var scene = HoleScene();
            var green = new CustomLayer(path);
            Assert.True(green.HasScreen, green.Error);
            scene.Layers.Add(green);
            var f = await r.RenderAsync(scene, new FrameSettings(64, 36, Final: true, Numerical: false));
            var o = (18 * 64 + 32) * 4;   // the middle, where the hole would be black
            Assert.True(f.Bgra[o + 1] > 200 && f.Bgra[o] < 40 && f.Bgra[o + 2] < 40, $"the middle pixel is BGR {f.Bgra[o]},{f.Bgra[o + 1]},{f.Bgra[o + 2]}, not green");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task BrokenCustomShader_FailsTheFrameWithTheCompilerMessage()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mograph-broken-{Guid.NewGuid():N}.metal");
        File.WriteAllText(path, """
            struct Params { float k; };
            float4 screen(ScreenIn in, constant Params& p) { return float4(nonsense, 1); }
            """);
        try
        {
            using var r = new FrameRenderer();
            var scene = HoleScene();
            scene.Layers.Add(new CustomLayer(path));
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => r.RenderAsync(scene, new FrameSettings(64, 36, Final: true, Numerical: false)));
            Assert.Contains("nonsense", e.Message);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void HeadlessScene_ClampsTheLightSpeedAsThePreviewDoes()
    {
        var s = new HeadlessScene { LightSpeed = .1 };
        Assert.Equal(.5, s.LightSpeed);
        s.LightSpeed = double.PositiveInfinity;
        Assert.Equal(10, s.LightSpeed);
        s.LightSpeed = 5e6;
        Assert.Equal(1e6, s.LightSpeed);
    }
}
