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

    [Fact(Skip = "NEEDS_CONTEXT (task-5-report.md): the star's centre passes 0.36 units from the hole, inside its horizon, so the engine swallows the point star at 273.354 s and it rides on at the hole's 0.34c: |Δv| over ±60 s is 102,388 km/s, not ~480. Unskip once the controller rules.")]
    public void Star_TakesTheHolesKick()
    {
        // |Δv| between the star's in- and out-asymptotes, 60 s either side of the closest approach (Ruling CX)
        Open();
        var star = StarAt.Value.T;
        var kms = (V("starbody", star + 60) - V("starbody", star - 60)).Length * UnitKm;
        log.WriteLine($"the star's kick {kms:0} km/s (speed {V("starbody", star - 60).Length * UnitKm:0} km/s at star − 60 s, {V("starbody", star + 60).Length * UnitKm:0} km/s at star + 60 s)");
        Assert.InRange(kms, 480 * .75, 480 * 1.25);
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

    // ── the orbit camera ─────────────────────────────────────────────────────────────────────────────────────────
    [Fact]
    public void Orbit_OpensOnBlack_TheLimbCreeps_ThenFollowsThePlanet()
    {
        Open();
        var c0 = Cam("orbit", 0);
        for (var t = 0.5; t <= 10; t += 0.5)
        {
            var c = Cam("orbit", t);
            Assert.True(Math.Abs(c.Yaw - c0.Yaw) < 1e-9 && Math.Abs(c.Pitch - c0.Pitch) < 1e-9 && Math.Abs(c.Roll - c0.Roll) < 1e-9 && Math.Abs(c.Fov - c0.Fov) < 1e-9,
                $"the orbit camera turns at {t} s");
        }
        D3 Planet(double t) => X("planetbody", t);
        var (d0, d10) = (Planet(0) - CamAt("orbit", 0), Planet(10) - CamAt("orbit", 10));
        var creep = Math.Acos(Math.Clamp(D3.Dot(d0.Normalized, d10.Normalized), -1, 1)) * d0.Length / R;
        log.WriteLine($"orbit: {d0.Length:0.0} units out, fov {c0.Fov:0.000}°; the limb creeps {creep:0.000} R in 10 s");
        Assert.InRange(creep, 0.10, 0.14);

        int Hits(double t, int w, int h, double r)
        {
            var c = Cam("orbit", t); var o = P(c.Position); var p = Planet(t); var n = 0;
            for (var j = 0; j < h; j++) for (var i = 0; i < w; i++) if (Frustum.HitsSphere(o, Frustum.Ray(c, i, j, w, h), p, r)) n++;
            return n;
        }
        Assert.Equal(0, Hits(0, 640, 480, R + 25 / UnitKm));

        // the first ray to touch the planet lands on its sunlit side
        double? first = null;
        for (var t = 0.1; t <= 10 && first is null; t += 0.1)
        {
            var c = Cam("orbit", t); var o = P(c.Position); var p = Planet(t); var sun = (X("starbody", t) - p).Normalized;
            for (var j = 0; j < 480 && first is null; j++)
                for (var i = 0; i < 640; i++)
                {
                    var d = Frustum.Ray(c, i, j, 640, 480);
                    if (Frustum.HitDistance(o, d, p, R) is not { } lam) continue;
                    var nrm = (o + d * lam - p).Normalized;
                    first = t;
                    log.WriteLine($"the first ray hits at {t:0.0} s, pixel ({i}, {j}), normal·ŝ = {D3.Dot(nrm, sun):0.000}");
                    Assert.True(D3.Dot(nrm, sun) > 0, "the first limb point in the frame is in the night");
                    break;
                }
        }
        Assert.NotNull(first);
        var cover = Hits(10, 64, 48, R) / (64.0 * 48);
        log.WriteLine($"at 10 s the planet covers {cover:P1} of the frame");
        Assert.InRange(cover, 0.25, 0.75);

        for (var t = 20.0; t <= End; t += 1)
        {
            var c = Cam("orbit", t); var o = P(c.Position); var p = Planet(t);
            var u = (p - o).Normalized; var dist = (p - o).Length; var alpha = Math.Asin(R / dist);
            var e1 = D3.Cross(u, Math.Abs(u.Z) < .9 ? D3.Axis(2) : D3.Axis(0)).Normalized; var e2 = D3.Cross(u, e1);
            for (var k = 0; k < 16; k++)
            {
                var th = k * Math.PI / 8;
                var dir = u * Math.Cos(alpha) + (e1 * Math.Cos(th) + e2 * Math.Sin(th)) * Math.Sin(alpha);
                var (x, y, front) = Frustum.Project(c, o + dir, Aspect);
                Assert.True(front && Math.Abs(x) <= 1 && Math.Abs(y) <= 1, $"the planet's disc leaves the orbit frame at {t} s ({x:0.00}, {y:0.00})");
            }
        }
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
}
