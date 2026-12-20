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
        Grid("lake767.f32", -13.18, 7.89, 80, 1);
    }
}
