using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

/// <summary>The scene animation applies to a scene with no window, and its file form round-trips.</summary>
public class SceneAnimationTests
{
    static (HeadlessScene Scene, MeshLayer Mesh, SceneAnimation Anim) Keyed()
    {
        var scene = new HeadlessScene { Camera = new KerrCamera(new Vec3(1, 2, 3), 40, -5, 0, 50) };
        var mesh = new MeshLayer(MeshImporter.Import("primitive:sphere")) { Id = "ball0001", Name = "Ball" };
        scene.Layers.Add(mesh);
        var anim = new SceneAnimation();
        anim.SyncLayer(mesh);
        anim["cam.x"].Curve.SetKey(0, 10, CurveInterpolation.Linear); anim["cam.x"].Curve.SetKey(2, 20, CurveInterpolation.Linear);
        anim["exposure"].Curve.SetKey(0, 0, CurveInterpolation.Linear); anim["exposure"].Curve.SetKey(2, 1, CurveInterpolation.Linear);
        var scale = anim[SceneAnimation.CurveId(mesh, mesh.Params().First(p => p.Id == "scale"))];
        scale.Curve.SetKey(0, .5, CurveInterpolation.Linear); scale.Curve.SetKey(2, 1.5, CurveInterpolation.Linear);
        return (scene, mesh, anim);
    }

    [Fact]
    public void KeyedCameraExposureAndLayerParameter_ApplyBetweenKeys()
    {
        var (scene, mesh, anim) = Keyed();

        anim.Apply(.5, scene);

        Assert.Equal(12.5, scene.Camera.Position.X, 9);
        Assert.Equal(.25, scene.Exposure, 9);
        Assert.Equal(.75, mesh.Scale, 9);
        // the camera components without keys keep the scene's values
        Assert.Equal(2, scene.Camera.Position.Y, 9);
        Assert.Equal(3, scene.Camera.Position.Z, 9);
        Assert.Equal(40, scene.Camera.Yaw, 9);
        Assert.Equal(50, scene.Camera.Fov, 9);
    }

    [Fact]
    public void WriteThenRead_RoundTripsTheKeys()
    {
        var (scene, mesh, anim) = Keyed();
        var yaw = anim["cam.yaw"].Curve;
        yaw.SetKey(0, 30, CurveInterpolation.Hold);
        var b = yaw.SetKey(1, 60, CurveInterpolation.Bezier); b.In = new CurveHandle(-.25, -5); b.Out = new CurveHandle(.5, 10);
        yaw.SetKey(3, 90, CurveInterpolation.Smooth);

        var json = anim.Write(scene, 30, 4);

        var back = new SceneAnimation();
        back.SyncLayer(mesh);
        Assert.True(back.Read(JsonNode.Parse(json)!, scene, out var summary));
        Assert.Equal("4 animated properties", summary);   // cam.x, cam.yaw, exposure, the scale
        foreach (var c in anim.Curves.Where(c => c.Keys.Count > 0))
        {
            var r = back[c.Id].Curve;
            Assert.Equal(c.Keys.Count, r.Keys.Count);
            for (var i = 0; i < c.Keys.Count; i++)
            {
                Assert.Equal(c.Keys[i].Time, r.Keys[i].Time, 9);
                Assert.Equal(c.Keys[i].Value, r.Keys[i].Value, 9);
                Assert.Equal(c.Keys[i].Interpolation, r.Keys[i].Interpolation);
                Assert.Equal(c.Keys[i].In, r.Keys[i].In);
                Assert.Equal(c.Keys[i].Out, r.Keys[i].Out);
            }
        }
    }

    [Fact]
    public void Write_BakesEveryFrameOfTheDuration()
    {
        var (scene, _, anim) = Keyed();
        var root = JsonNode.Parse(anim.Write(scene, 30, 4))!;
        var frames = root["frames"]!.AsArray();
        Assert.Equal(121, frames.Count);
        // frame 15 is t = 0.5: x halfway along its first quarter
        Assert.Equal(12.5, frames[15]!["pos"]![0]!.GetValue<double>(), 5);
        Assert.Equal("kerr-camera/2", (string?)root["format"]);
    }

    [Fact]
    public void FilmClock_ReadsVersionOneCameraKeysInTimeOrder()
    {
        var root = JsonNode.Parse("""
            { "format": "kerr-camera/1", "scene": { "spin": 0.7 },
              "keys": [ { "t": 2, "pos": [4, 5, 6], "yaw": 10, "pitch": -3, "fov": 40 },
                        { "t": 0, "pos": [1, 2, 3] } ] }
            """)!;

        var (keys, spin) = FilmClock.ReadCamera(root)!.Value;

        Assert.Equal(.7, spin);
        Assert.Equal([0.0, 2.0], keys.Select(k => k.Time));
        Assert.Equal(50, keys[0].Camera.Fov);
        Assert.Equal(new Vec3(4, 5, 6), keys[1].Camera.Position);
        Assert.Equal(40, keys[1].Camera.Fov);
        Assert.Null(FilmClock.ReadCamera(JsonNode.Parse("""{ "format": "kerr-camera/2" }""")!));
        Assert.Equal(30, FilmClock.Fps);
        Assert.Equal(182, FilmClock.Duration);
    }
}
