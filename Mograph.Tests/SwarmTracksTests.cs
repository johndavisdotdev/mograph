using System.Diagnostics;
using System.Numerics;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Swarm;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The craft as free bodies (Ruling 8) in a small scene: a hole of 1 M moving at 0.35c along +x through craft at rest,
/// and a still wormhole far off. Capture is decided by the geodesics alone: a test body at rest is swallowed by a hole
/// passing at β when its impact parameter is under b_c = L_c/(γβ) ≈ 12.0 M at β = 0.35 (L_c the critical angular momentum
/// for E = γ), near the 4M/β ≈ 11.4 M of the slow-pass limit.
/// </summary>
public class SwarmTracksTests(ITestOutputHelper log)
{
    const double C = 10, Beta = .35, Ahead = 25;   // light speed (units/s); the craft sit 25 M ahead of the hole's start
    internal static readonly double[] Impact = [6, 8, 9.5, 10.5, 11.25, 11.75, 12.25, 12.75, 13.5, 15, 20, 30];
    static readonly SwarmWindow Win = new(.5, 9.5);

    static (SceneSimulation Sim, IReadOnlyList<Craft> Crafts) Scene()
    {
        var s = new HeadlessScene { LightSpeed = C }; var anim = new SceneAnimation();
        var hole = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Hole", Motion = MeshMotion.Free, Mass = 1 };
        hole.Params().First(p => p.Id == "scale").Set(.05);
        hole.Params().First(p => p.Id == "vx").Set(Beta * C);
        s.Layers.Add(hole);
        var wh = WormholeLayer.Default(new Vector3(0, 400, 0)); wh.Motion = WormholeMotion.Keyframed;
        s.Layers.Add(wh);
        // the hole is at x = 0.35c × 0.5 s = 1.75 at release; each craft Ahead M beyond that, off the line by its impact parameter,
        // alternately above and to the side
        var crafts = Impact.Select((b, i) => new Craft(i, i, 1, true, new D3(1.75 + Ahead, i % 2 == 0 ? b : 0, i % 2 == 0 ? 0 : b), new D3(0, 0, 1), new D3(1, 0, 0), 0, 0)).ToList();
        return (new SceneSimulation(s, anim), crafts);
    }

    static readonly Lazy<(SwarmTracks T, IReadOnlyList<Craft> Crafts, double Seconds)> Shared = new(() =>
    {
        var (sim, crafts) = Scene();
        var sw = Stopwatch.StartNew();
        var t = SwarmTracks.LoadOrRun(sim, crafts, Win, null, null, "test");
        return (t, crafts, sw.Elapsed.TotalSeconds);
    });

    [Fact]
    public void Kinematic_BeforeTFree()
    {
        var (t, crafts, _) = Shared.Value;
        foreach (var c in crafts)
        {
            var s = t.At(c.Id, t.TFree - 1);
            Assert.Equal(c.Station, s.X); Assert.Equal(default, s.V); Assert.False(s.Gone);
            Assert.Equal(c.Station, t.At(c.Id, t.TFree).X);
        }
    }

    [Fact]
    public void CraftOnHolesPath_IsCaptured_FarCraftIsNot()
    {
        var (t, _, _) = Shared.Value;
        Assert.NotNull(t.SwallowedAt(Array.IndexOf(Impact, 6.0)));
        Assert.Null(t.SwallowedAt(Array.IndexOf(Impact, 30.0)));
        var k = Array.IndexOf(Impact, 6.0); var at = t.SwallowedAt(k)!.Value;
        Assert.True(t.At(k, at + .1).Gone);
        // the hole reaches the craft's plane after (25 M) / (0.35c) = 7.1 s from release
        Assert.InRange(at, Win.TFree + 5, Win.TFree + 9);
    }

    [Fact]
    public void CaptureRadius_NearFourMOverBeta()
    {
        var (t, _, secs) = Shared.Value;
        var captured = Impact.Select((b, i) => (b, t.SwallowedAt(i) is not null)).ToList();
        foreach (var (b, cap) in captured) log.WriteLine($"b = {b,6:0.00} M: {(cap ? "captured" : "free")}");
        log.WriteLine($"run {secs:0.0} s");
        var edgeLo = captured.Where(x => x.Item2).Max(x => x.b); var edgeHi = captured.Where(x => !x.Item2).Min(x => x.b);
        Assert.True(edgeLo < edgeHi, "captured below the edge, free above it");
        Assert.InRange(edgeLo, 9, 13); Assert.InRange(edgeHi, 9, 13.5);
    }

    [Fact]
    public void Track_IsContinuous()
    {
        var (t, crafts, _) = Shared.Value;
        foreach (var c in crafts)
        {
            var end = t.SwallowedAt(c.Id) ?? t.TEnd;
            for (var x = t.TFree; x + 1.0 / 240 < end - 1e-9; x += 1.0 / 240)
            {
                var a = t.At(c.Id, x); var b = t.At(c.Id, x + 1.0 / 240);
                Assert.True((b.X - a.X).Length <= Math.Max(a.V.Length, b.V.Length) / 240 * 1.01 + 1e-9, $"craft {c.Id} jumps at {x:0.000}");
            }
        }
    }

    [Fact]
    public void Cache_ReusesTheRun()
    {
        var dir = Path.Combine(Path.GetTempPath(), "swarm-cache-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var (sim, crafts) = Scene();
            var sw = Stopwatch.StartNew();
            var a = SwarmTracks.LoadOrRun(sim, crafts, Win, null, dir, "cache-test");
            var first = sw.Elapsed.TotalSeconds; sw.Restart();
            var b = SwarmTracks.LoadOrRun(sim, crafts, Win, null, dir, "cache-test");
            var second = sw.Elapsed.TotalSeconds;
            Assert.False(a.FromCache); Assert.True(b.FromCache);
            Assert.True(second < .1 * first, $"cached {second:0.000} s against {first:0.000} s");
            foreach (var c in crafts) for (var x = 0.0; x < 12; x += .37) Assert.Equal(a.At(c.Id, x), b.At(c.Id, x));
            Assert.Single(Directory.GetFiles(dir, "swarm-*.bin"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
