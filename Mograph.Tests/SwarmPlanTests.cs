using System.Security.Cryptography;
using System.Text;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Swarm;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// The swarm's crews and stations (Rulings 2–5) and the clip schedule (Ruling 6), on the film's wormhole: throat radius
/// 58.96 units, mouths 3,300 units out, length 0 (mid-throat is each mouth's surface, ρ₀ = b/2).
/// </summary>
public class SwarmPlanTests
{
    internal const double UnitKm = 847.5, B = 58.956235595;
    internal static readonly D3 CB = new(-932.391398035, -3077.395004566, -741.812824602), CA = new(-1839.554715135, -5091.740671847, -1566.922874015);
    internal static readonly D3 Ez = new D3(0.4, 0.8, 0.3).Normalized;   // the throat's axis (exit pole of B along +Ez)

    internal static WormholeState Worm()
    {
        var ex = D3.Cross(Ez, new D3(0, 0, 1)).Normalized; var ey = D3.Cross(Ez, ex);
        MouthState M(D3 c) => new(c, ex, ey, Ez, .6, 0, default);
        return new WormholeState("wh", B, 0, M(CA), M(CB), 0);
    }

    /// <summary>Plan 1's station: 45° from B's exit pole, 3 km proper above mid-throat.</summary>
    internal static D3 Station(WormholeState w)
    {
        var ex = w.Bm.Ex; var n = (Ez * Math.Cos(Math.PI / 4) + ex * Math.Sin(Math.PI / 4)).Normalized;
        return w.Bm.C + n * SwarmPlan.RhoAtHeight(w, 3.0 / UnitKm);
    }

    internal static SwarmLayer Layer() => new() { Name = "Swarm", WormholeId = "wh" };
    static readonly Lazy<IReadOnlyList<Craft>> Shared = new(() => SwarmPlan.Build(Layer(), Worm(), Station(Worm())));
    static IReadOnlyList<Craft> Crafts => Shared.Value;

    static double ProperKm(WormholeState w, D3 a, D3 b)
    {
        // conformally flat outside a mouth: proper = ψ × coordinate, ψ at the midpoint (the pair is ≤ 5 km apart)
        var mid = (a + b) * .5; var rho = (mid - w.Mouth(Mouth(w, mid)).C).Length;
        return (a - b).Length * SwarmPlan.Psi(w, rho) * UnitKm;
    }
    static int Mouth(WormholeState w, D3 x) => (x - w.A.C).Length < (x - w.Bm.C).Length ? 0 : 1;

    [Fact]
    public void Build_Gives3000Craft_In460Crews_SplitByMouth()
    {
        Assert.Equal(3000, Crafts.Count);
        Assert.Equal(Enumerable.Range(0, 3000), Crafts.Select(c => c.Id));
        var crews = Crafts.GroupBy(c => c.Crew).ToList();
        Assert.Equal(460, crews.Count);
        Assert.Equal(230, crews.Count(g => g.First().Mouth == 0));
        Assert.Equal(230, crews.Count(g => g.First().Mouth == 1));
        Assert.All(crews, g => { Assert.InRange(g.Count(), 5, 9); Assert.Single(g, c => c.Hero); Assert.All(g, c => Assert.Equal(g.First().Mouth, c.Mouth)); });
        var w = Worm();
        Assert.All(Crafts, c => Assert.Equal(c.Mouth, Mouth(w, c.Station)));
    }

    [Fact]
    public void Wingmen_Within0p2To5km_OfHero()
    {
        var w = Worm();
        foreach (var g in Crafts.GroupBy(c => c.Crew))
        {
            var hero = g.Single(c => c.Hero);
            foreach (var c in g.Where(c => !c.Hero)) Assert.InRange(ProperKm(w, c.Station, hero.Station), .2 * .99, 5 * 1.01);
        }
    }

    [Fact]
    public void Heights_Are0p3To5km_Proper()
    {
        var w = Worm();
        foreach (var c in Crafts)
        {
            var m = w.Mouth(c.Mouth); var rho = (c.Station - m.C).Length;
            Assert.True(rho > w.RhoIn, "on the mouth's side of mid-throat");
            Assert.InRange(Wormholes.Chart(w, rho).s * UnitKm, .3 * .99, 5 * 1.01);
        }
    }

    [Fact]
    public void CrewSpacing_IsAbout5800km()
    {
        var heroes = Crafts.Where(c => c.Hero).ToList();
        var nearest = heroes.Select(h => heroes.Where(o => o != h && o.Mouth == h.Mouth).Min(o => (o.Station - h.Station).Length) * UnitKm).Order().ToList();
        Assert.InRange(nearest[nearest.Count / 2], 5000, 6600);
    }

    [Fact]
    public void Hero0_IsOnTheSwarmStation()
    {
        var w = Worm(); var st = Station(w); var c0 = Crafts[0];
        Assert.True(c0.Hero); Assert.Equal(1, c0.Mouth);
        Assert.True((c0.Station - st).Length * UnitKm * 1000 < 1, $"hero 0 is {(c0.Station - st).Length * UnitKm * 1000:0.###} m from the station");
        var radial = (st - w.Bm.C).Normalized;
        Assert.True(D3.Dot(c0.Nose, radial) > Math.Cos(5 * Math.PI / 180), "the nose is radial within 5°");
    }

    [Fact]
    public void Attitude_NoseOutward_UpPerpendicular()
    {
        var w = Worm();
        foreach (var c in Crafts)
        {
            var radial = (c.Station - w.Mouth(c.Mouth).C).Normalized;
            Assert.True(D3.Dot(c.Nose, radial) >= Math.Cos(5.01 * Math.PI / 180));
            Assert.InRange(Math.Abs(D3.Dot(c.Nose, c.Up)), 0, 1e-9);
            Assert.InRange(c.Nose.Length, 1 - 1e-9, 1 + 1e-9); Assert.InRange(c.Up.Length, 1 - 1e-9, 1 + 1e-9);
        }
    }

    static readonly SwarmTimeline K = new(Arrive: 62.961442, Collapse: 95.726871);
    static KeystoneChannels Ch => KeystoneAssetTests.Asset.Channels;

    [Fact]
    public void Schedule_IdleBraceEscapeFlameout()
    {
        var c = Crafts[0];
        Assert.Equal("KS_idle", ClipSchedule.At(c, K.Arrive - .01, K, Ch).Clip);
        // every craft is bracing within one period of arrive, and its cycle repeats every 6 s
        foreach (var x in Crafts.Take(50))
        {
            var t = K.Arrive + 6.2 + .37;
            var a = ClipSchedule.At(x, t, K, Ch); var b = ClipSchedule.At(x, t + 6, K, Ch);
            Assert.Equal("KS_brace_charge_pulse", a.Clip); Assert.Equal(a.ClipTime, b.ClipTime, 9);
        }
        var e = ClipSchedule.At(c, K.Collapse, K, Ch);
        Assert.Equal("KS_escape_burn", e.Clip); Assert.Equal(0, e.ClipTime, 9);
        var hold = ClipSchedule.At(c, K.Collapse + 12, K, Ch);
        Assert.Equal("KS_escape_burn", hold.Clip); Assert.True(hold.Ch.Burn > .99, "full burn held");
        var f = ClipSchedule.At(c, K.Collapse + 24, K, Ch);
        Assert.Equal("KS_flameout", f.Clip); Assert.Equal(0, f.ClipTime, 9);
        Assert.Equal("KS_escape_burn", ClipSchedule.At(c, K.Collapse + 23.99, K, Ch).Clip);
    }

    [Fact]
    public void Pulses_StaggeredAcrossCrews()
    {
        // each hero's pulse (brace clip 4.5 s) within one 6 s window, well into the calm
        var t0 = K.Arrive + 12;
        var peaks = Crafts.Where(c => c.Hero).Select(c => (t0 + ((4.5 - ClipSchedule.At(c, t0, K, Ch).ClipTime) % 6 + 6) % 6) - t0).Order().ToList();
        Assert.Equal(460, peaks.Count);
        Assert.True(peaks[^1] - peaks[0] > 5, $"pulses spread over {peaks[^1] - peaks[0]:0.##} s");
    }

    // ── the patch (Ruling 2 amended) and the craft scale (Ruling 38) ──
    internal static SwarmLayer PatchLayer() { var l = Layer(); l.PatchCrews = 80; l.PatchKm = 12; l.CraftScale = 15; return l; }
    static readonly Lazy<IReadOnlyList<Craft>> SharedPatch = new(() => SwarmPlan.Build(PatchLayer(), Worm(), Station(Worm())));

    [Fact]
    public void Patch_PacksCrewsAboutTheStation_KeepingTheCounts()
    {
        var cs = SharedPatch.Value; var w = Worm(); var st = Station(w);
        Assert.Equal(3000, cs.Count);
        var crews = cs.GroupBy(c => c.Crew).ToList();
        Assert.Equal(460, crews.Count);
        Assert.Equal(230, crews.Count(g => g.First().Mouth == 1));
        var patch = crews.Where(g => g.First().Patch).ToList();
        Assert.Equal(80, patch.Count);
        Assert.True(cs[0].Hero && cs[0].Patch && (cs[0].Station - st).Length * UnitKm * 1000 < 1);
        var psi = SwarmPlan.Psi(w, (st - w.Bm.C).Length);
        foreach (var g in patch)
        {
            var hero = g.Single(c => c.Hero);
            // across the sphere from the station, proper km (heights aside)
            var radial = (st - w.Bm.C).Normalized; var d = hero.Station - st; var across = (d - radial * D3.Dot(d, radial)).Length * psi * UnitKm;
            Assert.InRange(across, 0, 12 * 1.25);
            foreach (var c in g.Where(c => !c.Hero)) Assert.InRange(ProperKm(w, c.Station, hero.Station), .5 * .99, 2 * 1.01);
        }
        Assert.All(cs, c => Assert.InRange(Wormholes.Chart(w, (c.Station - w.Mouth(c.Mouth).C).Length).s * UnitKm, .3 * .99, 5 * 1.01));
        // the lattice crews are still about 5,800 km apart
        var heroes = crews.Where(g => !g.First().Patch).Select(g => g.Single(c => c.Hero)).ToList();
        var nearest = heroes.Select(h => heroes.Where(o => o != h && o.Mouth == h.Mouth).Min(o => (o.Station - h.Station).Length) * UnitKm).Order().ToList();
        Assert.InRange(nearest[nearest.Count / 2], 5000, 6600);
    }

    [Fact]
    public void ScaledCraft_DoNotOverlap()
    {
        // no two craft of the patch, nor of any crew, closer than three drawn half-spans: 3 × 7 m × 15 = 315 m (proper)
        var cs = SharedPatch.Value; var w = Worm(); var min = double.MaxValue;
        var groups = cs.Where(c => c.Patch).Select(c => (Key: -1, C: c)).Concat(cs.Where(c => !c.Patch).Select(c => (Key: c.Crew, C: c))).GroupBy(x => x.Key);
        foreach (var g in groups)
        {
            var list = g.Select(x => x.C).ToList();
            for (var i = 0; i < list.Count; i++) for (var j = i + 1; j < list.Count; j++) min = Math.Min(min, ProperKm(w, list[i].Station, list[j].Station) * 1000);
        }
        Assert.True(min >= 315, $"two craft are {min:0} m apart");
    }

    [Fact]
    public void ProjectFile_RoundTripsSwarmLayer()
    {
        var s = new HeadlessScene(); var anim = new Mograph.Controls.Animation.SceneAnimation();
        var l = Layer(); l.AssetDir = KeystoneAssetTests.Dir; l.Count = 1200; l.HeroX = -913.523102; l.HeroY = 1.5; l.HeroZ = -2.25;
        s.Layers.Add(l); anim.SyncLayer(l);
        var json = Mograph.Controls.Project.ProjectFile.Write(s, anim, null, 10, 30);
        var s2 = new HeadlessScene(); var load = Mograph.Controls.Project.ProjectFile.Read(System.Text.Json.Nodes.JsonNode.Parse(json.ToJsonString())!, s2, new Mograph.Controls.Animation.SceneAnimation());
        Assert.Empty(load.Problems);
        var r = Assert.Single(s2.Layers.Items.OfType<SwarmLayer>());
        Assert.Equal((l.AssetDir, l.WormholeId, 1200, 15, 460), (r.AssetDir, r.WormholeId, r.Count, r.Seed, r.Crews));
        Assert.Equal((l.HeroX, l.HeroY, l.HeroZ), (r.HeroX, r.HeroY, r.HeroZ));
        Assert.Equal((1.0, 0, 12.0), (r.CraftScale, r.PatchCrews, r.PatchKm));
    }

    [Fact]
    public void Build_IsDeterministic()
    {
        static string H(IReadOnlyList<Craft> cs) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", cs.Select(c => c.ToString())))));
        Assert.Equal(H(Crafts), H(SwarmPlan.Build(Layer(), Worm(), Station(Worm()))));
        var other = Layer(); other.Seed = 16;
        Assert.NotEqual(H(Crafts), H(SwarmPlan.Build(other, Worm(), Station(Worm()))));
    }
}
