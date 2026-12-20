using System.Globalization;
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
        return new CameraState(a.CameraAt(camera, Math.Max(0, t - e), s.Camera), a.CameraAt(camera, t, s.Camera), a.CameraAt(camera, t + e, s.Camera),
            a.ExposureAt(camera, t, s.Exposure));
    }

    /// <summary>The last frame n &lt; <paramref name="end"/> up to which the two cameras' states are equal at every frame 0..n (so
    /// frame n of one is frame n of the other); −1 when they differ at frame 0.</summary>
    public static int SharedThrough(SceneAnimation a, IRenderScene s, string c1, string c2, int fps, int end)
    {
        // two cameras on different bodies cross a wormhole by their own bodies' maps: equal poses are not equal frames
        if (a.AttachedTo(c1) != a.AttachedTo(c2)) return -1;
        for (var n = 0; n < end; n++)
        {
            var t = n / (double)fps;
            if (StateOf(a, s, c1, t) != StateOf(a, s, c2, t)) return n - 1;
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
