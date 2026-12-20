using System.Numerics;
using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

public class CameraTrackTests
{
    static readonly GravityBody[] NoBodies = [];
    static D3 Carried(CameraPlace pl, Vector3 p) => D3.From(Vector3.Transform(p, pl.Carry));
    static D3 CarriedDir(CameraPlace pl, Vector3 v) => D3.From(Vector3.TransformNormal(v, pl.Carry));

    [Fact]
    public void AMouthThatMovedAwaySince_WasStillCrossed()
    {
        // the path met mouth A at film time ≈ 4.3; by now (film time 8) mouth A has gone elsewhere. The camera went through.
        var w = WormholeMathTests.Worm(1, .5); var gone = w with { A = w.A with { C = new D3(0, 50, 0) } };
        Func<double, Vector3> path = t => new Vector3((float)(-5 + t), .1f, .05f);
        var pl = Gravity.Track(NoBodies, path, 8, 1, true, [gone], t => t < 6 ? [w] : [gone]);
        Assert.Contains("through wormhole 1", pl.Where);
        Assert.False(pl.Carry.IsIdentity);
    }

    [Fact]
    public void UnattachedCamera_IsCarriedByItsOwnPathsMap()
    {
        // no body to ride, or a body that went through another mouth: the path's own crossing map, as before
        var w = WormholeMathTests.Worm(1, 0); WormholeState[] ws = [w];
        Func<double, Vector3> path = t => new Vector3((float)(-5 + t), .2f, .1f);
        var own = Gravity.Track(NoBodies, path, 8, 1, true, ws);
        Assert.False(own.Carry.IsIdentity);
        var xc = new D3(-Math.Sqrt(.25 - .05), .2, .1);
        Assert.True((Carried(own, path(8)) - Rigid.Through(w, 0, xc).Point(D3.From(path(8)))).Length < 1e-4);
        var elsewhere = new Crossing(0, 0, 1, 4, w.Bm.C + new D3(.5, 0, 0), w);
        foreach (var rides in new Func<int, double, Crossing?>[] { (_, _) => null, (_, _) => elsewhere })
        {
            var pl = Gravity.Track(NoBodies, path, 8, 1, true, ws, rides: rides);
            Assert.Equal(own.Carry, pl.Carry); Assert.Equal(own.TimeShift, pl.TimeShift); Assert.Equal(own.Where, pl.Where);
        }
    }

    [Fact]
    public void FarFromEveryMouth_CostsLittleMoreThanNoWormhole()
    {
        var hole = new GravityBody("h", new Vector3(0, 30, 0), Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 1, 0, .1);
        WormholeState[] ws = [WormholeMathTests.Worm(1, .5)];
        Func<double, Vector3> path = t => new Vector3(-200, (float)(.01 * t), 0);
        double Time(IReadOnlyList<WormholeState>? w)
        {
            var best = double.MaxValue;
            for (var k = 0; k < 4; k++) { var sw = System.Diagnostics.Stopwatch.StartNew(); Gravity.Track([hole], path, 60, 10, true, w); best = Math.Min(best, sw.Elapsed.TotalMilliseconds); }
            return best;
        }
        var (with, without) = (Time(ws), Time(null));
        Assert.True(with < 2.5 * without + 1, $"{with:0.0} ms with a wormhole against {without:0.0} ms without");
        // and the clock it keeps is the same to the accuracy that matters
        Assert.Equal(Gravity.Track([hole], path, 60, 10, true, null).ProperTime, Gravity.Track([hole], path, 60, 10, true, ws).ProperTime, 4);
    }

    [Fact]
    public void StraightIntoA_LeavesBStraightOn()
    {
        var w = WormholeMathTests.Worm(1, .5) with { Offset = 2 }; WormholeState[] ws = [w];
        // a little off the axis, so the carry is a real rotation
        Func<double, Vector3> path = t => new Vector3((float)(-5 + t), .1f, .05f);
        var pl = Gravity.Track(NoBodies, path, 8, 1, true, ws);
        // where the straight line meets the inner sphere
        var y2 = .1 * .1 + .05 * .05; var xc = new D3(-Math.Sqrt(w.RhoIn * w.RhoIn - y2), .1f, .05f);
        var yc = Wormholes.CrossPoint(w, 0, xc); var dir = Wormholes.CrossVector(w, 0, xc, new D3(1, 0, 0));
        var want = yc + dir * (3 - xc.X);
        Assert.True((Carried(pl, path(8)) - want).Length < 1e-4, $"{Carried(pl, path(8))} vs {want}");
        Assert.True((CarriedDir(pl, new Vector3(1, 0, 0)) - dir).Length < 1e-5);
        // out of B, moving away from it
        Assert.True(D3.Dot(dir, yc - w.Bm.C) > 0);
        Assert.Equal(2, pl.TimeShift, 9);
        Assert.Contains("through wormhole 1", pl.Where);
        // nothing is mirrored
        var m = pl.Carry; var det = new Matrix4x4(m.M11, m.M12, m.M13, 0, m.M21, m.M22, m.M23, 0, m.M31, m.M32, m.M33, 0, 0, 0, 0, 1).GetDeterminant();
        Assert.Equal(1, det, 4);
    }

    [Fact]
    public void BackTheWayItCame_Returns()
    {
        var w = WormholeMathTests.Worm(1, .5) with { Offset = 2 }; WormholeState[] ws = [w];
        Func<double, Vector3> path = t => new Vector3((float)(-5 + (t < 8 ? t : 16 - t)), .1f, .05f);
        var pl = Gravity.Track(NoBodies, path, 16, 1, true, ws);
        Assert.True((Carried(pl, path(16)) - new D3(-5, .1f, .05f)).Length < 1e-4);
        Assert.Equal(0, pl.TimeShift, 9);
        Assert.DoesNotContain("through", pl.Where);
    }

    [Fact]
    public void FastPath_DoesNotSkipTheThroat()
    {
        // one step of the path is longer than the whole mouth
        var w = WormholeMathTests.Worm(1, .5); WormholeState[] ws = [w];
        Func<double, Vector3> path = t => new Vector3((float)(-50 + 1000 * t), 0, 0);
        var pl = Gravity.Track(NoBodies, path, .1, 1, true, ws);
        Assert.Contains("through wormhole 1", pl.Where);
        Assert.True(Carried(pl, path(.1)).X > 100);
    }

    [Fact]
    public void InsideABall_CountsNothing()
    {
        var w = WormholeMathTests.Worm(1, .5); WormholeState[] ws = [w];
        var at = new Vector3((float)(-(w.RhoIn + w.Rho0) / 2), 0, 0);
        var pl = Gravity.Track(NoBodies, _ => at, 5, 1, true, ws);
        Assert.Equal(Matrix4x4.Identity, pl.Carry);
        Assert.Equal(0, pl.TimeShift);
        Assert.Contains("in the throat", pl.Where);
        // a wormhole with no mass has no time dilation: its clock keeps film time
        Assert.Equal(5, pl.ProperTime, 6);
    }

    [Fact]
    public void NoWormholes_AsBefore()
    {
        var pl = Gravity.Track(NoBodies, t => new Vector3((float)t, 0, 0), 4, 2, true);
        Assert.Equal(Matrix4x4.Identity, pl.Carry);
        Assert.Equal(4 * Math.Sqrt(1 - .25), pl.ProperTime, 4);
    }
}
