using System.Globalization;

namespace Mograph.Controls.Preview;

/// <summary>The kernel's tone curve.</summary>
public enum ToneCurve
{
    /// <summary>Narkowicz's per-channel ACES fit (Kerr.metal's own). Its channels clip one at a time.</summary>
    Aces,
    /// <summary>AgX (Sobotka; Wrensch's minimal fit, Tone.metal). Highlights roll off and desaturate toward white.</summary>
    Filmic,
}

/// <summary>An auto-exposed frame's meter reading.</summary>
/// <param name="Stops">The exposure the frame was rendered at (<see cref="IRenderScene.Exposure"/>'s units).</param>
/// <param name="LogAverage">The whole frame's log-average linear luminance, before exposure.</param>
/// <param name="Highlight">The 99.5th percentile of the pixels' brightest channel on the display, through the filmic
/// curve at <paramref name="Stops"/> (display-linear, 0–1).</param>
/// <param name="HighlightLimited">The highlights set the exposure, not the key.</param>
public readonly record struct MeterReading(double Stops, double LogAverage, double Highlight, bool HighlightLimited)
{
    /// <summary>What the meter read for this frame alone, when a film's <see cref="ExposureSmoother"/> moved
    /// <see cref="Stops"/> off it; null when the frame was exposed as metered.</summary>
    public double? Unsmoothed { get; init; }
}

/// <summary>
/// A film's auto-exposure over time (Ruling DY): the exposure follows the meter as an eye or a camera's AE does, a
/// first-order lag in stops — log exposure, where a doubling of the light is the same step at any brightness — with a
/// time constant of <see cref="TimeConstant"/> seconds of film time. The meter is held over each frame's interval, so a
/// frame <c>dt</c> after the last moves the exposure 1 − e^(−dt/τ) of the way to its own reading, whatever the frame
/// rate: a step in the scene's brightness is 63% made up after τ.
/// <para>The first frame takes the meter as it reads, and so does any frame whose film time does not move forward (a new
/// take, or a still rendered on its own): there is nothing to lag behind.</para>
/// </summary>
public sealed class ExposureSmoother(double timeConstant = 1)
{
    /// <summary>τ, in seconds of film time.</summary>
    public double TimeConstant { get; } = timeConstant > 0 ? timeConstant : throw new ArgumentOutOfRangeException(nameof(timeConstant));
    double _time = double.NaN, _stops;

    /// <summary>The exposure (stops) for the frame at film time <paramref name="time"/>, whose meter read
    /// <paramref name="metered"/>.</summary>
    public double Next(double time, double metered)
    {
        if (double.IsNaN(_time) || !(time > _time)) _stops = metered;
        else _stops = metered + (_stops - metered) * Math.Exp(-(time - _time) / TimeConstant);
        _time = time;
        return _stops;
    }

    /// <summary>Forget the past: the next frame is a first frame (a cut, a new take).</summary>
    public void Reset() => _time = double.NaN;
}

/// <summary>
/// The full-frame exposure meter (Task 8a fix round 1, Ruling DQ). The meter reads the frame's own linear radiance
/// before exposure: the kernel's tail writes it out in the meter's pass, so every pixel counts — sky, lakes, meshes and
/// the lens's flare included.
/// <list type="number">
/// <item>The key: the log-average luminance L̄ = exp(mean ln(δ + L)) is brought to middle grey's 0.18 (Reinhard et al.
/// 2002, "Photographic tone reproduction for digital images", SIGGRAPH, eqs. 1–2; δ = 1e-9 keeps a black pixel finite).
/// The kernel scales radiance by 2^stops · <see cref="Gain"/> before its tone curve, so stops = log₂(0.18 / (Gain · L̄)).</item>
/// <item>Highlight protection: after that exposure, the 99.5th-percentile pixel must not pass the filmic curve's
/// shoulder, the level where grey shows at <see cref="ShoulderDisplay"/> (grey <see cref="Shoulder"/>). Where it would,
/// the exposure is lowered until it sits on the shoulder. The pixel is measured by its brightest channel through the
/// curve, not by its luminance. For grey the two agree. The Cl₂ sky is about 6 : 1 : 0 in r : g : b, so its red runs
/// three times its luminance: held by luminance alone, its red still clipped across the star-rise sky.</item>
/// </list>
/// </summary>
public static class ExposureMeter
{
    /// <summary>Middle grey.</summary>
    public const double Key = .18;
    /// <summary>The kernel's fixed scale on top of 2^exposure. MetalKerrRenderer.KernelSource writes this value into the
    /// kernel's exposure line as it compiles it, so the meter and the kernel cannot drift apart (review M6).</summary>
    public const double Gain = .9;
    /// <summary>Reinhard's δ: a pixel's luminance is floored here inside the log.</summary>
    public const double Delta = 1e-9;
    /// <summary>The percentile the highlight protection holds to the shoulder.</summary>
    public const double HighlightPercentile = .995;
    /// <summary>The display level that marks the end of the filmic curve's shoulder: grey there shows at 0.9
    /// display-linear (243 of 255 after the kernel's 1/2.2 gamma). Past it, everything that is left is pressed into the
    /// top dozen codes.</summary>
    public const double ShoulderDisplay = .9;

    /// <summary>The exposed grey level where the filmic curve (Tone.metal's AgX) shows at <see cref="ShoulderDisplay"/>, by
    /// Rec. 709 luminance of its output: 5.4794. Found by bisection on <see cref="Filmic"/>.</summary>
    public static readonly double Shoulder = ShoulderOf(ShoulderDisplay);

    static double ShoulderOf(double y)
    {
        double lo = .18, hi = 1e3;
        for (var k = 0; k < 100; k++)
        {
            var m = Math.Sqrt(lo * hi); var f = Filmic(m, m, m);
            if (Luminance(f.R, f.G, f.B) < y) lo = m; else hi = m;
        }
        return Math.Sqrt(lo * hi);
    }

    /// <summary>The filmic curve in double: Tone.metal's <c>filmicTone</c>, step for step (the shoulder is found on it;
    /// FilmicCurve_HandComputed holds the kernel's to it).</summary>
    public static (double R, double G, double B) Filmic(double r, double g, double b)
    {
        const double lo = -12.47393, hi = 4.026069;
        static double Enc(double v) => (Math.Clamp(Math.Log2(Math.Max(v, 1e-10)), lo, hi) - lo) / (hi - lo);
        static double Sig(double x) { double x2 = x * x, x4 = x2 * x2; return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + .4298 * x2 + .1191 * x - .00232; }
        double a = Sig(Enc(.842479062253094 * r + .0784335999999992 * g + .0792237451477643 * b)),
               c = Sig(Enc(.0423282422610123 * r + .878468636469772 * g + .0791661274605434 * b)),
               d = Sig(Enc(.0423756549057051 * r + .0784336 * g + .879142973793104 * b));
        static double Out(double v) => Math.Pow(Math.Max(v, 0), 2.2);
        return (Out(1.19687900512017 * a - .0980208811401368 * c - .0990297440797205 * d),
                Out(-.0528968517574562 * a + 1.15190312990417 * c - .0989611768448433 * d),
                Out(-.0529716355144438 * a - .0980434501171241 * c + 1.15107367264116 * d));
    }

    /// <summary>Rec. 709 luminance of linear sRGB.</summary>
    public static double Luminance(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;

    /// <summary>The meter on a linear RGBA frame (four floats a pixel, alpha unread).</summary>
    public static MeterReading Read(ReadOnlySpan<float> rgba)
    {
        var n = rgba.Length / 4;
        if (n == 0) throw new ArgumentException("The frame has no pixels.", nameof(rgba));
        var px = new (double R, double G, double B)[n];
        double s = 0;
        for (var i = 0; i < n; i++)
        {
            double r = Clean(rgba[4 * i]), g = Clean(rgba[4 * i + 1]), b = Clean(rgba[4 * i + 2]);
            px[i] = (r, g, b);
            s += Math.Log(Delta + Luminance(r, g, b));
        }
        double logAverage = Math.Exp(s / n);
        double key = Math.Log2(Key / (Gain * logAverage));
        var atKey = Peak(px, key);
        if (atKey <= ShoulderDisplay) return new(key, logAverage, atKey, false);
        // lower the exposure until the 99.5th percentile's brightest channel sits on the shoulder: it rises with the
        // exposure, pixel by pixel, so the percentile does too, and bisection finds where it crosses (to 6e-6 stops)
        double lo = key - 24, hi = key;
        for (var k = 0; k < 22; k++)
        {
            var mid = (lo + hi) / 2;
            if (Peak(px, mid) > ShoulderDisplay) hi = mid; else lo = mid;
        }
        return new(lo, logAverage, Peak(px, lo), true);

        static double Clean(float v) => float.IsFinite(v) && v > 0 ? v : 0;   // a NaN or negative channel counts as black
    }

    /// <summary>The nearest-rank 99.5th percentile (rank ⌈0.995 n⌉) of the pixels' brightest display channel through the
    /// filmic curve at <paramref name="stops"/>.</summary>
    static double Peak((double R, double G, double B)[] px, double stops)
    {
        double k = Math.Pow(2, stops) * Gain;
        var d = new double[px.Length];
        for (var i = 0; i < px.Length; i++)
        {
            var (r, g, b) = Filmic(px[i].R * k, px[i].G * k, px[i].B * k);
            d[i] = Math.Max(r, Math.Max(g, b));
        }
        Array.Sort(d);
        return d[Math.Clamp((int)Math.Ceiling(HighlightPercentile * px.Length) - 1, 0, px.Length - 1)];
    }

    /// <summary>The kernel's gain as MSL source.</summary>
    internal static string GainLiteral => Gain.ToString("R", CultureInfo.InvariantCulture) + "f";
}
