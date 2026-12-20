using System.Diagnostics;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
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
    // ── project fly (Task 9): a HalogenFlight planned over a project's halogen planet, keyed into its camera ──────────

    /// <summary>A project holding the halogen test planet (scale 4 at the origin, at rest) and its star, written as the
    /// app writes it.</summary>
    string HalogenProject(string name, double world = 1)
    {
        var (scene, look) = HalogenDeterminismTests.Scene(0, 1.5);
        look.Params().First(q => q.Id == "world").Set(world);
        var path = Path.Combine(_dir, name + ".json");
        File.WriteAllText(path, ProjectFile.Write(scene, new SceneAnimation(), null, FilmClock.Fps, FilmClock.Duration).ToJsonString());
        return path;
    }

    /// <summary>Task 8's massif route (13.3° S, 8.8° E), three waypoints.</summary>
    static readonly (double Lat, double Lon)[] FlyRoute = [(-13.33048, 8.80182), (-13.26266, 8.86233), (-13.28770, 8.94055)];

    [Fact]
    public void ProjectFly_KeysThePlannedFlightIntoTheCamera()
    {
        var p = HalogenProject("fly");
        string[] via = [.. FlyRoute.SelectMany(w => new[] { "--via", FormattableString.Invariant($"{w.Lat},{w.Lon}") })];

        var (code, stdout, stderr) = Run(["project", "fly", p, "Planet look", .. via, "--cruise", "17", "--clearance", "0.3",
            "--seconds", "20", "--start", "5", "--fov", "50", "--hz", "10"]);

        Assert.True(code == 0, stderr);
        Assert.Contains("m/s", stdout);
        // what the file holds, read back as the app reads it, against the same plan keyed in memory
        var scene = new HeadlessScene(); var anim = new SceneAnimation();
        var load = ProjectFile.Read(JsonNode.Parse(File.ReadAllText(p))!, scene, anim);
        Assert.Empty(load.Problems);
        var look = scene.Layers.Items.OfType<PlanetLayer>().Single();
        var planet = scene.Layers.Items.OfType<MeshLayer>().First(m => m.Id == look.TargetLayerId);
        var plan = HalogenFlight.Plan(HalogenPack.WorldOf(look), FlyRoute, 17, .3, 20, 10);
        var want = new SceneAnimation();
        plan.KeyCamera(want, planet, 50, 5);
        var kmPerUnit = look.RadiusKm / (planet.Params().First(q => q.Id == "scale").Get()
            * planet.Asset.Positions.Max(v => v.Length()));
        double worstM = 0, worstDeg = 0;
        for (var t = 5.0; t < 25 - FlightPath.CutGap; t += .037)
        {
            var (a, b) = (anim.CameraAt(t, scene.Camera), want.CameraAt(t, scene.Camera));
            var d = new D3(a.Position.X - b.Position.X, a.Position.Y - b.Position.Y, a.Position.Z - b.Position.Z).Length * kmPerUnit * 1000;
            worstM = Math.Max(worstM, d);
            worstDeg = Math.Max(worstDeg, Math.Max(Math.Abs(a.Yaw - b.Yaw), Math.Max(Math.Abs(a.Pitch - b.Pitch), Math.Abs(a.Roll - b.Roll))));
            Assert.Equal(50, a.Fov, 1e-6);
        }
        Assert.True(worstM < 1, $"the keyed camera strays {worstM:0.000} m from the plan");
        Assert.True(worstDeg < 1e-3, $"the keyed camera turns {worstDeg:0.00000}° from the plan");
        // nothing keyed before the start; the flight ends in a held key (a cut, if anything follows)
        var x = anim["cam.x"].Curve.Keys;
        Assert.Equal(5, x[0].Time, 1e-6);
        Assert.Equal(CurveInterpolation.Hold, x[^1].Interpolation);
        Assert.Equal(plan.Samples.Count, x.Count);
        // the still camera is the flight's first pose
        var first = want.CameraAt(5, scene.Camera);
        Assert.True(new D3(scene.Camera.Position.X - first.Position.X, scene.Camera.Position.Y - first.Position.Y,
            scene.Camera.Position.Z - first.Position.Z).Length * kmPerUnit * 1000 < 1);
    }

    [Fact]
    public void ProjectFly_RefusesAnEarthLikePlanetAndAFlightPastTheFilm()
    {
        var earth = HalogenProject("earth", world: 0);
        var halogen = HalogenProject("long");
        var before = File.ReadAllText(earth);
        string[] route = ["--via", "-13.33,8.80", "--via", "-13.26,8.86", "--cruise", "17", "--clearance", "0.3"];

        var notHalogen = Run(["project", "fly", earth, "Planet look", .. route, "--seconds", "10"]);
        var tooLong = Run(["project", "fly", halogen, "Planet look", .. route, "--seconds", "100", "--start", "100"]);
        var oneWaypoint = Run(["project", "fly", halogen, "Planet look", "--via", "-13.33,8.80", "--cruise", "17", "--clearance", "0.3", "--seconds", "10"]);

        Assert.Equal(1, notHalogen.Code); Assert.Contains("halogen", notHalogen.Err);
        Assert.Equal(before, File.ReadAllText(earth));
        Assert.Equal(2, tooLong.Code); Assert.Contains("182", tooLong.Err);
        Assert.Equal(2, oneWaypoint.Code); Assert.Contains("--via", oneWaypoint.Err);
    }
}
