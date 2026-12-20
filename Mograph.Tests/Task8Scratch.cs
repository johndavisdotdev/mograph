using System.Diagnostics;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>TEMPORARY exploration harness for Task 8 (removed before the report).</summary>
public class Task8Scratch(ITestOutputHelper log)
{
    const string Dir = "/private/tmp/claude-501/s/841480288389/scratchpad/t8/";

    [Fact]
    public void Scratch_DumpMap()
    {
        var w = new HalogenWorld();
        HalogenTerrain.HeightKm(w, new D3(0,0,1), .2/3390);
        var sw = Stopwatch.StartNew();
        var q = new D3(.3, .4, .5).Normalized; double s = 0;
        for (var i = 0; i < 2000; i++) s += HalogenTerrain.HeightKm(w, (q + new D3(i * 1e-5, 0, 0)).Normalized, .2 / 3390);
        log.WriteLine($"HeightKm fp200m: {sw.Elapsed.TotalMilliseconds / 2000 * 1000:0.0} us each ({s:0})");
        sw.Restart();
        for (var i = 0; i < 2000; i++) s += HalogenTerrain.BaseHeightKm(w, (q + new D3(i * 1e-5, 0, 0)).Normalized, .2 / 3390);
        log.WriteLine($"Base fp200m: {sw.Elapsed.TotalMilliseconds / 2000 * 1000:0.0} us each ({s:0})");
        sw.Restart();
        var m = HalogenLakes.Of(w);
        log.WriteLine($"map {sw.Elapsed.TotalSeconds:0.0} s");
        void Dump(string n, float[] a) { var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); File.WriteAllBytes(Dir + n, b); }
        Dump("level.f32", m.Level); Dump("spill.f32", m.Spill); Dump("depth.f32", m.Depth);
        Dump("pool.f32", HalogenPool.Of(m));
    }

    static D3 Q(double latDeg, double lonDeg) { double a = latDeg * Math.PI / 180, b = lonDeg * Math.PI / 180; return new D3(Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a)); }

    /// <summary>Heights on a local east/north grid (gnomonic about the centre), every step km out to half km, fp 200 m.</summary>
    static void Grid(string name, double lat, double lon, double half, double step)
    {
        var w = new HalogenWorld(); double R = w.RadiusKm;
        var c = Q(lat, lon); var e = D3.Cross(new D3(0, 0, 1), c).Normalized; var n = D3.Cross(c, e);
        var k = (int)Math.Round(2 * half / step) + 1;
        var a = new float[k * k];
        Parallel.For(0, k, j => { for (var i = 0; i < k; i++) { var x = -half + i * step; var y = -half + j * step; a[j * k + i] = (float)HalogenTerrain.HeightKm(w, (c + e * (x / R) + n * (y / R)).Normalized, .2 / R); } });
        var b = new byte[a.Length * 4]; Buffer.BlockCopy(a, 0, b, 0, b.Length); File.WriteAllBytes(Dir + name, b);
    }

    [Fact]
    public void Scratch_Grids()
    {
        Grid("basin1331.f32", 43.22, 173.39, 50, .5);
    }

    static float LevelAt(HalogenLakes.Map m, D3 q)
    {
        int wid = m.Width, hgt = m.Height;
        double lat = Math.Asin(Math.Clamp(q.Z, -1, 1)), lon = Math.Atan2(q.Y, q.X); if (lon < 0) lon += 2 * Math.PI;
        double x = lon * (wid / (2 * Math.PI)) - .5, y = (lat + Math.PI / 2) * (hgt / Math.PI) - .5;
        double xf = Math.Floor(x), yf = Math.Floor(y), fx = x - xf, fy = y - yf;
        int i0 = (((int)xf % wid) + wid) % wid, i1 = (i0 + 1) % wid, j0 = Math.Clamp((int)yf, 0, hgt - 1), j1 = Math.Clamp((int)yf + 1, 0, hgt - 1);
        float[] v = [m.Level[j0 * wid + i0], m.Level[j0 * wid + i1], m.Level[j1 * wid + i0], m.Level[j1 * wid + i1]];
        double[] w = [(1 - fx) * (1 - fy), fx * (1 - fy), (1 - fx) * fy, fx * fy];
        double sum = 0, ws = 0;
        for (var k = 0; k < 4; k++) if (!float.IsNaN(v[k])) { sum += w[k] * v[k]; ws += w[k]; }
        return ws > 0 ? (float)(sum / ws) : float.NaN;
    }

    static bool Sphere(D3 o, D3 d, double r, out double t0, out double t1)
    {
        var b = D3.Dot(o, d); var c = D3.Dot(o, o) - r * r; var disc = b * b - c;
        t0 = t1 = 0; if (disc < 0) return false; var sq = Math.Sqrt(disc); t0 = -b - sq; t1 = -b + sq; return true;
    }

    [Fact]
    public void Scratch_T5Rays()
    {
        var (scene, _) = HalogenDeterminismTests.T5Pose();
        var w = new HalogenWorld(); double R = w.RadiusKm; var m = HalogenLakes.Of(w);
        var cam = scene.Camera;
        double objR = Mograph.Controls.Layers.MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());
        var o = new D3(cam.Position.X, cam.Position.Y, cam.Position.Z) * (1 / (4 * objR));
        var (f, rt, up) = KerrMath.Basis(cam);
        const int Wd = 1920, Ht = 1080; var tanY = Math.Tan(cam.Fov * Math.PI / 360); var pix = 2 * tanY / Ht;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"camera alt {(o.Length - 1) * R:0.000} km");
        foreach (var y in new[] { 260, 275, 290, 305, 320, 335, 350 })
        foreach (var x in new[] { 10, 30, 60, 90, 120, 150, 175, 200, 260 })
        {
            double sx = ((x + .5) / Wd * 2 - 1) * tanY * Wd / Ht, sy = (1 - (y + .5) / Ht * 2) * tanY;
            var dv = new D3(f.X + sx * rt.X + sy * up.X, f.Y + sx * rt.Y + sy * up.Y, f.Z + sx * rt.Z + sy * up.Z).Normalized;
            // march (radii)
            double t = 0, hitT = double.NaN;
            double Clear(double tt) { var p = o + dv * tt; var r = p.Length; return (r - 1) * R - HalogenTerrain.HeightKm(w, p * (1 / r), Math.Max(pix * tt, 1e-9)); }
            var g = Clear(0);
            while (t < .2)
            {
                var step = Math.Max(g / 3 / R, pix * t * .5); step = Math.Max(step, 1e-7);
                var tn = t + step; var gn = Clear(tn);
                if (gn <= 0) { double a = t, b = tn; for (var i = 0; i < 40; i++) { var mm = (a + b) / 2; if (Clear(mm) > 0) a = mm; else b = mm; } hitT = a; break; }
                t = tn; g = gn;
            }
            var hp = o + dv * hitT; var hq = hp.Normalized;
            var hh = HalogenTerrain.HeightKm(w, hq, pix * hitT);
            var lvHit = LevelAt(m, hq);
            var tLow = -D3.Dot(o, dv); var lq = (o + dv * tLow).Normalized; var lvLow = LevelAt(m, lq);
            string Cross(float lv) { if (float.IsNaN(lv)) return "-"; if (!Sphere(o, dv, 1 + lv / R, out var w0, out _)) return "nocross"; var cq = (o + dv * w0).Normalized; var le = LevelAt(m, cq); return $"w0 {w0 * R:0.00}km lvAt {le:0.000}"; }
            sb.AppendLine($"px {x,4},{y,4}: hit {hitT * R:0.00} km h {hh:0.000} lvHit {lvHit:0.000} [{Cross(lvHit)}] | low {tLow * R:0.0} lvLow {lvLow:0.000} [{Cross(lvLow)}]");
        }
        File.WriteAllText(Dir + "t5rays.txt", sb.ToString());
    }

    internal static D3 GridQ(double x, double y)
    {
        var w = new HalogenWorld(); double R = w.RadiusKm;
        var gc = (Environment.GetEnvironmentVariable("GRIDC") ?? "-13.18,7.89").Split(',').Select(double.Parse).ToArray();
        var c = Q(gc[0], gc[1]); var e = D3.Cross(new D3(0, 0, 1), c).Normalized; var n = D3.Cross(c, e);
        return (c + e * (x / R) + n * (y / R)).Normalized;
    }
    internal static (double Lat, double Lon) GridLL(double x, double y) { var q = GridQ(x, y); return (Math.Asin(q.Z) * 180 / Math.PI, (Math.Atan2(q.Y, q.X) * 180 / Math.PI + 360) % 360); }
    /// <summary>The smallest angular clearance (rad) of the terrain under the line from p along dir.</summary>
    internal static double Clearance(HalogenWorld w, D3 p, D3 dir)
    {
        double R = w.RadiusKm, best = 1e9;
        for (var k = 0; k < 600; k++)
        {
            var t = .05 * Math.Pow(1.012, k);  // km, out to ~65,000? capped below
            if (t > 400) break;
            var x = p + dir * (t / R); var r = x.Length;
            var c = ((r - 1) * R - HalogenTerrain.HeightKm(w, x * (1 / r), Math.Max(.2, t * 5e-4) / R)) / t;
            best = Math.Min(best, c);
        }
        return best;
    }

    [Fact]
    public void Scratch_Shot1()
    {
        var w = new HalogenWorld(); double R = w.RadiusKm;
        var spec = (Environment.GetEnvironmentVariable("SHOT") ?? "15,-36;14.5,-27;11,-19;4,-13|60|14.5,-27").Split('|');
        var route = spec[0].Split(';').Select(t => t.Split(',').Select(double.Parse).ToArray()).Select(a => GridLL(a[0], a[1])).ToArray();
        var secs = double.Parse(spec[1]);
        var cxy = spec[2].Split(',').Select(double.Parse).ToArray();
        var path = HalogenFlight.Plan(w, route, 17, .3, secs, 10);
        var crest = GridQ(cxy[0], cxy[1]); var e = D3.Cross(new D3(0, 0, 1), GridQ(0, 0)).Normalized; var nn = D3.Cross(GridQ(0, 0), e);
        var north = (nn - crest * D3.Dot(nn, crest)).Normalized;
        var east0 = D3.Cross(north, crest).Normalized;   // north × up = east
        var az = double.Parse(Environment.GetEnvironmentVariable("SHOTAZ") ?? "0") * Math.PI / 180;   // from north toward east
        north = (north * Math.Cos(az) + east0 * Math.Sin(az)).Normalized;
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"speed {path.SpeedMs:0.0} m/s");
        foreach (var s in path.Samples.Where((_, k) => k % 40 == 0))
        {
            var alt = (s.Position.Length - 1) * R; var h = HalogenTerrain.HeightKm(w, s.Position.Normalized, .2 / R);
            var pitch = Math.Asin(D3.Dot(s.Forward, s.Position.Normalized)) * 180 / Math.PI;
            var line = $"t {s.T,5:0.0} alt {alt:0.000} ground {h:0.000} pitch {pitch:+0.0;-0.0} off {path.OffsetKm[(int)Math.Round(s.T * 10)]:+0;-0}";
            foreach (var el in new[] { 0.0, 1, 2, 3 })
            {
                var dir = north * Math.Cos(el * Math.PI / 180) + crest * Math.Sin(el * Math.PI / 180);
                line += $" | el{el}: {Clearance(w, s.Position, dir) * 180 / Math.PI:+0.00;-0.00}";
            }
            sb.AppendLine(line);
        }
        File.WriteAllText(Dir + (Environment.GetEnvironmentVariable("SHOTOUT") ?? "shot1.txt"), sb.ToString());
    }
}
