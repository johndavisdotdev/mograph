using System.Numerics;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Mograph.Controls.Swarm;
using Xunit;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// Far craft as point sprites (Task 6, Rulings 9, 11): a Gaussian in angle whose integral is the craft's flux J/D², counted
/// once on the step piece holding its foot, seen where its track had it when the light left. GPU (run under the lock).
/// </summary>
public class SwarmSpriteTests(ITestOutputHelper log)
{
    const double Sun = 1.1e6;   // a sun bright enough to see a 14 m craft 1,000 km off on an 8-bit frame
    static readonly SwarmTimeline Bracing = new(10 - 2.2, 1e6);   // brace 2.2 s: plume at 0.9 burn

    static SwarmScenes.Setup At(double km, Vector3? side = null, bool relativistic = false, D3 vel = default)
    {
        var st = SwarmScenes.Make([(new Vector3((float)(km * 1000), 0, 0) + (side ?? Vector3.Zero), new Vector3(.3f, .8f, .5f), new Vector3(0, -.5f, .8f), vel)], Bracing, 10, relativistic: relativistic);
        st.Scene.Layers.Items.OfType<LightLayer>().Single().Intensity = Sun;
        return st;
    }

    /// <summary>The frame's total light: Σ (radiance − the empty frame's) × pixel solid angle, luminance; and its centroid.</summary>
    static async Task<(double Flux, double X, double Y)> Flux(SwarmScenes.Setup st, int w, int h, double exposure, int? steps = null)
    {
        st.Scene.Exposure = exposure;
        var img = await SwarmScenes.Render(st.Scene, w, h, steps);
        var rt = st.Scene.Swarm; st.Scene.Swarm = null;
        var bg = await SwarmScenes.Render(st.Scene, w, h, steps); st.Scene.Swarm = rt;
        var pix = 2 * Math.Tan(Math.PI / 6) / h;
        double f = 0, sx = 0, sy = 0;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                // the pinhole's pixel solid angle: pix² cos³ of the angle off the axis
                double ux = (x + .5 - w / 2.0) * pix, uy = (y + .5 - h / 2.0) * pix, c = 1 / Math.Sqrt(1 + ux * ux + uy * uy);
                var l = Math.Max(0, SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) - SwarmScenes.Lum(bg.R[i], bg.G[i], bg.B[i])) * pix * pix * c * c * c;
                f += l; sx += l * x; sy += l * y;
            }
        return (f, sx / f, sy / f);
    }

    /// <summary>The exposure that puts a sprite of this luminous intensity at about half the tone curve at this size.</summary>
    static double Expo(double km, int h) { var sig = .6 * 2 * Math.Tan(Math.PI / 6) / h; var peak = 93 * Sun / (km * km * 1e6) / (2 * Math.PI * sig * sig); return Math.Log2(.5 / peak); }

    [Fact]
    public async Task SpriteFlux_IsResolutionIndependent()
    {
        var a = await Flux(At(3000), 160, 120, Expo(3000, 120));
        var b = await Flux(At(3000), 640, 480, Expo(3000, 480));
        log.WriteLine($"3,000 km: {a.Flux:e4} at 160×120, {b.Flux:e4} at 640×480 (ratio {b.Flux / a.Flux:0.0000})");
        Assert.True(a.Flux > 0);
        Assert.InRange(b.Flux / a.Flux, .97, 1.03);
    }

    [Fact]
    public async Task SpriteFlux_FallsAsInverseSquare()
    {
        var a = await Flux(At(1000), 320, 240, Expo(1000, 240));
        var b = await Flux(At(2000), 320, 240, Expo(2000, 240));
        log.WriteLine($"1,000 km {a.Flux:e4}, 2,000 km {b.Flux:e4}: ratio {a.Flux / b.Flux:0.000}");
        Assert.InRange(a.Flux / b.Flux, 4 - .15, 4 + .15);
    }

    [Fact]
    public async Task Sprite_CountedOnce_AcrossStepSplits()
    {
        // the same sprite through flat space (flatTrace's steps) and with a far, negligible mass (gravTrace's)
        var a = await Flux(At(1500), 320, 240, Expo(1500, 240));
        var b = await Flux(At(1500, relativistic: true), 320, 240, Expo(1500, 240));
        log.WriteLine($"flat steps {a.Flux:e5}, curved-space steps {b.Flux:e5}: ratio {b.Flux / a.Flux:0.00000}");
        Assert.InRange(b.Flux / a.Flux, .99, 1.01);
    }

    [Fact]
    public async Task LodSwitch_DoesNotPop()
    {
        // the mesh against the sprite at the same distance. Both fall as 1/D², so the comparison holds at the switch
        // distance (14 m over half a pixel, 5.8 km at 320×240); it is made at 60 m, where the mesh's 1.2 m plumes are
        // resolved (supersampled 4×: at 5.8 km they are a tenth of a pixel and a pixel-centre sample cannot measure them)
        const int w = 320, h = 240; const double km = .06;   // ForceMesh: the comparison is not the LOD switch itself
        foreach (var (name, k, side) in new[] { ("brace", Bracing, false), ("brace", Bracing, true), ("idle", new SwarmTimeline(1e5, 1e6), true) })
        {
            SwarmScenes.Setup S()
            {
                var y = SwarmScenes.Make([(new Vector3((float)(km * 1000), 0, 0), new Vector3(.3f, .8f, .5f), new Vector3(0, -.5f, .8f), default)], k, 10, sunYaw: side ? 120 : double.NaN, sunPitch: side ? 10 : double.NaN);
                y.Scene.Layers.Items.OfType<LightLayer>().Single().Intensity = Sun; return y;
            }
            var core = Math.Log2(.5 / (20 * .7 * Sun / Math.PI));
            SwarmPack.ForceMesh.Value = false; var sp = await Flux(S(), w, h, Expo(km, h) + (name == "idle" ? 4 : 0));
            SwarmPack.ForceMesh.Value = true; var me = await Flux(S(), w * 4, h * 4, core + (name == "idle" ? 4 : 0));
            SwarmPack.ForceMesh.Value = null;
            log.WriteLine($"{name}, sun {(side ? "to the side" : "behind the camera")}: mesh {me.Flux:e3}, sprite {sp.Flux:e3}: sprite/mesh {sp.Flux / me.Flux:0.000}");
            Assert.InRange(sp.Flux / me.Flux, .75, 1.25);
        }
    }

    [Fact]
    public async Task Sprite_SeenAtRetardedPosition()
    {
        // 1,000 km off, crossing the view at 0.3c: its centroid is where its track was when the light left (D/c earlier)
        const int w = 320, h = 240;
        var probe = At(1000);
        var vel = probe.Right * (.3 * 353.737413569);
        var st = At(1000, vel: vel);
        // the track as Make lays it (through the station at the light time from the station): solve t_e = t − |x(t_e) − cam|/c
        var c = st.Scene.LightSpeed; var x0 = st.Rt.Crafts[0].Station; var tRef = 10 - (x0 - SwarmScenes.Cam).Length / c;
        var te = 10.0; for (var k = 0; k < 20; k++) te = 10 - ((x0 + vel * (te - tRef)) - SwarmScenes.Cam).Length / c;
        var want = SwarmScenes.Pixel(x0 + vel * (te - tRef) - SwarmScenes.Cam, st, w, h, 60);
        // and where it is now, for scale
        var now = SwarmScenes.Pixel(x0 + vel * (10 - tRef) - SwarmScenes.Cam, st, w, h, 60);
        var got = await Flux(st, w, h, Expo(1000, h));
        log.WriteLine($"centroid ({got.X:0.00}, {got.Y:0.00}); retarded ({want.X:0.00}, {want.Y:0.00}); now ({now.X:0.00}, {now.Y:0.00})");
        Assert.InRange(got.X, want.X - 1, want.X + 1); Assert.InRange(got.Y, want.Y - 1, want.Y + 1);
        Assert.True(Math.Abs(now.X - want.X) > 5, "the light time moves it visibly");
    }

    [Fact]
    public async Task Sprite_BeforeItsDynamicsWindow_IsStillDrawn()
    {
        // a craft holding its station before t_free (as every craft does in the calm): the window starts at the frame,
        // not at t_free (regression: it used to be dropped)
        var st = At(3000);
        st.Scene.Swarm = new SwarmRuntime
        {
            Layer = st.Rt.Layer, Asset = st.Rt.Asset,
            Crafts = st.Rt.Crafts, Timeline = st.Rt.Timeline,
            Tracks = SwarmTracks.FromFunction(st.Rt.Crafts, 50, 51, (i, _) => (st.Rt.Crafts[i].Station, default)),
            WormAt = st.Rt.WormAt,
        };
        var f = await Flux(st, 160, 120, Expo(3000, 120));
        Assert.True(f.Flux > 0, "a craft before its free window is drawn at its station");
    }

    [Fact]
    public async Task EmptySwarm_NoSpriteWork()
    {
        static HeadlessScene Load(bool swarm)
        {
            var s = new HeadlessScene(); var anim = new SceneAnimation();
            ProjectFile.Read(JsonNode.Parse(File.ReadAllText(Golden.Project("falling")))!, s, anim);
            anim.Apply(Golden.At("falling"), s); s.Time = Golden.At("falling"); s.ShowGuides = false;
            if (swarm)
            {
                var l = new SwarmLayer { Name = "Swarm" }; s.Layers.Add(l);
                MouthState M(D3 c) => new(c, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0, default);
                var worm = new WormholeState("wh", 1, 0, M(new D3(1e5, 0, 0)), M(new D3(1e5, 10, 0)), 0);
                s.Swarm = new SwarmRuntime { Layer = l, Asset = KeystoneAssetTests.Asset, Crafts = [], Timeline = new(0, 1e6), Tracks = SwarmTracks.FromFunction([], 0, 1, (_, _) => default), WormAt = _ => worm };
            }
            return s;
        }
        static async Task<byte[]> Frame(HeadlessScene s) { using var fr = new FrameRenderer(); return (await fr.RenderAsync(s, new FrameSettings(320, 180, true, false))).Bgra; }
        Assert.Equal(await Frame(Load(false)), await Frame(Load(true)));
    }
}
