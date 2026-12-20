using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// The animation finds its curves through an index (Task 6b). These tests pin that the index follows every change to
/// the curves, and that lookups stay right when made from several threads while the curves change: the app compiles a
/// numerical frame on a worker thread while the UI thread may scrub, apply or re-sync a layer.
/// </summary>
public class CurveIndexTests
{
    static MeshLayer Ball(string id) => new(MeshImporter.Import("primitive:sphere")) { Id = id, Name = id };
    static readonly KerrCamera Rest = new(new Vec3(1, 2, 3), 40, -5, 0, 50);

    static void KeyFlat(SceneAnimation anim, Layer layer, string param, double v)
    {
        var c = anim[$"layer.{layer.Id}.{param}"].Curve;
        c.SetKey(0, v, CurveInterpolation.Linear); c.SetKey(10, v, CurveInterpolation.Linear);
    }

    [Fact]
    public void Index_FollowsCurvesAdded_Removed_AndAddedAgain()
    {
        var anim = new SceneAnimation();
        var ball = Ball("ball0001");

        // asked for before the layer has curves: nothing, and that answer must not outlive the layer's curves arriving
        Assert.Null(anim.LayerValue(ball, "scale", 1));
        Assert.Null(anim.Find("layer.ball0001.scale"));
        anim.SyncLayer(ball);
        KeyFlat(anim, ball, "scale", 2);
        Assert.Equal((double?)2, anim.LayerValue(ball, "scale", 1));
        Assert.NotNull(anim.Find("layer.ball0001.scale"));

        // removed: gone from every lookup
        anim.RemoveLayer(ball);
        Assert.Null(anim.LayerValue(ball, "scale", 1));
        Assert.Null(anim.Find("layer.ball0001.scale"));

        // added again with other keys: the new curve, not the old one
        anim.SyncLayer(ball);
        Assert.Null(anim.LayerValue(ball, "scale", 1));
        KeyFlat(anim, ball, "scale", 3);
        Assert.Equal((double?)3, anim.LayerValue(ball, "scale", 1));

        anim.ClearLayers();
        Assert.Null(anim.LayerValue(ball, "scale", 1));
        Assert.Null(anim.Find("layer.ball0001.scale"));

        // a named camera cleared and added again under the same id: its new curves and new rest pose
        anim.AddCamera("orbit", Rest);
        anim["cam.orbit.x"].Curve.SetKey(0, 5, CurveInterpolation.Linear);
        Assert.Equal(5, anim.CameraAt("orbit", 1, Rest).Position.X);
        anim.ClearCameras();
        Assert.Null(anim.Find("cam.orbit.x"));
        Assert.Throws<ArgumentException>(() => anim.CameraAt("orbit", 1, Rest));
        var rest2 = new KerrCamera(new Vec3(7, 8, 9), 10, 0, 0, 60);
        anim.AddCamera("orbit", rest2);
        Assert.Equal(7, anim.CameraAt("orbit", 1, rest2).Position.X); // unkeyed: the new rest pose, not the old curve's 5
        anim["cam.orbit.x"].Curve.SetKey(0, 6, CurveInterpolation.Linear);
        Assert.Equal(6, anim.CameraAt("orbit", 1, rest2).Position.X);
    }

    [Fact]
    public async Task Lookups_FromSeveralThreads_WhileTheCurvesChange_AreRightAndNeverThrow()
    {
        var anim = new SceneAnimation();
        var balls = Enumerable.Range(0, 8).Select(i => Ball($"ball{i:0000}")).ToArray();
        foreach (var (b, i) in balls.Select((b, i) => (b, i))) { anim.SyncLayer(b); KeyFlat(anim, b, "scale", i + 1); KeyFlat(anim, b, "tx", -i); }
        anim["cam.x"].Curve.SetKey(0, 0, CurveInterpolation.Linear); anim["cam.x"].Curve.SetKey(10, 10, CurveInterpolation.Linear);
        var spare = Ball("spare001"); anim.SyncLayer(spare);

        // run until enough lookups and changes have overlapped (at least 1.5 s), on threads of their own so that a busy
        // thread pool cannot starve them; give up after 60 s
        var start = DateTime.UtcNow; var lookups = 0L; var changes = 0L;
        bool Going() => DateTime.UtcNow - start < TimeSpan.FromSeconds(60)
                         && (DateTime.UtcNow - start < TimeSpan.FromSeconds(1.5) || Interlocked.Read(ref lookups) < 20_000 || Interlocked.Read(ref changes) < 200);
        Task Run(Action body) => Task.Factory.StartNew(body, TaskCreationOptions.LongRunning);
        var readers = Enumerable.Range(0, Math.Max(4, Environment.ProcessorCount / 2)).Select(r => Run(() =>
        {
            var rng = new Random(r);
            while (Going())
            {
                var t = rng.NextDouble() * 10; var i = rng.Next(balls.Length);
                Assert.Equal((double?)(i + 1), anim.LayerValue(balls[i], "scale", t));
                Assert.Equal((double?)-i, anim.LayerValue(balls[i], "tx", t));
                Assert.Equal(t, anim.CameraAt(SceneAnimation.MainCamera, t, Rest).Position.X, 9);
                Assert.Same(anim["cam.x"], anim.Find("cam.x"));
                Interlocked.Increment(ref lookups);
            }
        })).ToList();
        // the UI thread's part: the curves change under the readers, and each change throws the index away
        var writer = Run(() =>
        {
            while (Going())
            {
                anim.SyncLayer(spare);
                if (Interlocked.Increment(ref changes) % 2 == 0) anim.RemoveLayer(spare);
            }
        });
        await Task.WhenAll([.. readers, writer]).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.True(lookups >= 20_000 && changes >= 200, $"{lookups} lookups and {changes} changes: too few to have raced");
    }
}
