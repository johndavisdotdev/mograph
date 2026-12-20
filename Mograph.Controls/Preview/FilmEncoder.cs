using System.Diagnostics;
using System.Globalization;

namespace Mograph.Controls.Preview;

/// <summary>
/// Writes a film: raw frames are piped to ffmpeg, which scales them to the film's size and encodes H.264. The frames
/// come as the preview renders them (BGRA, at its own pixel size); if their shape is not the film's they are scaled
/// to cover it and the overhang is cropped, so nothing is stretched.
/// </summary>
/// <summary>What a film is encoded as: H.264 (an .mp4) or Apple ProRes 422 HQ (a .mov).</summary>
public enum FilmCodec { H264, ProRes }

public sealed class FilmEncoder : IDisposable
{
    /// <summary>ffmpeg's arguments for frames of sourceWidth × sourceHeight (BGRA) arriving on standard input.</summary>
    public static string FfmpegArguments(int sourceWidth, int sourceHeight, int width, int height, int fps, string output, FilmCodec codec = FilmCodec.H264)
    {
        var fit = sourceWidth == width && sourceHeight == height ? "" :
            $" -vf \"scale={width}:{height}:force_original_aspect_ratio=increase:flags=lanczos,crop={width}:{height}\"";
        return string.Create(CultureInfo.InvariantCulture,
            $"-y -loglevel error -f rawvideo -pix_fmt bgra -s {sourceWidth}x{sourceHeight} -r {fps} -i -{fit} {CodecPart(codec)} \"{output}\"");
    }

    /// <summary>The encoder's options: ProRes 422 HQ, 10-bit 4:2:2 (for editing; no size limit short of 8K-class frames,
    /// where H.264's levels end), or H.264.</summary>
    static string CodecPart(FilmCodec codec) => codec == FilmCodec.ProRes
        ? "-c:v prores_ks -profile:v 3 -vendor apl0 -pix_fmt yuv422p10le"
        : "-c:v libx264 -pix_fmt yuv420p -crf 16 -movflags +faststart";

    /// <summary>ffmpeg's arguments for a take: <paramref name="frames"/> numbered PNGs from <paramref name="startNumber"/> (the
    /// <paramref name="pattern"/> is a printf-style path such as <c>f/%06d.png</c>) as a film that starts at <paramref name="timecode"/>.</summary>
    public static string SequenceArguments(string pattern, int startNumber, int frames, int fps, string timecode, string output, FilmCodec codec) =>
        string.Create(CultureInfo.InvariantCulture,
            $"-y -loglevel error -framerate {fps} -start_number {startNumber} -i \"{pattern}\" -frames:v {frames} -timecode {timecode} {CodecPart(codec)} \"{output}\"");

    /// <summary>Encode a numbered PNG sequence as a take with a timecode track. It is written beside <paramref name="output"/> as
    /// <c>.partial</c> and moved into place when ffmpeg is done; if ffmpeg fails nothing is left and an <see cref="IOException"/> carries what it said.</summary>
    public static void EncodeSequence(string pattern, int startNumber, int frames, int fps, string timecode, string output, FilmCodec codec, string? ffmpeg = null)
    {
        var partial = output + ".partial" + Path.GetExtension(output);
        File.Delete(partial);
        var psi = new ProcessStartInfo(FindFfmpeg(ffmpeg), SequenceArguments(pattern, startNumber, frames, fps, timecode, partial, codec))
        { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi) ?? throw new IOException("ffmpeg did not start.");
        var said = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        var errors = said.GetAwaiter().GetResult().Trim();
        if (p.ExitCode != 0 || !File.Exists(partial))
        {
            File.Delete(partial);
            throw new IOException($"ffmpeg could not encode {output} (exit code {p.ExitCode}): {errors}");
        }
        File.Move(partial, output, overwrite: true);
    }

    /// <summary>The codec a --codec argument names: h264 (also when none is given) or prores.</summary>
    public static FilmCodec ParseCodec(string? name) => name?.ToLowerInvariant() switch
    {
        null or "h264" => FilmCodec.H264,
        "prores" => FilmCodec.ProRes,
        _ => throw new ArgumentException($"unknown codec '{name}': h264 or prores", nameof(name)),
    };

    /// <summary>Where ffmpeg is: the path given, else the PATH, else the usual install places.</summary>
    public static string FindFfmpeg(string? path = null)
    {
        if (path is not null) return File.Exists(path) ? path : throw new FileNotFoundException($"ffmpeg was not found at {path}.", path);
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"]);
        foreach (var d in dirs)
        {
            var p = Path.Combine(d, OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");
            if (File.Exists(p)) return p;
        }
        throw new FileNotFoundException("ffmpeg was not found (it encodes the film): install it, for example with `brew install ffmpeg`.", "ffmpeg");
    }

    readonly Process _p; readonly Stream _in; readonly int _bytes; readonly Task<string> _errors;
    public int Frames { get; private set; }

    public FilmEncoder(int sourceWidth, int sourceHeight, int width, int height, int fps, string output, string? ffmpeg = null, FilmCodec codec = FilmCodec.H264)
    {
        _bytes = sourceWidth * sourceHeight * 4;
        _p = Process.Start(new ProcessStartInfo(FindFfmpeg(ffmpeg), FfmpegArguments(sourceWidth, sourceHeight, width, height, fps, output, codec))
        { RedirectStandardInput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })
            ?? throw new InvalidOperationException("ffmpeg did not start.");
        _in = _p.StandardInput.BaseStream;
        _errors = _p.StandardError.ReadToEndAsync();
    }

    /// <summary>Add one frame (BGRA, source size).</summary>
    public void Write(byte[] bgra)
    {
        if (bgra.Length != _bytes) throw new ArgumentException($"A frame of {bgra.Length} bytes was given; the film's frames are {_bytes}.");
        try { _in.Write(bgra, 0, bgra.Length); }
        catch (IOException) { throw new InvalidOperationException("ffmpeg stopped: " + Finish()); }
        Frames++;
    }

    /// <summary>Close the film; returns what ffmpeg complained of ("" when nothing).</summary>
    public string Finish()
    {
        try { _in.Close(); } catch (IOException) { }
        _p.WaitForExit();
        var said = _errors.GetAwaiter().GetResult().Trim();
        return _p.ExitCode == 0 ? said : $"exit code {_p.ExitCode}. {said}";
    }

    public void Dispose() { if (!_p.HasExited) { try { _in.Close(); } catch (IOException) { } _p.WaitForExit(5000); } _p.Dispose(); }
}
