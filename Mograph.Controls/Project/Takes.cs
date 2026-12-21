using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Project;

/// <summary>
/// The files and the clock of per-camera takes: <c>&lt;out&gt;/&lt;camera&gt;/frames/000042.png</c>, one PNG per frame, where
/// frame n is always film time n/fps (so a chunk or a re-run lines up with any other), and which frames two cameras share.
/// </summary>
public static class Takes
{
    /// <summary>Where a camera's frame n is kept.</summary>
    public static string FramePath(string outDir, string camera, int n) =>
        Path.Combine(outDir, camera, "frames", n.ToString("D6", CultureInfo.InvariantCulture) + ".png");

    static readonly byte[] Iend = [0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82];

    /// <summary>The file exists and ends with the PNG's IEND chunk: a frame cut short by a crash or a full disk does not.</summary>
    public static bool IsComplete(string path)
    {
        try
        {
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (f.Length < Iend.Length) return false;
            f.Seek(-Iend.Length, SeekOrigin.End);
            var tail = new byte[Iend.Length];
            f.ReadExactly(tail);
            return tail.AsSpan().SequenceEqual(Iend);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    /// <summary>The frames of a take from <paramref name="from"/> to <paramref name="to"/> seconds: the first, and the one past the last.</summary>
    public static (int First, int End) FrameRange(double from, double to, int fps) =>
        ((int)Math.Ceiling(from * fps - 1e-9), (int)Math.Ceiling(to * fps - 1e-9));

    /// <summary>What a frame of a camera is made of: its pose at the renderer's three velocity samples (just before, at, and just after the
    /// frame's time) and its exposure.</summary>
    public readonly record struct CameraState(KerrCamera Before, KerrCamera At, KerrCamera After, double Exposure);

    /// <summary>
    /// A camera's state at film time <paramref name="t"/>, from the animation alone: an unkeyed named camera is its own rest pose
    /// (its own pose, which is what a take shows, not the scene's camera).
    /// </summary>
    public static CameraState StateOf(SceneAnimation a, IRenderScene s, string camera, double t)
    {
        const double e = 1.0 / 240;
        // before film time 0 (Ruling O2) the pose just before; from 0 as it always was
        return new CameraState(a.CameraAt(camera, t < 0 ? t - e : Math.Max(0, t - e), s.Camera), a.CameraAt(camera, t, s.Camera), a.CameraAt(camera, t + e, s.Camera),
            a.ExposureAt(camera, t, s.Exposure));
    }

    /// <summary>The last frame n &lt; <paramref name="end"/> up to which the two cameras' states are equal at every frame 0..n (so
    /// frame n of one is frame n of the other): the same film time through their time maps, and the same pose and exposure
    /// there; −1 when they differ at frame 0.</summary>
    public static int SharedThrough(SceneAnimation a, IRenderScene s, string c1, string c2, int fps, int end)
    {
        // two cameras on different bodies cross a wormhole by their own bodies' maps: equal poses are not equal frames
        if (a.AttachedTo(c1) != a.AttachedTo(c2)) return -1;
        // frame n is take time n/fps, film time through each camera's time map: they share it only at one film time
        TimeMap m1 = a.TimeMapOf(c1), m2 = a.TimeMapOf(c2);
        for (var n = 0; n < end; n++)
        {
            double t1 = TakeFrames.FilmTime(m1, n, fps), t2 = TakeFrames.FilmTime(m2, n, fps);
            if (t1 != t2 || StateOf(a, s, c1, t1) != StateOf(a, s, c2, t2)) return n - 1;
        }
        return end - 1;
    }
}

/// <summary>What a takes folder was made at, kept in <c>takes.json</c>: frames of another size or rate must not join it.</summary>
public sealed record TakesManifest(int Fps, int Width, int Height, int Supersample)
{
    const string FormatName = "mograph-takes/1";

    public static string PathIn(string outDir) => Path.Combine(outDir, "takes.json");

    /// <summary>The folder's manifest, or null when it has none.</summary>
    public static TakesManifest? Read(string outDir)
    {
        var path = PathIn(outDir);
        if (!File.Exists(path)) return null;
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if ((string?)root?["format"] != FormatName) throw new InvalidDataException($"{path} is not a {FormatName} file");
            return new TakesManifest((int)root["fps"]!, (int)root["width"]!, (int)root["height"]!, (int)root["supersample"]!);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            throw new InvalidDataException($"{path} could not be read: {e.Message}", e);
        }
    }

    /// <summary>Write it to the folder (made if need be), whole or not at all.</summary>
    public void Write(string outDir)
    {
        Directory.CreateDirectory(outDir);
        var json = new JsonObject { ["format"] = FormatName, ["fps"] = Fps, ["width"] = Width, ["height"] = Height, ["supersample"] = Supersample };
        var path = PathIn(outDir);
        File.WriteAllText(path + ".tmp", json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}

/// <summary>
/// What a frame is made from: the project file's bytes, the renderer's build (each assembly's MVID, which a deterministic build
/// changes with its code, and every embedded resource's bytes, the Metal shader sources among them) and the render options.
/// Two frames with one fingerprint are the same picture; a frame made under another is stale.
/// </summary>
public static class TakeFingerprint
{
    /// <param name="project">The project file's bytes.</param>
    /// <param name="options">The render options, in any fixed form (size, rate, supersample and the scene's options).</param>
    /// <param name="build">Assemblies beyond Mograph.Controls whose code makes the picture (the CLI's own).</param>
    public static string Of(ReadOnlySpan<byte> project, string options, params Assembly[] build)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string line) => h.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
        Add("project " + Convert.ToHexString(SHA256.HashData(project)));
        foreach (var a in build.Prepend(typeof(TakeFingerprint).Assembly).Distinct().OrderBy(a => a.FullName, StringComparer.Ordinal))
        {
            Add("build " + a.GetName().Name + " " + a.ManifestModule.ModuleVersionId.ToString("N"));
            foreach (var name in a.GetManifestResourceNames().Order(StringComparer.Ordinal))
            {
                using var r = a.GetManifestResourceStream(name);
                if (r is not null) Add("resource " + name + " " + Convert.ToHexString(SHA256.HashData(r)));
            }
        }
        Add("options " + options);
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }
}

/// <summary>
/// Which of a camera's frames were made under a fingerprint, kept in <c>&lt;out&gt;/&lt;camera&gt;/take.json</c>. A frame on disk
/// that the record does not list (a folder from before fingerprints, or a run of another project, build or options) is stale.
/// </summary>
public sealed class TakeRecord
{
    const string FormatName = "mograph-take/1";
    readonly SortedSet<int> _frames;

    TakeRecord(string fingerprint, SortedSet<int> frames) { Fingerprint = fingerprint; _frames = frames; }

    public string Fingerprint { get; }

    public static string PathIn(string outDir, string camera) => Path.Combine(outDir, camera, "take.json");

    /// <summary>The camera's record for <paramref name="fingerprint"/>: the frames its file lists when it was written under
    /// the same fingerprint, none otherwise (no file, another fingerprint, or a file that can't be read).</summary>
    public static TakeRecord Read(string outDir, string camera, string fingerprint)
    {
        var frames = new SortedSet<int>();
        try
        {
            if (JsonNode.Parse(File.ReadAllText(PathIn(outDir, camera))) is JsonObject root && (string?)root["format"] == FormatName
                && (string?)root["fingerprint"] == fingerprint && root["frames"] is JsonArray ranges)
                foreach (var r in ranges)
                    for (int n = (int)r![0]!, e = (int)r[1]!; n <= e; n++) frames.Add(n);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                                       or FormatException or NullReferenceException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            frames.Clear();   // unreadable: every frame is stale, which costs a render and never a wrong frame
        }
        return new TakeRecord(fingerprint, frames);
    }

    /// <summary>Frame n is on the record: made under this fingerprint.</summary>
    public bool Has(int n) => _frames.Contains(n);

    public void Add(int n) => _frames.Add(n);

    /// <summary>Write it beside the camera's frames, whole or not at all, the frames as inclusive ranges.</summary>
    public void Write(string outDir, string camera)
    {
        var ranges = new JsonArray();
        int? start = null, last = null;
        foreach (var n in _frames)
        {
            if (last is { } l && n == l + 1) { last = n; continue; }
            if (start is { } s0) ranges.Add(new JsonArray(s0, last!.Value));
            start = last = n;
        }
        if (start is { } s1) ranges.Add(new JsonArray(s1, last!.Value));
        var json = new JsonObject { ["format"] = FormatName, ["fingerprint"] = Fingerprint, ["frames"] = ranges };
        var path = PathIn(outDir, camera);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", json.ToJsonString());
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
