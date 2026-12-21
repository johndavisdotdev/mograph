using System.Text.Json.Nodes;

namespace Mograph.Controls.Swarm;

/// <summary>The Keystone rig's six channels at one clip time: charge, burn, pulse, rcs and heat (0..1), and the pulse
/// shell's radius in metres (the file's 0..1 is 0..46 m).</summary>
public readonly record struct ChannelState(double Charge, double Burn, double Pulse, double Rcs, double Heat, double Shell);

/// <summary>
/// keystone_channels.json: per clip, the rig's custom properties sampled at 30 fps (glTF carries only joint TRS, so the
/// materials' and the effects' drive travels here). Sampled linearly; a looped clip wraps, one that does not loop holds
/// its first and last frames.
/// </summary>
public sealed class KeystoneChannels
{
    /// <summary>The pulse shell's largest radius (m): the asset's <c>shell</c> 1.0.</summary>
    public const double ShellMetres = 46;

    sealed record Clip(double Duration, bool Loop, double Fps, double[][] Ch);   // Ch: [channel][frame]
    readonly Dictionary<string, Clip> _clips = [];
    static readonly string[] Names = ["charge", "burn", "pulse", "rcs", "heat", "shell"];

    public static KeystoneChannels Load(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        var fps = (double?)root["fps"] ?? 30;
        var k = new KeystoneChannels();
        foreach (var (name, node) in (JsonObject)root["clips"]!)
        {
            var chans = node!["channels"]!;
            var ch = Names.Select(n => (chans[n] as JsonArray ?? throw new InvalidDataException($"clip {name} has no channel {n}")).Select(v => (double)v!).ToArray()).ToArray();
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
        return new ChannelState(S(0), S(1), S(2), S(3), S(4), S(5) * ShellMetres);
    }
}
