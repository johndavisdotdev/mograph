using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The halogen terrain's lighting (Task 7; Ruling AH's Tier-1 items, Ruling AK's float rays): light from the sky on the
/// slopes the star does not reach, the terrain's soft cast shadows, its ambient occlusion and the one-bounce fill between
/// its walls. Radiance is linear sRGB through halogen_light_probe (Ruling DA), the camera at the point.
/// </summary>
public class HalogenLightTests(ITestOutputHelper log)
{
    const double Teff = 3100;
    static readonly HalogenWorld W = new();
    static double R => W.RadiusKm;
    /// <summary>The highest of 6000 random directions (seed 5) at a 1e-3 footprint: a 22.5 km massif (HalogenRenderTests).</summary>
    static readonly D3 Peak = new(-0.8267014730440557, 0.20830145869919395, -0.522661627413546);
    const int Sky = 1, Ao = 2, Bounce = 4, Shadow = 8, All = 15;

    /// <summary>A halogen planet and its star packed as the renderer packs them: clear air (no haze, ozone or storms).</summary>
    static (GpuWorld[] Worlds, GpuLook[] Looks, float[] Lakes) Scene(double teff = Teff, double cover = 0)
    {
        var starMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var planetMesh = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Planet" };
        var star = new StarLayer { Name = "Red dwarf", TargetLayerId = starMesh.Id };
        star.Params().First(q => q.Id == "temperature").Set(teff);
        var p = new PlanetLayer { Name = "Planet look", TargetLayerId = planetMesh.Id };
        foreach (var (id, v) in new[] { ("world", 1.0), ("radiusKm", W.RadiusKm), ("relief", W.PeakKm), ("riftKm", W.RiftKm),
            ("seed", W.Seed), ("atmosphereKm", 100), ("clouds", 0), ("haze", 0.0), ("ozone", 0.0), ("multiScatter", 1.0),
            ("pools", 0.0), ("stormCover", cover) })
            p.Params().First(q => q.Id == id).Set(v);
        var meshes = new[] { starMesh, planetMesh };
        var packed = BodyLook.Pack([star, p], m => Array.IndexOf(meshes, m), meshes, _ => (Vector3.Zero, 1f));
        return (packed.Worlds, packed.Packed, packed.Lakes);
    }

    static Vector4 V(D3 q, double w) => new((float)q.X, (float)q.Y, (float)q.Z, (float)w);
    static readonly Vector3 E0 = new(1, 1, 1);
    static double Lum(Vector3 c) => .2126 * c.X + .7152 * c.Y + .0722 * c.Z;

    /// <summary>The probe's input for one point: at q, seen from along its outward normal-ish (from above), the star along
    /// l with angular radius ang, white irradiance, the terms, a footprint.</summary>
    static Vector4[] In(D3 q, D3 view, D3 l, double ang, int terms, double fp = 1e-6, bool anchored = false, double time = 0) =>
        [V(q, 1), V(view, 0), V(l, ang), new(E0, terms), new((float)fp, anchored ? 1 : 0, (float)time, 0)];

    static HalogenTerrainTests.LightOut[] Run(HalogenTerrainTests.Probe probe, (GpuWorld[] W, GpuLook[] L, float[] Lk) s, IEnumerable<Vector4[]> pts) =>
        probe.Light(s.W, s.L, s.Lk, [.. pts.SelectMany(x => x)]);

    static D3 RandomDir(Random r)
    {
        while (true)
        {
            var v = new D3(2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1);
            var l = v.Length;
            if (l > .1 && l <= 1) return v * (1 / l);
        }
    }

    static (D3 E1, D3 E2) Frame(D3 q)
    {
        var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
        return (e1, D3.Cross(q, e1));
    }

    /// <summary>The twin's horizon at q (radians over the local horizontal, never under it) along each of nAz azimuths:
    /// the C# height field sampled every 1% out to 65 km, each sample's detail faded at a tenth of its distance.</summary>
    static double[] Horizon(D3 q, double hKm, int nAz)
    {
        var (e1, e2) = Frame(q);
        var h = new double[nAz];
        Parallel.For(0, nAz, k =>
        {
            var phi = 2 * Math.PI * k / nAz;
            var t = e1 * Math.Cos(phi) + e2 * Math.Sin(phi);
            double best = 0;
            for (var r = .01; r < 65; r *= 1.01)
            {
                var a = r / R;
                var qq = (q * Math.Cos(a) + t * Math.Sin(a)).Normalized;
                var g = HalogenTerrain.HeightKm(W, qq, .1 * a);
                // the ground's height over the tangent plane at q, and its elevation from the point
                var up = (1 + g / R) * Math.Cos(a) - (1 + hKm / R);
                var across = (1 + g / R) * Math.Sin(a);
                best = Math.Max(best, Math.Atan2(up, across));
            }
            h[k] = best;
        });
        return h;
    }

    /// <summary>The twin's sky light on a surface with normal N at q: the renderer's own sky radiance (halogen_air_sky_probe,
    /// the twin of MographLook's cl2_pass) integrated over every direction above the twin's horizon, cosine-weighted by
    /// the normal: ∫ L(ω) (N·ω)⁺ dω. 64 azimuths, 16 Gauss–Legendre elevations each. The star's colour is e: lit with the
    /// rock's albedo as its colour, this is the light the rock reflects with the albedo taken before the XYZ step, the
    /// order Ruling G gives all ground light.</summary>
    static Vector3 SkyIrradiance(HalogenTerrainTests.Probe probe, (GpuWorld[] W, GpuLook[] L, float[] Lk) s, D3 q, double hKm, D3 N, D3 l, double ang,
        double[] horizon, Vector3? e = null)
    {
        const int nAz = 64, nEl = 16;
        var (e1, e2) = Frame(q);
        var gl = GaussLegendre(nEl);
        var o = q * (1 + (hKm + .002) / R);
        var input = new List<Vector4>(); var wts = new List<double>();
        for (var k = 0; k < nAz; k++)
        {
            var phi = 2 * Math.PI * (k + .5) / nAz;
            var t = e1 * Math.Cos(phi) + e2 * Math.Sin(phi);
            var lo = horizon[(int)((k + .5) * horizon.Length / nAz) % horizon.Length];
            for (var j = 0; j < nEl; j++)
            {
                var th = lo + (Math.PI / 2 - lo) * .5 * (gl.X[j] + 1);
                var w = (Math.PI / 2 - lo) * .5 * gl.W[j] * Math.Cos(th) * 2 * Math.PI / nAz;
                var d = t * Math.Cos(th) + q * Math.Sin(th);
                var c = D3.Dot(N, d);
                if (c <= 0) continue;
                input.Add(V(o, 1)); input.Add(V(d, 0)); input.Add(V(l, ang)); input.Add(new(e ?? E0, 0));
                wts.Add(w * c);
            }
        }
        var res = probe.Sky(s.W, s.L, s.Lk, [.. input]);
        var sum = Vector3.Zero;
        for (var i = 0; i < res.Length; i++) sum += Vector3.Max(res[i].Radiance, Vector3.Zero) * (float)wts[i];
        return sum;
    }

    static (double[] X, double[] W) GaussLegendre(int n)
    {
        var x = new double[n]; var w = new double[n];
        for (var i = 0; i < n; i++)
        {
            var z = Math.Cos(Math.PI * (i + .75) / (n + .5));
            for (var it = 0; it < 100; it++)
            {
                double p1 = 1, p2 = 0;
                for (var j = 1; j <= n; j++) { var p3 = p2; p2 = p1; p1 = ((2 * j - 1) * z * p2 - (j - 1) * p3) / j; }
                var pp = n * (z * p1 - p2) / (z * z - 1);
                var z1 = z; z = z1 - p1 / pp;
                if (Math.Abs(z - z1) < 1e-15) { x[i] = z; w[i] = 2 / ((1 - z * z) * pp * pp); break; }
            }
        }
        return (x, w);
    }

    /// <summary>Steep dry slopes (over 20°) among random points, and the star 10° up on their uphill side, so they face
    /// away from it.</summary>
    static List<(D3 Q, D3 L, HalogenTerrainTests.LightOut P)> BackSlopes(HalogenTerrainTests.Probe probe, (GpuWorld[] W, GpuLook[] L, float[] Lk) s, int want)
    {
        var rng = new Random(7);
        var cands = Enumerable.Range(0, 6000).Select(_ => RandomDir(rng)).ToArray();
        var first = Run(probe, s, cands.Select(q => In(q, q, q, .005, 0)));
        var found = new List<(D3, D3, HalogenTerrainTests.LightOut)>();
        var lands = new List<(D3 Q, D3 L)>();
        for (var i = 0; i < cands.Length && lands.Count < 4 * want; i++)
        {
            var q = cands[i]; var N = new D3(first[i].N.X, first[i].N.Y, first[i].N.Z);
            var cosS = D3.Dot(N, q);
            if (cosS > Math.Cos(20 * Math.PI / 180) || first[i].HKm < -2) continue;
            var down = (N - q * cosS).Normalized;                 // the normal leans downhill
            var el = 10 * Math.PI / 180;
            var l = (-down * Math.Cos(el) + q * Math.Sin(el)).Normalized;
            lands.Add((q, l));
        }
        var lit = Run(probe, s, lands.Select(x => In(x.Q, x.Q, x.L, .005, All)));
        for (var i = 0; i < lands.Count && found.Count < want; i++)
            if (lit[i].MuL < -.05) found.Add((lands[i].Q, lands[i].L, lit[i]));
        return found;
    }

    [Fact]
    public void BackSlope_NotBlack()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Scene();
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        var slopes = BackSlopes(probe, s, 6);
        Assert.True(slopes.Count >= 4, $"only {slopes.Count} back slopes found");
        // the sky's light, occluded by the terrain and reflected by the rock, with neither the bounce nor the star
        var amb = Run(probe, s, slopes.Select(x => In(x.Q, x.Q, x.L, .005, Sky | Ao | Shadow)));
        var worst = 0.0;
        for (var i = 0; i < slopes.Count; i++)
        {
            var (q, l, p) = slopes[i];
            var N = new D3(p.N.X, p.N.Y, p.N.Z);
            Assert.True(p.Radiance.X > 0 && Lum(p.Radiance) > 0, $"slope {i}: radiance {p.Radiance} facing away from the star (N·l {p.MuL:0.000})");
            var hz = Horizon(q, p.HKm, 32);
            var twin = SkyIrradiance(probe, s, q, p.HKm, N, l, .005, hz, p.Rho) / MathF.PI;
            var eh = SkyIrradiance(probe, s, q, p.HKm, q, l, .005, new double[32]);
            var et = SkyIrradiance(probe, s, q, p.HKm, N, l, .005, new double[32]);
            log.WriteLine($"  diag: horizontal sky twin {eh} vs shader {p.ESky}; tilted open twin {et} vs isotropic {p.ESky * (float)(.5 * (1 + D3.Dot(N, q)))}");
            var got = amb[i].Radiance;
            var top = Math.Max(twin.X, Math.Max(twin.Y, twin.Z));
            log.WriteLine($"slope {i}: N·q {D3.Dot(N, q):0.000}, N·l {p.MuL:0.000}, h {p.HKm:0.000} km, V {amb[i].V:0.000}, rho {p.Rho}; all terms {p.Radiance}; sky·AO·albedo {got} vs twin {twin}");
            for (var c = 0; c < 3; c++)
            {
                if (twin[c] < .01 * top) continue;
                var rel = got[c] / twin[c] - 1;
                worst = Math.Max(worst, Math.Abs(rel));
                Assert.True(Math.Abs(rel) < .2, $"slope {i} channel {c}: {got[c]:g4} against the twin's {twin[c]:g4} ({rel:+0.0%;-0.0%})");
            }
        }
        log.WriteLine($"worst {worst:0.0%}");
    }

    /// <summary>The fraction of a disk of radius 1 on one side of a chord at signed distance x from its centre.</summary>
    static double Segment(double x) => x >= 1 ? 1 : x <= -1 ? 0 : .5 + (x * Math.Sqrt(1 - x * x) + Math.Asin(x)) / Math.PI;

    /// <summary>A rift floor under a steep rim: flat ground (N·q over 0.995) more than 5 km under the datum among 20,000
    /// random points, and the azimuth along which the twin's horizon from it is highest (that elevation, and the rim's
    /// distance in km).</summary>
    static (D3 Q, D3 T, double HorizonEl, double RimKm) RiftFloor(HalogenTerrainTests.Probe probe, (GpuWorld[] W, GpuLook[] L, float[] Lk) s)
    {
        var rng = new Random(13);
        var cands = Enumerable.Range(0, 20000).Select(_ => RandomDir(rng)).ToArray();
        var res = Run(probe, s, cands.Select(q => In(q, q, q, .005, 0, 1e-4)));
        var floors = Enumerable.Range(0, cands.Length).Where(i => res[i].HKm < -5 && D3.Dot(new D3(res[i].N.X, res[i].N.Y, res[i].N.Z), cands[i]) > .995).Take(40).ToArray();
        (D3, D3, double, double) best = default; var bestEl = 0.0;
        foreach (var i in floors)
        {
            var q = cands[i]; var (e1, e2) = Frame(q);
            for (var k = 0; k < 24; k++)
            {
                var phi = 2 * Math.PI * k / 24; var t = e1 * Math.Cos(phi) + e2 * Math.Sin(phi);
                for (var r = .5; r < 40; r *= 1.1)
                {
                    var a = r / R; var qq = (q * Math.Cos(a) + t * Math.Sin(a)).Normalized;
                    var g = HalogenTerrain.HeightKm(W, qq, 1e-4);
                    var el = Math.Atan2((1 + g / R) * Math.Cos(a) - (1 + res[i].HKm / R), (1 + g / R) * Math.Sin(a));
                    if (el > bestEl) { bestEl = el; best = (q, t, el, r); }
                }
            }
        }
        return best;
    }

    [Fact]
    public void CastShadow_FromRidge()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Scene();
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        const double ang = .01;                                     // the star's angular radius, rad
        var x10 = Segment(-.6870); var x90 = Segment(.6870);        // the 10% and 90% points of a disk's edge
        Assert.InRange(x10, .099, .101); Assert.InRange(x90, .899, .901);
        // a rift's rim over its flat floor; the star low over the rim, the line out across the floor away from it
        var (q0, t, hzEl, rimKm) = RiftFloor(probe, s);
        log.WriteLine($"rift floor q = ({q0.X:R}, {q0.Y:R}, {q0.Z:R}): the rim stands {hzEl * 180 / Math.PI:0.0}° up, {rimKm:0.0} km off");
        Assert.True(hzEl > 8 * Math.PI / 180, $"no steep rim: the highest horizon is {hzEl * 180 / Math.PI:0.0}°");
        var widths = new List<(double El, double Occ, double W, double Pred, double Across)>();
        foreach (var frac in new[] { .8, .6, .4 })
        {
            var el = frac * hzEl;
            var elDeg = el * 180 / Math.PI;
            var l = (t * Math.Cos(el) + q0 * Math.Sin(el)).Normalized;
            // the line from the rim's foot across the floor, away from the star, every 20 m out to 80 km; the ground under
            // it at a 340 m footprint, smooth enough that the edge falls on ground and not on the floor's own pebbles
            var pts = new List<D3>();
            for (var d = -rimKm; d < 80; d += .02) pts.Add((q0 * Math.Cos(d / R) - t * Math.Sin(d / R)).Normalized);
            var res = Run(probe, s, pts.Select(q => In(q, q, l, ang, Shadow, 1e-4)));
            // the rim's shadow's tip: the last fully dark point whose binding occluder is more than 2 km back (nearer, it is
            // the ground's own small relief), then the first fully lit one beyond it
            var lastDark = -1;
            for (var i = 0; i < res.Length; i++) if (res[i].S <= .1 && res[i].OccluderKm > 2) lastDark = i;
            if (lastDark < 0) log.WriteLine(string.Join(" ", Enumerable.Range(0, res.Length / 100).Select(i => $"{i * 2.0:0}:{res[i * 100].S:0.00}/{res[i * 100].OccluderKm:0}/{res[i * 100].HKm:0.0}")));
            Assert.True(lastDark > 0 && lastDark < res.Length - 20, $"no shadow tip at {elDeg:0.0}° (last dark {lastDark})");
            var firstLit = lastDark;
            while (firstLit < res.Length - 1 && res[firstLit].S < .9) firstLit++;
            var w = (firstLit - lastDark) * .02;
            // the edge is the star's disc of radius ang seen past the occluder t* km away, on ground the ray meets at
            // incidence γ: its 10–90% width is 2·0.687·ang·t*/sin γ, with γ the star's elevation plus the twin's ground
            // slope along the line at the tip
            var mid = (lastDark + firstLit) / 2;
            var occ = res[mid].OccluderKm;
            double Hat(int i) => HalogenTerrain.HeightKm(W, pts[Math.Clamp(i, 0, pts.Count - 1)], 1e-4);
            var slope = Math.Atan((Hat(mid + 25) - Hat(mid - 25)) / 1.0);   // rising away from the rim
            var gamma = el + slope;
            var pred = 2 * .687 * ang * occ / Math.Sin(gamma);
            log.WriteLine($"star {elDeg:0.0}° up: tip {(mid * .02 - rimKm):0.00} km past the floor point, penumbra 10–90% {w:0.000} km, occluder {occ:0.00} km away, ground slope {slope * 180 / Math.PI:0.0}°, predicted {pred:0.000} km");
            widths.Add((elDeg, occ, w, pred, w * Math.Sin(gamma)));
            // in the shadow, darker than a lit neighbour beyond its tip (all terms on, so the sky and bounce are there too):
            // the nearest points 200 m or more either side whose own slope faces the star
            int inS = lastDark - 10, outS = firstLit + 10;
            while (inS > 0 && res[inS].MuL < .2) inS--;
            while (outS < res.Length - 1 && res[outS].MuL < .2) outS++;
            var pair = Run(probe, s, [In(pts[inS], pts[inS], l, ang, All, 1e-4), In(pts[outS], pts[outS], l, ang, All, 1e-4)]);
            log.WriteLine($"  in the shadow {(lastDark - inS) * .02:0.00} km inside: {Lum(pair[0].Radiance):g4} (N·l {pair[0].MuL:0.00}, S {pair[0].S:0.00}); lit {(outS - firstLit) * .02:0.00} km beyond: {Lum(pair[1].Radiance):g4} (N·l {pair[1].MuL:0.00}, S {pair[1].S:0.00})");
            Assert.True(Lum(pair[0].Radiance) < .5 * Lum(pair[1].Radiance), $"at {elDeg:0.0}°: the shadowed point is not darker than its lit neighbour");
        }
        foreach (var (el, occ, w, pred, _) in widths)
            Assert.True(Math.Abs(w / pred - 1) < .35, $"at {el:0.0}°: penumbra {w:0.000} km against {pred:0.000} km for a {ang} rad star {occ:0.00} km past the ridge");
        // across the beam (the ground's width times sin γ, so the ground's own tilt is out of it) the penumbra widens with
        // the occluder's distance
        var byOcc = widths.OrderBy(x => x.Occ).ToArray();
        log.WriteLine("across the beam: " + string.Join(", ", byOcc.Select(x => $"{x.Across * 1e3:0} m at {x.Occ:0.0} km ({x.Across / x.Occ / (2 * .687 * ang):0.00} of the disc's)")));
        for (var i = 1; i < byOcc.Length; i++)
            Assert.True(byOcc[i].Across > byOcc[i - 1].Across, "the penumbra does not widen with the occluder's distance");
    }

    [Fact]
    public void Bounce_AddsLight()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Scene();
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        // concave places: random points whose terrain hides more than a fifth of the sky, the star 30° up
        var rng = new Random(11);
        var cands = Enumerable.Range(0, 4000).Select(_ => RandomDir(rng)).ToArray();
        var ls = cands.Select(q => { var (e1, e2) = Frame(q); return (e1 * .866 + q * .5).Normalized; }).ToArray();
        var on = Run(probe, s, cands.Select((q, i) => In(q, q, ls[i], .005, All)));
        log.WriteLine($"V over {cands.Length} random points: min {on.Min(x => x.V):0.000}, 5th percentile {on.Select(x => x.V).OrderBy(v => v).ElementAt(cands.Length / 20):0.000}, median {on.Select(x => x.V).OrderBy(v => v).ElementAt(cands.Length / 2):0.000}");
        var pick = Enumerable.Range(0, cands.Length).Where(i => on[i].V < .9 && on[i].Curv < 0).OrderBy(i => on[i].V).Take(10).ToArray();
        Assert.True(pick.Length >= 4, $"only {pick.Length} concave places");
        var off = Run(probe, s, pick.Select(i => In(cands[i], cands[i], ls[i], .005, All & ~Bounce)));
        for (var k = 0; k < pick.Length; k++)
        {
            var p = on[pick[k]];
            var d = Lum(p.Radiance) - Lum(off[k].Radiance);
            // the most the walls can return: the rock's albedo, times the blocked fraction, times a wall square to the star
            // and under the whole sky (ρ/π·(E⊥ + E_sky)) — the albedo × lit-fraction bound
            var bound = Lum(p.Rho * (float)p.Blocked * p.Rho / MathF.PI * (p.EPerp + p.ESky));
            log.WriteLine($"place {k}: V {p.V:0.000}, blocked {p.Blocked:0.000}, curv {p.Curv:0.000}, S {p.S:0.00}: on {Lum(p.Radiance):g4}, off {Lum(off[k].Radiance):g4}, bounce {d:g4} (part {Lum(p.Bounce):g4}), bound {bound:g4}");
            Assert.True(d > 0, $"place {k}: the bounce adds nothing ({d:g4})");
            Assert.True(d < bound, $"place {k}: the bounce {d:g4} exceeds the albedo × lit-fraction bound {bound:g4}");
        }
    }

    /// <summary>Fix round 1, I1: under a storm the walls' one bounce is lit by the beam the storm lets through, as the
    /// point itself is — never by the beam before the storm. At the same place with the same star, the beam's bounce with
    /// storms over cover 0.6 is the storm-free bounce times the storms' transmittance of the beam (the walls' lit share
    /// does not change), and never more than albedo × blocked × albedo/π × the beam that arrives.</summary>
    [Fact]
    public void Bounce_UnderStorm_LitByTheBeamThatArrives()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var clear = Scene(); var storm = Scene(cover: .6);
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        var rng = new Random(23);
        var cands = Enumerable.Range(0, 6000).Select(_ => RandomDir(rng)).ToArray();
        var ls = cands.Select(q => { var (e1, _) = Frame(q); return (e1 * .866 + q * .5).Normalized; }).ToArray();
        var a = Run(probe, clear, cands.Select((q, i) => In(q, q, ls[i], .005, All)));
        var b = Run(probe, storm, cands.Select((q, i) => In(q, q, ls[i], .005, All)));
        var pick = Enumerable.Range(0, cands.Length).Where(i => Lum(a[i].Bounce) > 1e-6 && b[i].StormT > .01 && b[i].StormT < .5).Take(40).ToArray();
        log.WriteLine($"{pick.Length} places with a bounce under a storm that lets 1–50% of the beam through");
        Assert.True(pick.Length >= 10, $"only {pick.Length} places under a storm with a bounce");
        foreach (var i in pick)
        {
            double ratio = Lum(b[i].Bounce) / Lum(a[i].Bounce), T = b[i].StormT;
            var bound = Lum(b[i].Rho * b[i].Blocked * b[i].Rho / MathF.PI * b[i].EPerp * b[i].StormT);
            Assert.True(Math.Abs(ratio - T) < .02 * Math.Max(T, .05), $"the bounce under a storm passing {T:0.000} of the beam is {ratio:0.000} of the clear one");
            Assert.True(Lum(b[i].Bounce) <= bound * 1.001, $"the bounce {Lum(b[i].Bounce):g4} exceeds the arriving beam's bound {bound:g4}");
        }
    }

    /// <summary>Fix round 1, I4: Ruling AK's anchored float path, as the frame runs it — the shadow's and the horizon's
    /// samples from the point relative to the world's anchor (halAltF's anchored branch) — gives the unanchored path's S
    /// and V near the anchor.</summary>
    [Fact]
    public void Anchored_MatchesUnanchored()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var s = Scene();
        using var probe = HalogenTerrainTests.Probe.InKerrsLibrary();
        var rng = new Random(31);
        int n = 0, shaded = 0, partial = 0, terminator = 0; double worstS = 0, worstV = 0, sumS = 0;
        for (var c = 0; c < 6; c++)
        {
            var qc = RandomDir(rng);
            var hc = HalogenTerrain.HeightKm(W, qc, 1e-6);
            var worlds = (GpuWorld[])s.Worlds.Clone();
            HalogenTerrain.AnchorInto(ref worlds[0], W, qc * (1 + (hc + 2) / R));
            var sa = (worlds, s.Looks, s.Lakes);
            var (e1, e2) = Frame(qc);
            var l = (e1 * Math.Cos(.1) + qc * Math.Sin(.1)).Normalized;             // the star 6° up: long shadows
            var pts = Enumerable.Range(0, 300).Select(_ =>
            {
                double r = 3 * Math.Sqrt(rng.NextDouble()) / R, ph = 2 * Math.PI * rng.NextDouble();
                return (qc * Math.Cos(r) + (e1 * Math.Cos(ph) + e2 * Math.Sin(ph)) * Math.Sin(r)).Normalized;
            }).ToArray();
            var u = Run(probe, s, pts.Select(q => In(q, q, l, .005, Shadow | Ao, 1e-6)));
            var v = Run(probe, sa, pts.Select(q => In(q, q, l, .005, Shadow | Ao, 1e-6, anchored: true)));
            for (var i = 0; i < pts.Length; i++)
            {
                Assert.True(v[i].Anchored == 1, "the probe did not run the anchored path");
                // at the terminator the two normals (unanchored float at planet scale is the noisier) can put N·l on
                // either side of 0, where S is not asked for at all: those points say nothing about the shadow's path
                if (Math.Min(Math.Abs(u[i].MuL), Math.Abs(v[i].MuL)) < .03) { terminator++; continue; }
                worstS = Math.Max(worstS, Math.Abs(v[i].S - u[i].S)); worstV = Math.Max(worstV, Math.Abs(v[i].V - u[i].V));
                sumS += Math.Abs(v[i].S - u[i].S); n++;
                if (u[i].S < .99) shaded++;
                if (Math.Abs(v[i].S - u[i].S) > .1) log.WriteLine($"  anchor {c} point {i}: S {u[i].S:0.000} unanchored, {v[i].S:0.000} anchored; occluder {u[i].OccluderKm:0.000} / {v[i].OccluderKm:0.000} km; N·l {u[i].MuL:0.000} / {v[i].MuL:0.000}; h {u[i].HKm:0.0000} / {v[i].HKm:0.0000} km; {Math.Acos(Math.Min(D3.Dot(pts[i], qc), 1)) * R:0.00} km from the anchor");
                if (u[i].S > .01 && u[i].S < .99) partial++;
            }
        }
        log.WriteLine($"{n} points within 3 km of six anchors ({shaded} shaded, {partial} in a penumbra; {terminator} at the terminator left out): |ΔS| worst {worstS:0.0000}, mean {sumS / n:0.00000}; |ΔV| worst {worstV:0.0000}");
        Assert.True(shaded > n / 40, $"only {shaded} of {n} points are shaded: the comparison says little about S");
        Assert.True(worstV < .02, $"V differs by {worstV:0.000} between the anchored and unanchored paths");
        Assert.True(sumS / n < .005 && worstS < .15, $"S differs by {worstS:0.000} (mean {sumS / n:0.0000}) between the anchored and unanchored paths");
    }
}
