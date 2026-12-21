using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Project;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The Gargantua film v2 project (films/gargantua/gargantua-v2.json, made by make_v2.py): the hole's route from mouth B
/// past the planet and through the red dwarf, its timeline, and the orbit, surface and trip cameras, measured in the
/// engine's own simulation. No GPU: the frames are checked with a flat pinhole (<see cref="Frustum"/>).
/// </summary>
public class FilmV2ProjectTests(ITestOutputHelper log)
{
    const double M = 3.39, R = 4.0000004, UnitKm = 847.5, Aspect = 640.0 / 480;

    sealed record Film(HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, ProjectLoad Load, JsonNode Root);

    // the simulation runs to the film's end once (minutes), and every test reads it
    static readonly Lazy<Film> Shared = new(() =>
    {
        var root = JsonNode.Parse(File.ReadAllText(ProjectPath()))!;
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var load = ProjectFile.Read(root, scene, anim);
        return new Film(scene, anim, new SceneSimulation(scene, anim), load, root);
    });

    static string ProjectPath([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));

    static (HeadlessScene Scene, SceneAnimation Anim, SceneSimulation Sim, ProjectLoad Load, JsonNode Root) Open()
    {
        var f = Shared.Value;
        Assert.Empty(f.Load.Problems);
        return (f.Scene, f.Anim, f.Sim, f.Load, f.Root);
    }

    // ── what the tests read ──────────────────────────────────────────────────────────────────────────────────────
    static Film F => Shared.Value;
    static double End => F.Load.End!.Value;
    static double Timeline(string beat) => (double)F.Root["timeline"]![beat]!;
    static double C => F.Scene.LightSpeed;
    static D3 P(Vec3 v) => new(v.X, v.Y, v.Z);

    static BodyFrame Body(string id, double t) => F.Sim.BodyAt(id, t) ?? throw new InvalidOperationException($"{id} is not simulated");
    /// <summary>Where a body is drawn.</summary>
    static D3 X(string id, double t) { var f = Body(id, t); return f.Carry?.Point(f.X) ?? f.X; }
    static D3 V(string id, double t) { var f = Body(id, t); return f.Carry?.Vector(f.V) ?? f.V; }
    static KerrCamera Cam(string id, double t) => F.Anim.CameraAt(id, t, F.Scene.Camera);
    static D3 CamAt(string id, double t) => P(Cam(id, t).Position);

    static JsonNode Params(string layer) => F.Root["layers"]!.AsArray().First(l => (string?)l!["id"] == layer)!["params"]!;
    static D3 Mouth(char m) { var p = Params("wh"); return new((double)p[$"{m}.tx"]!, (double)p[$"{m}.ty"]!, (double)p[$"{m}.tz"]!); }
    static WormholeLayer Wormhole => F.Scene.Layers.Items.OfType<WormholeLayer>().Single();
    /// <summary>A mouth's ball: half the keyed throat radius.</summary>
    static double Rho0(double t) => (F.Anim.LayerValue(Wormhole, "radius", t) ?? Wormhole.Radius) / 2;
    static double Rho00 => (double)Params("wh")["radius"]! / 2;

    /// <summary>A position relative to the planet, in the planet's rest frame (the contraction along its motion undone).</summary>
    static D3 Rest(D3 p, double t)
    {
        var o = p - X("planetbody", t); var v = V("planetbody", t); var s = v.Length;
        if (s <= 0) return o;
        var bh = v * (1 / s); var b = Math.Min(s / C, 1 - 1e-12);
        return o + bh * ((1 / Math.Sqrt(1 - b * b) - 1) * D3.Dot(o, bh));
    }

    static readonly Lazy<double> ExitTime = new(() =>
    {
        var (a, b) = (Mouth('a'), Mouth('b'));
        var t0 = Timeline("enterA");
        for (var k = -480; k < 240 * 20; k++)
        {
            var t = t0 + k / 240.0;
            if (Body("bh", t).Through is not { } c || t < c.Time) continue;
            var x = X("bh", t);
            if ((x - b).Length > Rho0(t) && (x - b).Length < (x - a).Length) return t;
        }
        throw new InvalidOperationException("the hole never comes out of mouth B");
    });
    static double Exit() => ExitTime.Value;

    static double EnterA()
    {
        var a = Mouth('a'); var t0 = Timeline("enterA");
        for (var k = -480; k < 240 * 20; k++)
        {
            var t = t0 + k / 240.0; var f = Body("bh", t);
            var inside = (f.X - a).Length < Rho0(t);
            if (f.Through is { } c) return Math.Min(c.Time, inside ? t : double.MaxValue);
            if (inside) return t;
        }
        throw new InvalidOperationException("the hole never reaches mouth A");
    }

    static readonly Lazy<(double D, double T)> PassAt = new(() =>
    {
        var best = (D: double.MaxValue, T: 0.0);
        for (var t = Exit(); t <= End; t += 1 / 30.0)
        {
            var d = (X("bh", t) - X("planetbody", t)).Length;
            if (d < best.D) best = (d, t);
        }
        return best;
    });

    static double RStar => F.Scene.Layers.Items.OfType<StarLayer>().Single().RadiusKm / UnitKm;

    /// <summary>The hole's closest approach to the star's centre, extrapolated in a straight line from the first 30 Hz
    /// sample where they are within 10 star radii: the miss and its time.</summary>
    static readonly Lazy<(double Miss, double T)> StarAt = new(() =>
    {
        for (var k = 0; k / 30.0 <= End; k++)
        {
            var t = k / 30.0; var r = X("starbody", t) - X("bh", t);
            if (r.Length >= 10 * RStar) continue;
            var w = V("starbody", t) - V("bh", t); var tau = -D3.Dot(r, w) / D3.Dot(w, w);
            return ((r + w * tau).Length, t + tau);
        }
        throw new InvalidOperationException("the hole never comes within 10 star radii of the star");
    });

    // ── the route ────────────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void ExitLine_PassesThePlanetAt0p3To1Mkm()
    {
        Open();
        var (d, t) = PassAt.Value; var exit = Exit();
        log.WriteLine($"exit {exit:0.000} s; pass {t:0.000} s ({t - exit:0.00} s after exit) at {d:0.0} units = {d * UnitKm / 1e6:0.000} Mkm");
        Assert.InRange(d, 354, 1180);
        Assert.InRange(t - exit, 22, 32);
    }

    [Fact]
    public void ExitLine_GoesThroughTheStarsCore()
    {
        Open();
        var (miss, t) = StarAt.Value;
        log.WriteLine($"rStar {RStar:0.00} units; miss {miss:0.000} units ({miss / RStar:0.0000} star radii) at {t:0.000} s; timeline star {Timeline("star"):0.000}, pass {Timeline("pass"):0.000}");
        Assert.True(miss < 0.1 * RStar, $"the hole misses the star's centre by {miss:0.0} units");
        Assert.InRange(t, Timeline("star") - 1 / 15.0, Timeline("star") + 1 / 15.0);
        Assert.InRange(Timeline("star") - Timeline("pass"), 130, 170);
    }

    [Fact]
    public void MouthB_IsBeyondThePlanetFromTheStar()
    {
        Open();
        var (p, s) = (X("planetbody", 0), X("starbody", 0));
        var a = Math.Acos(Math.Clamp(D3.Dot((Mouth('b') - p).Normalized, (s - p).Normalized), -1, 1)) * 180 / Math.PI;
        log.WriteLine($"angle(B − planet, star − planet) = {a:0.00}°");
        Assert.True(a > 160, $"{a:0.0}°");
    }

    [Fact]
    public void Planet_TakesTheHolesKick()
    {
        Open();
        var pass = PassAt.Value.T;
        var kms = V("planetbody", pass + 10).Length * UnitKm;
        log.WriteLine($"planet {kms:0} km/s 10 s after the pass; the star's speed at the end {V("starbody", End).Length * UnitKm:0} km/s, just before the star {V("starbody", StarAt.Value.T - 1).Length * UnitKm:0} km/s");
        Assert.InRange(kms, 9350, 12650);
    }

    [Fact]
    public void Star_IsNotCaptured_AndItsKickMatchesTheSoftenedTwoBodyProblem()
    {
        // Rulings DB, DF: the star (177 units, about 26 horizons wide) is never point-captured; the hole pulls it through
        // its linearised harmonic-gauge field with a Plummer softening a = 0.6 R. Its centre-of-mass |Δv| between
        // star − 60 s and star + 60 s must match an independent Dormand–Prince integration of the same linearised
        // softened two-body problem to 1%.
        Open();
        var star = StarAt.Value.T; var (t0, t1) = (star - 60, star + 60);
        var after = X("starbody", t1) - X("bh", t1);
        log.WriteLine($"star − hole at star + 60 s: {after.Length:0.0} units; the star's speed then {V("starbody", t1).Length * UnitKm:0.0} km/s");
        Assert.True(after.Length > 10 * RStar, $"the star rides with the hole ({after.Length:0.0} units from it at star + 60 s)");
        var dvSim = V("starbody", t1) - V("starbody", t0);
        var mh = (double)Params("bh")["mass"]!; var ms = (double)Params("starbody")["mass"]!;
        var R = (double)Params("starbody")["scale"]! * 1.0000001;
        var dvRk = SoftenedTwoBody.Kick(X("starbody", t0), V("starbody", t0) * (1 / C), ms, R, X("bh", t0), V("bh", t0) * (1 / C), mh,
            Dynamics.ExtendedSoftening * R, C * (t1 - t0)) * C;
        var (a, b) = (dvSim.Length * UnitKm, dvRk.Length * UnitKm);
        log.WriteLine($"the star's kick: {a:0.000} km/s in the film's simulation, {b:0.000} km/s by RK45 (ratio {a / b:0.00000}; the vectors differ by {(dvSim - dvRk).Length * UnitKm:0.000} km/s)");
        Assert.InRange(a / b, .99, 1.01);
    }

    /// <summary>An independent integration of the star in the hole's field: its linearised static field in harmonic
    /// gauge (h′ = 2Φ diag(1, 1, 1, 1), Φ = M/√(r′² + a²)) built in the hole's rest frame and Lorentz-boosted to its
    /// velocity as a tensor, the geodesic equation with the
    /// Christoffels by central differences, and the hole pulled by the star as a uniform sphere. Dormand–Prince 5(4),
    /// adaptive. Geometric units: time T = c·t, velocities in c.</summary>
    static class SoftenedTwoBody
    {
        public static D3 Kick(D3 xs, D3 us, double ms, double R, D3 xh, D3 uh, double mh, double a, double span)
        {
            double[] y = [xs.X, xs.Y, xs.Z, us.X, us.Y, us.Z, xh.X, xh.Y, xh.Z, uh.X, uh.Y, uh.Z];
            double T = 0, h = 1e-2;
            double[][] A = [[], [1 / 5.0], [3 / 40.0, 9 / 40.0], [44 / 45.0, -56 / 15.0, 32 / 9.0],
                [19372 / 6561.0, -25360 / 2187.0, 64448 / 6561.0, -212 / 729.0], [9017 / 3168.0, -355 / 33.0, 46732 / 5247.0, 49 / 176.0, -5103 / 18656.0],
                [35 / 384.0, 0, 500 / 1113.0, 125 / 192.0, -2187 / 6784.0, 11 / 84.0]];
            double[] b5 = [35 / 384.0, 0, 500 / 1113.0, 125 / 192.0, -2187 / 6784.0, 11 / 84.0, 0];
            double[] b4 = [5179 / 57600.0, 0, 7571 / 16695.0, 393 / 640.0, -92097 / 339200.0, 187 / 2100.0, 1 / 40.0];
            while (T < span)
            {
                h = Math.Min(h, span - T);
                var k = new double[7][];
                for (var st = 0; st < 7; st++)
                {
                    var z = (double[])y.Clone();
                    for (var j = 0; j < st; j++) for (var n = 0; n < 12; n++) z[n] += h * A[st][j] * k[j][n];
                    k[st] = F(z, ms, R, mh, a);
                }
                double err = 0; var y5 = new double[12];
                for (var n = 0; n < 12; n++)
                {
                    double s5 = 0, s4 = 0; for (var j = 0; j < 7; j++) { s5 += b5[j] * k[j][n]; s4 += b4[j] * k[j][n]; }
                    y5[n] = y[n] + h * s5;
                    var scale = 1e-12 + 1e-11 * Math.Max(Math.Abs(y[n]), Math.Abs(y5[n])) + (n % 6 >= 3 ? 1e-14 : 0);
                    err = Math.Max(err, Math.Abs(h * (s5 - s4)) / scale);
                }
                if (err <= 1) { y = y5; T += h; }
                h *= Math.Clamp(.9 * Math.Pow(Math.Max(err, 1e-10), -.2), .2, 5);
            }
            return new D3(y[3], y[4], y[5]) - us;
        }

        static double[] F(double[] y, double ms, double R, double mh, double a)
        {
            D3 xs = new(y[0], y[1], y[2]), us = new(y[3], y[4], y[5]), xh = new(y[6], y[7], y[8]), uh = new(y[9], y[10], y[11]);
            var acS = Geodesic(xs, us, xh, uh, mh, a);
            var d = xh - xs; var r = d.Length;
            var acH = d * (-ms / (r >= R ? r * r * r : R * R * R));          // the star's pull on the hole: a uniform sphere
            return [us.X, us.Y, us.Z, acS.X, acS.Y, acS.Z, uh.X, uh.Y, uh.Z, acH.X, acH.Y, acH.Z];
        }

        /// <summary>g_μν = η + h_μν of a hole at xh moving at uh, at x: h_μν = J^α_μ J^β_ν h′_αβ.</summary>
        static double[,] Metric(D3 x, D3 xh, D3 uh, double m, double a)
        {
            // the boost from the lab to the hole's rest frame: t' = γ(t − u·x), x' = x + (γ−1)(n·x)n − γ u t
            var w2 = D3.Dot(uh, uh); var g = 1 / Math.Sqrt(1 - w2); var n = w2 > 0 ? uh * (1 / Math.Sqrt(w2)) : default;
            var d = x - xh; var dr = d + n * ((g - 1) * D3.Dot(n, d));    // rest-frame position (the rest-frame field is static)
            var phi = m / Math.Sqrt(D3.Dot(dr, dr) + a * a);
            var J = new double[4, 4];                                   // J[ν', μ] = ∂x'^ν/∂x^μ
            J[0, 0] = g; for (var i = 0; i < 3; i++) J[0, i + 1] = -g * uh[i];
            for (var i = 0; i < 3; i++)
            {
                J[i + 1, 0] = -g * uh[i];
                for (var j = 0; j < 3; j++) J[i + 1, j + 1] = (i == j ? 1 : 0) + (g - 1) * n[i] * n[j];
            }
            var G = new double[4, 4];
            for (var p = 0; p < 4; p++)
                for (var q = 0; q < 4; q++)
                {
                    double hpq = 0;
                    for (var al = 0; al < 4; al++) hpq += J[al, p] * J[al, q] * 2 * phi;   // h′ = 2Φ δ (diagonal)
                    G[p, q] = (p == q ? (p == 0 ? -1 : 1) : 0) + hpq;
                }
            return G;
        }

        static D3 Geodesic(D3 x, D3 u, D3 xh, D3 uh, double m, double a)
        {
            var dg = new double[4, 4, 4];
            var hstep = 1e-4 * Math.Max(1, Math.Min((x - xh).Length, a));
            for (var ax = 0; ax < 3; ax++)
            {
                var e = D3.Axis(ax) * hstep;
                var gp = Metric(x + e, xh, uh, m, a); var gm = Metric(x - e, xh, uh, m, a);
                for (var p = 0; p < 4; p++) for (var q = 0; q < 4; q++)
                {
                    var dk = (gp[p, q] - gm[p, q]) / (2 * hstep);
                    dg[ax + 1, p, q] = dk; dg[0, p, q] -= uh[ax] * dk;    // the field moves with the hole
                }
            }
            var G = Metric(x, xh, uh, m, a);
            double[] U = [1, u.X, u.Y, u.Z]; var B = new double[4];
            for (var nn = 0; nn < 4; nn++)
                for (var al = 0; al < 4; al++) for (var be = 0; be < 4; be++) B[nn] += (dg[al, nn, be] - .5 * dg[nn, al, be]) * U[al] * U[be];
            var Gi = Inverse(G); var Acc = new double[4];
            for (var mu = 0; mu < 4; mu++) for (var nn = 0; nn < 4; nn++) Acc[mu] += Gi[mu, nn] * B[nn];
            return new D3(-Acc[1] + Acc[0] * u.X, -Acc[2] + Acc[0] * u.Y, -Acc[3] + Acc[0] * u.Z);
        }

        static double[,] Inverse(double[,] m)
        {
            var a = new double[4, 8];
            for (var i = 0; i < 4; i++) { for (var j = 0; j < 4; j++) a[i, j] = m[i, j]; a[i, 4 + i] = 1; }
            for (var c = 0; c < 4; c++)
            {
                var p = c; for (var r = c + 1; r < 4; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[p, c])) p = r;
                for (var k = 0; k < 8; k++) (a[c, k], a[p, k]) = (a[p, k], a[c, k]);
                var d = a[c, c]; for (var k = 0; k < 8; k++) a[c, k] /= d;
                for (var r = 0; r < 4; r++) if (r != c) { var f = a[r, c]; for (var k = 0; k < 8; k++) a[r, k] -= f * a[c, k]; }
            }
            var o = new double[4, 4]; for (var i = 0; i < 4; i++) for (var j = 0; j < 4; j++) o[i, j] = a[i, 4 + j];
            return o;
        }
    }

    [Fact]
    public void Hole_LeavesMouthBAtItsOwnSpeed()
    {
        // the −M its crossing leaves on mouth B is its own flux: it does not push it (Ruling CU). Measured on the spot
        // (the chart's stretch 1 + b²/4ρ² taken out) half a second after the exit, before the collapse starts; the
        // collapse's shrinking throat then takes a little more (logged: the asymptote)
        Open();
        var (exit, b) = (Exit(), Mouth('b'));
        var t = exit + 0.5;
        Assert.True(t < Timeline("collapse"), $"exit + 0.5 s is after the collapse starts ({Timeline("collapse"):0.000} s)");
        var rho = (X("bh", t) - b).Length; var r0 = Rho0(t);
        var beta = V("bh", t).Length * (1 + r0 * r0 / (rho * rho)) / C;
        log.WriteLine($"the hole at exit + 0.5 s: {beta:0.00000} c on the spot ({rho:0.0} units from B); after the collapse {V("bh", Timeline("flat") + 5).Length / C:0.00000} c, at the pass {V("bh", PassAt.Value.T).Length / C:0.00000} c");
        Assert.InRange(beta, .35 * .99, .35 * 1.01);
    }

    [Fact]
    public void TheMouths_HoldTheHolesFlux_UntilTheCollapseIsFlat()
    {
        // A +M and B −M once the hole is through, for every other body (the planet feels B's −M); none once flat
        var (_, _, sim, _, _) = Open();
        var (pinch, flat) = (Timeline("pinch"), Timeline("flat"));
        Assert.Equal(pinch + SceneSimulation.SettleSeconds, flat, 6);
        sim.Apply(pinch - 0.5);
        log.WriteLine($"at pinch − 0.5 s: mouth A {Wormhole.A.SimMass} M, mouth B {Wormhole.B.SimMass} M");
        var m = F.Scene.Layers.Items.OfType<MeshLayer>().Single(l => l.Id == "bh").Mass;
        Assert.Equal(m, Wormhole.A.SimMass ?? 0, 6);
        Assert.Equal(-m, Wormhole.B.SimMass ?? 0, 6);
        sim.Apply(flat + 0.1);
        Assert.Equal(Wormhole.A.Mass, Wormhole.A.SimMass ?? Wormhole.A.Mass, 12);
        Assert.Equal(Wormhole.B.Mass, Wormhole.B.SimMass ?? Wormhole.B.Mass, 12);
    }

    // ── the trip ─────────────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Trip_RestsInFrontOfMouthB_ForThreeSecondsBeforeTheHoleEnters()
    {
        Open();
        var enter = EnterA(); var b = Mouth('b'); var worst = 0.0;
        for (var t = enter - 3; t <= enter; t += 1 / 30.0)
            worst = Math.Max(worst, (CamAt("trip", t + 1 / 240.0) - CamAt("trip", t - 1 / 240.0)).Length / (2 / 240.0));
        log.WriteLine($"enterA {enter:0.000} s (timeline {Timeline("enterA"):0.000}); the trip's fastest in the last 3 s before it: {worst:0.000000} units/s");
        Assert.True(worst < 0.001 * 353.737, $"{worst} units/s");
        var near = double.MaxValue;
        for (var t = Timeline("arrive"); t <= End; t += 1 / 30.0) near = Math.Min(near, (CamAt("trip", t) - b).Length);
        log.WriteLine($"the trip's nearest to mouth B after arriving: {near:0.0} units");
        Assert.True(near > 2 * Rho00, $"{near}");
    }

    [Fact]
    public void Trip_TheHolePassesItAt15To25M()
    {
        Open();
        var best = (D: double.MaxValue, T: 0.0);
        // finely while the hole is near mouth B and the camera, then at 30 Hz to the end
        for (var t = Exit(); t <= End; t += t < Exit() + 10 ? 1 / 240.0 : 1 / 30.0)
        {
            var d = (X("bh", t) - CamAt("trip", t)).Length;
            if (d < best.D) best = (d, t);
        }
        log.WriteLine($"the hole passes the trip camera at {best.D:0.00} units = {best.D / M:0.00} M, at {best.T:0.000} s");
        Assert.InRange(best.D, 15 * M, 25 * M);
    }

    [Fact]
    public void End_IsSixtySecondsAfterTheStar()
    {
        var (_, _, _, load, _) = Open();
        var star = StarAt.Value.T;
        log.WriteLine($"end {load.End:0.000} s; star {star:0.000} s");
        Assert.InRange(load.End!.Value, star + 60 - 1 / 15.0, star + 60 + 1 / 15.0);
    }

    static HalogenWorld World => HalogenPack.WorldOf(F.Scene.Layers.Items.OfType<PlanetLayer>().Single());

    [Fact]
    public void Trip_SplitsAfterTheStarRevealAndTheLake()
    {
        Open();
        var (reveal, split) = (Timeline("reveal"), Timeline("split"));
        // the star's centre in the surface frame and above the horizon (the terrain under the camera lifts it)
        bool Seen(double t)
        {
            var c = Cam("surface", t); var o = P(c.Position); var s = X("starbody", t);
            var (x, y, front) = Frustum.Project(c, s, Aspect);
            if (!front || Math.Abs(x) > 1 || Math.Abs(y) > 1) return false;
            var rest = Rest(o, t); var up = rest.Normalized;
            var rLocal = (3390 + HalogenTerrain.HeightKm(World, up, 1e-5)) / UnitKm;
            return Math.Asin(Math.Clamp(D3.Dot((s - o).Normalized, up), -1, 1)) > -Math.Acos(Math.Min(1, rLocal / rest.Length));
        }
        log.WriteLine($"star reveal {reveal:0.000} s (timeline), split {split:0.000} s");
        Assert.InRange(reveal, 10, split);                          // after the edit cuts in at 10 s, before the split
        Assert.False(Seen(reveal - 1 / 30.0), $"the star is already in the surface frame at {reveal - 1 / 30.0:0.000} s");
        for (var t = reveal; t <= split; t += 1 / 30.0) Assert.True(Seen(t), $"the star is out of the surface frame at {t:0.000} s");

        var map = HalogenLakes.Of(World);
        double? lake = null; var anyLake = false;
        for (var t = 0.0; t <= split; t += 1 / 60.0)
        {
            var q = Rest(CamAt("surface", t), t).Normalized;
            var lon = Math.Atan2(q.Y, q.X); if (lon < 0) lon += 2 * Math.PI;
            var lat = Math.Asin(Math.Clamp(q.Z, -1, 1));
            int i = Math.Min(map.Width - 1, (int)(lon / (2 * Math.PI) * map.Width)), j = Math.Clamp((int)((lat + Math.PI / 2) / Math.PI * map.Height), 0, map.Height - 1);
            var level = map.Level[j * map.Width + i];
            if (float.IsNaN(level) || level == HalogenLakes.NoLake || level < HalogenTerrain.HeightKm(World, q, 1e-5)) continue;
            anyLake = true;
            if (t >= split - 6) { lake = t; break; }
        }
        Assert.True(anyLake, "no lake under the low pass: planet-plan Task 8 owns the route");
        log.WriteLine($"a lake under the track at {lake:0.000} s");
        Assert.NotNull(lake);
    }

    [Fact]
    public void Trip_GoesRoundThePlanet_AndSeesB()
    {
        Open();
        var split = Timeline("split"); var arrive = Timeline("arrive"); var b = Mouth('b');
        // the climb never sinks below the split's altitude until it is 60 km up; after that it never comes back below
        // 50 km, and once 1 unit up it stays 1 unit up (the flight goes round the planet, not through its sky)
        double Alt(double t) => ((CamAt("trip", t) - X("planetbody", t)).Length - R) * UnitKm;
        var start = Alt(split); var (lowest, at) = (double.MaxValue, 0.0); var (sixty, unit) = (false, false);
        for (var t = split; t <= End; t += 1 / 60.0)
        {
            var h = Alt(t);
            if (h >= 60) sixty = true;
            if (h >= UnitKm) unit = true;
            if (t > split + 1 && h < lowest) (lowest, at) = (h, t);
            var floor = unit ? UnitKm : sixty ? 50 : start - 1e-3;
            Assert.True(h >= floor, $"the trip is {h:0.000} km up at {t:0.000} s, under its floor of {floor:0.000} km");
        }
        log.WriteLine($"the trip leaves {start:0.00} km up at the split; lowest after split + 1 s: {lowest:0.0} km at {at:0.000} s");
        for (var t = split + 3; t <= arrive; t += 1 / 30.0)
        {
            var (x, y, front) = Frustum.Project(Cam("trip", t), b, Aspect);
            Assert.True(front && Math.Abs(x) <= 1 && Math.Abs(y) <= 1, $"mouth B is out of the trip's frame at {t:0.000} s ({x:0.00}, {y:0.00})");
        }
    }

    // ── the orbit camera (RHI-2166, Rulings O3–O7): a time-lapse from above the orbital plane, then a push-in ───────
    static JsonNode OrbitScale => F.Root["cameras"]!["orbit"]!["timescale"]![0]!;
    /// <summary>The orbit take's film time at take time u, through the camera's own time map (Ruling O8).</summary>
    static double OrbitFilm(double u) => F.Anim.TimeMapOf("orbit").FilmAt(u);

    static int OrbitHits(double t, int w, int h, double r, int fromColumn = 0)
    {
        var c = Cam("orbit", t); var o = P(c.Position); var p = X("planetbody", t); var n = 0;
        for (var j = 0; j < h; j++) for (var i = fromColumn; i < w; i++) if (Frustum.HitsSphere(o, Frustum.Ray(c, i, j, w, h), p, r)) n++;
        return n;
    }

    [Fact]
    public void Orbit_OpensOnEmptyStarfield_AboveTheOrbitalPlane()
    {
        Open();
        var start = Timeline("orbitStart");
        Assert.Equal(start, OrbitFilm(0), 6);
        Assert.Equal(start, (double)OrbitScale["from"]!, 6);
        Assert.Equal(0, OrbitHits(start, 640, 480, R + 25 / UnitKm));
        // looking down the orbital plane's normal: the planet's and the star's relative motion lies across the look
        var c = Cam("orbit", start); var (f, _, _) = KerrMath.Basis(c);
        var rel = V("planetbody", start) - V("starbody", start);
        var across = Math.Abs(D3.Dot(rel.Normalized, P(f)));
        log.WriteLine($"orbit take starts at film {start:0.00} s, x{(double)OrbitScale["speed"]!:0.00}; |look·v_rel| = {across:0.000}; fov {c.Fov:0.0}°");
        Assert.True(across < 0.05, "the camera does not look down on the orbital plane");
        Assert.True(P(f).Z < 0, "the camera is not on the world-up side of the plane, looking down");
    }

    [Fact]
    public void Orbit_ThePlanetEntersFromTheRightAtTwo_AndIsCentredAtSeven()
    {
        Open();
        Assert.Equal(0, OrbitHits(OrbitFilm(1.9), 640, 480, R));
        var at = OrbitFilm(2.1);
        var all = OrbitHits(at, 640, 480, R); var right = OrbitHits(at, 640, 480, R, fromColumn: 576);
        log.WriteLine($"take 2.1 s (film {at:0.00} s): {all} planet pixels, {right} of them in the right tenth");
        Assert.True(all > 0 && right == all, "the planet does not enter at the right edge at about 2 s");
        var t7 = OrbitFilm(7);
        Assert.Equal(Timeline("orbitCentre"), t7, 3);
        var (x, y, front) = Frustum.Project(Cam("orbit", t7), X("planetbody", t7), Aspect);
        log.WriteLine($"take 7 s (film {t7:0.00} s): the planet's centre at ({x:0.0000}, {y:0.0000})");
        Assert.True(front && Math.Abs(x) < 0.05 && Math.Abs(y) < 0.05, $"the planet is not centred at take 7 s: ({x:0.000}, {y:0.000})");
        // its diameter about a sixth of the frame's width
        var dist = (X("planetbody", t7) - CamAt("orbit", t7)).Length;
        var frac = Math.Tan(Math.Asin(R / dist)) / (Math.Tan(Cam("orbit", t7).Fov * Math.PI / 360) * Aspect);
        Assert.InRange(frac, 0.15, 0.19);
    }

    [Fact]
    public void Orbit_PushesInToALowPass_WithoutClipping_AndFollowsThePlanetToTheEnd()
    {
        Open();
        var low = Timeline("orbitLow");
        Assert.Equal(17.0, low, 9);
        double Alt(double t) => Rest(CamAt("orbit", t), t).Length * UnitKm - 3390;
        log.WriteLine($"orbit altitude at take 7, 10, 13, 15 s: {Alt(OrbitFilm(7)):0} {Alt(OrbitFilm(10)):0} {Alt(OrbitFilm(13)):0} {Alt(OrbitFilm(15)):0} km; at film 17 s {Alt(low):0.00} km");
        Assert.InRange(Alt(low), 59, 61);
        // from the centred planet to the end: the frame's centre is on the planet (the camera tracks it), and the camera
        // clears the terrain by a kilometre (60 Hz while below 200 km)
        var (lowest, when) = (double.MaxValue, 0.0);
        var times = new List<double>();
        for (var u = 7.0; u <= 15; u += 0.05) times.Add(OrbitFilm(u));
        for (var t = OrbitFilm(15); t <= End; t += Alt(t) < 200 ? 1 / 60.0 : 1) times.Add(t);
        foreach (var t in times)
        {
            var c = Cam("orbit", t); var o = P(c.Position); var (f, _, _) = KerrMath.Basis(c);
            Assert.True(Frustum.HitsSphere(o, P(f), X("planetbody", t), R), $"the orbit frame's centre is off the planet at film {t:0.00} s");
            var rest = Rest(o, t); var clear = rest.Length * UnitKm - 3390 - HalogenTerrain.HeightKm(World, rest.Normalized, 1e-5);
            if (clear < lowest) (lowest, when) = (clear, t);
        }
        log.WriteLine($"orbit: lowest terrain clearance {lowest:0.00} km at film {when:0.00} s");
        Assert.True(lowest >= 1, $"the orbit camera is {lowest:0.00} km over the ground at {when:0.00} s");
        // after the push-in it moves slowly round the planet, at its height
        for (var t = low; t <= End; t += 10)
        {
            var v = (Rest(CamAt("orbit", t + .5), t + .5) - Rest(CamAt("orbit", t - .5), t - .5)).Length * UnitKm;
            Assert.True(v is >= 1.0 and <= 2.0, $"the low pass moves at {v:0.000} km/s at film {t:0.00} s");
            Assert.True(Alt(t) is >= 59 and <= 61, $"the low pass is {Alt(t):0.000} km up at film {t:0.00} s");
        }
    }

    [Fact]
    public void Orbit_TimeMap_IsTheIdentityFromSeventeen()
    {
        var (scene, anim, _, _, _) = Open();
        var m = anim.TimeMapOf("orbit");
        Assert.Equal(Timeline("orbitStart"), m.FilmAt(0), 6);
        Assert.Equal(Timeline("orbitCentre"), m.FilmAt(7), 3);
        Assert.Equal(Timeline("orbitEnter"), m.FilmAt(2), 3);
        foreach (var u in new[] { 17.0, 17.5, 25, 121.6, End }) Assert.Equal(u, m.FilmAt(u), 6);
        log.WriteLine($"orbit: x{m.SpeedAt(m.FilmAt(1)):0.00} at take 1 s, x{m.SpeedAt(m.FilmAt(16)):0.00} at 16 s, x{m.SpeedAt(m.FilmAt(16.9)):0.000} at 16.9 s");
        // so its take is as long as every other camera's, frame for frame on the film clock from 17 s
        Assert.Equal(TakeFrames.Count(anim.TimeMapOf("surface"), End, 15), TakeFrames.Count(m, End, 15));
        Assert.Equal(17.0, TakeFrames.FilmTime(m, 17 * 15, 15), 6);
        Assert.Equal(-1, Takes.SharedThrough(anim, scene, "surface", "orbit", 15, 30));
        // from 17 s the orbit camera keys on the film clock like every other camera
        var keys = F.Root["animation"]!["curves"]!.AsArray().First(c => (string?)c!["id"] == "cam.orbit.x")!["keys"]!.AsArray()
            .Select(k => (double)k!["t"]!).Where(t => t > 17).ToList();
        Assert.True(keys.Count > 0 && keys[^1] >= End - 1e-6);
    }

    /// <summary>Ruling O9: the orbit work leaves the surface, trip, hole and wide cameras and the film's beats as film-v2
    /// had them (9339583). The swarm camera is left out: its own branch re-blocks it.</summary>
    [Fact]
    public void OtherCameras_AndTheBeats_AreUnchanged()
    {
        Open();
        var curves = F.Root["animation"]!["curves"]!.AsArray()
            .Where(c => (string?)c!["id"] is { } id && new[] { "surface", "trip", "hole", "wide" }.Any(k => id.StartsWith($"cam.{k}.") || id == $"exposure.{k}"));
        var sb = new System.Text.StringBuilder();
        foreach (var c in curves) sb.Append(c!.ToJsonString()).Append('\n');
        foreach (var k in new[] { "surface", "trip", "hole", "wide" }) sb.Append(F.Root["cameras"]![k]!.ToJsonString()).Append('\n');
        foreach (var k in new[] { "reveal", "split", "arrive", "enterA", "exit", "collapse", "pinch", "flat", "pass", "star", "end" }) sb.Append(k).Append((double)F.Root["timeline"]![k]!).Append(';');
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
        Assert.True(hash == "F007B0B80D9A7A0E9BDC37352E5F3D4A754BF4BB646CDF7212213E4588BB41F0", $"the other cameras or the beats changed: {hash}");
    }

    // ── the surface camera ───────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void SurfaceAndTrip_AreOneTakeUntilTheSplit()
    {
        var (scene, anim, _, _, _) = Open();
        var split = Timeline("split");
        var shared = Takes.SharedThrough(anim, scene, "surface", "trip", 15, (int)Math.Ceiling(End * 15 - 1e-9));
        log.WriteLine($"surface and trip share frames 0–{shared} at 15 fps (split {split:0.000} s = frame {split * 15:0.00})");
        Assert.InRange(shared, split * 15 - 1, split * 15 + 1);
        Assert.True((CamAt("surface", split + 1) - CamAt("trip", split + 1)).Length > 1);
    }

    [Fact]
    public void Surface_ClearsTheGroundByAKilometre()
    {
        Open();
        var split = Timeline("split");
        var (low, at, who) = (double.MaxValue, 0.0, "");
        void Check(string id, double t)
        {
            var rest = Rest(CamAt(id, t), t); var alt = rest.Length * UnitKm - 3390;
            if (alt >= 60) return;
            var clear = alt - HalogenTerrain.HeightKm(World, rest.Normalized, 1e-5);
            if (clear < low) (low, at, who) = (clear, t, id);
        }
        for (var k = 0; k / 60.0 <= End; k++) Check("surface", k / 60.0);
        for (var k = 0; k / 60.0 <= split; k++) Check("trip", k / 60.0);
        log.WriteLine($"lowest clearance {low:0.000} km, {who} at {at:0.000} s");
        Assert.True(low >= 1, $"{who} is {low:0.000} km above the ground at {at:0.000} s");
    }

    [Fact]
    public void Surface_StaysAtItsAltitudeAboveTheMovingPlanet()
    {
        Open();
        var from = Timeline("split") + 20; var star = Timeline("star");
        var moved = (X("planetbody", End) - X("planetbody", from)).Length;
        log.WriteLine($"the planet moves {moved:0.0} units from {from:0.0} s to the end");
        Assert.True(moved > 300, $"{moved}");
        var (lo, hi) = (double.MaxValue, double.MinValue);
        for (var t = from; t <= End; t += 1)
        {
            var c = Cam("surface", t); var o = P(c.Position);
            var rest = Rest(o, t); var alt = rest.Length * UnitKm - 3390;
            (lo, hi) = (Math.Min(lo, alt), Math.Max(hi, alt));
            Assert.InRange(alt, 18.9, 19.1);
            var rel = ((CamAt("surface", t + 1 / 240.0) - X("planetbody", t + 1 / 240.0)) - (CamAt("surface", t - 1 / 240.0) - X("planetbody", t - 1 / 240.0))).Length / (2 / 240.0);
            Assert.True(rel < 0.01, $"the surface camera moves {rel} units/s against the planet at {t} s");
            // the horizon straight ahead, and the star until the hole takes it
            var (f, _, _) = KerrMath.Basis(c); var up = rest.Normalized;
            var ahead = (P(f) - up * D3.Dot(P(f), up)).Normalized; var dip = Math.Acos(Math.Min(1, R / rest.Length));
            var hz = Frustum.Project(c, o + ahead * Math.Cos(dip) - up * Math.Sin(dip), Aspect);
            Assert.True(hz.Front && Math.Abs(hz.X) <= 1 && Math.Abs(hz.Y) <= 1, $"the horizon is out of the surface frame at {t} s");
            if (t >= star) continue;
            var st = Frustum.Project(c, X("starbody", t), Aspect);
            Assert.True(st.Front && Math.Abs(st.X) <= 1 && Math.Abs(st.Y) <= 1, $"the star is out of the surface frame at {t} s ({st.X:0.00}, {st.Y:0.00})");
        }
        log.WriteLine($"hover altitude {lo:0.000}–{hi:0.000} km");
    }

    // ── the hole, wide and swarm cameras ─────────────────────────────────────────────────────────────────────────
    /// <summary>The rest-frame offset whose contraction along v is w (as CameraOn contracts an attached camera's offset).</summary>
    static D3 Uncontract(D3 w, D3 v)
    {
        var s = v.Length; if (s <= 0) return w;
        var bh = v * (1 / s); var b = Math.Min(s / C, 1 - 1e-12);
        return w + bh * ((1 / Math.Sqrt(1 - b * b) - 1) * D3.Dot(w, bh));
    }

    static double Deg(D3 a, D3 b) => Math.Acos(Math.Clamp(D3.Dot(a.Normalized, b.Normalized), -1, 1)) * 180 / Math.PI;

    /// <summary>Place the active camera at film time t as a frame does (the curves applied, the layers compiled, the camera
    /// tracked from 0 to t), CPU only; then put the shared scene back at 0 with its first camera active.</summary>
    static async Task<T> AsCompiled<T>(string camera, IEnumerable<double> times, Func<double, T, T> each, T seed)
    {
        var (scene, anim) = (F.Scene, F.Anim); var was = anim.ActiveCamera;
        using var r = new FrameRenderer();
        try
        {
            anim.ActiveCamera = camera;
            foreach (var t in times)
            {
                scene.Time = t; anim.Apply(t, scene);
                await r.CompileAsync(scene, false, false);
                seed = each(t, seed);
            }
            return seed;
        }
        finally { anim.ActiveCamera = was; scene.Time = 0; anim.Apply(0, scene); }
    }

    [Fact]
    public async Task HoleCamera_RidesTenMBehind_AboveTheDisk()
    {
        Open();
        var enterA = EnterA(); var exit = Exit();
        var (dlo, dhi, elo, ehi, fmax) = (double.MaxValue, 0.0, double.MaxValue, double.MinValue, 0.0);
        for (var t = 0.0; t <= enterA - 1; t += 1)
        {
            var f = Body("bh", t); var c = Cam("hole", t);
            var rest = Uncontract(P(c.Position) - f.X, f.V);
            var d = rest.Length / M;
            // Rulings DG2, DN: the 2° is measured from −v̂, about the axis ⟂ to v and the spin axis, towards +Ez
            var el = Deg(rest, f.V * -1) * Math.Sign(D3.Dot(rest, f.Ez - f.V.Normalized * D3.Dot(f.Ez, f.V.Normalized)));
            var fw = Deg(P(KerrMath.Basis(c).F), f.V);
            (dlo, dhi, elo, ehi, fmax) = (Math.Min(dlo, d), Math.Max(dhi, d), Math.Min(elo, el), Math.Max(ehi, el), Math.Max(fmax, fw));
            Assert.InRange(d, 9, 11);
            Assert.InRange(el, 1.5, 2.5);                    // Ruling DN: 2° up from −v̂
            Assert.True(fw < 15, $"the hole camera looks {fw:0.0}° off the hole's velocity at {t} s");
        }
        log.WriteLine($"before the crossing: {dlo:0.000}–{dhi:0.000} M behind, {elo:0.00}–{ehi:0.00}° up from −v̂, forward within {fmax:0.00}° of v");

        // Ruling CK, the landing jump: where the camera's own path meets mouth A's mid-throat sphere (xc), the throat's
        // identification would take it to Own(xc); riding the hole it is carried by the hole's map instead, Body(xc)
        var bc = Body("bh", exit).Through!.Value; var am = Mouth('a');
        double Gap(double t) => (CamAt("hole", t) - am).Length - Rho0(t);
        var tc = bc.Time; while (Gap(tc) > 0) tc += 1 / 240.0;
        var (lo, hi) = (tc - 1 / 240.0, tc);
        for (var i = 0; i < 60; i++) { var mid = (lo + hi) / 2; if (Gap(mid) > 0) lo = mid; else hi = mid; }
        var xc = CamAt("hole", hi);
        var (own, ride) = (Rigid.Through(bc.Throat, bc.Side, xc), Rigid.Through(bc.Throat, bc.Side, bc.At));
        var fc = P(KerrMath.Basis(Cam("hole", hi)).F);
        log.WriteLine($"Ruling CK: the camera reaches mid-throat at {hi:0.0000} s ({hi - bc.Time:0.0000} s after the hole), {(xc - bc.At).Length:0.00} units from the hole's crossing point; " +
            $"landing jump {(own.Point(xc) - ride.Point(xc)).Length:0.000} units, its forward turned {Deg(own.Vector(fc), ride.Vector(fc)):0.000}°");

        // after the exit, as a frame places it: carried through the throat by the hole's own map, the offset rigid
        await AsCompiled("hole", Enumerable.Range(1, 5).Select(k => exit + k), (t, _) =>
        {
            var (x, fw, _, _) = FrameRenderer.Carried(F.Scene);
            var f = Body("bh", t); var drawn = X("bh", t); var dv = V("bh", t);
            var carried = D3.From(x);
            var rest = Uncontract(carried - drawn, dv);
            var a = Deg(D3.From(fw), dv);
            log.WriteLine($"exit + {t - exit:0} s: {rest.Length / M:0.000} M behind the drawn hole, forward {a:0.00}° off its velocity ({(f.Carry is null ? "not carried" : "carried by the hole's map")})");
            Assert.InRange(rest.Length / M, 9, 11);
            Assert.True(a < 15, $"the carried hole camera looks {a:0.0}° off the hole's velocity at {t:0.000} s");
            return 0;
        }, 0);
    }

    [Fact]
    public void HoleCamera_RidesJustAboveTheDisk_ThroughThePostExitFlight()
    {
        // Ruling DO: the hole's disk plane contains its direction of travel, so the rig's 2° tilt off −v̂ puts the camera
        // a few degrees above the disk (G9). Measured in the chart the hole started in (the camera's keyed pose and the
        // body's own axes); the hole's map carries both rigidly, and how it turns them is logged.
        Open();
        var (exit, star) = (Exit(), Timeline("star"));
        var (lo, hi) = (double.MaxValue, double.MinValue);
        for (var t = exit + 1; t <= star; t += 1)
        {
            var f = Body("bh", t);
            var rest = Uncontract(CamAt("hole", t) - f.X, f.V);
            var el = Math.Asin(Math.Clamp(D3.Dot(rest.Normalized, f.Ez.Normalized), -1, 1)) * 180 / Math.PI;
            (lo, hi) = (Math.Min(lo, el), Math.Max(hi, el));
            Assert.InRange(el, 0.5, 5);
        }
        var g = Body("bh", exit + 1); var cy = g.Carry!.Value;
        log.WriteLine($"post-exit: the hole camera {lo:0.000}–{hi:0.000}° above the disk; v̂ {Math.Asin(Math.Clamp(D3.Dot(g.V.Normalized, g.Ez.Normalized), -1, 1)) * 180 / Math.PI:0.000}° out of it; " +
            $"the hole's map turns Ex {Deg(cy.Vector(g.Ex), g.Ex):0.0000}°, Ez {Deg(cy.Vector(g.Ez), g.Ez):0.0000}°, v {Deg(cy.Vector(g.V), g.V):0.0000}°");
    }

    [Fact]
    public async Task HoleCamera_ThroughTheExit_JumpsLessThanAUnitAndFiveDegrees()
    {
        // Ruling DG2. The 30 fps frames either side of the camera's own crossing of mouth A's mid-throat: the frame
        // before, on A's side, is taken through the throat by its own identification at the camera's crossing point;
        // the frame after is where it is drawn, carried by the hole's map. The two agree in position (the frame's own
        // motion included) within 1 unit and in forward within 5°.
        Open();
        var exit = Exit(); var bc = Body("bh", exit).Through!.Value; var am = Mouth('a');
        double Gap(double t) => (CamAt("hole", t) - am).Length - Rho0(t);
        var tc = bc.Time; while (Gap(tc) > 0) tc += 1 / 240.0;
        var (lo, hi) = (tc - 1 / 240.0, tc);
        for (var i = 0; i < 60; i++) { var mid = (lo + hi) / 2; if (Gap(mid) > 0) lo = mid; else hi = mid; }
        var own = Rigid.Through(bc.Throat, bc.Side, CamAt("hole", hi));
        var t1 = Math.Floor(hi * 30) / 30; var t2 = t1 + 1 / 30.0;
        var poses = await AsCompiled("hole", [t1, t2], (t, acc) => [.. acc, (D3.From(FrameRenderer.Carried(F.Scene).X), D3.From(FrameRenderer.Carried(F.Scene).F))],
            new List<(D3 X, D3 F)>());
        var ((x1, f1), (x2, f2)) = (poses[0], poses[1]);
        Assert.True((x1 - am).Length < 2 * Rho00, "the frame before is not on A's side");
        var expect = own.Point(CamAt("hole", t2));                 // the camera's own path, gone on through the throat
        var (jump, turn) = ((x2 - expect).Length, Deg(own.Vector(f1), f2));
        log.WriteLine($"the camera crosses at {hi:0.0000} s; frames {t1:0.0000} → {t2:0.0000} s: jump {jump:0.000} units, forward turned {turn:0.000}°");
        Assert.True(jump < 1, $"the hole camera jumps {jump:0.000} units through the exit");
        Assert.True(turn < 5, $"the hole camera's forward turns {turn:0.000}° through the exit");
    }

    [Fact]
    public void Wide_KeepsThePlanet_LooksAtB_ThenTurnsToTheStar()
    {
        Open();
        var (pass, star) = (Timeline("pass"), Timeline("star"));
        var (a, b) = (Mouth('a'), Mouth('b'));
        bool In((double X, double Y, bool Front) q) => q.Front && Math.Abs(q.X) <= 1 && Math.Abs(q.Y) <= 1;
        var (minB, minA, minS) = (double.MaxValue, double.MaxValue, double.MaxValue);
        for (var t = 0.0; t <= End; t += 1)
        {
            var c = Cam("wide", t); var o = P(c.Position); var p = X("planetbody", t);
            var qp = Frustum.Project(c, p, Aspect);
            Assert.True(In(qp), $"the planet's centre is out of the wide frame at {t} s ({qp.X:0.00}, {qp.Y:0.00}, front {qp.Front})");
            var ap = Math.Asin(Math.Min(1, R / (p - o).Length)) * 180 / Math.PI;
            if (t <= pass)
                foreach (var (name, m) in new[] { ("B", b), ("A", a) })
                {
                    var q = Frustum.Project(c, m, Aspect);
                    Assert.True(In(q), $"mouth {name} is out of the wide frame at {t} s ({q.X:0.00}, {q.Y:0.00})");
                    var sep = Deg(m - o, p - o) - ap;
                    if (name == "B") minB = Math.Min(minB, sep); else minA = Math.Min(minA, sep);
                    Assert.True(sep > 2, $"mouth {name} is {sep:0.00}° from the planet's limb at {t} s");
                }
            if (t >= star - 20)
            {
                var s = X("starbody", t); var q = Frustum.Project(c, s, Aspect);
                Assert.True(In(q), $"the star's centre is out of the wide frame at {t} s ({q.X:0.00}, {q.Y:0.00})");
                if (t < star)
                {
                    var sep = Deg(s - o, p - o) - ap - Math.Asin(Math.Min(1, RStar / (s - o).Length)) * 180 / Math.PI;
                    minS = Math.Min(minS, sep);
                    Assert.True(sep > 0, $"the planet covers the star at {t} s ({sep:0.00}°)");
                }
            }
        }
        log.WriteLine($"wide: B at least {minB:0.00}° and A {minA:0.00}° beyond the planet's limb to the pass; the star's limb at least {minS:0.00}° clear of the planet's from star − 20 s");
    }

    [Fact]
    public async Task Swarm_HoldsAPatchOfMouthBsThroat()
    {
        Open();
        var collapse = Timeline("collapse"); var b = Mouth('b');
        Assert.Null(F.Anim.AttachedTo("swarm"));
        var (hlo, hhi, cov) = (double.MaxValue, 0.0, 1.0);
        var times = new List<double>();
        for (var t = 0.0; t < collapse; t += 1) times.Add(t);
        foreach (var t in times)
        {
            var c = Cam("swarm", t); var o = P(c.Position);
            var bt = (F.Anim.LayerValue(Wormhole, "radius", t) ?? Wormhole.Radius);
            var len = F.Anim.LayerValue(Wormhole, "length", t) ?? 0;
            var st = Wormhole.State(C) with { B = bt, L = len };
            var (rho, rho0) = ((o - b).Length, bt / 2);
            // proper height above mid-throat: the exterior's s(ρ) = ρ − b²/4ρ from the mouth's surface, plus half the throat
            var h = ((rho - rho0) + bt * bt / 4 * (1 / rho0 - 1 / rho) + len / 2) * UnitKm;
            (hlo, hhi) = (Math.Min(hlo, h), Math.Max(hhi, h));
            Assert.InRange(h, 0.3, 5);
            var n = 0;
            for (var j = 0; j < 48; j++) for (var i = 0; i < 64; i++) if (Frustum.HitsSphere(o, Frustum.Ray(c, i, j, 64, 48), b, st.RhoIn)) n++;
            cov = Math.Min(cov, n / (64.0 * 48));
            Assert.True(n >= .1 * 64 * 48, $"the swarm sees mouth B's throat in {n / (64.0 * 48):P1} of its frame at {t} s");
        }
        log.WriteLine($"swarm: {hlo:0.000}–{hhi:0.000} km above B's mid-throat; the throat fills at least {cov:P1} of the frame");
        var fast = await AsCompiled("swarm", times.Where((_, k) => k % 10 == 0).Append(times[^1]), (t, any) => any || F.Scene.Place.Superluminal, false);
        Assert.False(fast, "the swarm's station is faster than light: a static observer cannot hold it");
    }
}
