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
    static (byte[] Bgra, int W, int H) Render(string camera, double t, Action<JsonNode>? edit, double? expectExposure, int w, int h)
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
        var f = renderer.RenderAsync(scene, new FrameSettings(w, h, Final: true, Numerical: scene.RenderNumerical)).GetAwaiter().GetResult();
        Assert.Equal((w, h), (f.Width, f.Height));
        return (f.Bgra, f.Width, f.Height);
    }

    static byte[] Frame(string camera, double t, Action<JsonNode>? edit = null, double? expectExposure = null) =>
        Render(camera, t, edit, expectExposure, W, H).Bgra;

    static int[] MaxChannel(byte[] bgra, int w, int h)
    {
        var m = new int[w * h];
        for (var i = 0; i < m.Length; i++) m[i] = Math.Max(bgra[4 * i], Math.Max(bgra[4 * i + 1], bgra[4 * i + 2]));
        return m;
    }

    /// <summary>Open sky: dark (≤ 8 of 255) in the frame without the floor, with at least 90 % of its 21×21
    /// neighbourhood dark (the sky is a large black field; shadows on the ground are small).</summary>
    static bool[] OpenSky(int[] off, int w, int h)
    {
        var sky = new bool[off.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                if (off[y * W + x] > 8) continue;
                int dark = 0, n = 0;
                for (var dy = -10; dy <= 10; dy++)
                    for (var dx = -10; dx <= 10; dx++)
                    {
                        int yy = Math.Clamp(y + dy, 0, h - 1), xx = Math.Clamp(x + dx, 0, w - 1);
                        n++; if (off[yy * W + xx] <= 8) dark++;
                    }
                sky[y * W + x] = dark >= .9 * n;
            }
        return sky;
    }

    /// <summary>Stars: local-maximum plateaus of the frame inside the open sky, at least 10 of 255 (0.04 of white).
    /// A flat sky is one huge plateau and is not a star; a star's 8-bit plateau is at most 64 pixels.</summary>
    static List<int> StarPeaks(int[] on, bool[] sky, int w, int h)
    {
        var max = new bool[w * h];
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var v = on[y * w + x];
                if (!sky[y * w + x] || v < 10) continue;
                var ok = true;
                for (var dy = -1; dy <= 1 && ok; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                        if ((dx != 0 || dy != 0) && on[(y + dy) * w + x + dx] > v) { ok = false; break; }
                max[y * w + x] = ok;
            }
        var peaks = new List<int>(); var seen = new bool[w * h];
        for (var y = 1; y < h - 1; y++)
            for (var x = 1; x < w - 1; x++)
            {
                var start = y * w + x;
                if (!max[start] || seen[start]) continue;
                var v = on[start]; var count = 0; var stack = new Stack<int>(); stack.Push(start); seen[start] = true;
                while (stack.Count > 0)
                {
                    var i = stack.Pop(); count++;
                    var px = i % w; var py = i / w;
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dx = -1; dx <= 1; dx++)
                        {
                            if (Math.Abs(dx) + Math.Abs(dy) != 1) continue;
                            var nx = px + dx; var ny = py + dy;
                            if (nx < 0 || nx >= w || ny < 0 || ny >= h) continue;
                            var j = ny * w + nx;
                            if (seen[j] || !max[j] || on[j] != v) continue;
                            seen[j] = true; stack.Push(j);
                        }
                }
                if (count <= 64) peaks.Add(v);
            }
        return peaks;
    }

    [Fact]
    public void SunlitSurface_ShowsStarsInTheOpenSky()
    {
        // the surface low pass at 15 s, exposure +6.5: the physical sky is black there
        var off = MaxChannel(Frame("surface", 15, r => StarsParams(r)["floor"] = 0.0, expectExposure: 6.5), W, H);
        var on = MaxChannel(Frame("surface", 15, expectExposure: 6.5), W, H);
        var sky = OpenSky(off, W, H);
        var skyShare = sky.Count(b => b) / (double)sky.Length;
        Assert.True(skyShare > .2, $"the frame has {skyShare:P0} open sky: not the low pass's framing");
        Assert.Empty(StarPeaks(off, sky, W, H));                     // the physical sky: no star at all
        var peaks = StarPeaks(on, sky, W, H); peaks.Sort();
        Assert.True(peaks.Count >= 30, $"{peaks.Count} stars in the open sky");
        log.WriteLine($"open sky {skyShare:P0}; {peaks.Count} stars; peaks median {peaks[peaks.Count / 2] / 255.0:0.00}, max {peaks[^1] / 255.0:0.00}");
        Assert.InRange(peaks[^1] / 255.0, .55, 1.0);          // much brighter: the brightest stars read at once
        Assert.InRange(peaks[peaks.Count / 2] / 255.0, .05, .5);
        // and the sky stays near black between them
        var between = sky.Select((s, i) => (s, i)).Where(p => p.s).Select(p => on[p.i]).Order().ToList();
        Assert.True(between[between.Count / 2] <= 14, $"the open sky's median is {between[between.Count / 2]} of 255: not a luminous sky");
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
        // nothing else; bound: the frame's mean change under 3 of 255, and under 0.5 % of the lit pixels (> 8 of 255
        // without the floor) move by more than 2 levels (measured at 1080p: 1.03 and 0.17 %)
        var offB = Frame("hole", 62.961, r => StarsParams(r)["floor"] = 0.0);
        var onB = Frame("hole", 62.961);
        var off = MaxChannel(offB, W, H); var on = MaxChannel(onB, W, H);
        double sum = 0; int lit = 0, moved = 0;
        for (var i = 0; i < off.Length; i++)
        {
            for (var c = 0; c < 3; c++) sum += Math.Abs(onB[4 * i + c] - offB[4 * i + c]);
            if (off[i] <= 8) continue;
            lit++;
            if (Math.Abs(on[i] - off[i]) > 2) moved++;
        }
        var mean = sum / (3.0 * off.Length);
        var sky = OpenSky(off, W, H);
        var starList = StarPeaks(on, sky, W, H); starList.Sort();
        var stars = starList.Count;
        log.WriteLine($"mean change {mean:0.000} of 255; {moved} of {lit} lit pixels moved > 2; {stars} stars in the open sky; brightest {starList[^1] / 255.0:0.00}");
        Assert.True(mean < 3, $"mean change {mean:0.000} of 255");
        Assert.True(moved < .005 * lit, $"{moved} of {lit} lit pixels moved by more than 2 levels");
        Assert.True(stars >= 30, $"{stars} stars beside the disk");
        Assert.True(starList[^1] / 255.0 >= .4, $"the brightest star beside the disk is {starList[^1] / 255.0:0.00}");
    }

    [Fact]
    public void StarsOnly_AreByteStable_AcrossTheFilmsExposures()
    {
        // a scene with nothing but the floored field: with fade 0, exp2(expo) cancels exactly, so the surface's +6.5
        // and the hole's −15.0822 must produce the same bytes (the tiny exposure variation John asked for: none)
        var scene = new HeadlessScene();
        var stars = new StarFieldLayer { Id = "stars", Name = "Stars" };
        scene.Layers.Add(stars);
        foreach (var p in stars.Params())
        {
            if (p.Id == "brightness") p.Set(3.5e-7);
            if (p.Id == "floor") p.Set(.06);
            if (p.Id == "fade") p.Set(0);
        }
        using var renderer = new FrameRenderer();
        byte[] Frame(double exposure)
        {
            scene.Exposure = exposure;
            return renderer.RenderAsync(scene, new FrameSettings(320, 180, Final: true, Numerical: false)).GetAwaiter().GetResult().Bgra;
        }
        var surface = Frame(6.5); var hole = Frame(-15.0822);
        int max = 0; long sum = 0;
        for (var i = 0; i < surface.Length; i++) { var d = Math.Abs(surface[i] - hole[i]); max = Math.Max(max, d); sum += d; }
        log.WriteLine($"surface vs hole: max channel difference {max} of 255, mean {sum / (double)surface.Length:0.0000}");
        Assert.True(max <= 1, $"max difference {max} of 255");
        Assert.True(sum / (double)surface.Length < .02);
    }

    [Fact]
    public void NarrowField_ShowsStars()
    {
        // the old orbit opening: 0.375 degrees at 8 s (Ruling S8). At 960x540 the field is large on screen; without the
        // fine octaves it has no star at all. 1080p is checked in the delivered set.
        const int w = 960, h = 540;
        var offB = Render("orbit", 8, r => StarsParams(r)["floor"] = 0.0, 6.5, w, h).Bgra;
        var onB = Render("orbit", 8, null, 6.5, w, h).Bgra;
        var off = MaxChannel(offB, w, h); var on = MaxChannel(onB, w, h);
        var sky = OpenSky(off, w, h);
        var peaks = StarPeaks(on, sky, w, h); peaks.Sort();
        log.WriteLine($"narrow field: {peaks.Count} star maxima, brightest {(peaks.Count > 0 ? peaks[^1] / 255.0 : 0):0.00}");
        Assert.True(peaks.Count >= 5, $"{peaks.Count} stars in the 0.375-degree field");
        Assert.True(peaks[^1] / 255.0 >= .05, "the narrow field has a visible star");
    }
}
