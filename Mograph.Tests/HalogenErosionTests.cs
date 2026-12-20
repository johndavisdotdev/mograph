using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The erosion filter (Task 5b): the analytic gradient the base height now returns, the gullies cut along it, and the
/// objective terrain statistics that say whether the result reads as a weathered rocky world (Ruling AM).
/// <para>Reimplemented from the published description of Johansen's <i>Advanced Terrain Erosion Filter</i> (March 2026)
/// and the lineage behind it — IQ's derivative-damped fBm, guil's Gavoronoise, Clay John's eroded terrain noise (2018),
/// Fewes (2023). No line of the MPL-2.0 reference is in this repository (Ruling AI); see
/// <see cref="HalogenErosion"/>'s own summary for what is reproduced and the adaptations this renderer forced.</para>
/// </summary>
public class HalogenErosionTests(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();
    static double R => W.RadiusKm;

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

    static D3 Step(D3 q, D3 e, double radians) => (q * Math.Cos(radians) + e * Math.Sin(radians)).Normalized;

    static double H(D3 q, double fp, bool erode) => HalogenTerrain.GroundAt(W, q, fp, erode).Km;

    /// <summary>The footprint the gradient's own field is band-limited to (38.8 km).</summary>
    static double CoarseFp => HalogenErosion.GradFp;

    /// <summary>The field the gradient is the gradient of: the land at <see cref="CoarseFp"/> with the ridged crests
    /// rounded, which <see cref="HalogenTerrain.LandGradient"/> returns beside the gradient itself.</summary>
    static double Soft(D3 q) { HalogenTerrain.LandGradient(W, q, CoarseFp, out var land); return land; }

    // ────────────────────────────── the gradient ──────────────────────────────

    [Fact]
    public void Gradient_MatchesCentralDifferences_OfTheFieldItIsTheGradientOf()
    {
        // IQ's morenoise: each octave returns its value and its partials, and the partials sum the way the values do —
        // except through abs(), where the chain rule has to run through the ridged shaping and on through the damping
        // weight that carries it into every later octave. This is the test of that whole chain, of the warp's Jacobian,
        // and of the chain rule through every expression in the land composition.
        //
        // The field is not everywhere differentiable: abs() appears in both rift fields, so on the curves where a field
        // crosses zero the derivative is set-valued and a central difference returns the average of the two sides. (Those
        // curves lie where the canyon shaping is flat, so the gradient is continuous across them; and the canyons' union,
        // max(c1, c2) in the height, is the smooth c1 + c2 − c1·c2 in this field, Ruling BY.) Where the analytic value and
        // the difference disagree at all, then, the test asks the only question that has an answer there: does the
        // analytic value lie between the two one-sided derivatives?
        var rng = new Random(5021);
        // the step is a fixed fraction of the field's footprint, deep inside its smooth band: 68 m against the 38.9 km it
        // was until Ruling CC, 8 m against today's 4.66 km. A central difference's error is O((ε/fp)²) of the derivative,
        // so a step fixed in metres would grow that error with the square of every refinement of the field
        var eps = CoarseFp / 575;
        double worst = 0, worstRel = 0;
        var rels = new List<double>();
        int kinks = 0, outside = 0;
        for (var i = 0; i < 400; i++)
        {
            var q = RandomDir(rng);
            var g = HalogenTerrain.LandGradient(W, q, CoarseFp, out _);
            var (e1, e2) = Frame(q);
            foreach (var e in (D3[])[e1, e2])
            {
                double hm = Soft(Step(q, e, -eps)), h0 = Soft(q), hp = Soft(Step(q, e, eps));
                var fd = (hp - hm) / (2 * eps);
                var an = D3.Dot(g, e);
                var err = Math.Abs(an - fd);
                var rel = err / Math.Max(Math.Abs(fd), 1e-3);
                rels.Add(rel);
                worst = Math.Max(worst, err);
                worstRel = Math.Max(worstRel, rel);
                if (rel <= 1e-3) continue;
                kinks++;
                double left = (h0 - hm) / eps, right = (hp - h0) / eps;
                var pad = .02 * Math.Max(Math.Abs(left), Math.Abs(right)) + 1e-3;   // the one-sided difference's own O(ε) error
                if (an < Math.Min(left, right) - pad || an > Math.Max(left, right) + pad)
                {
                    outside++;
                    log.WriteLine($"   not in the bracket: analytic {an:0.000}, one-sided {left:0.000} and {right:0.000}");
                }
            }
        }
        rels.Sort();
        log.WriteLine($" 800 directional derivatives against a {eps * R * 1000:0.0} m central difference: relative error median {rels[400]:0.0e+0}, "
            + $"99th {rels[792]:0.0e+0}, worst {worstRel:0.0e+0}; worst absolute {worst:0.000e+0} km per radian");
        log.WriteLine($" {kinks} of 800 disagree by over 1e-3 of the derivative, {outside} of them outside the bracket the "
            + "field's own abs() kinks allow");
        Assert.True(rels[792] < 1e-3, $"the 99th percentile relative error is {rels[792]:0.0e+0}");
        Assert.Equal(0, outside);
    }

    [Fact]
    public void Gradient_IsTangential_AndIsTheSlopeTheGulliesFollow()
    {
        // the gradient the filter uses is projected onto the sphere: a radial part would turn the stripes out of the
        // surface. And this records the slope distribution the filter's amplitude is scaled by.
        var rng = new Random(7717);
        double worstRadial = 0;
        var slopes = new List<double>();
        for (var i = 0; i < 2000; i++)
        {
            var q = RandomDir(rng);
            var g = HalogenTerrain.GroundAt(W, q, 1e-5, true).GradKm;
            if (g.Length == 0) continue;
            worstRadial = Math.Max(worstRadial, Math.Abs(D3.Dot(g, q)) / g.Length);
            slopes.Add(g.Length / R);
        }
        slopes.Sort();
        log.WriteLine($" the land slope the gullies follow, {slopes.Count} places: median {slopes[slopes.Count / 2]:0.000}, "
            + $"90th {slopes[slopes.Count * 9 / 10]:0.000}, 99th {slopes[slopes.Count * 99 / 100]:0.000}, max {slopes[^1]:0.000} "
            + $"(the amplitude saturates at {HalogenErosion.SlopeFull})");
        log.WriteLine($" worst radial component of the tangential gradient: {worstRadial:0.0e+0} of its length");
        Assert.True(worstRadial < 1e-12);
    }

    // ────────────────────────────── the filter ──────────────────────────────

    [Fact]
    public void Erosion_Carves_AndStaysInsideItsAmplitudeLadder()
    {
        // the published filter returns a delta, not a height: a signed lift/carve magnitude times an extruded sine whose
        // cosine half is the height offset. Read as a carve, (1 − cos) is one-sided, so the delta never raises the
        // ground and never cuts deeper than twice the ladder's own total.
        var rng = new Random(331);
        double ladder = 0;
        for (var j = 0; j < HalogenErosion.Octaves; j++)
            ladder += Math.Abs(HalogenErosion.Lift) * HalogenErosion.Amplitude(W, j, HalogenErosion.SlopeFull);
        double lo = 0, hi = 0, sum = 0;
        int n = 0, cut = 0;
        for (var i = 0; i < 4000; i++)
        {
            var d = HalogenTerrain.GroundAt(W, RandomDir(rng), 1e-6, true).ErosionKm;
            lo = Math.Min(lo, d); hi = Math.Max(hi, d); sum += d; n++;
            if (d < -1e-6) cut++;
        }
        log.WriteLine($" the filter's delta over 4000 places: {lo * 1000:0} m to {hi * 1000:0} m, mean {sum / n * 1000:0.0} m; "
            + $"{100.0 * cut / n:0.0}% of places are cut into; the ladder's stripe total is {ladder * 1000:0} m, so the "
            + $"carve's bound is {2 * ladder * 1000:0} m");
        Assert.True(hi <= 1e-9, "a carve may not raise the ground anywhere");
        Assert.True(sum / n < -.01, "a carving magnitude must leave the mean well below zero");
        Assert.True(-lo <= 2 * ladder * 1.001, $"the delta left its ladder: {lo}..{hi} against −{2 * ladder}");
    }

    /// <summary>A footprint at which exactly one gully octave is laid: octave 0's band is open (0.54), octave 1's closed.</summary>
    const double OneOctaveFp = 1e-3;

    /// <summary>
    /// The slope an octave forwards against the slope of the carve it lays, at 1000 sloped places with one octave laid:
    /// <c>f</c>, the forwarded slope's component along the across-slope direction, and <c>fd</c>, a central difference of
    /// the octave's own carve along that direction, the land gradient held — so the difference sees the stripes the
    /// octave cut and nothing else. <c>lay(q, g)</c> is the ladder (twin or shader), returning the carve and the slope
    /// left. Returns the least-squares gain of fd on f (1 when the forwarded slope is the carve's own) and their
    /// correlation.
    /// <para>They are not equal place by place, and are not meant to be: the published filter forwards the extruded
    /// sine's sine half, the derivative of the stripes with the cells' blend weights held, while the difference also sees
    /// the quintic blend turning from one cell's stripes to the next. That term is a sum of cosines of the cells'
    /// independent random phases, uncorrelated with the sine half, so it adds scatter and no gain.</para>
    /// </summary>
    static (double Gain, double Corr, double SignAgree, int N) ForwardedAgainstCarved(Func<D3[], D3[], (double Delta, D3 Left)[]> lay)
    {
        var rng = new Random(1601);
        var qs = new List<D3>();
        var gs = new List<D3>();
        while (qs.Count < 1000)
        {
            var q = RandomDir(rng);
            var g0 = HalogenTerrain.LandGradient(W, q, OneOctaveFp, out _);
            var g = g0 - q * D3.Dot(q, g0);
            if (g.Length / R < .02) continue;
            qs.Add(q); gs.Add(g);
        }
        var h = .02 / HalogenErosion.PowFrom;                       // a fiftieth of octave 0's cell
        var at = new D3[3 * qs.Count];
        var gIn = new D3[3 * qs.Count];
        var across = new D3[qs.Count];
        for (var i = 0; i < qs.Count; i++)
        {
            across[i] = D3.Cross(qs[i], gs[i].Normalized).Normalized;
            at[3 * i] = qs[i]; at[3 * i + 1] = Step(qs[i], across[i], h); at[3 * i + 2] = Step(qs[i], across[i], -h);
            gIn[3 * i] = gIn[3 * i + 1] = gIn[3 * i + 2] = gs[i];
        }
        var r = lay(at, gIn);
        double ff = 0, fdfd = 0, ffd = 0;
        var agree = 0;
        for (var i = 0; i < qs.Count; i++)
        {
            var f = D3.Dot(r[3 * i].Left - gs[i], across[i]);
            var fd = (r[3 * i + 1].Delta - r[3 * i + 2].Delta) / (2 * h);
            ff += f * f; fdfd += fd * fd; ffd += f * fd;
            if (Math.Sign(f) == Math.Sign(fd)) agree++;
        }
        return (ffd / ff, ffd / Math.Sqrt(ff * fdfd), agree / (double)qs.Count, qs.Count);
    }

    [Fact]
    public void Gullies_ForwardTheSlopeTheyCarve()
    {
        // The published branching mechanism: each octave's stripes align to the slope the earlier ones left, and the
        // sine half of the extruded sine is that slope's change. The carve is Lift·a·(1 − cos φ), so what an octave
        // leaves is d/dθ of that — +Lift·a·Phase·fk·sin φ — and a forwarded slope of the other sign turns the next
        // octave's grooves toward the ridges instead of down into the groove it is cut into. Shader and twin share the
        // ladder line for line, so parity cannot see a shared sign: this asks the twin's ladder for the slope it forwards
        // and checks it against the slope of the carve it actually laid.
        Assert.True(HalogenErosion.Band(0, OneOctaveFp) > 0 && HalogenErosion.Band(1, OneOctaveFp) == 0);
        var (gain, corr, agree, n) = ForwardedAgainstCarved((qs, gs) =>
        {
            var r = new (double, D3)[qs.Length];
            Parallel.For(0, qs.Length, i =>
            {
                var d = HalogenErosion.Gullies(W, qs[i], OneOctaveFp, gs[i], out var left);
                r[i] = (d, left);
            });
            return r;
        });
        log.WriteLine($" twin, {n} places, one octave: the carve's slope across the slope against the slope forwarded — "
            + $"gain {gain:0.000}, correlation {corr:0.000}, same sign at {100 * agree:0.0}%");
        Assert.True(gain is > .9 and < 1.1, $"the forwarded slope is {gain:0.000} times the carve's own");
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void GpuGullies_ForwardTheSlopeTheyCarve()
    {
        // Gullies_ForwardTheSlopeTheyCarve on the shader's own ladder (halEroGullies through halogen_gully_probe): the
        // two sides share the ladder line for line, so each has to be checked against its own carve, not against the
        // other. Unanchored and in float; the step is a fiftieth of a cell, where a float direction's rounding is 0.4%
        // of the difference.
        Assert.True(HalogenErosion.Band(0, OneOctaveFp) > 0 && HalogenErosion.Band(1, OneOctaveFp) == 0);
        var worlds = new[] { HalogenPack.Pack(W, 3100) };
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var (gain, corr, agree, n) = ForwardedAgainstCarved((qs, gs) =>
                {
                    var input = new System.Numerics.Vector4[2 * qs.Length];
                    for (var i = 0; i < qs.Length; i++)
                    {
                        input[2 * i] = new((float)qs[i].X, (float)qs[i].Y, (float)qs[i].Z, (float)OneOctaveFp);
                        input[2 * i + 1] = new((float)gs[i].X, (float)gs[i].Y, (float)gs[i].Z, 0);
                    }
                    return probe.Gullies(worlds, input);
                });
                log.WriteLine($" {probe}, {n} places, one octave: gain {gain:0.000}, correlation {corr:0.000}, same sign at "
                    + $"{100 * agree:0.0}%");
                Assert.True(gain is > .9 and < 1.1, $"{probe}: the forwarded slope is {gain:0.000} times the carve's own");
            }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void ErosionSwitch_TurnsTheFilterOff_InTheTwinAndTheShader()
    {
        // Ruling BO: a world-level switch, the planet layer's "erosion", that the shader's render path and the twin both
        // honour — the twin places the camera, so a switch only the shader read would put an erosion-off camera inside
        // eroded rock, or over it. Off, every height is the base field's to the last bit, on both sides and on both of the
        // shader's paths. And a world block whose basin-depth plane is absent (lake.w < 0) erodes nothing either: the fade
        // cannot be read, and full erosion is not what "no plane" means.
        var off = W with { Erosion = 0 };
        var rng = new Random(2468);
        const double fp = 1e-7;
        var qs = new List<D3>();
        while (qs.Count < 200)
        {
            var q = RandomDir(rng);
            if (HalogenTerrain.GroundAt(W, q, fp, true).ErosionKm != 0) qs.Add(q);
        }
        foreach (var q in qs)
        {
            var t = HalogenTerrain.GroundAt(off, q, fp, true);
            Assert.Equal(0, t.ErosionKm);
            Assert.Equal(H(q, fp, false), t.Km);
        }

        var n = qs.Count;
        var worlds = new GpuWorld[3 * n];
        var input = new List<System.Numerics.Vector4>();
        var rels = new D3[n];
        for (var i = 0; i < n; i++)
        {
            var cam = qs[i] * (1 + (H(qs[i], fp, true) + 1) / R);
            worlds[i] = HalogenTerrainTests.WorldAt(cam);
            worlds[n + i] = HalogenPack.Pack(off, 3100);
            HalogenTerrain.AnchorInto(ref worlds[n + i], off, cam);
            worlds[2 * n + i] = worlds[i];
            var a = new D3(worlds[i].Anchor.X, worlds[i].Anchor.Y, worlds[i].Anchor.Z);
            rels[i] = qs[i] * (1 + H(qs[i], fp, true) / R) - a;
        }
        var lakes = HalogenTerrainTests.Plane(worlds);
        for (var i = 0; i < n; i++) worlds[2 * n + i].Lake = worlds[2 * n + i].Lake with { W = -1 };
        // per mode (1 float, 2 df64): the on world with erosion off (the base field), then with it on; the off world and
        // the plane-less world with it on
        foreach (var mode in (int[])[1, 2])
            foreach (var (world, erosion) in ((int, int)[])[(0, 1), (0, 0), (n, 0), (2 * n, 0)])
                for (var i = 0; i < n; i++)
                {
                    input.Add(new((float)rels[i].X, (float)rels[i].Y, (float)rels[i].Z, (float)fp));
                    input.Add(new(1, world + i, mode, erosion));
                }
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var h = probe.Heights(worlds, lakes, [.. input]);
                for (var m = 0; m < 2; m++)
                {
                    int at = 4 * n * m, carved = 0;
                    for (var i = 0; i < n; i++)
                    {
                        double bare = h[at + i], on = h[at + n + i], switchedOff = h[at + 2 * n + i], noPlane = h[at + 3 * n + i];
                        if (on != bare) carved++;
                        Assert.True(switchedOff == bare, $"{probe}, mode {m + 1}: the switched-off world is {(switchedOff - bare) * 1e6:0.000} mm off the base field");
                        Assert.True(noPlane == bare, $"{probe}, mode {m + 1}: the plane-less world is {(noPlane - bare) * 1e6:0.000} mm off the base field");
                    }
                    log.WriteLine($" {probe}, mode {m + 1}: with the switch on, {carved} of {n} places are carved; off, and with no plane, none");
                    Assert.True(carved > n * 9 / 10, $"{probe}: only {carved} of {n} places carved with the switch on");
                }
            }
    }

    [Fact]
    public void BasinDepth_IsTheLakeMapsOwn_NotASecondFlood()
    {
        // Rulings AW and AO: the lake map's one priority flood yields the levels and the depth together, for the gas pools
        // and the erosion fade alike — "do not flood the planet a second time". The fade's plane is therefore the lake
        // map's Depth coarsened by DepthStep (a block mean, which keeps it smooth at the plane's 23.7 km), its grid is the
        // lake map's divided by DepthStep, and every cell is that block's mean exactly.
        var map = HalogenLakes.Of(W);
        var plane = HalogenErosion.Of(W);
        const int k = HalogenErosion.DepthStep;
        Assert.Equal(map.Width / k, plane.Width);
        Assert.Equal(map.Height / k, plane.Height);
        double worst = 0;
        for (var j = 0; j < plane.Height; j++)
            for (var i = 0; i < plane.Width; i++)
            {
                double sum = 0;
                for (var b = 0; b < k; b++)
                    for (var a = 0; a < k; a++) sum += map.Depth[(j * k + b) * map.Width + i * k + a];
                // the plane holds floats, as the lake map does: the block's mean rounded once
                worst = Math.Max(worst, Math.Abs(plane.Km[j * plane.Width + i] - (float)(sum / (k * k))));
            }
        log.WriteLine($" the plane ({plane.Width}×{plane.Height}) against the lake map's Depth ({map.Width}×{map.Height}) "
            + $"block by block: worst {worst * 1e6:0.000} mm");
        Assert.True(worst == 0, $"the plane is {worst * 1000:0.000} m off the lake map's own depth");
    }

    [Fact]
    public void Erosion_IsAbsent_OnFlatGround_InBasins_AndAtTheFieldsFloor()
    {
        // three suppressions. The amplitude is proportional to the slope, so level ground keeps no gullies and (this is
        // the cost control that matters) skips the filter altogether. The basin-depth fade — which replaces the
        // published altitude fade, Ruling BH — takes them out of a closed basin's floor, where nothing drains and so
        // nothing cuts. And the base-level guard takes them out within reach of the lowest height the field may reach,
        // which is what keeps the field's bound a bound by construction.
        Assert.Equal(0, HalogenErosion.Weight(W, 0, 0, 0));                        // no slope, no gully
        Assert.Equal(0, HalogenErosion.Fade(HalogenErosion.BasinKm, HalogenErosion.FloorKm));
        Assert.Equal(0, HalogenErosion.Fade(0, 0));
        Assert.Equal(1, HalogenErosion.Fade(0, HalogenErosion.FloorKm));
        Assert.True(HalogenErosion.Fade(HalogenErosion.BasinKm * .5, HalogenErosion.FloorKm) is > .4 and < .6);
        Assert.Equal(0, HalogenErosion.DeltaKm(W, new D3(0, 0, 1), 0, -W.RiftKm - 1, out _));

        var rng = new Random(9091);
        var plane = HalogenErosion.Of(W);
        double deepest = 0, inBasins = 0, onFreeGround = 0;
        int basins = 0, free = 0;
        for (var i = 0; i < 3000; i++)
        {
            var q = RandomDir(rng);
            var d = Math.Abs(HalogenTerrain.GroundAt(W, q, 1e-6, true).ErosionKm);
            var depth = plane.At(q);
            deepest = Math.Max(deepest, depth);
            if (depth > HalogenErosion.BasinKm) { inBasins += d; basins++; } else if (depth <= 0) { onFreeGround += d; free++; }
        }
        log.WriteLine($" the basin-depth plane is {plane.Width}×{plane.Height} ({plane.Km.Length * 4 / 1024} KiB a world), "
            + $"deepest cell sampled {deepest:0.00} km");
        log.WriteLine($" mean |delta| in basins over {HalogenErosion.BasinKm} km deep ({basins} places): "
            + $"{inBasins / Math.Max(basins, 1) * 1000:0.00} m; on free-draining ground ({free} places): "
            + $"{onFreeGround / Math.Max(free, 1) * 1000:0.0} m");
        Assert.Equal(0, inBasins);
    }

    [Fact]
    public void Erosion_SkipsTheGradientPass_WhereNoGullyCanSurvive()
    {
        // The gradient pass is the filter's cost, so the two places where no gully can be laid are decided before it.
        // Where the band limit has closed every octave (the coarsest's cells under 1.25 footprints, 4.6 km), and where the
        // ground lies at least BasinKm under its local base level, which zeroes the fade whatever the land height is — so
        // even a land height the fade could not read (NaN) leaves the gradient pass unrun there. Ruling BJ (iii), (iv).
        var rng = new Random(7130);
        var plane = HalogenErosion.Of(W);
        D3 steep = default, basin = default;
        while (steep.Length == 0 || basin.Length == 0)
        {
            var q = RandomDir(rng);
            var g = HalogenTerrain.GroundAt(W, q, 1e-6, true);
            if (steep.Length == 0 && g.GradKm.Length / R > .1 && g.ErosionKm != 0) steep = q;
            if (basin.Length == 0 && plane.At(q) >= HalogenErosion.BasinKm) basin = q;
        }
        var closed = 2 / (2.5 * HalogenErosion.PowFrom) * 1.0001;
        Assert.Equal(0, HalogenErosion.Band(0, closed));
        Assert.Equal(0, HalogenErosion.DeltaKm(W, steep, closed, HalogenTerrain.GroundAt(W, steep, closed, false).LandKm,
            out var g1));
        Assert.Equal(default, g1);                                                       // the gradient pass never ran
        Assert.Equal(0, HalogenErosion.DeltaKm(W, basin, 1e-6, double.NaN, out var g2));
        Assert.Equal(default, g2);
        Assert.Equal(0, HalogenErosion.DeltaKm(W, basin, 1e-6, 5, out var g3));
        Assert.Equal(default, g3);
    }

    [Fact]
    public void Erosion_DoesNotMoveWithTheCamera_ButForTheBandLimit()
    {
        // Ruling BJ. A gully is seen by its shading: its slope a/λ does not depend on the distance, and its width λ stays
        // resolved until its cells fall under the footprint. So the only law by which the filter changes with the
        // footprint is the band limit every octave of this terrain fades by: the weight is the band times a factor that
        // does not see the footprint at all, and wherever the bands are whole the carve is the carve at the camera. A
        // distance taper (Task 5b's first round) failed both, and showed as a smooth band travelling with the camera.
        double[] slopes = [.001, .005, .02, .05, .1, .2, .35, .6];
        double[] fps = [0, 1e-9, 1e-7, 1e-6, 1e-5, 1e-4, 1e-3, 1.5e-3];
        for (var j = 0; j < HalogenErosion.Octaves; j++)
            foreach (var slope in slopes)
            {
                var near = HalogenErosion.Weight(W, j, 0, slope);
                foreach (var fp in fps)
                    Assert.Equal(HalogenErosion.Band(j, fp) * near, HalogenErosion.Weight(W, j, fp, slope), 12);
            }
        // the footprint at which even the finest octave's band is still whole: 136 m
        var whole = 1 / (2.5 * HalogenErosion.PowFrom * Math.Pow(HalogenTerrain.Lacunarity, HalogenErosion.Octaves - 1));
        Assert.Equal(1, HalogenErosion.Band(HalogenErosion.Octaves - 1, whole), 9);

        var rng = new Random(4242);
        var qs = new List<D3>();
        while (qs.Count < 300)
        {
            var q = RandomDir(rng);
            if (HalogenTerrain.GroundAt(W, q, 1e-6, true).GradKm.Length / R > .05) qs.Add(q);
        }
        log.WriteLine($"  footprint   octaves   |delta| mean   (300 sloped places; every band whole up to {whole * R * 1000:0} m)");
        var means = new List<double>();
        foreach (var fpM in (double[])[.5, 5, 50, 136, 500, 5000, 50000])
        {
            var fp = fpM / 1000 / R;
            double oct = 0, mag = 0;
            foreach (var q in qs)
            {
                var t = HalogenTerrain.GroundAt(W, q, fp, true);
                oct += HalogenErosion.OctavesAt(W, fp, HalogenTerrain.GroundAt(W, q, 1e-6, true).GradKm.Length / R);
                mag += Math.Abs(t.ErosionKm);
            }
            log.WriteLine($" {fpM,10:0.0} m   {oct / qs.Count,5:0.00}   {mag / qs.Count * 1000,10:0.0} m");
            means.Add(mag / qs.Count);
        }
        // up to the bands' edge the carve is the near one (the land under it moves a little with the footprint — its
        // strata fade — and the base-level guard reads that, so not to the last bit)
        for (var i = 1; i < 4; i++) Assert.True(Math.Abs(means[i] - means[0]) <= 1e-3 * means[0], $"{means[i]} against {means[0]}");
        Assert.Equal(0, HalogenErosion.OctavesAt(W, 50000d / 1000 / R, .3));
    }

    [Fact]
    public void Erosion_SkipsLevelGround_ByAnAmplitudeFloor()
    {
        // The floor that replaces the taper's other job: a view-independent fade in absolute height, between AmpLoKm and
        // AmpHiKm, so an octave too shallow to tilt the ground visibly is not laid, and level ground lays none at all.
        // The floor must sit under what can be seen: at its top a groove of the finest octave tilts the ground by
        // Lift·a·Phase/λ, and under a sun 30° up a tilt δ moves n·l by up to δ/sin 30° of itself — 0.2° is 0.7%, about
        // two grey levels of a mid-tone. Above that the floor would be cutting grooves the frame could show.
        var lam = HalogenErosion.WavelengthKm(W);
        for (var j = 0; j < HalogenErosion.Octaves; j++)
        {
            double SlopeFor(double aKm) => aKm / (HalogenErosion.Depth * lam * Math.Pow(HalogenErosion.Gain, j));
            Assert.Equal(0, HalogenErosion.Weight(W, j, 0, SlopeFor(HalogenErosion.AmpLoKm * .999)));
            Assert.Equal(1, HalogenErosion.Weight(W, j, 0, SlopeFor(HalogenErosion.AmpHiKm * 1.001)), 9);
            var mid = HalogenErosion.Weight(W, j, 0, SlopeFor((HalogenErosion.AmpLoKm + HalogenErosion.AmpHiKm) / 2));
            Assert.True(mid is > .4 and < .6, $"octave {j}: {mid} halfway through the floor");
        }
        var finest = HalogenErosion.Lift * HalogenErosion.AmpHiKm * HalogenErosion.Phase
            / (lam / Math.Pow(HalogenTerrain.Lacunarity, HalogenErosion.Octaves - 1));
        var tilt = Math.Abs(Math.Atan(finest)) * 180 / Math.PI;
        log.WriteLine($" at the floor's top the finest octave's grooves tilt the ground by {tilt:0.00}°, the coarsest's by "
            + $"{Math.Abs(Math.Atan(HalogenErosion.Lift * HalogenErosion.AmpHiKm * HalogenErosion.Phase / lam)) * 180 / Math.PI:0.000}°");
        Assert.True(tilt <= .25, $"the floor's top lets the finest octave go at a {tilt:0.00}° tilt — visible, so not a floor");

        // how much of the planet that is: the octaves laid at the camera, over random land
        var rng = new Random(5150);
        var counts = new int[HalogenErosion.Octaves + 1];
        for (var i = 0; i < 2000; i++)
        {
            var q = RandomDir(rng);
            counts[HalogenErosion.OctavesAt(W, 0, HalogenTerrain.GroundAt(W, q, 1e-6, true).GradKm.Length / R)]++;
        }
        log.WriteLine($" octaves laid at the camera, over 2000 places: {string.Join(", ", counts.Select((c, n) => $"{n}: {c / 20.0:0.0}%"))}");
        Assert.True(counts[0] > 0, "some ground is level enough to skip");
    }

    // ───────────────────── the objective terrain statistics (Ruling AM) ─────────────────────

    /// <summary>
    /// A great-circle transect: n heights spaced evenly over arcKm, centred on a random direction, each evaluated at a
    /// footprint of one sample spacing.
    /// <para>The footprint matters: sampled with every octave on, the series carries structure down to 1.2 m and a
    /// periodogram or a local-minimum count of it is reading its own aliasing. At one spacing the band limit removes
    /// exactly what the sampling cannot represent, which is what makes these two statistics mean anything.</para>
    /// </summary>
    static double[] Transect(Random rng, int n, double arcKm, bool erode, HalogenWorld? world = null)
    {
        var q = RandomDir(rng);
        var (e, _) = Frame(q);
        var fp = arcKm / n / R;
        var h = new double[n];
        var w = world ?? W;
        Parallel.For(0, n, i => h[i] = HalogenTerrain.GroundAt(w, Step(q, e, (i - n * .5) * arcKm / n / R), fp, erode).Km);
        return h;
    }

    /// <summary>The same transect's erosion delta alone, for the filter's own spectrum.</summary>
    static double[] TransectDelta(Random rng, int n, double arcKm)
    {
        var q = RandomDir(rng);
        var (e, _) = Frame(q);
        var fp = arcKm / n / R;
        var h = new double[n];
        Parallel.For(0, n, i => h[i] = HalogenTerrain.GroundAt(W, Step(q, e, (i - n * .5) * arcKm / n / R), fp, true).ErosionKm);
        return h;
    }

    /// <summary>The slope over a 100 m baseline at the given number of random places (<c>Random(seed)</c>), with the filter
    /// off or on, as <see cref="SlopeAngles_StayUnderTheMarchBound"/> measures it: per place, the direction, the slope in
    /// degrees, and the uphill tangent. The march's own guard (HalogenTerrainTests.SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits)
    /// takes its places from here.</summary>
    internal static (D3 Q, double Deg, D3 Up)[] Slopes(int seed, int points, bool erode)
    {
        var r2 = new Random(seed);
        var qs = Enumerable.Range(0, points).Select(_ => RandomDir(r2)).ToArray();
        var res = new (D3, double, D3)[qs.Length];
        Parallel.For(0, qs.Length, i =>
        {
            var q = qs[i];
            var (e1, e2) = Frame(q);
            const double d = .1;                                     // a 100 m baseline
            double gx = (H(Step(q, e1, d / R), 0, erode) - H(Step(q, e1, -d / R), 0, erode)) / (2 * d),
                gy = (H(Step(q, e2, d / R), 0, erode) - H(Step(q, e2, -d / R), 0, erode)) / (2 * d);
            var g = Math.Sqrt(gx * gx + gy * gy);
            res[i] = (q, Math.Atan(g) * 180 / Math.PI, g > 0 ? (e1 * gx + e2 * gy) * (1 / g) : e1);
        });
        return res;
    }

    [Fact]
    public void SlopeAngles_StayUnderTheMarchBound()
    {
        // A guard for the march, not a terrain statistic (the statistic against Mars is SlopeAngles_SpanMarsRange): the
        // field's slope over a 100 m baseline, with the filter off and on, against the slope bound the march's step assumes
        // (Ruling X). Ruling BX: the bound is judged by its effect on the render, so what is asserted is the 99.99th
        // percentile, under the bound; the maximum is logged, not asserted. The maximum is a single place in a million —
        // on this seed the eroded maximum is 60.8° at 200,000 points, 62.8° at 400,000 and over the bound from 600,000 on,
        // and on another seed it is somewhere else — and a wall steeper than the bound costs the march nothing it cannot
        // recover: the step overshoots into the wall, and the first sample under the ground is bisected back. That the
        // march's hits at the steepest places are where a march at twice the bound puts them is
        // HalogenTerrainTests.SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits.
        const int points = 1_000_000;
        var bound = Math.Atan(HalogenTerrain.SlopeBound) * 180 / Math.PI;
        foreach (var erode in (bool[])[false, true])
        {
            var slopes = Slopes(8181, points, erode);
            var degs = slopes.Select(x => x.Deg).ToArray();
            var settles = string.Join(", ", Enumerable.Range(1, points / 200_000).Select(k => $"{degs.Take(k * 200_000).Max():0.0}°"));
            Array.Sort(degs);
            var p9999 = degs[(int)(degs.Length * 9999L / 10000)];
            log.WriteLine($" {(erode ? "eroded" : "before")}: slope over 100 m — median {degs[degs.Length / 2]:0.00}°, "
                + $"90th {degs[degs.Length * 9 / 10]:0.0}°, 99th {degs[degs.Length * 99 / 100]:0.0}°, 99.99th {p9999:0.0}°, "
                + $"max {degs[^1]:0.0}° (of the first 200,000, 400,000, …: {settles}; {degs.Count(x => x >= bound)} places at or over "
                + $"the bound), against the march's bound of {bound:0.0}°");
            Assert.True(p9999 < bound, $"{(erode ? "eroded" : "before")}: the 99.99th percentile slope {p9999:0.0}° is past the march's bound {bound:0.0}°");
        }
    }

    [Fact]
    public void ErodedField_IsContinuous_WithinTheMarchBound()
    {
        // Ruling BY: the eroded height must be continuous everywhere, because a step is a height change no march can
        // honour however fine it steps. Ruling CD: what is flagged is a step, not a smooth wall — Ruling BX accepts smooth
        // walls a little over the march's bound. A place is a step when its 1 cm slope is over the bound AND over 1.25
        // times its 1 m slope: a step of height D reads D/1 cm against D/1 m, a hundredfold, while a smooth wall reads the
        // same over both spans. The steepest smooth wall is logged beside, as information.
        //
        // A step lies on a curve, so random short spans almost never cross one: a million random 1 m spans a seed found
        // none of the steps this test was written against. Each place therefore searches a span 128 m long, along a
        // random tangent: halve it, keep the half whose ends differ more, and repeat. A step anywhere on the span is the
        // larger difference at every halving once the halves are shorter than the step over the ground's slope, so the
        // search follows it down. Seven halvings leave the steepest 1 m span the search found; seven more leave a 7.8 mm
        // span, and the 1 cm span is the one centred on it, so a step inside it is straddled.
        const int places = 1_000_000;
        const double span = .128;                                  // km: 2⁷ m, so seven halvings leave 1 m
        const double stepRatio = 1.25;
        var misses = new List<string>();
        foreach (var seed in (int[])[8181, 9191])
        {
            var rng = new Random(seed);
            var qs = new D3[places];
            var az = new double[places];
            for (var i = 0; i < places; i++) { qs[i] = RandomDir(rng); az[i] = 2 * Math.PI * rng.NextDouble(); }
            var metre = new double[places];
            var cm = new double[places];
            var at = new double[places];
            Parallel.For(0, places, i =>
            {
                var (e1, e2) = Frame(qs[i]);
                var e = e1 * Math.Cos(az[i]) + e2 * Math.Sin(az[i]);
                double Along(double x) => H(Step(qs[i], e, x / R), 0, true);
                double a = 0, b = span, ha = Along(a), hb = Along(b);
                for (var n = 0; n < 14; n++)
                {
                    var m = .5 * (a + b);
                    var hm = Along(m);
                    if (Math.Abs(hm - ha) >= Math.Abs(hb - hm)) { b = m; hb = hm; } else { a = m; ha = hm; }
                    if (n == 6) metre[i] = Math.Abs(hb - ha) / (b - a);
                }
                var c = .5 * (a + b);
                cm[i] = Math.Abs(Along(c + 5e-6) - Along(c - 5e-6)) / 1e-5;
                at[i] = c;
            });
            string Where(int i)
            {
                var p = Step(qs[i], Frame(qs[i]).E1 * Math.Cos(az[i]) + Frame(qs[i]).E2 * Math.Sin(az[i]), at[i] / R);
                var g = HalogenTerrain.GroundAt(W, p, 0, true);
                return $"place {i}, {at[i] * 1000:0.000} m along its span (eroded {g.Km:0.000} km, delta {g.ErosionKm * 1000:0.0} m, "
                    + $"canyon {HalogenTerrain.MasksAt(W, p).Canyon:0.000})";
            }
            bool IsStep(int i) => cm[i] > HalogenTerrain.SlopeBound && cm[i] > stepRatio * metre[i];
            int steps = 0, worstStep = -1, worstWall = 0;
            for (var i = 0; i < places; i++)
            {
                if (IsStep(i)) { steps++; if (worstStep < 0 || cm[i] > cm[worstStep]) worstStep = i; }
                else if (cm[i] > cm[worstWall]) worstWall = i;
            }
            var sorted = (double[])cm.Clone();
            Array.Sort(sorted);
            log.WriteLine($" Random({seed}): 1 cm slope 99.99th {sorted[(int)(places * 9999L / 10000)]:0.000}; {steps} steps "
                + $"(1 cm slope over {HalogenTerrain.SlopeBound} and over {stepRatio}× the 1 m slope)"
                + (worstStep >= 0 ? $", the worst {cm[worstStep]:0.0} at 1 cm against {metre[worstStep]:0.000} at 1 m, {Where(worstStep)}" : ""));
            log.WriteLine($" Random({seed}): steepest smooth wall {cm[worstWall]:0.000} at 1 cm, {metre[worstWall]:0.000} at 1 m "
                + $"({Math.Atan(cm[worstWall]) * 180 / Math.PI:0.0}°), {Where(worstWall)}; "
                + $"{cm.Where((x, i) => x > HalogenTerrain.SlopeBound && !IsStep(i)).Count()} smooth places over the bound (information)");
            if (steps > 0) misses.Add($"Random({seed}): {steps} of {places} places have a step — a 1 cm slope over the march's bound "
                + $"{HalogenTerrain.SlopeBound} and over {stepRatio}× the 1 m slope; the worst, place {worstStep}, {cm[worstStep]:0.0} at 1 cm");
        }
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    [Fact]
    public void SlopeAngles_SpanMarsRange_AtMolasSpacing()
    {
        // Aharonson, Zuber and Rothman, "Statistics of Mars' topography from the Mars Orbiter Laser Altimeter: slopes,
        // correlations, and physical models", JGR 106 (E10) (2001) 23723–23735, doi:10.1029/2000JE001403: slopes by a
        // three-point central difference along MOLA's tracks (shots about 300 m apart, so a 600 m baseline); RMS slope in
        // 35 km windows runs from 0.2–0.8° on the northern plains to 3–10° in the southern highlands. Measured the same way
        // here: 600 windows of 35 km along random great circles, 300 m apart, each height at a footprint of one spacing.
        // It is asserted with the filter off and on (its gullies, 5.8 km down to 0.34 km, are at this statistic's scales):
        // the central 80% of the windows must lie inside Mars' range, smoothest plains to roughest highlands. The split
        // by region is SlopeClasses_ByRegion_AreMars's.
        const int windows = 600, n = 118;
        const double spacing = .3;
        foreach (var erode in (bool[])[false, true])
        {
            var rng = new Random(77);
            var rms = new double[windows];
            for (var k = 0; k < windows; k++)
            {
                var h = Transect(rng, n, n * spacing, erode);
                double s2 = 0;
                for (var i = 1; i < n - 1; i++)
                {
                    var t = (h[i + 1] - h[i - 1]) / (2 * spacing);
                    s2 += t * t;
                }
                rms[k] = Math.Atan(Math.Sqrt(s2 / (n - 2))) * 180 / Math.PI;
            }
            Array.Sort(rms);
            double p10 = rms[windows / 10], p50 = rms[windows / 2], p90 = rms[windows * 9 / 10];
            double plains = rms.Count(x => x is >= .2 and <= .8) / (double)windows;
            double highlands = rms.Count(x => x is >= 3 and <= 10) / (double)windows;
            log.WriteLine($" {(erode ? "eroded" : "before")}: RMS slope in 35 km windows at 300 m spacing — 10th {p10:0.00}°, median "
                + $"{p50:0.00}°, 90th {p90:0.00}°, max {rms[^1]:0.00}°; {100 * plains:0.0}% of windows in the northern plains' "
                + $"0.2–0.8°, {100 * highlands:0.0}% in the southern highlands' 3–10° (Aharonson et al. 2001)");
            Assert.True(p10 >= .2 && p90 <= 10,
                $"the central 80% of 35 km windows runs {p10:0.00}–{p90:0.00}°, outside Mars' 0.2–10° (Aharonson et al. 2001)");
        }
    }

    [Fact]
    public void SlopeClasses_ByRegion_AreMars()
    {
        // Aharonson, Zuber and Rothman 2001 (above), §5: "RMS slopes were computed in a 35-km running window. The
        // approximately hemispheric crustal dichotomy is manifested, with the southern hemisphere having typical RMS
        // slopes in the range 3°–10° and the northern hemisphere in the range 0.2°–0.8°". Measured by region (Ruling BS;
        // InRegion): of the windows SlopeAngles_SpanMarsRange_AtMolasSpacing draws (35 km, 300 m spacing, Random(77)), the
        // first 600 wholly in the highlands and the first 600 wholly in the plains. "Typical" is read as at least half:
        // at least half of the highland windows must be at 3–10°, and at least half of the plains windows at 0.2–0.8°,
        // with the filter off and on. The planet-wide split — the first 600 windows, whatever their region — is reported,
        // not asserted: it mixes in the massifs and the rifts, which Aharonson's regions leave out.
        const int windows = 600, n = 118;
        const double spacing = .3;
        var rng = new Random(77);
        List<D3[]> all = [], high = [], low = [];
        for (var tries = 0; high.Count < windows || low.Count < windows; tries++)
        {
            Assert.True(tries < 20000, $"only {high.Count} highland and {low.Count} plains windows in {tries}");
            var pts = Segment(rng, n, n * spacing);
            if (all.Count < windows) all.Add(pts);
            if (high.Count < windows && AllInRegion(pts, true)) high.Add(pts);
            else if (low.Count < windows && AllInRegion(pts, false)) low.Add(pts);
        }
        var misses = new List<string>();
        foreach (var erode in (bool[])[false, true])
        {
            var name = erode ? "eroded" : "before";
            double[] Rms(List<D3[]> ws) => ws.Select(w => RmsSlopeDeg(Heights(w, spacing / R, erode), spacing)).ToArray();
            double[] rAll = Rms(all), rHigh = Rms(high), rLow = Rms(low);
            double Frac(double[] r, double lo, double hi) => r.Count(x => x >= lo && x <= hi) / (double)r.Length;
            double hiInClass = Frac(rHigh, 3, 10), loInClass = Frac(rLow, .2, .8);
            double Med(double[] r) => r.Order().ElementAt(r.Length / 2);
            log.WriteLine($" {name}: highland windows {100 * hiInClass:0.0}% at 3–10° (median {Med(rHigh):0.00}°), plains windows "
                + $"{100 * loInClass:0.0}% at 0.2–0.8° (median {Med(rLow):0.00}°); planet-wide, {100 * Frac(rAll, .2, .8):0.0}% "
                + $"plains-like and {100 * Frac(rAll, 3, 10):0.0}% highlands-like (median {Med(rAll):0.00}°)");
            if (hiInClass < .5)
                misses.Add($"{name}: {100 * hiInClass:0.0}% of the highland windows are at 3–10°, not the typical (at least half) of "
                    + "Mars' southern highlands (Aharonson et al. 2001)");
            if (loInClass < .5)
                misses.Add($"{name}: {100 * loInClass:0.0}% of the plains windows are at 0.2–0.8°, not the typical (at least half) of "
                    + "Mars' northern plains (Aharonson et al. 2001)");
        }
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    [Fact]
    public void Hypsometry_PerDrainageBasin_IsMars()
    {
        // Strahler, "Hypsometric (area-altitude) analysis of erosional topography", GSA Bulletin 63 (1952) 1117–1142: the
        // hypsometric integral HI = (mean − min) / (max − min) is a property of one drainage basin, not of a planet.
        // Fang, Luo, Howard, Craddock et al., EPSL (2025), doi:10.1016/j.epsl.2025.119226, supplementary Table S1: 1135
        // Martian valley-network basins on the MOLA–HRSC 200 m DEM (mean area 29,736 ± 65,104 km²) have HI 0.48 ± 0.11
        // (mean ± sd); humid Earth basins 0.29 ± 0.13, the Moon 0.47 ± 0.08; HI alone, they note, is weakly diagnostic.
        // Measured per basin here: the lake grid's base heights (5.9 km cells) split into the catchments of their sinks,
        // a sink shallower than PersistKm merged across its lowest saddle into the older basin it spills to; basins of at
        // least MinKm2; each one's HI from 512 heights at random points in it at Fang's 200 m footprint. This is the base
        // field's statistic and the filter must do it no harm: the mean basin HI with the filter off and on must each lie
        // within one standard deviation of Mars'.
        const double persistKm = .1, minKm2 = 1000, fpKm = .2;
        const int samples = 512, take = 300;
        var map = HalogenLakes.Of(W);
        int gw = map.Width, gh = map.Height;
        var hs = new float[gw * gh];
        for (var i = 0; i < hs.Length; i++) hs[i] = map.Spill[i] - map.Depth[i];
        var label = Basins(hs, gw, gh, persistKm);
        double CellKm2(int j) => R * R * (2 * Math.PI / gw) * (Math.PI / gh) * Math.Cos(-Math.PI / 2 + (j + .5) * Math.PI / gh);
        var area = new double[hs.Length];
        for (var c = 0; c < hs.Length; c++) area[label[c]] += CellKm2(c / gw);
        var roots = Enumerable.Range(0, hs.Length).Where(c => label[c] == c && area[c] >= minKm2).ToArray();
        var areas = roots.Select(r => area[r]).OrderBy(a => a).ToArray();
        var mean = areas.Average();
        var sd = Math.Sqrt(areas.Sum(a => (a - mean) * (a - mean)) / (areas.Length - 1));
        log.WriteLine($" {roots.Length} basins of at least {minKm2:0} km² (sinks under {persistKm * 1000:0} m merged): area "
            + $"{mean:0} ± {sd:0} km² (mean ± sd), median {areas[areas.Length / 2]:0}, largest {areas[^1]:0}; they cover "
            + $"{100 * areas.Sum() / (4 * Math.PI * R * R):0.0}% of the planet (Fang et al.'s Mars basins: 29,736 ± 65,104 km²)");
        var pick = (int[])roots.Clone();
        new Random(2552).Shuffle(pick);
        pick = pick.Take(take).ToArray();
        var index = new Dictionary<int, int>();
        for (var b = 0; b < pick.Length; b++) index[pick[b]] = b;
        var cells = pick.Select(_ => new List<int>()).ToArray();
        for (var c = 0; c < hs.Length; c++) if (index.TryGetValue(label[c], out var b)) cells[b].Add(c);
        var hiGrid = new double[pick.Length];
        var hiOff = new double[pick.Length];
        var hiOn = new double[pick.Length];
        Parallel.For(0, pick.Length, b =>
        {
            var cs = cells[b];
            double gmin = double.MaxValue, gmax = double.MinValue, gsum = 0, gw8 = 0;
            foreach (var c in cs)
            {
                var a = CellKm2(c / gw);
                gmin = Math.Min(gmin, hs[c]); gmax = Math.Max(gmax, hs[c]); gsum += a * hs[c]; gw8 += a;
            }
            hiGrid[b] = (gsum / gw8 - gmin) / (gmax - gmin);
            var rng = new Random(b * 7919 + 1);
            var qs = new D3[samples];
            for (var k = 0; k < samples;)
            {
                var c = cs[rng.Next(cs.Count)];
                int i = c % gw, j = c / gw;
                var lat = -Math.PI / 2 + (j + rng.NextDouble()) * Math.PI / gh;
                if (rng.NextDouble() > Math.Cos(lat)) continue;      // area-weighted: cells shrink toward the poles
                var lon = (i + rng.NextDouble()) * 2 * Math.PI / gw;
                qs[k++] = new D3(Math.Cos(lat) * Math.Cos(lon), Math.Cos(lat) * Math.Sin(lon), Math.Sin(lat));
            }
            foreach (var erode in (bool[])[false, true])
            {
                double lo = double.MaxValue, hi = double.MinValue, sum = 0;
                foreach (var q in qs)
                {
                    var z = H(q, fpKm / R, erode);
                    lo = Math.Min(lo, z); hi = Math.Max(hi, z); sum += z;
                }
                (erode ? hiOn : hiOff)[b] = (sum / samples - lo) / (hi - lo);
            }
        });
        string Stat(double[] v)
        {
            var m = v.Average();
            var s = Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Length - 1));
            return $"{m:0.000} ± {s:0.000} (young > 0.6: {100.0 * v.Count(x => x > .6) / v.Length:0}%, mature: "
                + $"{100.0 * v.Count(x => x is >= .35 and <= .6) / v.Length:0}%, monadnock < 0.35: {100.0 * v.Count(x => x < .35) / v.Length:0}%)";
        }
        log.WriteLine($" basin HI over {pick.Length} of them — 5.9 km grid: {Stat(hiGrid)}; 200 m, before: {Stat(hiOff)}; "
            + $"200 m, eroded: {Stat(hiOn)}; mean change {hiOn.Zip(hiOff).Average(p => p.First - p.Second):+0.0000;-0.0000}, "
            + $"largest {hiOn.Zip(hiOff).Max(p => Math.Abs(p.First - p.Second)):0.0000}. Mars: 0.48 ± 0.11 (Fang et al. 2025)");
        foreach (var (name, v) in ((string, double[])[])[("before", hiOff), ("eroded", hiOn)])
            Assert.True(Math.Abs(v.Average() - .48) <= .11,
                $"{name}: the mean basin HI is {v.Average():0.000}, outside Mars' 0.48 ± 0.11 (Fang et al. 2025)");
    }

    // Aharonson, Zuber and Rothman 2001, §8 (PowerSpectrum_Highlands_AreRegionA): the regions' exponents, "the shallowing
    // of the long-wavelength portion of the spectrum from a slope of ∼2.1 to ∼1.4" from region A to region B, and "β∼3.4
    // for the high-frequency content of both regions". The paper states no uncertainty, so the tolerance is the spread
    // between its own regions (Ruling BS), taken as half of it, 0.35: each region's interval then holds the exponents
    // nearer its own value than the other region's, where the whole spread, 0.7, would let either region pass as the
    // other. The short band has no spread of its own between the regions ("almost unchanged"), and takes the same 0.35.
    const double RegionABeta = 2.1, RegionBBeta = 1.4, ShortBeta = 3.4, BetaTol = (RegionABeta - RegionBBeta) / 2;

    /// <summary>The region's two exponents against Aharonson's, with the filter off and on: 1-D periodograms along ten
    /// segments wholly in the region (<see cref="RegionSegments"/>), each detrended and Hann-tapered — 500 km at 122 m for
    /// the short band, 0.7–7 km, and 1,000 km at 244 m for the long band, 20–200 km. A thousand kilometres is about
    /// region B's own extent along MOLA's near-polar tracks (15° of latitude, 890 km) and holds five of the band's longest
    /// wavelengths.</summary>
    List<string> RegionSpectrumMisses(bool highlands)
    {
        const int n = 4096, count = 10;
        var name = highlands ? "highlands" : "plains";
        var (region, longRef) = highlands ? ("region A", RegionABeta) : ("region B", RegionBBeta);
        var shortSegs = RegionSegments(new Random(606), highlands, count, n, 500);
        var longSegs = RegionSegments(new Random(707), highlands, count, n, 1000);
        var misses = new List<string>();
        foreach (var erode in (bool[])[false, true])
        {
            var which = erode ? "eroded" : "before";
            double bS = SpectralSlope(Periodogram(shortSegs, 500, erode), 500, .7, 7);
            double bL = SpectralSlope(Periodogram(longSegs, 1000, erode), 1000, 20, 200);
            log.WriteLine($" {name}, {which}: β = {bS:0.00} at 0.7–7 km (Mars {ShortBeta} ± {BetaTol:0.00}), {bL:0.00} at 20–200 km "
                + $"({region} {longRef} ± {BetaTol:0.00})");
            if (Math.Abs(bL - longRef) > BetaTol)
                misses.Add($"{name}, {which}: β at 20–200 km is {bL:0.00}, outside {region}'s {longRef} ± {BetaTol:0.00} (Aharonson et al. 2001)");
            if (Math.Abs(bS - ShortBeta) > BetaTol)
                misses.Add($"{name}, {which}: β at 0.7–7 km is {bS:0.00}, outside Mars' {ShortBeta} ± {BetaTol:0.00} (Aharonson et al. 2001)");
        }
        return misses;
    }

    [Fact]
    public void PowerSpectrum_Highlands_AreRegionA()
    {
        // Aharonson, Zuber and Rothman, "Statistics of Mars' topography from the Mars Orbiter Laser Altimeter: slopes,
        // correlations, and physical models", JGR 106 (E10) (2001) 23723–23735, doi:10.1029/2000JE001403, §8: "means of
        // one-dimensional spectra along MOLA profiles" in two homogeneous regions fall as k^−β, with β ≈ 3.4 at 0.7–7 km in
        // both and ≈ 2.1 at 20–200 km in region A, the heavily cratered south — Mars' spectrum steepens toward short
        // wavelengths. Measured the same way, by region (Ruling BS; InRegion, RegionSpectrumMisses): the highlands against
        // region A. The planet-wide exponents, massifs and rifts and all (500 km and 2,000 km great circles), are reported,
        // not asserted.
        const int n = 4096, transects = 10;
        foreach (var erode in (bool[])[false, true])
        {
            var shortPow = Periodogram(new Random(606), n, 500, transects, erode);
            var longPow = Periodogram(new Random(707), n, 2000, transects, erode);
            log.WriteLine($" planet-wide, {(erode ? "eroded" : "before")}: β = {SpectralSlope(shortPow, 500, .7, 7):0.00} at 0.7–7 km, "
                + $"{SpectralSlope(longPow, 2000, 20, 200):0.00} at 20–200 km");
        }
        var misses = RegionSpectrumMisses(true);
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    [Fact]
    public void PowerSpectrum_Plains_AreRegionB()
    {
        // Aharonson et al. 2001 (PowerSpectrum_Highlands_AreRegionA), §8: in region B, the smooth northern plains, "the
        // slope of the long-wavelength portion is substantially reduced", to β ≈ 1.4 at 20–200 km, with the same ≈ 3.4 at
        // 0.7–7 km. The plains against region B, measured as the highlands are against region A.
        var misses = RegionSpectrumMisses(false);
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    [Fact]
    public void PowerSpectrum_TheFilterActsInItsOwnBand()
    {
        // Not a terrain statistic but the filter's own spectrum (the terrain's against Mars is PowerSpectrum_Highlands_
        // AreRegionA): its gullies must lie where its ladder puts them, and it must leave the band above its reach as it
        // found it. The ladder (Ruling BL): octaves HalogenErosion.From to From + Octaves − 1, cells of 5.8 km down to
        // 0.34 km, one stripe a cell. A gully is seen by its slope, not its depth (HalogenErosion.Weight), and the gain,
        // 0.5 an octave against the lacunarity 2.03, gives every octave nearly the same slope; so the spectra here are
        // weighed in slope, k²·P(k). In height the coarsest octave holds three quarters and the finest 0.3%, so an octave
        // too many or too few would not show.
        // A line sees an octave's stripes at their own wavelength only where it crosses them square: at an angle θ it sees
        // the cell c stretched to c/cos θ. And each cell's blend of its eight corners' stripes modulates the stripe at the
        // cell's own frequency, which puts some of it at half c. So along a line each octave spreads over the octave either
        // side of its cell, and the whole ladder from half the finest cell to twice the coarsest: 0.17 km to 11.8 km. The
        // spectrum of the whole delta cannot tell a ladder laid one octave off from the true one (laid one octave coarse,
        // its extra octave put 8% of the band's slope power over it), so the octaves are taken one at a time.
        // Octave j alone is the ladder (HalogenErosion.Gullies, the land gradient held) at the footprint that closes j + 1
        // and keeps j whole, less the ladder at the footprint that closes j (HalogenErosion.Band: the bands of j and j − 1
        // overlap nowhere). Along ten great circles of 200 km sampled every 24 m (Nyquist 49 m), each detrended and
        // tapered, asserted:
        // - every octave is there: its slope power is over half the octaves' mean;
        // - no octave is coarser than its cell: the share of its slope power over a lacunarity coarser than its cell is
        //   under twice what the stripes put there by crossing the line obliquely. The line sees the cell stretched past
        //   L·c where cos θ < 1/L, θ over 60.5°, and there sees the slope times cos θ; over directions uniform in θ that is
        //   ∫cos²θ from arccos(1/L) to π/2 over π/4, 5.5% of an octave's stripe slope power. Twice it leaves as much again
        //   for the blend's modulation. An octave laid one coarse puts its main stripes there. (Not its fine side: the
        //   blend's half-cell band is a third to a half of every octave's slope power there, and a ladder laid fine, or
        //   stripes too fine, show in the whole delta's leakage below.)
        // - nothing is finer than the finest octave: the ladder with every band whole is the ladder at the footprint that
        //   closes an octave past the finest, to the bit;
        // - and the leakage of the whole delta (the fade too), finer than 0.17 km and over 11.8–23.9 km, is each under one
        //   octave's share of the band's slope power.
        // (Coarser still the delta has a large envelope in height — the carve is proportional to the land's slope, which
        // varies at the land's own scale — but next to none in slope.) And the reach: the terrain's exponent over Mars'
        // long band, 20–200 km (PowerSpectrum_Highlands_AreRegionA's 2,000 km great circles), moves by less than 0.25
        // with the filter on.
        const int n = 8192, transects = 10;
        const double arcKm = 200;
        const double L = HalogenTerrain.Lacunarity;
        const int octaves = HalogenErosion.Octaves;
        var coarsest = R / HalogenErosion.PowFrom;
        var finest = coarsest / Math.Pow(L, octaves - 1);
        double lo = finest / L, hi = coarsest * L;                     // the whole ladder along a line

        // octave by octave
        var octPow = new double[octaves][];
        for (var j = 0; j < octaves; j++) octPow[j] = new double[n / 2];
        double extra = 0;
        var rng = new Random(606);
        for (var t = 0; t < transects; t++)
        {
            var lad = LadderTransects(new Random(rng.Next()), n, arcKm, out var whole);
            for (var j = 0; j < octaves; j++) AddPower(octPow[j], lad[j + 1].Zip(lad[j], (a, b) => a - b).ToArray(), transects);
            extra = Math.Max(extra, whole.Zip(lad[octaves], (a, b) => Math.Abs(a - b)).Max());
        }
        var octSlope = new double[octaves];
        var coarseTail = new double[octaves];
        for (var j = 0; j < octaves; j++)
        {
            var cell = coarsest / Math.Pow(L, j);
            double sw = 0, swTail = 0;
            for (var i = 1; i < n / 2; i++)
            {
                var lam = arcKm / i;
                var x = Math.Log(lam / cell) / Math.Log(L);            // octaves from the cell, coarser positive
                if (Math.Abs(x) > 3) continue;
                var slope = octPow[j][i] / (lam * lam);                // k²·P(k), k = 1/λ: the 4π² cancels in every ratio
                sw += slope;
                if (x >= 1) swTail += slope;
            }
            octSlope[j] = sw; coarseTail[j] = swTail / sw;
        }
        var meanSlope = octSlope.Average();
        var oblique = Math.Acos(1 / L);
        var obliqueTail = (Math.PI / 4 - (oblique / 2 + Math.Sin(2 * oblique) / 4)) / (Math.PI / 4);
        log.WriteLine(" the octaves one at a time: " + string.Join("; ", Enumerable.Range(0, octaves).Select(j =>
            $"cell {coarsest / Math.Pow(L, j):0.000} km: slope power {octSlope[j] / meanSlope:0.00} of the mean, "
            + $"{100 * coarseTail[j]:0.0}% of it over a lacunarity coarser than the cell")) + $" (the oblique crossings' "
            + $"{100 * obliqueTail:0.0}%); past the finest, the ladder moves by {extra:E1} km");

        // the whole delta
        var powDelta = Periodogram(new Random(606), n, arcKm, transects, true, delta: true);
        double band = 0, below = 0, above = 0;
        for (var i = 1; i < n / 2; i++)
        {
            var lam = arcKm / i;
            var slope = powDelta[i] / (lam * lam);
            if (lam < lo) below += slope;
            else if (lam <= hi) band += slope;
            else if (lam <= hi * L) above += slope;
        }
        var share = 1.0 / octaves;
        var longBefore = Periodogram(new Random(707), 4096, 2000, transects, false);
        var longAfter = Periodogram(new Random(707), 4096, 2000, transects, true);
        double cBefore = SpectralSlope(longBefore, 2000, 20, 200), cAfter = SpectralSlope(longAfter, 2000, 20, 200);
        log.WriteLine($" the whole delta's slope power, against the ladder's band along a line ({lo * 1000:0} m to {hi:0.00} km): "
            + $"{100 * below / band:0.0}% finer, {100 * above / band:0.0}% over the octave coarser; one octave's share is "
            + $"{100 * share:0}%");
        log.WriteLine($" β at 20–200 km: {cBefore:0.00} before, {cAfter:0.00} after");
        Assert.True(extra == 0, $"the ladder moves by {extra:E1} km past its finest octave");
        Assert.True(below / band < share,
            $"{100 * below / band:0.0}% of the filter's slope power is finer than its band, at least an octave's share");
        Assert.True(above / band < share,
            $"{100 * above / band:0.0}% of the filter's slope power is in the octave coarser than its band, at least an octave's share");
        for (var j = 0; j < octaves; j++)
        {
            Assert.True(octSlope[j] > meanSlope / 2,
                $"octave {j} (cell {coarsest / Math.Pow(L, j):0.000} km) holds {octSlope[j] / meanSlope:0.00} of the octaves' mean slope power");
            Assert.True(coarseTail[j] < 2 * obliqueTail,
                $"octave {j} puts {100 * coarseTail[j]:0.0}% of its slope power over a lacunarity coarser than its cell, past "
                + $"twice the oblique crossings' {100 * obliqueTail:0.0}%: it is laid coarser than its cell");
        }
        Assert.True(Math.Abs(cAfter - cBefore) < .25, "the filter must not restructure the band it does not reach");
    }

    /// <summary>The gully ladder (<see cref="HalogenErosion.Gullies"/>, before the fade, the land gradient held at each
    /// sample) along a random great circle, at the footprints that close octave 0, 1, … Octaves in turn
    /// (<see cref="HalogenErosion.Band"/>: midway between octave j's closing and octave j − 1's last whole footprint), and in
    /// <paramref name="whole"/> at a footprint of one spacing, where every band is whole. Element j + 1 less element j is
    /// octave j alone.</summary>
    static double[][] LadderTransects(Random rng, int n, double arcKm, out double[] whole)
    {
        var q = RandomDir(rng);
        var (e, _) = Frame(q);
        var fpWhole = arcKm / n / R;
        const int octaves = HalogenErosion.Octaves;
        var lad = new double[octaves + 1][];
        for (var l = 0; l <= octaves; l++) lad[l] = new double[n];
        var all = new double[n];
        Parallel.For(0, n, i =>
        {
            var p = Step(q, e, (i - n * .5) * arcKm / n / R);
            var g0 = HalogenTerrain.LandGradient(W, p, fpWhole, out _);
            var g = g0 - p * D3.Dot(p, g0);
            for (var l = 0; l <= octaves; l++)
                lad[l][i] = HalogenErosion.Gullies(W, p, 2.015 / (2.5 * HalogenErosion.PowFrom * Math.Pow(HalogenTerrain.Lacunarity, l)), g, out _);
            all[i] = HalogenErosion.Gullies(W, p, fpWhole, g, out _);
        });
        whole = all;
        return lad;
    }

    [Fact]
    public void DrainageDensity_IsMartian_AndTheFilterMovesItThere()
    {
        // Luo and Stepinski, "Computer-generated global map of valley networks on Mars", JGR 114 (2009) E11010,
        // doi:10.1029/2009JE003357: valley networks mapped from the MOLA MEGDR (128 px/°, 463 m at the equator) give a
        // dissection density over Mars' dissected terrain of 0.062 ± 0.041 km⁻¹ (mean ± sd), effective range 0–0.12 km⁻¹,
        // against 0.16 for Earth's landmass by the same method. Image-based maps count fewer valleys and are a different
        // measurement, not this one's scale: Carr and Chuang, JGR 102 (1997), doi:10.1029/97JE00113, 0.0032 km⁻¹ on
        // Noachian terrain from Viking; Hynek, Beach and Hoke, JGR 115 (2010) E09008, doi:10.1029/2009JE003548, about twice
        // Carr's from THEMIS.
        //
        // Measured as Mars' valley mappers measure it (Ruling CC): flow routed over a 2-D grid of 463 m cells (D8, every
        // cell to its steepest-falling neighbour), pits filled first (a priority flood from the tile's edge, each filled
        // cell an epsilon over the one it spilled from, so every cell drains to the edge); a channel is a cell whose
        // contributing area is at least 25 km² — and, Ruling CI, that is incised: at least 20 m below the mean of the
        // ground 1–2 km to either side of it across the flow (the unfilled heights, sampled every 250 m along the
        // perpendicular to its D8 step). A fixed area threshold alone makes every surface drain at about 1/(2√A), so
        // the density of potential flow paths measures the threshold, not the relief — plains and highlands came out
        // 0.128 and 0.131 — while Mars' mappers count valleys that are cut into the ground. The density is the incised
        // channels' length (the D8 step from each to the next, 463 m or 463·√2 m) over the tile's area. Four tiles of 200 × 200 km in each region, each wholly in
        // its region by the composition's own masks (InRegion, as Ruling BS measures the spectrum), the heights at a
        // footprint of one cell. Luo and Stepinski's figure is the density of valley networks on dissected terrain, and
        // those are on the southern highlands — Mars' northern plains are largely undissected — so: in the highlands the
        // eroded density must lie inside Mars' spread and the filter must raise it (with the filter off the two are one
        // field and that assertion fails); the plains' density is reported and must be lower than the highlands'.
        //
        // The 1-D count this test used before is logged beside, as a figure, not asserted: local minima at least 20 m below
        // the lower of their two cols along lines sampled every 463 m, read by Cauchy–Crofton (L / A = (π/2) N_L). It
        // counts every hollow, craters and roughness alike, so it cannot tell drainage from relief (Ruling CC). The plains
        // roughness's amplitude (HalogenTerrain.PlainsAmp, Ruling BV) was chosen before this test and is not fitted to it.
        const double cell = .463, channelKm2 = 25, incisionKm = .02, mean = .062, sd = .041;
        var flankKm = (Lo: 1.0, Hi: 2.0);
        const int tiles = 4, side = 432;                           // 432 × 463 m = 200 km
        var high = RegionTiles(new Random(5505), true, tiles, side, cell);
        var plain = RegionTiles(new Random(5505), false, tiles, side, cell);
        var d = new Dictionary<string, (double Before, double After)>();
        foreach (var (name, set) in (ValueTuple<string, D3[][]>[])[("highlands", high), ("plains", plain)])
        {
            var before = set.Select(t => D8Density(Heights(t, cell / R, false), side, cell, channelKm2, incisionKm, flankKm)).ToArray();
            var after = set.Select(t => D8Density(Heights(t, cell / R, true), side, cell, channelKm2, incisionKm, flankKm)).ToArray();
            d[name] = (before.Average(x => x.Incised), after.Average(x => x.Incised));
            var per = string.Join(", ", before.Zip(after, (b, a) => $"{b.Incised:0.0000} → {a.Incised:0.0000}"));
            log.WriteLine($" {name}: incised valley density (D8 channels from {channelKm2} km², at least {incisionKm * 1000:0} m under "
                + $"their flanks {flankKm.Lo}–{flankKm.Hi} km across the flow), four tiles of 200 km: {d[name].Before:0.0000} km⁻¹ "
                + $"before, {d[name].After:0.0000} eroded ({100 * (d[name].After / d[name].Before - 1):+0.0;-0.0}%); by tile {per}");
            log.WriteLine($" {name}: un-incised D8 density (every channel cell), {before.Average(x => x.All):0.0000} km⁻¹ before, "
                + $"{after.Average(x => x.All):0.0000} eroded");
        }
        log.WriteLine($" Mars' dissected terrain: {mean} ± {sd} km⁻¹ (Luo and Stepinski 2009)");

        // the 1-D proxy, logged
        const int n = 2160, count = 16;
        double Proxy(D3[][] lines, bool erode) =>
            lines.Sum(pts => Minima(Heights(pts, cell / R, erode), .02)) * Math.PI / 2 / (lines.Length * n * cell);
        var planet = new D3[count][];
        var r = new Random(4404);
        for (var t = 0; t < count; t++) planet[t] = Segment(r, n, n * cell);
        foreach (var (name, lines) in (ValueTuple<string, D3[][]>[])[
            ("highlands", RegionSegments(new Random(4404), true, count, n, n * cell)),
            ("plains", RegionSegments(new Random(4404), false, count, n, n * cell)), ("planet-wide", planet)])
            log.WriteLine($" {name}: the 1-D proxy (minima at least 20 m deep along 16 lines of 1,000 km), {Proxy(lines, false):0.0000} "
                + $"km⁻¹ before, {Proxy(lines, true):0.0000} eroded");

        var (hb, ha) = d["highlands"];
        var pa = d["plains"].After;
        var misses = new List<string>();
        if (Math.Abs(ha - mean) > sd)
            misses.Add($"the highlands' eroded incised valley density {ha:0.0000} km⁻¹ is outside Mars' dissected terrain's {mean} ± {sd} "
                + "(Luo and Stepinski 2009)");
        if (!(ha > hb))
            misses.Add($"the filter does not raise the highlands' incised valley density: {ha:0.0000} km⁻¹ eroded against the base "
                + $"field's {hb:0.0000}");
        if (!(pa < ha))
            misses.Add($"the plains' eroded incised valley density {pa:0.0000} km⁻¹ is not lower than the highlands' {ha:0.0000}: "
                + "Mars' northern plains are largely undissected");
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    /// <summary>The side × side cell centres of a square tile of side·cellKm on a side, centred on a random direction from
    /// rng, on the tangent plane there (gnomonic; at 100 km from the centre the scale is off by 0.04%), row-major.</summary>
    static D3[] Tile(Random rng, int side, double cellKm)
    {
        var q = RandomDir(rng);
        var (e1, e2) = Frame(q);
        var pts = new D3[side * side];
        for (var j = 0; j < side; j++)
            for (var i = 0; i < side; i++)
                pts[j * side + i] = (q + e1 * ((i - side * .5 + .5) * cellKm / R) + e2 * ((j - side * .5 + .5) * cellKm / R)).Normalized;
        return pts;
    }

    /// <summary>The first count tiles from rng (<see cref="Tile"/>) wholly in the region: screened at every 16th cell
    /// each way, then checked at every one.</summary>
    static D3[][] RegionTiles(Random rng, bool highlands, int count, int side, double cellKm)
    {
        var found = new List<D3[]>();
        for (var tries = 0; found.Count < count; tries++)
        {
            Assert.True(tries < 20000, $"only {found.Count} of {count} tiles lie wholly in the {(highlands ? "highlands" : "plains")}");
            var pts = Tile(rng, side, cellKm);
            var screen = new List<D3>();
            for (var j = 0; j < side; j += 16) for (var i = 0; i < side; i += 16) screen.Add(pts[j * side + i]);
            if (AllInRegion([.. screen], highlands) && AllInRegion(pts, highlands)) found.Add(pts);
        }
        return [.. found];
    }

    /// <summary>
    /// The D8 drainage density (km⁻¹) of a side × side grid of heights (km, row-major) at cellKm spacing: pits filled by
    /// a priority flood from the edge, each cell raised to at least an epsilon over the cell it was reached from (Barnes,
    /// Lehman and Mulla, "Priority-flood: an optimal depression-filling and watershed-labeling algorithm for digital
    /// elevation models", Computers & Geosciences 62 (2014) 117–127, doi:10.1016/j.cageo.2013.04.024), so every cell has a
    /// lower neighbour or is on the edge; each interior cell drains to the neighbour of steepest fall (O'Callaghan and Mark,
    /// "The extraction of drainage networks from digital elevation data", CVGIP 28 (1984) 323–344,
    /// doi:10.1016/S0734-189X(84)80011-0); contributing areas accumulate from the highest cell down; a channel cell has at
    /// least channelKm2 of it. Two densities: All, the channels' D8 steps' length over the grid's area; and Incised, the
    /// same for the channel cells at least incisionKm under the mean of the unfilled heights flankKm to either side across
    /// their D8 step (Ruling CI). Edge cells drain out of the tile and add no length.
    /// </summary>
    static (double All, double Incised) D8Density(double[] h, int side, double cellKm, double channelKm2, double incisionKm,
        (double Lo, double Hi) flankKm)
    {
        const double eps = 1e-7;                                   // km: a tenth of a millimetre
        var n = side * side;
        var z = new double[n];
        var done = new bool[n];
        var pq = new PriorityQueue<int, double>();
        for (var k = 0; k < n; k++)
        {
            int i = k % side, j = k / side;
            if (i == 0 || j == 0 || i == side - 1 || j == side - 1) { z[k] = h[k]; done[k] = true; pq.Enqueue(k, z[k]); }
        }
        var order = new List<int>(n);
        while (pq.TryDequeue(out var c, out _))
        {
            order.Add(c);
            int ci = c % side, cj = c / side;
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    int i = ci + di, j = cj + dj;
                    if ((di == 0 && dj == 0) || i < 0 || j < 0 || i >= side || j >= side) continue;
                    var k = j * side + i;
                    if (done[k]) continue;
                    done[k] = true;
                    z[k] = Math.Max(h[k], z[c] + eps);
                    pq.Enqueue(k, z[k]);
                }
        }
        var down = new int[n];
        var step = new double[n];
        Array.Fill(down, -1);
        for (var k = 0; k < n; k++)
        {
            int ci = k % side, cj = k / side;
            if (ci == 0 || cj == 0 || ci == side - 1 || cj == side - 1) continue;
            double best = 0;
            for (var dj = -1; dj <= 1; dj++)
                for (var di = -1; di <= 1; di++)
                {
                    if (di == 0 && dj == 0) continue;
                    var m = (cj + dj) * side + ci + di;
                    var dist = di != 0 && dj != 0 ? cellKm * Math.Sqrt(2) : cellKm;
                    var fall = (z[k] - z[m]) / dist;
                    if (fall > best) { best = fall; down[k] = m; step[k] = dist; }
                }
        }
        var area = new double[n];
        Array.Fill(area, cellKm * cellKm);
        double length = 0, incised = 0;
        for (var o = n - 1; o >= 0; o--)                           // the flood's order, reversed: highest first
        {
            var k = order[o];
            if (down[k] < 0) continue;
            area[down[k]] += area[k];
            if (area[k] < channelKm2) continue;
            length += step[k];
            if (Incised(k)) incised += step[k];
        }
        var tile = side * side * cellKm * cellKm;
        return (length / tile, incised / tile);

        // at least incisionKm under the mean of the unfilled ground flankKm to either side across the flow; a cell whose
        // flanks run off the tile is not counted
        bool Incised(int k)
        {
            int ci = k % side, cj = k / side, m = down[k];
            double fi = m % side - ci, fj = m / side - cj, len = Math.Sqrt(fi * fi + fj * fj);
            double pi = -fj / len, pj = fi / len;
            double sum = 0; var count = 0;
            for (var dist = flankKm.Lo; dist <= flankKm.Hi + 1e-9; dist += .25)
                foreach (var sgn in (int[])[-1, 1])
                {
                    int i = ci + (int)Math.Round(sgn * pi * dist / cellKm), j = cj + (int)Math.Round(sgn * pj * dist / cellKm);
                    if (i < 0 || j < 0 || i >= side || j >= side) return false;
                    sum += h[j * side + i]; count++;
                }
            return sum / count - h[k] >= incisionKm;
        }
    }

    [Fact]
    public void LakeMap_SeesNoGullies()
    {
        // What the ponded-fraction comparison of Task 5b's first rounds actually showed, asserted as what it is: the lake
        // map is independent of the erosion filter by construction. At the lake grid's footprint (one 5.9 km cell) the
        // band limit has closed every gully octave — they close from 4.6 km — so the eroded field and the base field are
        // one field there, bit for bit, and the map's levels and depths are the base field's. The erosion fade reads that
        // depth (HalogenErosion.Plane), and it is the un-eroded field's because of this; Task 6's gas pools read it too.
        // (The ponded fraction itself is therefore not the filter's to change: 30.4% of cells at 900×450 and 33.7% at
        // 1800×900 with the filter on or off, which is this identity and not a measurement. Ruling BK withdrew the
        // brief's target for it.)
        var map = HalogenLakes.Of(W);
        var fp = HalogenLakes.Footprint(map.Height);
        Assert.Equal(0, HalogenErosion.Band(0, fp));                 // the coarsest octave's band, and so every one's
        var cells = new List<(int I, int J)>();
        for (var j = 0; j < map.Height; j += 10)
            for (var i = 0; i < map.Width; i += 10) cells.Add((i + j / 10 % 10, j + i / 10 % 10));
        var differ = 0;
        Parallel.ForEach(cells, c =>
        {
            var q = HalogenLakes.Direction(map.Width, map.Height, c.I, c.J);
            var on = HalogenTerrain.GroundAt(W, q, fp, true);
            if (on.ErosionKm != 0 || on.Km != HalogenTerrain.GroundAt(W, q, fp, false).Km) Interlocked.Increment(ref differ);
        });
        // and the contrast that gives it teeth: at half the grid's cell the coarsest band is open, and there the filter
        // does cut — so the identity above is the band limit's doing, not a filter that never runs
        var open = 0;
        Parallel.ForEach(cells.Take(2000), c =>
        {
            var q = HalogenLakes.Direction(map.Width, map.Height, c.I, c.J);
            if (HalogenTerrain.GroundAt(W, q, fp / 2, true).ErosionKm != 0) Interlocked.Increment(ref open);
        });
        log.WriteLine($" the lake grid's {map.Width}×{map.Height} cells ({fp * R:0.00} km): eroded against base height at "
            + $"{cells.Count} of them, {differ} differ; at half that footprint (band 0 open to {HalogenErosion.Band(0, fp / 2):0.00}) "
            + $"the filter cuts {open} of 2000");
        Assert.Equal(0, differ);
        Assert.True(open > 1000, $"only {open} of 2000 cells are cut at half the grid's footprint");
        // the whole map, built with the filter switched off, is the same map
        var bare = HalogenLakes.Build(W with { Erosion = 0 });
        Assert.Equal(map.Depth, bare.Depth);
        Assert.Equal(map.Spill, bare.Spill);
        // and a grid fine enough to open a gully band is refused rather than flooded
        Assert.Throws<ArgumentOutOfRangeException>(() => HalogenLakes.Heights(W, 7200, 3600));
    }

    // ───────────────────── the shader and the twin ─────────────────────

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void GpuGradient_MatchesTheTwin_OnThePrecisePath()
    {
        // Anchored and under halPreciseGradFp — where halHeightKmD takes the erosion's gradient in df64 (Ruling BN), and
        // so what the 1 mm height parity, the two-anchor test and the 1 cm hit test all read. The land composition's chain rule cancels its layers' contributions by up
        // to 24 times, and a last-bit difference in its inputs (the noise sums, the octave coordinates) is amplified by
        // that much: measured in the twin, one float rounding on each input moves |∇h| by 1.5e-5 at worst, whatever the
        // grouping (Ruling BI; the task report, §9). So on this path the gradient pass is df64, the basin depth is read
        // from the anchor's own latitude and longitude in df64, and the bounds are half the height bound: 0.5 mm of
        // delta, the gradient to a part in a million, and the depth the fade reads to a centimetre.
        Assert.True(1e-7 < HalogenErosion.PreciseGradFp, "the precise path's footprint is not under the erosion gradient's df64 gate");
        GradientParity(fp: 1e-7, mode: 0, gradBound: 1e-6, deltaBoundMm: .5, depthBoundKm: .01e-3);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void GpuGradient_MatchesTheTwin_OnTheFloatPath()
    {
        // Everywhere else the gradient pass stays in float (Ruling BI), and its parity is what float gives: the bounds
        // here are Task 5b's first measurement with headroom. At a 340 m footprint, where the band limit has closed part
        // of the ladder, so the two sides must also agree about the band.
        // The delta's bound was 100 mm, set when a twin bug made the worst 19.5 mm (review, Minor 5). Fix round 1 measured
        // 11.9 mm (no fast math) and 12.9 mm (Kerr's options and library), and it is 30 mm now: a regression of 2.3× fails.
        // Ruling BN's law, a tenth of the footprint, would be 34 m here, so it cannot stand in for this bound; it governs
        // the band from HalogenErosion.PreciseGradFp to PreciseFootprint (ErosionGradient_RunsInDf64_OnlyWhereFloatWouldShow).
        GradientParity(fp: 1e-4, mode: 1, gradBound: 2e-4, deltaBoundMm: 30, depthBoundKm: .3e-3);
    }

    /// <summary>The gradient-returning height, shader against twin (halEroGrad/halEroGradD against
    /// HalogenTerrain.LandGradient), and the delta it drives, at 400 anchored places on the ground. Mode as
    /// halogen_grad_probe's: 0 as the heights choose, 1 float.</summary>
    void GradientParity(double fp, int mode, double gradBound, double deltaBoundMm, double depthBoundKm)
    {
        var rng = new Random(4711);
        var plane = HalogenErosion.Of(W);
        const int n = 400;
        var qs = new List<D3>();
        var worlds = new List<GpuWorld>();
        var input = new List<System.Numerics.Vector4>();
        for (var i = 0; i < n; i++)
        {
            var q = RandomDir(rng);
            var p = q * (1 + HalogenTerrain.GroundAt(W, q, fp, true).Km / R);
            var gw = HalogenTerrainTests.WorldAt(q * (1 + (HalogenTerrain.GroundAt(W, q, 1e-6, true).Km + 1) / R));
            var a = new D3(gw.Anchor.X, gw.Anchor.Y, gw.Anchor.Z);
            var rel = new D3((float)(p - a).X, (float)(p - a).Y, (float)(p - a).Z);
            worlds.Add(gw);
            input.Add(new System.Numerics.Vector4((float)rel.X, (float)rel.Y, (float)rel.Z, (float)fp));
            input.Add(new System.Numerics.Vector4(1, i, mode, 0));
            qs.Add((rel + a).Normalized);
        }
        foreach (var probe in HalogenTerrainTests.Probes())
            using (probe)
            {
                var ws = worlds.ToArray();
                var gr = probe.Gradients(ws, HalogenTerrainTests.Plane(ws), [.. input]);
                var relG = new List<double>();
                var relD = new List<double>();
                double worstDepth = 0, worstSoft = 0;
                for (var i = 0; i < n; i++)
                {
                    var t = HalogenTerrain.GroundAt(W, qs[i], fp, true);
                    HalogenTerrain.LandGradient(W, qs[i], fp, out var soft);
                    worstSoft = Math.Max(worstSoft, Math.Abs(gr[i].SoftKm - soft));
                    worstDepth = Math.Max(worstDepth, Math.Abs(gr[i].DepthKm - plane.At(qs[i])));
                    if (t.GradKm.Length > 0) relG.Add(Math.Abs(gr[i].SlopeLen - t.GradKm.Length) / t.GradKm.Length);
                    if (t.ErosionKm != 0 || gr[i].DeltaKm != 0) relD.Add(Math.Abs(gr[i].DeltaKm - t.ErosionKm) * 1e6);      // mm (Minor 6: where either side carves)
                }
                relG.Sort(); relD.Sort();
                log.WriteLine($"{probe}, fp {fp:0e+0}, mode {mode}: |∇h| relative to the twin — median "
                    + $"{relG[relG.Count / 2]:0.0e+0}, 99th {relG[(int)(relG.Count * .99)]:0.0e+0}, worst {relG[^1]:0.0e+0} "
                    + $"({relG.Count} places)");
                log.WriteLine($"{probe}: |delta − twin's delta| — median {relD[relD.Count / 2]:0.0000} mm, "
                    + $"99th {relD[(int)(relD.Count * .99)]:0.0000} mm, worst {relD[^1]:0.0000} mm ({relD.Count} carved)");
                log.WriteLine($"{probe}: the gradient's own field worst {worstSoft * 1000:0.000000} m; the basin depth the "
                    + $"fade reads, worst {worstDepth * 1000:0.000} m (the same floats on both sides, indexed by a float "
                    + "latitude and longitude on the float path and from the anchor's own in df64 on the precise one)");
                Assert.True(relG[^1] < gradBound, $"{probe}: |∇h| worst relative parity {relG[^1]:0.0e+0}");
                // The delta's bound is absolute, in millimetres: the relative figure is meaningless where the band or the
                // fade has all but closed the carve, and it is the absolute height difference that a march and a normal
                // actually see.
                Assert.True(relD[^1] < deltaBoundMm, $"{probe}: the delta's worst parity {relD[^1]:0.0000} mm");
                Assert.True(worstDepth < depthBoundKm, $"{probe}: the basin depth differs by {worstDepth * 1000:0.000} m");
            }
    }

    // ────────────────────────────── small tools ──────────────────────────────

    /// <summary>Local minima of a transect whose topographic prominence is at least <paramref name="prom"/>: from the
    /// minimum, walk each way until the ground first goes lower than it (or the transect ends); the highest point passed
    /// is that side's col, and the lower of the two cols, less the minimum, is the prominence — the depth of water the
    /// valley holds along this line. <paramref name="monotone"/> counts instead the rise of each wall to its first
    /// crest, which is what this test used to count: a gully on the wall stops that walk however deep the valley.</summary>
    static int Minima(double[] h, double prom, bool monotone = false)
    {
        var n = 0;
        for (var i = 1; i < h.Length - 1; i++)
        {
            if (h[i] > h[i - 1] || h[i] >= h[i + 1]) continue;
            double left = h[i], right = h[i];
            if (monotone)
            {
                for (var j = i - 1; j >= 0 && h[j] >= h[j + 1]; j--) left = h[j];
                for (var j = i + 1; j < h.Length && h[j] >= h[j - 1]; j++) right = h[j];
            }
            else
            {
                for (var j = i - 1; j >= 0 && h[j] >= h[i]; j--) left = Math.Max(left, h[j]);
                for (var j = i + 1; j < h.Length && h[j] >= h[i]; j++) right = Math.Max(right, h[j]);
            }
            if (Math.Min(left, right) - h[i] >= prom) n++;
        }
        return n;
    }

    /// <summary>The mean periodogram of <paramref name="count"/> transects (or of their erosion deltas), each detrended by
    /// least squares and Hann-tapered: an untapered profile's two ends do not meet, and the jump leaks a k^−2 spectrum of
    /// its own over everything steeper.</summary>
    static double[] Periodogram(Random rng, int n, double arcKm, int count, bool erode, bool delta = false)
    {
        var pow = new double[n / 2];
        for (var t = 0; t < count; t++)
        {
            var seed = rng.Next();
            AddPower(pow, delta ? TransectDelta(new Random(seed), n, arcKm) : Transect(new Random(seed), n, arcKm, erode), count);
        }
        return pow;
    }

    /// <summary>The mean periodogram of the heights along the given segments (<see cref="RegionSegments"/>), each at a
    /// footprint of one spacing, as <see cref="Periodogram(Random, int, double, int, bool, bool)"/> takes it.</summary>
    static double[] Periodogram(D3[][] segments, double arcKm, bool erode)
    {
        var n = segments[0].Length;
        var pow = new double[n / 2];
        foreach (var pts in segments) AddPower(pow, Heights(pts, arcKm / n / R, erode), segments.Length);
        return pow;
    }

    /// <summary>Adds one profile's periodogram, over count, to pow: detrended by least squares, then Hann-tapered.</summary>
    static void AddPower(double[] pow, double[] h, int count)
    {
        var n = h.Length;
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        for (var i = 0; i < n; i++) { sx += i; sy += h[i]; sxx += (double)i * i; sxy += i * h[i]; }
        var slope = (n * sxy - sx * sy) / (n * sxx - sx * sx);
        var icpt = (sy - slope * sx) / n;
        for (var i = 0; i < n; i++) h[i] = (h[i] - icpt - slope * i) * (.5 - .5 * Math.Cos(2 * Math.PI * i / (n - 1)));
        var (re, im) = Fft(h);
        for (var i = 1; i < n / 2; i++) pow[i] += (re[i] * re[i] + im[i] * im[i]) / count;
    }

    // ── Ruling BS: Aharonson et al.'s regions, in the field's own masks ──

    /// <summary>
    /// Whether a point is in a region. Aharonson, Zuber and Rothman 2001 (PowerSpectrum_Highlands_AreRegionA), §8, measured
    /// Mars' spectrum by region: "Region A is bounded by latitudes 60°S and 30°S and by longitudes 150°E and 210°E" — the
    /// heavily cratered southern highlands — and "Region B surrounds the planet in longitude and is bounded by latitudes
    /// 60°N–75°N", the smooth northern plains. Both lie off the volcanic provinces and Valles Marineris. Here the regions are
    /// fixed by the composition's own masks (<see cref="HalogenTerrain.MasksAt"/>), never by the heights measured:
    /// <list type="bullet">
    /// <item>a highland point has the highland weight at 1 (province height P over HalogenTerrain.HighlandHi, 1.15 km); a
    /// plains point has it at 0 (P under HighlandLo, 0.85 km) — the two sides of the province midline;</item>
    /// <item>both lie outside every massif and every canyon: the massif weight m (the belt and dome masks) and the canyon
    /// weight c (the rift masks) are exactly 0, the masks' own supports, so the massif belts and the rifts are out.</item>
    /// </list>
    /// A segment or window is in a region only if every one of its samples is.
    /// </summary>
    static bool InRegion(HalogenTerrain.Masks m, bool highlands) =>
        m.Massif == 0 && m.Canyon == 0 && m.Highland == (highlands ? 1 : 0);

    /// <summary>The n points of the great-circle segment of arcKm centred on a random direction from rng, along its frame's
    /// first tangent: the segment <see cref="Transect"/> samples.</summary>
    static D3[] Segment(Random rng, int n, double arcKm)
    {
        var q = RandomDir(rng);
        var (e, _) = Frame(q);
        var pts = new D3[n];
        for (var i = 0; i < n; i++) pts[i] = Step(q, e, (i - n * .5) * arcKm / n / R);
        return pts;
    }

    /// <summary>Whether every stride-th point is in the region (<see cref="InRegion"/>).</summary>
    static bool AllInRegion(D3[] pts, bool highlands, int stride = 1)
    {
        var ok = true;
        Parallel.For(0, (pts.Length + stride - 1) / stride, (i, state) =>
        {
            if (InRegion(HalogenTerrain.MasksAt(W, pts[i * stride]), highlands)) return;
            ok = false;
            state.Stop();
        });
        return ok;
    }

    /// <summary>The first count segments from rng (<see cref="Segment"/>) that lie wholly in the region: screened at every
    /// 32nd sample, then checked at every one.</summary>
    static D3[][] RegionSegments(Random rng, bool highlands, int count, int n, double arcKm)
    {
        var found = new List<D3[]>();
        for (var tries = 0; found.Count < count; tries++)
        {
            Assert.True(tries < 50000, $"only {found.Count} of {count} segments of {arcKm} km lie wholly in the {(highlands ? "highlands" : "plains")}");
            var pts = Segment(rng, n, arcKm);
            if (AllInRegion(pts, highlands, 32) && AllInRegion(pts, highlands)) found.Add(pts);
        }
        return found.ToArray();
    }

    /// <summary>The heights at the points, at footprint fp.</summary>
    static double[] Heights(D3[] pts, double fp, bool erode)
    {
        var h = new double[pts.Length];
        Parallel.For(0, pts.Length, i => h[i] = HalogenTerrain.GroundAt(W, pts[i], fp, erode).Km);
        return h;
    }

    /// <summary>A window's RMS slope (degrees): the three-point central difference at the spacing, as Aharonson et al.
    /// take MOLA's.</summary>
    static double RmsSlopeDeg(double[] h, double spacingKm)
    {
        double s2 = 0;
        for (var i = 1; i < h.Length - 1; i++)
        {
            var t = (h[i + 1] - h[i - 1]) / (2 * spacingKm);
            s2 += t * t;
        }
        return Math.Atan(Math.Sqrt(s2 / (h.Length - 2))) * 180 / Math.PI;
    }

    /// <summary>The exponent β of a periodogram's power law, P ∝ k^−β, fitted by least squares in log–log over the
    /// wavelengths <paramref name="loKm"/> to <paramref name="hiKm"/>.</summary>
    static double SpectralSlope(double[] pow, double arcKm, double loKm, double hiKm)
    {
        double sx = 0, sy = 0, sxx = 0, sxy = 0;
        var m = 0;
        for (var i = 1; i < pow.Length; i++)
        {
            var lam = arcKm / i;
            if (lam < loKm || lam > hiKm || pow[i] <= 0) continue;
            double x = Math.Log(1 / lam), y = Math.Log(pow[i]);
            sx += x; sy += y; sxx += x * x; sxy += x * y; m++;
        }
        return m < 4 ? double.NaN : -(m * sxy - sx * sy) / (m * sxx - sx * sx);
    }

    /// <summary>Drainage basins on a latitude–longitude grid (columns wrap; rows stop at the poles), as the catchments of
    /// the grid's sinks: cells are taken lowest first and each joins the basin of the neighbours already taken — a flood
    /// from every sink at once. Where two basins meet, the younger (higher-floored) one is merged into the older if it is
    /// shallower there than <paramref name="persistKm"/>, and otherwise kept as a basin of its own for good: a sink that
    /// spills over a lip lower than that is a hollow in its neighbour's basin, not a basin. Returns each cell's basin as
    /// the index of the cell that roots it.</summary>
    static int[] Basins(float[] h, int w, int ht, double persistKm)
    {
        var n = h.Length;
        var order = new int[n];
        for (var i = 0; i < n; i++) order[i] = i;
        Array.Sort((float[])h.Clone(), order);
        var parent = new int[n];
        Array.Fill(parent, -1);
        var floor = new float[n];
        var kept = new bool[n];
        int Find(int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }
        var roots = new int[8];
        foreach (var c in order)
        {
            int ci = c % w, cj = c / w, nr = 0;
            for (var dj = -1; dj <= 1; dj++)
            {
                var j = cj + dj;
                if (j < 0 || j >= ht) continue;
                for (var di = -1; di <= 1; di++)
                {
                    if (di == 0 && dj == 0) continue;
                    var nb = j * w + (ci + di + w) % w;
                    if (parent[nb] < 0) continue;
                    var r = Find(nb);
                    if (Array.IndexOf(roots, r, 0, nr) < 0) roots[nr++] = r;
                }
            }
            if (nr == 0) { parent[c] = c; floor[c] = h[c]; continue; }
            var o = roots[0];
            for (var k = 1; k < nr; k++) if (floor[roots[k]] < floor[o]) o = roots[k];
            for (var k = 0; k < nr; k++)
            {
                var r = roots[k];
                if (r == o) continue;
                if (!kept[r] && h[c] - floor[r] < persistKm) parent[r] = o;
                else kept[r] = true;
            }
            parent[c] = o;
        }
        var label = new int[n];
        for (var c = 0; c < n; c++) label[c] = Find(c);
        return label;
    }

    /// <summary>A radix-2 FFT of a real series whose length is a power of two.</summary>
    static (double[] Re, double[] Im) Fft(double[] x)
    {
        var n = x.Length;
        double[] re = [.. x], im = new double[n];
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len, wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var j = 0; j < len / 2; j++)
                {
                    double ur = re[i + j], ui = im[i + j];
                    double vr = re[i + j + len / 2] * cr - im[i + j + len / 2] * ci;
                    double vi = re[i + j + len / 2] * ci + im[i + j + len / 2] * cr;
                    re[i + j] = ur + vr; im[i + j] = ui + vi;
                    re[i + j + len / 2] = ur - vr; im[i + j + len / 2] = ui - vi;
                    (cr, ci) = (cr * wr - ci * wi, cr * wi + ci * wr);
                }
            }
        }
        return (re, im);
    }
}
