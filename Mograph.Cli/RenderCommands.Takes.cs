using System.Diagnostics;
using System.Globalization;
using Mograph.Controls.Animation;
using Mograph.Controls.Imaging;
using Mograph.Controls.Preview;
using Mograph.Controls.Timeline;
using TakeFiles = Mograph.Controls.Project.Takes;
using Mograph.Controls.Project;

namespace Mograph.Cli;

/// <summary><c>takes</c>: one film per camera, rendered frame by frame into folders that a re-run picks up where it stopped.</summary>
static partial class RenderCommands
{
    public static async Task<int> Takes(IReadOnlyList<string> words)
    {
        RequireMetal();
        var a = Args.Parse("takes", words, [.. SceneValued.Where(v => v != "--camera"), "--cameras", "--from", "--to", "--fps", "--ffmpeg"], [.. SceneFlags, "--no-encode", "--encode-only"]);
        var path = a.Positional(0, "the project file"); a.NoMorePositionals(1);
        var outDir = a.Require("--out", "DIR");
        var (fromText, toText) = (a.Get("--from"), a.Get("--to"));
        var from = fromText is not null ? Args.Time(fromText, "--from", withinDefaultLength: false) : 0;
        double? toGiven = toText is not null ? Args.Time(toText, "--to", withinDefaultLength: false) : null;
        if (toGiven <= from) throw new UsageException($"--to {toGiven:0.###} s is not after --from {from:0.###} s");
        var fps = Args.Integer(a.Get("--fps") ?? FilmClock.Fps.ToString(CultureInfo.InvariantCulture), "--fps", 1, 240);
        var (w, h) = Args.Size(a.Get("--size") ?? "1920x1080", "--size");
        var ss = Args.Integer(a.Get("--supersample") ?? "1", "--supersample", 1, 8);
        if ((long)w * ss > 16384 || (long)h * ss > 16384) throw new UsageException($"--size {w}x{h} with --supersample {ss} is more than 16384 pixels a side");
        var encode = !a.Has("--no-encode"); var encodeOnly = a.Has("--encode-only");
        if (encodeOnly && !encode) throw new UsageException("--encode-only and --no-encode leave nothing to do together");
        string? ffmpeg = null;
        if (encode)
        {
            try { ffmpeg = FilmEncoder.FindFfmpeg(a.Get("--ffmpeg")); }
            catch (FileNotFoundException e) { throw new CliException(e.Message); }
        }
        List<string>? asked = null;
        if (a.Get("--cameras") is { } list)
        {
            asked = [.. list.Split(',', StringSplitOptions.TrimEntries)];
            if (asked.Any(string.IsNullOrEmpty)) throw new UsageException($"--cameras “{list}” has an empty camera id");
            if (asked.GroupBy(c => c).FirstOrDefault(g => g.Count() > 1) is { } twice) throw new UsageException($"--cameras names “{twice.Key}” more than once");
        }
        var o = SceneOptions.From(a);
        var manifest = new TakesManifest(fps, w, h, ss);
        // what every frame of this run is made from (Final review I-1): a frame on disk made from anything else is stale
        var fingerprint = TakeFingerprint.Of(ReadProjectBytes(path), Fingerprinted(o, fps, w, h, ss), typeof(RenderCommands).Assembly);

        List<string> cameras = [];
        var to = 0.0; var filmEnd = 0.0;
        var (s, sim) = await PrepareAsync(path, o, "rendered", opened =>
        {
            // everything that can be refused is refused here, before a solve or a frame, and before the folder is touched
            var ids = opened.Anim.CameraIds;
            cameras = asked ?? [.. ids];
            if (cameras.FirstOrDefault(c => !ids.Contains(c)) is { } unknown)
                throw new CliException($"the project has no camera “{unknown}”; its cameras are: {string.Join(", ", ids)}");
            // --from and --to are take seconds (a camera with a time-scale has a longer take than the film); by default the
            // run goes to the longest take's end
            filmEnd = opened.Load.End ?? FilmClock.Duration;
            var longest = cameras.Max(c => opened.Anim.TimeMapOf(c).TakeLength(filmEnd));
            to = CheckSpan(from, fromText, toGiven, toText, longest);
            TakesManifest? held;
            try { held = TakesManifest.Read(outDir); }
            catch (InvalidDataException e) { throw new CliException(e.Message); }
            if (held is not null && held != manifest)
                throw new CliException($"{outDir} holds takes at {held.Width}×{held.Height}, {held.Fps} fps, supersample {held.Supersample}; "
                    + $"this run asks for {w}×{h}, {fps} fps, supersample {ss}: use another --out");
            if (TakeFiles.FrameRange(from, to, fps) is var (f0, e0) && e0 <= f0) throw new UsageException($"no frame of a {fps} fps film falls between {from:0.###} s and {to:0.###} s");
            manifest.Write(outDir);
        });
        using var owned = sim;
        using var renderer = new FrameRenderer();
        var (first, end) = TakeFiles.FrameRange(from, to, fps);
        // each camera's own last frame: its take's length (Ruling 16)
        var maps = cameras.Select(c => s.Anim.TimeMapOf(c)).ToArray();
        var ends = maps.Select(m => Math.Min(end, TimeMapFrames(m, filmEnd, fps))).ToArray();

        var records = cameras.Select(c => TakeRecord.Read(outDir, c, fingerprint)).ToArray();
        var stale = new int[cameras.Count];
        for (var c = 0; c < cameras.Count; c++)
            for (var n = first; n < ends[c]; n++)
                if (!records[c].Has(n) && TakeFiles.IsComplete(TakeFiles.FramePath(outDir, cameras[c], n))) stale[c]++;
        for (var c = 0; c < cameras.Count; c++)
            if (stale[c] > 0)
                Console.Error.WriteLine(encodeOnly
                    ? $"[takes] {cameras[c]}: {stale[c]} frames on disk are not known to be from this project, build and options; encoded as they are"
                    : $"[takes] {cameras[c]}: {stale[c]} stale, re-rendered");

        // which earlier camera shows what a later one does, and through which frame (the cameras' poses are a matter of the animation alone)
        var shared = new int[cameras.Count, cameras.Count];
        for (var j = 1; j < cameras.Count && !encodeOnly; j++)
            for (var i = 0; i < j; i++)
            {
                shared[i, j] = TakeFiles.SharedThrough(s.Anim, s.Scene, cameras[i], cameras[j], fps, Math.Min(ends[i], ends[j]));
                if (shared[i, j] >= first) Console.Error.WriteLine($"[takes] {cameras[j]} shows what {cameras[i]} does through frame {shared[i, j]}");
            }

        var (baseCamera, baseExposure) = (s.Scene.Camera, s.Scene.Exposure);
        var rendered = new int[cameras.Count]; var reused = new int[cameras.Count]; var onDisk = new int[cameras.Count];
        var clock = Stopwatch.StartNew(); var renders = 0;
        for (var n = first; n < end; n++)
            for (var c = 0; c < cameras.Count; c++)
            {
                if (n >= ends[c]) continue;   // past this camera's take
                var file = TakeFiles.FramePath(outDir, cameras[c], n);
                if (TakeFiles.IsComplete(file) && (encodeOnly || records[c].Has(n))) { onDisk[c]++; continue; }
                if (encodeOnly) continue;   // the encode below names the missing frame
                var source = Enumerable.Range(0, c).Where(i => shared[i, c] >= n && records[i].Has(n) && TakeFiles.IsComplete(TakeFiles.FramePath(outDir, cameras[i], n))).Select(i => (int?)i).FirstOrDefault();
                if (source is { } i0)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.Copy(TakeFiles.FramePath(outDir, cameras[i0], n), file + ".tmp", overwrite: true);
                    File.Move(file + ".tmp", file, overwrite: true);
                    records[c].Add(n); records[c].Write(outDir, cameras[c]);
                    reused[c]++;
                    continue;
                }
                // each camera starts from the scene as it was opened: what an earlier camera's keys left in it must not show
                var frameSpan = FrameProfile.Span("frame"); var frameClock = Stopwatch.StartNew();
                s.Scene.Camera = baseCamera; s.Scene.Exposure = baseExposure;
                UseCamera(s, cameras[c]);
                var (bgra, fw, fh, _) = await FrameAsync(renderer, s, o, TakeFrames.FilmTime(maps[c], n, fps), w * ss, h * ss);
                using (FrameProfile.Span("png.downscale")) if (ss > 1) bgra = PngWriter.Downscale(bgra, fw, fh, ss);
                byte[] png;
                using (FrameProfile.Span("png.encode")) png = PngWriter.Encode(bgra, w, h);
                using (FrameProfile.Span("png.write+move")) WriteAtomically(file, png);
                records[c].Add(n); records[c].Write(outDir, cameras[c]);
                frameSpan.Dispose();
                if (FrameProfile.On) Console.Error.WriteLine($"[profile] frame {n} {cameras[c]}: {frameClock.Elapsed.TotalMilliseconds:0} ms");
                rendered[c]++;
                if (FrameProfile.On && renders == 0)
                {
                    // the first frame carries the run's one-off costs (the simulation up to here, the lake maps): shown apart
                    foreach (var (name, (ms, calls)) in FrameProfile.Report().OrderBy(kv => kv.Key))
                        Console.Error.WriteLine($"[profile first frame] {name,-48} {ms,10:0.0} ms {calls,10} calls");
                    FrameProfile.Reset();
                }
                if (++renders % 10 == 0)
                    Console.Error.WriteLine($"[takes] {renders} frames rendered ({clock.Elapsed.TotalSeconds / renders:0.00} s a frame); now frame {n} of {first}–{end - 1}, {cameras[c]}");
            }

        // a time-scaled take's frame-by-frame time map, beside its frames, encoded or not (the meter reads it)
        if (!encodeOnly)
            for (var c = 0; c < cameras.Count; c++)
                if (!maps[c].IsIdentity && ends[c] > 0) maps[c].WriteSidecar(Path.Combine(outDir, $"{cameras[c]}.timemap.json"), fps, 0, ends[c]);
        var films = new List<string>[cameras.Count];
        for (var c = 0; c < cameras.Count; c++) films[c] = [];
        if (encode)
        {
            // a take is whole or it is not made: every frame of every camera first
            for (var c = 0; c < cameras.Count; c++)
                for (var n = first; n < ends[c]; n++)
                    if (!TakeFiles.IsComplete(TakeFiles.FramePath(outDir, cameras[c], n)))
                        throw new CliException($"the take {cameras[c]} is missing frame {n} ({TakeFiles.FramePath(outDir, cameras[c], n)}), so nothing was encoded");
            var timecode = Timecode.Format(first / (double)fps, fps);
            for (var c = 0; c < cameras.Count; c++)
            {
                var pattern = Path.Combine(Path.GetFullPath(Path.Combine(outDir, cameras[c], "frames")).Replace("%", "%%"), "%06d.png");
                if (ends[c] <= first) continue;
                // a time-scale is marked in the film (a chapter, a comment) and beside it (the frame-by-frame time map)
                var chapters = maps[c].IsIdentity ? null : maps[c].Chapters(first / (double)fps).Where(x => x.End > 0 && x.Start < (ends[c] - first) / (double)fps).ToList();
                var comment = maps[c].IsIdentity ? null : $"{cameras[c]}: take time runs as film time except " + string.Join("; ", chapters!.Select(x => x.Title)) + $"; frame-by-frame map in {cameras[c]}.timemap.json";
                foreach (var (ext, codec) in new[] { ("mov", FilmCodec.ProRes), ("mp4", FilmCodec.H264) })
                {
                    try { FilmEncoder.EncodeSequence(pattern, first, ends[c] - first, fps, timecode, Path.Combine(outDir, $"{cameras[c]}.{ext}"), codec, ffmpeg, chapters, comment); }
                    catch (IOException e) { throw new CliException(e.Message); }
                    films[c].Add($"{cameras[c]}.{ext}");
                }
            }
        }
        if (FrameProfile.On && renders > 1)
            foreach (var (name, (ms, calls)) in FrameProfile.Report().OrderBy(kv => kv.Key))
                Console.Error.WriteLine($"[profile after the first] {name,-48} {ms / (renders - 1),10:0.0} ms a frame {calls / (double)(renders - 1),10:0.#} calls a frame");
        for (var c = 0; c < cameras.Count; c++)
            Console.WriteLine($"{cameras[c]}: {rendered[c]} rendered, {reused[c]} reused, {onDisk[c]} on disk" + (films[c].Count > 0 ? "; " + string.Join(", ", films[c]) : ""));
        return 0;
    }

    /// <summary>A take's frame count under its time map.</summary>
    static int TimeMapFrames(TimeMap m, double filmEnd, int fps) => TakeFrames.Count(m, filmEnd, fps);

    /// <summary>The project file's bytes, for the fingerprint.</summary>
    static byte[] ReadProjectBytes(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new CliException($"{path} could not be read: {e.Message}"); }
    }

    /// <summary>The render options a frame depends on, in a fixed form: size, rate, supersample and the scene's options (a
    /// loaded solve by its path, length and time, not its bytes).</summary>
    static string Fingerprinted(SceneOptions o, int fps, int w, int h, int ss)
    {
        static string N(double? v) => v is { } x ? x.ToString("R", CultureInfo.InvariantCulture) : "-";
        var solve = o.LoadSolve is { } f && new FileInfo(f) is { Exists: true } fi
            ? $"{Path.GetFullPath(f)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : "-";
        return string.Join(";", $"size={w}x{h}", $"fps={fps}", $"supersample={ss}", $"light-speed={N(o.LightSpeed)}", $"no-grid={o.NoGrid}",
            $"numerical={o.Numerical}", $"solve={o.Solve?.ToString() ?? "-"}", $"solve-span={N(o.SolveSpan)}", $"solver={o.Solver?.ToString() ?? "-"}",
            $"load-solve={solve}");
    }
}
