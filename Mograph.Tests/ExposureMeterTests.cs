using System.Numerics;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// Task 8a fix round 1 (Ruling DQ): the full-frame meter, its highlight protection, and the filmic tone curve that
/// MetalKerrRenderer.KernelSource splices into the kernel's tail without editing Kerr.metal (Ruling AT).
/// </summary>
public class ExposureMeterTests(ITestOutputHelper log)
{
    /// <summary>A linear RGBA buffer: <paramref name="n"/> pixels of each colour, in order.</summary>
    static float[] Frame(params (int N, float R, float G, float B)[] parts)
    {
        var f = new List<float>();
        foreach (var (n, r, g, b) in parts)
            for (var i = 0; i < n; i++) { f.Add(r); f.Add(g); f.Add(b); f.Add(1); }
        return [.. f];
    }

    /// <summary>The log-average written out here, independently of the meter: exp of the mean of ln(1e-9 + Y), with Y the
    /// Rec. 709 luminance.</summary>
    static double LogAverage(float[] rgba)
    {
        double s = 0; var n = rgba.Length / 4;
        for (var i = 0; i < n; i++)
            s += Math.Log(1e-9 + (.2126 * rgba[4 * i] + .7152 * rgba[4 * i + 1] + .0722 * rgba[4 * i + 2]));
        return Math.Exp(s / n);
    }

    /// <summary>
    /// Ruling DQ: the meter reads the whole frame, sky included. A synthetic HDR frame: 60 sky pixels of linear (8, 8, 2)
    /// (luminance 7.5668) and 40 ground pixels of 0.02 grey. The meter's log-average must equal this test's own
    /// log-average (0.7043), and its exposure must be log₂(0.18 / (0.9 · 0.7043)) = −1.816 stops. A ground-only meter
    /// would give +3.32 stops. Exposed, the sky pixels are linear (2.0446, 2.0446, 0.5111). Through the curve they show
    /// at (0.7607, 0.7610, 0.4729), under the shoulder's 0.9, so the key sets the exposure.
    /// </summary>
    [Fact]
    public void Meter_UsesWholeFrame()
    {
        var f = Frame((60, 8, 8, 2), (40, .02f, .02f, .02f));
        double la = LogAverage(f), stops = Math.Log2(.18 / (.9 * la));
        var m = ExposureMeter.Read(f);
        log.WriteLine($"independent log-average {la:0.000000}, exposure {stops:0.0000}; the meter's {m.LogAverage:0.000000}, {m.Stops:0.0000}, highlight {m.Highlight:0.0000}, limited {m.HighlightLimited}");
        Assert.Equal(la, m.LogAverage, 1e-9);
        Assert.InRange(la, .704, .705);
        Assert.Equal(stops, m.Stops, 1e-9);
        Assert.False(m.HighlightLimited);
        Assert.Equal(.7610, m.Highlight, 1e-3);
    }

    /// <summary>
    /// Ruling DQ: after exposure, the 99.5th-percentile luminance must not pass the filmic curve's shoulder. A frame of
    /// 990 pixels at 0.05 grey and 10 at 50 grey: the nearest-rank 99.5th percentile (rank 995 of 1000) is 50. The key
    /// alone would give log₂(0.18 / (0.9 · 0.05358)) = +1.900 stops and put that pixel at 168, far past the shoulder.
    /// Grey reaches 0.9 in its brightest output channel (blue, by a hair) at 5.47820, worked out by bisection on the
    /// curve's published constants. So the exposure drops to log₂(5.47820 / (0.9 · 50)) = −3.0382 stops, where the
    /// pixel sits on the shoulder.
    /// </summary>
    [Fact]
    public void Meter_HoldsHighlightsToTheShoulder()
    {
        var f = Frame((990, .05f, .05f, .05f), (10, 50, 50, 50));
        var m = ExposureMeter.Read(f);
        log.WriteLine($"shoulder {ExposureMeter.Shoulder:0.00000}; meter: log-average {m.LogAverage:0.00000}, highlight {m.Highlight}, exposure {m.Stops:0.0000}, limited {m.HighlightLimited}");
        Assert.Equal(LogAverage(f), m.LogAverage, 1e-9);
        Assert.Equal(.9, m.Highlight, 1e-6);
        Assert.True(m.HighlightLimited);
        Assert.Equal(-3.0382, m.Stops, 1e-4);
    }

    /// <summary>
    /// Ruling DQ: the filmic curve (Tone.metal's filmicTone, compiled from the kernel's whole source as the renderer
    /// compiles it) against values worked out by hand from AgX's published constants (Wrensch's minimal fit).
    /// <list type="bullet">
    /// <item>Grey 0.18. Inset: (0.180025, 0.179993, 0.179991), the rows summing to 1.00014, 0.99996, 0.99995. log₂ of
    /// those, less −12.47393, over 16.5 EV: (0.606072, 0.606057, 0.606056). The sigmoid gives (0.496755, 0.496724,
    /// 0.496722). Outset: (0.496676, 0.496745, 0.496749). To the power 2.2: (0.214467, 0.214533, 0.214537).</item>
    /// <item>Linear (8, 8, 0), a yellow highlight. Inset: (7.367301, 7.366375, 0.966474). Encoded: (0.930610, 0.930599,
    /// 0.753014). The sigmoid: (0.967312, 0.967306, 0.781947). Outset: (0.985503, 0.985693, 0.754000). To the 2.2:
    /// (0.968383, 0.968795, 0.537301). Blue rises toward white; Kerr's per-channel fit gives (1.003, 1.003, 0), the flat
    /// yellow of Task 8a's stills.</item>
    /// <item>The shoulder: grey <see cref="ExposureMeter.Shoulder"/> = 5.48363 shows at luminance 0.9.</item>
    /// </list>
    /// </summary>
    [Fact]
    public unsafe void FilmicCurve_HandComputed()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var input = new[] { new Vector4(.18f, .18f, .18f, 0), new Vector4(8, 8, 0, 0), new Vector4(5.48363f, 5.48363f, 5.48363f, 0) };
        using var m = MetalCompute.FromSource(MetalKerrRenderer.KernelSource().Replace("// @@CUSTOM_LAYERS@@", SceneCompiler.Generate([])),
            kernelOptions: true, kernelPrefix: "tone_");
        var ib = m.Buffer(input.Length * 16); var ob = m.Buffer(input.Length * 16);
        var ip = MetalCompute.Ptr<Vector4>(ib);
        for (var i = 0; i < input.Length; i++) ip[i] = input[i];
        var b = m.Begin(); b.Run("tone_probe", input.Length, input.Length, ib, ob); b.Commit();
        var o = MetalCompute.Ptr<Vector4>(ob);
        for (var i = 0; i < input.Length; i++) log.WriteLine($"{input[i]} → {o[i]}");
        Assert.Equal(.214467, o[0].X, 2e-5); Assert.Equal(.214533, o[0].Y, 2e-5); Assert.Equal(.214537, o[0].Z, 2e-5);
        Assert.Equal(.968383, o[1].X, 1e-4); Assert.Equal(.968795, o[1].Y, 1e-4); Assert.Equal(.537301, o[1].Z, 1e-4);
        Assert.Equal(.9, ExposureMeter.Luminance(o[2].X, o[2].Y, o[2].Z), 1e-4);
        Assert.Equal(5.48363, ExposureMeter.Shoulder, 1e-5);
    }

    /// <summary>
    /// Review M6 and Ruling AT: Kerr.metal is not edited. The kernel as compiled takes its exposure gain from
    /// <see cref="ExposureMeter.Gain"/>, gets the meter's pass and the filmic branch, and keeps Kerr's own per-channel
    /// curve, word for word, for every frame that does not ask for the filmic one.
    /// </summary>
    [Fact]
    public void KernelSource_SharesTheGainAndKeepsKerrsCurve()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var src = MetalKerrRenderer.KernelSource();
        Assert.Contains($"col *= exp2(u.expo) * {ExposureMeter.GainLiteral};", src);
        Assert.DoesNotContain("col *= exp2(u.expo) * .9f;", src);
        Assert.Contains("if (u.debug < 0.f) { out.write(float4(col, 1.f), gid); return; }", src);
        Assert.Contains("col = (u.grade & 2) != 0 ? filmicTone(col) : col * (2.51f * col + .03f) / (col * (2.43f * col + .59f) + .14f);", src);
        Assert.Contains("if ((u.grade & 1) != 0) {", src);
        Assert.Contains("static float3 filmicTone(float3 c)", src);
    }

    /// <summary>
    /// Ruling DY: a film's auto-exposure follows the meter as an eye or a camera's AE does, with a time constant of about
    /// a second, in stops (log exposure). A step in the scene's brightness — the meter going from 0 to −3 stops between
    /// two frames — reaches 1 − 1/e ≈ 63% of the new exposure one second of film time after the first frame that saw it,
    /// at 30 fps and at 10 fps alike, and half a second in, 1 − e^−½ ≈ 39%. (The meter is held over each frame's interval,
    /// so the first new frame already carries one frame's worth: 1 − e^−(1 + 1/fps), 64.4% at 30 fps, 66.7% at 10.)
    /// </summary>
    [Fact]
    public void Smoothing_StepReachesTwoThirdsInASecond()
    {
        foreach (var fps in new[] { 30.0, 10.0 })
        {
            var s = new ExposureSmoother();
            Assert.Equal(1.0, s.TimeConstant);
            double v = 0;
            for (var i = 0; i < 10; i++) v = s.Next(i / fps, 0);
            Assert.Equal(0, v, 1e-12);
            var step = 10; var at = new Dictionary<int, double>();
            for (var i = step; i <= step + (int)fps; i++) at[i - step] = s.Next(i / fps, -3) / -3;
            double half = at[(int)(fps / 2)], one = at[(int)fps];
            log.WriteLine($"{fps} fps: after the step {at[0]:P1} on its first frame, {half:P1} at 0.5 s, {one:P1} at 1 s");
            Assert.Equal(1 - Math.Exp(-(1 + 1 / fps)), one, 1e-9);
            Assert.InRange(one, .60, .67);
            Assert.InRange(half, .37, .46);
            Assert.True(at[0] < .1, "the first frame after the step jumped");
        }
    }

    /// <summary>
    /// Ruling DY: a still and a film's first frame are metered as before, unsmoothed. The renderer smooths only when a
    /// film hands it a smoother (FrameRenderer.Smoothing; mograph film does, mograph render does not); a smoother's first
    /// frame, and any frame whose film time does not move forward (a new take, a still), take the meter as it reads.
    /// </summary>
    [Fact]
    public void Smoothing_StillAndFirstFrameUnsmoothed()
    {
        var m = new MeterReading(2.5, .04, .7, false);
        Assert.Equal(m, FrameRenderer.Settle(null, m, 7));
        var s = new ExposureSmoother();
        var first = FrameRenderer.Settle(s, m, 7);
        Assert.Equal(2.5, first.Stops, 1e-12);
        var next = FrameRenderer.Settle(s, m with { Stops = -1.5 }, 7 + 1 / 30.0);
        Assert.True(next.Stops > 2, $"the second frame took {next.Stops:0.000} stops: not smoothed");
        Assert.Equal(-1.5, next.Unsmoothed!.Value, 1e-12);
        var again = FrameRenderer.Settle(s, m with { Stops = -1.5 }, 0);
        Assert.Equal(-1.5, again.Stops, 1e-12);
    }
}
