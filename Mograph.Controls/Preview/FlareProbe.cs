using System.Numerics;

namespace Mograph.Controls.Preview;

/// <summary>One star image the lens sees (RHI-2044): where it lands on the camera's tangent plane (x right, y up, as the
/// kernel's sx, sy), its apparent radius (rad, √(Ω/π) of what is visible) and the irradiance its visible pixels put on
/// the lens (Σ L·ΔΩ, linear rgb, before exposure), times the star's lens-flare strength.</summary>
public readonly record struct FlareSource(int Star, double Sx, double Sy, double Radius, Vector3 Phi);

/// <summary>A probe window: a W×H grid of rays (square pixels) centred at (Cx, Cy) on the tangent plane, Half its
/// half-height. Pixel (i, j) (j down) looks along (Cx + u·HalfW, Cy + v·Half), u, v at the pixel's centre in (−1, 1), as
/// the kernel's sx, sy with tanY = Half.</summary>
public readonly record struct ProbeWindow(double Cx, double Cy, double Half, int W, int H)
{
    public double HalfW => Half * W / H;
    public double Px => 2 * Half / H;
    public (double Sx, double Sy) At(int i, int j) => (Cx + ((i + .5) / W * 2 - 1) * HalfW, Cy + (1 - (j + .5) / H * 2) * Half);
    public bool Overlaps(ProbeWindow o) => Math.Abs(Cx - o.Cx) < HalfW + o.HalfW && Math.Abs(Cy - o.Cy) < Half + o.Half;
}

/// <summary>One connected star image in a probe window: its star look, flux-weighted centre, apparent radius, irradiance
/// (Σ L·ΔΩ), solid angle, extent, and whether it touches the window's border (then the window is too small).</summary>
public sealed record ProbeCluster(int Star, double Sx, double Sy, double Radius, Vector3 Phi, double Omega,
    double MinX, double MaxX, double MinY, double MaxY, bool TouchesEdge);

/// <summary>
/// The lens flare's probe (RHI-2044, Rulings 1–6 of docs/superpowers/plans/2026-12-21-red-dwarf-flare.md): the kernel
/// traces a few small grids of rays and marks the ones that end on a star; this finds the star images in them, so the
/// flare comes from where the light actually lands — past the ground, through the air, bent by the holes, shifted by the
/// camera's motion — weighted by how much of each image is visible and how bright it looks. Pure C#: the GPU part is
/// <c>MetalKerrRenderer.Flare.cs</c>.
/// </summary>
public static class FlareProbe
{
    public const int CoarseW = 160, Fine = 48, MaxFine = 256, LensSide = 256, MaxSources = 16, Grows = 2;

    /// <summary>The coarse pass: the frame × 1.25, 160 rays across at the frame's aspect.</summary>
    public static ProbeWindow Coarse(double tanY, double aspect) => new(0, 0, 1.25 * tanY, CoarseW, Math.Max(1, (int)Math.Round(CoarseW / aspect)));

    /// <summary>The star images in a probe's output (rgba floats per pixel, a = star look + 1, 0 = no star), per star look:
    /// pixels within <paramref name="link"/> pixels of each other (1: 8-connected) are one image, so a thin arc the rays
    /// sample as dots stays whole.</summary>
    public static List<ProbeCluster> Clusters(ProbeWindow w, ReadOnlySpan<float> rgba, int link = 1)
    {
        var id = new int[w.W * w.H];
        for (var k = 0; k < id.Length; k++) id[k] = rgba[4 * k + 3] > .5f ? (int)Math.Round(rgba[4 * k + 3]) : 0;
        var seen = new bool[id.Length];
        var list = new List<ProbeCluster>();
        var stack = new Stack<int>();
        for (var k0 = 0; k0 < id.Length; k0++)
        {
            if (id[k0] == 0 || seen[k0]) continue;
            var star = id[k0];
            double om = 0, wsum = 0, wx = 0, wy = 0, ox = 0, oy = 0, minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            Vector3 phi = default; var edge = false;
            stack.Push(k0); seen[k0] = true;
            while (stack.Count > 0)
            {
                var k = stack.Pop(); int i = k % w.W, j = k / w.W;
                var (sx, sy) = w.At(i, j);
                var dO = w.Px * w.Px / Math.Pow(1 + sx * sx + sy * sy, 1.5);
                var c = new Vector3(rgba[4 * k], rgba[4 * k + 1], rgba[4 * k + 2]) * (float)dO;
                phi += c; om += dO;
                double lum = .2126 * c.X + .7152 * c.Y + .0722 * c.Z;
                wsum += lum; wx += lum * sx; wy += lum * sy; ox += dO * sx; oy += dO * sy;
                minX = Math.Min(minX, sx); maxX = Math.Max(maxX, sx); minY = Math.Min(minY, sy); maxY = Math.Max(maxY, sy);
                if (i == 0 || j == 0 || i == w.W - 1 || j == w.H - 1) edge = true;
                for (var dj = -link; dj <= link; dj++)
                    for (var di = -link; di <= link; di++)
                    {
                        int ii = i + di, jj = j + dj;
                        if (ii < 0 || jj < 0 || ii >= w.W || jj >= w.H) continue;
                        var kk = jj * w.W + ii;
                        if (!seen[kk] && id[kk] == star) { seen[kk] = true; stack.Push(kk); }
                    }
            }
            var (cx, cy) = wsum > 0 ? (wx / wsum, wy / wsum) : (ox / om, oy / om);
            list.Add(new ProbeCluster(star - 1, cx, cy, Math.Sqrt(om / Math.PI), phi, om, minX, maxX, minY, maxY, edge));
        }
        return list;
    }

    /// <summary>The fine window round an image found in a coarser one: half-height 1.6 × its half-extent (padded by the
    /// coarser window's pixel) + 2 pixels of the frame.</summary>
    public static ProbeWindow Around(ProbeCluster c, ProbeWindow from, double mainPx)
    {
        var half = 1.6 * (Math.Max(c.MaxX - c.MinX, c.MaxY - c.MinY) / 2 + from.Px) + 2 * mainPx;
        return new((c.MinX + c.MaxX) / 2, (c.MinY + c.MaxY) / 2, half, Fine, Fine);
    }

    /// <summary>The camera's rest-frame spatial axes (as the kernel's Gram–Schmidt against its 4-velocity makes them, for
    /// flat space): each coordinate axis stretched by γ along the velocity β (in units of c), then orthonormalised
    /// forward, up, right.</summary>
    public static (D3 F, D3 R, D3 U) RestAxes(D3 eF, D3 eR, D3 eU, D3 beta)
    {
        var b2 = D3.Dot(beta, beta);
        D3 S(D3 a)
        {
            if (b2 < 1e-24) return a;
            var g = 1 / Math.Sqrt(1 - b2); var n = beta * (1 / Math.Sqrt(b2));
            return a + n * ((g - 1) * D3.Dot(a, n));
        }
        var f = S(eF).Normalized;
        var u = S(eU); u = (u - f * D3.Dot(u, f)).Normalized;
        var r = S(eR); r = (r - f * D3.Dot(r, f) - u * D3.Dot(r, u)).Normalized;
        return (f, r, u);
    }

    /// <summary>Aberration: the direction toward a source seen along <paramref name="n"/> in the coordinate frame, as a
    /// camera moving with β sees it, in its rest frame (the boost along β, no rotation).</summary>
    public static D3 Aberrate(D3 n, D3 beta)
    {
        var b2 = D3.Dot(beta, beta);
        if (b2 < 1e-24) return n;
        var g = 1 / Math.Sqrt(1 - b2); var bh = beta * (1 / Math.Sqrt(b2));
        var k = -n;                                                  // the photon's direction of travel
        var kPar = D3.Dot(k, bh); var kPerp = k - bh * kPar;
        var kp = kPerp + bh * (g * (kPar - Math.Sqrt(b2)));
        return (-kp).Normalized;
    }

    /// <summary>Where the straight-line image of a star (unit direction <paramref name="n"/>, angular radius
    /// <paramref name="angRadius"/>) lands for a camera moving with β: a fine window round it, or null when it is not
    /// ahead (its forward component ≤ 0.05).</summary>
    public static ProbeWindow? Predicted(D3 n, double angRadius, D3 beta, D3 eF, D3 eR, D3 eU, double mainPx)
    {
        var (f, r, u) = RestAxes(eF, eR, eU, beta);
        var m = Aberrate(n, beta);
        var df = D3.Dot(m, f);
        if (df <= .05) return null;
        double sx = D3.Dot(m, r) / df, sy = D3.Dot(m, u) / df;
        // a point on the disc's edge, aberrated the same way: the image's radius on the tangent plane
        var side = Math.Abs(D3.Dot(n, eU)) < .9 ? eU : eR;
        var p = (n * Math.Cos(angRadius) + (side - n * D3.Dot(side, n)).Normalized * Math.Sin(angRadius));
        var mp = Aberrate(p, beta); var dpf = Math.Max(D3.Dot(mp, f), 1e-6);
        var rad = Math.Sqrt(Math.Pow(D3.Dot(mp, r) / dpf - sx, 2) + Math.Pow(D3.Dot(mp, u) / dpf - sy, 2));
        return new ProbeWindow(sx, sy, 1.6 * rad + 2 * mainPx, Fine, Fine);
    }

    /// <summary>A lens's window (RHI-2044 Ruling 14): round the straight-line direction <paramref name="n"/> of a hole or a
    /// wormhole's mouth, as a camera moving with β sees it, 1.25 × its strong-lensing zone (angular radius
    /// <paramref name="zone"/>) + 2 pixels of the frame, <see cref="LensSide"/> rays a side; null when it is not ahead. The
    /// images there (a hole's secondary images and Einstein arcs, the star seen through a throat) can be thinner than the
    /// coarse pass's ray spacing.</summary>
    public static ProbeWindow? Lens(D3 n, double zone, D3 beta, D3 eF, D3 eR, D3 eU, double mainPx)
    {
        var (f, r, u) = RestAxes(eF, eR, eU, beta);
        var m = Aberrate(n, beta);
        var df = D3.Dot(m, f);
        if (df <= .05) return null;
        return new ProbeWindow(D3.Dot(m, r) / df, D3.Dot(m, u) / df, 1.25 * Math.Tan(Math.Min(zone, 1.2)) / df + 2 * mainPx, LensSide, LensSide);
    }

    /// <summary>Windows that overlap become one square window over both (so no image is counted twice), its pixels no
    /// coarser than the finer of the two (up to 256 a side).</summary>
    public static List<ProbeWindow> Merge(IEnumerable<ProbeWindow> windows)
    {
        var list = windows.ToList();
        for (var merged = true; merged;)
        {
            merged = false;
            for (var a = 0; a < list.Count && !merged; a++)
                for (var b = a + 1; b < list.Count && !merged; b++)
                {
                    if (!list[a].Overlaps(list[b])) continue;
                    var (p, q) = (list[a], list[b]);
                    double x0 = Math.Min(p.Cx - p.HalfW, q.Cx - q.HalfW), x1 = Math.Max(p.Cx + p.HalfW, q.Cx + q.HalfW);
                    double y0 = Math.Min(p.Cy - p.Half, q.Cy - q.Half), y1 = Math.Max(p.Cy + p.Half, q.Cy + q.Half);
                    var half = Math.Max(x1 - x0, y1 - y0) / 2;
                    var n = Math.Clamp((int)Math.Ceiling(2 * half / Math.Min(p.Px, q.Px)), Fine, MaxFine);
                    list[a] = new ProbeWindow((x0 + x1) / 2, (y0 + y1) / 2, half, n, n);
                    list.RemoveAt(b);
                    merged = true;
                }
        }
        return list;
    }

    /// <summary>The whole probe for one frame: the coarse pass, a fine window round every image it found and round every
    /// predicted image, merged; each fine window grown ×2 (up to twice) while an image touches its border; then the
    /// sources, brightest 16, each image's irradiance times its star's lens-flare strength. <paramref name="probe"/> traces
    /// a window and returns its rgba floats.</summary>
    public static FlareSource[] Run(Func<ProbeWindow, float[]> probe, ProbeWindow coarse, IEnumerable<ProbeWindow> predicted, double mainPx, Func<int, float> strength,
        IEnumerable<ProbeWindow>? lenses = null)
    {
        var windows = Clusters(coarse, probe(coarse)).Select(c => Around(c, coarse, mainPx)).Concat(predicted).Concat(lenses ?? []);
        var sources = new List<FlareSource>();
        foreach (var w0 in Merge(windows))
        {
            var w = w0; var found = Clusters(w, probe(w), Link(w));
            for (var g = 0; g < Grows && found.Any(c => c.TouchesEdge); g++) { w = w with { Half = w.Half * 2 }; found = Clusters(w, probe(w), Link(w)); }
            foreach (var c in found)
            {
                var s = strength(c.Star);
                if (s > 0 && c.Phi.X + c.Phi.Y + c.Phi.Z > 0) sources.Add(new FlareSource(c.Star, c.Sx, c.Sy, c.Radius, c.Phi * s));
            }
        }
        static int Link(ProbeWindow w) => Math.Max(1, w.W / 20);   // a fine window's image: pixels within 1/20 of it apart
        return [.. sources.OrderByDescending(s => s.Phi.X + s.Phi.Y + s.Phi.Z).Take(MaxSources)];
    }
}
