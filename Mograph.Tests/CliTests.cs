using System.Diagnostics;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>The <c>mograph</c> console app, run as a process the way a user or a script runs it.</summary>
public class CliTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mograph-cli-").FullName;

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    /// <summary>The CLI built beside the tests (Mograph.Tests references Mograph.Cli).</summary>
    static string Cli => Path.Combine(AppContext.BaseDirectory, "mograph.dll");

    static (int Code, string Out, string Err) Run(IDictionary<string, string>? env, params string[] args)
    {
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        psi.ArgumentList.Add(Cli);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { p.Kill(true); throw new TimeoutException("mograph " + string.Join(' ', args)); }
        return (p.ExitCode, stdout.Result, stderr.Result);
    }

    static (int Code, string Out, string Err) Run(params string[] args) => Run(null, args);

    string Copy(string golden)
    {
        var path = Path.Combine(_dir, golden + ".json");
        File.Copy(Golden.Project(golden), path, true);
        return path;
    }

    [Fact]
    public void Save_RefusesAProjectWhoseCameraAttachDangles_AndLeavesTheFileAlone()
    {
        var p = Copy("hole-disk");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        root["cameras"] = new JsonObject { ["orbit"] = new JsonObject
        {
            ["pos"] = new JsonArray(1, 2, 3), ["yaw"] = 0, ["pitch"] = 0, ["roll"] = 0, ["fov"] = 40, ["attach"] = "ghost",
        } };
        File.WriteAllText(p, root.ToJsonString());
        var before = File.ReadAllText(p);

        var (code, _, err) = Run("project", "camera", p, "--fov", "30");

        Assert.NotEqual(0, code);
        Assert.Contains("ghost", err);
        Assert.Equal(before, File.ReadAllText(p));
    }

    /// <summary>Largest per-channel difference between two PNGs of the same size (both decoded the same way).</summary>
    static int MaxDiff(string a, string b)
    {
        var (x, y) = (TextureDecoder.FromFile(a, int.MaxValue), TextureDecoder.FromFile(b, int.MaxValue));
        Assert.Equal((x.Width, x.Height), (y.Width, y.Height));
        var max = 0;
        for (var i = 0; i < x.Rgba.Length; i++) max = Math.Max(max, Math.Abs(x.Rgba[i] - y.Rgba[i]));
        return max;
    }

    [Theory]
    [InlineData("hole-disk")]
    [InlineData("wormhole")]
    [InlineData("falling")]
    public void Render_MatchesTheAppsGoldenFrame(string name)
    {
        var png = Path.Combine(_dir, name + ".png");

        var (code, stdout, stderr) = Run("render", Golden.Project(name), "--out", png, "--at", Golden.At(name).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--size", "640x360", "--no-grid");

        Assert.True(code == 0, stderr);
        Assert.Contains("640×360", stdout);
        Assert.True(MaxDiff(png, Golden.Frame(name)) <= 2, $"{name} differs from its golden frame by more than 2/255");
    }

    [Fact]
    public void ProjectSet_ThenShow_ShowsTheNewValue()
    {
        var p = Copy("hole-disk");

        var set = Run("project", "set", p, "Black hole", "mass", "2.5");
        var (code, stdout, stderr) = Run("project", "show", p, "--json");

        Assert.True(set.Code == 0, set.Err);
        Assert.True(code == 0, stderr);
        var hole = JsonNode.Parse(stdout)!["layers"]!.AsArray().First(l => (string?)l!["id"] == "hole0001")!;
        Assert.Equal(2.5, (double)hole["params"]!["mass"]!);
    }

    [Fact]
    public void ProjectShow_ListsTheLayersForPeople()
    {
        var (code, stdout, stderr) = Run("project", "show", Golden.Project("falling"));

        Assert.True(code == 0, stderr);
        Assert.Contains("Left ball", stdout);
        Assert.Contains("ball0002", stdout);
        Assert.Contains("free", stdout);
    }

    [Fact]
    public void ProjectKeyAndCamera_AreWrittenBack()
    {
        var p = Copy("hole-disk");

        Assert.Equal(0, Run("project", "key", p, "disk0001", "temperature", "--at", "1.5", "--value", "9000").Code);
        Assert.Equal(0, Run("project", "camera", p, "--pos", "30,-20,4", "--fov", "40").Code);
        Assert.Equal(0, Run("project", "hide", p, "Stars").Code);

        var root = JsonNode.Parse(File.ReadAllText(p))!;
        var curve = root["animation"]!["curves"]!.AsArray().First(c => (string?)c!["id"] == "layer.disk0001.temperature")!;
        Assert.Equal(1.5, (double)curve["keys"]![0]!["t"]!); Assert.Equal(9000, (double)curve["keys"]![0]!["v"]!);
        Assert.Equal(40, (double)root["camera"]!["fov"]!);
        Assert.Equal(-20, (double)root["camera"]!["pos"]![1]!);
        Assert.False((bool)root["layers"]!.AsArray().First(l => (string?)l!["id"] == "star0001")!["visible"]!);
    }

    [Fact]
    public void AddLayerWormhole_ThenRender_Succeeds()
    {
        var p = Copy("hole-disk");
        var png = Path.Combine(_dir, "gate.png");

        var add = Run("project", "add-layer", p, "wormhole", "--name", "Gate", "--param", "b.tx=14");
        var (code, stdout, stderr) = Run("render", p, "--out", png, "--size", "160x90", "--at", "1");

        Assert.True(add.Code == 0, add.Err);
        Assert.True(code == 0, stderr);
        Assert.Contains("2800 steps", stdout);   // the wormhole is in the frame: its steps are doubled
        var img = TextureDecoder.FromFile(png, int.MaxValue);
        Assert.Equal((160, 90), (img.Width, img.Height));
        var shown = JsonNode.Parse(Run("project", "show", p, "--json").Out)!["layers"]!.AsArray();
        var gate = shown.First(l => (string?)l!["name"] == "Gate")!;
        Assert.Equal("wormhole", (string?)gate["kind"]);
        Assert.Equal(14, (double)gate["params"]!["b.tx"]!);
    }

    [Fact]
    public void RemoveLayer_TakesItAndItsCurvesOut()
    {
        var p = Copy("falling");

        var (code, _, stderr) = Run("project", "remove-layer", p, "Right ball");

        Assert.True(code == 0, stderr);
        var layers = JsonNode.Parse(File.ReadAllText(p))!["layers"]!.AsArray();
        Assert.Equal(["ball0001"], layers.Select(l => (string?)l!["id"]));
    }

    [Fact]
    public void Render_Supersampled_IsTheAskedSize()
    {
        var png = Path.Combine(_dir, "ss.png");

        var (code, _, stderr) = Run("render", Golden.Project("hole-disk"), "--out", png, "--size", "64x36", "--supersample", "2", "--at", "2");

        Assert.True(code == 0, stderr);
        var img = TextureDecoder.FromFile(png, int.MaxValue);
        Assert.Equal((64, 36), (img.Width, img.Height));
    }

    [Fact]
    public void Film_OfAFifthOfASecond_HasTwoOrThreeFrames()
    {
        string ffmpeg;
        try { ffmpeg = Mograph.Controls.Preview.FilmEncoder.FindFfmpeg(); }
        catch (FileNotFoundException) { return; }   // no ffmpeg here: nothing to test
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe");
        if (!File.Exists(ffprobe)) return;
        var mp4 = Path.Combine(_dir, "clip.mp4");

        var (code, _, stderr) = Run("film", Golden.Project("hole-disk"), "--out", mp4, "--from", "0", "--to", "0.2", "--fps", "10", "--size", "160x90");

        Assert.True(code == 0, stderr);
        var probe = Process.Start(new ProcessStartInfo(ffprobe, ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames,width,height", "-of", "csv=p=0", mp4])
            { RedirectStandardOutput = true, UseShellExecute = false })!;
        var said = probe.StandardOutput.ReadToEnd().Trim(); probe.WaitForExit();
        var parts = said.Split(',');
        Assert.Equal(["160", "90"], parts[..2]);
        Assert.InRange(int.Parse(parts[2]), 2, 3);
    }

    /// <summary>Review focus 1: a PNG environment map is the sky of a headless render, not the gradient. The camera is
    /// still and the grade off, so the sky's red arrives as it is in the file (a moving camera shifts its colour).</summary>
    [Fact]
    public void EnvironmentMapPng_IsTheSkyOfAHeadlessRender()
    {
        var p = Path.Combine(_dir, "still.json");
        File.WriteAllText(p, """
            { "format": "mograph-project/2", "camera": { "pos": [0, -10, 0], "yaw": 90, "pitch": 0, "roll": 0, "fov": 50 },
              "scene": { "exposure": 0, "grade": false, "grid": false, "lightSpeed": 10 }, "layers": [] }
            """);
        var map = Path.Combine(_dir, "red-sky.png");
        File.WriteAllBytes(map, Mograph.Controls.Imaging.PngWriter.Encode([0, 0, 220, 255, 0, 0, 220, 255], 2, 1));   // BGRA: red 220
        var plain = Path.Combine(_dir, "plain.png"); var red = Path.Combine(_dir, "red.png");

        var before = Run("render", p, "--out", plain, "--size", "64x36");
        var add = Run("project", "add-layer", p, "light", "--type", "environment", "--path", map, "--name", "Red sky");
        var after = Run("render", p, "--out", red, "--size", "64x36");

        Assert.True(before.Code == 0, before.Err); Assert.True(add.Code == 0, add.Err); Assert.True(after.Code == 0, after.Err);
        static double[] Mean(string f)
        {
            var img = TextureDecoder.FromFile(f, int.MaxValue); var m = new double[3];
            for (var i = 0; i < img.Rgba.Length; i += 4) for (var c = 0; c < 3; c++) m[c] += img.Rgba[i + c];
            return [.. m.Select(v => v / (img.Rgba.Length / 4))];
        }
        var sky = Mean(red); var gradient = Mean(plain);
        Assert.True(Math.Abs(sky[0] - 220) < 8 && sky[1] < 8 && sky[2] < 8, $"the sky is ({sky[0]:0}, {sky[1]:0}, {sky[2]:0}), not the map's (220, 0, 0)");
        Assert.True(gradient[2] > 10, "without the map the sky is the gradient");
    }

    // ── Review focus 4: each failure exits nonzero with a sentence saying what is wrong ──────────────────────────────

    [Fact]
    public void MissingProjectFile_FailsNamingIt()
    {
        var missing = Path.Combine(_dir, "nowhere.json");

        var (code, _, stderr) = Run("render", missing, "--out", Path.Combine(_dir, "x.png"));

        Assert.Equal(1, code);
        Assert.Contains(missing, stderr);
        Assert.Contains("not found", stderr);
    }

    [Fact]
    public void MissingMeshFile_FailsTheRenderNamingTheLayer()
    {
        var p = Copy("hole-disk");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        root["layers"]![0]!["path"] = Path.Combine(_dir, "gone.glb");
        File.WriteAllText(p, root.ToJsonString());

        var (code, _, stderr) = Run("render", p, "--out", Path.Combine(_dir, "x.png"), "--size", "64x36");

        Assert.Equal(1, code);
        Assert.Contains("Black hole", stderr);
        Assert.Contains("gone.glb", stderr);
        Assert.False(File.Exists(Path.Combine(_dir, "x.png")));
    }

    [Fact]
    public void UnknownLayer_FailsNamingIt()
    {
        var p = Copy("hole-disk");

        var (code, _, stderr) = Run("project", "set", p, "Nebula", "mass", "2");

        Assert.Equal(1, code);
        Assert.Contains("Nebula", stderr);
        Assert.Contains("Black hole", stderr);   // and says which layers there are
    }

    [Fact]
    public void UnknownParameter_FailsListingTheLayersParameters()
    {
        var p = Copy("hole-disk");
        var before = File.ReadAllText(p);

        var (code, _, stderr) = Run("project", "set", p, "Black hole", "mas", "2");

        Assert.NotEqual(0, code);
        Assert.Contains("mas", stderr);
        Assert.Contains("mass", stderr);
        Assert.Equal(before, File.ReadAllText(p));   // nothing written
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("-3")]
    [InlineData("9999")]
    public void BadTime_IsAUsageError(string at)
    {
        var (code, _, stderr) = Run("render", Golden.Project("hole-disk"), "--out", Path.Combine(_dir, "x.png"), "--at", at);

        Assert.Equal(2, code);
        Assert.Contains(at, stderr);
    }

    /// <summary>Ruling O2: a film starts at 0, or where its earliest take starts (the orbit's time-lapse pre-roll).</summary>
    [Fact]
    public void ATimeBeforeTheFilmsStart_IsAUsageError_ButThePreRollIsNot()
    {
        var v2 = Path.Combine(FindRepo(), "films", "gargantua", "gargantua-v2.json");
        var (code, _, stderr) = Run("render", v2, "--camera", "orbit", "--out", Path.Combine(_dir, "x.png"), "--at", "-1000");
        Assert.Equal(2, code);
        Assert.Contains("-909.739", stderr);
    }

    static string FindRepo([System.Runtime.CompilerServices.CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, ".."));

    [Fact]
    public void MissingFfmpeg_FailsTheFilmSayingSo()
    {
        var (code, _, stderr) = Run("film", Golden.Project("hole-disk"), "--out", Path.Combine(_dir, "x.mp4"), "--to", "0.1", "--ffmpeg", Path.Combine(_dir, "no-ffmpeg"));

        Assert.Equal(1, code);
        Assert.Contains("ffmpeg", stderr);
        Assert.Contains("not found", stderr);
    }

    [Fact]
    public void MissingSolverLibrary_FailsTheSolvedRender()
    {
        var env = new Dictionary<string, string> { ["MOGRAPH_JULIA_LIB"] = Path.Combine(_dir, "libmographsolver.dylib") };

        var (code, _, stderr) = Run(env, "render", Golden.Project("falling"), "--out", Path.Combine(_dir, "x.png"), "--size", "64x36",
            "--solve", "draft", "--solver", "julia", "--numerical");

        Assert.Equal(1, code);
        Assert.Contains("library", stderr);
        Assert.Contains("build.jl", stderr);
    }

    /// <summary>`solve` with no solver library fails saying how to build it, and writes no solve file.</summary>
    [Fact]
    public void MissingSolverLibrary_FailsTheSolveSayingHowToBuildIt()
    {
        var env = new Dictionary<string, string> { ["MOGRAPH_JULIA_LIB"] = Path.Combine(_dir, "libmographsolver.dylib") };
        var save = Path.Combine(_dir, "falling.solve");

        var (code, _, stderr) = Run(env, "solve", Golden.Project("falling"), "--quality", "draft", "--save", save);

        Assert.Equal(1, code);
        Assert.StartsWith("mograph: the spacetime was not solved: ", stderr);
        Assert.Contains("build.jl", stderr);
        Assert.False(File.Exists(save));
    }

    [Fact]
    public void UnknownLayerKind_FailsTheRenderAndRefusesToWriteTheProjectBack()
    {
        var p = Copy("hole-disk");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        root["layers"]!.AsArray().Add(new JsonObject { ["id"] = "fog00001", ["name"] = "Fog", ["visible"] = true, ["kind"] = "nebula" });
        File.WriteAllText(p, root.ToJsonString());
        var before = File.ReadAllText(p);

        var render = Run("render", p, "--out", Path.Combine(_dir, "x.png"), "--size", "64x36");
        var set = Run("project", "set", p, "Black hole", "mass", "2");

        Assert.Equal(1, render.Code); Assert.Contains("nebula", render.Err);
        Assert.Equal(1, set.Code); Assert.Contains("Fog", set.Err);
        Assert.Equal(before, File.ReadAllText(p));
    }

    [Fact]
    public void UnknownCommandAndOption_AreUsageErrors()
    {
        var verb = Run("paint", Golden.Project("hole-disk"));
        var option = Run("render", Golden.Project("hole-disk"), "--out", Path.Combine(_dir, "x.png"), "--sharpness", "11");

        Assert.Equal(2, verb.Code); Assert.Contains("paint", verb.Err);
        Assert.Equal(2, option.Code); Assert.Contains("--sharpness", option.Err);
    }

    // ── Cameras and takes ────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The golden "wormhole" with cameras near, far and twin (twin keyed as near is).</summary>
    string CameraProject()
    {
        var p = Copy("wormhole");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        static JsonObject Cam(double x, double y, double z) => new()
        {
            ["pos"] = new JsonArray(x, y, z), ["yaw"] = 18.4349, ["pitch"] = -8.9849, ["roll"] = 0, ["fov"] = 50,
        };
        root["cameras"] = new JsonObject { ["near"] = Cam(-6.6, -2.2, 1.1), ["far"] = Cam(-10, -3.3, 1.6), ["twin"] = Cam(-6.6, -2.2, 1.1) };
        var curves = root["animation"]!["curves"]!.AsArray();
        foreach (var (id, x0) in new[] { ("near", -6.6), ("far", -10.0), ("twin", -6.6) })
            curves.Add(new JsonObject
            {
                ["id"] = $"cam.{id}.x",
                ["keys"] = new JsonArray(new JsonObject { ["t"] = 0, ["v"] = x0, ["interp"] = "linear" }, new JsonObject { ["t"] = 1, ["v"] = x0 + 0.5, ["interp"] = "linear" }),
            });
        File.WriteAllText(p, root.ToJsonString());
        return p;
    }

    static string[] Probe(string ffprobe, string file, params string[] args)
    {
        var psi = new ProcessStartInfo(ffprobe) { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add("-v"); psi.ArgumentList.Add("error");
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add(file);
        using var proc = Process.Start(psi)!;
        var said = proc.StandardOutput.ReadToEnd(); proc.WaitForExit();
        return said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    [Fact]
    public void Film_UnknownCamera_ListsTheCameras()
    {
        var (code, _, stderr) = Run("film", CameraProject(), "--camera", "nope", "--out", Path.Combine(_dir, "x.mp4"), "--to", "0.1", "--size", "64x48");

        Assert.Equal(1, code);
        Assert.Contains("the project has no camera “nope”; its cameras are: near, far, twin", stderr);
        Assert.False(File.Exists(Path.Combine(_dir, "x.mp4")));
    }

    [Fact]
    public void Render_ByCamera_IsThatCamerasView()
    {
        var p = CameraProject();
        string R(string name, params string[] more)
        {
            var png = Path.Combine(_dir, name + ".png");
            var (code, _, err) = Run(["render", p, "--out", png, "--at", "0.5", "--size", "64x48", "--no-grid", .. more]);
            Assert.True(code == 0, err);
            return png;
        }

        var near = R("near", "--camera", "near"); var far = R("far", "--camera", "far"); var none = R("none");

        Assert.True(MaxDiff(far, near) > 0.05, "the far camera sees what the near one sees");
        Assert.Equal(0, MaxDiff(none, near));   // the default is the first camera
    }

    [Fact]
    public void Takes_RenderEveryCamera_ShareResumeAndEncode()
    {
        string ffmpeg;
        try { ffmpeg = Mograph.Controls.Preview.FilmEncoder.FindFfmpeg(); }
        catch (FileNotFoundException) { return; }
        var ffprobe = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe");
        if (!File.Exists(ffprobe)) return;
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] args = ["takes", p, "--out", d, "--from", "0.1", "--to", "0.3", "--fps", "10", "--size", "64x48"];

        var first = Run(args);

        Assert.True(first.Code == 0, first.Err);
        Assert.Contains("twin: 0 rendered, 2 reused", first.Out);
        Assert.Contains("near: 2 rendered, 0 reused", first.Out);
        foreach (var id in new[] { "near", "far", "twin" })
        {
            foreach (var n in new[] { 1, 2 }) Assert.True(File.Exists(Path.Combine(d, id, "frames", $"{n:D6}.png")), $"{id} frame {n}");
            Assert.False(File.Exists(Path.Combine(d, id, "frames", "000000.png")) || File.Exists(Path.Combine(d, id, "frames", "000003.png")));
            foreach (var ext in new[] { "mov", "mp4" })
            {
                var film = Path.Combine(d, $"{id}.{ext}");
                Assert.True(File.Exists(film), film);
                Assert.Equal("2", Probe(ffprobe, film, "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0")[0]);
                Assert.Equal(2, Probe(ffprobe, film, "-show_entries", "stream_tags=timecode:format_tags=timecode", "-of", "default=nw=1").Count(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"timecode=00:00:00:0?1$")));   // ffmpeg writes a frame count as wide as the rate needs: at 10 fps ":1"
            }
        }
        Assert.True(MaxDiff(Path.Combine(d, "twin", "frames", "000002.png"), Path.Combine(d, "near", "frames", "000002.png")) == 0);
        Assert.True(MaxDiff(Path.Combine(d, "far", "frames", "000002.png"), Path.Combine(d, "near", "frames", "000002.png")) > 0.05);
        var times = Directory.GetFiles(d, "*.png", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc);

        var second = Run(args);

        Assert.True(second.Code == 0, second.Err);
        foreach (var id in new[] { "near", "far", "twin" }) Assert.Contains($"{id}: 0 rendered, 0 reused, 2 on disk", second.Out);
        foreach (var (f, t) in times) Assert.Equal(t, File.GetLastWriteTimeUtc(f));
    }

    [Fact]
    public void Takes_ATruncatedFrame_IsRenderedAgain()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] args = ["takes", p, "--out", d, "--from", "0.1", "--to", "0.3", "--fps", "10", "--size", "64x48", "--no-encode"];
        Assert.Equal(0, Run(args).Code);
        var frame = Path.Combine(d, "near", "frames", "000002.png");
        var whole = File.ReadAllBytes(frame);
        File.WriteAllBytes(frame, whole[..100]);

        var (code, stdout, stderr) = Run(args);

        Assert.True(code == 0, stderr);
        Assert.Contains("near: 1 rendered, 0 reused, 1 on disk", stdout);
        Assert.Equal(whole, File.ReadAllBytes(frame));
        Assert.False(File.Exists(Path.Combine(d, "near.mov")));   // --no-encode
    }

    // ── Final review I-1: a re-run never keeps a frame made from another project, build or scene options ──────────

    [Fact]
    public void Takes_AfterTheProjectChanges_RendersTheStaleFramesAgain_AndStillShares()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] args = ["takes", p, "--out", d, "--cameras", "near,twin", "--from", "0.1", "--to", "0.3", "--fps", "10", "--size", "64x48", "--no-encode"];
        Assert.Equal(0, Run(args).Code);
        var before = File.ReadAllBytes(Path.Combine(d, "near", "frames", "000002.png"));
        // move near and twin together: their frames change, and they still show the same thing
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        foreach (var curve in root["animation"]!["curves"]!.AsArray())
            if ((string?)curve!["id"] is "cam.near.x" or "cam.twin.x")
                foreach (var key in curve["keys"]!.AsArray()) key!["v"] = (double)key["v"]! + 0.4;
        File.WriteAllText(p, root.ToJsonString());

        var (code, stdout, stderr) = Run(args);

        Assert.True(code == 0, stderr);
        Assert.Contains("near: 2 stale, re-rendered", stderr);
        Assert.Contains("twin: 2 stale, re-rendered", stderr);
        Assert.Contains("near: 2 rendered, 0 reused, 0 on disk", stdout);
        Assert.Contains("twin: 0 rendered, 2 reused, 0 on disk", stdout);
        Assert.NotEqual(before, File.ReadAllBytes(Path.Combine(d, "near", "frames", "000002.png")));
        Assert.True(MaxDiff(Path.Combine(d, "twin", "frames", "000002.png"), Path.Combine(d, "near", "frames", "000002.png")) == 0);

        // the same project again: every frame is fresh
        var again = Run(args);
        Assert.True(again.Code == 0, again.Err);
        Assert.DoesNotContain("stale", again.Err);
        Assert.Contains("near: 0 rendered, 0 reused, 2 on disk", again.Out);

        // another scene option: stale again
        var grid = Run([.. args, "--no-grid"]);
        Assert.True(grid.Code == 0, grid.Err);
        Assert.Contains("near: 2 stale, re-rendered", grid.Err);
    }

    [Fact]
    public void Takes_AChunkedRun_KeepsTheOtherChunksFresh()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] common = ["takes", p, "--out", d, "--cameras", "near", "--fps", "10", "--size", "64x48", "--no-encode"];
        Assert.Equal(0, Run([.. common, "--from", "0.1", "--to", "0.3"]).Code);

        var (code, stdout, stderr) = Run([.. common, "--from", "0.3", "--to", "0.5"]);
        var whole = Run([.. common, "--from", "0.1", "--to", "0.5"]);

        Assert.True(code == 0, stderr);
        Assert.Contains("near: 2 rendered, 0 reused, 0 on disk", stdout);
        Assert.True(whole.Code == 0, whole.Err);
        Assert.DoesNotContain("stale", whole.Err);
        Assert.Contains("near: 0 rendered, 0 reused, 4 on disk", whole.Out);
    }

    [Fact]
    public void Takes_AnOldFolderWithNoFingerprint_IsStaleForARender_ButEncodesWithEncodeOnly()
    {
        string ffmpeg;
        try { ffmpeg = Mograph.Controls.Preview.FilmEncoder.FindFfmpeg(); }
        catch (FileNotFoundException) { return; }
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] args = ["takes", p, "--out", d, "--cameras", "near", "--from", "0.1", "--to", "0.3", "--fps", "10", "--size", "64x48"];
        Assert.Equal(0, Run([.. args, "--no-encode"]).Code);
        // a folder from before fingerprints: takes.json as it was, no record of what each camera's frames were made from
        foreach (var f in Directory.GetFiles(d, "*.json", SearchOption.AllDirectories)) if (Path.GetFileName(f) != "takes.json") File.Delete(f);
        var times = Directory.GetFiles(d, "*.png", SearchOption.AllDirectories).ToDictionary(f => f, File.GetLastWriteTimeUtc);

        var encodeOnly = Run([.. args, "--encode-only"]);

        Assert.True(encodeOnly.Code == 0, encodeOnly.Err);
        Assert.Contains("near: 0 rendered, 0 reused, 2 on disk; near.mov, near.mp4", encodeOnly.Out);
        Assert.Contains("near: 2 frames on disk are not known to be from this project, build and options; encoded as they are", encodeOnly.Err);
        Assert.True(File.Exists(Path.Combine(d, "near.mp4")));
        foreach (var (f, t) in times) Assert.Equal(t, File.GetLastWriteTimeUtc(f));

        var render = Run([.. args, "--no-encode"]);

        Assert.True(render.Code == 0, render.Err);
        Assert.Contains("near: 2 stale, re-rendered", render.Err);
        Assert.Contains("near: 2 rendered, 0 reused, 0 on disk", render.Out);
    }

    [Fact]
    public void Takes_EncodeOnly_WithAFrameMissing_EncodesNothing()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        string[] args = ["takes", p, "--out", d, "--cameras", "near", "--from", "0.1", "--to", "0.3", "--fps", "10", "--size", "64x48"];
        Assert.Equal(0, Run("takes", p, "--out", d, "--cameras", "near", "--from", "0.1", "--to", "0.2", "--fps", "10", "--size", "64x48", "--no-encode").Code);

        var (code, _, stderr) = Run([.. args, "--encode-only"]);
        var both = Run([.. args, "--encode-only", "--no-encode"]);

        Assert.Equal(1, code);
        Assert.Contains("the take near is missing frame 2", stderr);
        Assert.False(File.Exists(Path.Combine(d, "near.mov")));
        Assert.Equal(2, both.Code);
    }

    [Fact]
    public void Takes_IntoAFolderOfAnotherSize_Refuses()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");
        Assert.Equal(0, Run("takes", p, "--out", d, "--cameras", "near", "--from", "0.1", "--to", "0.2", "--fps", "10", "--size", "64x48", "--no-encode").Code);

        var (code, _, stderr) = Run("takes", p, "--out", d, "--cameras", "near", "--from", "0.1", "--to", "0.2", "--fps", "10", "--size", "32x24", "--no-encode");

        Assert.Equal(1, code);
        Assert.Contains($"{d} holds takes at 64×48, 10 fps, supersample 1; this run asks for 32×24, 10 fps, supersample 1: use another --out", stderr);
    }

    [Fact]
    public void Takes_UnknownOrRepeatedCamera_IsRefusedFirst()
    {
        var p = CameraProject(); var d = Path.Combine(_dir, "takes");

        var unknown = Run("takes", p, "--out", d, "--cameras", "near,nope", "--from", "0.1", "--to", "0.2", "--fps", "10", "--size", "64x48", "--no-encode");
        var repeated = Run("takes", p, "--out", d, "--cameras", "near,near", "--from", "0.1", "--to", "0.2", "--fps", "10", "--size", "64x48", "--no-encode");

        Assert.Equal(1, unknown.Code);
        Assert.Contains("the project has no camera “nope”; its cameras are: near, far, twin", unknown.Err);
        Assert.False(Directory.Exists(Path.Combine(d, "near")));
        Assert.Equal(2, repeated.Code);
        Assert.Contains("near", repeated.Err);
        Assert.False(Directory.Exists(Path.Combine(d, "near")));
    }

    [Fact]
    public void Render_ByAnUnkeyedCamera_ShowsItsOwnPose()
    {
        var p = Copy("wormhole");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        static JsonObject Cam(double x) => new() { ["pos"] = new JsonArray(x, -2.2, 1.1), ["yaw"] = 18.4349, ["pitch"] = -8.9849, ["roll"] = 0, ["fov"] = 50 };
        root["cameras"] = new JsonObject { ["a"] = Cam(-6.6), ["b"] = Cam(-11) };
        File.WriteAllText(p, root.ToJsonString());
        string R(string id)
        {
            var png = Path.Combine(_dir, id + ".png");
            var (code, _, err) = Run("render", p, "--out", png, "--at", "0.5", "--size", "64x48", "--no-grid", "--camera", id);
            Assert.True(code == 0, err);
            return png;
        }

        Assert.True(MaxDiff(R("a"), R("b")) > 0.05, "an unkeyed camera shows the scene's camera, not its own pose");
    }

    [Fact]
    public void Takes_FollowTheProjectsEnd_NotTheDefaultFilmsLength()
    {
        var p = CameraProject();
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        root["animation"]!["duration"] = 300;
        File.WriteAllText(p, root.ToJsonString());
        var d = Path.Combine(_dir, "takes");

        var late = Run("takes", p, "--out", d, "--cameras", "near", "--from", "250", "--to", "250.1", "--fps", "10", "--size", "64x48", "--no-encode");
        var past = Run("takes", p, "--out", d, "--cameras", "near", "--from", "250", "--to", "301", "--fps", "10", "--size", "64x48", "--no-encode");

        Assert.True(late.Code == 0, late.Err);
        Assert.True(File.Exists(Path.Combine(d, "near", "frames", "002500.png")));
        Assert.Equal(2, past.Code);
        Assert.Contains("after the end of the film (300 s)", past.Err);
    }

    [Fact]
    public void Render_At_FollowsTheProjectsEnd()
    {
        var p = Copy("wormhole");
        var root = JsonNode.Parse(File.ReadAllText(p))!;
        root["animation"]!["duration"] = 400;
        File.WriteAllText(p, root.ToJsonString());
        var png = Path.Combine(_dir, "late.png");

        var late = Run("render", p, "--out", png, "--at", "300", "--size", "64x48", "--no-grid");
        var past = Run("render", p, "--out", Path.Combine(_dir, "past.png"), "--at", "401", "--size", "64x48");

        Assert.True(late.Code == 0, late.Err);
        Assert.True(File.Exists(png));
        Assert.Equal(2, past.Code);
        Assert.Contains("--at 401 is after the end of the film (400 s)", past.Err);
        Assert.False(File.Exists(Path.Combine(_dir, "past.png")));
    }

    [Fact]
    public void Paths_FollowTheSimulation()
    {
        var project = Golden.Project("falling");
        var root = JsonNode.Parse(File.ReadAllText(project))!;
        var id = (string)root["layers"]!.AsArray().First(l => (string?)l!["kind"] == "mesh" && (string?)l["motion"] == "free")!["id"]!;
        var outFile = Path.Combine(_dir, "p.json");

        var (code, _, err) = Run("paths", project, "--layers", id, "--fps", "10", "--to", "1", "--out", outFile);
        var bad = Run("paths", project, "--layers", "nope", "--out", Path.Combine(_dir, "q.json"));

        Assert.True(code == 0, err);
        var paths = JsonNode.Parse(File.ReadAllText(outFile))!;
        Assert.Equal("mograph-paths/1", (string?)paths["format"]);
        Assert.Equal(10, (int)paths["fps"]!);
        var layer = paths["layers"]![id]!;
        Assert.Equal(11, layer["t"]!.AsArray().Count);
        Assert.Equal(0.5, (double)layer["t"]![5]!, 12);
        Assert.Null(layer["crossed"]);

        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        ProjectFile.Read(root, scene, anim);
        using var sim = new SceneSimulation(scene, anim);
        var f = sim.BodyAt(id, 0.5)!.Value;
        var (x, v) = (f.Carry?.Point(f.X) ?? f.X, f.Carry?.Vector(f.V) ?? f.V);
        for (var k = 0; k < 3; k++)
        {
            Assert.Equal(x[k], (double)layer["x"]![5]![k]!, 9);
            Assert.Equal(v[k], (double)layer["v"]![5]![k]!, 9);
        }

        Assert.Equal(1, bad.Code);
        Assert.Contains(id, bad.Err);
        Assert.False(File.Exists(Path.Combine(_dir, "q.json")));
    }

    /// <summary>Ruling O1/O2 (RHI-2166): paths before film time 0, from the backwards run.</summary>
    [Fact]
    public void Paths_FromANegativeTime_RunBackwards()
    {
        var project = Golden.Project("falling");
        var root = JsonNode.Parse(File.ReadAllText(project))!;
        var id = (string)root["layers"]!.AsArray().First(l => (string?)l!["kind"] == "mesh" && (string?)l["motion"] == "free")!["id"]!;
        var outFile = Path.Combine(_dir, "past.json");

        var (code, _, err) = Run("paths", project, "--layers", id, "--fps", "10", "--from", "-2", "--to", "1", "--out", outFile);

        Assert.True(code == 0, err);
        var layer = JsonNode.Parse(File.ReadAllText(outFile))!["layers"]![id]!;
        Assert.Equal(31, layer["t"]!.AsArray().Count);
        Assert.Equal(-2.0, (double)layer["t"]![0]!, 12);
        Assert.Equal(0.0, (double)layer["t"]![20]!, 12);
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        ProjectFile.Read(root, scene, anim);
        using var sim = new SceneSimulation(scene, anim);
        var f = sim.BodyAt(id, -1.5)!.Value;
        for (var k = 0; k < 3; k++) Assert.Equal(f.X[k], (double)layer["x"]![5]![k]!, 9);
        // it moves before 0: the past is not the start held still
        Assert.True((sim.BodyAt(id, -2)!.Value.X - sim.BodyAt(id, 0)!.Value.X).Length > 1e-6);
    }
}
