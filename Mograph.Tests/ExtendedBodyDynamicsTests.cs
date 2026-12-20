using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

/// <summary>Ruling DB: a body wider than a hole's horizon is never point-captured, and it feels the hole through a
/// Plummer-softened potential, a = 0.6 of its radius.</summary>
public class ExtendedBodyDynamicsTests
{
    const double C = 10;

    static DynamicBody Body(string id, D3 x, D3 v, double mass, double radius, bool free = true) => new()
    {
        Id = id, Name = id, Free = free, X0 = x, V0 = v, Path = free ? null : _ => x,
        At = _ => new BodyState(mass, 0, radius, new D3(0, 0, 1), new D3(1, 0, 0), default),
    };

    [Fact]
    public void AStar_FeelsAHoleThroughAPlummerSoftening()
    {
        // a light hole (r₊ = 0.02) 3 units from the centre of a star of radius 10: a = 6, so the pull is
        // c²M d/(d² + a²)^{3/2}, a ninth of the point-mass pull
        var d = new Dynamics([Body("hole", default, default, .01, .005, free: false), Body("star", new D3(3, 0, 0), default, 1e-6, 10)], C);
        var acc = -d.At(1, .1).V.X / .1;
        var want = C * C * .01 * 3 / Math.Pow(9 + 36, 1.5);
        Assert.InRange(acc / want, .97, 1.03);
    }

    [Fact]
    public void AHoleThroughAStar_DoesNotCaptureIt_ButCapturesASmallBody()
    {
        // a hole of r₊ = 0.2 at 0.35c through a star of radius 5.2 (M/a as the film's, 0.032), 0.02 off its centre: the
        // star stays a star; a body of radius 0.1 on the same line is captured
        static Dynamics Run(double radius) => new([Body("hole", new D3(-60, 0, 0), new D3(3.5, 0, 0), .1, .05), Body("star", new D3(0, .02, 0), default, 1e-5, radius)], C);
        var star = Run(5.2);
        var s = star.At(1, 40);
        Assert.False(s.Swallowed);
        Assert.DoesNotContain(star.Events, e => e.Contains("event horizon") || e.Contains("singularity"));
        Assert.True((s.X - star.At(0, 40).X).Length > 50, $"the star rides with the hole: {s.X} vs {star.At(0, 40).X}");
        Assert.True(s.V.Length < .05 * C, $"the star is flung at {s.V.Length / C:0.000} c");
        var small = Run(.1);
        Assert.True(small.At(1, 40).Swallowed);
    }
}
