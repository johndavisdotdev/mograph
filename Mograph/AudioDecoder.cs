using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Mograph;

/// <summary>A decoded soundtrack: waveform peaks (0..1, about 20 per second) plus what was read and how.</summary>
/// <summary>A decoded soundtrack: waveform peaks for the timeline and, where the decoder keeps them, the samples to play
/// (interleaved 32-bit float, at most two channels, <see cref="PlayChannels"/> of them).</summary>
public sealed record DecodedAudio(float[] Peaks, double Seconds, long Frames, double SampleRate, int Channels, string Decoder, float[]? Samples = null, int PlayChannels = 0);

/// <summary>
/// Decodes soundtrack files to waveform peaks with macOS's own decoders (AudioToolbox ExtAudioFile, read as float PCM).
/// When AudioToolbox cannot open a file, a locally installed ffmpeg (if any) converts it to a temporary WAV first.
/// No third-party packages: wav, aif/aiff, mp3, m4a, aac and Ogg/Opus all open with AudioToolbox on current macOS.
/// </summary>
public static class AudioDecoder
{
    /// <summary>The extensions the soundtrack loader accepts (compared case-insensitively).</summary>
    public static readonly IReadOnlyList<string> Extensions = [".wav", ".mp3", ".aif", ".aiff", ".m4a", ".opus", ".aac", ".ogg"];

    /// <summary>File-picker patterns for <see cref="Extensions"/>, lower- and upper-case for pickers that match literally.</summary>
    public static IReadOnlyList<string> Patterns =>
        [.. Extensions.Select(e => "*" + e), .. Extensions.Select(e => "*" + e.ToUpperInvariant())];

    public static string ExtensionList => string.Join(", ", Extensions);

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    const int PeaksPerSecond = 20;

    /// <summary>Decode a soundtrack file. Throws <see cref="NotSupportedException"/> for an extension it does not accept,
    /// and <see cref="InvalidDataException"/> when no decoder here can read the file.</summary>
    public static DecodedAudio Decode(string path)
    {
        if (!IsSupported(path))
            throw new NotSupportedException($"{Path.GetFileName(path)} is not a supported audio file (use {ExtensionList}).");
        if (!File.Exists(path)) throw new FileNotFoundException("The audio file does not exist.", path);

        string? atError = null;
        if (OperatingSystem.IsMacOS())
        {
            try { return DecodeWithAudioToolbox(path, "AudioToolbox"); }
            catch (Exception ex) when (ex is InvalidDataException or DllNotFoundException or EntryPointNotFoundException) { atError = ex.Message; }
        }
        else if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            // no AudioToolbox off macOS: the built-in PCM WAV reader still works
            try
            {
                using var fs = File.OpenRead(path);
                var (peaks, seconds) = FilmProject.ReadWavPeaks(fs);
                return new DecodedAudio(peaks, seconds, 0, 0, 0, "WAV reader");
            }
            catch (InvalidDataException ex) { atError = ex.Message; }
        }

        if (FindFfmpeg() is { } ffmpeg) return DecodeWithFfmpeg(ffmpeg, path, atError);

        var ext = Path.GetExtension(path).ToLowerInvariant();
        throw new InvalidDataException(ext is ".ogg" or ".opus"
            ? $"This Mac cannot decode {Path.GetFileName(path)}: AudioToolbox could not open the Ogg/Opus stream ({atError}) and ffmpeg is not installed, so {ext} is unsupported here."
            : $"Could not decode {Path.GetFileName(path)}: {atError ?? "no decoder available"}.");
    }

    // ── ffmpeg fallback ─────────────────────────────────────────────────────
    static DecodedAudio DecodeWithFfmpeg(string ffmpeg, string path, string? atError)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"mograph-audio-{Guid.NewGuid():N}.wav");
        try
        {
            var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-nostdin", "-hide_banner", "-v", "error", "-y", "-i", path, "-vn", "-c:a", "pcm_f32le", "-f", "wav", temp })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi) ?? throw new InvalidDataException("Could not start ffmpeg.");
            var stderr = p.StandardError.ReadToEndAsync();
            p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(TimeSpan.FromMinutes(2))) { try { p.Kill(true); } catch { } throw new InvalidDataException("ffmpeg took too long to decode the file."); }
            if (p.ExitCode != 0 || !File.Exists(temp))
                throw new InvalidDataException($"Neither AudioToolbox ({atError ?? "unavailable"}) nor ffmpeg ({LastLine(stderr.Result)}) could decode {Path.GetFileName(path)}.");
            if (OperatingSystem.IsMacOS()) return DecodeWithAudioToolbox(temp, "ffmpeg → AudioToolbox");
            using var fs = File.OpenRead(temp);
            var (peaks, seconds) = FilmProject.ReadWavPeaks(fs);
            return new DecodedAudio(peaks, seconds, 0, 0, 0, "ffmpeg → WAV reader");
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "no output";

    /// <summary>A local ffmpeg; GUI apps on macOS do not inherit the shell PATH, so the usual install folders are checked too.</summary>
    static string? FindFfmpeg()
    {
        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"]);
        return dirs.Select(d => Path.Combine(d, "ffmpeg")).FirstOrDefault(File.Exists);
    }

    // ── AudioToolbox ────────────────────────────────────────────────────────
    static DecodedAudio DecodeWithAudioToolbox(string path, string decoder)
    {
        var bytes = Encoding.UTF8.GetBytes(path);
        var url = CF.CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, bytes, bytes.Length, false);
        if (url == IntPtr.Zero) throw new InvalidDataException("Could not make a URL for the file.");
        IntPtr file;
        int status;
        try { status = AT.ExtAudioFileOpenURL(url, out file); }
        finally { CF.CFRelease(url); }
        if (status != 0 || file == IntPtr.Zero) throw new InvalidDataException($"AudioToolbox could not open the file ({OSStatus(status)}).");
        try
        {
            var fileFormat = new AT.AudioStreamBasicDescription();
            var size = (uint)Marshal.SizeOf<AT.AudioStreamBasicDescription>();
            Check(AT.ExtAudioFileGetProperty(file, AT.FileDataFormat, ref size, ref fileFormat), "read the file format");
            var channels = (int)Math.Max(1, fileFormat.ChannelsPerFrame);
            var rate = fileFormat.SampleRate > 0 ? fileFormat.SampleRate : 44100;

            // ask for interleaved 32-bit float at the file's own rate and channel count
            var client = new AT.AudioStreamBasicDescription
            {
                SampleRate = rate, FormatID = AT.LinearPCM, FormatFlags = AT.FlagIsFloat | AT.FlagIsPacked,
                BytesPerPacket = (uint)(4 * channels), FramesPerPacket = 1, BytesPerFrame = (uint)(4 * channels),
                ChannelsPerFrame = (uint)channels, BitsPerChannel = 32,
            };
            Check(AT.ExtAudioFileSetProperty(file, AT.ClientDataFormat, (uint)Marshal.SizeOf<AT.AudioStreamBasicDescription>(), ref client), "set float PCM output");

            var per = Math.Max(1, (int)Math.Round(rate / PeaksPerSecond));
            var peaks = new List<float>();
            float current = 0; var inBucket = 0; long frames = 0;
            const int Chunk = 32768;
            var buffer = new float[Chunk * channels];
            var keep = Math.Min(2, channels);                    // playback keeps at most stereo
            var samples = new List<float>((int)Math.Min(int.MaxValue / 2, rate * keep * 240));
            var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
            try
            {
                while (true)
                {
                    var list = new AT.AudioBufferList
                    {
                        NumberBuffers = 1, NumberChannels = (uint)channels,
                        DataByteSize = (uint)(buffer.Length * sizeof(float)), Data = handle.AddrOfPinnedObject(),
                    };
                    uint n = Chunk;
                    Check(AT.ExtAudioFileRead(file, ref n, ref list), "decode audio");
                    if (n == 0) break;
                    for (var f = 0; f < n; f++)
                    {
                        var o = f * channels;
                        for (var c = 0; c < channels; c++) current = Math.Max(current, Math.Abs(buffer[o + c]));
                        for (var c = 0; c < keep; c++) samples.Add(buffer[o + c]);
                        if (++inBucket == per) { peaks.Add(current); current = 0; inBucket = 0; }
                    }
                    frames += n;
                }
            }
            finally { handle.Free(); }
            if (inBucket > 0) peaks.Add(current);
            if (frames == 0) throw new InvalidDataException("The file has no audio frames.");

            var arr = peaks.ToArray();
            var max = Math.Max(1e-6f, arr.Max());
            for (var i = 0; i < arr.Length; i++) arr[i] /= max;
            return new DecodedAudio(arr, frames / rate, frames, rate, channels, decoder, samples.ToArray(), keep);
        }
        finally { AT.ExtAudioFileDispose(file); }
    }

    static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidDataException($"AudioToolbox could not {what} ({OSStatus(status)}).");
    }

    /// <summary>OSStatus codes are often four printable characters ('typ?', 'fmt?').</summary>
    static string OSStatus(int s)
    {
        var b = BitConverter.GetBytes(s); Array.Reverse(b);
        return b.All(c => c is >= 32 and < 127) ? $"'{Encoding.ASCII.GetString(b)}'" : s.ToString();
    }

    static class CF
    {
        const string Lib = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
        [DllImport(Lib)] public static extern IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] buffer, nint length, [MarshalAs(UnmanagedType.U1)] bool isDirectory);
        [DllImport(Lib)] public static extern void CFRelease(IntPtr cf);
    }

    static class AT
    {
        const string Lib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
        static uint FourCC(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);
        public static readonly uint FileDataFormat = FourCC("ffmt");
        public static readonly uint ClientDataFormat = FourCC("cfmt");
        public static readonly uint LinearPCM = FourCC("lpcm");
        public const uint FlagIsFloat = 1, FlagIsPacked = 8;

        [StructLayout(LayoutKind.Sequential)]
        public struct AudioStreamBasicDescription
        {
            public double SampleRate;
            public uint FormatID, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
        }

        /// <summary>An AudioBufferList with one AudioBuffer; the buffer is 8-byte aligned, hence the padding after the count.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct AudioBufferList
        {
            public uint NumberBuffers;
            public uint Padding;
            public uint NumberChannels, DataByteSize;
            public IntPtr Data;
        }

        [DllImport(Lib)] public static extern int ExtAudioFileOpenURL(IntPtr url, out IntPtr file);
        [DllImport(Lib)] public static extern int ExtAudioFileGetProperty(IntPtr file, uint id, ref uint size, ref AudioStreamBasicDescription data);
        [DllImport(Lib)] public static extern int ExtAudioFileSetProperty(IntPtr file, uint id, uint size, ref AudioStreamBasicDescription data);
        [DllImport(Lib)] public static extern int ExtAudioFileRead(IntPtr file, ref uint frames, ref AudioBufferList data);
        [DllImport(Lib)] public static extern int ExtAudioFileDispose(IntPtr file);
    }
}
