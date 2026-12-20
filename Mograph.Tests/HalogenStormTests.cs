using System.Diagnostics;
using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>Task 7's dust and chlorine-ice storms (halStorm): where they are, how much of the sky they cover, how they move,
/// and what they cost a frame.</summary>
public class HalogenStormTests(ITestOutputHelper log)
{
    static GpuWorld[] Worlds(double cover, double topKm = 12)
    {
        var w = new HalogenWorld(StormCover: cover, StormTopKm: topKm);
        return [HalogenPack.Pack(w, 3100)];
    }

    static D3 RandomDir(Random r)
    {
        while (true)
        {
            var v = new D3(2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1);
            var l = v.Length;
            if (l > .1 && l <= 1) return v * (1 / l);
        }
    }

    static Vector4 P(D3 q, double altKm) => new((float)q.X, (float)q.Y, (float)q.Z, (float)altKm);

    [Fact]
    public void NoStormAboveItsTop()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var probe = new HalogenTerrainTests.Probe(true);
        foreach (var top in new[] { 12.0, 6.0 })
        {
            var w = Worlds(.6, top);
            var rng = new Random(7);
            var input = new List<Vector4>();
            var ceiling = top * 1.15 + 1;
            for (var i = 0; i < 10000; i++)
            {
                input.Add(P(RandomDir(rng), ceiling + rng.NextDouble() * 40));
                input.Add(new((float)(rng.NextDouble() * 1e5), 1e-4f, 0, 0));
            }
            var o = probe.Storm(w, input.ToArray());
            Assert.All(o, v => Assert.True(v.X == 0 && v.Y == 0, $"storm above its top: dust {v.X}, ice {v.Y} per km"));
            // and the storms are there below it: a column through a cell has density somewhere
            input.Clear();
            for (var i = 0; i < 10000; i++) { input.Add(P(RandomDir(rng), rng.NextDouble() * top)); input.Add(new(0, 1e-4f, 0, 0)); }
            var below = probe.Storm(w, input.ToArray());
            var some = below.Count(v => v.X + v.Y > 0);
            log.WriteLine($"top {top} km: above {ceiling:0.0} km nothing in 10,000 points; below it {some} of 10,000 in a storm");
            Assert.True(some > 2000, $"only {some} of 10,000 points under a {top} km top at cover 0.6 are in a storm");
        }
    }

    [Fact]
    public void CoverIsTheParameter()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var probe = new HalogenTerrainTests.Probe(true);
        foreach (var cover in new[] { .3, .6 })
        {
            var w = Worlds(cover);
            var rng = new Random(11);
            var input = new List<Vector4>();
            for (var i = 0; i < 4000; i++) { input.Add(P(RandomDir(rng), 0)); input.Add(new(0, 1e-4f, 0, 1)); }
            var o = probe.Storm(w, input.ToArray());
            var frac = o.Count(v => v.Z > 1) / (double)o.Length;
            var tau = o.Select(v => (double)v.Z).Where(t => t > 1).DefaultIfEmpty(0).Average();
            log.WriteLine($"cover {cover}: {frac:0.000} of 4000 columns have τ > 1 (mean τ there {tau:0.0}; dust {o.Average(v => v.X):0.00}, ice {o.Average(v => v.Y):0.00} on average)");
            Assert.InRange(frac, cover - .1, cover + .1);
        }
        // and none at cover 0
        var z = probe.Storm(Worlds(0), [P(new D3(0, 0, 1), 0), new(0, 1e-4f, 0, 1), P(new D3(1, 0, 0), 2), new(0, 1e-4f, 0, 0)]);
        Assert.All(z, v => Assert.True(v.X == 0 && v.Y == 0 && v.Z == 0));
    }

    [Fact]
    public void StormsDrift_WithTime()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var probe = new HalogenTerrainTests.Probe(true);
        var w = Worlds(.6);
        var rng = new Random(5);
        var pts = Enumerable.Range(0, 4000).Select(_ => P(RandomDir(rng), rng.NextDouble() * 10)).ToArray();
        Vector4[] At(double t) => probe.Storm(w, pts.SelectMany(p => new[] { p, new Vector4((float)t, 1e-4f, 0, 0) }).ToArray());
        const double t0 = 3600;
        var a = At(t0); var b = At(t0 + 60); var c = At(t0 + 0);
        int moved = 0, inside = 0;
        for (var i = 0; i < pts.Length; i++)
        {
            Assert.Equal(a[i], c[i]);
            if (a[i].X + a[i].Y > 0 || b[i].X + b[i].Y > 0) { inside++; if (a[i] != b[i]) moved++; }
        }
        log.WriteLine($"{moved} of {inside} points in a storm at t or t + 60 s differ between them");
        Assert.True(inside > 500 && moved > .9 * inside, $"the storms do not drift: {moved} of {inside} storm points changed in 60 s");
    }

    // ── a 1080p frame from 10 km, with storms and without ──

    const double PlanetScale = 4, StarDistance = 300;
    static readonly double ObjR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());

    static HeadlessScene FrameScene(double cover, double R)
    {
        var scene = new HeadlessScene { Camera = default, Time = 0, ShowGuides = false, Grade = false };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        star.Params().First(p => p.Id == "scale").Set(20);
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        planet.Params().First(p => p.Id == "scale").Set(PlanetScale);
        scene.Layers.Add(star); scene.Layers.Add(planet);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", R), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0),
            ("multiScatter", 1.0), ("stormCover", cover) })
            p.Params().First(q => q.Id == id).Set(v);
        scene.Layers.Add(new StarLayer { Name = "Star look", TargetLayerId = star.Id });
        scene.Layers.Add(p);
        // from 10 km over a storm's edge, level toward the horizon, the star 25° up off to the side
        var q0 = new D3(-0.4339, -0.3446, 0.8324).Normalized;
        var e = D3.Cross(q0, new D3(0, 0, 1)).Normalized; var n = D3.Cross(q0, e);
        Vec3 World(D3 r) => new(r.X * ObjR * PlanetScale, r.Y * ObjR * PlanetScale, r.Z * ObjR * PlanetScale);
        var cam = World(q0 * (1 + 10 / R));
        double A(double d) => d * Math.PI / 180;
        var f = e * Math.Cos(A(-4)) + q0 * Math.Sin(A(-4));
        var c = new KerrCamera(cam, Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(f.Z) * 180 / Math.PI, 0, 60);
        var (_, rt, up0) = KerrMath.Basis(c);
        var u = (q0 - f * D3.Dot(q0, f)).Normalized;
        scene.Camera = c with { Roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z) * 180 / Math.PI };
        var hs = e * Math.Cos(A(60)) + n * Math.Sin(A(60));
        var toStar = hs * Math.Cos(A(25)) + q0 * Math.Sin(A(25));
        star.SetTranslate(new Vector3((float)(cam.X + toStar.X * StarDistance), (float)(cam.Y + toStar.Y * StarDistance), (float)(cam.Z + toStar.Z * StarDistance)));
        return scene;
    }

    static double GpuMs(string summary)
    {
        var i = summary.IndexOf("GPU ", StringComparison.Ordinal);
        return double.Parse(summary[(i + 4)..].Split(' ')[0]);
    }

    [Fact]
    public async Task FrameTime_Bounded()
    {
        if (!OperatingSystem.IsMacOS()) return;
        const double R = 3390;
        using var r = new FrameRenderer();
        var s = new FrameSettings(1920, 1080, Final: true, Numerical: false);
        var ms = new Dictionary<double, double>();
        foreach (var cover in new[] { 0.0, .3 })
        {
            var scene = FrameScene(cover, R);
            await r.RenderAsync(scene, s);                                     // compile, and the lake map
            var t = new List<double>();
            for (var k = 0; k < 2; k++) t.Add(GpuMs((await r.RenderAsync(scene, s)).Summary));
            ms[cover] = t.Min();
        }
        log.WriteLine($"1080p from 10 km: {ms[0]:0} ms storm-free, {ms[.3]:0} ms at cover 0.3 ({ms[.3] / ms[0]:0.00}×)");
        Assert.True(ms[.3] <= 4 * ms[0], $"storms cost {ms[.3] / ms[0]:0.00}× the storm-free frame");
        Assert.True(ms[.3] > ms[0] * 1.02, "the storms cost nothing: are they drawn?");
    }

    // ── fix round 1, I5: the storm-free stretches of a storm-span ray ──

    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) AirScene(double cover)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        star.Params().First(q => q.Id == "temperature").Set(3100);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", 3390), ("atmosphereKm", 100), ("clouds", 0), ("haze", .3),
            ("ozone", 0.0), ("multiScatter", 1.0), ("pools", 1.0), ("stormCover", cover) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }

    /// <summary>With storms on (cover 0.6) and their dust and ice masked out, a ray whose stretch under the storms'
    /// ceiling holds cells (halStormSpan) and is drawn by halStormSlab gives the storm-free air's radiance and
    /// transmittance (halAirClear, the piece as it was) to 1%; and across a fan of rays sweeping through the stretch's ends
    /// u0 and u1 there is no seam: the masked sky follows the clear one ray by ray.</summary>
    [Fact]
    public void StormFreeStretches_MatchTheClearAir()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = AirScene(.6);
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        const double R = 3390;
        var rng = new Random(17);
        var input = new List<Vector4>();
        var rays = new List<(D3 o, D3 d, D3 l)>();
        for (var k = 0; k < 64; k++)
        {
            var q = RandomDir(rng);
            var e = D3.Cross(q, new D3(0, 0, 1)).Normalized; var n = D3.Cross(q, e);
            var o = q * (1 + (2 + 12 * rng.NextDouble()) / R);
            var az = 2 * Math.PI * rng.NextDouble();
            var h = e * Math.Cos(az) + n * Math.Sin(az);
            var l = (e * Math.Cos(az + 1) + n * Math.Sin(az + 1)) * Math.Cos(.4) + q * Math.Sin(.4);
            for (var j = 0; j < 64; j++)                                     // a fan from 3° down to 12° up
            {
                var el = (-3 + 15 * j / 63.0) * Math.PI / 180;
                rays.Add((o, (h * Math.Cos(el) + q * Math.Sin(el)).Normalized, l.Normalized));
            }
        }
        Vector4[] Run(int mode) => probe.StormAir(s.Worlds, s.Looks, s.Lakes, rays.SelectMany(r => new[] {
            new Vector4((float)r.o.X, (float)r.o.Y, (float)r.o.Z, 1), new Vector4((float)r.d.X, (float)r.d.Y, (float)r.d.Z, 0),
            new Vector4((float)r.l.X, (float)r.l.Y, (float)r.l.Z, .005f), new Vector4(1, 1, 1, mode) }).ToArray());
        var clear = Run(0); var masked = Run(1); var refc = Run(3);
        // the signed radiance's red (its bulk under a red dwarf through Cl₂) and the transmittance's red and green, each
        // relative with a floor: a thousandth of the brightest sky, a transmittance of 1e-4
        var maxR = Enumerable.Range(0, rays.Count).Max(i => refc[3 * i].X);
        double Rel(float a, float b, double floor) => Math.Abs(a - b) / Math.Max(Math.Abs(b), floor);
        int spans = 0, wi = -1, ti = -1; double worstL = 0, worstT = 0, worstJump = 0, worstClear = 0;
        for (var i = 0; i < rays.Count; i++)
        {
            if (masked[3 * i].W < .5f) continue;
            spans++;
            Vector4 m = masked[3 * i], c = refc[3 * i], mt = masked[3 * i + 1], ct = refc[3 * i + 1];
            if (Rel(m.X, c.X, 1e-3 * maxR) > worstL) { worstL = Rel(m.X, c.X, 1e-3 * maxR); wi = i; }
            var dT = Math.Max(Rel(mt.X, ct.X, 1e-4), Rel(mt.Y, ct.Y, 1e-4));
            if (dT > worstT) { worstT = dT; ti = i; }
            worstClear = Math.Max(worstClear, Rel(clear[3 * i].X, c.X, 1e-3 * maxR));
            if (i % 64 > 0 && masked[3 * (i - 1)].W > .5f)
            {
                // a seam: the masked sky stepping between neighbouring rays (the fan's u0 and u1 move with it) where the
                // reference does not
                double jm = m.X - masked[3 * (i - 1)].X, jc = c.X - refc[3 * (i - 1)].X;
                worstJump = Math.Max(worstJump, Math.Abs(jm - jc) / Math.Max(Math.Abs(c.X), 1e-3 * maxR));
            }
        }
        log.WriteLine($"{rays.Count} rays, {spans} through a storm span; against the clear air converged over the span: radiance within {worstL:P2}, transmittance within {worstT:P2}; the worst step between neighbouring rays beyond the reference's {worstJump:P2}. (halAirClear in one piece is {worstClear:P1} off the same reference: its 28 samples and two pool probes on a chord of hundreds of km.)");
        if (wi >= 0) { var r = rays[wi]; log.WriteLine($"  worst ray {wi} (fan step {wi % 64}, {(r.o.Length - 1) * R:0.0} km up, the star {Math.Asin(D3.Dot(r.o.Normalized, r.l)) * 180 / Math.PI:0} ° up): masked {masked[3 * wi]}, reference {refc[3 * wi]}, clear {clear[3 * wi]}, span {masked[3 * wi + 1].W * R:0.0}–{masked[3 * wi + 2].Z * R:0.0} km; max red {maxR:g3}"); }
        if (ti >= 0) { var r = rays[ti]; log.WriteLine($"  worst transmittance, ray {ti} (fan step {ti % 64}, {(r.o.Length - 1) * R:0.0} km up): masked {masked[3 * ti + 1]} state {masked[3 * ti + 2]}, reference {refc[3 * ti + 1]} state {refc[3 * ti + 2]}, clear {clear[3 * ti + 1]} state {clear[3 * ti + 2]}"); }
        Assert.True(spans > rays.Count / 4, $"only {spans} rays pass a storm span");
        // transmittance to 2%: its worst is the green channel at T ~ 4e-4 (τ ~ 8), where the steps' 0.7% in the pool's Cl₂
        // column becomes 1.4%
        Assert.True(worstL < .01 && worstT < .02, $"the masked storm stretch is {worstL:P2} (radiance) and {worstT:P2} (transmittance) off the clear air");
        Assert.True(worstJump < .005, $"a seam of {worstJump:P2} between neighbouring rays");
    }
}
