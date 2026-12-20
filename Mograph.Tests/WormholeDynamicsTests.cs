using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

public class WormholeDynamicsTests
{
    const double C = 10;   // scene units per film second

    static DynamicBody Body(string id, D3 x, D3 v, double mass = 0, double radius = .1, bool free = true) => new()
    {
        Id = id, Name = id, Free = free, X0 = x, V0 = v, Path = free ? null : _ => x,
        At = _ => new BodyState(mass, 0, radius, new D3(0, 0, 1), new D3(1, 0, 0), default),
    };

    static DynamicMouth Mouth(D3 x, double mass = 0, bool free = false, D3 v = default, Func<double, D3>? path = null) => new()
    {
        Free = free, X0 = x, V0 = v, Path = free ? null : path ?? (_ => x),
        At = _ => new MouthFrame(new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, mass),
    };

    static DynamicWormhole Worm(DynamicMouth a, DynamicMouth b, double radius = 1, double length = 1, double offset = 0) =>
        new() { Id = "w", Name = "Wormhole", B = radius, L = length, Offset = offset, A = a, Bm = b };

    /// <summary>Speed as measured on the spot near a mouth of radius 1 (the chart there scales lengths by 1 + b²/4ρ²):
    /// what a body moving freely past a wormhole at rest keeps.</summary>
    static double Speed(D3 v, D3 x, D3 mouth) => v.Length * (1 + 1 / (4 * D3.Dot(x - mouth, x - mouth)));
    static readonly double Speed0 = Speed(new D3(2, 0, 0), new D3(-5, 0, 0), default);

    [Fact]
    public void DropThroughALoneWormhole_ComesOutOfBAtItsSpeed()
    {
        var d = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(2, 0, 0))], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)))]);
        var s = d.At(0, 6);
        Assert.True(s.X.X > 100.5, $"x = {s.X.X}");
        Assert.True(Math.Abs(s.X.Y) < 1e-6 && Math.Abs(s.X.Z) < 1e-6);
        Assert.Equal(Speed0, Speed(s.V, s.X, new D3(100, 0, 0)), 3);
        Assert.True(s.V.X > 0 && Math.Abs(s.V.Y) < 1e-6);
        Assert.Contains(d.Events, e => e.Contains("went through"));
    }

    [Fact]
    public void OffAxis_ComesOutTurnedAsLightWould()
    {
        // in on a line that misses the centre: out on the line the identification gives, at the same speed
        var d = new Dynamics([Body("ball", new D3(-5, .2, .1), new D3(2, 0, 0))], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)))]);
        var s = d.At(0, 8);
        Assert.True((s.X - new D3(100, 0, 0)).Length > 2, $"at {s.X}");
        Assert.Equal(Speed(new D3(2, 0, 0), new D3(-5, .2, .1), default), Speed(s.V, s.X, new D3(100, 0, 0)), 3);
        Assert.True(D3.Dot(s.V, s.X - new D3(100, 0, 0)) > 0);
    }

    [Fact]
    public void CarryInverse_ContinuesTheIncomingLine()
    {
        // mapped back by every crossing so far, the body runs on along the line it came in on
        var d = new Dynamics([Body("ball", new D3(-5, .2, .1), new D3(2, 0, 0))], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)), length: 0)]);
        d.At(0, 8);
        var x = Assert.Single(d.Crossings);
        Assert.Equal(0, x.Body); Assert.Equal(0, x.Wormhole); Assert.Equal(0, x.Side);
        Assert.Equal(x.Throat.RhoIn, (x.At - x.Throat.A.C).Length, 9);
        const double h = 1.0 / Dynamics.Rate;
        var (a, b) = (d.At(0, x.Time - h), d.At(0, x.Time + h));
        Assert.Null(a.Carry); Assert.NotNull(b.Carry);
        var back = b.Carry!.Value.Inverse();
        var jump = (back.Point(b.X) - a.X).Length;
        Assert.True(jump <= 2 * a.V.Length * h + 1e-6, $"Carry⁻¹(X) jumps {jump}");
        var vb = back.Vector(b.V);
        var angle = Math.Acos(Math.Clamp(D3.Dot(vb.Normalized, a.V.Normalized), -1, 1));
        Assert.True(angle < 1e-3, $"Carry⁻¹(V) turns {angle} rad");
    }

    [Fact]
    public void PassingBy_LeavesTheMouthMassesAlone()
    {
        var d = new Dynamics([Body("ball", new D3(-5, 3, 0), new D3(2, 0, 0), mass: .05)], C, [Worm(Mouth(default, .1), Mouth(new D3(100, 0, 0), .2))]);
        d.At(0, 6);
        Assert.Equal(.1, d.At(d.IndexOf("w/a"), 6).Mass, 12);
        Assert.Equal(.2, d.At(d.IndexOf("w/b"), 6).Mass, 12);
        Assert.DoesNotContain(d.Events, e => e.Contains("went through"));
    }

    [Fact]
    public void GoingThrough_MovesItsMassBetweenTheMouths()
    {
        // fast enough to climb out of mouth B's 0.2 (its own 0.05 there does not hold it back)
        var d = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(6, 0, 0), mass: .05)], C, [Worm(Mouth(default, .1), Mouth(new D3(100, 0, 0), .2))]);
        Assert.True(d.At(0, 6).X.X > 110, $"at {d.At(0, 6).X}");
        Assert.Equal(.15, d.At(d.IndexOf("w/a"), 6).Mass, 9);
        Assert.Equal(.15, d.At(d.IndexOf("w/b"), 6).Mass, 9);
        Assert.Equal(.1, d.At(d.IndexOf("w/a"), .3).Mass, 9);
    }

    [Fact]
    public void AFreeMouth_FallsAsATestBodyDoes()
    {
        var hole = Body("hole", default, default, mass: 1, radius: .5, free: false);
        var a = new Dynamics([hole, Body("probe", new D3(10, 0, 0), new D3(0, 2.5, 0))], C);
        var b = new Dynamics([hole], C, [Worm(Mouth(new D3(10, 0, 0), free: true, v: new D3(0, 2.5, 0)), Mouth(new D3(1000, 0, 0)), radius: .5, length: 0)]);
        var p = a.At(1, 4); var m = b.At(b.IndexOf("w/a"), 4);
        Assert.True((p.X - new D3(10, 0, 0)).Length > 3);            // it has moved
        Assert.True((p.X - m.X).Length < 2e-3, $"{p.X} vs {m.X}");
        Assert.True((p.V - m.V).Length < 2e-3);
    }

    [Fact]
    public void TooWideForTheThroat_StopsAtTheMouth()
    {
        var d = new Dynamics([Body("rock", new D3(-6, 0, 0), new D3(2, 0, 0), radius: 2)], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)))]);
        var s = d.At(0, 6);
        Assert.Equal(.5, s.X.Length, 3);                             // at the mouth's surface (ρ₀ = b/2)
        Assert.True(s.V.Length < 1e-9);
        Assert.Contains(d.Events, e => e.Contains("too wide"));
    }

    [Fact]
    public void AHoleWiderThanTheThroat_SwallowsAFreeMouth()
    {
        var hole = Body("hole", default, default, mass: 2, radius: .5, free: false);   // r₊ = 4 > b = 1
        var d = new Dynamics([hole], C, [Worm(Mouth(new D3(8, 0, 0), free: true), Mouth(new D3(1000, 0, 0)))]);
        var m = d.At(d.IndexOf("w/a"), 20);
        Assert.True(m.Swallowed);
        Assert.Contains(d.Events, e => e.Contains("event horizon"));
    }

    [Fact]
    public void AfterAMassHasGoneIn_TheMouthItEnteredPulls()
    {
        // a mass goes into mouth B and away on mouth A's side; a probe resting near B is then pulled toward B, as toward
        // the mass B now holds; with no mass gone in, a probe near a massless mouth is left alone
        var b = new D3(100, 0, 0);
        var d = new Dynamics([Body("mass", new D3(106, 0, 0), new D3(-2, 0, 0), mass: .01), Body("probe", new D3(100, 0, 6), default, radius: .05)], C,
            [Worm(Mouth(default), Mouth(b))]);
        Assert.True((d.At(0, 5).X - default(D3)).Length < 20, $"the mass is at {d.At(0, 5).X}");     // out of A, far from B
        Assert.Equal(.01, d.At(d.IndexOf("w/b"), 5).Mass, 9);
        D3 p = d.At(1, 5).X; var a = (d.At(1, 5.05).V - d.At(1, 4.95).V) * (1 / .1);
        var toB = b - p; var want = C * C * .01 / D3.Dot(toB, toB);
        Assert.InRange(D3.Dot(a, toB.Normalized) / want, .8, 1.25);
        var quiet = new Dynamics([Body("probe", new D3(100, 0, 6), default, radius: .05)], C, [Worm(Mouth(default), Mouth(b))]);
        Assert.True((quiet.At(0, 5).X - new D3(100, 0, 6)).Length < 1e-3);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1.0)]
    public void ASmallHole_GoesThroughAtItsSpeed(double length)
    {
        // a hole narrower than the throat passes as any body does: its own field must not act on it at the crossing
        DynamicWormhole W() => Worm(Mouth(default), Mouth(new D3(100, 0, 0)), length: length);
        var light = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(2, 0, 0))], C, [W()]);
        var hole = new Dynamics([Body("hole", new D3(-5, 0, 0), new D3(2, 0, 0), mass: .05, radius: .05)], C, [W()]);
        var t = 0.0; while (t < 8 && light.At(0, t).X.X < 50) t += .01;                // the massless one is just out of B
        // straight after it is out
        var (a, b) = (light.At(0, t + .01), hole.At(0, t + .01));
        Assert.Contains(hole.Events, e => e.Contains("went through"));
        Assert.InRange(b.X.X, 100, 102);
        Assert.InRange(b.V.Length / a.V.Length, .8, 1.4);         // before the fix: thousands
    }

    [Theory]
    [InlineData(.05, .05)]     // a hole (r₊ = 0.1 > its radius)
    [InlineData(.05, .2)]      // an ordinary massive body
    public void ACrossingBody_IgnoresItsOwnImage(double mass, double radius)
    {
        // the ±M a crossing leaves on the mouths is the body's own flux threading the throat: no force on the body itself
        // (Ruling CU). At 0.35c it leaves mouth B at 0.35c, as a massless ball does.
        DynamicWormhole W() => Worm(Mouth(default), Mouth(new D3(100, 0, 0)), length: 1);
        var v0 = new D3(.35 * C, 0, 0);
        var light = new Dynamics([Body("ball", new D3(-5, 0, 0), v0)], C, [W()]);
        var heavy = new Dynamics([Body("body", new D3(-5, 0, 0), v0, mass: mass, radius: radius)], C, [W()]);
        var (a, b) = (light.At(0, 8), heavy.At(0, 8));
        Assert.Contains(heavy.Events, e => e.Contains("went through"));
        Assert.Equal(-mass, heavy.At(heavy.IndexOf("w/b"), 8).Mass, 9);             // the image is there for the others
        Assert.True(b.X.X > 120, $"at {b.X}");
        var want = Speed(v0, new D3(-5, 0, 0), default);
        Assert.InRange(Speed(a.V, a.X, new D3(100, 0, 0)) / want, .99, 1.01);
        Assert.InRange(Speed(b.V, b.X, new D3(100, 0, 0)) / want, .99, 1.01);        // before the fix: pushed on by B's −M
    }

    [Fact]
    public void TheMouthItLeft_PushesOthers_UntilTheCollapseHasSettled()
    {
        // a mass goes in at A and out of B at 0.8c, away from a probe resting 3 units behind B: B's −M pushes the probe
        // away; the flux masses fade to 0 from the pinch (3 s) to flat (4 s), and then nothing pushes it. The mass's own
        // pull (and the coordinate effects of its 0.8c field) are taken out with a run without the wormhole, from the
        // same states half a second earlier.
        var b = new D3(100, 0, 0); const double m = .01;
        var w = new DynamicWormhole { Id = "w", Name = "Wormhole", B = 1, L = 1, Settle = (3, 4), A = Mouth(default), Bm = Mouth(b) };
        var d = new Dynamics([Body("mass", new D3(-6, 0, 0), new D3(8, 0, 0), mass: m), Body("probe", b - new D3(3, 0, 0), default, radius: .05)], C, [w]);
        Assert.True(d.At(0, 6).X.X > 120, $"the mass is at {d.At(0, 6).X}");
        Assert.Contains(d.Events, e => e.Contains("went through"));
        static D3 Acc(Dynamics s, double t) => (s.At(1, t + .05).V - s.At(1, t - .05).V) * (1 / .1);
        D3 MouthsPush(double t)
        {
            var (q, p) = (d.At(0, t - .5), d.At(1, t - .5));
            var free = new Dynamics([Body("mass", q.X, q.V, mass: m), Body("probe", p.X, p.V, radius: .05)], C);
            return Acc(d, t) - Acc(free, .5);
        }
        var wb = d.IndexOf("w/b");
        Assert.Equal(-m, d.At(wb, 2.5).Mass, 9);
        Assert.Equal(-m / 2, d.At(wb, 3.5).Mass, 9);
        Assert.Equal(0, d.At(wb, 5).Mass, 12);
        Assert.Equal(m, d.At(d.IndexOf("w/a"), 2.5).Mass, 9);
        Assert.Equal(0, d.At(d.IndexOf("w/a"), 5).Mass, 12);
        var x = d.At(1, 2.5).X; var want = C * C * m / D3.Dot(x - b, x - b);
        Assert.InRange(D3.Dot(MouthsPush(2.5), (x - b).Normalized) / want, .9, 1.1);
        x = d.At(1, 5.5).X; want = C * C * m / D3.Dot(x - b, x - b);
        Assert.InRange(MouthsPush(5.5).Length / want, 0, .02);
    }

    [Fact]
    public void AHoleInTheThroat_DoesNotStopTheMouthsClock()
    {
        var d = new Dynamics([Body("hole", new D3(-5, 0, 0), new D3(2, 0, 0), mass: .1, radius: .05)], C,
            [Worm(Mouth(default), Mouth(new D3(100, 0, 0)), length: 4)]);
        var a = d.IndexOf("w/a");
        var before = d.At(a, 1).ProperTime - d.At(a, .5).ProperTime;
        for (var t = 1.0; t < 5; t += .25)
            Assert.True(d.At(a, t + .25).ProperTime - d.At(a, t).ProperTime > .5 * before / 2, $"mouth A's clock stood still near film time {t}");
    }

    [Fact]
    public void AKeyedThroatRadius_IsTheOneBodiesMeet()
    {
        // the throat is keyed from 0.3 to 3 before the ball (radius 0.5) arrives: it fits, as the picture shows
        var w = new DynamicWormhole { Id = "w", Name = "Wormhole", B = .3, L = 1, BAt = t => t < 1 ? .3 : 3, A = Mouth(default), Bm = Mouth(new D3(100, 0, 0)) };
        var d = new Dynamics([Body("ball", new D3(-8, 0, 0), new D3(2, 0, 0), radius: .5)], C, [w]);
        Assert.True(d.At(0, 8).X.X > 50, $"the ball is at {d.At(0, 8).X}");
        Assert.DoesNotContain(d.Events, e => e.Contains("too wide"));
    }

    [Fact]
    public void AWormholeWhoseMouthsOverlap_IsNotThere()
    {
        // the renderer leaves such a wormhole out of the picture: nothing may go through it either
        var d = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(2, 0, 0), mass: .05)], C, [Worm(Mouth(default), Mouth(new D3(1, 0, 0)))]);
        Assert.InRange(d.At(0, 5).X.X, 4, 6);
        Assert.DoesNotContain(d.Events, e => e.Contains("went through"));
        Assert.Equal(0, d.At(d.IndexOf("w/a"), 5).Mass, 9);
    }

    [Fact]
    public void LaterSide_HoldsTheBodyUntilThen()
    {
        // mouth B's side is 3 s later: what goes into A at about 2.4 s is nowhere until 5.4 s, then leaves B
        var d = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(2, 0, 0))], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)), offset: 3)]);
        Assert.True(d.At(0, 4).Absent);
        var s = d.At(0, 8);
        Assert.False(s.Absent);
        Assert.InRange(s.X.X, 100.5, 100 + 2 * 3.2);
        Assert.Equal(Speed0, Speed(s.V, s.X, new D3(100, 0, 0)), 3);
    }

    [Fact]
    public void EarlierSide_ContinuesAtOnceAndSaysSo()
    {
        var d = new Dynamics([Body("ball", new D3(-5, 0, 0), new D3(2, 0, 0))], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0)), offset: -3)]);
        var s = d.At(0, 6);
        Assert.True(s.X.X > 100.5 && !s.Absent);
        Assert.Contains(d.Events, e => e.Contains("before it went in"));
    }

    [Fact]
    public void ATravellingMouth_FallsBehind()
    {
        // mouth B out at 0.6 c for 5 s and back: its clock shows 8 s when 10 have passed, so its side is 2 s earlier
        Func<double, D3> path = t => new D3(100 + .6 * C * (t < 5 ? t : 10 - Math.Min(t, 10)), 0, 0);
        var d = new Dynamics([], C, [Worm(Mouth(default), Mouth(new D3(100, 0, 0), path: path))]);
        Assert.Equal(10, d.At(d.IndexOf("w/a"), 10).ProperTime, 3);
        Assert.Equal(8, d.At(d.IndexOf("w/b"), 10).ProperTime, 2);
        Assert.Equal(2, d.OffsetAt(0, 10), 2);
    }

    [Fact]
    public void AMouthNearAMass_RunsSlow()
    {
        var hole = Body("hole", default, default, mass: 1, radius: .5, free: false);
        var d = new Dynamics([hole], C, [Worm(Mouth(new D3(20, 0, 0)), Mouth(new D3(2000, 0, 0)))]);
        Assert.Equal(10 * Math.Sqrt(1 - 2.0 / 20), d.At(d.IndexOf("w/a"), 10).ProperTime, 3);
        Assert.Equal(10 * (1 - Math.Sqrt(1 - 2.0 / 20)), -d.OffsetAt(0, 10) + 10 * (1 - Math.Sqrt(1 - 2.0 / 2000)), 3);
    }
}
