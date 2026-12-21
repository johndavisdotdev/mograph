using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

/// <summary>Ruling O1 (RHI-2166): film time before 0. The free bodies are the same dynamics run backwards from their
/// t = 0 state; keyed bodies hold their first keys; nothing at t ≥ 0 changes.</summary>
public class DynamicsPastTests(Xunit.Abstractions.ITestOutputHelper log)
{
    const double C = 10;

    static DynamicBody Body(string id, D3 x, D3 v, double mass, double radius, bool free = true) => new()
    {
        Id = id, Name = id, Free = free, X0 = x, V0 = v, Path = free ? null : _ => x,
        At = _ => new BodyState(mass, 0, radius, new D3(0, 0, 1), new D3(1, 0, 0), default),
    };

    [Fact]
    public void ALoneBody_CoastsBackwards()
    {
        var d = new Dynamics([Body("a", new D3(1, 2, 3), new D3(.5, -.25, .1), 0, .1)], C);
        foreach (var t in new[] { -1e-3, -.37, -12.5, -400.0 })
        {
            var s = d.At(0, t);
            var want = new D3(1, 2, 3) + new D3(.5, -.25, .1) * t;
            Assert.True((s.X - want).Length < 1e-9, $"at {t}: {s.X} against {want}");
            Assert.True((s.V - new D3(.5, -.25, .1)).Length < 1e-9);
            Assert.True(s.ProperTime < 0, "proper time before 0 is negative");
        }
    }

    /// <summary>A light body on a circular orbit about a heavy keyed one, run back far: it stays on its circle, and the
    /// past joins the present with position, velocity and acceleration continuous at 0.</summary>
    [Fact]
    public void ACircularOrbit_RunsBackOnItsCircle_AndJoinsZeroSmoothly()
    {
        // weak field: M = 1e-4, r = 100 (r/M = 1e6); v = sqrt(M/r)·c
        const double M = 1e-4, r = 100;
        var v = Math.Sqrt(M / r) * C;
        var d = new Dynamics([Body("sun", default, default, M, .01, free: false), Body("p", new D3(r, 0, 0), new D3(0, v, 0), 0, .1)], C);
        var period = 2 * Math.PI * r / v;
        log.WriteLine($"period {period:0.0} s");
        var worst = 0.0;
        for (var k = 1; k <= 40; k++)
        {
            var t = -period * k / 320;   // an eighth of a period back (one whole would be minutes)
            var x = d.At(1, t).X;
            worst = Math.Max(worst, Math.Abs(x.Length - r) / r);
            // backwards in time the orbit runs clockwise: the angle is v t / r
            var want = new D3(r * Math.Cos(v * t / r), r * Math.Sin(v * t / r), 0);
            Assert.True((x - want).Length < 2e-3 * r, $"at {t:0.0} s: {x} against {want}");
        }
        log.WriteLine($"largest relative radius error over an eighth of a period back: {worst:E2}");
        Assert.True(worst < 1e-5);
        // across 0: the velocity's change over ±h is the same either side (acceleration continuous)
        const double h = 1.0 / 30;
        var (vm, v0, vp) = (d.At(1, -h).V, d.At(1, 0).V, d.At(1, h).V);
        var (am, ap) = ((v0 - vm) * (1 / h), (vp - v0) * (1 / h));
        var g = C * C * M / (r * r);
        Assert.True((am - ap).Length < 1e-2 * g, $"acceleration jumps at 0: {am} against {ap} (g = {g})");
        Assert.True((d.At(1, -1e-9).X - d.At(1, 0).X).Length < 1e-9);
    }

    [Fact]
    public void ThePast_DoesNotChangeTheFuture()
    {
        static Dynamics Make() => new([Body("sun", default, new D3(0, .2, 0), 1e-3, .01), Body("p", new D3(20, 0, 0), new D3(0, 2, 0), 1e-6, .1)], C);
        var (plain, first) = (Make(), Make());
        _ = first.At(1, -50);
        for (var k = 0; k <= 200; k++)
        {
            var t = k * .05;
            Assert.Equal(plain.At(0, t), first.At(0, t));
            Assert.Equal(plain.At(1, t), first.At(1, t));
        }
    }

    [Fact]
    public void AKeyedBody_HoldsItsFirstKeyBeforeZero()
    {
        var keyed = new DynamicBody
        {
            Id = "k", Name = "k", Free = false, Path = t => new D3(Math.Max(t, 0) * 2, 0, 0),
            At = _ => new BodyState(0, 0, .1, new D3(0, 0, 1), new D3(1, 0, 0), default),
        };
        var d = new Dynamics([keyed], C);
        Assert.Equal(new D3(0, 0, 0), d.At(0, -3).X);
        Assert.Equal(new D3(0, 0, 0), d.At(0, -3).V);
        Assert.Null(d.LastCrossing(0, -3));
        Assert.Equal(d.At(0, -2.5).X, d.StartChartAt(0, -2.5).X);
    }
}
