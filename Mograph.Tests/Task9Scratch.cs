using System.Text;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>TEMPORARY (Task 9): route survey on the CPU twin. Kept out of the contract (FullyQualifiedName!~Task9) and
/// deleted before hand-off.</summary>
public class Task9Scratch(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();
    static double R => W.RadiusKm;
    const string Dir = "/private/tmp/claude-501/s/841480288389/scratchpad/t9/";

    internal static D3 Q(double latDeg, double lonDeg) { double a = latDeg * Math.PI / 180, b = lonDeg * Math.PI / 180; return new D3(Math.Cos(a) * Math.Cos(b), Math.Cos(a) * Math.Sin(b), Math.Sin(a)); }
    internal static (D3 C, D3 E, D3 N) Frame(double lat, double lon) { var c = Q(lat, lon); var e = D3.Cross(new D3(0, 0, 1), c).Normalized; return (c, e, D3.Cross(c, e)); }
    internal static D3 GridQ((D3 C, D3 E, D3 N) f, double x, double y) => (f.C + f.E * (x / R) + f.N * (y / R)).Normalized;
    internal static (double, double) LL(D3 q) => (Math.Asin(q.Z) * 180 / Math.PI, (Math.Atan2(q.Y, q.X) * 180 / Math.PI + 360) % 360);

    [Fact]
    public void Survey()
    {
        var spec = Environment.GetEnvironmentVariable("SURVEY");
        if (string.IsNullOrEmpty(spec)) return;
        // lat:lon:halfKm:stepKm
        var p = spec.Split(':').Select(double.Parse).ToArray();
        var f = Frame(p[0], p[1]); double half = p[2], step = p[3];
        var lakes = HalogenLakes.Of(W);
        var frost = HalogenAir.FrostLineKm(W);
        var sb = new StringBuilder();
        sb.AppendLine($"centre {p[0]},{p[1]} half {half} step {step}; frost {frost:0.00}. digits: height/3 km (0..8), '-' below 0, '=' below -4; lakes: 'L' liquid, 'F' frost, lowercase ~ lake level band");
        var csv = new StringBuilder("x,y,h,level\n");
        for (var y = half; y >= -half - 1e-9; y -= step)
        {
            sb.Append($"{y,6:0} ");
            for (var x = -half; x <= half + 1e-9; x += step)
            {
                var q = GridQ(f, x, y);
                var h = HalogenTerrain.HeightKm(W, q, step / 2 / R);
                var lv = HalogenLakes.LevelAt(lakes, q);
                csv.Append($"{x},{y},{h:0.000},{(double.IsNaN(lv) ? "" : lv.ToString("0.000"))}\n");
                char c;
                var cm = HalogenTerrain.MasksAt(W, q).Canyon;
                if (!double.IsNaN(lv) && lv > h) c = cm > .3 ? (lv > frost ? 'G' : 'R') : lv > frost ? 'F' : 'L';
                else if (cm > .5) c = h < 0 ? '=' : h < 9 ? 'c' : 'C';
                else if (h < -4) c = '=';
                else if (h < 0) c = '-';
                else c = (char)('0' + Math.Min(9, (int)(h / 3)));
                sb.Append(c);
            }
            sb.AppendLine();
        }
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Dir + $"survey-{p[0]}_{p[1]}_{half}.txt", sb.ToString());
        File.WriteAllText(Dir + $"survey-{p[0]}_{p[1]}_{half}.csv", csv.ToString());
        log.WriteLine("ok");
    }

    [Fact]
    public void Globe()
    {
        if (Environment.GetEnvironmentVariable("GLOBE") is not { Length: > 0 } g) return;
        var m = HalogenLakes.Of(W);
        var frost = HalogenAir.FrostLineKm(W);
        int k = int.Parse(g);   // cells per output char
        var sb = new StringBuilder();
        var cand = new StringBuilder();
        for (var J = m.Height / k - 1; J >= 0; J--)
        {
            sb.Append($"{-90 + (J + .5) * k * 180.0 / m.Height,6:0.0} ");
            for (var I = 0; I < m.Width / k; I++)
            {
                double mx = -99, mn = 99; int liq = 0, fr = 0;
                for (var j = J * k; j < (J + 1) * k; j++)
                    for (var i = I * k; i < (I + 1) * k; i++)
                    {
                        var n = j * m.Width + i; var h = m.Spill[n] - m.Depth[n];
                        mx = Math.Max(mx, h); mn = Math.Min(mn, h);
                        var lv = m.Level[n];
                        if (!float.IsNaN(lv)) { if (lv < frost) liq++; else fr++; }
                    }
                char c = liq > 0 && mx > 15 ? '#' : liq > 0 && mn < -3 ? 'R' : liq > 0 ? 'L' : mn < -4 ? '=' : mx > 20 ? '^' : mx > 15 ? 'M' : fr > 0 ? 'f' : '.';
                sb.Append(c);
                if (liq > 0 && mx > 17) cand.AppendLine($"lat {-90 + (J + .5) * k * 180.0 / m.Height:0.0} lon {(I + .5) * k * 360.0 / m.Width:0.0}: max {mx:0.0} min {mn:0.0} liquid cells {liq} frost {fr}");
            }
            sb.AppendLine();
        }
        Directory.CreateDirectory(Dir);
        File.WriteAllText(Dir + $"globe-{k}.txt", sb.ToString());
        File.WriteAllText(Dir + $"globe-cand-{k}.txt", cand.ToString());
    }

    [Fact]
    public void Probe()
    {
        if (Environment.GetEnvironmentVariable("PROBE") is not { Length: > 0 } g) return;
        var m = HalogenLakes.Of(W);
        var sb = new StringBuilder();
        foreach (var pt in g.Split(';'))
        {
            var a = pt.Split(',').Select(double.Parse).ToArray();
            var q = Q(a[0], a[1]);
            int i = (int)Math.Floor(a[1] / 360 * m.Width), j = (int)Math.Floor((a[0] + 90) / 180 * m.Height);
            var n = j * m.Width + i;
            var mk = HalogenTerrain.MasksAt(W, q);
            sb.AppendLine($"{a[0]},{a[1]}: twin {HalogenTerrain.HeightKm(W, q, 2.0 / R):0.00} (fp 3km {HalogenTerrain.HeightKm(W, q, 3 / R):0.00}) map {m.Spill[n] - m.Depth[n]:0.00} level {m.Level[n]:0.00} levelAt {HalogenLakes.LevelAt(m, q):0.00}; masks prov {mk.ProvinceKm:0.0} high {mk.Highland:0.00} massif {mk.Massif:0.00} canyon {mk.Canyon:0.00}");
        }
        log.WriteLine(sb.ToString());
        File.WriteAllText(Dir + "probe.txt", sb.ToString());
    }

    internal static double Clearance(HalogenWorld w, D3 p, D3 dir)
    {
        double R = w.RadiusKm, best = 1e9;
        for (var k = 0; k < 600; k++)
        {
            var t = .05 * Math.Pow(1.012, k);
            if (t > 400) break;
            var x = p + dir * (t / R); var r = x.Length;
            var c = ((r - 1) * R - HalogenTerrain.HeightKm(w, x * (1 / r), Math.Max(.2, t * 5e-4) / R)) / t;
            best = Math.Min(best, c);
        }
        return best;
    }

    /// <summary>The star's direction: az degrees from north toward east and el degrees up at q.</summary>
    internal static D3 Sky(D3 q, double azDeg, double elDeg)
    {
        var n0 = new D3(0, 0, 1);
        var n = (n0 - q * D3.Dot(n0, q)).Normalized; var e = D3.Cross(n, q).Normalized;
        double az = azDeg * Math.PI / 180, el = elDeg * Math.PI / 180;
        return (n * Math.Cos(az) + e * Math.Sin(az)) * Math.Cos(el) + q * Math.Sin(el);
    }

    [Fact]
    public void PlanRoute()
    {
        // PLAN = lat0:lon0|x,y;x,y;...|cruise|clear|secs|endAz|endEl[|out]
        if (Environment.GetEnvironmentVariable("PLAN") is not { Length: > 0 } g) return;
        var parts = g.Split('|');
        var c = parts[0].Split(':').Select(double.Parse).ToArray();
        var f = Frame(c[0], c[1]);
        var pts = parts[1].Split(';').Select(t => t.Split(',').Select(double.Parse).ToArray()).ToArray();
        var route = pts.Select(a => LL(GridQ(f, a[0], a[1]))).ToArray();
        double cruise = double.Parse(parts[2]), clear = double.Parse(parts[3]), secs = double.Parse(parts[4]);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var path = HalogenFlight.Plan(W, route, cruise, clear, secs, 20);
        var lakes = HalogenLakes.Of(W);
        var end = path.Samples[^1].Position.Normalized;
        var star = Sky(end, double.Parse(parts[5]), double.Parse(parts[6]));
        var sb = new StringBuilder();
        sb.AppendLine($"route {string.Join(" ", route.Select(r => $"({r.Item1:0.00000},{r.Item2:0.00000})"))}");
        sb.AppendLine($"planned in {sw.Elapsed.TotalSeconds:0.0} s; speed {path.SpeedMs:0.0} m/s; star az {parts[5]} el {parts[6]} at the end");
        double maxBank = 0;
        foreach (var s in path.Samples)
        {
            var up = s.Position.Normalized;
            var bank = Math.Acos(Math.Clamp(D3.Dot((s.Up - s.Forward * D3.Dot(s.Up, s.Forward)).Normalized, (up - s.Forward * D3.Dot(up, s.Forward)).Normalized), -1, 1)) * 180 / Math.PI;
            maxBank = Math.Max(maxBank, bank);
        }
        sb.AppendLine($"max bank {maxBank:0.0}°");
        for (var k = 0; k < path.Samples.Count; k += 40)
        {
            var s = path.Samples[k];
            var q = s.Position.Normalized;
            var alt = (s.Position.Length - 1) * R;
            var rock = HalogenTerrain.HeightKm(W, q, .2 / R);
            var lv = HalogenLakes.LevelAt(lakes, q);
            var x = D3.Dot(q, f.E) / D3.Dot(q, f.C) * R; var y = D3.Dot(q, f.N) / D3.Dot(q, f.C) * R;
            var up = q;
            var bank = Math.Acos(Math.Clamp(D3.Dot((s.Up - s.Forward * D3.Dot(s.Up, s.Forward)).Normalized, (up - s.Forward * D3.Dot(up, s.Forward)).Normalized), -1, 1)) * 180 / Math.PI;
            var n0 = new D3(0, 0, 1); var nn = (n0 - q * D3.Dot(n0, q)).Normalized; var ee = D3.Cross(nn, q);
            var hdg = (Math.Atan2(D3.Dot(s.Forward, ee), D3.Dot(s.Forward, nn)) * 180 / Math.PI + 360) % 360;
            var el = Math.Asin(D3.Dot(star, q)) * 180 / Math.PI;
            var off = Math.Acos(Math.Clamp(D3.Dot(star, s.Forward), -1, 1)) * 180 / Math.PI;
            var cl = Clearance(W, s.Position, star) * 180 / Math.PI;
            sb.AppendLine($"t {s.T,5:0.0} ({x,6:0.0},{y,6:0.0}) hdg {hdg,5:0} alt {alt,6:0.000} rock {rock,6:0.000} lake {(double.IsNaN(lv) ? "   -  " : lv.ToString("0.000"))} bank {bank,4:0.0} off {path.OffsetKm[k],5:0.0} | star el {el:+0.00;-0.00} {off,5:0.0}° off view, clearance {cl:+0.00;-0.00}°");
        }
        File.WriteAllText(Dir + (parts.Length > 7 ? parts[7] : "plan.txt"), sb.ToString());
    }

    [Fact]
    public void Profile()
    {
        // PROFILE = lat0:lon0|x0,y0;x1,y1|stepKm
        if (Environment.GetEnvironmentVariable("PROFILE") is not { Length: > 0 } g) return;
        var parts = g.Split('|');
        var c = parts[0].Split(':').Select(double.Parse).ToArray();
        var f = Frame(c[0], c[1]);
        var ab = parts[1].Split(';').Select(t => t.Split(',').Select(double.Parse).ToArray()).ToArray();
        var step = double.Parse(parts[2]);
        var lakes = HalogenLakes.Of(W);
        double dx = ab[1][0] - ab[0][0], dy = ab[1][1] - ab[0][1], L = Math.Sqrt(dx * dx + dy * dy);
        var sb = new StringBuilder();
        for (var s = 0.0; s <= L + 1e-9; s += step)
        {
            double x = ab[0][0] + dx * s / L, y = ab[0][1] + dy * s / L;
            var q = GridQ(f, x, y);
            var mk = HalogenTerrain.MasksAt(W, q);
            double hi = -99;
            for (var u = -2.0; u <= 2.0; u += .5) hi = Math.Max(hi, HalogenTerrain.HeightKm(W, GridQ(f, x - dy / L * u, y + dx / L * u), .2 / R));
            var lv = HalogenLakes.LevelAt(lakes, q);
            sb.AppendLine($"s {s,6:0.0} ({x,6:0.0},{y,6:0.0}) h {HalogenTerrain.HeightKm(W, q, .2 / R),6:0.00} swathmax {hi,6:0.00} lake {(double.IsNaN(lv) ? "  -  " : lv.ToString("0.00"))} massif {mk.Massif:0.00} canyon {mk.Canyon:0.00}");
        }
        File.WriteAllText(Dir + "profile.txt", sb.ToString());
    }

    [Fact]
    public void DumpScene()
    {
        if (Environment.GetEnvironmentVariable("DUMP") != "1") return;
        var (scene, _) = HalogenDeterminismTests.Scene(.3, 1.5);
        var anim = new Mograph.Controls.Animation.SceneAnimation();
        var json = Mograph.Controls.Project.ProjectFile.Write(scene, anim, null, 30, 182).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Dir + "scene-dump.json", json);
    }
}
