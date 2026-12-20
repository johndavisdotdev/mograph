using System.Globalization;

namespace Mograph.Controls.Preview;

/// <summary>The kernel's tone curve.</summary>
public enum ToneCurve
{
    /// <summary>Narkowicz's per-channel ACES fit (Kerr.metal's own). Its channels clip one at a time.</summary>
    Aces,
    /// <summary>Hill's fit of the ACES RRT + ODT (Tone.metal). Highlights roll off and desaturate toward white.</summary>
    Filmic,
}

/// <summary>An auto-exposed frame's meter reading.</summary>
/// <param name="Stops">The exposure the frame was rendered at (<see cref="IRenderScene.Exposure"/>'s units).</param>
/// <param name="LogAverage">The whole frame's log-average linear luminance, before exposure.</param>
/// <param name="Highlight">Its 99.5th-percentile luminance, before exposure.</param>
/// <param name="HighlightLimited">The highlights set the exposure, not the key.</param>
public readonly record struct MeterReading(double Stops, double LogAverage, double Highlight, bool HighlightLimited);

/// <summary>
/// The full-frame exposure meter (Task 8a fix round 1, Ruling DQ). The meter reads the frame's own linear radiance
/// before exposure: the kernel's tail writes it out in the meter's pass, so every pixel counts — sky, lakes, meshes and
/// the lens's flare included.
/// <list type="number">
/// <item>The key: the log-average luminance L̄ = exp(mean ln(δ + L)) is brought to middle grey's 0.18 (Reinhard et al.
/// 2002, "Photographic tone reproduction for digital images", SIGGRAPH, eqs. 1–2; δ = 1e-9 keeps a black pixel finite).
/// The kernel scales radiance by 2^stops · <see cref="Gain"/> before its tone curve, so stops = log₂(0.18 / (Gain · L̄)).</item>
/// <item>Highlight protection: after that exposure, the 99.5th-percentile luminance must not pass the filmic curve's
/// shoulder (<see cref="Shoulder"/>). Where it would, the exposure is lowered until it sits on the shoulder.</item>
/// </list>
/// </summary>
public static class ExposureMeter
{
    /// <summary>Middle grey.</summary>
    public const double Key = .18;
    /// <summary>The kernel's fixed scale on top of 2^exposure. MetalKerrRenderer.KernelSource writes this value into the
    /// kernel's exposure line as it compiles it, so the meter and the kernel cannot drift apart (review M6).</summary>
    public const float Gain = .9f;
    /// <summary>Reinhard's δ: a pixel's luminance is floored here inside the log.</summary>
    public const double Delta = 1e-9;
    /// <summary>The percentile the highlight protection holds to the shoulder.</summary>
    public const double HighlightPercentile = .995;
    /// <summary>The display level that marks the end of the filmic curve's shoulder: grey there shows at 0.9
    /// display-linear (243 of 255 after the kernel's 1/2.2 gamma). Past it, everything that is left is pressed into the
    /// top dozen codes.</summary>
    public const double ShoulderDisplay = .9;

    /// <summary>The exposed grey level where Hill's RRT + ODT fit (Tone.metal's <c>toneFit</c>) reaches
    /// <see cref="ShoulderDisplay"/>: the positive root of v² + 0.0245786 v − 0.000090537 = 0.9 (0.983729 v² +
    /// 0.4329510 v + 0.238081). That root is 3.69103.</summary>
    public static readonly double Shoulder = ShoulderOf(ShoulderDisplay);

    static double ShoulderOf(double y)
    {
        double a = 1 - y * .983729, b = .0245786 - y * .4329510, c = -.000090537 - y * .238081;
        return (-b + Math.Sqrt(b * b - 4 * a * c)) / (2 * a);
    }

    /// <summary>Rec. 709 luminance of linear sRGB.</summary>
    public static double Luminance(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;

    /// <summary>The meter on a linear RGBA frame (four floats a pixel, alpha unread).</summary>
    public static MeterReading Read(ReadOnlySpan<float> rgba) => throw new NotImplementedException();

    /// <summary>The kernel's gain as MSL source.</summary>
    internal static string GainLiteral => Gain.ToString("R", CultureInfo.InvariantCulture) + "f";
}
