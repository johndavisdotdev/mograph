using System.Diagnostics;
using System.Globalization;
using Mograph.Controls.Preview;

namespace Mograph;

// Rendering the whole film to a video file from the command line.
public partial class MainWindow
{
    /// <summary>Command line: Mograph project.json --render-film out.mp4 [--fps 30] [--size 1920x1080] [--numerical]
    /// [--solve draft|normal|high [--solve-span SECONDS] [--solve-levels L] [--solve-n N] [--solve-box N]] [--from SECONDS]
    /// [--to SECONDS] [--no-grid] [--light-speed UNITS] [--save-solve FILE | --load-solve FILE] [--codec h264|prores] [--supersample N] solves the spacetime once if
    /// asked (and saves it, or reads one saved for the same scene and solve options instead), renders every frame with the
    /// final-render settings, encodes them with ffmpeg and quits. Exit code 2: ffmpeg is missing; 1: the render failed.</summary>
    void RenderFilmFromCommandLine()
    {
        var args = Environment.GetCommandLineArgs();
        var i = Array.IndexOf(args, "--render-film");
        if (i < 0 || i + 1 >= args.Length) return;
        var output = args[i + 1];
        string? Text(string name) => Array.IndexOf(args, name) is var k and >= 0 && k + 1 < args.Length ? args[k + 1] : null;
        double? Number(string name) => Text(name) is { } s ? double.Parse(s, CultureInfo.InvariantCulture) : null;
        var fps = (int)(Number("--fps") ?? 30);
        FilmCodec codec;
        try { codec = FilmEncoder.ParseCodec(Text("--codec")); }
        catch (ArgumentException e) { Console.Error.WriteLine(e.Message); Environment.Exit(1); return; }
        var size = (Text("--size") ?? "1920x1080").Split('x'); int width = int.Parse(size[0]), height = int.Parse(size[1]);
        string ffmpeg;
        try { ffmpeg = FilmEncoder.FindFfmpeg(); }
        catch (FileNotFoundException e) { Console.Error.WriteLine(e.Message); Environment.Exit(2); return; }
        Preview.IsHitTestVisible = false; Preview.Focusable = false;
        if (args.Contains("--numerical")) Preview.RenderNumerical = true;
        var ss = Math.Max(1, (int)(Number("--supersample") ?? 1));     // render N× as large; the encoder scales down (Lanczos)
        Preview.FinalSize = new Avalonia.PixelSize(width * ss, height * ss);      // frames at the film's size and shape, not the window's
        if (Number("--light-speed") is { } c) Preview.LightSpeed = c;
        Opened += async (_, _) =>
        {
            await Task.Delay(2500);                                    // the project opens on Opened too
            var code = 0;
            try
            {
                if (args.Contains("--no-grid")) Preview.ShowGuides = false;
                if (Text("--solve") is { } quality)
                {
                    if (Number("--solve-span") is { } span) SolveSpanBox.Value = (decimal)span;
                    int? Arg(string name) => Text(name) is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : null;
                    Mograph.Controls.Preview.Relativity.SolveOptions.Override = (Arg("--solve-levels"), Arg("--solve-n"), Arg("--solve-box"));
                    if (Array.IndexOf(args, "--solver") is var sv and >= 0 && sv + 1 < args.Length) Mograph.Controls.Preview.Relativity.SpacetimeSolver.Kind = Enum.Parse<Mograph.Controls.Preview.Relativity.SolverKind>(args[sv + 1], true);
                    ApplyDynamics(0);
                    var loadFrom = Text("--load-solve"); var saveTo = Text("--save-solve");
                    if (loadFrom is not null || saveTo is not null) Mograph.Controls.Preview.Relativity.SpacetimeSolver.Kind = Mograph.Controls.Preview.Relativity.SolverKind.Julia;
                    Console.WriteLine("[solve] " + await SolveSpacetime(Enum.Parse<Mograph.Controls.Preview.Relativity.SolveQuality>(quality, true), loadFrom: loadFrom, saveTo: saveTo));
                    // a film asked to be solved is not rendered any other way
                    if (!SolvedCurrent) throw new InvalidOperationException("the spacetime was not solved, so no film was rendered");
                    foreach (var e in _sim.Solved!.Events) Console.WriteLine("[solve] event: " + e);
                    if (_sim.Solved.Crashed) Console.WriteLine($"[film] WARNING: the solve stopped early, at film time {_sim.Solved.EndT / Preview.LightSpeed:0.##} s; later frames show the bodies coasting on its last state");
                }
                double from = Number("--from") ?? 0, to = Number("--to") ?? FilmProject.Duration;
                var frames = Math.Max(1, (int)Math.Round((to - from) * fps));
                var clock = Stopwatch.StartNew();
                FilmEncoder? film = null;
                try
                {
                    for (var f = 0; f < frames; f++)
                    {
                        var t = from + f / (double)fps;
                        Timeline.Time = t; Preview.Time = t; _anim.Apply(t, Preview); Preview.Invalidate();
                        var (bgra, w, h) = await Preview.FinalFrameAsync(TimeSpan.FromMinutes(10));
                        if (Text("--solve") is not null && args.Contains("--numerical") && !Preview.LastFinalRender.Contains("solved spacetime"))
                            throw new InvalidOperationException($"frame {f + 1} was not rendered with the solved spacetime ({Preview.LastFinalRender})");
                        film ??= new FilmEncoder(w, h, width, height, fps, output, ffmpeg, codec);
                        film.Write(bgra);
                        if (f % 10 == 9 || f == frames - 1)
                            Console.WriteLine($"[film] frame {f + 1} of {frames} ({clock.Elapsed.TotalSeconds / (f + 1):0.00} s a frame, {TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds / (f + 1) * (frames - f - 1)):h\\:mm\\:ss} left){(Preview.Failure is { } bad ? " GPU failure: " + bad : "")}");
                    }
                    var said = film!.Finish();
                    Console.WriteLine($"[film] {frames} frames at {fps} fps, {width}x{height}, written to {output} in {clock.Elapsed:h\\:mm\\:ss}{(said.Length > 0 ? " — ffmpeg: " + said : "")}\n{Preview.LastFinalRender}");
                    if (said.StartsWith("exit code", StringComparison.Ordinal)) code = 1;
                }
                finally { film?.Dispose(); Preview.EndFinal(); }
            }
            catch (Exception e) { Console.Error.WriteLine("film render failed: " + e); code = 1; }
            Environment.ExitCode = code; Program.CommandLineExitCode = code;
            Close();
        };
    }
}
