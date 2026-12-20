using System.Numerics;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit;

namespace Mograph.Tests;

/// <summary>Cameras that ride a simulated body: its axes, its motion (the offset contracted along it), and its frame
/// kept through a wormhole crossing.</summary>
public class AttachedCameraTests
{
    // (Vec3's generated ToString recurses through Normalized: messages print D3s)
    static D3 V(Vec3 v) => new(v.X, v.Y, v.Z);

    [Fact]
    public void RigidInverse_UndoesTheMotion()
    {
        var w = WormholeMathTests.Worm(1, 0);
        var a = 30 * Math.PI / 180;
        var at = w.A.C + new D3(-Math.Cos(a), Math.Sin(a), 0) * w.RhoIn;
        var r = Rigid.Through(w, 0, at);
        Assert.False(r.IsIdentity);
        var id = r.Inverse().After(r);
        foreach (var (got, want) in new[] { (id.X, D3.Axis(0)), (id.Y, D3.Axis(1)), (id.Z, D3.Axis(2)), (id.T, default(D3)) })
            Assert.True((got - want).Length < 1e-12, $"{got} against {want}");
        var p = new D3(.3, -1.7, 2.9);
        Assert.True((r.Inverse().Point(r.Point(p)) - p).Length < 1e-12);
    }

    [Fact]
    public void FromBasis_IsTheInverseOfBasis()
    {
        var rng = new Random(7);
        for (var i = 0; i < 200; i++)
        {
            var c = new KerrCamera(new Vec3(rng.NextDouble() * 10 - 5, rng.NextDouble() * 10 - 5, rng.NextDouble() * 10 - 5),
                rng.NextDouble() * 720 - 360, rng.NextDouble() * 160 - 80, rng.NextDouble() * 720 - 360, 1 + rng.NextDouble() * 100);
            var (f, _, up) = KerrMath.Basis(c);
            var back = KerrMath.FromBasis(c.Position, f, up, c.Fov);
            var (f2, _, up2) = KerrMath.Basis(back);
            Assert.True((f2 - f).Length < 1e-9 && (up2 - up).Length < 1e-9, $"pose {i} (yaw {c.Yaw}, pitch {c.Pitch}, roll {c.Roll}): F {V(f2)} against {V(f)}, up {V(up2)} against {V(up)}");
            Assert.Equal(c.Position, back.Position); Assert.Equal(c.Fov, back.Fov);
        }
    }

    static readonly KerrCamera Rider = new(new Vec3(-.6, .2, 0), 0, 0, 0, 60);

    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, WormholeLayer? Worm) Ride(bool wormhole)
    {
        var scene = new HeadlessScene { LightSpeed = 10 }; var anim = new SceneAnimation();
        var ball = new MeshLayer(MeshImporter.Import("primitive:sphere")) { Id = "ball", Name = "Ball", Motion = MeshMotion.Free };
        foreach (var (id, v) in new[] { ("tx", -5.0), ("vx", 2.0), ("scale", .1) }) ball.Params().First(p => p.Id == id).Set(v);
        scene.Layers.Add(ball); anim.SyncLayer(ball);
        WormholeLayer? w = null;
        if (wormhole) { w = WormholeLayer.Default(Vector3.Zero); scene.Layers.Add(w); anim.SyncLayer(w); }
        anim.AddCamera("rider", Rider, attach: "ball");
        return (scene, anim, new SceneSimulation(scene, anim), w);
    }

    [Fact]
    public void AttachedCamera_IsItsBodyPlusTheContractedOffset()
    {
        var (scene, anim, sim, _) = Ride(false);
        var g = 1 / Math.Sqrt(1 - .04);
        var f = sim.BodyAt("ball", 1);
        Assert.NotNull(f);
        Assert.True((f!.Value.X - new D3(-3, 0, 0)).Length < 1e-9, $"ball at {f.Value.X}");
        var cam = anim.CameraAt("rider", 1, scene.Camera);
        var want = f.Value.X + new D3(-.6 / g, .2, 0);
        Assert.True((V(cam.Position) - want).Length < 1e-9, $"camera at {V(cam.Position)}, want {want}");
        Assert.True((V(KerrMath.Basis(cam).F) - new D3(1, 0, 0)).Length < 1e-9);
    }

    [Fact]
    public void AttachedCamera_KeepsItsOffset_AfterBothHaveCrossed()
    {
        var (scene, anim, sim, w) = Ride(true);
        KeepsItsOffset(scene, anim, sim, w!);
    }

    [Fact]
    public async Task AttachedCamera_KeepsItsOffset_WhileASolveHoldingTheWormholeIsCurrent()
    {
        // a solve that holds the wormhole but, like the real ones, keeps no Carry: its samples jump from A to B
        var (scene, anim, sim, w) = Ride(true);
        sim.RunSolver = job => new CarrylessSolve(new Dynamics(job.Bodies, job.LightSpeed, job.Wormholes));
        var r = await sim.SolveAsync(SolveQuality.Draft, null, CancellationToken.None);
        Assert.True(r.Ok, r.Message);
        sim.Apply(6);
        Assert.True(sim.SolvedCurrent);
        KeepsItsOffset(scene, anim, sim, w!);
    }

    [Fact]
    public async Task AttachedCamera_StaysCarried_AfterTheThroatItCrossedHasNarrowed()
    {
        // The throat narrows from b = 1 to 0.2 over 4–5 s, after the ball and its rider (0.2 off the axis) have crossed
        // at about 2.3 and 2.6 s. Mid-throat is then 0.1 in radius, so the rider's crossing is found only on its path
        // against the throat as it was at that moment, not as it is now (as a frame at 6 s places it).
        var (scene, anim, sim, w) = Ride(true);
        var radius = anim[SceneAnimation.CurveId(w!, w!.Params().First(p => p.Id == "radius"))].Curve;
        foreach (var (k, v) in new[] { (0.0, 1.0), (4.0, 1.0), (5.0, .2), (8.0, .2) }) radius.SetKey(k, v, CurveInterpolation.Linear);
        anim.ActiveCamera = "rider";
        const double t = 6;
        using var r = new FrameRenderer();
        scene.Time = t; anim.Apply(t, scene);
        await r.CompileAsync(scene, false, false);
        Assert.Equal(.1, w.State(scene.LightSpeed).RhoIn, 9);
        var carried = D3.From(FrameRenderer.Carried(scene).X);
        var f = sim.BodyAt("ball", t)!.Value;
        Assert.NotNull(f.Carry);
        var want = f.Carry!.Value.Point(f.X) + f.Carry.Value.Vector(V(anim.CameraAt("rider", t, scene.Camera).Position) - f.X);
        Assert.True((carried - want).Length < .01, $"carried {carried}, want {want}: {(carried - want).Length}");
    }

    sealed class CarrylessSolve(Dynamics d) : ISolvedSpacetime
    {
        public int IndexOf(string id) => d.IndexOf(id);
        public BodySample At(int body, double t) => d.At(body, t) with { Carry = null, Turn = null };
        public List<string> Events { get; } = [];
        public bool Stalled => false;
        public double LightSpeed => d.LightSpeed;
        public string Summary => "carry-less stand-in";
        public IReadOnlyList<string> Notes => [];
        public bool Crashed => false;
        public double EndT => 0;
        public int Wormholes => 1;
        public (float[] Header, Half[] Data) LightData(double t, int maxSlices = 96, D3? camera = null, IReadOnlyList<string>? bodyIds = null) => throw new NotSupportedException();
    }

    [Fact]
    public void BodyFrame_RunsOnSmoothly_InsideTheSampleIntervalOfTheCrossing()
    {
        var (_, _, sim, _) = Ride(true);
        var x = sim.BodyAt("ball", 6)!.Value.Through!.Value;
        const double h = 1.0 / Dynamics.Rate;
        var k = Math.Floor(x.Time * Dynamics.Rate);           // the crossing is in [k, k + 1] h
        D3 X(double t) => sim.BodyAt("ball", t)!.Value.X; D3 Vel(double t) => sim.BodyAt("ball", t)!.Value.V;
        // In this chart the coordinate speed is |V|∞/(1 + b²/4ρ²): least at mid-throat, and the acceleration flips sign
        // there (V is continuous, dV/dt is not). The jump Δa is measured from the samples either side of the interval.
        // Hermite on samples with V as tangents is then within Δa·h/4 of the true slope and V; the bounds allow Δa·h.
        // A held sample (the bug) makes a step of up to |V|·h/2 in X: a slope error of 10|V| over δ = h/20, |V|/4 for
        // the ±h difference.
        var aBefore = (Vel(k * h) - Vel((k - 1) * h)) * (1 / h); var aAfter = (Vel((k + 2) * h) - Vel((k + 1) * h)) * (1 / h);
        var da = (aAfter - aBefore).Length;
        Assert.True(da > .1 && da < 20, $"Δa = {da}");
        const double d = h / 20;
        for (var t = (k - 1) * h; t < (k + 2) * h; t += d)
        {
            var slope = (X(t + d) - X(t)) * (1 / d); var vbar = (Vel(t) + Vel(t + d)) * .5;
            Assert.True((slope - vbar).Length < da * h, $"at {t}: slope {slope}, V {vbar} ({(slope - vbar).Length} against {da * h})");
            Assert.True((Vel(t + d) - Vel(t)).Length < 2 * (aBefore.Length + aAfter.Length) * d, $"V steps at {t}");
        }
        foreach (var t in new[] { x.Time - .3 * h, x.Time + .3 * h })
        {
            var fd = (X(t + h) - X(t - h)) * (1 / (2 * h));
            Assert.True((fd - Vel(t)).Length < da * h / 2, $"±h velocity at {t}: {fd} against {Vel(t)}");
        }
    }

    static void KeepsItsOffset(HeadlessScene scene, SceneAnimation anim, SceneSimulation sim, WormholeLayer w)
    {
        const double t = 6, c = 10;
        Vector3 Path(double s) => anim.CameraAt("rider", s, scene.Camera).Position.ToVector3();
        // as the renderer calls it for the active camera: it rides the ball
        CameraPlace Track(double at) => Gravity.Track([], Path, at, c, true, [w.State(c)], rides: scene.CameraRides);
        var pl = Track(t);
        var carried = D3.From(Vector3.Transform(Path(t), pl.Carry));
        var f = sim.BodyAt("ball", t)!.Value;
        Assert.NotNull(f.Carry); Assert.NotNull(f.Through);
        // the rider's line meets the mid-throat sphere 23.6° off the axis, the ball's on it: they cross at different points
        Assert.Equal(.4, .2 / w.State(c).RhoIn, 9);
        var g = 1 / Math.Sqrt(1 - D3.Dot(f.V, f.V) / (c * c));
        var b = f.V.Normalized; var o = new D3(-.6, .2, 0);
        var oc = o + b * ((1 / g - 1) * D3.Dot(o, b));
        var drawn = f.Carry!.Value.Point(f.X);
        var want = drawn + f.Carry.Value.Vector(oc);
        Assert.True((carried - want).Length < .01, $"carried {carried}, want {want}: {(carried - want).Length}");
        var fw = D3.From(Vector3.TransformNormal(KerrMath.Basis(anim.CameraAt("rider", t, scene.Camera)).F.ToVector3(), pl.Carry));
        var fwant = f.Carry.Value.Vector(new D3(1, 0, 0));
        var angle = Math.Acos(Math.Clamp(D3.Dot(fw.Normalized, fwant.Normalized), -1, 1));
        Assert.True(angle < .01, $"forward {fw}, want {fwant}: {angle} rad");
        const double dt = 1.0 / 240;
        var pl2 = Track(t + dt);
        var carried2 = D3.From(Vector3.Transform(Path(t + dt), pl2.Carry));
        var v = (carried2 - carried) * (1 / dt); var vwant = f.Carry.Value.Vector(f.V);
        Assert.True((v - vwant).Length < 1e-3 * f.V.Length, $"velocity {v}, want {vwant}: {(v - vwant).Length}");
    }
}
