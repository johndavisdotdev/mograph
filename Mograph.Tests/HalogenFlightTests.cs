using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// Task 8: the low-pass camera path (<see cref="HalogenFlight"/>). Every check reads the C# twin of the terrain
/// (<see cref="HalogenTerrain.HeightKm"/>) at the planner's own 200 m footprint, on points the planner did not sample:
/// the clearance checks fall between its lateral samples.
/// <para>The routes are in the frozen-lake massif at 13.2° S, 7.9° E (the lake map's 16.81 km frost basin, peaks to
/// 21 km). <see cref="Massif"/> crosses the ridge east of the lake; <see cref="Pass"/> runs north across a ridge whose
/// straight crossing tops out at 19.9 km (±2 km either side), while a corridor 1–4 km to one side stays under 18.6 km —
/// found by a search over the twin's heights on a 1 km grid (the report has it).</para>
/// </summary>
public class HalogenFlightTests(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();
    static double R => W.RadiusKm;
    const double Fp = .2 / 3390;                     // the planner's footprint, 200 m

    static readonly (double, double)[] Massif = [(-13.33048, 8.80182), (-13.26266, 8.86233), (-13.28770, 8.94055)];
    static readonly (double, double)[] Pass = [(-13.73538, 8.18291), (-13.50318, 8.13620)];
    /// <summary>Across the frost of the 16.81 km frozen lake, west of the massif (30 km).</summary>
    static readonly (double, double)[] FrozenLake = [(-13.51653, 7.02093), (-13.58489, 7.28146), (-13.55159, 7.54230)];

    static double Twin(D3 q) => HalogenTerrain.HeightKm(W, q.Normalized, Fp);
    static D3 Q((double Lat, double Lon) p)
    {
        double a = p.Lat * Math.PI / 180, b = p.Lon * Math.PI / 180;
        return new D3(Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a));
    }
    static double Alt(D3 p) => (p.Length - 1) * R;

    static FlightPath MassifPath() => HalogenFlight.Plan(W, Massif, cruiseKm: 17, clearanceKm: .3, seconds: 60, sampleHz: 20);
    static FlightPath PassPath() => HalogenFlight.Plan(W, Pass, cruiseKm: 17, clearanceKm: .3, seconds: 80, sampleHz: 20);

    /// <summary>The brief: dense samples at 20 Hz along a planned 60 s route across a massif are all at least the
    /// clearance above the twin's terrain, under the path and out to 2 km either side of it (every 250 m, horizontally
    /// square to the direction of flight; the planner samples every 100 m from a different origin).</summary>
    [Fact]
    public void ClearanceHolds()
    {
        foreach (var (name, path, seconds) in new[] { ("massif", MassifPath(), 60.0), ("pass", PassPath(), 80.0) })
        {
            Assert.Equal((int)Math.Round(seconds * 20) + 1, path.Samples.Count);
            double worst = double.MaxValue, top = double.MinValue, low = double.MaxValue; int at = -1; var off = 0.0;
            var under = new List<double>();
            for (var k = 0; k < path.Samples.Count; k++)
            {
                var s = path.Samples[k];
                Assert.Equal(k / 20.0, s.T, 1e-9);
                var q = s.Position.Normalized; var alt = Alt(s.Position);
                top = Math.Max(top, alt); low = Math.Min(low, alt);
                var side = D3.Cross(q, s.Forward).Normalized;           // horizontal, square to the flight
                for (var u = -2.0; u <= 2.0 + 1e-9; u += .25)
                {
                    var c = alt - Twin(q + side * (u / R));
                    if (u == 0) under.Add(c);
                    if (c < worst) { worst = c; at = k; off = u; }
                }
            }
            log.WriteLine($"{name}: lowest clearance {worst * 1000:0} m at t = {at / 20.0:0.00} s, {off:+0.00;-0.00} km off the path; " +
                $"altitude {low:0.000}–{top:0.000} km; median clearance under the path {under.Order().ElementAt(under.Count / 2) * 1000:0} m");
            Assert.True(worst >= .3 - 1e-9, $"{name}: {worst * 1000:0} m over the twin at t = {at / 20.0:0.00} s, {off:+0.00;-0.00} km off the path; the clearance is 300 m");
        }
    }

    /// <summary>A route over the frozen lake itself: its frost stands at 16.81 km over rock 10–14 km down, so a path that
    /// kept its clearance over the rock alone would fly at the cruise height, 16 km, inside the frost. The path must
    /// keep the clearance over the lake's surface (the lake map's level, as the shader reads it: HalogenLakes.LevelAt)
    /// as well as over the rock, across the 2 km swath.</summary>
    [Fact]
    public void ClearsTheLakesToo()
    {
        var path = HalogenFlight.Plan(W, FrozenLake, cruiseKm: 16, clearanceKm: .3, seconds: 60, sampleHz: 20);
        var m = HalogenLakes.Of(W);
        double worst = double.MaxValue, top = 0; var wet = 0;
        foreach (var s in path.Samples)
        {
            var q = s.Position.Normalized; var alt = Alt(s.Position);
            var side = D3.Cross(q, s.Forward).Normalized;
            for (var u = -2.0; u <= 2.0 + 1e-9; u += .25)
            {
                var qu = (q + side * (u / R)).Normalized;
                var level = HalogenLakes.LevelAt(m, qu);
                if (!double.IsNaN(level)) wet++;
                var surface = Math.Max(Twin(qu), double.IsNaN(level) ? double.MinValue : level);
                worst = Math.Min(worst, alt - surface);
            }
            top = Math.Max(top, alt);
        }
        log.WriteLine($"frozen lake: {wet} of {path.Samples.Count * 17} swath points over the lake; lowest clearance over rock or lake {worst * 1000:0} m; top {top:0.000} km");
        Assert.True(wet > path.Samples.Count * 17 / 2, "the route is not over the lake");
        Assert.True(worst >= .3 - 1e-9, $"{worst * 1000:0} m over the lake's surface or the rock; the clearance is 300 m");
    }

    /// <summary>The brief: the speed varies by at most 5%, and the acceleration — the second difference of the 20 Hz
    /// positions, gravity's curvature of the ground included — stays under 3 g_eff, g_eff = g − v²/r for flight over a
    /// sphere of radius r.</summary>
    [Fact]
    public void Smooth()
    {
        foreach (var (name, path) in new[] { ("massif", MassifPath()), ("pass", PassPath()) })
        {
            var p = path.Samples.Select(s => s.Position * (R * 1000)).ToArray();   // metres
            const double dt = 1 / 20.0;
            var v = new double[p.Length - 1];
            for (var k = 0; k < v.Length; k++) v[k] = (p[k + 1] - p[k]).Length / dt;
            double vMean = v.Average(), spread = (v.Max() - v.Min()) / vMean;
            double aMax = 0, gMin = double.MaxValue; var at = 0;
            for (var k = 1; k < p.Length - 1; k++)
            {
                var a = ((p[k + 1] - 2 * p[k] + p[k - 1]) * (1 / (dt * dt))).Length;
                var g = W.Gravity - vMean * vMean / p[k].Length;
                gMin = Math.Min(gMin, g);
                if (a / g > aMax) { aMax = a / g; at = k; }
            }
            log.WriteLine($"{name}: speed {vMean:0.0} m/s, {v.Min():0.00}–{v.Max():0.00} (spread {spread:P2}); peak acceleration {aMax:0.000} g_eff at t = {at * dt:0.00} s (g_eff ≥ {gMin:0.0000} m/s²)");
            Assert.True(spread <= .05, $"{name}: the speed spreads {spread:P2}");
            Assert.True(aMax <= 3, $"{name}: {aMax:0.00} g_eff at t = {at * dt:0.00} s");
            foreach (var s in path.Samples)
            {
                Assert.Equal(1, s.Forward.Length, 1e-9);
                Assert.Equal(1, s.Up.Length, 1e-9);
                Assert.True(Math.Abs(D3.Dot(s.Forward, s.Up)) < 1e-9, "up is not square to forward");
                // the bank: up leans from the vertical by at most 30°
                var vert = s.Position.Normalized; var u0 = (vert - s.Forward * D3.Dot(vert, s.Forward)).Normalized;
                Assert.True(D3.Dot(u0, s.Up) >= Math.Cos(30 * Math.PI / 180) - 1e-9, "banked past 30°");
            }
        }
    }

    /// <summary>The brief: through a pass, the path's top stays below the peaks. "The peaks" are what a path that only
    /// climbed would have to clear: the twin's highest point within 2 km either side of the straight line between the
    /// two waypoints (every 50 m along it, every 250 m across). The path must also have left that line to do it.</summary>
    [Fact]
    public void WeavesRatherThanClimbs()
    {
        var path = PassPath();
        D3 a = Q(Pass[0]), b = Q(Pass[1]);
        var len = Math.Acos(Math.Clamp(D3.Dot(a, b), -1, 1)) * R;
        double peak = double.MinValue;
        var axis = D3.Cross(a, b).Normalized;
        for (var s = 0.0; s <= len + 1e-9; s += .05)
        {
            var f = s / len; var q = (a * Math.Sin((1 - f) * len / R) + b * Math.Sin(f * len / R)).Normalized;
            for (var u = -2.0; u <= 2.0 + 1e-9; u += .25) peak = Math.Max(peak, Twin(q + axis * (u / R)));
        }
        double top = path.Samples.Max(s => Alt(s.Position));
        double away = path.Samples.Max(s => Math.Abs(D3.Dot(s.Position.Normalized, axis)) * R);
        log.WriteLine($"straight crossing's peak {peak:0.000} km; the path tops out at {top:0.000} km, {(peak - top) * 1000:0} m under it, and strays up to {away:0.00} km from the line");
        Assert.True(top < peak, $"the path tops out at {top:0.000} km, at or over the peaks' {peak:0.000} km: it climbed");
        Assert.True(away > .5, $"the path stays within {away:0.00} km of the straight line: it did not weave");
    }

    /// <summary>Fix round 1, I1: two shots keyed back to back (the massif's 60 s, then the pass's from 60 s on) cut at
    /// 60 s and do not blend. Between the keys either side of the cut — where a 10 fps film's frames never land but a
    /// 24 or 30 fps film's do — the camera stays within 1 m of its own shot's curves, read in memory and after a round
    /// trip through the <c>kerr-camera/2</c> file; at the cut itself it is the new shot's first sample. The two shots are
    /// 120 km apart, so a blend across the cut shows as kilometres.</summary>
    [Fact]
    public void KeyCamera_AbuttingShotsCut()
    {
        var (a, b) = (MassifPath(), PassPath());
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        planet.Params().First(p => p.Id == "scale").Set(4.0);
        var anim = new SceneAnimation();
        a.KeyCamera(anim, planet, 50, 0);
        b.KeyCamera(anim, planet, 50, a.Seconds);
        var scene = new HeadlessScene { Camera = KerrCamera.Default };
        var back = new SceneAnimation();
        Assert.True(back.Read(JsonNode.Parse(anim.Write(scene, 20, 140))!, scene, out _));
        double objR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
        var metres = R * 1000 / (objR * 4);                                   // one world unit, at planet scale 4
        static Vec3 Solo(IReadOnlyList<AnimationCurve> c, double t) => new(c[0].Evaluate(t), c[1].Evaluate(t), c[2].Evaluate(t));
        var (ca, cb) = (a.ToCameraCurves(planet, 50), b.ToCameraCurves(planet, 50));
        var cut = a.Seconds;
        foreach (var (name, an) in new[] { ("in memory", anim), ("kerr-camera/2", back) })
            foreach (var t in new[] { cut - .2, cut - .07, cut - .04, cut - .01, cut - .001, cut, cut + .001, cut + .01, cut + .04, cut + .07, cut + .2 })
            {
                var want = t < cut ? Solo(ca, t) : Solo(cb, t - cut);
                var got = an.CameraAt(t, scene.Camera).Position;
                var off = Math.Sqrt(Math.Pow(got.X - want.X, 2) + Math.Pow(got.Y - want.Y, 2) + Math.Pow(got.Z - want.Z, 2)) * metres;
                log.WriteLine($"{name}, t {t:0.000}: {off:0.000} m from its own shot");
                Assert.True(off < 1, $"{name}: at {t:0.000} s the camera is {off:0.0} m from its own shot's ({(t < cut ? "outgoing" : "incoming")}) path");
            }
    }

    /// <summary>The brief: the camera curves, fed to <see cref="SceneAnimation"/>, give back the sampled positions to
    /// 1 m — read in memory, and after a round trip through the <c>kerr-camera/2</c> file (which rounds to 6 decimals).
    /// The planet is moved, turned and scaled 4, so the object-to-world map is exercised; the camera's forward and up
    /// come back to 0.01°.</summary>
    [Fact]
    public void Curves_RoundTrip()
    {
        var path = MassifPath();
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        foreach (var (id, v) in new[] { ("scale", 4.0), ("tx", 3.0), ("ty", -2.0), ("tz", 1.0), ("rz", 30.0), ("rx", 10.0) })
            planet.Params().First(p => p.Id == id).Set(v);
        var curves = path.ToCameraCurves(planet, 50);
        Assert.Equal(["cam.x", "cam.y", "cam.z", "cam.yaw", "cam.pitch", "cam.roll", "cam.fov"], curves.Select(c => c.Id));
        var anim = new SceneAnimation();
        foreach (var c in curves) anim[c.Id].Curve.Keys.AddRange(c.Keys.Select(k => k.Clone()));
        var scene = new HeadlessScene { Camera = KerrCamera.Default };
        var file = JsonNode.Parse(anim.Write(scene, 20, 60))!;
        Assert.Equal("kerr-camera/2", (string?)file["format"]);
        var back = new SceneAnimation();
        Assert.True(back.Read(file, scene, out _));

        System.Numerics.Matrix4x4.Invert(planet.ObjectToWorld(), out var m);
        double objR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
        D3 ToObject(Vec3 x) => new D3(
            x.X * (double)m.M11 + x.Y * (double)m.M21 + x.Z * (double)m.M31 + m.M41,
            x.X * (double)m.M12 + x.Y * (double)m.M22 + x.Z * (double)m.M32 + m.M42,
            x.X * (double)m.M13 + x.Y * (double)m.M23 + x.Z * (double)m.M33 + m.M43) * (1 / objR);
        D3 DirToObject(Vec3 x) => new D3(
            x.X * (double)m.M11 + x.Y * (double)m.M21 + x.Z * (double)m.M31,
            x.X * (double)m.M12 + x.Y * (double)m.M22 + x.Z * (double)m.M32,
            x.X * (double)m.M13 + x.Y * (double)m.M23 + x.Z * (double)m.M33).Normalized;

        foreach (var (name, a) in new[] { ("in memory", anim), ("kerr-camera/2", back) })
        {
            double worst = 0, worstDir = 0;
            foreach (var s in path.Samples)
            {
                var cam = a.CameraAt(s.T, scene.Camera);
                worst = Math.Max(worst, (ToObject(cam.Position) - s.Position).Length * R * 1000);
                var (f, _, up) = KerrMath.Basis(cam);
                var df = Math.Acos(Math.Clamp(D3.Dot(DirToObject(f), s.Forward), -1, 1));
                var du = Math.Acos(Math.Clamp(D3.Dot(DirToObject(up), s.Up), -1, 1));
                worstDir = Math.Max(worstDir, Math.Max(df, du) * 180 / Math.PI);
                Assert.Equal(50, cam.Fov, 1e-6);
            }
            log.WriteLine($"{name}: worst position {worst:0.000} m, worst direction {worstDir:0.00000}°");
            Assert.True(worst <= 1, $"{name}: a camera position is {worst:0.000} m from its sample");
            Assert.True(worstDir <= .01, $"{name}: a camera axis is {worstDir:0.0000}° from its sample");
        }
    }
}
