using System.Numerics;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

public class WormholeLayerTests
{
    static LayerParam P(Layer l, string id) => l.Params().First(p => p.Id == id);

    [Fact]
    public void Params_RoundTrip_AndClamp()
    {
        var w = new WormholeLayer();
        foreach (var p in w.Params().Where(p => p.Id != "opacity")) { p.Set((p.Min + p.Max) / 2 + .125 * (p.Max - p.Min)); Assert.Equal((p.Min + p.Max) / 2 + .125 * (p.Max - p.Min), p.Get(), 5); }
        P(w, "a.spin").Set(2); Assert.Equal(.95, w.A.Spin, 9);
        P(w, "b.spin").Set(-2); Assert.Equal(-.95, w.B.Spin, 9);
        P(w, "radius").Set(0); Assert.Equal(.1, w.Radius, 9);
        P(w, "length").Set(-3); Assert.Equal(0, w.Length, 9);
        string[] ids = ["radius", "length", "offset", "a.tx", "a.ty", "a.tz", "a.vx", "a.vy", "a.vz", "a.rx", "a.ry", "a.rz", "a.spin", "a.mass",
            "b.tx", "b.ty", "b.tz", "b.vx", "b.vy", "b.vz", "b.rx", "b.ry", "b.rz", "b.spin", "b.mass"];
        foreach (var id in ids) Assert.Contains(w.Params(), p => p.Id == id);
    }

    [Fact]
    public void Throat_AtFilmScale_IsNotClamped()
    {
        var w = new WormholeLayer();
        P(w, "radius").Set(58.96); P(w, "length").Set(176.9);
        var s = w.State(353.737);
        Assert.Equal(58.96, s.B, 9); Assert.Equal(176.9, s.L, 9);
        Assert.Equal(29.48, s.Rho0, 9);
        P(w, "radius").Set(0); Assert.Equal(.1, w.Radius, 9);
        P(w, "length").Set(-3); Assert.Equal(0, w.Length, 9);
    }

    [Fact]
    public void KeyedFilmScaleThroat_ReachesTheLayer()
    {
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var w = WormholeLayer.Default(Vector3.Zero);
        scene.Layers.Add(w); anim.SyncLayer(w);
        var radius = anim[SceneAnimation.CurveId(w, P(w, "radius"))].Curve;
        var length = anim[SceneAnimation.CurveId(w, P(w, "length"))].Curve;
        radius.SetKey(0, 58.96, CurveInterpolation.Linear); radius.SetKey(1, 58.96, CurveInterpolation.Linear);
        length.SetKey(0, 0, CurveInterpolation.Linear); length.SetKey(1, 176.9, CurveInterpolation.Linear);

        anim.Apply(1, scene);

        Assert.Equal(58.96, w.Radius, 9); Assert.Equal(176.9, w.Length, 9);
        Assert.Equal(29.48, w.State(353.737).Rho0, 9);
        // 25 units from mouth A: inside a 29.48 ball, outside the 10 a clamped throat would give
        Assert.Equal(0, Wormholes.BallAt([w.State(353.737)], new D3(25, 0, 0), 0));
    }

    [Fact]
    public void State_HasOrthonormalFrames_AndUsesTheSimulation()
    {
        var w = WormholeLayer.Default(new Vector3(1, 2, 3));
        P(w, "a.rx").Set(30); P(w, "a.rz").Set(-50); P(w, "a.mass").Set(.25); P(w, "a.vx").Set(5);
        var s = w.State(lightSpeed: 10);
        foreach (var m in new[] { s.A, s.Bm })
        {
            Assert.Equal(1, m.Ex.Length, 6); Assert.Equal(1, m.Ez.Length, 6);
            Assert.Equal(0, D3.Dot(m.Ex, m.Ey), 6); Assert.Equal(0, D3.Dot(m.Ex, m.Ez), 6);
            Assert.True((D3.Cross(m.Ex, m.Ey) - m.Ez).Length < 1e-6);
        }
        Assert.Equal(.5, s.A.V.X, 6);                              // 5 units/s at 10 units/s light speed
        Assert.Equal(.25, s.A.Mass, 9);
        // the default far mouth: 12 units along +x, turned half a turn about that line
        Assert.True((s.Bm.C - new D3(13, 2, 3)).Length < 1e-6);
        Assert.True((s.Bm.Ex - new D3(1, 0, 0)).Length < 1e-6 && (s.Bm.Ey - new D3(0, -1, 0)).Length < 1e-6 && (s.Bm.Ez - new D3(0, 0, -1)).Length < 1e-6);
        w.A.SimPosition = new Vector3(7, 7, 7); w.A.SimMass = 2; w.SimOffset = 3;
        var t = w.State(10);
        Assert.True((t.A.C - new D3(7, 7, 7)).Length < 1e-6); Assert.Equal(2, t.A.Mass, 9); Assert.Equal(3, t.Offset, 9);
    }

    [Fact]
    public void DefaultWormhole_LooksStraightThrough()
    {
        // a ray along the line of the mouths, entering A, leaves B travelling the same way, and one beside it stays beside it
        var w = WormholeLayer.Default(Vector3.Zero).State(10); WormholeState[] ws = [w];
        var x = new D3(-w.RhoIn, 0, 0); var d = Wormholes.CrossVector(w, 0, x, new D3(1, 0, 0));
        Assert.True((d - new D3(1, 0, 0)).Length < 1e-6);
        var up = Wormholes.CrossVector(w, 0, x, new D3(0, 0, 1));
        Assert.True((up - new D3(0, 0, 1)).Length < 1e-6);
        Assert.True((Wormholes.CrossPoint(w, 0, x) - new D3(12 + w.RhoIn, 0, 0)).Length < 1e-6);
    }
}
