using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>Named cameras: the project file's <c>cameras</c>, their curves, the telephoto floor and the film's end.</summary>
public class NamedCameraTests
{
    static (HeadlessScene Scene, SceneAnimation Anim, ProjectLoad Load) Open(JsonNode root)
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        return (scene, anim, ProjectFile.Read(root, scene, anim));
    }

    static JsonNode Golden(string name) => JsonNode.Parse(File.ReadAllText(Tests.Golden.Project(name)))!;

    static JsonNode Unsaved(JsonNode root)
    {
        var copy = root.DeepClone();
        copy.AsObject().Remove("saved"); copy["animation"]!.AsObject().Remove("saved");
        return copy;
    }

    static readonly KerrCamera Rest = new(new Vec3(1, 2, 3), 10, -5, 2, 40);

    [Theory]
    [InlineData("hole-disk")]
    [InlineData("wormhole")]
    [InlineData("falling")]
    public void LegacyProject_IsOneCameraMain_AndRoundTrips(string name)
    {
        var golden = Golden(name);
        var (scene, anim, load) = Open(golden.DeepClone());

        Assert.Equal(["main"], anim.CameraIds);
        Assert.Equal("main", anim.ActiveCamera);
        Assert.Equal((double)golden["animation"]!["duration"]!, load.End);
        var written = ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration);
        Assert.Null(written["cameras"]);
        // the goldens are hand-written minimal forms (the layers there omit defaulted params), so the comparison is
        // against the golden on everything it holds: the same top-level keys (no "cameras"), camera, scene, layers, curves, end
        Assert.Equal(golden.AsObject().Select(kv => kv.Key).Order(), written.AsObject().Select(kv => kv.Key).Order());
        foreach (var key in new[] { "camera", "scene" })
            Assert.True(JsonNode.DeepEquals(golden[key], written[key]), $"{name}: {key}");
        foreach (var (g, w) in golden["layers"]!.AsArray().Zip(written["layers"]!.AsArray()))
            foreach (var key in new[] { "id", "name", "visible", "kind", "path", "motion", "target" })
                Assert.True(JsonNode.DeepEquals(g![key], w![key]), $"{name}: layer {g["id"]} {key}");
        Assert.Equal(golden["animation"]!["duration"]!.ToJsonString(), written["animation"]!["duration"]!.ToJsonString());
        Assert.Equal(golden["animation"]!["curves"]!.AsArray().Select(c => (string?)c!["id"]), written["animation"]!["curves"]!.AsArray().Select(c => (string?)c!["id"]));

        var noEnd = golden.DeepClone();
        noEnd["animation"]!.AsObject().Remove("duration");
        Assert.Null(Open(noEnd).Load.End);
    }

    [Fact]
    public void NamedCameras_RoundTripThroughTheProjectFile()
    {
        var (scene, anim, _) = Open(Golden("hole-disk"));
        var mesh = scene.Layers.Items.OfType<Mograph.Controls.Layers.MeshLayer>().First().Id;
        anim.AddCamera("orbit", Rest);
        anim.AddCamera("hole", Rest, attach: mesh);
        anim.Key(anim["cam.orbit.x"], 0, 10); anim.Key(anim["cam.orbit.x"], 2, 20);
        anim.Key(anim["cam.hole.z"], 1, 7);
        anim.Key(anim["exposure.orbit"], 0, 3);

        var first = ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration);
        var (scene2, anim2, load2) = Open(first.DeepClone());
        var second = ProjectFile.Write(scene2, anim2, null, FilmClock.Fps, FilmClock.Duration);

        Assert.Empty(load2.Problems);
        Assert.NotNull(first["cameras"]);
        Assert.Equal(Unsaved(first).ToJsonString(), Unsaved(second).ToJsonString());
        Assert.Equal(["orbit", "hole"], anim2.CameraIds);
        Assert.Equal(mesh, anim2.AttachedTo("hole"));
        Assert.Null(anim2.AttachedTo("orbit"));
        Assert.Equal(Rest, anim2.RestOf("orbit"));
        Assert.Equal(2, anim2["cam.orbit.x"].Curve.Keys.Count);
        Assert.Equal(1, anim2["cam.hole.z"].Curve.Keys.Count);
        Assert.Equal(1, anim2["exposure.orbit"].Curve.Keys.Count);
    }

    [Fact]
    public void CameraAt_FollowsTheActiveCamera_AndExposureFallsBack()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        anim.AddCamera("orbit", Rest); anim.AddCamera("surface", Rest);
        anim["cam.orbit.x"].Curve.SetKey(0, 10, CurveInterpolation.Linear); anim["cam.orbit.x"].Curve.SetKey(2, 20, CurveInterpolation.Linear);
        anim.Key(anim["cam.surface.x"], 0, 0);
        anim.Key(anim["exposure"], 0, 1);
        anim.Key(anim["exposure.orbit"], 0, 3);

        anim.ActiveCamera = "orbit";
        anim.Apply(1, scene);
        Assert.Equal(15, scene.Camera.Position.X, 9);
        Assert.Equal(3, scene.Exposure, 9);

        anim.ActiveCamera = "surface";
        anim.Apply(1, scene);
        Assert.Equal(0, scene.Camera.Position.X, 9);
        Assert.Equal(1, scene.Exposure, 9);
    }

    [Fact]
    public void CameraAt_KeepsATelephotoField()
    {
        var anim = new SceneAnimation();
        anim.AddCamera("orbit", Rest);
        anim.Key(anim["cam.orbit.fov"], 0, 0.375);

        Assert.Equal(0.375, anim.CameraAt("orbit", 0, Rest).Fov, 9);
        Assert.Equal(0.1, KerrMath.MinFov);
    }

    [Fact]
    public void BadCameraIds_AreRefused()
    {
        var anim = new SceneAnimation();
        Assert.Throws<ArgumentException>(() => anim.AddCamera("main", Rest));
        Assert.Throws<ArgumentException>(() => anim.AddCamera("Orbit", Rest));
        Assert.Throws<ArgumentException>(() => anim.AddCamera("1a", Rest));
        anim.AddCamera("orbit", Rest); anim.AddCamera("surface", Rest);
        Assert.Throws<ArgumentException>(() => anim.AddCamera("orbit", Rest));
        var ex = Assert.Throws<ArgumentException>(() => anim.ActiveCamera = "nope");
        Assert.Contains("orbit", ex.Message); Assert.Contains("surface", ex.Message);
        Assert.Equal("orbit", anim.ActiveCamera);
    }

    [Fact]
    public void AttachedCamera_IsWhatTheAttachHookSays()
    {
        var anim = new SceneAnimation();
        anim.AddCamera("hole", Rest, "bh");

        Assert.True(anim.HasCameraKeys);
        Assert.Equal(Rest, anim.CameraAt("hole", 0, default));
        string? seen = null;
        anim.Attach = (l, r, t) => { seen = l; return r with { Position = r.Position + new Vec3(100, 0, 0) }; };
        Assert.Equal(101, anim.CameraAt("hole", 0, default).Position.X, 9);
        Assert.Equal("bh", seen);
        anim.Attach = (_, _, _) => null;
        Assert.Equal(Rest, anim.CameraAt("hole", 0, default));
    }

    [Fact]
    public void AttachedToAMissingLayer_IsAProblem_AndTheCameraIsUnattached()
    {
        var (scene, anim, _) = Open(Golden("hole-disk"));
        anim.AddCamera("orbit", Rest, attach: "ghost");
        var file = ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration);

        var (_, anim2, load) = Open(file);

        Assert.Equal(["camera “orbit” is attached to “ghost”, which the project has no layer for"], load.Problems);
        Assert.Equal(["orbit"], anim2.CameraIds);
        Assert.Null(anim2.AttachedTo("orbit"));
    }
}
