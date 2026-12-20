using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The strata profile (Ruling AL/AZ). The hard layer in each band stands proud of the softer rock around it, by a fixed
/// fraction of the band, gated to the slopes where rock outcrops. What this replaced quantised the height into 300–600 m
/// steps, which did two measurable things wrong: it multiplied a slope by up to 3.3, pushing the terrain past the march's
/// own halSlopeBound of 3 so the march could step through a riser and draw it as a hard edge; and because the step was a
/// fixed height rather than a fixed fraction, on nearly level ground one band boundary became an escarpment kilometres
/// wide — the overlapping lens shapes draped across the slopes.
/// </summary>
public class HalogenStrataTests(ITestOutputHelper log)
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

    static D3 Tangent(D3 q, Random r)
    {
        var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
        var e2 = D3.Cross(q, e1);
        var a = 2 * Math.PI * r.NextDouble();
        return e1 * Math.Cos(a) + e2 * Math.Sin(a);
    }

    /// <summary>The height a distance km from q along the tangent e, at footprint fp.</summary>
    static double H(D3 q, D3 e, double km, double fp) => HalogenTerrain.HeightKm(W, (q * Math.Cos(km / R) + e * Math.Sin(km / R)).Normalized, fp);

    /// <summary><see cref="H"/> without the erosion filter: the base field the strata are a layer of.</summary>
    static double Base(D3 q, D3 e, double km, double fp) =>
        HalogenTerrain.GroundAt(W, (q * Math.Cos(km / R) + e * Math.Sin(km / R)).Normalized, fp, false).Km;

    [Fact]
    public void Hard_IsZeroInValueAndSlope_AtBothEndsOfTheBand()
    {
        // what makes the sum C1 in the height: the layer's relief and its slope both vanish at the layer's edges, and so
        // at the band's, however the band index changes underfoot
        Assert.Equal(0, HalogenTerrain.Hard(0));
        Assert.Equal(0, HalogenTerrain.Hard(HalogenTerrain.StrataHard));
        Assert.Equal(0, HalogenTerrain.Hard(.999));
        // the slope at each edge is 0, not merely small: shrinking the step by ten divides the one-sided slope by ten
        double Slope(double x, double d) => (HalogenTerrain.Hard(x + d) - HalogenTerrain.Hard(x)) / d;
        foreach (var (name, at) in new[] { ("lower", 0.0), ("upper", HalogenTerrain.StrataHard) })
        {
            double s1 = Math.Abs(Slope(at, at > 0 ? -1e-4 : 1e-4)), s2 = Math.Abs(Slope(at, at > 0 ? -1e-5 : 1e-5));
            log.WriteLine($"the layer's {name} edge: one-sided slope {s1:0.00000} over 1e-4, {s2:0.00000} over 1e-5");
            Assert.True(s2 < .2 * s1, $"the layer's slope at its {name} edge does not fall with the step ({s1:0.00000} then {s2:0.00000}): it is not 0");
        }
        Assert.True(HalogenTerrain.Hard(HalogenTerrain.StrataHard / 2) > .999, "the layer does not reach its full relief");

        // and the displacement itself, swept through many bands at a footprint that leaves them all on: continuous,
        // bounded by its amplitude, and never steep enough to fold the ground back on itself
        const double sigma = .45;
        double lo = 0, hi = 0, worst = 0, prev = HalogenTerrain.Strata(W, 0, -2, sigma, 0);
        const int n = 400_000; const double span = 4.0;
        for (var i = 1; i <= n; i++)
        {
            var v = HalogenTerrain.Strata(W, 0, -2 + i * span / n, sigma, 0);
            worst = Math.Max(worst, Math.Abs(v - prev) / (span / n));
            lo = Math.Min(lo, v); hi = Math.Max(hi, v); prev = v;
        }
        log.WriteLine($"the displacement over {span} km of height at sigma {sigma} km: {lo * 1000:0.0} to {hi * 1000:0.0} m, " +
            $"steepest d(disp)/dh {worst:0.000} (the strata multiply a slope by at most {1 + worst:0.00})");
        Assert.True(hi <= 2 * HalogenTerrain.StrataAmp * sigma, $"the displacement reaches {hi * 1000:0.0} m, over what its amplitude allows");
        Assert.True(worst < 1, $"d(disp)/dh reaches {worst:0.000}: at 1 or more the strata invert the ground's own slope");
    }

    [Fact]
    public void Strata_FadeOutAtTheFootprint()
    {
        // each band goes as the footprint reaches it, finest first, so nothing is raised that cannot be resolved
        const double sigma = .45;
        double[] fps = [0, 1e-6, 1e-5, 3e-5, 1e-4, 1e-3];
        var at = new double[fps.Length];
        for (var k = 0; k < fps.Length; k++)
            for (var i = 0; i < 20_000; i++)
                at[k] = Math.Max(at[k], HalogenTerrain.Strata(W, fps[k], -2 + i * 4.0 / 20_000, sigma, 0));
        log.WriteLine("the displacement's reach by footprint: " + string.Join(", ", fps.Select((f, k) => $"{f * R * 1000:0} m -> {at[k] * 1000:0.0} m")));
        for (var k = 1; k < fps.Length; k++)
            Assert.True(at[k] <= at[k - 1] + 1e-9, $"footprint {fps[k]:0.0e+00} raises more relief than {fps[k - 1]:0.0e+00}");
        Assert.Equal(0, at[^1]);
    }

    [Fact]
    public void Slopes_StayUnderTheMarchsBound()
    {
        // the march steps (altitude − height)/halSlopeBound, so ground steeper than that bound can run past a step's end
        // and be stepped through. The old terrace profile multiplied a slope by up to 3.3, and 2 of these 20,000 places
        // reached 3.14, over the bound of 3.
        var rng = new Random(101);
        var slopes = new double[20_000];
        for (var i = 0; i < slopes.Length; i++)
        {
            var q = RandomDir(rng);
            var h = HalogenTerrain.HeightKm(W, q, 0);
            var e1 = Tangent(q, rng); var e2 = D3.Cross(q, e1);
            double s1 = (H(q, e1, .05, 0) - h) / .05, s2 = (H(q, e2, .05, 0) - h) / .05;
            slopes[i] = Math.Sqrt(s1 * s1 + s2 * s2);
        }
        Array.Sort(slopes);
        log.WriteLine($"slope over a 50 m baseline, {slopes.Length} places: median {slopes[slopes.Length / 2]:0.000}, " +
            $"99th {slopes[(int)(slopes.Length * .99)]:0.000}, 99.9th {slopes[(int)(slopes.Length * .999)]:0.000}, " +
            $"max {slopes[^1]:0.000} ({Math.Atan(slopes[^1]) * 180 / Math.PI:0.0}°); at or over the bound {HalogenTerrain.SlopeBound}: " +
            $"{slopes.Count(x => x >= HalogenTerrain.SlopeBound)}");
        Assert.True(slopes[^1] < HalogenTerrain.SlopeBound,
            $"the steepest of {slopes.Length} places is {slopes[^1]:0.000}, at or over the march's bound {HalogenTerrain.SlopeBound}");
    }

    [Fact]
    public void Strata_OutcropOnSlopes_NotAcrossLevelGround()
    {
        // The veil: a band drawn as a fixed height makes, on ground too gentle to spread it, an escarpment kilometres
        // wide. At places whose slope over 400 m is under 0.15, the worst slope over 40 m within a km reached 1.27 with the
        // old profile — twenty times the background. A relief that is a fixed fraction of the band spreads with the band
        // instead, and the slope gate keeps the strata off level ground to begin with. Measured here on level ground only
        // (under 0.05 over 400 m): a gentle flank is not level ground, and strata outcropping on one is the point.
        //
        // On the base field, without the erosion filter: the strata are a layer of the base composition and this is a
        // test of that layer's law. The gullies are cut in afterwards by a law of their own — their amplitude follows the
        // land's slope at HalogenErosion.GradFp, so a locally level bench on a regional slope gets them — and a V-groove centred on the
        // sample reads as level by this 400 m measure while its walls do not. That is what made this test fail once the
        // gully ladder forwarded the right slope (Task 5b fix round 1): 1.133 at a place whose base field's worst slope
        // over 40 m is 0.035, under a 631 m carve. The eroded field's slopes are Slopes_StayUnderTheMarchsBound's.
        var rng = new Random(103);
        var found = new List<(double H, double Bg, double Worst)>();
        for (var tries = 0; tries < 4000 && found.Count < 200; tries++)
        {
            var q = RandomDir(rng);
            var h0 = HalogenTerrain.GroundAt(W, q, 0, false).Km;
            var e = Tangent(q, rng);
            var bg = Math.Abs(Base(q, e, .2, 0) - Base(q, e, -.2, 0)) / .4;
            if (bg > .05) continue;                                          // level ground, not a gentle flank
            double worst = 0;                                                // within the very 400 m measured as level
            for (var i = -5; i < 5; i++) worst = Math.Max(worst, Math.Abs(Base(q, e, (i + 1) * .04, 0) - Base(q, e, i * .04, 0)) / .04);
            found.Add((h0, bg, worst));
        }
        var w = found.Select(x => x.Worst).OrderBy(x => x).ToArray();
        log.WriteLine($"{found.Count} places whose slope over 400 m is under 0.05: worst slope over 40 m of that 400 — " +
            $"median {w[w.Length / 2]:0.000}, 90th {w[(int)(w.Length * .9)]:0.000}, max {w[^1]:0.000}");
        foreach (var x in found.OrderByDescending(x => x.Worst).Take(5))
            log.WriteLine($"  h {x.H,8:0.000} km, background slope {x.Bg:0.0000}, worst local slope {x.Worst:0.000}");
        Assert.True(w[^1] < .25, $"on level ground the worst slope over 40 m is {w[^1]:0.000}: a band is still outcropping as an escarpment");
        log.WriteLine($"  (the old profile reached 1.268 here, and 0.578 at a place whose background slope was 0.0065)");
    }

}
