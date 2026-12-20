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
    static double EngineKick(double c, double miss = Miss, double massScale = 1)
    {
        var v = Beta * FilmC; var m = massScale * FilmM * (FilmC / c) * (FilmC / c);
        var d = new Dynamics([Body("hole", new D3(-v * 60, miss, 0), new D3(v, 0, 0), m, m), Body("star", default, default, 1e-9, FilmR)], c);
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

    [Fact]
    public void AWidePass_KicksByGammaOnePlusBetaSquared_OverNewton()
    {
        // the impulse regime: a miss of 5 star radii (b = 8.3 a, b/v = 7.3 s ≪ the ±60 s window), and a hole a hundred
        // times lighter than the film's, so the star barely moves during the pass. The transverse kick of a mass passing
        // at β is γ(1 + β²) × the Newtonian 2GM/(bv); the softening and the window's edges cancel in the ratio (the
        // review of Task 5). A pin, not a regression test: at this weak field the unsoftened Kerr–Schild pull gives
        // 1.190× too
        const double b = 5 * FilmR, light = .01;
        var (n, e) = (EngineKick(100 * FilmC, b, light), EngineKick(FilmC, b, light));
        var want = (1 + Beta * Beta) / Math.Sqrt(1 - Beta * Beta);
        log.WriteLine($"wide pass: Newtonian limit {n:0.0000} km/s; at β = 0.3408 {e:0.0000} km/s ({e / n:0.0000}×, γ(1+β²) = {want:0.0000})");
        Assert.InRange(e / n / want, .99, 1.01);
    }

    // ── Final review I-3: a hole is a point mass by kind. A heavy hole whose mesh is wider than a lighter hole's
    // horizon (masses 1 and 0.5, the heavy one's radius 1.9: between the light one's r₊ = 1 and its own r₊ = 2) must
    // not feel the light one through the extended-body softening ──

    /// <summary>A binary of holes, masses 1 and 0.5, d apart with the centre of mass at the origin and P = 0; it falls
    /// from nearly rest. The heavy hole's mesh radius is the only thing that varies.</summary>
    static Dynamics Binary(double d, double heavyRadius) => new([
        Body("heavy", new D3(-d / 3, 0, 0), new D3(0, -.1, 0), 1, heavyRadius),
        Body("light", new D3(2 * d / 3, 0, 0), new D3(0, .2, 0), .5, .5)], C);

    /// <summary>(pull asymmetry |m₁a₁ + m₂a₂| / |m₁a₁| over the first step, momentum drift |m₁v₁ + m₂v₂| / |m₁v₁| at t,
    /// the heavy hole's position and velocity at t).</summary>
    static (double Pull, double Drift, D3 X, D3 V) Measure(Dynamics b, double t)
    {
        const double dt = .02;
        D3 A(int i) => (b.At(i, dt).V - b.At(i, 0).V) * (1 / dt);
        var (fh, fl) = (A(0) * 1, A(1) * .5);
        var (vh, vl) = (b.At(0, t).V, b.At(1, t).V);
        return ((fh + fl).Length / fh.Length, (vh * 1 + vl * .5).Length / (vh * 1).Length, b.At(0, t).X, vh);
    }

    [Theory]
    [InlineData(240, 30)]   // weak field (M/d = 0.004): Newton's third law, to the 1PN order the engine's fields carry
    [InlineData(12, 1.5)]   // strong field (M/d = 0.08), where the extended-body softening (a = 1.14) bit
    public void AnUnequalHoleBinary_ConservesMomentum_AndPullsSymmetrically(double d, double t)
    {
        var (wide, narrow) = (Binary(d, 1.9), Binary(d, .5));
        var (w, n) = (Measure(wide, t), Measure(narrow, t));
        log.WriteLine($"d = {d}: pull asymmetry {w.Pull:0.000e0} (narrow mesh {n.Pull:0.000e0}); momentum drift {w.Drift:0.000e0} (narrow {n.Drift:0.000e0}); path Δ {(w.X - n.X).Length:0.0e0}");
        Assert.DoesNotContain(wide.Events, e => e.Contains("event horizon") || e.Contains("singularity"));
        // a hole is a point mass whatever its mesh: the wide mesh moves, pulls and conserves exactly as the narrow one
        Assert.True((w.X - n.X).Length < 1e-9 && (w.V - n.V).Length < 1e-9, $"the mesh radius moved the heavy hole by {(w.X - n.X).Length:0.0e0}");
        Assert.Equal(n.Pull, w.Pull, 9);
        Assert.Equal(n.Drift, w.Drift, 9);
        // and the pair's own asymmetry is the post-Newtonian one, of order (m₁ − m₂)/d (each hole falls through the
        // other's Kerr–Schild field as a test body: measured 2.2 (m₁ − m₂)/d at both separations), not more
        var pn = 2.5 * (1 - .5) / d;
        Assert.True(w.Pull < pn, $"pull asymmetry {w.Pull:0.0e0} against {pn:0.0e0}");
        Assert.True(w.Drift < pn, $"momentum drift {w.Drift:0.0e0} against {pn:0.0e0}");
    }
}
