using System.Numerics;
using Mograph.Controls.Swarm;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// The Keystone craft (RHI-2146's asset, G15): 43 rigid parts, each skinned 1.0 to one joint, posed per clip in craft
/// space (metres, z = nose), and the rig's six channels sampled from keystone_channels.json.
/// </summary>
public class KeystoneAssetTests
{
    internal static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Movies", "Mograph", "gargantua", "assets", "keystone");
    static readonly Lazy<KeystoneAsset> Shared = new(() => KeystoneAsset.Load(Path.Combine(Dir, "keystone.glb"), Path.Combine(Dir, "keystone_channels.json")));
    internal static KeystoneAsset Asset => Shared.Value;
    static KeystoneChannels Ch => Asset.Channels;

    [Fact]
    public void Load_Has43RigidParts_And4Clips()
    {
        Assert.Equal(43, Asset.Parts.Count);
        Assert.Equal(380_470, Asset.Parts.Sum(p => p.Indices.Length / 3));
        Assert.Equal(new[] { "KS_brace_charge_pulse", "KS_escape_burn", "KS_flameout", "KS_idle" }, Asset.Clips.Order());
        Assert.All(Asset.Parts, p => Assert.Equal(p.Indices.Length / 3, p.TriMaterial.Length));
        Assert.Equal(5, Asset.Nozzles.Count);   // the main engine and four arm pods
    }

    [Fact]
    public void Span_Is12To14Metres()
    {
        // the pods' tips across the arms, braced (brace t = 3 s): the craft's widest reach without the radiators
        var pose = Asset.PartPose("KS_brace_charge_pulse", 3.0);
        var pods = Asset.Nozzles.Skip(1).Select(s => Vector3.Transform(s.Local, pose[Asset.PartOfJoint(s.Joint)])).ToArray();
        var span = 0f;
        foreach (var a in pods) foreach (var b in pods) span = MathF.Max(span, Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y)));
        Assert.InRange(span, 12f, 14f);
    }

    [Fact]
    public void PartPose_AtBind_IsIdentity()
    {
        var pose = Asset.RestPose();
        foreach (var m in pose)
        {
            Assert.InRange(MathF.Abs(m.M11 - 1) + MathF.Abs(m.M22 - 1) + MathF.Abs(m.M33 - 1) + MathF.Abs(m.M44 - 1), 0, 4e-5f);
            Assert.InRange(MathF.Abs(m.M12) + MathF.Abs(m.M13) + MathF.Abs(m.M21) + MathF.Abs(m.M23) + MathF.Abs(m.M31) + MathF.Abs(m.M32), 0, 6e-5f);
            Assert.InRange(MathF.Abs(m.M41) + MathF.Abs(m.M42) + MathF.Abs(m.M43), 0, 1e-4f);
        }
    }

    [Fact]
    public void CraftSpace_NoseIsPlusZ_EngineAft()
    {
        // the main nozzle is aft (z < 0) and fires aft; the coil and plates are fore
        var main = Asset.Nozzles[0];
        Assert.True(main.Local.Z < -3, $"main nozzle at z = {main.Local.Z}");
        Assert.True(main.Axis.Z < -.99f, $"main nozzle axis {main.Axis}");
        var lo = Asset.Parts.SelectMany(p => p.Pos).Min(p => p.Z); var hi = Asset.Parts.SelectMany(p => p.Pos).Max(p => p.Z);
        Assert.InRange(hi - lo, 10f, 12f);
    }

    [Fact]
    public void Channels_MatchReportEvents()
    {
        const string b = "KS_brace_charge_pulse";
        Assert.True(Ch.At(b, 0.9).Burn < .05);
        Assert.True(Ch.At(b, 2.0).Burn > .5);
        double best = -1, at = 0;
        for (var t = 0.0; t <= 6.0; t += 1.0 / 240) { var p = Ch.At(b, t).Pulse; if (p > best) { best = p; at = t; } }
        Assert.InRange(at, 4.4, 4.6);
        for (var t = 0.0; t <= 6.0; t += 1.0 / 60) Assert.InRange(Ch.At(b, t).Shell, 0, 46);
        Assert.True(Ch.At(b, 5.5).Shell > 40, "the shell reaches ~46 m by 5.5 s");
        Assert.Equal(6.0, Ch.Duration(b), 6);
        Assert.False(Ch.Loops(b));
    }

    [Fact]
    public void Channels_LoopedClipWraps()
    {
        Assert.True(Ch.Loops("KS_idle"));
        Assert.Equal(Ch.At("KS_idle", 0.5), Ch.At("KS_idle", 4.0 + 0.5));
        Assert.Equal(Ch.At("KS_idle", 0.5), Ch.At("KS_idle", 0.5 - 8.0));
        // a clip that does not loop holds its last frame
        Assert.Equal(Ch.At("KS_escape_burn", 4.0), Ch.At("KS_escape_burn", 30.0));
    }
}
