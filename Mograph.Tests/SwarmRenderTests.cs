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

/// <summary>A one- or few-craft swarm scene for the GPU tests: a camera far out (the film's swarm station, with its floating
/// origin), a sun as a directional light, and craft on tracks given by a function. With <c>relativistic</c> a negligible
/// mass far off makes the kernel measure clocks (redshift); otherwise space is flat.</summary>
internal static class SwarmScenes
{
    public const double Mpu = 847_500;
    public static readonly D3 Cam = new(-913.523102839, -3070.299098006, -720.30237763);

    public sealed record Setup(HeadlessScene Scene, SwarmRuntime Rt, D3 Forward, D3 Right, D3 Up);

    /// <summary>Craft i at camera + offsets[i] (metres along the camera's forward, right, up), with the given nose and up
    /// (camera axes), velocity (units/s, world) and timeline.</summary>
    public static Setup Make(IReadOnlyList<(Vector3 OffsetM, Vector3 Nose, Vector3 Up, D3 Vel)> craft, SwarmTimeline k, double t, int fov = 60,
        bool relativistic = false, double sunYaw = double.NaN, double sunPitch = double.NaN, Func<int, double, (D3 X, D3 V)>? track = null)
    {
        var s = new HeadlessScene { Grade = false, ShowGuides = false, Exposure = 0, Time = t, FloatingOrigin = true, LightSpeed = 353.737413569 };
        var look = Cam + new D3(1, 0, 0);
        s.Camera = KerrMath.LookAt(new KerrCamera(new Vec3(Cam.X, Cam.Y, Cam.Z), 0, 0, 0, fov), new Vec3(look.X, look.Y, look.Z));
        var (f, r, u) = KerrMath.Basis(s.Camera);
        D3 F = new(f.X, f.Y, f.Z), R = new(r.X, r.Y, r.Z), U = new(u.X, u.Y, u.Z);
        D3 W(Vector3 v) => F * v.X + R * v.Y + U * v.Z;
        var sun = new LightLayer(LightType.Directional) { Name = "Sun", Intensity = 1 };
        // by default the sun shines from behind the camera, so what the camera sees is lit
        var dir = double.IsNaN(sunYaw) ? F : default;
        sun.Params().First(p => p.Id == "yaw").Set(double.IsNaN(sunYaw) ? Math.Atan2(dir.Y, dir.X) * 180 / Math.PI : sunYaw);
        sun.Params().First(p => p.Id == "pitch").Set(double.IsNaN(sunPitch) ? Math.Asin(dir.Z) * 180 / Math.PI : sunPitch);
        s.Layers.Add(sun);
        if (relativistic)
        {
            var m = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Far mass", Motion = MeshMotion.Keyframed, Mass = 1e-9 };
            m.Params().First(p => p.Id == "scale").Set(.001); m.SetTranslate(new Vector3(0, 0, 0));
            s.Layers.Add(m);
        }
        var layer = new SwarmLayer { Name = "Swarm", WormholeId = "wh", AssetDir = KeystoneAssetTests.Dir };
        s.Layers.Add(layer);
        var crafts = craft.Select((c, i) => new Craft(i, i, 1, true, Cam + W(c.OffsetM) * (1 / Mpu), W(c.Nose).Normalized, W(c.Up).Normalized, 0, 0)).ToList();
        // each track passes its station when the light now reaching the camera left it (t less its light time), so a moving
        // craft is seen where it is placed
        track ??= (i, tt) => (crafts[i].Station + craft[i].Vel * (tt - (t - (crafts[i].Station - Cam).Length / s.LightSpeed)), craft[i].Vel);
        var tracks = SwarmTracks.FromFunction(crafts, t - .02, t + .02, track);   // (offsets are float: a short window keeps fast tracks exact)
        var far = new D3(1e6, 1e6, 1e6);
        MouthState M(D3 c) => new(c, new D3(1, 0, 0), new D3(0, 1, 0), new D3(0, 0, 1), 0, 0, default);
        var worm = new WormholeState("wh", 1e-3, 0, M(far), M(far + new D3(10, 0, 0)), 0);
        s.Swarm = new SwarmRuntime { Layer = layer, Asset = KeystoneAssetTests.Asset, Crafts = crafts, Timeline = k, Tracks = tracks, WormAt = _ => worm };
        return new Setup(s, s.Swarm, F, R, U);
    }

    /// <summary>The kernel's display transform undone: linear radiance (exposure 0, no grade) from an 8-bit channel.</summary>
    static readonly double[] Lin = Enumerable.Range(0, 256).Select(b =>
    {
        var v = Math.Pow(b / 255.0, 2.2);
        double lo = 0, hi = 50;
        for (var i = 0; i < 80; i++) { var m = (lo + hi) / 2; var a = m * (2.51 * m + .03) / (m * (2.43 * m + .59) + .14); if (a < v) lo = m; else hi = m; }
        return (lo + hi) / 2 / .9;
    }).ToArray();

    public static async Task<(double[] R, double[] G, double[] B, int W, int H)> Render(HeadlessScene s, int w, int h, int? steps = null)
    {
        var scale = Math.Pow(2, -s.Exposure);
        using var fr = new FrameRenderer();
        var (px, W, H, _) = await fr.RenderAsync(s, new FrameSettings(w, h, Final: true, Numerical: false, Steps: steps, Guides: false));
        var r = new double[W * H]; var g = new double[W * H]; var b = new double[W * H];
        for (var i = 0; i < W * H; i++) { b[i] = Lin[px[i * 4]] * scale; g[i] = Lin[px[i * 4 + 1]] * scale; r[i] = Lin[px[i * 4 + 2]] * scale; }
        return (r, g, b, W, H);
    }

    public static double Lum(double r, double g, double b) => .2126 * r + .7152 * g + .0722 * b;

    /// <summary>Where a camera-frame direction lands in a w×h frame of the given vertical fov (the kernel's pinhole).</summary>
    public static (double X, double Y) Pixel(D3 d, Setup st, int w, int h, double fov)
    {
        var tanY = Math.Tan(fov * Math.PI / 360);
        double df = D3.Dot(d, st.Forward), sx = D3.Dot(d, st.Right) / df, sy = D3.Dot(d, st.Up) / df;
        return ((sx / (tanY * w / h) + 1) / 2 * w - .5, (1 - sy / tanY) / 2 * h - .5);
    }

    /// <summary>A craft-space point (metres) of craft i in world offset from the camera (units).</summary>
    public static D3 World(Setup st, int i, Vector3 pc)
    {
        var c = st.Rt.Crafts[i]; var x = D3.Cross(c.Up, c.Nose);
        return (c.Station - Cam) + (x * pc.X + c.Up * pc.Y + c.Nose * pc.Z) * (1 / Mpu);
    }
}

/// <summary>
/// Near craft as meshes (Task 5, Rulings 11–14): the Keystone's parts drawn from shared trees, its plumes and pulse shell
/// as emission, its colour shifted by its motion. GPU (run under the lock).
/// </summary>
public class SwarmRenderTests(ITestOutputHelper log)
{
    const int W = 320, H = 240, Fov = 60;

    [Fact]
    public async Task NoSwarm_IsBitIdentical()
    {
        // the falling golden as the app saved it, and again with a swarm layer that has no craft
        static HeadlessScene Load(bool swarm)
        {
            var s = new HeadlessScene(); var anim = new SceneAnimation();
            var root = JsonNode.Parse(File.ReadAllText(Golden.Project("falling")))!;
            ProjectFile.Read(root, s, anim);
            anim.Apply(Golden.At("falling"), s); s.Time = Golden.At("falling"); s.ShowGuides = false;
            if (swarm) s.Layers.Add(new SwarmLayer { Name = "Swarm" });
            return s;
        }
        // a renderer per scene: its compiler caches by layer
        static async Task<byte[]> Frame(HeadlessScene s) { using var fr = new FrameRenderer(); return (await fr.RenderAsync(s, new FrameSettings(320, 180, true, false))).Bgra; }
        var a = await Frame(Load(false)); var a2 = await Frame(Load(false)); var b = await Frame(Load(true));
        int Diff(byte[] x, byte[] y) => Enumerable.Range(0, x.Length).Count(i => x[i] != y[i]);
        log.WriteLine($"same scene twice: {Diff(a, a2)} bytes differ; with an empty swarm layer: {Diff(a, b)}");
        Assert.Equal(a, a2);
        Assert.Equal(a, b);
    }

    static (Vector3, Vector3, Vector3, D3) Ahead(double metres, Vector3 nose, Vector3 up, D3 vel = default) => (new Vector3((float)metres, 0, 0), nose, up, vel);

    [Fact]
    public async Task OneCraft_At45m_SpansExpectedPixels()
    {
        // side-on, its nose to the right, idling (no plume): the solid spine and engine from nose to nozzle rings across the frame
        var k = new SwarmTimeline(Arrive: 1e5, Collapse: 1e6);
        var st = SwarmScenes.Make([Ahead(45, new Vector3(0, 1, 0), new Vector3(0, 0, 1))], k, 10);
        var img = await SwarmScenes.Render(st.Scene, W, H);
        var a = st.Rt.Asset; var pose = a.PartPose(ClipSchedule.Idle, 10.0);
        double pxLo = 1e9, pxHi = -1e9;
        // every part's points near the spine's axis (|x|, |y| < 1.1 m in craft space: the row the test reads)
        for (var p = 0; p < a.Parts.Count; p++)
            foreach (var v0 in a.Parts[p].Pos)
            {
                var v = Vector3.Transform(v0, pose[p]); if (Math.Abs(v.X) > 1.1 || Math.Abs(v.Y) > 1.1) continue;
                var (x, _) = SwarmScenes.Pixel(SwarmScenes.World(st, 0, v), st, W, H, Fov);
                pxLo = Math.Min(pxLo, x); pxHi = Math.Max(pxHi, x);
            }
        // along the frame's middle row (the spine's axis), the lit run
        var cy = H / 2; int lo = W, hi = -1, lit = 0;
        for (var y = 0; y < H; y++) for (var x = 0; x < W; x++) { var i = y * W + x; if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) lit++; }
        for (var y = cy - 2; y <= cy + 2; y++) for (var x = 0; x < W; x++) { var i = y * W + x; if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) { lo = Math.Min(lo, x); hi = Math.Max(hi, x); } }
        log.WriteLine($"spine x {lo}…{hi} ({hi - lo + 1} px, {lit} px lit); projected {pxLo:0.0}…{pxHi:0.0} ({pxHi - pxLo:0.0} px)");
        Assert.True(lit > 150, "the craft is drawn");
        Assert.InRange(hi - lo + 1, (pxHi - pxLo) * .9, (pxHi - pxLo) * 1.1 + 2);
        Assert.InRange((lo + hi) / 2.0, (pxLo + pxHi) / 2 - 4, (pxLo + pxHi) / 2 + 4);
    }

    [Fact]
    public async Task CraftScale_DrawsTheCraftLarger()
    {
        // Ruling 38: twice the scale at twice the distance fills the same pixels (side-on, idle)
        var k = new SwarmTimeline(Arrive: 1e5, Collapse: 1e6);
        async Task<(int Lo, int Hi, int Lit)> Run(double metres, double scale)
        {
            var st = SwarmScenes.Make([Ahead(metres, new Vector3(0, 1, 0), new Vector3(0, 0, 1))], k, 10);
            st.Rt.Layer.CraftScale = scale;
            var img = await SwarmScenes.Render(st.Scene, W, H);
            int lo = W, hi = -1, lit = 0;
            for (var y = 0; y < H; y++) for (var x = 0; x < W; x++) { var i = y * W + x; if (SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]) > .02) { lit++; lo = Math.Min(lo, x); hi = Math.Max(hi, x); } }
            return (lo, hi, lit);
        }
        var a = await Run(45, 1); var b = await Run(90, 2); var c = await Run(90, 1);
        log.WriteLine($"45 m ×1: x {a.Lo}…{a.Hi}, {a.Lit} px; 90 m ×2: x {b.Lo}…{b.Hi}, {b.Lit} px; 90 m ×1: {c.Lit} px");
        Assert.InRange(b.Hi - b.Lo, (a.Hi - a.Lo) * .95 - 2, (a.Hi - a.Lo) * 1.05 + 2);
        Assert.InRange(b.Lit, a.Lit * .85, a.Lit * 1.15);
        Assert.True(c.Lit < a.Lit * .4, "at scale 1 the far craft is smaller");
    }

    /// <summary>The pixels within r of the projected segment p→q.</summary>
    static bool[] Mask((double X, double Y) p, (double X, double Y) q, double r)
    {
        var m = new bool[W * H];
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                double dx = q.X - p.X, dy = q.Y - p.Y, l2 = dx * dx + dy * dy;
                var s = l2 > 0 ? Math.Clamp(((x - p.X) * dx + (y - p.Y) * dy) / l2, 0, 1) : 0;
                double ex = x - (p.X + s * dx), ey = y - (p.Y + s * dy);
                m[y * W + x] = ex * ex + ey * ey <= r * r;
            }
        return m;
    }

    [Fact]
    public async Task PlumeOn_BrightensBehindNozzle_Only()
    {
        // side-on at 80 m, its nose to the right: brace at 0.9 s (burn ≈ 0) against 2.2 s (burn 0.9), poses nearly alike
        var nose = new Vector3(0, 1, 0); var up = new Vector3(0, 0, 1);
        async Task<(double[] L, SwarmScenes.Setup St)> At(double ct)
        {
            var st = SwarmScenes.Make([Ahead(80, nose, up)], new SwarmTimeline(10 - ct, 1e6), 10, sunYaw: 0, sunPitch: -89);
            var img = await SwarmScenes.Render(st.Scene, W, H);
            return (Enumerable.Range(0, W * H).Select(i => SwarmScenes.Lum(img.R[i], img.G[i], img.B[i])).ToArray(), st);
        }
        var (off, st0) = await At(.9); var (on, st1) = await At(2.2);
        // the main plume's projected core: from the nozzle 25 m along its exhaust (posed at 2.2 s)
        var pose = st1.Rt.Asset.PartPose(ClipSchedule.Brace, 2.2); var main = st1.Rt.Asset.Nozzles[0];
        var m = pose[st1.Rt.Asset.PartOfJoint(main.Joint)];
        var a = Vector3.Transform(main.Local, m); var dir = Vector3.Normalize(Vector3.TransformNormal(main.Axis, m));
        var p = SwarmScenes.Pixel(SwarmScenes.World(st1, 0, a + dir * 4), st1, W, H, Fov); var q = SwarmScenes.Pixel(SwarmScenes.World(st1, 0, a + dir * 22), st1, W, H, Fov);
        var core = Mask(p, q, 1.5);
        // every plume's reach (the pods' too) and the craft's own box, with a margin: nothing outside them may change
        var near = new bool[W * H];
        for (var n = 0; n < 5; n++)
        {
            var so = st1.Rt.Asset.Nozzles[n]; var mm = pose[st1.Rt.Asset.PartOfJoint(so.Joint)];
            var s0 = Vector3.Transform(so.Local, mm); var dn = Vector3.Normalize(Vector3.TransformNormal(so.Axis, mm));
            var mk = Mask(SwarmScenes.Pixel(SwarmScenes.World(st1, 0, s0), st1, W, H, Fov), SwarmScenes.Pixel(SwarmScenes.World(st1, 0, s0 + dn * 31), st1, W, H, Fov), 4);
            for (var i = 0; i < near.Length; i++) near[i] |= mk[i];
        }
        var box = Mask(SwarmScenes.Pixel(SwarmScenes.World(st1, 0, new Vector3(0, 0, -9)), st1, W, H, Fov), SwarmScenes.Pixel(SwarmScenes.World(st1, 0, new Vector3(0, 0, 9)), st1, W, H, Fov), 9 / 80.0 / Math.Tan(Math.PI / 6) * H / 2 + 4);
        double inOn = 0, inOff = 0, outOn = 0, outOff = 0; int nIn = 0, nOut = 0;
        for (var i = 0; i < W * H; i++)
        {
            if (core[i]) { inOn += on[i]; inOff += off[i]; nIn++; }
            else if (!near[i] && !box[i]) { outOn += on[i]; outOff += off[i]; nOut++; }
        }
        log.WriteLine($"core {nIn} px: {inOff / nIn:0.0000} → {inOn / nIn:0.0000}; outside {nOut} px: {outOff / nOut:0.000000} → {outOn / nOut:0.000000}");
        Assert.True(nIn > 10 && nOut > 1000);
        Assert.True(inOn > 10 * Math.Max(inOff, 1e-4 * nIn), "the plume brightens its core more than tenfold");
        Assert.InRange(Math.Abs(outOn - outOff) / Math.Max(outOff, 1e-3 * nOut), 0, .02);
    }

    [Fact]
    public async Task PulseShell_RadiusFollowsChannel()
    {
        // 220 m off, nose-on; the shell about the emitter at two clip times on its way out (4.5–5.5 s)
        var nose = new Vector3(-1, 0, 0); var up = new Vector3(0, 0, 1);
        var ch = KeystoneAssetTests.Asset.Channels;
        SwarmPack.ForceMesh.Value = true;   // the shell is a mesh path (Ruling 42: a sprite at this distance)
        foreach (var ct in new[] { 4.85, 5.2 })
        {
            var st = SwarmScenes.Make([Ahead(220, nose, up)], new SwarmTimeline(10 - ct, 1e6), 10, sunYaw: 0, sunPitch: -89);
            var img = await SwarmScenes.Render(st.Scene, W, H);
            var c = SwarmScenes.Pixel(SwarmScenes.World(st, 0, new Vector3(0, 0, 4)), st, W, H, Fov);
            // the radial profile's peak (the limb-brightened ring)
            var prof = new double[160]; var cnt = new int[160];
            for (var y = 0; y < H; y++) for (var x = 0; x < W; x++)
            {
                var r = (int)Math.Round(Math.Sqrt((x - c.X) * (x - c.X) + (y - c.Y) * (y - c.Y)));
                if (r < 160) { var i = y * W + x; prof[r] += SwarmScenes.Lum(img.R[i], img.G[i], img.B[i]); cnt[r]++; }
            }
            var best = Enumerable.Range(12, 148).MaxBy(r => cnt[r] > 0 ? prof[r] / cnt[r] : 0);
            var rs = ch.At(ClipSchedule.Brace, ct).Shell; var dist = 220 - 4.0;
            var want = Math.Tan(Math.Asin(rs / dist)) / Math.Tan(Math.PI / 6) * H / 2;
            log.WriteLine($"ct {ct}: shell {rs:0.00} m, ring at {best} px, expected {want:0.0} px");
            Assert.InRange(best, want - 1.5, want + 1.5);
        }
        SwarmPack.ForceMesh.Value = null;
    }

    [Fact]
    public async Task Receding_IsRedshifted()
    {
        // the plume of a craft at rest, and of one receding at 0.3c (and, logged, crossing the view and approaching)
        var nose = new Vector3(0, 1, 0); var up = new Vector3(0, 0, 1);
        var k = new SwarmTimeline(10 - 2.2, 1e6);
        async Task<(double R, double G, double B)> At(double beta, int how = 0)
        {
            var st0 = SwarmScenes.Make([Ahead(80, nose, up)], k, 10, relativistic: true, sunYaw: 0, sunPitch: -89);   // (for the station)
            var vel = (how == 0 ? st0.Forward : how == 1 ? st0.Up : -st0.Forward) * (beta * 353.737413569);
            // (its track passes the station at the film time: its light, 80 m off, left it 0.25 µs earlier)
            var st = SwarmScenes.Make([Ahead(80, nose, up, vel)], k, 10, relativistic: true, sunYaw: 0, sunPitch: -89);
            st.Scene.Exposure = -3;   // the plume's core stays on the tone curve's straight part
            var img = await SwarmScenes.Render(st.Scene, W, H);
            var pose = st.Rt.Asset.PartPose(ClipSchedule.Brace, 2.2); var main = st.Rt.Asset.Nozzles[0]; var m = pose[st.Rt.Asset.PartOfJoint(main.Joint)];
            var a = Vector3.Transform(main.Local, m); var dir = Vector3.Normalize(Vector3.TransformNormal(main.Axis, m));
            var mask = Mask(SwarmScenes.Pixel(SwarmScenes.World(st, 0, a + dir * 6), st, W, H, Fov), SwarmScenes.Pixel(SwarmScenes.World(st, 0, a + dir * 20), st, W, H, Fov), 1);
            double r = 0, g = 0, b = 0; var n = 0;
            for (var i = 0; i < W * H; i++) if (mask[i]) { r += img.R[i]; g += img.G[i]; b += img.B[i]; n++; }
            return (r / n, g / n, b / n);
        }
        var rest = await At(0); var away = await At(.3);
        log.WriteLine($"across at 0.3: {await At(.3, 1)}, shiftColor(1/γ = {Math.Sqrt(1 - .09):0.000}) {ShiftColor(rest, Math.Sqrt(1 - .09))}");
        log.WriteLine($"towards at 0.3: {await At(.3, 2)}, shiftColor({1 / gShiftOf(.3):0.000}) {ShiftColor(rest, 1 / gShiftOf(.3))}");
        static double gShiftOf(double b) => Math.Sqrt((1 - b) / (1 + b));
        foreach (var bb in new[] { .15, .6 })
        {
            var x = await At(bb); var gg = Math.Sqrt((1 - bb) / (1 + bb)); var wx = ShiftColor(rest, gg);
            log.WriteLine($"beta {bb}: measured {x}, shiftColor(g = {gg:0.000}) {wx}");
        }
        var gShift = Math.Sqrt((1 - .3) / (1 + .3));   // seen from behind: receding along the line of sight
        var want = ShiftColor(rest, gShift);
        log.WriteLine($"rest {rest}; receding {away}; expected {want} (g = {gShift:0.000})");
        Assert.True(away.B / away.R < rest.B / rest.R, "bluer at rest than receding");
        Assert.InRange(SwarmScenes.Lum(away.R, away.G, away.B) / SwarmScenes.Lum(want.R, want.G, want.B), .85, 1.15);
    }

    /// <summary>Kerr.metal's shiftColor on the CPU.</summary>
    internal static (double R, double G, double B) ShiftColor((double R, double G, double B) c, double g)
    {
        double Band(double l) => l >= 610 ? c.R * Math.Max(1 - (l - 610) / 900, 0) : l >= 550 ? c.G + (c.R - c.G) * (l - 550) / 60 : l >= 465 ? c.B + (c.G - c.B) * (l - 465) / 85 : c.B * Math.Max(1 - (465 - l) / 250, 0);
        var g4 = g * g * g * g;
        return (Band(610 * g) * g4, Band(550 * g) * g4, Band(465 * g) * g4);
    }
}
