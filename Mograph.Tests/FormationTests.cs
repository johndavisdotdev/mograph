using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Mograph.Controls.Swarm;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// RHI-2169: the wormhole's formation. Five nested toroidal arrays of 150 craft each (20 rings, 3,000 craft) confine
/// and shape the exotic matter at each mouth; at 22 s the field switches off together, the craft scatter outward to
/// the main film's support stations as the mouth opens (22–26 s), and they take the edge array (30 s). The main film's
/// timeline is untouched: this is its own 36 s take.
/// </summary>
public class FormationTests
{
    static readonly Lazy<(HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, SwarmRuntime Rt, SwarmLayer Layer, JsonNode Root)> Shared = new(() =>
    {
        var root = JsonNode.Parse(File.ReadAllText(ProjectPath()))!;
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        ProjectFile.Read(root, scene, anim);
        var l = scene.Layers.Items.OfType<SwarmLayer>().Single();
        var sim = new SceneSimulation(scene, anim);
        var rt = SwarmRuntime.Build(sim, l, SwarmRuntime.InputsKey(root, l), SwarmRuntime.DefaultCacheDir);
        return (scene, anim, sim, rt, l, root);
    });
    static string ProjectPath([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-formation.json"));
    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, SwarmRuntime Rt, SwarmLayer Layer, JsonNode Root) F => Shared.Value;

    [Fact]
    public void Topology_IsToroidal_AtBothMouths()
    {
        var f = F.Rt.Formation!;
        Assert.Equal(3000, f.Crafts.Count);
        Assert.Equal(20, f.Spec.Rings); Assert.Equal(150, f.Spec.PerRing);
        var w = F.Rt.WormAt(36); var B = w.B;
        var byMouth = new int[2];
        for (var i = 0; i < f.Crafts.Count; i++)
        {
            var c = f.Crafts[i]; byMouth[c.Mouth]++;
            var m = w.Mouth(c.Mouth);
            var d = f.Torus[i] - m.C;
            var z = D3.Dot(d, m.Ez); var radial = d - m.Ez * z;
            var minor = B * f.Spec.Minor;
            var onTorus = false;
            for (var nested = 0; nested < 5; nested++)
            {
                var major = B * (f.Spec.Major0 + f.Spec.MajorStep * nested);
                var tube = Math.Sqrt(Math.Pow(radial.Length - major, 2) + z * z);
                if (Math.Abs(tube - minor) < 1e-6) onTorus = true;
            }
            Assert.True(onTorus, $"craft {i} is not on a toroidal ring");
            Assert.True((f.Torus[i] - m.C).Length < B * .6, "the bottle is inside the mouth's edge");
        }
        Assert.Equal(1500, byMouth[0]); Assert.Equal(1500, byMouth[1]);
    }

    [Fact]
    public void Release_IsSynchronized_AndTheFieldGoesOff()
    {
        var f = F.Rt.Formation!;
        Assert.Equal(22, f.Spec.Release);
        var ch = F.Rt.Asset.Channels;
        for (var i = 0; i < 3000; i += 37)
        {
            var before = f.At(i, 21.99, ch);
            Assert.Equal(ClipSchedule.Brace, before.Clip.Clip);
            Assert.True(before.Clip.Ch.Charge > .9, "charged at the release");
            var after = f.At(i, 22.01, ch);
            Assert.Equal(ClipSchedule.Escape, after.Clip.Clip);
            Assert.True(after.Clip.Ch.Burn > .9, "the scatter burn");
            // the field goes off at one time: every craft leaves its torus station on the same clock
            Assert.True((f.At(i, 22.05, ch).Sample.X - f.Torus[i]).Length < .01 * F.Rt.WormAt(36).B);
        }
    }

    [Fact]
    public void Scatter_GoesOutward_AndLandsOnTheEdgeStations()
    {
        var f = F.Rt.Formation!; var w = F.Rt.WormAt(36);
        var outward = 0; var total = 0;
        for (var i = 0; i < 3000; i += 11)
        {
            var r0 = (f.Torus[i] - w.Mouth(f.Crafts[i].Mouth).C).Length;
            var r1 = (f.Position(i, 26) - w.Mouth(f.Crafts[i].Mouth).C).Length;
            if (r1 > r0) outward++;
            total++;
            Assert.Equal(f.Edge[i].Station, f.Position(i, 30));
            Assert.Equal(f.Edge[i].Station, f.Position(i, 36));
        }
        Assert.True(outward > total * .9, $"{outward}/{total} craft moved outward at the opening");
    }

    [Fact]
    public void Arrival_AndScatter_HaveAllFourArmThrusters()
    {
        var f = F.Rt.Formation!; var ch = F.Rt.Asset.Channels;
        foreach (var t in new[] { 1.0, 5.0, 23.0, 27.0 })
            foreach (var i in new[] { 0, 1, 150, 999, 2999 })
            {
                var p = f.At(i, t, ch);
                Assert.Equal(ClipSchedule.Escape, p.Clip.Clip);
                Assert.True(p.Clip.Ch.Burn > .9);
                foreach (var socket in F.Rt.Asset.Nozzles.Where(n => n.Kind == "pod" && n.Name != "dock_service"))
                {
                    var ci = F.Rt.Asset.Channels.ExtraNames.ToList().IndexOf(socket.Channel);
                    Assert.True(p.Clip.Ch.Extra(ci) > .4, $"t {t} craft {i} {socket.Channel}");
                }
            }
    }

    [Fact]
    public void Mouth_OpensInTheScene_NotOnlyInTheShader()
    {
        var root = F.Root;
        var wh = root["layers"]!.AsArray().First(l => (string?)l!["kind"] == "wormhole")!;
        var curves = root["animation"]!["curves"]!.AsArray().ToDictionary(c => (string)c!["id"]!, c => c!);
        double V(string id, double t)
        {
            var keys = curves[id]["keys"]!.AsArray();
            for (var i = 0; i + 1 < keys.Count; i++)
            {
                var a = (double)keys[i]!["t"]!; var b = (double)keys[i + 1]!["t"]!;
                if (t >= a && t <= b) return (double)keys[i]!["v"]! + ((double)keys[i + 1]!["v"]! - (double)keys[i]!["v"]!) * (t - a) / (b - a);
            }
            return (double)keys[^1]!["v"]!;
        }
        Assert.Equal(0.001, V("layer.wh.radius", 0), 6);
        Assert.Equal(0.001, V("layer.wh.radius", 22), 6);
        Assert.True(V("layer.wh.radius", 24) > 0.001 && V("layer.wh.radius", 24) < 58.956);
        Assert.Equal(58.956235595, V("layer.wh.radius", 26), 6);
        Assert.Equal(58.956235595, V("layer.wh.radius", 36), 6);
        Assert.Equal(0.0, V("layer.wh.length", 36), 6);
        Assert.Equal(36.0, (double)F.Root["timeline"]!["end"]!);
    }

    [Fact]
    public void ProjectFile_RoundTripsTheFormation()
    {
        var s = new HeadlessScene(); var anim = new SceneAnimation();
        var layer = new SwarmLayer { Name = "Swarm", Formation = new FormationSpec { Release = 22, Rings = 20, PerRing = 150 } };
        s.Layers.Add(layer); anim.SyncLayer(layer);
        var json = ProjectFile.Write(s, anim, null, 30, 36);
        var s2 = new HeadlessScene(); var load = ProjectFile.Read(JsonNode.Parse(json.ToJsonString())!, s2, new SceneAnimation());
        Assert.Empty(load.Problems);
        var f = Assert.Single(s2.Layers.Items.OfType<SwarmLayer>()).Formation!;
        Assert.Equal(22, f.Release); Assert.Equal(20, f.Rings); Assert.Equal(150, f.PerRing);
    }

    [Fact]
    public async Task Formation_Stages_Render()
    {
        var scene = F.Scene;
        Assert.Equal(new[] { "formation", "formation_a" }, scene.Cameras.Keys.OrderBy(k => k).ToArray());
        foreach (var camera in new[] { "formation", "formation_a" })
            foreach (var t in new[] { 2.0, 12.0, 22.5, 26.0, 30.0 })
            {
                var cam = F.Anim.CameraAt(camera, t, scene.Camera);
                var s = new HeadlessScene { Camera = cam, Time = t, FloatingOrigin = true, LightSpeed = scene.LightSpeed, Exposure = 0, Grade = false, ShowGuides = false, Swarm = F.Rt };
                foreach (var l in scene.Layers.Items) s.Layers.Add(l);
                var img = await SwarmScenes.Render(s, 320, 240);
                var lit = 0; var bad = 0;
                for (var i = 0; i < 320 * 240; i++)
                {
                    if (!double.IsFinite(img.R[i] + img.G[i] + img.B[i])) bad++;
                    if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) lit++;
                }
                Assert.Equal(0, bad); Assert.True(lit > 10, $"formation {camera} t = {t}: {lit} lit pixels");
            }
    }
}
