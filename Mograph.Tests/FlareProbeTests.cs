using System.Numerics;
using Mograph.Controls.Preview;

namespace Mograph.Tests;

/// <summary>The lens flare's probe on the CPU (RHI-2044): windows, images and sources from a stand-in for the kernel
/// that draws flat discs of uniform radiance on the tangent plane.</summary>
public class FlareProbeTests
{
    /// <summary>A disc on the tangent plane: star look, centre, radius, radiance.</summary>
    sealed record Disc(int Star, double X, double Y, double R, float L);

    /// <summary>The stand-in probe: rgba floats per pixel, a = star + 1 where a pixel's direction is on a disc.</summary>
    static Func<ProbeWindow, float[]> Probe(params Disc[] discs) => w =>
    {
        var px = new float[w.W * w.H * 4];
        for (var j = 0; j < w.H; j++)
            for (var i = 0; i < w.W; i++)
            {
                var (sx, sy) = w.At(i, j);
                foreach (var d in discs)
                    if ((sx - d.X) * (sx - d.X) + (sy - d.Y) * (sy - d.Y) < d.R * d.R)
                    {
                        var k = 4 * (j * w.W + i);
                        px[k] = px[k + 1] = px[k + 2] = d.L; px[k + 3] = d.Star + 1;
                    }
            }
        return px;
    };

    /// <summary>A disc's irradiance on the lens: radiance × its solid angle (small, near the axis).</summary>
    static double Flux(Disc d) => d.L * Math.PI * d.R * d.R / Math.Pow(1 + d.X * d.X + d.Y * d.Y, 1.5);

    const double TanY = .4, Aspect = 16.0 / 9, MainPx = 2 * TanY / 1080;

    [Fact]
    public void Windows_ThatOverlap_AreMerged()
    {
        var a = new ProbeWindow(.1, .05, .03, 48, 48);
        var b = new ProbeWindow(.12, .06, .02, 48, 48);
        var far = new ProbeWindow(-.2, -.1, .02, 48, 48);
        var m = FlareProbe.Merge([a, b, far]);
        Assert.Equal(2, m.Count);
        var w = m.Single(x => x.Cx > 0);
        Assert.True(w.Cx - w.HalfW <= a.Cx - a.HalfW + 1e-12 && w.Cx + w.HalfW >= b.Cx + b.HalfW - 1e-12);
        Assert.True(w.Cy - w.Half <= a.Cy - a.Half + 1e-12 && w.Cy + w.Half >= a.Cy + a.Half - 1e-12);

        // the coarse pass finds the disc and the prediction lands on it too: one source with the disc's flux, not two
        var disc = new Disc(0, .1, .05, .01, 3);
        var predicted = new ProbeWindow(.101, .049, 1.6 * .01 + 2 * MainPx, 48, 48);
        var s = FlareProbe.Run(Probe(disc), FlareProbe.Coarse(TanY, Aspect), [predicted], MainPx, _ => 1);
        var only = Assert.Single(s);
        Assert.InRange(only.Phi.Y / Flux(disc), .93, 1.07);
        Assert.InRange(only.Sx, .1 - .001, .1 + .001);
        Assert.InRange(only.Sy, .05 - .001, .05 + .001);
    }

    [Fact]
    public void Windows_GrowWhenTheImageTouchesTheEdge()
    {
        // a large image (strong lensing) the prediction underestimated, out of the coarse pass's reach
        var disc = new Disc(0, 1.2, 0, .05, 2);
        var predicted = new ProbeWindow(1.2, 0, .02, 48, 48);
        var s = FlareProbe.Run(Probe(disc), FlareProbe.Coarse(TanY, Aspect), [predicted], MainPx, _ => 1);
        var only = Assert.Single(s);
        Assert.InRange(only.Phi.Y / Flux(disc), .93, 1.07);
    }

    [Fact]
    public void Clusters_AreSeparated()
    {
        var w = new ProbeWindow(0, 0, .2, 96, 96);
        var probe = Probe(new Disc(0, -.1, 0, .03, 1), new Disc(0, .1, .02, .02, 1), new Disc(1, .1, -.1, .02, 1));
        var px = probe(w);
        var c = FlareProbe.Clusters(w, px).OrderBy(x => x.Sx).ThenBy(x => x.Sy).ToList();
        Assert.Equal(3, c.Count);
        Assert.Equal(0, c[0].Star); Assert.InRange(c[0].Sx, -.102, -.098);
        Assert.Equal(1, c[1].Star); Assert.InRange(c[1].Sy, -.102, -.098);
        Assert.Equal(0, c[2].Star); Assert.InRange(c[2].Sy, .018, .022);
        // the strength multiplies, and a star without a lens flare gives no source
        var s = FlareProbe.Run(probe, w, [], MainPx, star => star == 0 ? 2 : 0);
        Assert.Equal(2, s.Length);
        Assert.All(s, x => Assert.Equal(0, x.Star));
    }

    [Fact]
    public void Predicted_MatchesAberration()
    {
        D3 f = new(1, 0, 0), r = new(0, -1, 0), u = new(0, 0, 1);
        const double beta = .6, rad = .01;
        var D = Math.Sqrt((1 + beta) / (1 - beta));                  // 2: the Doppler factor head-on
        // dead ahead: the image's radius shrinks by D
        var w = FlareProbe.Predicted(f, rad, f * beta, f, r, u, MainPx)!.Value;
        Assert.InRange(w.Cx, -1e-9, 1e-9);
        Assert.InRange((w.Half - 2 * MainPx) / 1.6, rad / D * .98, rad / D * 1.02);
        // 30° off the motion: cos θ' = (cos θ + β)/(1 + β cos θ), to the right
        var th = Math.PI / 6;
        var n = new D3(Math.Cos(th), -Math.Sin(th), 0);
        var w2 = FlareProbe.Predicted(n, rad, f * beta, f, r, u, MainPx)!.Value;
        var thp = Math.Acos((Math.Cos(th) + beta) / (1 + beta * Math.Cos(th)));
        Assert.InRange(w2.Cx, Math.Tan(thp) - 1e-6, Math.Tan(thp) + 1e-6);
        Assert.InRange(w2.Cy, -1e-9, 1e-9);
        // at rest, the straight line
        var w3 = FlareProbe.Predicted(n, rad, default, f, r, u, MainPx)!.Value;
        Assert.InRange(w3.Cx, Math.Tan(th) - 1e-9, Math.Tan(th) + 1e-9);
        // behind the camera: no window
        Assert.Null(FlareProbe.Predicted(-f, rad, default, f, r, u, MainPx));
    }
}
