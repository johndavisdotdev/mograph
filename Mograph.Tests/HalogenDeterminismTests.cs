using System.Numerics;
using System.Security.Cryptography;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>Task 7 fix round 1, I2: the halogen frame is a function of its inputs. A data-dependent branch around a
/// noinline call in a loop (halSoftShadow's golden-section refine as an if/else) once drew random 32-pixel dashes — whole
/// SIMD groups taking a different answer from one dispatch to the next. These render Task 5's pose (the pool valley, no
/// storms) and a storm front (cover 0.3) three times each and ask for the same bytes every time.</summary>
public class HalogenDeterminismTests(ITestOutputHelper log)
{
    const double PlanetScale = 4, StarDistance = 300;
    static readonly double ObjR = MeshImporter.Primitive("primitive:sphere").Positions.Max(p => p.Length());

    /// <summary>The halogen planet (scale 4) and its star mesh (scale <paramref name="starScale"/>), no grade; metered
    /// (Ruling DQ: the meter, not a hand exposure) through the filmic curve.</summary>
    internal static (HeadlessScene Scene, PlanetLayer P) Scene(double cover, double starScale = 20)
    {
        var scene = new HeadlessScene { Camera = default, Time = 0, ShowGuides = false, Grade = false, AutoExposure = true, Tone = ToneCurve.Filmic };
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        star.Params().First(p => p.Id == "scale").Set(starScale);
        var planet = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        planet.Params().First(p => p.Id == "scale").Set(PlanetScale);
        scene.Layers.Add(star); scene.Layers.Add(planet);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planet.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", 3390), ("relief", 25), ("riftKm", 9), ("seed", 1), ("atmosphereKm", 100),
            ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("multiScatter", 1.0), ("stormCover", cover) })
            p.Params().First(q => q.Id == id).Set(v);
        scene.Layers.Add(new StarLayer { Name = "Star look", TargetLayerId = star.Id });
        scene.Layers.Add(p);
        return (scene, p);
    }

    internal static Vec3 World(D3 radii) => new(radii.X * ObjR * PlanetScale, radii.Y * ObjR * PlanetScale, radii.Z * ObjR * PlanetScale);

    internal static KerrCamera Camera(Vec3 at, D3 forward, D3 up, double fov)
    {
        var f = forward.Normalized;
        var u = (up - f * D3.Dot(up, f)).Normalized;
        var c = new KerrCamera(at, Math.Atan2(f.Y, f.X) * 180 / Math.PI, Math.Asin(Math.Clamp(f.Z, -1, 1)) * 180 / Math.PI, 0, fov);
        var (_, rt, up0) = KerrMath.Basis(c);
        var roll = Math.Atan2(-(u.X * rt.X + u.Y * rt.Y + u.Z * rt.Z), u.X * up0.X + u.Y * up0.Y + u.Z * up0.Z);
        return c with { Roll = roll * 180 / Math.PI };
    }

    internal static void PlaceStar(HeadlessScene scene, Vec3 cam, D3 toStar, double teff)
    {
        var star = scene.Layers.Items.OfType<MeshLayer>().First(x => x.Name == "Star");
        star.SetTranslate(new Vector3((float)(cam.X + toStar.X * StarDistance), (float)(cam.Y + toStar.Y * StarDistance), (float)(cam.Z + toStar.Z * StarDistance)));
        scene.Layers.Items.OfType<StarLayer>().First().Params().First(x => x.Id == "temperature").Set(teff);
    }

    static double Median(byte[] bgra)
    {
        var v = new List<int>(bgra.Length / 4);
        for (var i = 0; i < bgra.Length; i += 4) v.Add(Math.Max(bgra[i], Math.Max(bgra[i + 1], bgra[i + 2])));
        v.Sort();
        return v[v.Count / 2] / 255.0;
    }


    internal static (HeadlessScene Scene, string Name) T5Pose()
    {
        var (scene, p) = Scene(0);
        var w = HalogenPack.WorldOf(p); double R = w.RadiusKm;
        // Task 5's camera at 5b's pose: aimed at 5b's pool (cell 2184,1463), 12 km out along the tangent toward the nearest
        // dry cell, 4.187 km up; the star at 6500 K, azimuth 55°, 12° up
        var m = HalogenLakes.Of(w);
        bool Wet(int i, int j) => !float.IsNaN(m.Level[((j % m.Height) + m.Height) % m.Height * m.Width + (((i % m.Width) + m.Width) % m.Width)]);
        int ai = 2184, aj = 1463, bi = ai, bj = aj;
        for (var rad = 1; rad <= 12 && bi == ai && bj == aj; rad++)
            for (var dj = -rad; dj <= rad && bi == ai && bj == aj; dj++)
                for (var di = -rad; di <= rad && bi == ai && bj == aj; di++)
                    if (!Wet(ai + di, aj + dj)) { bi = ai + di; bj = aj + dj; }
        var qc = HalogenLakes.Direction(m.Width, m.Height, ai, aj);
        var qd = HalogenLakes.Direction(m.Width, m.Height, bi, bj);
        var e1 = (qd - qc * D3.Dot(qd, qc)).Normalized;
        var q = (qc * Math.Cos(12 / R) + e1 * Math.Sin(12 / R)).Normalized;
        double level = m.Level[aj * m.Width + ai];
        var cam = World(q * (1 + 4.187 / R));
        var aim = World(qc * (1 + level / R));
        var fwd = new D3(aim.X - cam.X, aim.Y - cam.Y, aim.Z - cam.Z).Normalized;
        D3 E = (e1 - q * D3.Dot(e1, q)).Normalized; var N = D3.Cross(q, E).Normalized;
        static double Rad(double d) => d * Math.PI / 180;
        var toStar = (E * Math.Cos(Rad(55)) + N * Math.Sin(Rad(55))) * Math.Cos(Rad(12)) + q * Math.Sin(Rad(12));
        scene.Camera = Camera(cam, fwd, q, 48);
        PlaceStar(scene, cam, toStar, 6500);
        return (scene, "Task 5's pose");
    }

    internal static (HeadlessScene Scene, string Name) StormFront()
    {
        // the report's storm-front still: from 10 km at (0.7942, 0.4988, 0.3472), looking along azimuth 180° and 1° up,
        // the star 140° round and 20° up; cover 0.3
        var (scene, p) = Scene(.3);
        var w = HalogenPack.WorldOf(p); double R = w.RadiusKm;
        var q0 = new D3(.7942, .4988, .3472).Normalized;
        var e = D3.Cross(q0, new D3(0, 0, 1)).Normalized; var n = D3.Cross(q0, e);
        static double A(double d) => d * Math.PI / 180;
        var h = e * Math.Cos(A(180)) + n * Math.Sin(A(180));
        var cam = World(q0 * (1 + 10 / R));
        var fwd = h * Math.Cos(A(1)) + q0 * Math.Sin(A(1));
        var hs = e * Math.Cos(A(180 + 140)) + n * Math.Sin(A(180 + 140));
        var toStar = hs * Math.Cos(A(20)) + q0 * Math.Sin(A(20));
        scene.Camera = Camera(cam, fwd, q0, 55);
        PlaceStar(scene, cam, toStar, 6500);
        return (scene, "the storm front");
    }

    async Task ThreeTimesTheSame((HeadlessScene Scene, string Name) pose)
    {
        const int W = 960, H = 540;
        using var r = new FrameRenderer();
        var frames = new List<byte[]>();
        for (var k = 0; k < 3; k++) frames.Add((await r.RenderAsync(pose.Scene, new FrameSettings(W, H, Final: true, Numerical: false))).Bgra);
        var lit = Median(frames[0]);
        log.WriteLine($"{pose.Name}: median {lit:0.000}; hashes {string.Join(", ", frames.Select(f => Convert.ToHexString(SHA256.HashData(f))[..12]))}");
        Assert.True(lit > .02, $"{pose.Name} is black: the guard would compare nothing");
        for (var k = 1; k < 3; k++)
        {
            int diff = 0, first = -1;
            for (var i = 0; i < frames[0].Length; i++)
                if (frames[k][i] != frames[0][i]) { diff++; if (first < 0) first = i / 4; }
            Assert.True(diff == 0, $"{pose.Name}, render {k + 1}: {diff} bytes differ from the first (the first at pixel {first % W},{first / W})");
        }
    }

    [Fact]
    public async Task T5Pose_RendersTheSameBytesThreeTimes()
    {
        if (!OperatingSystem.IsMacOS()) return;
        await ThreeTimesTheSame(T5Pose());
    }

    [Fact]
    public async Task StormFront_RendersTheSameBytesThreeTimes()
    {
        if (!OperatingSystem.IsMacOS()) return;
        await ThreeTimesTheSame(StormFront());
    }

    /// <summary>
    /// Ruling DM: the storm-front pose has no dark rectangle in its ground. Task 7's still showed one, 145 × 50 px at
    /// (860–1000, 715–770) of 1920 × 1080: where a ray's bed lay in one lake's cells of the lake map and it crossed that
    /// lake's level over a lower lake's cells, the chlorine's surface was drawn at the higher level, kilometres short of
    /// where the ray reaches the water it is over — less air in front, so darker, and edged by the map's cells. Rendered
    /// at 960 × 540, the column means of the ground band through that place (rows 345–390) step by no more than 3/765
    /// between neighbours (the rectangle's edges stepped by 7–9; the ground's own texture by under 2.5). A structural
    /// test, not a colour one: it reads only the 8-bit frame's steps (Ruling DA allows that; it forbids colour on them).
    /// </summary>
    [Fact]
    public async Task StormFront_HasNoRectangularStep()
    {
        if (!OperatingSystem.IsMacOS()) return;
        const int W = 960, H = 540;
        var (scene, _) = StormFront();
        // its steps are calibrated on Task 7's still as it was made: exposure .14 by hand, Kerr's per-channel curve
        scene.AutoExposure = false; scene.Tone = ToneCurve.Aces; scene.Exposure = .14;
        using var r = new FrameRenderer();
        var f = (await r.RenderAsync(scene, new FrameSettings(W, H, Final: true, Numerical: false))).Bgra;
        var col = new double[W];
        for (var x = 0; x < W; x++)
        {
            double s = 0;
            for (var y = 345; y <= 390; y++) { var i = 4 * (y * W + x); s += f[i] + f[i + 1] + f[i + 2]; }
            col[x] = s / 46;
        }
        var steps = Enumerable.Range(300, 300).Select(x => (x, d: col[x + 1] - col[x])).Where(t => Math.Abs(t.d) > 3).ToList();
        log.WriteLine($"column steps over 3/765 in x 300–600: {string.Join(", ", steps.Select(t => $"{t.x}: {t.d:+0.0;-0.0}"))}");
        Assert.Empty(steps);
    }

    // ── the branches that remain, against their unbranched twins, and the repro of the one that drew the dashes ──

    static (GpuWorld[] Worlds, float[] Lakes) Packed(double cover, bool pools)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", 3390), ("relief", 25), ("riftKm", 9), ("seed", 1),
            ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("pools", pools ? 1.0 : 0.0), ("stormCover", cover) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Lakes);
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

    /// <summary>halStormToStar keeps its terrain check behind a branch (unbranched, the storm frame cost twice as much). Over
    /// 10⁵ points in and under the storms, at cover 0.6, the star 2–40° up, it gives the same bits as its unbranched twin,
    /// in two dispatches each.</summary>
    [Fact]
    public void StormToStar_Branched_MatchesUnbranched()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Packed(.6, pools: true);
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        const double R = 3390;
        var rng = new Random(23);
        const int N = 100_000;
        var pts = new Vector4[2 * N];
        for (var i = 0; i < N; i++)
        {
            var q = RandomDir(rng);
            var e = D3.Cross(q, new D3(0, 0, 1)).Normalized; var n = D3.Cross(q, e);
            var x = q * (1 + (-1 + 16 * rng.NextDouble()) / R);
            double az = 2 * Math.PI * rng.NextDouble(), el = (2 + 38 * rng.NextDouble()) * Math.PI / 180;
            var l = (e * Math.Cos(az) + n * Math.Sin(az)) * Math.Cos(el) + q * Math.Sin(el);
            pts[2 * i] = new((float)x.X, (float)x.Y, (float)x.Z, (float)(rng.NextDouble() * 1000));
            pts[2 * i + 1] = new((float)l.X, (float)l.Y, (float)l.Z, 0);
        }
        float[] Run(int mode)
        {
            for (var i = 0; i < N; i++) pts[2 * i + 1].W = mode;
            var r = new float[N];
            for (var o = 0; o < N; o += 25_000) Array.Copy(probe.StormLight(s.Worlds, s.Lakes, pts[(2 * o)..(2 * (o + 25_000))]), 0, r, o, 25_000);
            return r;
        }
        var b1 = Run(0); var u1 = Run(1); var b2 = Run(0); var u2 = Run(1);
        int differ = 0, again = 0, blocked = 0, deep = 0;
        for (var i = 0; i < N; i++)
        {
            if (BitConverter.SingleToInt32Bits(b1[i]) != BitConverter.SingleToInt32Bits(u1[i])) differ++;
            if (BitConverter.SingleToInt32Bits(b1[i]) != BitConverter.SingleToInt32Bits(b2[i]) ||
                BitConverter.SingleToInt32Bits(u1[i]) != BitConverter.SingleToInt32Bits(u2[i])) again++;
            if (b1[i] >= 1e29f) blocked++; else if (b1[i] > .1f) deep++;
        }
        log.WriteLine($"{N} points: {blocked} under the terrain's shadow, {deep} more with storm depth over 0.1; branched against unbranched {differ} differ; between dispatches {again}");
        Assert.True(blocked > N / 100 && deep > N / 100, "the points test neither the terrain's branch nor the storms");
        Assert.Equal(0, again);
        Assert.Equal(0, differ);
    }

    /// <summary>The repro (halSoftShadowBranchedRepro: the refine behind a data-dependent branch, an if/else with a noinline
    /// call in each arm) against the shipped halSoftShadow, over 2·10⁵ points round the 22.5 km massif with the star 6° up:
    /// the shipped function gives the same bits in two dispatches; the counts of the repro's disagreements — with itself
    /// between dispatches, and with the shipped function where it took its refine and both do the same arithmetic — are
    /// logged for the root cause, not asserted: in this probe's small kernel the repro has not misbehaved (the dashes came
    /// in the frame's kernel).</summary>
    [Fact]
    public void SoftShadow_IsDeterministic_AndTheBranchedRepro_IsLogged()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Packed(0, pools: false);
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        const double R = 3390;
        var peak = new D3(-0.8267014730440557, 0.20830145869919395, -0.522661627413546);
        var e1 = D3.Cross(peak, new D3(0, 0, 1)).Normalized; var e2 = D3.Cross(peak, e1);
        var rng = new Random(41);
        const int N = 200_000;
        var pts = new Vector4[3 * N];
        for (var i = 0; i < N; i++)
        {
            double r = 40 * Math.Sqrt(rng.NextDouble()) / R, ph = 2 * Math.PI * rng.NextDouble();
            var q = (peak * Math.Cos(r) + (e1 * Math.Cos(ph) + e2 * Math.Sin(ph)) * Math.Sin(r)).Normalized;
            var f = D3.Cross(q, new D3(0, 0, 1)).Normalized;
            var l = (f * Math.Cos(.1) + q * Math.Sin(.1)).Normalized;
            pts[3 * i] = new((float)q.X, (float)q.Y, (float)q.Z, 1e-6f);
            pts[3 * i + 1] = new((float)l.X, (float)l.Y, (float)l.Z, 0);
            pts[3 * i + 2] = new(.005f, 0, 0, 0);
        }
        Vector4[] Run(int mode)
        {
            for (var i = 0; i < N; i++) pts[3 * i + 1].W = mode;
            var r = new Vector4[N];
            for (var o = 0; o < N; o += 20_000) Array.Copy(probe.ShadowRepro(s.Worlds, s.Lakes, pts[(3 * o)..(3 * (o + 20_000))]), 0, r, o, 20_000);
            return r;
        }
        var a1 = Run(0); var a2 = Run(0); var r1 = Run(1); var r2 = Run(1); var x1 = Run(2); var x2 = Run(2);
        static bool Same(Vector4 x, Vector4 y) => BitConverter.SingleToInt32Bits(x.X) == BitConverter.SingleToInt32Bits(y.X);
        int exitAgain = 0;
        for (var i = 0; i < N; i++) if (!Same(x1[i], x2[i])) exitAgain++;
        int shipped = 0, repro = 0, vs = 0, vsBig = 0, shaded = 0, partial = 0, refined = 0;
        for (var i = 0; i < N; i++)
        {
            if (!Same(a1[i], a2[i])) shipped++;
            if (!Same(r1[i], r2[i])) repro++;
            if (r1[i].Z > .5f) { refined++; if (!Same(a1[i], r1[i])) { vs++; if (Math.Abs(a1[i].X - r1[i].X) > .1) vsBig++; } }
            if (a1[i].X < .999f) shaded++;
            if (a1[i].X > .001f && a1[i].X < .999f) partial++;
        }
        log.WriteLine($"{N} points round the massif, the star 6° up: {shaded} shaded, {partial} in a penumbra. Shipped halSoftShadow: {shipped} differ between dispatches. Branched repro: {repro} differ between its own dispatches; of the {refined} it refined (where it and the shipped function do the same arithmetic) {vs} differ from the shipped function ({vsBig} by more than 0.1). With its early exit as well: {exitAgain} differ between its own dispatches");
        Assert.True(shaded > N / 20 && partial > N / 200, "the points test no shadow");
        Assert.Equal(0, shipped);
    }
}
