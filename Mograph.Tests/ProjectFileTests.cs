using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>The project file reads and writes with no window, the same way for the app and the console app.</summary>
public class ProjectFileTests
{
    static (HeadlessScene Scene, SceneAnimation Anim, ProjectLoad Load) Open(JsonNode root)
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        return (scene, anim, ProjectFile.Read(root, scene, anim));
    }

    static JsonNode Golden(string name) => JsonNode.Parse(File.ReadAllText(Tests.Golden.Project(name)))!;

    static double Param(Layer l, string id) => l.Params().First(p => p.Id == id).Get();

    [Fact]
    public void HoleDisk_ReadsItsLayersCameraSceneAndKeys()
    {
        var (scene, anim, load) = Open(Golden("hole-disk"));

        Assert.Empty(load.Problems);
        Assert.Null(load.MusicPath);
        var items = scene.Layers.Items;
        Assert.Equal(["hole0001", "disk0001", "star0001"], items.Select(l => l.Id));
        var hole = Assert.IsType<MeshLayer>(items[0]);
        Assert.Equal("Black hole", hole.Name);
        Assert.Equal(MeshMotion.Keyframed, hole.Motion);
        Assert.Equal(.5, Param(hole, "scale"), 9); Assert.Equal(1, Param(hole, "mass"), 9); Assert.Equal(.6, Param(hole, "spin"), 9);
        var disk = Assert.IsType<AccretionDiskLayer>(items[1]);
        Assert.Equal("hole0001", disk.TargetLayerId);
        Assert.Equal(24, Param(disk, "outer"), 9); Assert.Equal(6500, Param(disk, "temperature"), 9);
        Assert.IsType<StarFieldLayer>(items[2]);
        Assert.Equal(new Vec3(34, -30, 8), scene.Camera.Position);
        Assert.Equal(138.5763, scene.Camera.Yaw, 9);
        Assert.Equal(50, scene.Camera.Fov, 9);
        Assert.True(scene.Grade); Assert.False(scene.ShowGuides); Assert.Equal(10, scene.LightSpeed);
        Assert.Equal(2, anim["cam.x"].Curve.Keys.Count);
        Assert.Equal(.5, anim["exposure"].Curve.Evaluate(4), 9);
        Assert.Equal("3 layers and 6 animated properties", load.Summary);
    }

    [Fact]
    public void Wormhole_ReadsAFreeWormholeAndItsMouths()
    {
        var (scene, _, load) = Open(Golden("wormhole"));

        Assert.Empty(load.Problems);
        var worm = Assert.IsType<WormholeLayer>(scene.Layers.Items[0]);
        Assert.Equal(WormholeMotion.Free, worm.Motion);
        Assert.Equal(12, Param(worm, "b.tx"), 9); Assert.Equal(180, Param(worm, "b.rx"), 9);
        Assert.IsType<StarFieldLayer>(scene.Layers.Items[1]);
    }

    [Fact]
    public void Falling_ReadsTwoFreeBallsWithTheirVelocities()
    {
        var (scene, _, load) = Open(Golden("falling"));

        Assert.Empty(load.Problems);
        var balls = scene.Layers.Items.Cast<MeshLayer>().ToList();
        Assert.Equal(["Left ball", "Right ball"], balls.Select(b => b.Name));
        Assert.All(balls, b => Assert.Equal(MeshMotion.Free, b.Motion));
        // velocities are held as floats
        Assert.Equal(-5, Param(balls[0], "tx"), 6); Assert.Equal(.6, Param(balls[0], "vy"), 6);
        Assert.Equal(-.6, Param(balls[1], "vy"), 6); Assert.Equal(.2, Param(balls[1], "mass"), 6);
    }

    /// <summary>The golden files are hand-written minimal forms (Task 0 ruling), so the round trip is judged on a
    /// written form: read, write, read that, write again, and the two writes agree apart from when they were saved.
    /// Everything the hand-written file set survives the first write.</summary>
    /// <summary>Ruling DQ: a project keeps the headless frames' meter and filmic curve, so the CLI's film renders with them.</summary>
    [Fact]
    public void AutoExposureAndFilmic_RoundTrip()
    {
        var (scene, anim, _) = Open(Golden("hole-disk"));
        Assert.False(scene.AutoExposure); Assert.Equal(ToneCurve.Aces, scene.Tone);
        Assert.Null(ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration)["scene"]!["autoExposure"]);
        scene.AutoExposure = true; scene.Tone = ToneCurve.Filmic;
        var (scene2, _, _) = Open(ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration));
        Assert.True(scene2.AutoExposure); Assert.Equal(ToneCurve.Filmic, scene2.Tone);
    }

    [Theory]
    [InlineData("hole-disk")]
    [InlineData("wormhole")]
    [InlineData("falling")]
    public void ReadThenWrite_GivesEqualJsonApartFromSaved(string name)
    {
        var golden = Golden(name);
        var (scene, anim, _) = Open(golden.DeepClone());
        var first = ProjectFile.Write(scene, anim, null, FilmClock.Fps, FilmClock.Duration);
        var (scene2, anim2, load2) = Open(first.DeepClone());
        var second = ProjectFile.Write(scene2, anim2, null, FilmClock.Fps, FilmClock.Duration);

        Assert.Empty(load2.Problems);
        Assert.Equal(Unsaved(first).ToJsonString(), Unsaved(second).ToJsonString());
        Assert.Equal("mograph-project/2", (string?)first["format"]);
        Assert.True(JsonNode.DeepEquals(golden["camera"], first["camera"]));
        Assert.True(JsonNode.DeepEquals(golden["scene"], first["scene"]));
        var written = first["layers"]!.AsArray();
        foreach (var (gn, wn) in golden["layers"]!.AsArray().Zip(written))
        {
            JsonObject g = gn!.AsObject(), w = wn!.AsObject();
            foreach (var key in new[] { "id", "name", "visible", "kind", "path", "motion", "target" })
                Assert.True(JsonNode.DeepEquals(g[key], w[key]), $"{name}: layer {g["id"]} {key}");
            foreach (var (pid, v) in g["params"]!.AsObject())
                Assert.Equal((double)v!, (double)w["params"]![pid]!, 6);
        }
        Assert.True(JsonNode.DeepEquals(golden["animation"]!["curves"], Curves(first["animation"]!)), $"{name}: curves");
    }

    static JsonNode Unsaved(JsonNode root)
    {
        var copy = root.DeepClone();
        copy.AsObject().Remove("saved"); copy["animation"]!.AsObject().Remove("saved");
        return copy;
    }

    /// <summary>The written curves without their display name and unit, as the hand-written file has them.</summary>
    static JsonNode Curves(JsonNode animation)
    {
        var curves = animation["curves"]!.DeepClone().AsArray();
        foreach (var c in curves.OfType<JsonObject>()) { c.Remove("name"); c.Remove("unit"); }
        return curves;
    }

    [Fact]
    public void VersionOneProject_MigratesToAMeshADiskAndStars()
    {
        var root = JsonNode.Parse("""
            { "format": "mograph-project/1",
              "camera": { "pos": [0, -30, 5], "yaw": 90, "pitch": -9, "roll": 0, "fov": 45 },
              "scene": { "exposure": 0.2, "grade": true, "grid": true, "spin": 0.9, "diskOuter": 18, "temperature": 5000,
                         "diskRate": 2, "showDisk": true, "doppler": false },
              "animation": { "format": "kerr-camera/2", "curves": [ { "id": "spin", "keys": [ { "t": 0, "v": 0.9 }, { "t": 3, "v": 0.5 } ] } ] } }
            """)!;

        var (scene, anim, load) = Open(root);

        Assert.Empty(load.Problems);
        var items = scene.Layers.Items;
        Assert.Equal(3, items.Count);
        var hole = Assert.IsType<MeshLayer>(items[0]);
        Assert.Equal("Black hole", hole.Name);
        Assert.Equal(.5, Param(hole, "scale"), 9); Assert.Equal(1, Param(hole, "mass"), 9); Assert.Equal(.9, Param(hole, "spin"), 9);
        var disk = Assert.IsType<AccretionDiskLayer>(items[1]);
        Assert.Equal(hole.Id, disk.TargetLayerId);
        Assert.Equal(18, Param(disk, "outer"), 9); Assert.Equal(5000, Param(disk, "temperature"), 9);
        Assert.Equal(2, Param(disk, "rate"), 9); Assert.Equal(0, Param(disk, "doppler"), 9);
        Assert.IsType<StarFieldLayer>(items[2]);
        // the old scene curve moved onto the mesh's spin
        Assert.Equal(.5, anim[$"layer.{hole.Id}.spin"].Curve.Evaluate(3), 9);
    }

    [Fact]
    public void UnknownLayerKind_IsReportedAndSkipped()
    {
        var root = JsonNode.Parse("""
            { "format": "mograph-project/2",
              "layers": [ { "id": "fog00001", "name": "Fog", "visible": true, "kind": "nebula" },
                          { "id": "star0001", "name": "Stars", "visible": true, "kind": "stars" } ] }
            """)!;

        var (scene, _, load) = Open(root);

        var problem = Assert.Single(load.Problems);
        Assert.Contains("Fog", problem);
        Assert.Contains("nebula", problem);
        Assert.IsType<StarFieldLayer>(Assert.Single(scene.Layers.Items));
    }

    [Fact]
    public void MissingEnvironmentMap_IsReportedAndTheLightStillLoads()
    {
        var missing = Path.Combine(Path.GetTempPath(), $"no-such-map-{Guid.NewGuid():N}.png");
        var root = JsonNode.Parse($$"""
            { "format": "mograph-project/2",
              "layers": [ { "id": "env00001", "name": "Sky", "visible": true, "kind": "light", "type": "Environment", "shape": "Rectangle",
                            "shadows": false, "env": {{System.Text.Json.JsonSerializer.Serialize(missing)}}, "background": true } ] }
            """)!;

        var (scene, _, load) = Open(root);

        var problem = Assert.Single(load.Problems);
        Assert.Contains(missing, problem);
        Assert.IsType<LightLayer>(Assert.Single(scene.Layers.Items));
    }

    [Fact]
    public void IsProject_KnowsBothVersions()
    {
        Assert.True(ProjectFile.IsProject(JsonNode.Parse("""{ "format": "mograph-project/2" }""")!));
        Assert.True(ProjectFile.IsProject(JsonNode.Parse("""{ "format": "mograph-project/1" }""")!));
        Assert.False(ProjectFile.IsProject(JsonNode.Parse("""{ "format": "kerr-camera/2" }""")!));
    }
}
