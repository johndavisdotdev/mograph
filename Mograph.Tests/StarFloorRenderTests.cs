using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// RHI-2167 on the GPU: the Gargantua v2 project's star field floor (floor 0.0125, fade 0.1; Rulings S4, S5) puts stars
/// in the open sky of the sunlit surface at +6.5, where the physical sky (3.5e-7) is black; with the floor off a frame
/// is the frame of a project that never had one; and beside the hole's disk only the sky changes. Frames are rendered
/// as `mograph render` makes them (final settings), small. GPU: run under the shared lock.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("macos")]
public class StarFloorRenderTests(ITestOutputHelper log)
{
    const int W = 480, H = 270;

    static string FilmV2([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "films", "gargantua", "gargantua-v2.json"));

    static JsonObject StarsParams(JsonNode root) =>
        root["layers"]!.AsArray().First(l => (string?)l!["kind"] == "stars")!["params"]!.AsObject();

    /// <summary>One frame of the project (edited by <paramref name="edit"/>) from a camera at film time t, as BGRA.</summary>
    static byte[] Frame(string camera, double t, Action<JsonNode>? edit = null, double? expectExposure = null)
    {
        var root = JsonNode.Parse(File.ReadAllText(FilmV2()))!;
        edit?.Invoke(root);
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        Assert.Empty(ProjectFile.Read(root, scene, anim).Problems);
        anim.ActiveCamera = camera;
        using var sim = new SceneSimulation(scene, anim);
        using var renderer = new FrameRenderer();
        scene.Time = t; anim.Apply(t, scene);
        if (expectExposure is { } e) Assert.Equal(e, scene.Exposure, 3);
        var f = renderer.RenderAsync(scene, new FrameSettings(W, H, Final: true, Numerical: scene.RenderNumerical)).GetAwaiter().GetResult();
        Assert.Equal((W, H), (f.Width, f.Height));
        return f.Bgra;
    }

    static int[] MaxChannel(byte[] bgra)
    {
        var m = new int[W * H];
        for (var i = 0; i < m.Length; i++) m[i] = Math.Max(bgra[4 * i], Math.Max(bgra[4 * i + 1], bgra[4 * i + 2]));
        return m;
    }

    /// <summary>Open sky: dark (≤ 8 of 255) in the frame without the floor, with at least 90 % of its 21×21
    /// neighbourhood dark (the sky is a large black field; shadows on the ground are small).</summary>
    static bool[] OpenSky(int[] off)
    {
        var sky = new bool[off.Length];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                if (off[y * W + x] > 8) continue;
                int dark = 0, n = 0;
                for (var dy = -10; dy <= 10; dy++)
                    for (var dx = -10; dx <= 10; dx++)
                    {
                        int yy = Math.Clamp(y + dy, 0, H - 1), xx = Math.Clamp(x + dx, 0, W - 1);
                        n++; if (off[yy * W + xx] <= 8) dark++;
                    }
                sky[y * W + x] = dark >= .9 * n;
            }
        return sky;
    }

    /// <summary>Stars: strict 3×3 local maxima of the frame inside the open sky, at least 10 of 255 (0.04 of white).</summary>
    static List<int> StarPeaks(int[] on, bool[] sky)
    {
        var peaks = new List<int>();
        for (var y = 1; y < H - 1; y++)
            for (var x = 1; x < W - 1; x++)
            {
                var v = on[y * W + x];
                if (!sky[y * W + x] || v < 10) continue;
                var strict = true;
                for (var dy = -1; dy <= 1 && strict; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                        if ((dx != 0 || dy != 0) && on[(y + dy) * W + x + dx] >= v) { strict = false; break; }
                if (strict) peaks.Add(v);
            }
        return peaks;
    }

    [Fact]
    public void SunlitSurface_ShowsStarsInTheOpenSky()
    {
        // the surface low pass at 15 s, exposure +6.5: the physical sky is black there
        var off = MaxChannel(Frame("surface", 15, r => StarsParams(r)["floor"] = 0.0, expectExposure: 6.5));
        var on = MaxChannel(Frame("surface", 15, expectExposure: 6.5));
        var sky = OpenSky(off);
        var skyShare = sky.Count(b => b) / (double)sky.Length;
        Assert.True(skyShare > .2, $"the frame has {skyShare:P0} open sky: not the low pass's framing");
        Assert.Empty(StarPeaks(off, sky));                     // today: no star at all
        var peaks = StarPeaks(on, sky); peaks.Sort();
        Assert.True(peaks.Count >= 30, $"{peaks.Count} stars in the open sky");
        log.WriteLine($"open sky {skyShare:P0}; {peaks.Count} stars; peaks median {peaks[peaks.Count / 2] / 255.0:0.00}, max {peaks[^1] / 255.0:0.00}");
        Assert.InRange(peaks[^1] / 255.0, .25, .75);          // the brightest: clearly seen, not a white point
        Assert.InRange(peaks[peaks.Count / 2] / 255.0, .04, .2);
        // and the sky stays near black between them
        var between = sky.Select((s, i) => (s, i)).Where(p => p.s).Select(p => on[p.i]).Order().ToList();
        Assert.True(between[between.Count / 2] <= 6, $"the open sky's median is {between[between.Count / 2]} of 255");
    }

    [Fact]
    public void FloorOff_RendersAsAProjectWithoutIt()
    {
        // a floor of 0 (with any fade) and no floor key at all give the same bytes; the frame of a build without the
        // floor is byte-identical too (checked once against the base commit 9339583's CLI, plan Task 3)
        var none = Frame("surface", 15, r => { StarsParams(r).Remove("floor"); StarsParams(r).Remove("fade"); });
        var zero = Frame("surface", 15, r => StarsParams(r)["floor"] = 0.0);
        Assert.Equal(none, zero);
    }

    [Fact]
    public void HoleSide_OnlyTheSkyChanges()
    {
        // the hole camera at the arrive beat (exposure about −15), beside its disk: the floor adds stars to the sky and
        // nothing else; bound: the frame's mean change under 0.5 of 255, and under 0.1 % of the lit pixels (> 8 of 255
        // without the floor) move by more than 2 levels (measured at 960×540: 0.08 and 0.016 %)
        var offB = Frame("hole", 62.961, r => StarsParams(r)["floor"] = 0.0);
        var onB = Frame("hole", 62.961);
        var off = MaxChannel(offB); var on = MaxChannel(onB);
        double sum = 0; int lit = 0, moved = 0;
        for (var i = 0; i < off.Length; i++)
        {
            for (var c = 0; c < 3; c++) sum += Math.Abs(onB[4 * i + c] - offB[4 * i + c]);
            if (off[i] <= 8) continue;
            lit++;
            if (Math.Abs(on[i] - off[i]) > 2) moved++;
        }
        var mean = sum / (3.0 * off.Length);
        var sky = OpenSky(off);
        var stars = StarPeaks(on, sky).Count;
        log.WriteLine($"mean change {mean:0.000} of 255; {moved} of {lit} lit pixels moved > 2; {stars} stars in the open sky");
        Assert.True(mean < .5, $"mean change {mean:0.000} of 255");
        Assert.True(moved < .001 * lit, $"{moved} of {lit} lit pixels moved by more than 2 levels");
        Assert.True(stars >= 30, $"{stars} stars beside the disk");
    }
}
