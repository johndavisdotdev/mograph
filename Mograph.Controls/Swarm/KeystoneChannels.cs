using System.Text.Json.Nodes;

namespace Mograph.Controls.Swarm;

/// <summary>The Keystone rig's six channels at one clip time: charge, burn, pulse, rcs and heat (0..1), and the pulse
/// shell's radius in metres (the file's 0..1 is 0..46 m).</summary>
public readonly record struct ChannelState(double Charge, double Burn, double Pulse, double Rcs, double Heat, double Shell,
    double E0 = 0, double E1 = 0, double E2 = 0, double E3 = 0, double E4 = 0, double E5 = 0, double E6 = 0, double E7 = 0,
    double E8 = 0, double E9 = 0, double E10 = 0, double E11 = 0)
{
    /// <summary>An extra channel (the asset's own, after the six; up to eight, in the file's order).</summary>
    public double Extra(int i) => i switch { 0 => E0, 1 => E1, 2 => E2, 3 => E3, 4 => E4, 5 => E5, 6 => E6, 7 => E7, 8 => E8, 9 => E9, 10 => E10, 11 => E11, _ => 0 };
}

/// <summary>A nozzle or emitter from the channels file's <c>sockets</c> (Keystone v2 contract): its joint, place and axis in
/// joint space at bind (metres, glTF axes), kind (main, pod, rcs, emitter) and radius (m).</summary>
public sealed record SocketSpec(string Name, string Joint, System.Numerics.Vector3 Local, System.Numerics.Vector3 Axis, string Kind, double RadiusM,
    string Channel = "burn", string ChannelT = "");

/// <summary>
/// keystone_channels.json: per clip, the rig's custom properties sampled at 30 fps (glTF carries only joint TRS, so the
/// materials' and the effects' drive travels here). Sampled linearly; a looped clip wraps, one that does not loop holds
/// its first and last frames.
/// </summary>
public sealed class KeystoneChannels
{
    /// <summary>The pulse shell's largest radius (m): the asset's <c>shell</c> 1.0.</summary>
    public const double ShellMetres = 46;

    sealed record Clip(double Duration, bool Loop, double Fps, double[][] Ch);   // Ch: [channel][frame]: the six, then the extras
    /// <summary>The pulse shell's largest radius here (m): <see cref="ShellMetres"/> for v1; the asset sets it to its size.</summary>
    public double ShellMax { get; set; } = ShellMetres;
    /// <summary>The asset's own channels beyond the six (up to four), in the file's order.</summary>
    public IReadOnlyList<string> ExtraNames { get; private set; } = [];
    /// <summary>The sockets the file lists (empty: none; v1 finds its nozzles by joint name).</summary>
    public IReadOnlyList<SocketSpec> Sockets { get; private set; } = [];
    readonly Dictionary<string, Clip> _clips = [];
    static readonly string[] Names = ["charge", "burn", "pulse", "rcs", "heat", "shell"];

    public static KeystoneChannels Load(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        var fps = (double?)root["fps"] ?? 30;
        var k = new KeystoneChannels();
        k.ShellMax = (double?)root["shell_m"] ?? (double?)root["shell_metres"] ?? k.ShellMax;
        var extras = new List<string>();
        foreach (var (_, node) in (JsonObject)root["clips"]!)
            foreach (var (cn, _) in (JsonObject)node!["channels"]!)
                if (!Names.Contains(cn) && !extras.Contains(cn) && extras.Count < 12) extras.Add(cn);
        k.ExtraNames = extras;
        if (root["sockets"] is JsonArray socks)
        {
            static System.Numerics.Vector3 V(JsonNode? n) => n is JsonArray a ? new((float)a[0]!, (float)a[1]!, (float)a[2]!) : default;
            k.Sockets = [.. socks.Select(x => new SocketSpec((string?)x!["name"] ?? "", (string)x["joint"]!, V(x["local"]), V(x["axis"]), (string?)x["kind"] ?? "main", (double?)x["radius_m"] ?? .6, (string?)x["channel"] ?? "burn", (string?)x["channel_t"] ?? ""))];
        }
        foreach (var (name, node) in (JsonObject)root["clips"]!)
        {
            var chans = node!["channels"]!;
            var len = (chans["charge"] as JsonArray)?.Count ?? 1;
            var ch = Names.Select(n => (chans[n] as JsonArray ?? throw new InvalidDataException($"clip {name} has no channel {n}")).Select(v => (double)v!).ToArray())
                .Concat(extras.Select(n => chans[n] is JsonArray a ? a.Select(v => (double)v!).ToArray() : new double[len])).ToArray();
            k._clips[name] = new Clip((double)node["duration"]!, (bool?)node["loop"] ?? false, fps, ch);
        }
        return k;
    }

    public IEnumerable<string> Clips => _clips.Keys;
    public double Duration(string clip) => Get(clip).Duration;
    public bool Loops(string clip) => Get(clip).Loop;

    Clip Get(string clip) => _clips.TryGetValue(clip, out var c) ? c : throw new ArgumentException($"no clip “{clip}”; the clips are {string.Join(", ", _clips.Keys)}", nameof(clip));

    public ChannelState At(string clip, double clipTime)
    {
        var c = Get(clip);
        var n = c.Ch[0].Length;
        double f;
        if (c.Loop)
        {
            // a loop's last sample is its first again (frame n − 1 = duration): wrap on the duration
            var t = clipTime % c.Duration; if (t < 0) t += c.Duration;
            f = t * c.Fps;
        }
        else f = Math.Clamp(clipTime, 0, c.Duration) * c.Fps;
        var i = Math.Clamp((int)Math.Floor(f), 0, n - 1); var j = Math.Min(i + 1, n - 1); var w = Math.Clamp(f - i, 0, 1);
        double S(int ch) => c.Ch[ch][i] + (c.Ch[ch][j] - c.Ch[ch][i]) * w;
        var ne = c.Ch.Length - 6;
        return new ChannelState(S(0), S(1), S(2), S(3), S(4), S(5) * ShellMax, ne > 0 ? S(6) : 0, ne > 1 ? S(7) : 0, ne > 2 ? S(8) : 0, ne > 3 ? S(9) : 0,
            ne > 4 ? S(10) : 0, ne > 5 ? S(11) : 0, ne > 6 ? S(12) : 0, ne > 7 ? S(13) : 0, ne > 8 ? S(14) : 0, ne > 9 ? S(15) : 0, ne > 10 ? S(16) : 0, ne > 11 ? S(17) : 0);
    }
}
