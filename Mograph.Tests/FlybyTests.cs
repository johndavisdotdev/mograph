using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Mograph.Controls.Swarm;

namespace Mograph.Tests;

/// <summary>
/// Ruling 46: the swarm camera's acceleration to the wormhole's border (86.0–94.5 s) and four close Keystone v2
/// flybys, each on a powered path past the camera with all four arm pods burning. The timeline and the slow-motion map
/// are unchanged.
/// </summary>
public class FlybyTests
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
    static string ProjectPath([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));
    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, SwarmRuntime Rt, SwarmLayer Layer, JsonNode Root) F => Shared.Value;

    [Fact]
    public void FourDistinctPasses_DuringTheAcceleration()
    {
        var l = F.Layer;
        Assert.Equal(4, l.Flybys.Count);
        Assert.Equal(new[] { 3000, 3001, 3002, 3003 }, l.Flybys.Select(f => f.Craft));
        for (var i = 0; i < l.Flybys.Count; i++)
        {
            var f = l.Flybys[i];
            Assert.Equal(ClipSchedule.Escape, f.Clip);
            Assert.True(f.Keys.Count > 30, $"pass {i} has {f.Keys.Count} keys");
            Assert.InRange(f.Keys[0].T, 86.0, 94.5);
            Assert.InRange(f.Keys[^1].T, 86.0, 94.5);
            if (i > 0) Assert.True(f.Keys[0].T > l.Flybys[i - 1].Keys[0].T, "the passes are in order");
        }
    }

    [Fact]
    public void EveryPass_IsAFullBurn_WithAllFourArms()
    {
        var rt = F.Rt; var c = F.Scene.LightSpeed;
        foreach (var f in F.Layer.Flybys)
        {
            var t = (f.Keys[0].T + f.Keys[^1].T) / 2;
            var cr = rt.AllCrafts.First(x => x.Id == f.Craft);
            var cam = F.Anim.CameraAt("swarm", t, F.Scene.Camera);
            var pose = rt.PoseAt(cr, t, new D3(cam.Position.X, cam.Position.Y, cam.Position.Z), c);
            Assert.NotNull(pose);
            Assert.True(pose!.Value.Flyby);
            Assert.Equal(ClipSchedule.Escape, pose.Value.Clip.Clip);
            Assert.True(pose.Value.Clip.Ch.Burn > .9, $"main burn {pose.Value.Clip.Ch.Burn:0.00}");
            var pods = rt.Asset.Nozzles.Where(n => n.Kind == "pod" && n.Name != "dock_service").ToList();
            Assert.Equal(4, pods.Count);
            foreach (var p in pods)
            {
                var ci = rt.Asset.Channels.ExtraNames.ToList().IndexOf(p.Channel);
                Assert.True(ci >= 0, $"pod channel {p.Channel}");
                Assert.True(pose.Value.Clip.Ch.Extra(ci) > .4, $"{p.Channel} = {pose.Value.Clip.Ch.Extra(ci):0.00}");
                if (p.ChannelT.Length > 0) Assert.Contains(p.ChannelT, rt.Asset.Channels.ExtraNames);
            }
        }
    }

    [Fact]
    public void Passes_ClearTheCamera_AndTheMouth()
    {
        var rt = F.Rt; var w = rt.WormAt(94.0); var c = F.Scene.LightSpeed;
        foreach (var f in F.Layer.Flybys)
        {
            foreach (var k in f.Keys)
            {
                var cam = F.Anim.CameraAt("swarm", k.T, F.Scene.Camera);
                var cp = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z);
                var psi = SwarmPlan.Psi(w, (cp - w.Bm.C).Length);
                var metres = (k.X - cp).Length * SwarmRuntime.MetresPerUnit * psi;
                Assert.True(metres > 200, $"craft {f.Craft} at {k.T:0.00} is {metres:0} m from the camera");
                Assert.True((k.X - w.Bm.C).Length > w.Rho0 + .0002, $"craft {f.Craft} at {k.T:0.000} is inside the mouth ({(k.X - w.Bm.C).Length - w.Rho0:0.000000} units above mid-throat)");
            }
        }
    }

    [Fact]
    public void Camera_AcceleratesToTheBorder_Smoothly_AndHolds()
    {
        var a = F.Anim; var scene = F.Scene; var w = F.Rt.WormAt(90);
        D3 P(double t) { var p = a.CameraAt("swarm", t, scene.Camera).Position; return new D3(p.X, p.Y, p.Z); }
        Assert.True((P(94.5) - P(96)).Length < 1e-9, "the camera holds its place after the approach");
        var maxV = 0.0; var maxA = 0.0; var prev = P(86 - 1 / 30.0); var prevV = 0.0;
        for (var t = 86.0; t <= 94.5; t += 1 / 30.0)
        {
            var q = P(t); var psi = SwarmPlan.Psi(w, (q - w.Bm.C).Length);
            var v = (q - prev).Length * SwarmRuntime.MetresPerUnit * psi * 30;
            maxV = Math.Max(maxV, v); maxA = Math.Max(maxA, Math.Abs(v - prevV) * 30); prev = q; prevV = v;
        }
        Assert.True(maxV > 100, $"max speed {maxV:0} m/s");
        Assert.True(maxA < 5000, $"max acceleration {maxA:0} m/s²");
        // outside the mouth all the way, and never on top of the hero's station
        for (var t = 86.0; t <= 96; t += .25)
        {
            var q = P(t); var psi = SwarmPlan.Psi(w, (q - w.Bm.C).Length);
            Assert.True((q - w.Bm.C).Length > w.Rho0, "the camera stays outside mid-throat");
            Assert.True((q - new D3(F.Layer.HeroX, F.Layer.HeroY, F.Layer.HeroZ)).Length * SwarmRuntime.MetresPerUnit * psi > 300, "clearance from the hero");
        }
    }

    [Fact]
    public void ProjectFile_RoundTripsFlybys()
    {
        var s = new HeadlessScene(); var anim = new SceneAnimation();
        var layer = new SwarmLayer { Name = "Swarm" };
        layer.Flybys.Add(new SwarmFlyby { Craft = 3000, Clip = ClipSchedule.Escape, Keys = [new FlybyKey(1, new D3(1, 2, 3), new D3(0, 0, 1), new D3(0, 1, 0), .5), new FlybyKey(2, new D3(4, 5, 6), new D3(0, 0, 1), new D3(0, 1, 0), 1.5)] });
        s.Layers.Add(layer); anim.SyncLayer(layer);
        var json = ProjectFile.Write(s, anim, null, 30, 10);
        var s2 = new HeadlessScene(); var load = ProjectFile.Read(JsonNode.Parse(json.ToJsonString())!, s2, new SceneAnimation());
        Assert.Empty(load.Problems);
        var r = Assert.Single(s2.Layers.Items.OfType<SwarmLayer>());
        var f = Assert.Single(r.Flybys);
        Assert.Equal(3000, f.Craft); Assert.Equal(ClipSchedule.Escape, f.Clip); Assert.Equal(2, f.Keys.Count);
        Assert.Equal(new D3(4, 5, 6), f.Keys[1].X);
    }

    [Fact]
    public async Task EachPass_IsAFullMeshWithFourPodPlumes_InFrame()
    {
        var rt = F.Rt; var scene = F.Scene;
        foreach (var f in F.Layer.Flybys)
        {
            var t = (f.Keys[0].T + f.Keys[^1].T) / 2;
            var cam = F.Anim.CameraAt("swarm", t, scene.Camera);
            var s = new HeadlessScene
            {
                Camera = cam, Time = t, FloatingOrigin = true, LightSpeed = scene.LightSpeed, Exposure = scene.Exposure, Grade = scene.Grade,
                ShowGuides = false, Swarm = rt,
            };
            foreach (var l in scene.Layers.Items) s.Layers.Add(l);
            var w = rt.WormAt(t);
            var data = new SceneCompiler().Compile(s.Layers, cam, t, true, FrameRenderer.GravityFor(s, false));
            var cp = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z);
            var g = SwarmPack.Pack(rt, t, cp, cp, 2 * Math.Tan(cam.Fov * Math.PI / 360) / 240, s.LightSpeed, data.Lights, 0);
            var found = false;
            foreach (var gc in g.Crafts)
            {
                var (_, axes, kick) = SwarmPack.SocketData(gc);
                var pods = Enumerable.Range(0, rt.Asset.Nozzles.Count).Count(i => axes[i].W is >= 6 and <= 9 && kick[i] > 0);
                if (pods >= 4) { found = true; break; }
            }
            Assert.True(found, $"no craft with four pod plumes at pass {f.Craft}");
            var img = await SwarmScenes.Render(s, 320, 240);
            var lit = 0;
            for (var i = 0; i < 320 * 240; i++) if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) lit++;
            Assert.True(lit > 50, $"pass {f.Craft}: {lit} lit pixels");
        }
    }
}
