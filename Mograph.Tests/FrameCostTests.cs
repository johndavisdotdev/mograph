using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>Timing tests run alone, after the others: a frame's wall time is what they measure.</summary>
[CollectionDefinition(nameof(FrameCostTests), DisableParallelization = true)]
public sealed class FrameCostCollection;

/// <summary>
/// What an offline frame costs besides its GPU time (Task 6b). A frame of an attached camera walks its path from film
/// time 0 in up to 20,000 steps (<see cref="Gravity.Track"/>), and each step asks the simulation for the body it rides
/// and the animation for its keys. These tests pin the three costs that walk used to carry: the simulation's input key
/// rebuilt at every step, the animation's curves found by a linear search, and the sum of it, per frame, against the GPU.
/// </summary>
[Collection(nameof(FrameCostTests))]
public class FrameCostTests(ITestOutputHelper output)
{
    /// <summary>
    /// A film in miniature: a free ball that a camera rides, through a wormhole whose throat is keyed to narrow, with six
    /// cameras keyed at 30 Hz over the first 100 s as the Gargantua film's are, so that the animation holds as many
    /// curves as a real project.
    /// </summary>
    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim) Film()
    {
        var scene = new HeadlessScene { LightSpeed = 10, ShowGuides = false }; var anim = new SceneAnimation();
        var ball = new MeshLayer(MeshImporter.Import("primitive:sphere")) { Id = "ball", Name = "Ball", Motion = MeshMotion.Free };
        foreach (var (id, v) in new[] { ("tx", -5.0), ("vx", 2.0), ("scale", .1) }) ball.Params().First(p => p.Id == id).Set(v);
        scene.Layers.Add(ball); anim.SyncLayer(ball);
        var w = WormholeLayer.Default(Vector3.Zero); scene.Layers.Add(w); anim.SyncLayer(w);
        var radius = anim[SceneAnimation.CurveId(w, w.Params().First(p => p.Id == "radius"))].Curve;
        foreach (var (k, v) in new[] { (0.0, 1.0), (60.0, 1.0), (61.0, .5), (300.0, .5) }) radius.SetKey(k, v, CurveInterpolation.Linear);
        var stars = new StarFieldLayer { Name = "Stars" }; scene.Layers.Add(stars); anim.SyncLayer(stars);
        foreach (var id in new[] { "orbit", "surface", "trip", "rider", "wide", "swarm" })
        {
            anim.AddCamera(id, new KerrCamera(new Vec3(-.6, .2, 0), 0, 0, 0, 60), attach: id == "rider" ? "ball" : null);
            if (id == "rider") continue;
            foreach (var part in new[] { "x", "y", "z", "yaw", "pitch", "roll" })
            {
                var c = anim[SceneAnimation.CameraCurveId(id, part)].Curve;
                for (var k = 0; k < 3000; k++) c.Keys.Add(new CurveKey { Time = k / 30.0, Value = Math.Sin(k * .01), Interpolation = CurveInterpolation.Linear });
            }
        }
        anim.ActiveCamera = "rider";
        return (scene, anim, new SceneSimulation(scene, anim));
    }

    /// <summary>
    /// The simulation is built once and checked for changed inputs by a key made from every simulated layer's parameters
    /// and keys. A frame checks it a handful of times (placing the scene, the camera's three pose samples), not once for
    /// each of the thousands of steps of the camera's path, during which nothing in the scene can change.
    /// </summary>
    [Fact]
    public async Task Frame_ChecksTheSimulationsInputs_AFewTimes_NotOncePerPathStep()
    {
        var (scene, anim, sim) = Film();
        using var r = new FrameRenderer();
        const double t = 20;                                     // 4,800 path steps
        scene.Time = t; anim.Apply(t, scene);
        await r.RenderAsync(scene, new FrameSettings(16, 12, Final: true, Numerical: false));
        var before = sim.InputChecks;
        scene.Time = t + .1; anim.Apply(t + .1, scene);
        await r.RenderAsync(scene, new FrameSettings(16, 12, Final: true, Numerical: false));
        var checks = sim.InputChecks - before;
        output.WriteLine($"{checks} input checks in one frame at {t + .1} s");
        Assert.True(checks <= 10, $"a frame checked the simulation's inputs {checks} times");
    }

    /// <summary>A curve is found by its id at the same cost however many curves the animation holds (a project with six
    /// cameras and its layers holds hundreds): the camera's path asks for a dozen at each of its steps.</summary>
    [Fact]
    public void LayerValue_CostsTheSame_HoweverManyCurvesTheAnimationHolds()
    {
        static (SceneAnimation Anim, Layer Last) With(int layers)
        {
            var anim = new SceneAnimation(); Layer last = null!;
            for (var i = 0; i < layers; i++) { last = WormholeLayer.Default(Vector3.Zero); anim.SyncLayer(last); }
            anim[SceneAnimation.CurveId(last, last.Params().First(p => p.Id == "radius"))].Curve.SetKey(0, 1);
            return (anim, last);
        }
        static double Ms(SceneAnimation anim, Layer last)
        {
            var sw = Stopwatch.StartNew(); double sum = 0;
            for (var i = 0; i < 20_000; i++) sum += anim.LayerValue(last, "radius", i * 1e-3) ?? 0;
            Assert.Equal(20_000, sum);
            return sw.Elapsed.TotalMilliseconds;
        }
        var (few, fewLast) = With(1); var (many, manyLast) = With(40);
        Ms(few, fewLast); Ms(many, manyLast);                    // warm up
        var (a, b) = (Ms(few, fewLast), Ms(many, manyLast));
        output.WriteLine($"{few.Properties.Count} curves: {a:0.0} ms; {many.Properties.Count} curves: {b:0.0} ms (20,000 lookups each)");
        Assert.True(b < 3 * a + 5, $"20,000 lookups take {b:0.0} ms among {many.Properties.Count} curves and {a:0.0} ms among {few.Properties.Count}");
    }

    /// <summary>
    /// Thirty frames of an attached camera at 64×48, at 90 s (the path walk at its full 20,000 steps), cost no more than
    /// their GPU time and a stated budget of 200 ms a frame for the rest (placing the scene, the 20,000-step path walk,
    /// the uniforms and the read-back) in the Debug build the tests run. The rest is measured as the process's CPU time,
    /// which a frame spends only off the GPU (it blocks while the GPU works), because the wall time of a machine shared
    /// with other GPU and CPU work is not reproducible. Before Task 6b it measured 730 ms a frame; after, 117 ms of wall
    /// time on a quiet machine and 154 ms of CPU time on a loaded one (CPU time also counts the runtime's own threads).
    /// A Release build takes about a quarter of that. What is left is the walk itself, from film time 0 at
    /// every frame: it goes only with a walk carried on from frame to frame, which samples the path at other times and
    /// so changes the pictures.
    /// </summary>
    [Fact]
    public async Task Takes_CostPerFrame_IsNearItsGpuTime()
    {
        const double budgetMs = 200;
        var (scene, anim, _) = Film();
        using var r = new FrameRenderer();
        async Task<double> Frame(double t)
        {
            scene.Time = t; anim.Apply(t, scene);
            var f = await r.RenderAsync(scene, new FrameSettings(64, 48, Final: true, Numerical: false));
            return double.Parse(Regex.Match(f.Summary, @"GPU (\d+) ms").Groups[1].Value, CultureInfo.InvariantCulture);
        }
        await Frame(90);                                         // the simulation up to here, the pipeline: once a run
        var me = Process.GetCurrentProcess();
        var sw = Stopwatch.StartNew(); var cpu0 = me.TotalProcessorTime; double gpu = 0;
        for (var n = 1; n < 30; n++) gpu += await Frame(90 + n / 10.0);
        me.Refresh();
        var (wall, cpu) = (sw.Elapsed.TotalMilliseconds, (me.TotalProcessorTime - cpu0).TotalMilliseconds);
        output.WriteLine($"29 frames: {wall:0} ms wall, {gpu:0} ms GPU, {cpu:0} ms CPU: {cpu / 29:0.0} ms a frame besides the GPU");
        Assert.True(cpu < 29 * budgetMs, $"29 frames took {cpu:0} ms of CPU, {cpu / 29:0.0} ms a frame besides their {gpu / 29:0.0} ms on the GPU (budget {budgetMs} ms; {wall:0} ms wall in all)");
    }
}
