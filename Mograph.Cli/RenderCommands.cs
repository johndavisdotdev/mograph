using System.Diagnostics;
using Mograph.Controls.Animation;
using Mograph.Controls.Imaging;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Relativity;

namespace Mograph.Cli;

/// <summary><c>render</c>, <c>film</c> and <c>solve</c>: frames and films with the final-render settings, and solves.</summary>
static class RenderCommands
{
    /// <summary>The options that set up the scene, shared by render and film.</summary>
    static readonly string[] SceneValued = ["--out", "--size", "--supersample", "--light-speed", "--solve", "--solve-span", "--solver", "--load-solve", "--save-solve"];
    static readonly string[] SceneFlags = ["--numerical", "--no-grid"];

    static void RequireMetal()
    {
        if (!OperatingSystem.IsMacOS()) throw new CliException("rendering needs Metal (macOS); this host can edit projects and run solves");
    }

    /// <summary>The scene options, checked before anything slow starts.</summary>
    sealed record SceneOptions(double? LightSpeed, bool NoGrid, bool Numerical, SolveQuality? Solve, double? SolveSpan, SolverKind? Solver, string? LoadSolve, string? SaveSolve)
    {
        public static SceneOptions From(Args a) => new(
            a.Get("--light-speed") is { } c ? Args.Number(c, "--light-speed") : null, a.Has("--no-grid"), a.Has("--numerical"),
            a.Get("--solve") is { } q ? Args.Choice<SolveQuality>(q, "--solve") : null,
            a.Get("--solve-span") is { } s ? Args.Number(s, "--solve-span") : null,
            a.Get("--solver") is { } k ? Args.Choice<SolverKind>(k, "--solver") : null,
            a.Get("--load-solve"), a.Get("--save-solve"));
    }

    /// <summary>Open the project, set it up as asked and, with --solve, solve its spacetime first (or fail saying why).</summary>
    static async Task<(Session S, SceneSimulation Sim)> PrepareAsync(string path, SceneOptions o, string doing)
    {
        if ((o.LoadSolve is not null || o.SaveSolve is not null) && o.Solve is null) throw new UsageException("--load-solve and --save-solve go with --solve QUALITY");
        if (o.LoadSolve is not null && !File.Exists(o.LoadSolve)) throw new CliException($"the saved solve {o.LoadSolve} was not found");
        var s = Session.Open(path);
        s.RequireClean(doing);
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
        return (s, sim);
    }

    /// <summary>One frame at film time t, as the app's final render makes it.</summary>
    static async Task<(byte[] Bgra, int W, int H, string Summary)> FrameAsync(FrameRenderer renderer, Session s, SceneOptions o, double t, int w, int h)
    {
        s.Scene.Time = t;
        s.Anim.Apply(t, s.Scene);
        var f = await renderer.RenderAsync(s.Scene, new FrameSettings(w, h, Final: true, Numerical: s.Scene.RenderNumerical));
        // a frame asked to be solved and numerical is not rendered any other way
        if (o.Solve is not null && o.Numerical && !f.Summary.Contains("solved spacetime", StringComparison.Ordinal))
            throw new CliException($"the frame at {t:0.###} s was not rendered with the solved spacetime ({f.Summary})");
        return f;
    }

    /// <summary>The renderer a single still is made with (<c>mograph render</c>): metered as it stands, never lagged —
    /// Ruling DY's still end.</summary>
    internal static FrameRenderer StillRenderer() => new();

    /// <summary>The renderer a film is made with (<c>mograph film</c>). Ruling DY: a film's metered exposure lags the scene
    /// by about a second, as an eye's or a camera's does (a project without auto-exposure never reads it).</summary>
    internal static FrameRenderer FilmRenderer() => new() { Smoothing = new ExposureSmoother() };

    /// <summary>Before a film frame at film time <paramref name="t"/>, the previous frame at <paramref name="prev"/> (null for
    /// the take's first): at a cut the smoother starts over, so the new shot's first frame is metered as it stands and not
    /// at the old shot's exposure (Ruling DY, fix round 1 I2). A cut is the project's own record of one — a camera curve's
    /// Hold key, the camera jumping at the next key (<see cref="SceneAnimation.CameraCut"/>), as
    /// <c>FlightPath.KeyCamera</c> keys a shot's end.</summary>
    internal static void BeforeFilmFrame(FrameRenderer renderer, SceneAnimation anim, double? prev, double t)
    {
        if (prev is { } p && anim.CameraCut(p, t)) renderer.Smoothing?.Reset();
    }

    public static async Task<int> Render(IReadOnlyList<string> words)
    {
        RequireMetal();
        var a = Args.Parse("render", words, [.. SceneValued, "--at"], SceneFlags);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var output = a.Require("--out", "FILE.png");
        var t = a.Get("--at") is { } at ? Args.Time(at, "--at") : 0;
        var (w, h) = Args.Size(a.Get("--size") ?? "1920x1080", "--size");
        var ss = Args.Integer(a.Get("--supersample") ?? "1", "--supersample", 1, 8);
        if ((long)w * ss > 16384 || (long)h * ss > 16384) throw new UsageException($"--size {w}x{h} with --supersample {ss} is more than 16384 pixels a side");
        var o = SceneOptions.From(a);

        var (s, sim) = await PrepareAsync(path, o, "rendered");
        using var owned = sim;
        using var renderer = StillRenderer();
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
        var from = a.Get("--from") is { } f0 ? Args.Time(f0, "--from") : 0;
        var to = a.Get("--to") is { } f1 ? Args.Time(f1, "--to") : FilmClock.Duration;
        if (to <= from) throw new UsageException($"--to {to:0.###} s is not after --from {from:0.###} s");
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

        var (s, sim) = await PrepareAsync(path, o, "rendered");
        using var owned = sim;
        using var renderer = FilmRenderer();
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
                BeforeFilmFrame(renderer, s.Anim, i == 0 ? null : from + (i - 1) / (double)fps, t);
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
}
