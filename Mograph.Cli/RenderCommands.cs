using System.Diagnostics;
using Mograph.Controls.Animation;
using Mograph.Controls.Imaging;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;

namespace Mograph.Cli;

/// <summary><c>render</c>, <c>film</c> and <c>solve</c>: frames and films with the final-render settings, and solves.</summary>
static partial class RenderCommands
{
    /// <summary>The options that set up the scene, shared by render and film.</summary>
    static readonly string[] SceneValued = ["--out", "--size", "--supersample", "--light-speed", "--solve", "--solve-span", "--solver", "--load-solve", "--save-solve", "--camera"];
    static readonly string[] SceneFlags = ["--numerical", "--no-grid"];

    static void RequireMetal()
    {
        if (!OperatingSystem.IsMacOS()) throw new CliException("rendering needs Metal (macOS); this host can edit projects and run solves");
    }

    /// <summary>The scene options, checked before anything slow starts.</summary>
    sealed record SceneOptions(double? LightSpeed, bool NoGrid, bool Numerical, SolveQuality? Solve, double? SolveSpan, SolverKind? Solver, string? LoadSolve, string? SaveSolve, string? Camera = null)
    {
        public static SceneOptions From(Args a) => new(
            a.Get("--light-speed") is { } c ? Args.Number(c, "--light-speed") : null, a.Has("--no-grid"), a.Has("--numerical"),
            a.Get("--solve") is { } q ? Args.Choice<SolveQuality>(q, "--solve") : null,
            a.Get("--solve-span") is { } s ? Args.Number(s, "--solve-span") : null,
            a.Get("--solver") is { } k ? Args.Choice<SolverKind>(k, "--solver") : null,
            a.Get("--load-solve"), a.Get("--save-solve"), a.Get("--camera"));
    }

    /// <summary>Open the project, set it up as asked and, with --solve, solve its spacetime first (or fail saying why).</summary>
    /// <param name="check">Run once the project is open and clean, before any solve: what a command can refuse knowing only the project.</param>
    static async Task<(Session S, SceneSimulation Sim)> PrepareAsync(string path, SceneOptions o, string doing, Action<Session>? check = null)
    {
        if ((o.LoadSolve is not null || o.SaveSolve is not null) && o.Solve is null) throw new UsageException("--load-solve and --save-solve go with --solve QUALITY");
        if (o.LoadSolve is not null && !File.Exists(o.LoadSolve)) throw new CliException($"the saved solve {o.LoadSolve} was not found");
        var s = Session.Open(path);
        s.RequireClean(doing);
        if (o.Camera is not null) UseCamera(s, o.Camera);
        check?.Invoke(s);
        var scene = s.Scene;
        if (o.LightSpeed is { } c) scene.LightSpeed = c;
        if (o.NoGrid) scene.ShowGuides = false;
        if (o.Numerical) scene.RenderNumerical = true;
        var sim = new SceneSimulation(scene, s.Anim);
        if (o.SolveSpan is { } span) sim.SolveSpan = span;
        if (o.Solver is { } kind) sim.Kind = kind;
        if (o.Solve is { } quality)
        {
            sim.Apply(0);
            var clock = Stopwatch.StartNew();
            var r = await sim.SolveAsync(quality, new StderrProgress(), CancellationToken.None, o.LoadSolve, o.SaveSolve);
            if (!r.Ok || !sim.SolvedCurrent)
                throw new CliException((doing == "solved" ? "the spacetime was not solved: " : $"the spacetime was not solved, so nothing was {doing}: ") + r.Message);
            Console.Error.WriteLine($"[solve] {clock.Elapsed.TotalSeconds:0.0} s: {r.Message.Replace("\n", "\n[solve] ")}");
            if (r.Solved!.Crashed) Console.Error.WriteLine($"[solve] WARNING: the solve stopped early, at film time {r.Solved.EndT / scene.LightSpeed:0.##} s; later frames show the bodies coasting on its last state");
        }
        // the Keystone swarm (RHI-2147): its craft's worldlines, run once and cached, drawn in every frame
        if (scene.Layers.Items.OfType<Mograph.Controls.Layers.SwarmLayer>().FirstOrDefault(l => l.Visible) is { } swarm)
        {
            var clock = Stopwatch.StartNew();
            var key = Mograph.Controls.Swarm.SwarmRuntime.InputsKey(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!, swarm);
            scene.Swarm = Mograph.Controls.Swarm.SwarmRuntime.Build(sim, swarm, key, Environment.GetEnvironmentVariable("MOGRAPH_SWARM_CACHE") ?? Mograph.Controls.Swarm.SwarmRuntime.DefaultCacheDir);
            var t = scene.Swarm.Tracks;
            Console.Error.WriteLine($"[swarm] {scene.Swarm.Crafts.Count} craft, {t.Captured.Count} captured; tracks {(t.FromCache ? "from the cache" : $"run in {t.RunSeconds:0} s")} ({clock.Elapsed.TotalSeconds:0.0} s)");
        }
        return (s, sim);
    }

    /// <summary>Make a camera the one that renders. A named camera with no keys and no body shows its own pose, not the scene's camera.</summary>
    static void UseCamera(Session s, string id)
    {
        var ids = s.Anim.CameraIds;
        if (!ids.Contains(id)) throw new CliException($"the project has no camera “{id}”; its cameras are: {string.Join(", ", ids)}");
        s.Anim.ActiveCamera = id;
        if (id != SceneAnimation.MainCamera && !s.Anim.HasCameraKeys) s.Scene.Camera = s.Anim.RestOf(id);
    }

    /// <summary>--from and --to against the film's end (a project's own length, else the default), once the project is open.</summary>
    static double CheckSpan(double from, string? fromText, double? to, string? toText, double end)
    {
        if (from > end) throw new UsageException($"--from {fromText} is after the end of the film ({end:0.###} s)");
        if (to is { } t && t > end) throw new UsageException($"--to {toText} is after the end of the film ({end:0.###} s)");
        var resolved = to ?? end;
        if (resolved <= from) throw new UsageException($"--to {resolved:0.###} s is not after --from {from:0.###} s");
        return resolved;
    }

    /// <summary>One frame at film time t, as the app's final render makes it.</summary>
    static async Task<(byte[] Bgra, int W, int H, string Summary)> FrameAsync(FrameRenderer renderer, Session s, SceneOptions o, double t, int w, int h)
    {
        s.Scene.Time = t;
        using (FrameProfile.Span("anim.apply")) s.Anim.Apply(t, s.Scene);
        var f = await renderer.RenderAsync(s.Scene, new FrameSettings(w, h, Final: true, Numerical: s.Scene.RenderNumerical));
        // a frame asked to be solved and numerical is not rendered any other way
        if (o.Solve is not null && o.Numerical && !f.Summary.Contains("solved spacetime", StringComparison.Ordinal))
            throw new CliException($"the frame at {t:0.###} s was not rendered with the solved spacetime ({f.Summary})");
        return f;
    }

    public static async Task<int> Render(IReadOnlyList<string> words)
    {
        RequireMetal();
        var a = Args.Parse("render", words, [.. SceneValued, "--at"], SceneFlags);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var output = a.Require("--out", "FILE.png");
        var atText = a.Get("--at");
        var t = atText is not null ? Args.Time(atText, "--at", withinDefaultLength: false) : 0;
        var (w, h) = Args.Size(a.Get("--size") ?? "1920x1080", "--size");
        var ss = Args.Integer(a.Get("--supersample") ?? "1", "--supersample", 1, 8);
        if ((long)w * ss > 16384 || (long)h * ss > 16384) throw new UsageException($"--size {w}x{h} with --supersample {ss} is more than 16384 pixels a side");
        var o = SceneOptions.From(a);

        var (s, sim) = await PrepareAsync(path, o, "rendered", opened =>
        {
            var end = opened.Load.End ?? FilmClock.Duration;
            if (t > end) throw new UsageException($"--at {atText} is after the end of the film ({end:0.###} s)");
        });
        using var owned = sim;
        using var renderer = new FrameRenderer();
        var (bgra, fw, fh, summary) = await FrameAsync(renderer, s, o, t, w * ss, h * ss);
        if (ss > 1) bgra = PngWriter.Downscale(bgra, fw, fh, ss);
        WriteAtomically(output, PngWriter.Encode(bgra, w, h));
        Console.WriteLine($"{output}: {w}×{h} at {t:0.###} s{(ss > 1 ? $" ({ss}× supersampled)" : "")}; {summary}");
        return 0;
    }

    public static async Task<int> Film(IReadOnlyList<string> words)
    {
        RequireMetal();
        var a = Args.Parse("film", words, [.. SceneValued, "--from", "--to", "--fps", "--codec", "--ffmpeg"], SceneFlags);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var output = a.Require("--out", "FILE.mp4 or FILE.mov");
        var (fromText, toText) = (a.Get("--from"), a.Get("--to"));
        var from = fromText is not null ? Args.Time(fromText, "--from", withinDefaultLength: false) : 0;
        double? toGiven = toText is not null ? Args.Time(toText, "--to", withinDefaultLength: false) : null;
        if (toGiven <= from) throw new UsageException($"--to {toGiven:0.###} s is not after --from {from:0.###} s");
        var fps = Args.Integer(a.Get("--fps") ?? FilmClock.Fps.ToString(System.Globalization.CultureInfo.InvariantCulture), "--fps", 1, 240);
        var (w, h) = Args.Size(a.Get("--size") ?? "1920x1080", "--size");
        var ss = Args.Integer(a.Get("--supersample") ?? "1", "--supersample", 1, 8);
        if ((long)w * ss > 16384 || (long)h * ss > 16384) throw new UsageException($"--size {w}x{h} with --supersample {ss} is more than 16384 pixels a side");
        FilmCodec codec;
        try { codec = FilmEncoder.ParseCodec(a.Get("--codec")); }
        catch (ArgumentException e) { throw new UsageException(e.Message); }
        string ffmpeg;
        try { ffmpeg = FilmEncoder.FindFfmpeg(a.Get("--ffmpeg")); }
        catch (FileNotFoundException e) { throw new CliException(e.Message); }
        var o = SceneOptions.From(a);

        var to = 0.0;
        var (s, sim) = await PrepareAsync(path, o, "rendered", opened => to = CheckSpan(from, fromText, toGiven, toText, opened.Load.End ?? FilmClock.Duration));
        using var owned = sim;
        using var renderer = new FrameRenderer();
        var frames = Math.Max(1, (int)Math.Round((to - from) * fps));
        var clock = Stopwatch.StartNew();
        var partial = output + ".partial" + Path.GetExtension(output);
        FilmEncoder? film = null;
        string last = "";
        try
        {
            for (var i = 0; i < frames; i++)
            {
                var t = from + i / (double)fps;
                var (bgra, fw, fh, summary) = await FrameAsync(renderer, s, o, t, w * ss, h * ss);
                last = summary;
                film ??= new FilmEncoder(fw, fh, w, h, fps, partial, ffmpeg, codec);   // ffmpeg scales a supersampled frame down
                film.Write(bgra);
                if (i % 10 == 9 || i == frames - 1)
                    Console.Error.WriteLine($"[film] frame {i + 1} of {frames} ({clock.Elapsed.TotalSeconds / (i + 1):0.00} s a frame, {TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds / (i + 1) * (frames - i - 1)):h\\:mm\\:ss} left)");
            }
            var said = film!.Finish();
            if (said.StartsWith("exit code", StringComparison.Ordinal)) throw new CliException("ffmpeg could not encode the film: " + said);
        }
        catch { film?.Dispose(); File.Delete(partial); throw; }
        film.Dispose();
        File.Move(partial, output, overwrite: true);
        Console.WriteLine($"{output}: {frames} frames at {fps} fps, {w}×{h}, {from:0.###}–{to:0.###} s, in {clock.Elapsed:h\\:mm\\:ss}; last frame: {last}");
        return 0;
    }

    public static async Task<int> Solve(IReadOnlyList<string> words)
    {
        var a = Args.Parse("solve", words, ["--quality", "--span", "--save", "--light-speed"]);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var quality = Args.Choice<SolveQuality>(a.Require("--quality", "draft|normal|high"), "--quality");
        var save = a.Require("--save", "FILE");
        var o = new SceneOptions(a.Get("--light-speed") is { } c ? Args.Number(c, "--light-speed") : null, false, false, quality,
            a.Get("--span") is { } sp ? Args.Number(sp, "--span") : null, SolverKind.Julia, null, save);
        var (_, sim) = await PrepareAsync(path, o, "solved");
        using var owned = sim;
        if (!File.Exists(save)) throw new CliException($"the spacetime was solved but could not be saved to {save} (see the warning above)");
        Console.WriteLine($"{save}: {sim.Solved!.Summary}");
        return 0;
    }

    static void WriteAtomically(string path, byte[] bytes)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    /// <summary>A solve's progress on stderr, every 5 %.</summary>
    sealed class StderrProgress : IProgress<(double Fraction, string Note)>
    {
        int _shown = -1;
        public void Report((double Fraction, string Note) p)
        {
            var step = (int)(p.Fraction * 20);
            if (Interlocked.Exchange(ref _shown, step) == step) return;
            Console.Error.WriteLine($"[solve] {p.Fraction:P0} {p.Note}");
        }
    }

    /// <summary>One frame through the HIP/ROCm renderer, with the scene's swarm packed exactly as the Metal path packs it.</summary>
    public static async Task<int> HipRender(IReadOnlyList<string> words)
    {
        var a = Args.Parse("hiprender", words, [.. SceneValued, "--at", "--steps", "--repeat"], SceneFlags);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var output = a.Require("--out", "FILE.png");
        var t = a.Get("--at") is { } at ? Args.Time(at, "--at") : 0;
        var (w, h) = Args.Size(a.Get("--size") ?? "640x480", "--size");
        var o = SceneOptions.From(a);
        var (s, sim) = await PrepareAsync(path, o, "rendered");
        using var owned = sim;
        s.Scene.Time = t; s.Anim.Apply(t, s.Scene);
        using var renderer = new FrameRenderer();
        var data = await renderer.CompileAsync(s.Scene, highQuality: true, numerical: false);
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_DUMP_CUSTOM") is { Length: > 0 } dump)
            File.WriteAllText(dump, data.CustomSource);
        data.Swarm = FrameRenderer.PackSwarm(s.Scene, data, h);
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_SPRITE_LEAF") is { Length: > 0 } lv) Mograph.Controls.Swarm.SwarmPack.SwarmSpriteLeaf = int.Parse(lv);
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_NO_SPRITES") == "1") data.Swarm.Scene.NSprite = 0;
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_NO_MESH") == "1") data.Swarm.Scene.NMesh = 0;
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_NO_SWARM") == "1") data.Swarm.Scene.N = 0;
        var steps = a.Get("--steps") is { } st ? Args.Integer(st, "--steps", 1, 100000) : 1400 * (data.WormList.Count > 0 ? 2 : 1);
        var u = FrameRenderer.Uniforms(s.Scene, w, h, steps, data, guides: false);
        using var hip = new HipKerrRenderer();
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_SWARM_MESH") == "1") Mograph.Controls.Swarm.SwarmPack.ForceMesh.Value = true;
        var sw = Stopwatch.StartNew();
        var repeat = a.Get("--repeat") is { } rp ? Args.Integer(rp, "--repeat", 1, 20) : 1;
        (byte[] bgra, double gpuMs, double[] times) = (Array.Empty<byte>(), 0, new double[3]);
        for (var k = 0; k < repeat; k++)
        {
            (bgra, gpuMs, times) = hip.Render(w, h, u, data);
            Console.Error.WriteLine($"[hip] pass {k + 1}: upload {times[0] * 1000:0.0} ms, GPU {gpuMs:0.0} ms, readback {times[2] * 1000:0.0} ms");
        }
        WriteAtomically(output, PngWriter.Encode(bgra, w, h));
        Console.WriteLine($"{output}: {w}x{h} at {t:0.###} s, {steps} steps; {hip.DeviceName}; compile {sw.Elapsed.TotalMilliseconds:0} ms, upload {times[0] * 1000:0} ms, GPU {gpuMs:0} ms, readback {times[2] * 1000:0} ms; swarm {data.Swarm.Scene.N} ({data.Swarm.Scene.NMesh} mesh, {data.Swarm.Scene.NSprite} sprites)");
        return 0;
    }
}
