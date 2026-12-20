using System.Numerics;
using Mograph.Controls.Animation;
using Mograph.Controls.Imaging;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>TEMPORARY (Task 8): the flight's two shots, their stills and a preview. Deleted before the report.</summary>
public class Task8Film(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();
    static double R => W.RadiusKm;
    const string Dir = "/private/tmp/claude-501/s/841480288389/scratchpad/t8/";
    const double Fov = 50, ShotSeconds = 120;

    static D3 Q(double latDeg, double lonDeg) { double a = latDeg * Math.PI / 180, b = lonDeg * Math.PI / 180; return new D3(Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a)); }
    static (D3 C, D3 E, D3 N) Frame(double lat, double lon) { var c = Q(lat, lon); var e = D3.Cross(new D3(0, 0, 1), c).Normalized; return (c, e, D3.Cross(c, e)); }
    static D3 GridQ((D3 C, D3 E, D3 N) f, double x, double y) => (f.C + f.E * (x / R) + f.N * (y / R)).Normalized;
    static (double, double) LL(D3 q) => (Math.Asin(q.Z) * 180 / Math.PI, (Math.Atan2(q.Y, q.X) * 180 / Math.PI + 360) % 360);
    /// <summary>A direction az degrees from north toward east and el degrees up, in the local frame at q.</summary>
    static D3 Sky(D3 q, D3 nGrid, double azDeg, double elDeg)
    {
        var n = (nGrid - q * D3.Dot(nGrid, q)).Normalized; var e = D3.Cross(n, q).Normalized;
        double az = azDeg * Math.PI / 180, el = elDeg * Math.PI / 180;
        return (n * Math.Cos(az) + e * Math.Sin(az)) * Math.Cos(el) + q * Math.Sin(el);
    }

    internal sealed record Shot(string Name, FlightPath Path, D3 ToStar, double Start);

    internal static Shot[] Shots()
    {
        var f1 = Frame(-13.18, 7.89);
        var r1 = new[] { (-50.0, -20.0), (-35, -24), (-20, -22), (-5, -24), (15, -26) }.Select(p => LL(GridQ(f1, p.Item1, p.Item2))).ToArray();
        var p1 = HalogenFlight.Plan(W, r1, 17, .3, ShotSeconds, 20);
        var crest = GridQ(f1, 15, -26);
        var s1 = Sky(crest, f1.N, 90, 2.0);
        var f2 = Frame(43.22, 173.39);
        var r2 = new[] { (-15.0, 5.0), (-2, -12), (10, -28), (22, -42) }.Select(p => LL(GridQ(f2, p.Item1, p.Item2))).ToArray();
        var p2 = HalogenFlight.Plan(W, r2, 17, .3, ShotSeconds, 20);
        var mid = GridQ(f2, 4, -20);
        var s2 = Sky(mid, f2.N, 142 + 90, 35);
        return [new("lake-ridge", p1, s1, 0), new("high-basin", p2, s2, ShotSeconds)];
    }

    static (HeadlessScene Scene, MeshLayer Planet) Build(bool pools)
    {
        var (scene, p) = HalogenDeterminismTests.Scene(0, 1.5);
        p.Params().First(x => x.Id == "pools").Set(pools ? 1.0 : 0.0);
        scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(3100);
        return (scene, scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Planet"));
    }

    static KerrCamera CameraAt(SceneAnimation a, double t) =>
        new(new Vec3(a["cam.x"].Curve.Evaluate(t), a["cam.y"].Curve.Evaluate(t), a["cam.z"].Curve.Evaluate(t)),
            a["cam.yaw"].Curve.Evaluate(t), a["cam.pitch"].Curve.Evaluate(t), a["cam.roll"].Curve.Evaluate(t), a["cam.fov"].Curve.Evaluate(t));

    static (SceneAnimation Anim, Shot[] Shots) Film(MeshLayer planet)
    {
        var shots = Shots();
        var anim = new SceneAnimation();
        foreach (var s in shots) s.Path.KeyCamera(anim, planet, Fov, s.Start);
        return (anim, shots);
    }

    static Shot ShotAt(Shot[] shots, double t) => shots.Last(s => t >= s.Start - 1e-9);

    [Fact]
    public void Film_Plan()
    {
        foreach (var s in Shots())
        {
            var p = s.Path;
            double lo = double.MaxValue, hi = 0;
            foreach (var x in p.Samples) { var a = (x.Position.Length - 1) * R; lo = Math.Min(lo, a); hi = Math.Max(hi, a); }
            log.WriteLine($"{s.Name}: film {s.Start:0}–{s.Start + p.Seconds:0} s, {p.SpeedMs:0.0} m/s, altitude {lo:0.000}–{hi:0.000} km; start {LL(p.Samples[0].Position.Normalized)}, end {LL(p.Samples[^1].Position.Normalized)}");
            var star = s.ToStar;
            for (var t = 0.0; t <= p.Seconds + 1e-9; t += 4)
            {
                var x = p.At(t); var up = x.Position.Normalized;
                var el = Math.Asin(D3.Dot(star, up)) * 180 / Math.PI;
                var off = Math.Acos(Math.Clamp(D3.Dot(star, x.Forward), -1, 1)) * 180 / Math.PI;
                log.WriteLine($"  t {s.Start + t,5:0} alt {(x.Position.Length - 1) * R:0.000} star el {el:+0.00;-0.00}° {off:0.0}° off the view; clearance to the star {Task8Scratch.Clearance(W, x.Position, star) * 180 / Math.PI:+0.00;-0.00}°");
            }
        }
    }

    [Fact]
    public async Task Film_Render()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var spec = Environment.GetEnvironmentVariable("FILM") ?? "";
        if (spec == "") return;
        var parts = spec.Split(':');
        if (parts[0] == "t5")
        {
            var (t5, _) = HalogenDeterminismTests.T5Pose();
            using var r5 = new FrameRenderer();
            var sw5 = System.Diagnostics.Stopwatch.StartNew();
            var f5 = await r5.RenderAsync(t5, new FrameSettings(1920, 1080, Final: true, Numerical: false));
            File.WriteAllBytes(parts[1], PngWriter.Encode(f5.Bgra, f5.Width, f5.Height));
            File.AppendAllText(Dir + "gpu-log.txt", $"{DateTime.Now:HH:mm:ss} {parts[1]} T5 1920x1080: {f5.Summary} ({sw5.Elapsed.TotalSeconds:0.0} s wall)\n");
            return;
        }
        var (scene, planet) = Build(Environment.GetEnvironmentVariable("FILM_POOLS") != "0");
        var (anim, shots) = Film(planet);
        using var r = new FrameRenderer();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (parts[0] == "still")
        {
            // still:name:t[:w:h]
            var t = double.Parse(parts[2]);
            int w = parts.Length > 3 ? int.Parse(parts[3]) : 1280, h = parts.Length > 4 ? int.Parse(parts[4]) : 720;
            scene.Camera = CameraAt(anim, t);
            HalogenDeterminismTests.PlaceStar(scene, scene.Camera.Position, ShotAt(shots, t).ToStar, 3100);
            var f = await r.RenderAsync(scene, new FrameSettings(w, h, Final: true, Numerical: false));
            var outp = parts[1].StartsWith('/') ? parts[1] : $"/Users/john/mograph-dotnet/reports/stills/task8-{parts[1]}.png";
            File.WriteAllBytes(outp, PngWriter.Encode(f.Bgra, f.Width, f.Height));
            log.WriteLine($"{outp} t={t}: {f.Summary} ({sw.Elapsed.TotalSeconds:0.0} s wall)");
            File.AppendAllText(Dir + "gpu-log.txt", $"{DateTime.Now:HH:mm:ss} {outp} t={t} {w}x{h}: {f.Summary} ({sw.Elapsed.TotalSeconds:0.0} s wall)\n");
        }
        else
        {
            // preview:from:to (frame numbers at 10 fps), smoothed exposure across consecutive frames, reset at each cut
            int a = int.Parse(parts[1]), b = int.Parse(parts[2]);
            r.Smoothing = new ExposureSmoother();
            Shot? last = null;
            for (var k = a; k < b; k++)
            {
                var t = k / 10.0;
                var shot = ShotAt(shots, t);
                if (!ReferenceEquals(shot, last)) { r.Smoothing.Reset(); last = shot; }
                // warm the smoother on the chunk's first frame from the previous frame (chunks join without a jump)
                if (k == a && k > 0 && ReferenceEquals(ShotAt(shots, (k - 1) / 10.0), shot))
                {
                    scene.Time = (k - 1) / 10.0; scene.Camera = CameraAt(anim, scene.Time);
                    HalogenDeterminismTests.PlaceStar(scene, scene.Camera.Position, shot.ToStar, 3100);
                    await r.RenderAsync(scene, new FrameSettings(320, 240, Final: true, Numerical: false));
                }
                scene.Time = t; scene.Camera = CameraAt(anim, t);
                HalogenDeterminismTests.PlaceStar(scene, scene.Camera.Position, shot.ToStar, 3100);
                var f = await r.RenderAsync(scene, new FrameSettings(320, 240, Final: true, Numerical: false));
                File.WriteAllBytes($"{Dir}preview/f{k:0000}.png", PngWriter.Encode(f.Bgra, f.Width, f.Height));
                File.AppendAllText(Dir + "preview-log.txt", $"{k} {f.Summary}\n");
            }
            log.WriteLine($"preview frames {a}–{b - 1}: {sw.Elapsed.TotalSeconds:0.0} s wall");
            File.AppendAllText(Dir + "gpu-log.txt", $"{DateTime.Now:HH:mm:ss} preview {a}-{b - 1}: {sw.Elapsed.TotalSeconds:0.0} s wall\n");
        }
    }
}
