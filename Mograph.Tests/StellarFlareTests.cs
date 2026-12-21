using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Tests;

/// <summary>The red dwarf's own flare (RHI-2044): Davenport et al. 2014's light curve, a hot kernel whose filling factor
/// gives the requested peak, bluer than the photosphere, keyed on the star layer and packed into its look.</summary>
public class StellarFlareTests
{
    [Fact]
    public void Template_IsDavenport2014()
    {
        Assert.Equal(1, StellarFlare.Template(0), 9);
        Assert.Equal(0, StellarFlare.Template(-1), 9);
        Assert.Equal(0, StellarFlare.Template(-2), 9);
        Assert.Equal(.6890 * Math.Exp(-1.6) + .3030 * Math.Exp(-.2783), StellarFlare.Template(1), 9);
        Assert.Equal(1 - 1.941 * .5 - .175 * .25 + 2.246 * .125 - 1.125 * .0625, StellarFlare.Template(-.5), 9);
        // t½ is the full width at half maximum: the template is above ½ over about one unit of τ
        double lo = -1, hi = 0;
        for (var t = -1.0; t <= 0; t += 1e-4) if (StellarFlare.Template(t) >= .5) { lo = t; break; }
        for (var t = 0.0; t < 5; t += 1e-4) if (StellarFlare.Template(t) < .5) { hi = t; break; }
        Assert.InRange(hi - lo, .9, 1.1);
        // the gradual phase: still a few per cent ten half-widths on
        Assert.InRange(StellarFlare.Template(10), .015, .025);
    }

    [Fact]
    public void FillingFactor_GivesThePeak()
    {
        var ph = BodyLook.StarAt(3100);
        var x = StellarFlare.FillingFactor(1, ph, 9000);
        Assert.InRange(x, 1e-4, .05);
        Assert.Equal(2, StellarFlare.Boost(x, 1, ph, 9000).Y, 3);
        Assert.Equal(0, StellarFlare.FillingFactor(0, ph, 9000));
    }

    [Fact]
    public void Boost_IsBluer_AndNothingWithoutAFlare()
    {
        var ph = BodyLook.StarAt(3100);
        var b = StellarFlare.Boost(StellarFlare.FillingFactor(1, ph, 9000), 1, ph, 9000);
        Assert.True(b.Z > b.Y && b.Y > b.X, $"boost {b}");
        Assert.True(b.Z / b.X > 1.5, $"boost {b}");
        Assert.Equal(Vector3.One, StellarFlare.Boost(0, 1, ph, 9000));
        Assert.Equal(Vector3.One, StellarFlare.Boost(.01, 0, ph, 9000));       // on the far side
        // seen nearer the limb the kernel is foreshortened: less boost
        Assert.True(StellarFlare.Boost(.01, .3, ph, 9000).Z < StellarFlare.Boost(.01, 1, ph, 9000).Z);
    }

    [Fact]
    public void Params_RoundTrip_AndTheEventIsOffByDefault()
    {
        var s = new StarLayer();
        Assert.Equal(0, s.FlarePeak);
        foreach (var (id, v) in new[] { ("flareTime", 42.5), ("flarePeak", 1.5), ("flareHalf", 90.0), ("flareTemp", 10000.0), ("flareLat", 20.0), ("flareLon", -35.0) })
        {
            var p = s.Params().First(q => q.Id == id); p.Set(v);
            Assert.Equal(v, p.Get(), 9);
        }
        Assert.Equal((42.5, 1.5, 90.0, 10000.0, 20.0, -35.0), (s.FlareTime, s.FlarePeak, s.FlareHalf, s.FlareTemp, s.FlareLat, s.FlareLon));
    }

    [Fact]
    public void Pack_PutsTheEventInTheStarsSpareSlots()
    {
        var star = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Star" };
        var s = new StarLayer { TargetLayerId = star.Id };
        foreach (var (id, v) in new[] { ("flareTime", 42.5), ("flarePeak", 1.0), ("flareHalf", 90.0), ("flareTemp", 9500.0), ("flareLat", 30.0), ("flareLon", 60.0) })
            s.Params().First(q => q.Id == id).Set(v);
        var (packed, _) = BodyLook.Pack([s], _ => 0, [star], _ => (Vector3.Zero, 1));
        var L = packed[0];
        Assert.Equal(42.5f, L.A.W);
        Assert.Equal(90f, L.D.Z);
        Assert.Equal((float)StellarFlare.FillingFactor(1, BodyLook.StarAt(3100), 9500), L.D.W, 6);
        Assert.Equal(9500f, L.E.W);
        Assert.Equal(30 * MathF.PI / 180, L.F.W, 5);
        Assert.Equal(60 * MathF.PI / 180, L.G.W, 5);
        // off: no filling factor
        s.Params().First(q => q.Id == "flarePeak").Set(0);
        Assert.Equal(0f, BodyLook.Pack([s], _ => 0, [star], _ => (Vector3.Zero, 1)).Packed[0].D.W);
    }
}
