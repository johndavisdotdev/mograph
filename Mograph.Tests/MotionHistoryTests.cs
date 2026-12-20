using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;
using Mograph.Controls.Project;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The kernel's motion history (instAt in Kerr.metal, run through its probe) against the frame's own transforms. Light
/// that leaves a mesh at the film time must see it where the frame puts it: a halogen planet's anchor (camRel) is taken
/// through the instance's current world-to-object transform, so the history read at that time has to agree with it, or
/// the terrain the march draws and the camera it marches from are in two different places.
/// </summary>
public class MotionHistoryTests(ITestOutputHelper log)
{
    static string FilmV2([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));

    /// <summary>F1 (film v2 blocking, surface camera): with wormholes in the scene the history runs 4 s past the film time,
    /// and the planet read from it at the film time was up to 60 km off at the pass (its acceleration across samples
    /// 0.7 s apart, interpolated linearly) and up to 170 km off after it (the interpolation linear in the sample index,
    /// not in time, at 12 000 km/s): the camera, 16–19 km up, was drawn under the ground or above the terrain's shell.
    /// Times: the wall, the ground gone, the pass, the cuts after it, and mid-interval at the kicked planet's full speed.</summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public unsafe void SurfaceCamera_PlanetFromTheHistoryAtTheFilmTime_IsWhereTheAnchorIs()
    {
        double[] times = [116, 118.5, 121.667, 122.8, 124.6, 140, 157.6, 220];
        var root = JsonNode.Parse(File.ReadAllText(FilmV2()))!;
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        Assert.Empty(ProjectFile.Read(root, scene, anim).Problems);
        anim.ActiveCamera = "surface";
        using var sim = new SceneSimulation(scene, anim);
        var compiler = new SceneCompiler();
        using var probe = MetalCompute.FromSource(MetalKerrRenderer.KernelSource().Replace("// @@CUSTOM_LAYERS@@", SceneCompiler.Generate([])),
            kernelOptions: true, kernelPrefix: "motion_");
        const double Rk = 3390;
        var planet = scene.Layers.Items.OfType<Mograph.Controls.Layers.MeshLayer>().Single(m => m.Id == "planetbody");
        var worst = 0.0;
        foreach (var t in times)
        {
            scene.Time = t; anim.Apply(t, scene); sim.Apply(t);
            var d = compiler.Compile(scene.Layers, scene.Camera, t, true, FrameRenderer.GravityFor(scene, false));
            Assert.True(d.HistK > 0 && d.HistLead > 0, $"at {t} s the history is off or has no lead (K {d.HistK}, lead {d.HistLead}): not the F1 case");
            var look = d.Looks.First(l => l.Info.Y == BodyLook.Planet);
            int inst = look.Info.X; double r = look.A.X;

            var ib = probe.Buffer(d.Instances.Length * sizeof(GpuInst)); var ip = MetalCompute.Ptr<GpuInst>(ib);
            for (var i = 0; i < d.Instances.Length; i++) ip[i] = d.Instances[i];
            var mb = probe.Buffer(d.Motion.Length * sizeof(Matrix4x4)); var mp = MetalCompute.Ptr<Matrix4x4>(mb);
            for (var i = 0; i < d.Motion.Length; i++) mp[i] = d.Motion[i];
            var pb = probe.Buffer(16); *MetalCompute.Ptr<Vector4>(pb) = new Vector4((float)t, d.HistLead, d.HistW, d.HistK);
            // light from the film time, and from 2 ms before it (600 km off, past the horizon from 19 km up)
            float t0 = (float)t, t1 = (float)(t - .002);
            var qb = probe.Buffer(32); var qp = MetalCompute.Ptr<Vector4>(qb); qp[0] = new Vector4(t0, inst, 0, 0); qp[1] = new Vector4(t1, inst, 0, 0);
            var ob = probe.Buffer(4 * sizeof(Matrix4x4));
            var b = probe.Begin(); b.Run("motion_inst_probe", 2, 2, ib, mb, pb, qb, ob); b.Commit();
            var w2o = MetalCompute.Ptr<Matrix4x4>(ob)[0]; var w2oBefore = MetalCompute.Ptr<Matrix4x4>(ob)[2];
            foreach (var x in new[] { ib, mb, pb, qb, ob }) probe.Free(x);

            var cam = scene.Camera.Position; var cv = new Vector3((float)cam.X, (float)cam.Y, (float)cam.Z);
            var exact = Vector3.Transform(cv, d.Instances[inst].W2O) / (float)r;   // the anchor's transform
            var drawn = Vector3.Transform(cv, w2o) / (float)r;
            var off = (drawn - exact).Length() * Rk;
            log.WriteLine($"{t,8:0.000} s: camera {(exact.Length() - 1) * Rk,6:0.00} km up by the anchor, {(drawn.Length() - 1) * Rk,8:0.00} km by the history ({off:0.000} km apart)");
            Matrix4x4.Invert(scene.TransformAt!(planet, t1), out var w2oThen);   // the planet's own path, 2 ms earlier
            var offBefore = (Vector3.Transform(cv, w2oBefore) - Vector3.Transform(cv, w2oThen)).Length() / (float)r * Rk;
            log.WriteLine($"          2 ms before: {offBefore:0.000} km from the planet's path");
            worst = Math.Max(worst, Math.Max(off, offBefore));
        }
        // the camera's place is a world float at up to ~2000 units (0.1 km ulps at 847.5 km a unit): 0.5 km is a few of
        // them, and 2–3% of the camera's height
        Assert.True(worst < .5, $"the history puts the planet up to {worst:0.00} km from where the anchor has it");
    }
}
