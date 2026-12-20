using System.Numerics;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>One sample of a flight: film time (s), the camera's position in the planet's object space in planet radii
/// (the unit sphere is the datum), and its forward and up unit vectors there.</summary>
public readonly record struct FlightSample(double T, D3 Position, D3 Forward, D3 Up);

/// <summary>A planned flight over a halogen planet (<see cref="HalogenFlight.Plan"/>): samples at a fixed rate from film
/// time 0 to its length, at constant speed.</summary>
public sealed class FlightPath
{
    internal FlightPath(HalogenWorld world, IReadOnlyList<FlightSample> samples, double sampleHz, double speedMs, IReadOnlyList<double> offsetKm)
    {
        World = world; Samples = samples; SampleHz = sampleHz; SpeedMs = speedMs; OffsetKm = offsetKm;
    }

    public HalogenWorld World { get; }
    public IReadOnlyList<FlightSample> Samples { get; }
    public double SampleHz { get; }
    /// <summary>The flight's speed along its own path (m/s).</summary>
    public double SpeedMs { get; }
    /// <summary>How far each sample was steered off the route's spline (km, + to the left of the route), as planned
    /// before the smoothing: what the steering chose.</summary>
    public IReadOnlyList<double> OffsetKm { get; }
    /// <summary>The film length (s).</summary>
    public double Seconds => Samples[^1].T;

    /// <summary>The sample at or just before film time t (clamped to the flight).</summary>
    public FlightSample At(double t) => Samples[Math.Clamp((int)Math.Floor(t * SampleHz + 1e-9), 0, Samples.Count - 1)];

    /// <summary>
    /// The camera curves, in <c>kerr-camera/2</c> form (<see cref="SceneAnimation"/>'s cam.x/y/z/yaw/pitch/roll/fov): one
    /// smooth key a sample. Positions are the samples taken into world units through the planet layer's object-to-world
    /// map — the exact inverse, in double, of the world-to-object matrix the renderer uses (Matrix4x4.Invert of
    /// <see cref="MeshLayer.ObjectToWorld"/>, as SceneCompiler builds it, its entries widened), times the mesh's object
    /// radius, which is what the shader divides by (HalogenPack.AnchorAt). Yaw and roll are unwrapped so they never spin
    /// the long way round.
    /// </summary>
    public IReadOnlyList<AnimationCurve> ToCameraCurves(MeshLayer planet, double fovDeg)
    {
        var map = WorldMap.Of(planet);
        var ids = new (string Id, string Name, string Unit)[]
        {
            ("cam.x", "Position X", "M"), ("cam.y", "Position Y", "M"), ("cam.z", "Position Z", "M"),
            ("cam.yaw", "Yaw", "°"), ("cam.pitch", "Pitch", "°"), ("cam.roll", "Roll", "°"), ("cam.fov", "Field of view", "°"),
        };
        var curves = ids.Select(i => new AnimationCurve { Id = i.Id, Name = i.Name, Unit = i.Unit }).ToArray();
        double lastYaw = double.NaN, lastRoll = double.NaN;
        foreach (var s in Samples)
        {
            var c = map.Camera(s, fovDeg);
            var yaw = double.IsNaN(lastYaw) ? c.Yaw : c.Yaw + 360 * Math.Round((lastYaw - c.Yaw) / 360);
            var roll = double.IsNaN(lastRoll) ? c.Roll : c.Roll + 360 * Math.Round((lastRoll - c.Roll) / 360);
            (lastYaw, lastRoll) = (yaw, roll);
            double[] v = [c.Position.X, c.Position.Y, c.Position.Z, yaw, c.Pitch, roll, fovDeg];
            for (var i = 0; i < 7; i++) curves[i].Keys.Add(new CurveKey { Time = s.T, Value = v[i], Interpolation = CurveInterpolation.Smooth });
        }
        return curves;
    }

    /// <summary>How far before its end time a shot's last key sits (s): the next shot's first key, at that end time,
    /// then follows it without sharing a time with it (the <c>kerr-camera/2</c> file keeps 6 decimals).</summary>
    public const double CutGap = 1e-4;

    /// <summary>
    /// Key the camera curves into an animation from film time <paramref name="start"/> on, as one shot of a film:
    /// keys in [start, start + Seconds] are replaced, those before and after kept. The shot ends in a cut, not a blend:
    /// <list type="bullet">
    /// <item>its last key sits <see cref="CutGap"/> before its end and holds, so whatever follows is a step (the cut
    /// <see cref="SceneAnimation.CameraCut"/> reads, and a shot keyed to start at that end time is not touched);</item>
    /// <item>its first and last segments are linear: a smooth segment's slope reads the key either side, and at a cut
    /// that is the other shot's, half a planet away. Over one sample interval the line is the smooth curve to well
    /// under a metre.</item>
    /// </list>
    /// </summary>
    public void KeyCamera(SceneAnimation anim, MeshLayer planet, double fovDeg, double start = 0)
    {
        var end = start + Seconds;
        foreach (var c in ToCameraCurves(planet, fovDeg))
        {
            var target = anim[c.Id].Curve;
            target.Keys.RemoveAll(k => k.Time >= start - 1e-9 && k.Time <= end + 1e-9);
            var n = c.Keys.Count;
            for (var i = 0; i < n; i++)
            {
                var k = c.Keys[i];
                var last = i == n - 1;
                target.Keys.Add(new CurveKey
                {
                    Time = last && n > 1 ? end - CutGap : start + k.Time,
                    Value = k.Value,
                    Interpolation = last ? CurveInterpolation.Hold : i == 0 || i == n - 2 ? CurveInterpolation.Linear : k.Interpolation,
                });
            }
            target.Sort();
        }
    }

    /// <summary>The object-to-world map of a planet layer, in double: x = (p·r − t)·M⁻¹ for the renderer's world-to-object
    /// matrix [M; t] (row vectors, System.Numerics) and the mesh's object radius r.</summary>
    internal sealed class WorldMap
    {
        readonly double[,] _inv = new double[3, 3];
        readonly double _tx, _ty, _tz, _r;

        WorldMap(Matrix4x4 w2o, double r)
        {
            _r = r; _tx = w2o.M41; _ty = w2o.M42; _tz = w2o.M43;
            double a = w2o.M11, b = w2o.M12, c = w2o.M13, d = w2o.M21, e = w2o.M22, f = w2o.M23, g = w2o.M31, h = w2o.M32, k = w2o.M33;
            var det = a * (e * k - f * h) - b * (d * k - f * g) + c * (d * h - e * g);
            _inv[0, 0] = (e * k - f * h) / det; _inv[0, 1] = (c * h - b * k) / det; _inv[0, 2] = (b * f - c * e) / det;
            _inv[1, 0] = (f * g - d * k) / det; _inv[1, 1] = (a * k - c * g) / det; _inv[1, 2] = (c * d - a * f) / det;
            _inv[2, 0] = (d * h - e * g) / det; _inv[2, 1] = (b * g - a * h) / det; _inv[2, 2] = (a * e - b * d) / det;
        }

        public static WorldMap Of(MeshLayer planet)
        {
            Matrix4x4.Invert(planet.ObjectToWorld(), out var w2o);
            float r = 0;
            foreach (var p in planet.Asset.Positions) r = MathF.Max(r, p.Length());
            return new WorldMap(w2o, r);
        }

        D3 Linear(D3 v) => new(
            v.X * _inv[0, 0] + v.Y * _inv[1, 0] + v.Z * _inv[2, 0],
            v.X * _inv[0, 1] + v.Y * _inv[1, 1] + v.Z * _inv[2, 1],
            v.X * _inv[0, 2] + v.Y * _inv[1, 2] + v.Z * _inv[2, 2]);

        public D3 Point(D3 radii) => Linear(new D3(radii.X * _r - _tx, radii.Y * _r - _ty, radii.Z * _r - _tz));
        public D3 Direction(D3 v) => Linear(v).Normalized;

        /// <summary>The camera at a sample: yaw about +z from +x, pitch up from the xy plane, roll about the view axis
        /// (<see cref="KerrMath.Basis"/>'s conventions).</summary>
        public KerrCamera Camera(FlightSample s, double fov)
        {
            var p = Point(s.Position); var f = Direction(s.Forward); var u = Direction(s.Up);
            u = (u - f * D3.Dot(u, f)).Normalized;
            var c = new KerrCamera(new Vec3(p.X, p.Y, p.Z), Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI, 0, fov);
            var (_, rt, up0) = KerrMath.Basis(c);
            var roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z);
            return c with { Roll = roll * 180 / Math.PI };
        }
    }
}

/// <summary>
/// The low-pass camera path over a halogen planet (Task 8): a flight along a route of waypoints at a cruise height
/// above the datum that lifts where the ground plus a clearance rises above it, steers round peaks instead of climbing
/// them where a lower way lies to one side, flies at constant speed, and banks into its turns. Every height it reads is
/// the C# twin of the shader's terrain (<see cref="HalogenTerrain.HeightKm"/>, eroded) at a 200 m footprint, or the
/// lake's surface where a lake stands higher than the rock (<see cref="HalogenLakes.LevelAt"/>, liquid or frost: the
/// shader's map, read as it reads it).
/// <para>The steps, all in a gnomonic plane about the route's centroid (km; at the 100 km a route spans it is within
/// 10 m of the sphere's own distances):</para>
/// <list type="number">
/// <item>The route's spline: a centripetal Catmull–Rom curve through the waypoints.</item>
/// <item>Steering: on a 1 km grid of the twin's terrain — along the spline, and across it out to
/// <see cref="SteerKm"/> plus the <see cref="SwathKm"/> swath — each way through (an offset per kilometre, changing by
/// at most 1 km a kilometre) costs the lift it needs over the cruise height plus <see cref="LateralCost"/> per km of
/// offset and <see cref="TurnCost"/> per km of change; the cheapest is found by dynamic programming.</item>
/// <item>The offset track is smoothed with a Gaussian of at least the 3-second window (σ = half of it), widened until
/// its turns stay within <see cref="TurnG"/> g_eff.</item>
/// <item>The height: under the smoothed track and out to the swath either side (every <see cref="LateralStepKm"/>),
/// the twin's highest ground plus the clearance and a <see cref="MarginKm"/> margin for the ground between samples,
/// and never under the cruise height. That floor is widened by half the 3-second window along the track, closed by a
/// Lasry–Lions double envelope (Lasry and Lions 1986: a parabolic sup- then inf-convolution, curvatures A and 2A),
/// which keeps it above the floor and bounds its curvature to ±2A — A is set so the climb or dive stays within
/// <see cref="ClimbG"/> g_eff — and averaged over the 3-second window, which keeps both.</item>
/// <item>Constant speed: the path is reparameterised by its own length, the speed the length over the time.</item>
/// <item>Bank: roll = atan(v²κ/g_eff) toward the turn, κ the track's horizontal curvature, smoothed over the 3-second
/// window and capped at <see cref="MaxBankDeg"/>; g_eff = g − v²/r, gravity less the lift of flying round the planet.</item>
/// </list>
/// </summary>
public static class HalogenFlight
{
    /// <summary>The footprint the twin is read at (km).</summary>
    public const double FootprintKm = .2;
    /// <summary>The steering grid's spacing (km).</summary>
    public const double GridKm = 1;
    /// <summary>The path keeps its clearance this far either side of itself (km).</summary>
    public const double SwathKm = 2;
    /// <summary>The farthest the steering moves the path off the route (km).</summary>
    public const double SteerKm = 6;
    /// <summary>The steering's cost of a km of offset and of a km of change in it, in km of lift.</summary>
    public const double LateralCost = .15, TurnCost = .3;
    /// <summary>The smoothing window (s).</summary>
    public const double WindowSeconds = 3;
    /// <summary>The bank's cap (degrees).</summary>
    public const double MaxBankDeg = 30;
    /// <summary>The height's samples: along the track (km) and across it (km), and the margin added for the ground between
    /// them (km).</summary>
    public const double StationKm = .025, LateralStepKm = .1, MarginKm = .05;
    /// <summary>The dynamics: turns within TurnG and climbs within ClimbG g_eff, so their sum stays under the 3 g_eff the
    /// brief allows with room for the reparameterisation.</summary>
    public const double TurnG = 1.5, ClimbG = 1.5;

    /// <summary>Plan a flight along <paramref name="route"/> (latitude and longitude in degrees, the lake map's
    /// convention: q = (cos φ cos λ, cos φ sin λ, sin φ)) at <paramref name="cruiseKm"/> over the datum, at least
    /// <paramref name="clearanceKm"/> over the ground, lasting <paramref name="seconds"/>, sampled at
    /// <paramref name="sampleHz"/>.</summary>
    public static FlightPath Plan(HalogenWorld w, IReadOnlyList<(double LatDeg, double LonDeg)> route, double cruiseKm, double clearanceKm,
        double seconds, double sampleHz)
    {
        if (route.Count < 2) throw new ArgumentException("A route needs two waypoints or more.", nameof(route));
        if (!(seconds > 0) || !(sampleHz > 0)) throw new ArgumentOutOfRangeException(nameof(seconds), "The flight needs a length and a sample rate.");
        double R = w.RadiusKm, fp = FootprintKm / R;
        var qs = route.Select(p => Dir(p.LatDeg, p.LonDeg)).ToArray();
        var plane = new Plane(qs.Aggregate(default(D3), (a, b) => a + b).Normalized, R);
        var lakes = HalogenLakes.Of(w);
        // the ground: the twin's rock, or the lake's surface over it (liquid or frost, as the shader reads the map)
        double Twin(V2 p)
        {
            var q = plane.Q(p);
            var level = HalogenLakes.LevelAt(lakes, q);
            var rock = HalogenTerrain.HeightKm(w, q, fp);
            return double.IsNaN(level) ? rock : Math.Max(rock, level);
        }

        // 1. the route's spline, densely, and its stations
        var dense = CatmullRom(qs.Select(plane.Xy).ToArray());
        var cum = new double[dense.Length];
        for (var i = 1; i < dense.Length; i++) cum[i] = cum[i - 1] + (dense[i] - dense[i - 1]).Length;
        var L = cum[^1];
        if (!(L > 0)) throw new ArgumentException("The route has no length.", nameof(route));
        var ns = Math.Max(3, (int)Math.Ceiling(L / StationKm) + 1);
        var ds = L / (ns - 1);
        V2 Base(double s)
        {
            s = Math.Clamp(s, 0, L);
            int lo = 0, hi = cum.Length - 1;
            while (hi - lo > 1) { var m = (lo + hi) / 2; if (cum[m] <= s) lo = m; else hi = m; }
            var f = cum[hi] > cum[lo] ? (s - cum[lo]) / (cum[hi] - cum[lo]) : 0;
            return dense[lo] + (dense[hi] - dense[lo]) * f;
        }
        V2 Left(double s) { var h = Math.Min(ds, L / 4); var t = (Base(s + h) - Base(s - h)).Normalized; return new V2(-t.Y, t.X); }

        double v0 = L * 1000 / seconds;                                   // m/s, for the dynamics' budgets
        double gEff = w.Gravity - v0 * v0 / ((R + cruiseKm) * 1000);
        if (!(gEff > 0)) throw new ArgumentOutOfRangeException(nameof(seconds), $"At {v0:0} m/s the flight is in orbit.");

        // 2. steering on the 1 km grid
        var nc = Math.Max(2, (int)Math.Round(L / GridKm) + 1);
        int nu = (int)Math.Round(SteerKm + SwathKm), no = (int)Math.Round(SteerKm);
        var grid = new double[nc, 2 * nu + 1];
        Parallel.For(0, nc, i =>
        {
            var s = L * i / (nc - 1); var b = Base(s); var n = Left(s);
            for (var u = -nu; u <= nu; u++) grid[i, u + nu] = Twin(b + n * (u * GridKm));
        });
        var cost = new double[nc, 2 * no + 1]; var from = new int[nc, 2 * no + 1];
        double Node(int i, int o)
        {
            var z = double.MinValue;
            for (var j = Math.Max(0, i - 1); j <= Math.Min(nc - 1, i + 1); j++)
                for (var u = o - (int)SwathKm; u <= o + (int)SwathKm; u++) z = Math.Max(z, grid[j, u + nu]);
            return Math.Max(0, z + clearanceKm - cruiseKm) + LateralCost * Math.Abs(o) * GridKm;
        }
        for (var o = -no; o <= no; o++) cost[0, o + no] = Node(0, o);
        for (var i = 1; i < nc; i++)
            for (var o = -no; o <= no; o++)
            {
                double best = double.MaxValue; var arg = o;
                for (var p = Math.Max(-no, o - 1); p <= Math.Min(no, o + 1); p++)
                {
                    var c = cost[i - 1, p + no] + TurnCost * Math.Abs(o - p) * GridKm;
                    if (c < best) { best = c; arg = p; }
                }
                cost[i, o + no] = best + Node(i, o); from[i, o + no] = arg;
            }
        var offs = new double[nc];
        {
            int o = 0; var best = double.MaxValue;
            for (var k = -no; k <= no; k++) if (cost[nc - 1, k + no] < best || (cost[nc - 1, k + no] == best && Math.Abs(k) < Math.Abs(o))) { best = cost[nc - 1, k + no]; o = k; }
            for (var i = nc - 1; i >= 0; i--) { offs[i] = o * GridKm; if (i > 0) o = from[i, o + no]; }
        }
        double Offset(double s) { var x = s / L * (nc - 1); var i = Math.Clamp((int)Math.Floor(x), 0, nc - 2); var f = x - i; return offs[i] + (offs[i + 1] - offs[i]) * f; }

        // 3. the offset track, smoothed: at least the 3-second window, wider until the turns are within budget
        var raw = new V2[ns]; var planned = new double[ns];
        for (var k = 0; k < ns; k++) { var s = k * ds; planned[k] = Offset(s); raw[k] = Base(s) + Left(s) * planned[k]; }
        var sigma = WindowSeconds / 2 * v0 / 1000 / ds;                    // stations
        var aTurn = TurnG * gEff;
        V2[] track;
        while (true)
        {
            track = Gauss(raw, sigma);
            var peak = 0.0;
            for (var k = 1; k < ns - 1; k++) peak = Math.Max(peak, Curvature(track, k, ds) / 1000 * v0 * v0);
            if (peak <= aTurn || sigma * ds * 1000 / v0 > 60) break;
            sigma *= 1.25;
        }
        var tangent = new V2[ns]; var normal = new V2[ns];
        for (var k = 0; k < ns; k++)
        {
            var t = (track[Math.Min(ns - 1, k + 1)] - track[Math.Max(0, k - 1)]).Normalized;
            tangent[k] = t; normal[k] = new V2(-t.Y, t.X);
        }

        // 4. the height: the twin's highest ground across the swath plus the clearance, never under the cruise
        var reach = SwathKm + .3;
        var nl = (int)Math.Ceiling(reach / LateralStepKm);
        var floor = new double[ns];
        Parallel.For(0, ns, k =>
        {
            var z = double.MinValue;
            for (var u = -nl; u <= nl; u++) z = Math.Max(z, Twin(track[k] + normal[k] * (u * LateralStepKm)));
            floor[k] = Math.Max(cruiseKm, z + clearanceKm + MarginKm);
        });
        var hw = Math.Max(1, (int)Math.Round(WindowSeconds / 2 * v0 / 1000 / ds));
        var widened = new double[ns];
        for (var k = 0; k < ns; k++) { var z = double.MinValue; for (var j = Math.Max(0, k - hw); j <= Math.Min(ns - 1, k + hw); j++) z = Math.Max(z, floor[j]); widened[k] = z; }
        var A = ClimbG * gEff / (v0 * v0) * 1000 / 2;                       // per km: z'' within ±2A km⁻¹
        var sup = new double[ns];
        Parallel.For(0, ns, k => { var z = double.MinValue; for (var j = 0; j < ns; j++) { var d = (k - j) * ds; z = Math.Max(z, widened[j] - A / 2 * d * d); } sup[k] = z; });
        var env = new double[ns];
        Parallel.For(0, ns, k => { var z = double.MaxValue; for (var j = 0; j < ns; j++) { var d = (k - j) * ds; z = Math.Min(z, sup[j] + A * d * d); } env[k] = z; });
        var height = new double[ns];
        for (var k = 0; k < ns; k++)
        {
            double s = 0; var n = 0;
            for (var j = k - hw; j <= k + hw; j++) { s += env[Math.Clamp(j, 0, ns - 1)]; n++; }
            height[k] = s / n;
        }

        // 5. the path in 3-D, splined, and its length
        var sx = new Spline(track.Select(p => p.X).ToArray(), ds);
        var sy = new Spline(track.Select(p => p.Y).ToArray(), ds);
        var sz = new Spline(height, ds);
        D3 Pos(double s) => plane.Q(new V2(sx.Value(s), sy.Value(s))) * (1 + sz.Value(s) / R);
        double Speed(double s) { const double e = 1e-4; return (Pos(s + e) - Pos(s - e)).Length / (2 * e); }   // radii per km of s
        var fine = (ns - 1) * 8;
        var arc = new double[fine + 1]; var rate = new double[fine + 1];
        var h8 = L / fine;
        for (var j = 0; j <= fine; j++) rate[j] = Speed(j * h8);
        for (var j = 1; j <= fine; j++)
        {
            // Simpson on the half step
            var mid = Speed((j - .5) * h8);
            arc[j] = arc[j - 1] + h8 / 6 * (rate[j - 1] + 4 * mid + rate[j]);
        }
        var total = arc[^1];
        var speed = total * R * 1000 / seconds;
        double SAt(double a)
        {
            int lo = 0, hi = fine;
            while (hi - lo > 1) { var m = (lo + hi) / 2; if (arc[m] <= a) lo = m; else hi = m; }
            // invert the cubic Hermite of arc over [lo, hi] (values and slopes known) by Newton
            double a0 = arc[lo], a1 = arc[hi], m0 = rate[lo] * h8, m1 = rate[hi] * h8, u = a1 > a0 ? (a - a0) / (a1 - a0) : 0;
            for (var it = 0; it < 8; it++)
            {
                double u2 = u * u, u3 = u2 * u;
                var f = (2 * u3 - 3 * u2 + 1) * a0 + (u3 - 2 * u2 + u) * m0 + (-2 * u3 + 3 * u2) * a1 + (u3 - u2) * m1 - a;
                var df = (6 * u2 - 6 * u) * a0 + (3 * u2 - 4 * u + 1) * m0 + (-6 * u2 + 6 * u) * a1 + (3 * u2 - 2 * u) * m1;
                if (df <= 0) break;
                u = Math.Clamp(u - f / df, 0, 1);
            }
            return (lo + u) * h8;
        }

        // 6. samples, forward, and the bank
        var count = (int)Math.Round(seconds * sampleHz) + 1;
        var sOf = new double[count]; var bank = new double[count];
        for (var k = 0; k < count; k++)
        {
            var t = Math.Min(k / sampleHz, seconds);
            var s = SAt(total * t / seconds); sOf[k] = s;
            double x1 = sx.D1(s), y1 = sy.D1(s), x2 = sx.D2(s), y2 = sy.D2(s);
            var kappa = (x1 * y2 - y1 * x2) / Math.Pow(x1 * x1 + y1 * y1, 1.5) / 1000;      // per m, + turning left
            var g = w.Gravity - speed * speed / ((R + sz.Value(s)) * 1000);
            bank[k] = Math.Atan(speed * speed * kappa / g);
        }
        var bw = Math.Max(1, (int)Math.Round(WindowSeconds / 2 * sampleHz));
        var cap = MaxBankDeg * Math.PI / 180;
        var samples = new FlightSample[count]; var offsetOut = new double[count];
        for (var k = 0; k < count; k++)
        {
            double b = 0; var n = 0;
            for (var j = k - bw; j <= k + bw; j++) { b += bank[Math.Clamp(j, 0, count - 1)]; n++; }
            var phi = Math.Clamp(b / n, -cap, cap);
            var s = sOf[k]; var p = Pos(s);
            const double e = 1e-5;
            var f = (Pos(s + e) - Pos(s - e)).Normalized;
            var up0 = (p.Normalized - f * D3.Dot(p.Normalized, f)).Normalized;
            var left = D3.Cross(up0, f);
            var up = (up0 * Math.Cos(phi) + left * Math.Sin(phi)).Normalized;
            samples[k] = new FlightSample(Math.Min(k / sampleHz, seconds), p, f, up);
            var st = Math.Clamp(s / ds, 0, ns - 1);
            offsetOut[k] = planned[(int)Math.Round(st)];
        }
        return new FlightPath(w, samples, sampleHz, speed, offsetOut);
    }

    static D3 Dir(double latDeg, double lonDeg)
    {
        double a = latDeg * Math.PI / 180, b = lonDeg * Math.PI / 180;
        return new D3(Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a));
    }

    internal readonly record struct V2(double X, double Y)
    {
        public static V2 operator +(V2 a, V2 b) => new(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new(a.X - b.X, a.Y - b.Y);
        public static V2 operator *(V2 a, double s) => new(a.X * s, a.Y * s);
        public double Length => Math.Sqrt(X * X + Y * Y);
        public V2 Normalized => Length > 0 ? this * (1 / Length) : new(1, 0);
    }

    /// <summary>The gnomonic plane about a centre direction: km east and north of it, great circles as straight lines.</summary>
    sealed class Plane
    {
        readonly D3 _c, _e, _n; readonly double _r;
        public Plane(D3 c, double radiusKm)
        {
            _c = c; _r = radiusKm;
            _e = D3.Cross(Math.Abs(c.Z) < .99 ? new D3(0, 0, 1) : new D3(1, 0, 0), c).Normalized;
            _n = D3.Cross(c, _e);
        }
        public V2 Xy(D3 q) { var z = D3.Dot(q, _c); return new V2(_r * D3.Dot(q, _e) / z, _r * D3.Dot(q, _n) / z); }
        public D3 Q(V2 p) => (_c + _e * (p.X / _r) + _n * (p.Y / _r)).Normalized;
    }

    /// <summary>A centripetal Catmull–Rom spline through the points, 2000 samples a span, the ends continued straight.</summary>
    static V2[] CatmullRom(V2[] p)
    {
        var n = p.Length;
        var pts = new V2[n + 2];
        for (var i = 0; i < n; i++) pts[i + 1] = p[i];
        pts[0] = p[0] * 2 - p[1]; pts[n + 1] = p[n - 1] * 2 - p[n - 2];
        const int per = 2000;
        var o = new List<V2>((n - 1) * per + 1);
        for (var i = 1; i < n; i++)
        {
            V2 p0 = pts[i - 1], p1 = pts[i], p2 = pts[i + 1], p3 = pts[i + 2];
            double t0 = 0, t1 = t0 + Math.Sqrt((p1 - p0).Length), t2 = t1 + Math.Sqrt((p2 - p1).Length), t3 = t2 + Math.Sqrt((p3 - p2).Length);
            for (var k = 0; k < per; k++)
            {
                var t = t1 + (t2 - t1) * k / per;
                V2 L(V2 a, V2 b, double ta, double tb) => tb > ta ? a * ((tb - t) / (tb - ta)) + b * ((t - ta) / (tb - ta)) : a;
                V2 a1 = L(p0, p1, t0, t1), a2 = L(p1, p2, t1, t2), a3 = L(p2, p3, t2, t3);
                V2 b1 = L(a1, a2, t0, t2), b2 = L(a2, a3, t1, t3);
                o.Add(L(b1, b2, t1, t2));
            }
        }
        o.Add(p[n - 1]);
        return [.. o];
    }

    /// <summary>A Gaussian of σ stations over a track, the ends continued by odd reflection (which keeps an end's point
    /// and its direction).</summary>
    static V2[] Gauss(V2[] x, double sigma)
    {
        var n = x.Length; var r = (int)Math.Ceiling(3 * sigma);
        var w = new double[r + 1]; double sum = 0;
        for (var i = 0; i <= r; i++) { w[i] = Math.Exp(-.5 * i * i / (sigma * sigma)); sum += i == 0 ? w[i] : 2 * w[i]; }
        V2 At(int i)
        {
            if (i < 0) return x[0] * 2 - At(-i);
            if (i >= n) return x[n - 1] * 2 - At(2 * (n - 1) - i);
            return x[i];
        }
        var o = new V2[n];
        Parallel.For(0, n, k =>
        {
            var a = x[k] * w[0];
            for (var i = 1; i <= r; i++) a = a + (At(k - i) + At(k + i)) * w[i];
            o[k] = a * (1 / sum);
        });
        return o;
    }

    /// <summary>The unsigned curvature (per km) of a track sampled every ds km, at station k.</summary>
    static double Curvature(V2[] t, int k, double ds)
    {
        var d1 = (t[k + 1] - t[k - 1]) * (1 / (2 * ds));
        var d2 = (t[k + 1] - t[k] * 2 + t[k - 1]) * (1 / (ds * ds));
        return Math.Abs(d1.X * d2.Y - d1.Y * d2.X) / Math.Pow(d1.X * d1.X + d1.Y * d1.Y, 1.5);
    }

    /// <summary>A natural cubic spline on uniform knots, value and two derivatives.</summary>
    sealed class Spline
    {
        readonly double[] _y, _m; readonly double _h;
        public Spline(double[] y, double h)
        {
            _y = y; _h = h; var n = y.Length; _m = new double[n];
            if (n < 3) return;
            // tridiagonal: m[i-1] + 4 m[i] + m[i+1] = 6 (y[i+1] − 2y[i] + y[i-1]) / h², m[0] = m[n-1] = 0
            var c = new double[n]; var d = new double[n];
            for (var i = 1; i < n - 1; i++)
            {
                var rhs = 6 * (y[i + 1] - 2 * y[i] + y[i - 1]) / (h * h);
                var den = 4 - (i > 1 ? c[i - 1] : 0);
                c[i] = 1 / den;
                d[i] = (rhs - (i > 1 ? d[i - 1] : 0)) / den;
            }
            for (var i = n - 2; i >= 1; i--) _m[i] = d[i] - c[i] * _m[i + 1];
        }
        (int I, double U) Seg(double s)
        {
            var x = s / _h; var i = Math.Clamp((int)Math.Floor(x), 0, _y.Length - 2);
            return (i, x - i);
        }
        public double Value(double s)
        {
            var (i, u) = Seg(s); double a = 1 - u, h2 = _h * _h;
            return a * _y[i] + u * _y[i + 1] + h2 / 6 * ((a * a * a - a) * _m[i] + (u * u * u - u) * _m[i + 1]);
        }
        public double D1(double s)
        {
            var (i, u) = Seg(s); var a = 1 - u;
            return (_y[i + 1] - _y[i]) / _h + _h / 6 * (-(3 * a * a - 1) * _m[i] + (3 * u * u - 1) * _m[i + 1]);
        }
        public double D2(double s) { var (i, u) = Seg(s); return (1 - u) * _m[i] + u * _m[i + 1]; }
    }
}
