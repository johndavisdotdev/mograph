using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Mograph.Controls.Animation;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;
using Mograph.Controls.Project;
using Xunit;

namespace Mograph.Tests;

/// <summary>
/// The floating origin (Ruling 10): a camera that opts in has every position the GPU reads made camera-relative, in
/// double, so a ship 45 m from a camera 3000 units (2.5 million km) from the world's origin is drawn as finely as one at
/// the origin. Off, nothing changes; at origin 0, Rebase changes no byte.
/// </summary>
public class FloatingOriginTests
{
    /// <summary>A hole with its disk, a star-surfaced ball, a plain mesh, a wormhole and lights, all within 20 units of
    /// the origin, with a motion history (the meshes drift in z with film time).</summary>
    static HeadlessScene MixedScene()
    {
        var s = new HeadlessScene { Camera = KerrMath.LookAt(new KerrCamera(new Vec3(17, -13, 6), 0, 0, 0, 55), new Vec3(0, -2, 1)), ShowGuides = true, Time = 1.5, Grade = true };
        var hole = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Hole", Motion = MeshMotion.Keyframed, Mass = 1, Spin = .6 };
        hole.Params().First(p => p.Id == "scale").Set(.5); hole.SetTranslate(new Vector3(-3, 4, 0));
        var ball = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Ball", Motion = MeshMotion.Keyframed };
        ball.Params().First(p => p.Id == "scale").Set(1.5); ball.SetTranslate(new Vector3(5, -3, 1.5f));
        var sun = new MeshLayer(MeshImporter.Primitive("primitive:sphere")) { Name = "Sun", Motion = MeshMotion.Keyframed };
        sun.Params().First(p => p.Id == "scale").Set(.8); sun.SetTranslate(new Vector3(-2, -9, 4));
        s.Layers.Add(hole); s.Layers.Add(ball); s.Layers.Add(sun);
        s.Layers.Add(new AccretionDiskLayer { Name = "Disk", TargetLayerId = hole.Id });
        s.Layers.Add(new StarLayer { Name = "Sun surface", TargetLayerId = sun.Id });
        s.Layers.Add(WormholeLayer.Default(new Vector3(-6, -6, 2)));
        var point = new LightLayer(LightType.Point) { Name = "Point", Intensity = 40 }; point.SetPosition(new Vector3(3, -7, 8));
        s.Layers.Add(point);
        s.Layers.Add(new StarFieldLayer { Name = "Stars" });
        s.TransformAt = (m, t) => m.ObjectToWorld() * Matrix4x4.CreateTranslation(0, 0, (float)(.05 * (t - s.Time)));
        return s;
    }

    static (SceneCompiler C, SceneData D) Compiled(HeadlessScene s)
    {
        var c = new SceneCompiler();
        var d = c.Compile(s.Layers, s.Camera, s.Time, highQuality: true, FrameRenderer.GravityFor(s, numerical: false));
        return (c, d);
    }

    static byte[] B<T>(T[] a) where T : unmanaged => MemoryMarshal.AsBytes(a.AsSpan()).ToArray();
    static byte[] B<T>(T v) where T : unmanaged => B(new[] { v });

    static List<byte[]> Snapshot(SceneData d) =>
        [B(d.Bodies), B(d.Worms), B(d.Instances), B(d.Motion), B(d.Lights), B(d.Looks), B(d.Worlds), B(d.Disks), B(d.Materials), B(d.U)];

    [Fact]
    public void Rebase_AtZero_IsBitIdentical()
    {
        var (_, d) = Compiled(MixedScene());
        Assert.True(d.Worms.Length > 0 && d.Bodies.Length > 0 && d.Motion.Length > 0 && d.Lights.Length > 1, "the scene should hold every kind of packed position");
        var before = Snapshot(d);
        d.Rebase(default);
        var after = Snapshot(d);
        for (var i = 0; i < before.Count; i++) Assert.Equal(before[i], after[i]);
        Assert.Equal(default, d.Origin);
    }

    static void Near(double expected, double actual, string what, double scale = 1)
    {
        // a float that was rounded once from the double result: within half an ulp of the value's size (plus the scale's)
        var tol = 1e-6 * Math.Max(Math.Abs(expected), scale);
        Assert.True(Math.Abs(expected - actual) <= tol, $"{what}: {actual} is not {expected} (±{tol:g3})");
    }

    [Fact]
    public void Rebase_ShiftsEveryPackedPosition()
    {
        var s = MixedScene();
        var (_, d) = Compiled(s);
        var o = new D3(100.25, -37.5, 12.125);
        var bodies = d.Bodies.ToArray(); var inst = d.Instances.ToArray(); var motion = d.Motion.ToArray(); var lights = d.Lights.ToArray();
        var worms = d.WormList.ToList(); var lo = d.U.Lo; var hi = d.U.Hi;
        d.Rebase(o);
        Assert.Equal(o, d.Origin);

        for (var i = 0; i < bodies.Length; i++)
        {
            Assert.Equal((float)(bodies[i].C.X - o.X), d.Bodies[i].C.X); Assert.Equal((float)(bodies[i].C.Y - o.Y), d.Bodies[i].C.Y);
            Assert.Equal((float)(bodies[i].C.Z - o.Z), d.Bodies[i].C.Z); Assert.Equal(bodies[i].C.W, d.Bodies[i].C.W);
        }
        // the mouths are packed again from the double states: no float on the way
        for (var i = 0; i < worms.Count; i++)
        {
            Assert.Equal((float)(worms[i].A.C.X - o.X), d.Worms[i].CA.X); Assert.Equal((float)(worms[i].A.C.Y - o.Y), d.Worms[i].CA.Y);
            Assert.Equal((float)(worms[i].A.C.Z - o.Z), d.Worms[i].CA.Z);
            Assert.Equal((float)(worms[i].Bm.C.X - o.X), d.Worms[i].CB.X); Assert.Equal((float)(worms[i].Bm.C.Y - o.Y), d.Worms[i].CB.Y);
            Assert.Equal((float)(worms[i].Bm.C.Z - o.Z), d.Worms[i].CB.Z);
        }
        Assert.Equal(d.WormList.Count, worms.Count);   // the CPU's own (world) states are left alone
        Assert.Equal(worms[0].A.C, d.WormList[0].A.C);

        var probe = new Vector3(.3f, -.7f, .5f);
        void SameMap(Matrix4x4 w2oBefore, Matrix4x4 o2wBefore, Matrix4x4 w2o, Matrix4x4 o2w, string what)
        {
            // a crossing's mark (M14) stays where it was
            Assert.Equal(o2wBefore.M14, o2w.M14);
            o2wBefore.M14 = 0; o2w.M14 = 0;
            var p0 = Vector3.Transform(probe, o2wBefore); var p1 = Vector3.Transform(probe, o2w);
            Near(p0.X - o.X, p1.X, what + " x", 100); Near(p0.Y - o.Y, p1.Y, what + " y", 100); Near(p0.Z - o.Z, p1.Z, what + " z", 100);
            // and back: world-to-object undoes it
            var q = Vector3.Transform(p1, w2o);
            Near(probe.X, q.X, what + " back x", 1e3); Near(probe.Y, q.Y, what + " back y", 1e3); Near(probe.Z, q.Z, what + " back z", 1e3);
        }
        for (var i = 0; i < inst.Length; i++)
        {
            SameMap(inst[i].W2O, inst[i].O2W, d.Instances[i].W2O, d.Instances[i].O2W, $"instance {i}");
            Near(inst[i].Lo.X - o.X, d.Instances[i].Lo.X, $"instance {i} lo.x", 100); Near(inst[i].Hi.Z - o.Z, d.Instances[i].Hi.Z, $"instance {i} hi.z", 100);
            Assert.Equal(inst[i].Lo.W, d.Instances[i].Lo.W); Assert.Equal(inst[i].Hi.W, d.Instances[i].Hi.W);
        }
        Assert.Equal(motion.Length, d.Motion.Length);
        for (var k = 0; k < motion.Length; k += 2) SameMap(motion[k], motion[k + 1], d.Motion[k], d.Motion[k + 1], $"history {k / 2}");
        var moved = 0;
        for (var i = 0; i < lights.Length; i++)
        {
            var l = lights[i]; var m = d.Lights[i];
            if (l.Type is LightKind.Point or LightKind.Spot or LightKind.Area or LightKind.Sample)
            {
                Assert.Equal((float)(l.Pos.X - o.X), m.Pos.X); Assert.Equal((float)(l.Pos.Y - o.Y), m.Pos.Y); Assert.Equal((float)(l.Pos.Z - o.Z), m.Pos.Z);
                Assert.Equal(l.Pos.W, m.Pos.W); moved++;
            }
            else Assert.Equal(B(l), B(m));
        }
        Assert.True(moved >= 2, "the point light and the star's light both move");
        Near(lo.X - o.X, d.U.Lo.X, "scene lo.x", 100); Near(hi.Y - o.Y, d.U.Hi.Y, "scene hi.y", 100);
        Assert.Throws<InvalidOperationException>(() => { d.Numerical = true; d.Rebase(o); });
    }

    [Fact]
    public void ProjectFile_RoundTripsCameraOrigin()
    {
        var root = JsonNode.Parse(File.ReadAllText(Golden.Project("hole-disk")))!;
        // absent: off, and nothing written
        {
            var scene = new HeadlessScene(); var anim = new SceneAnimation();
            ProjectFile.Read(root.DeepClone(), scene, anim);
            Assert.False(anim.FloatingOrigin(SceneAnimation.MainCamera));
            var written = ProjectFile.Write(scene, anim, null, 30, 10);
            Assert.Null(written["camera"]!["origin"]);
        }
        // the main camera
        {
            var r = root.DeepClone(); r["camera"]!["origin"] = "camera";
            var scene = new HeadlessScene(); var anim = new SceneAnimation();
            ProjectFile.Read(r, scene, anim);
            Assert.True(anim.FloatingOrigin(SceneAnimation.MainCamera));
            var again = ProjectFile.Write(scene, anim, null, 30, 10);
            Assert.Equal("camera", (string?)again["camera"]!["origin"]);
            var scene2 = new HeadlessScene(); var anim2 = new SceneAnimation();
            ProjectFile.Read(JsonNode.Parse(again.ToJsonString())!, scene2, anim2);
            Assert.True(anim2.FloatingOrigin(SceneAnimation.MainCamera));
            // the animation hands the active camera's choice to the scene
            anim2.Apply(0, scene2);
            Assert.True(scene2.FloatingOrigin);
        }
        // named cameras, one on and one off
        {
            var r = root.DeepClone();
            r["cameras"] = new JsonObject
            {
                ["swarm"] = new JsonObject { ["pos"] = new JsonArray(-913.52, -3070.30, -720.30), ["yaw"] = 10.0, ["pitch"] = 0.0, ["roll"] = 0.0, ["fov"] = 60.0, ["origin"] = "camera" },
                ["wide"] = new JsonObject { ["pos"] = new JsonArray(30.0, 0.0, 5.0), ["yaw"] = 180.0, ["pitch"] = 0.0, ["roll"] = 0.0, ["fov"] = 50.0 },
            };
            var scene = new HeadlessScene(); var anim = new SceneAnimation();
            var load = ProjectFile.Read(r, scene, anim);
            Assert.Empty(load.Problems);
            Assert.True(anim.FloatingOrigin("swarm")); Assert.False(anim.FloatingOrigin("wide"));
            var again = ProjectFile.Write(scene, anim, null, 30, 10);
            Assert.Equal("camera", (string?)again["cameras"]!["swarm"]!["origin"]);
            Assert.Null(again["cameras"]!["wide"]!["origin"]);
            var scene2 = new HeadlessScene(); var anim2 = new SceneAnimation();
            ProjectFile.Read(JsonNode.Parse(again.ToJsonString())!, scene2, anim2);
            Assert.True(anim2.FloatingOrigin("swarm")); Assert.False(anim2.FloatingOrigin("wide"));
            anim2.ActiveCamera = "wide"; anim2.Apply(0, scene2); Assert.False(scene2.FloatingOrigin);
            anim2.ActiveCamera = "swarm"; anim2.Apply(0, scene2); Assert.True(scene2.FloatingOrigin);
        }
    }

    // ── GPU ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Gpu_RebasedFrame_MatchesUnrebasedNearOrigin()
    {
        using var r = new FrameRenderer();
        var settings = new FrameSettings(320, 180, Final: true, Numerical: false);
        var s = MixedScene();
        var plain = await r.RenderAsync(s, settings);
        s.FloatingOrigin = true;
        var rebased = await r.RenderAsync(s, settings);
        double sum = 0; var lit = 0; var over = new List<(int Px, int D)>();
        for (var i = 0; i < plain.Bgra.Length; i += 4)
        {
            var px = 0;
            for (var c = 0; c < 3; c++) { var dd = Math.Abs(plain.Bgra[i + c] - rebased.Bgra[i + c]); sum += dd; px = Math.Max(px, dd); }
            if (px >= 8) over.Add((i / 4, px));
            if (plain.Bgra[i] + plain.Bgra[i + 1] + plain.Bgra[i + 2] > 30) lit++;
        }
        var n = plain.Bgra.Length / 4; var mean = sum / (n * 3);
        Assert.True(lit > n / 8, $"only {lit} lit pixels: the scene is not in view");
        // the rays are traced in float from another place, so they round differently: where the lensing is chaotic (a
        // ray grazing the wormhole's throat or the hole's photon ring) a pixel may flip. Every other pixel is within 8/255.
        Assert.True(mean < .5 && over.Count <= n / 5000,
            $"rebased differs from world: mean |Δ| {mean:0.000}/255, {over.Count} pixels ≥ 8/255: {string.Join(", ", over.Take(12).Select(o => $"({o.Px % 320},{o.Px / 320}) {o.D}"))}");
    }

    /// <summary>The camera of the swarm's far shots, 3000 units out (2.6 million km).</summary>
    static readonly Vec3 FarCamera = new(-913.52, -3070.30, -720.30);
    const double MetresPerUnit = 847.5e3;

    [Fact]
    public async Task Gpu_CubeAt45m_FromFarCamera_IsCleanWithOrigin()
    {
        const int W = 320, H = 240; const double Fov = 60;
        // the cube sits on a float grid point (a mesh's translation is a float): the one nearest the camera, 45.7 m off
        var at = FarCamera.ToVector3(); var centre = new Vec3(at.X, at.Y, at.Z);
        var dist = (centre - FarCamera).Length * MetresPerUnit;
        Assert.InRange(dist, 44, 47);

        var b = new MeshBuilder(); var sub = b.Submesh(new SubMesh { Name = "Hull", Source = "test", BaseColor = new Vector3(.8f), Roughness = .6f });
        for (var f = 0; f < 6; f++)
        {
            var ax = f >> 1; var sg = (f & 1) == 0 ? 1f : -1f;
            var n = Vector3.Zero; n[ax] = sg; var u = Vector3.Zero; u[(ax + 1) % 3] = 1; var v = Vector3.Cross(n, u);
            int V(float a, float c) => b.Vertex(n + a * u + c * v, n, (Vector2?)null);
            int p0 = V(-1, -1), p1 = V(1, -1), p2 = V(1, 1), p3 = V(-1, 1);
            b.Triangle(p0, p1, p2, sub); b.Triangle(p0, p2, p3, sub);
        }
        var cube = new MeshLayer(b.Build("Cube", "test:cube", "test")) { Name = "Cube", Motion = MeshMotion.Keyframed };
        // 14 m on a side: half a side of 7 m, as scale 1e-4 (its least) times an axis scale
        var half = 7 / MetresPerUnit;
        cube.Params().First(p => p.Id == "scale").Set(1e-4);
        foreach (var id in new[] { "sx", "sy", "sz" }) cube.Params().First(p => p.Id == id).Set(half / 1e-4);
        cube.SetTranslate(at);
        var hs = (double)((float)(half / 1e-4) * (float)1e-4);   // the half side the float transform really has

        var scene = new HeadlessScene { Camera = KerrMath.LookAt(new KerrCamera(FarCamera, 0, 0, 0, Fov), centre), ShowGuides = false, FloatingOrigin = true };
        scene.Layers.Add(cube);
        using var r = new FrameRenderer();
        var f0 = await r.RenderAsync(scene, new FrameSettings(W, H, Final: true, Numerical: false));

        // the silhouette, projected in double: the hull of the eight corners on the image plane
        var (F, R, U) = KerrMath.Basis(scene.Camera);
        var tanY = Math.Tan(Fov * Math.PI / 360); var aspect = (double)W / H;
        var pts = new List<(double X, double Y)>();
        for (var i = 0; i < 8; i++)
        {
            var p = centre + new Vec3((i & 1) != 0 ? hs : -hs, (i & 2) != 0 ? hs : -hs, (i & 4) != 0 ? hs : -hs) - FarCamera;
            double z = p.Dot(F), sx = p.Dot(R) / z, sy = p.Dot(U) / z;
            pts.Add(((sx / (tanY * aspect) + 1) / 2 * W, (1 - sy / tanY) / 2 * H));
        }
        var hull = Hull(pts);
        var area = 0.0; for (var i = 0; i < hull.Count; i++) { var (a1, c1) = hull[i]; var (a2, c2) = hull[(i + 1) % hull.Count]; area += a1 * c2 - a2 * c1; }
        area = Math.Abs(area) / 2;
        Assert.InRange(area, 1500, W * H / 2);

        // the background (no sky but the headlight's dim fill) stays under 30 a channel; the lit hull is far over it
        int litN = 0, holes = 0, stray = 0;
        for (var y = 0; y < H; y++)
            for (var x = 0; x < W; x++)
            {
                var o = (y * W + x) * 4;
                var on = f0.Bgra[o] + f0.Bgra[o + 1] + f0.Bgra[o + 2] > 120;
                if (on) litN++;
                var d = SignedDistance(hull, x + .5, y + .5);
                if (d > 1.5 && !on) holes++;
                if (d < -1.5 && on) stray++;
            }
        Assert.True(Math.Abs(litN - area) < .05 * area, $"silhouette {litN} px, the projection {area:0} px");
        Assert.Equal(0, holes);
        Assert.Equal(0, stray);
    }

    static List<(double X, double Y)> Hull(List<(double X, double Y)> p)
    {
        var s = p.OrderBy(q => q.X).ThenBy(q => q.Y).ToList();
        static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        var h = new List<(double X, double Y)>();
        foreach (var pass in new[] { s, Enumerable.Reverse(s).ToList() })
        {
            var start = h.Count;
            foreach (var q in pass)
            {
                while (h.Count >= start + 2 && Cross(h[^2], h[^1], q) <= 0) h.RemoveAt(h.Count - 1);
                h.Add(q);
            }
            h.RemoveAt(h.Count - 1);
        }
        return h;
    }

    /// <summary>Distance from a point to a convex polygon's boundary: positive inside, negative outside.</summary>
    static double SignedDistance(List<(double X, double Y)> hull, double x, double y)
    {
        double best = double.MaxValue; var inside = true; double sign = 0;
        for (var i = 0; i < hull.Count; i++)
        {
            var (ax, ay) = hull[i]; var (bx, by) = hull[(i + 1) % hull.Count];
            double ex = bx - ax, ey = by - ay, len2 = ex * ex + ey * ey;
            var t = Math.Clamp(((x - ax) * ex + (y - ay) * ey) / len2, 0, 1);
            double dx = x - (ax + t * ex), dy = y - (ay + t * ey);
            best = Math.Min(best, Math.Sqrt(dx * dx + dy * dy));
            var c = ex * (y - ay) - ey * (x - ax);
            if (sign == 0) sign = Math.Sign(c); else if (Math.Sign(c) != sign && c != 0) inside = false;
        }
        return inside ? best : -best;
    }
}
