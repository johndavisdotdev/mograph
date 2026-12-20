using Mograph.Controls.Preview;
using Xunit;

namespace Mograph.Tests;

/// <summary>Ruling DB: a body wider than a hole's horizon is never point-captured, and it feels the hole through a
/// Plummer-softened potential, a = 0.6 of its radius.</summary>
public class ExtendedBodyDynamicsTests(Xunit.Abstractions.ITestOutputHelper log)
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

    // ── Ruling DF: the film's star pass, in scene units (847.5 km): a hole of M = 3.39 at 0.3408c through a star of
    // radius 177, 0.36 off its centre; the kick is the star's Δv over ±60 s from the closest approach ──
    const double FilmC = 353.737, FilmM = 3.389984, FilmR = 176.991133, Miss = .36, Beta = .3408, UnitKm = 847.5;

    /// <summary>The engine's kick (km/s) with light speed c and the hole's GM and speed as the film's (M scaled by
    /// (FilmC/c)² keeps GM; the speed stays 0.3408 × FilmC units/s).</summary>
    static double EngineKick(double c)
    {
        var v = Beta * FilmC; var m = FilmM * (FilmC / c) * (FilmC / c);
        var d = new Dynamics([Body("hole", new D3(-v * 60, Miss, 0), new D3(v, 0, 0), m, m), Body("star", default, default, 1e-9, FilmR)], c);
        return (d.At(1, 120).V - d.At(1, 0).V).Length * UnitKm;
    }

    /// <summary>The Newtonian kick (km/s): the same pass with a Plummer potential (a = 0.6 R), the hole moving straight
    /// on, integrated by RK4 in fine steps.</summary>
    static double NewtonKick()
    {
        double gm = FilmM * FilmC * FilmC, a = Dynamics.ExtendedSoftening * FilmR, v = Beta * FilmC;
        D3 x = default, u = default;
        D3 Acc(double t, D3 p) { var r = p - new D3(v * (t - 60), Miss, 0); return r * (-gm / Math.Pow(D3.Dot(r, r) + a * a, 1.5)); }
        for (double t = 0, h = 1e-3; t < 120 - 1e-12; t += h)
        {
            var (k1x, k1u) = (u, Acc(t, x));
            var (k2x, k2u) = (u + k1u * (h / 2), Acc(t + h / 2, x + k1x * (h / 2)));
            var (k3x, k3u) = (u + k2u * (h / 2), Acc(t + h / 2, x + k2x * (h / 2)));
            var (k4x, k4u) = (u + k3u * h, Acc(t + h, x + k3x * h));
            x += (k1x + k2x * 2 + k3x * 2 + k4x) * (h / 6); u += (k1u + k2u * 2 + k3u * 2 + k4u) * (h / 6);
        }
        return u.Length * UnitKm;
    }

    [Fact]
    public void TheStarPass_InTheNewtonianLimit_GivesTheNewtonianKick()
    {
        // c a hundred times larger at the same GM and speed (β = 0.0034): the field's relativistic terms vanish
        var (n, e) = (NewtonKick(), EngineKick(100 * FilmC));
        log.WriteLine($"Newtonian {n:0.000} km/s; the engine at β = 0.0034 {e:0.000} km/s ({e / n:0.0000}×)");
        Assert.InRange(n, 110, 118);                                  // the controller's 114 km/s
        Assert.InRange(e / n, .98, 1.02);
    }

    [Fact]
    public void TheStarPass_AtTheFilmsSpeed_IsTheNewtonianKickTimesOrderOne()
    {
        // the linearised boosted field brings a factor near (1 + β²): between 1× and 3× the Newtonian kick
        var (n, e) = (NewtonKick(), EngineKick(FilmC));
        log.WriteLine($"Newtonian {n:0.000} km/s; the engine at β = 0.3408 {e:0.000} km/s ({e / n:0.0000}×)");
        Assert.InRange(e / n, 1, 3);
    }
}
