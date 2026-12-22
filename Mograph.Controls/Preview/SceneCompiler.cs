using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Controls.Preview;

// Packs the layer stack into the flat buffers Kerr.metal reads. Every struct here must match its twin in the shader.

[StructLayout(LayoutKind.Sequential)]
internal struct GpuNode { public Vector4 Lo, Hi; }                 // lo.w = left child or first triangle (int bits), hi.w = triangle count

[StructLayout(LayoutKind.Sequential)]
internal struct GpuTri { public Vector4 V0, E1, E2; }              // v0.w = submesh (int bits)

[StructLayout(LayoutKind.Sequential)]
internal struct GpuTriN { public Vector4 N0, N1, N2; }

[StructLayout(LayoutKind.Sequential)]
internal struct GpuInst
{
    public Matrix4x4 W2O, O2W;      // System.Numerics row-vector matrices read by Metal as column-major: m * float4(p, 1) works
    public Vector4 Lo, Hi;          // world bounds; lo.w = layer opacity
    public int Node, Tri, Mat, NMat;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuMat
{
    public Vector4 Base, Emit, Extra;   // base.a = opacity; emit.a = roughness; extra.x = metallic, extra.y = alpha cutoff (< 0: blend)
    public int TBase, TOpacity, TRough, TMetal;   // texture × 8 + channel (4 = rgb), or −1
    public int TEmit, P0, P1, P2;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuTriUV { public Vector2 A, B, C; }

[StructLayout(LayoutKind.Sequential)]
internal struct GpuTex { public int Offset, Width, Height, Pad; }

[StructLayout(LayoutKind.Sequential)]
internal struct GpuLight
{
    public int Type, Shape, Shadows, Pad;
    public Vector4 Color;           // rgb radiance or intensity, w = range
    public Vector4 Pos;             // w = radius
    public Vector4 Dir;             // w = cos outer cone
    public Vector4 U, V;            // area axes (half extents); u.w = cos inner cone, v.w = area
}

[StructLayout(LayoutKind.Sequential, Size = 256)]
internal unsafe struct SceneUniforms
{
    public Vector4 Lo, Hi;
    public fixed float Sh[36];      // nine RGB(A) spherical-harmonic coefficients of the environment's irradiance
    public Vector4 Ambient;         // rgb fill, w = occlusion strength
    public int NInst, NLights, EnvW, EnvH;
    public int EnvSW, EnvSH, EnvBg, Frame;
    public float EnvRot, EnvIntensity, AoDist, Time;
    public int AreaSamples, AoSamples, NVol, NScreen;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuCustomHdr { public int Offset; public float Opacity; public int On; public int Pad; }

internal static class LightKind { public const int Point = 0, Spot = 1, Directional = 2, Area = 3, Sample = 4, Headlight = 5; }

/// <summary>The packed scene for one frame. Large geometry arrays are only rebuilt when a mesh or pose changes.</summary>
internal sealed class SceneData
{
    public GpuNode[] Nodes = [];
    public GpuTri[] Tris = [];
    public GpuTriN[] TriNormals = [];
    public GpuTriUV[] TriUVs = [];
    public int GeometryVersion;
    public GpuTex[] Textures = [];
    public uint[] Texels = [];
    public int TextureVersion;
    public GpuInst[] Instances = [];
    public GpuMat[] Materials = [];
    public GpuLight[] Lights = [];
    public Vector4[] Env = [], EnvSmall = [];
    public int EnvVersion;
    public byte[] CustomParams = [];
    public GpuCustomHdr[] CustomHeaders = [];
    public SceneUniforms U;
    /// <summary>The generated Metal for the custom layers, and a key that changes when it must be recompiled.</summary>
    public string CustomSource = "";
    public string CustomKey = "";
    public List<CustomLayer> CustomOrder = [];
    // ── gravity ──
    public List<GravityBody> BodyList = [];
    public GpuBody[] Bodies = [];
    public GpuDisk[] Disks = [];
    /// <summary>The wormholes being traced (with their dipoles), and the layers left out because their mouths overlap.</summary>
    public List<WormholeState> WormList = [];
    internal GpuWorm[] Worms = [];
    public List<string> WormsLeftOut = [];
    public Vector2[] Field = [];
    public Vector3 FieldLo; public float FieldH; public int FieldN, FieldVersion;
    /// <summary>The solved spacetime's slices for this frame (final renders), and whether to trace through them.</summary>
    public float[] NrHeader = []; public Half[] NrData = []; public int NrVersion; public bool Nr;
    /// <summary>Per instance, HistK samples of (world-to-object, object-to-world), newest first (see instAt in Kerr.metal).</summary>
    public Matrix4x4[] Motion = [];
    public float HistW; public int HistK;
    /// <summary>How far past the film time the history runs (s): light through a wormhole whose far side is later
    /// shows meshes where they will be then.</summary>
    public float HistLead;
    public float Stars;
    /// <summary>The star layers' display floor and its fade (RHI-2167), applied at the camera's exposure in FrameRenderer.Uniforms.</summary>
    public float StarsFloor, StarsFade;
    public bool Numerical;
    /// <summary>Star and planet looks riding on mesh instances (Bodies.metal), ended by one of kind 0.</summary>
    public GpuLook[] Looks = [default];
    /// <summary>The halogen planets' world blocks (buffer 23), in look order, ended by a zero entry.</summary>
    public GpuWorld[] Worlds = [default];
    /// <summary>The halogen planets' lake maps (buffer 24), one float array; <see cref="LakesVersion"/> changes when it does.</summary>
    public float[] Lakes = HalogenLakes.None;
    public int LakesVersion;

    /// <summary>The Keystone swarm's buffers (25–31) for this frame; empty (n = 0) when the scene has none.</summary>
    public Swarm.SwarmGpu Swarm = Mograph.Controls.Swarm.SwarmGpu.Empty;

    // ── floating origin (Ruling 10) ──
    /// <summary>What <see cref="Rebase"/> took from every position the GPU reads (zero: they are world positions).</summary>
    public D3 Origin;
    /// <summary>The camera the halogen planets were anchored at, and the film time and light speed the wormholes were
    /// packed for: what Rebase needs to pack them again.</summary>
    internal Vec3 AnchorCamera;
    internal double WormTime, WormLightSpeed;

    /// <summary>
    /// Make every position packed for the GPU relative to <paramref name="origin"/> (world units, double), so a scene far
    /// from the world's origin is drawn about the camera as finely as one at it: the bodies' centres, the wormholes'
    /// mouths (packed again from their double states), the instances' transforms and bounds, the motion history, the
    /// lights' places, the halogen planets' anchors and the scene's bounds. The CPU's own lists (<see cref="BodyList"/>,
    /// <see cref="WormList"/>) stay in world coordinates. Zero changes no byte. Not for the numerical modes: their field
    /// and solved slices are on the world's grid.
    /// </summary>
    public void Rebase(D3 origin)
    {
        if (Numerical || Nr) throw new InvalidOperationException("The numerical modes trace through fields on the world's grid; they have no floating origin.");
        if (origin.X == 0 && origin.Y == 0 && origin.Z == 0) return;
        double ox = origin.X, oy = origin.Y, oz = origin.Z;
        Origin += origin;
        Vector3 Less(Vector3 v) => new((float)(v.X - ox), (float)(v.Y - oy), (float)(v.Z - oz));
        Vector4 Less4(Vector4 v) => new(Less(new Vector3(v.X, v.Y, v.Z)), v.W);
        Matrix4x4 Moved(Matrix4x4 m) { m.M41 = (float)(m.M41 - ox); m.M42 = (float)(m.M42 - oy); m.M43 = (float)(m.M43 - oz); return m; }
        // world-to-object again from the moved object-to-world (moving the old one's translation would cancel catastrophically)
        static Matrix4x4 Inverse(Matrix4x4 o2w) { o2w.M14 = 0; Matrix4x4.Invert(o2w, out var w2o); return w2o; }

        for (var i = 0; i < Bodies.Length; i++) Bodies[i].C = Less4(Bodies[i].C);
        var o = Origin;
        static MouthState Mouth(MouthState m, D3 o) => m with { C = m.C - o };
        Worms = [.. WormList.Select(w => GpuWorm.From(w with { A = Mouth(w.A, o), Bm = Mouth(w.Bm, o) }, WormTime, WormLightSpeed))];

        // the motion history: per instance, HistK pairs (world-to-object, object-to-world); a crossing marks M14
        for (var k = 0; k + 1 < Motion.Length; k += 2) { Motion[k + 1] = Moved(Motion[k + 1]); Motion[k] = Inverse(Motion[k + 1]); }
        Vector3 sceneLo = new(float.MaxValue), sceneHi = new(float.MinValue);
        for (var i = 0; i < Instances.Length; i++)
        {
            ref var inst = ref Instances[i];
            inst.O2W = Moved(inst.O2W); inst.W2O = Inverse(inst.O2W);
            // the bounds again from the mesh's own box (its tree's root) under every transform it has this frame
            var root = Nodes[inst.Node];
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            void Grow(Matrix4x4 o2w)
            {
                o2w.M14 = 0;
                for (var c = 0; c < 8; c++)
                {
                    var p = Vector3.Transform(new Vector3((c & 1) != 0 ? root.Hi.X : root.Lo.X, (c & 2) != 0 ? root.Hi.Y : root.Lo.Y, (c & 4) != 0 ? root.Hi.Z : root.Lo.Z), o2w);
                    lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
                }
            }
            Grow(inst.O2W);
            for (var k = 0; k < HistK; k++) Grow(Motion[(i * HistK + k) * 2 + 1]);
            inst.Lo = new Vector4(lo, inst.Lo.W); inst.Hi = new Vector4(hi, inst.Hi.W);
            sceneLo = Vector3.Min(sceneLo, lo); sceneHi = Vector3.Max(sceneHi, hi);
        }
        if (Instances.Length > 0) { U.Lo = new Vector4(sceneLo, U.Lo.W); U.Hi = new Vector4(sceneHi, U.Hi.W); }

        // a directional light has no place; the headlight is at the camera, wherever that is
        for (var i = 0; i < Lights.Length; i++)
            if (Lights[i].Type is LightKind.Point or LightKind.Spot or LightKind.Area or LightKind.Sample) Lights[i].Pos = Less4(Lights[i].Pos);
        // the halogen planets' anchors are in object space, from the camera through each instance's world-to-object:
        // again, with both relative (camera less origin, in double, through the new transform)
        HalogenPack.AnchorAt(Worlds, Looks, Instances, AnchorCamera - new Vec3(o.X, o.Y, o.Z));
    }
}

/// <summary>How the engine's gravity is evaluated for a frame.</summary>
public sealed class GravitySettings
{
    /// <summary>Scene units per film second; 0 sees everything at once (no light-travel time).</summary>
    public double LightSpeed = 10;
    /// <summary>Trace through the numerically solved field instead of the superposition.</summary>
    public bool Numerical;
    /// <summary>Field grid nodes per side in numerical mode.</summary>
    public int FieldN = 96;
    /// <summary>A mesh's object-to-world at another film time (its animation), for the motion history; null: none.</summary>
    public Func<MeshLayer, double, Matrix4x4>? TransformAt;
    /// <summary>Whether a mesh went through a wormhole between two film times: no path joins its places either side.</summary>
    public Func<MeshLayer, double, double, bool>? JumpedBetween;
    /// <summary>Film seconds the camera's side is later by, its path having gone through wormholes.</summary>
    public double CameraShift;
}

internal sealed class SceneCompiler
{
    sealed class MeshCache
    {
        public required MeshLayer Layer;
        public required Bvh Bvh;
        public Vector3[] Pos = [], Nrm = [];
        public int PoseVersion = -1;
    }

    readonly Dictionary<MeshLayer, MeshCache> _meshes = [];
    readonly SceneData _data = new();
    int _frame;
    string? _envKey;

    /// <summary>Rebuild what the layer changes require and return the frame's data (the same instance every time).</summary>
    readonly FieldSolver _field = new();

    /// <summary>A mesh as the chart near and inside a wormhole's mouths holds it. The chart stretches there (lengths are
    /// Ω times their coordinate size, and A/S times more along the radius inside a mouth's ball), so a mesh of a given
    /// size takes up less of it: in the throat a body of radius R spans R/b of the throat's width, as it should.</summary>
    static Matrix4x4 InChart(Matrix4x4 o2w, MeshCache c, IReadOnlyList<WormholeState> ws)
    {
        if (ws.Count == 0) return o2w;
        var (lo, hi) = WorldBounds(c, o2w); var centre = (lo + hi) * .5f; var x = D3.From(centre);
        var ball = Wormholes.BallAt(ws, x); double omega = 1, radial = 1; D3 n = default;
        for (var m = 0; m < 2 * ws.Count; m++)
        {
            var w = ws[m >> 1]; var d = x - w.Mouth(m & 1).C;
            var (A, S, _, _) = Wormholes.Chart(w, d.Length, ball == m);
            omega *= S;
            if (ball == m) { radial = A / S; n = d.Normalized; }
        }
        if (ball < 0 && omega - 1 < 1e-4) return o2w;
        float s = (float)(1 / omega), k = (float)(1 / radial) - 1; var v = n.ToVector3();
        var lin = new Matrix4x4(s * (1 + k * v.X * v.X), s * k * v.X * v.Y, s * k * v.X * v.Z, 0, s * k * v.Y * v.X, s * (1 + k * v.Y * v.Y), s * k * v.Y * v.Z, 0,
            s * k * v.Z * v.X, s * k * v.Z * v.Y, s * (1 + k * v.Z * v.Z), 0, 0, 0, 0, 1);
        return o2w * Matrix4x4.CreateTranslation(-centre) * lin * Matrix4x4.CreateTranslation(centre);
    }

    /// <summary>The motion history's sample at the film time (instAt in Kerr.metal has the same rule): with a lead, the
    /// first quarter of the samples run from the film time + lead down to the film time, and the rest back from it; with
    /// none, sample 0 is the film time. Either way the samples crowd in, quadratically, on the film time, where the light
    /// from everything near the camera left, so a mesh that accelerates hard is read there from samples a few hundredths
    /// of a second apart, not from a stretch of the history the lead pushed out to seconds between samples (F1: the
    /// kicked planet, read across samples 0.7 s apart, was drawn 60 km from where its anchor put the camera).</summary>
    internal static int HistoryPresent(int histK, float lead) => lead > 0 ? histK / 4 : 0;

    /// <summary>Sample k's film time: time + lead·((P − k)/P)² for k ≤ P (P = <see cref="HistoryPresent"/>), and
    /// time − back·((k − P)/(histK − 1 − P))² after it, back = histW − lead (the history's span before the film time).</summary>
    internal static double HistoryTime(int k, int histK, float histW, float lead, double time)
    {
        var p = HistoryPresent(histK, lead);
        if (k < p) { var a = (double)(p - k) / p; return time + lead * a * a; }
        var b = (double)(k - p) / Math.Max(histK - 1 - p, 1); return time - Math.Max(histW - lead, 0) * b * b;
    }

    public SceneData Compile(LayerStack stack, KerrCamera camera, double time, bool highQuality, GravitySettings? gravity = null)
    {
        gravity ??= new GravitySettings();
        _frame++;
        var layers = stack.Items.Where(l => l.Visible && l.Opacity > 0).ToList();
        var meshLayers = layers.OfType<MeshLayer>().ToList();

        // ── geometry: build each mesh's tree once, re-skin and refit when its pose moves ──
        foreach (var gone in _meshes.Keys.Where(k => !stack.Items.Contains(k)).ToList()) _meshes.Remove(gone);
        var geometryChanged = false;
        foreach (var m in meshLayers)
        {
            if (!_meshes.TryGetValue(m, out var c))
            {
                c = new MeshCache { Layer = m, Bvh = null!, Pos = (Vector3[])m.Asset.Positions.Clone(), Nrm = (Vector3[])m.Asset.Normals.Clone() };
                if (m.Asset.IsSkinned) { m.Asset.Skin(m.Asset.Pose(m.JointOffset), c.Pos, c.Nrm); c.PoseVersion = m.PoseVersion; }
                c.Bvh = Bvh.Build(c.Pos, m.Asset.Indices);
                _meshes[m] = c; geometryChanged = true;
            }
            if (m.Asset.IsSkinned && c.PoseVersion != m.PoseVersion)
            {
                m.Asset.Skin(m.Asset.Pose(m.JointOffset), c.Pos, c.Nrm);
                c.Bvh.Refit(c.Pos, m.Asset.Indices);
                c.PoseVersion = m.PoseVersion; geometryChanged = true;
            }
        }
        var meshSetKey = string.Join(",", meshLayers.Select(m => m.Id));
        if (meshSetKey != _meshSetKey) PackTextures(meshLayers);
        if (geometryChanged || meshSetKey != _meshSetKey) { PackGeometry(meshLayers); _meshSetKey = meshSetKey; _data.GeometryVersion++; }

        // ── massive bodies: every mesh with mass; one smaller than its horizon is a black hole (no instance: nothing it
        //    emits or reflects can leave) ──
        // wormholes are part of the same gravity; mouths that overlap another mouth cannot be charted and are left out
        var spBodies = FrameProfile.Span("compile.bodies");
        var left = new List<string>();
        var worms = Wormholes.Usable([.. layers.OfType<WormholeLayer>().Select(l => l.State(gravity.LightSpeed))], left);
        var bodies = new List<GravityBody>(); var holeLayers = new HashSet<MeshLayer>();
        foreach (var m in meshLayers.Where(m => m.EffectiveMass > 0))
        {
            var o2w = m.ObjectToWorld(); var c = _meshes[m];
            var (lo, hi) = WorldBounds(c, o2w); var centre = (lo + hi) * .5f;
            double R = 0; foreach (var p in c.Pos) R = Math.Max(R, (Vector3.Transform(p, o2w) - centre).Length());
            var ez = Vector3.Normalize(new Vector3(o2w.M31, o2w.M32, o2w.M33));
            var ex = new Vector3(o2w.M11, o2w.M12, o2w.M13); ex = Vector3.Normalize(ex - Vector3.Dot(ex, ez) * ez);
            // while a body is in a mouth's ball its own gravity acts from that mouth's centre (its field has no form
            // inside the throat)
            if (Wormholes.InsideBall(worms, D3.From(centre), out var side) is var wi and >= 0) centre = worms[wi].Mouth(side).C.ToVector3();
            var b = new GravityBody(m.Id, centre, ex, Vector3.Cross(ez, ex), ez, m.EffectiveMass, m.Spin * m.EffectiveMass, R);
            bodies.Add(b);
            if (b.IsHole) holeLayers.Add(m);
        }
        _data.BodyList = bodies; _data.Bodies = [.. bodies.Select(b => b.Gpu())];
        var disks = new List<GpuDisk>();
        foreach (var d in layers.OfType<AccretionDiskLayer>())
        {
            var bi = bodies.FindIndex(b => b.LayerId == d.TargetLayerId);
            if (bi < 0) continue;
            disks.Add(new GpuDisk { A = new Vector4(bi, (float)d.Inner, (float)d.Outer, (float)d.Temperature), B = new Vector4((float)d.Rate, (float)d.Doppler, (float)d.Brightness, (float)d.Opacity), C = new Vector4(d.Solved ? 1 : 0, 0, 0, 0) });
        }
        _data.Disks = [.. disks];
        // the bodies' field that leaks through each throat
        worms = Wormholes.WithDipoles(worms, bodies);
        _data.WormList = worms; _data.Worms = [.. worms.Select(w => GpuWorm.From(w, time, gravity.LightSpeed))];
        _data.WormTime = time; _data.WormLightSpeed = gravity.LightSpeed; _data.Origin = default; _data.AnchorCamera = camera.Position;
        _data.WormsLeftOut = [.. left.Select(id => stack.Find(id)?.Name ?? id)];
        _data.Stars = (float)layers.OfType<StarFieldLayer>().Sum(l => l.Brightness * l.Opacity);
        _data.StarsFloor = (float)layers.OfType<StarFieldLayer>().Sum(l => l.Floor * l.Opacity);
        _data.StarsFade = (float)layers.OfType<StarFieldLayer>().Select(l => l.Fade).DefaultIfEmpty(0).Max();
        spBodies.Dispose();
        var numerical = gravity.Numerical && bodies.Count > 0 && worms.Count == 0;   // the numerical field does not hold wormholes: superposed instead
        if (numerical)
        {
            if (_field.Solve(bodies, gravity.FieldN)) { if (!ReferenceEquals(_data.Field, _field.Grid)) { _data.Field = _field.Grid; _data.FieldVersion++; } }
            else if (_data.Field.Length > 0) { _data.Field = []; _data.FieldVersion++; }
            _data.FieldLo = _field.Lo; _data.FieldH = _field.H; _data.FieldN = _field.N;
        }
        else _data.FieldN = 0;
        _data.Numerical = numerical;
        // ── motion history: each mesh sampled back in time, so each ray can see it where it was when its light left ──
        //    Light through a wormhole sees the far side at another film time (later by the mouths' offset one way, earlier
        //    the other), and so does a camera that has gone through: the history then runs on past the film time by `lead`.
        var lead = worms.Count > 0 ? Math.Min(60, 2 * worms.Sum(w => Math.Abs(w.Offset)) + Math.Abs(gravity.CameraShift)) : 0;
        if (lead < 1e-6) lead = 0;
        var histK = (gravity.LightSpeed > 0 || lead > 0) && gravity.TransformAt is not null && (time > 0 || lead > 0) ? (lead > 0 ? 64 : 40) : 0;
        var histW = (float)(Math.Min(time, 600) + lead);
        var motion = new List<Matrix4x4>();

        // ── star and planet looks: they draw their meshes as exact spheres (Bodies.metal), so the triangles are hidden ──
        var lookLayers = layers.OfType<BodyLookLayer>().Where(b => b.TargetLayerId is { } id && meshLayers.Any(m => m.Id == id && !holeLayers.Contains(m))).ToList();
        var lookTargets = lookLayers.Select(b => b.TargetLayerId!).ToHashSet();
        var instIndex = new Dictionary<MeshLayer, int>();

        // ── instances and materials, every frame (cheap) ──
        var spInst = FrameProfile.Span("compile.instances+history");
        var meshLights = layers.OfType<LightLayer>().Where(l => l.Type == LightType.MeshEmissive && l.TargetLayerId is not null).ToList();
        var instances = new List<GpuInst>(); var mats = new List<GpuMat>();
        Vector3 sceneLo = new(float.MaxValue), sceneHi = new(float.MinValue);
        foreach (var m in meshLayers)
        {
            if (holeLayers.Contains(m)) continue;
            var c = _meshes[m]; var o2w = InChart(m.ObjectToWorld(), c, worms);
            Matrix4x4.Invert(o2w, out var w2o);
            var (lo, hi) = WorldBounds(c, o2w);
            for (var k = 0; k < histK; k++)
            {
                var tk = HistoryTime(k, histK, histW, (float)lead, time);
                // the sample at the film time is the frame's own transform, the one the instance and a planet's anchor use
                var ok = k == HistoryPresent(histK, (float)lead) ? o2w : InChart(gravity.TransformAt!(m, tk), c, worms);
                Matrix4x4.Invert(ok, out var wk);
                // between this sample and the next older one the mesh went through a wormhole: the kernel takes the nearer
                // of the two instead of a place in between (marked in a slot a rigid transform leaves at zero)
                if (k + 1 < histK && worms.Count > 0 && gravity.JumpedBetween is { } jumped)
                {
                    if (jumped(m, HistoryTime(k + 1, histK, histW, (float)lead, time), tk)) ok.M14 = 1;
                }
                motion.Add(wk); motion.Add(ok);
                var (l2, h2) = WorldBounds(c, ok); lo = Vector3.Min(lo, l2); hi = Vector3.Max(hi, h2);
            }
            sceneLo = Vector3.Min(sceneLo, lo); sceneHi = Vector3.Max(sceneHi, hi);
            var matOffset = mats.Count;
            for (var s = 0; s < m.Asset.Submeshes.Count; s++)
            {
                var sm = m.Asset.Submeshes[s];
                var extraEmit = Vector3.Zero;
                foreach (var ml in meshLights.Where(l => l.TargetLayerId == m.Id && (l.TargetSubmesh < 0 || l.TargetSubmesh == s))) extraEmit += ml.Color * (float)(ml.Intensity * ml.Opacity);
                mats.Add(new GpuMat
                {
                    Base = new Vector4(sm.BaseColor, sm.Opacity * (float)m.SubmeshOpacity[s]),
                    Emit = new Vector4(sm.Emission * (float)m.EmissionScale + extraEmit, Math.Clamp(sm.Roughness, .04f, 1)),
                    Extra = new Vector4(sm.Metallic, sm.AlphaCutoff, 0, 0),
                    TBase = T(sm.BaseColorMap), TOpacity = T(sm.OpacityMap), TRough = T(sm.RoughnessMap), TMetal = T(sm.MetallicMap), TEmit = T(sm.EmissionMap), P0 = lookTargets.Contains(m.Id) ? 1 : -1, P1 = -1, P2 = -1,
                });
                int T(TexSlot t) => t.IsSet && m.Asset.Texcoords.Length > 0 ? new TexSlot(t.Texture + _texBase[m], t.Channel).Packed : -1;
            }
            var (node, tri) = _offsets[m];
            instIndex[m] = instances.Count;
            instances.Add(new GpuInst { W2O = w2o, O2W = o2w, Lo = new Vector4(lo, (float)m.Opacity), Hi = new Vector4(hi, m.SimSheetBody is { } sb && bodies.FindIndex(b => b.LayerId == sb) is var bi and >= 0 ? -(bi + 1) : 1), Node = node, Tri = tri, Mat = matOffset, NMat = m.Asset.Submeshes.Count });
        }
        _data.Instances = [.. instances]; _data.Materials = [.. mats];
        spInst.Dispose();
        var spLooks = FrameProfile.Span("compile.looks");
        var looks = BodyLook.Pack(lookLayers, m => instIndex.TryGetValue(m, out var k) ? k : -1, meshLayers, ObjectSphere);
        _data.Looks = looks.Packed; _data.Worlds = looks.Worlds;
        // the lake maps are cached by (world, seed), so an unchanged scene hands back the same array and nothing re-uploads
        if (!ReferenceEquals(looks.Lakes, _data.Lakes)) { _data.Lakes = looks.Lakes; _data.LakesVersion++; }
        HalogenPack.AnchorAt(_data.Worlds, _data.Looks, _data.Instances, camera.Position);   // halogen planets: per frame, at the camera
        spLooks.Dispose();
        var spRest = FrameProfile.Span("compile.lights+env+custom");
        _data.Motion = [.. motion]; _data.HistK = histK; _data.HistW = histW; _data.HistLead = (float)lead;

        // ── lights ──
        var lights = new List<GpuLight>();
        var shAcc = new Vector3[9]; var ambient = Vector3.Zero; var occlusion = 0.0; var aoDist = 1.5;
        LightLayer? env = null;
        foreach (var l in layers.OfType<LightLayer>())
        {
            var radiance = l.Color * (float)(l.Intensity * l.Opacity);
            var dir = Vector3.Normalize(l.Direction());
            switch (l.Type)
            {
                case LightType.Point:
                    lights.Add(new GpuLight { Type = LightKind.Point, Shadows = l.CastShadows ? 1 : 0, Color = new Vector4(radiance, (float)l.Range), Pos = new Vector4(l.Position, (float)l.Radius) });
                    break;
                case LightType.Spot:
                {
                    var outer = l.ConeAngle * Math.PI / 180; var inner = outer * (1 - l.ConeSoftness);
                    lights.Add(new GpuLight
                    {
                        Type = LightKind.Spot, Shadows = l.CastShadows ? 1 : 0, Color = new Vector4(radiance, (float)l.Range), Pos = new Vector4(l.Position, (float)l.Radius),
                        Dir = new Vector4(dir, (float)Math.Cos(outer)), U = new Vector4(0, 0, 0, (float)Math.Cos(inner)),
                    });
                    break;
                }
                case LightType.Directional:
                    lights.Add(new GpuLight { Type = LightKind.Directional, Shadows = l.CastShadows ? 1 : 0, Color = new Vector4(radiance, 0), Dir = new Vector4(dir, 1) });
                    break;
                case LightType.Area:
                {
                    var (u, v) = Axes(dir);
                    float hu, hv, area;
                    if (l.Shape == AreaShape.Rectangle) { hu = (float)l.Width / 2; hv = (float)l.Height / 2; area = 4 * hu * hv; }
                    else { hu = hv = (float)l.Radius; area = l.Shape == AreaShape.Disk ? MathF.PI * hu * hu : 4 * MathF.PI * hu * hu; }
                    lights.Add(new GpuLight
                    {
                        Type = LightKind.Area, Shape = (int)l.Shape, Shadows = l.CastShadows ? 1 : 0, Color = new Vector4(radiance, (float)l.Range),
                        Pos = new Vector4(l.Position, (float)l.Radius), Dir = new Vector4(dir, 0), U = new Vector4(u * hu, 0), V = new Vector4(v * hv, area),
                    });
                    break;
                }
                case LightType.Environment:
                    env ??= l;
                    var sh = EnvironmentSh(l);
                    for (var i = 0; i < 9; i++) shAcc[i] += sh[i] * (float)(l.Intensity * l.Opacity);
                    break;
                case LightType.MeshEmissive:
                    if (l.TargetLayerId is { } id && meshLayers.FirstOrDefault(m => m.Id == id) is { } target)
                        lights.AddRange(EmitterSamples(_meshes[target], target, l.TargetSubmesh, radiance, l.CastShadows));
                    break;
                case LightType.Ambient:
                    ambient += radiance; occlusion = Math.Max(occlusion, l.Occlusion); aoDist = l.AoDistance;
                    break;
            }
        }
        // every star look lights the scene from where its mesh is: a sphere light of its size and mean disk radiance
        lights.AddRange(looks.Lights);
        // a mesh with nothing to light it gets a soft light from the camera, so an import is never just black
        if (meshLayers.Count > 0 && looks.Lights.Count == 0 && !layers.OfType<LightLayer>().Any(l => l.Type != LightType.MeshEmissive))
        {
            lights.Add(new GpuLight { Type = LightKind.Headlight, Color = new Vector4(new Vector3(.9f, .88f, .85f), 0) });
            ambient += new Vector3(.06f);
        }
        _data.Lights = [.. lights];

        // ── environment map ──
        UpdateEnvironment(env);

        // ── custom shader layers ──
        var customs = layers.OfType<CustomLayer>().Where(c => c.HasVolume || c.HasScreen || c.HasSpacetime || c.HasBackground).ToList();
        var allCustoms = stack.Items.OfType<CustomLayer>().Where(c => c.HasVolume || c.HasScreen || c.HasSpacetime || c.HasBackground).ToList();
        PackCustom(allCustoms, customs);

        ref var su = ref _data.U;
        su.Lo = new Vector4(instances.Count > 0 ? sceneLo : Vector3.Zero, 0); su.Hi = new Vector4(instances.Count > 0 ? sceneHi : Vector3.Zero, 0);
        unsafe { fixed (float* p = su.Sh) for (var i = 0; i < 9; i++) { p[i * 4] = shAcc[i].X; p[i * 4 + 1] = shAcc[i].Y; p[i * 4 + 2] = shAcc[i].Z; p[i * 4 + 3] = 0; } }
        su.Ambient = new Vector4(ambient, (float)occlusion);
        su.NInst = instances.Count; su.NLights = lights.Count;
        su.EnvW = env is null ? 0 : _envW; su.EnvH = env is null ? 0 : _envH; su.EnvSW = env is null ? 0 : _envSW; su.EnvSH = env is null ? 0 : _envSH;
        su.EnvBg = env is { ShowAsBackground: true } ? 1 : 0;
        su.EnvRot = (float)((env?.EnvRotation ?? 0) * Math.PI / 180); su.EnvIntensity = (float)((env?.Intensity ?? 0) * (env?.Opacity ?? 0));
        su.Frame = _frame; su.AoDist = (float)aoDist; su.Time = (float)time;
        su.AreaSamples = highQuality ? 12 : 3; su.AoSamples = occlusion > 0 ? (highQuality ? 10 : 3) : 0;
        su.NVol = customs.Count(c => c.HasVolume); su.NScreen = customs.Count(c => c.HasScreen);
        spRest.Dispose();
        return _data;
    }

    string _meshSetKey = "";
    readonly Dictionary<MeshLayer, (int Node, int Tri)> _offsets = [];

    void PackGeometry(List<MeshLayer> meshLayers)
    {
        _offsets.Clear();
        int nodeCount = 0, triCount = 0;
        foreach (var m in meshLayers) { nodeCount += _meshes[m].Bvh.NodeCount; triCount += m.Asset.TriangleCount; }
        var nodes = new GpuNode[Math.Max(1, nodeCount)]; var tris = new GpuTri[Math.Max(1, triCount)]; var tn = new GpuTriN[Math.Max(1, triCount)]; var tuv = new GpuTriUV[Math.Max(1, triCount)];
        int no = 0, to = 0;
        foreach (var m in meshLayers)
        {
            var c = _meshes[m]; var idx = m.Asset.Indices; var sub = m.Asset.TriangleSubmesh; var uvs = m.Asset.Texcoords;
            _offsets[m] = (no, to);
            for (var i = 0; i < c.Bvh.NodeCount; i++)
            {
                var n = c.Bvh.Nodes[i];
                // inner nodes point at their left child (relative to this mesh's first node), leaves at their first triangle
                nodes[no + i] = new GpuNode { Lo = new Vector4(n.Lo, BitConverter.Int32BitsToSingle(n.LeftOrFirst)), Hi = new Vector4(n.Hi, BitConverter.Int32BitsToSingle(n.Count)) };
            }
            Parallel.For(0, c.Bvh.Order.Length, k =>
            {
                var t = c.Bvh.Order[k];
                Vector3 a = c.Pos[idx[t * 3]], b = c.Pos[idx[t * 3 + 1]], d = c.Pos[idx[t * 3 + 2]];
                tris[to + k] = new GpuTri { V0 = new Vector4(a, BitConverter.Int32BitsToSingle(sub[t])), E1 = new Vector4(b - a, 0), E2 = new Vector4(d - a, 0) };
                tn[to + k] = new GpuTriN { N0 = new Vector4(c.Nrm[idx[t * 3]], 0), N1 = new Vector4(c.Nrm[idx[t * 3 + 1]], 0), N2 = new Vector4(c.Nrm[idx[t * 3 + 2]], 0) };
                if (uvs.Length > 0) tuv[to + k] = new GpuTriUV { A = uvs[idx[t * 3]], B = uvs[idx[t * 3 + 1]], C = uvs[idx[t * 3 + 2]] };
            });
            no += c.Bvh.NodeCount; to += m.Asset.TriangleCount;
        }
        _data.Nodes = nodes; _data.Tris = tris; _data.TriNormals = tn; _data.TriUVs = tuv;
    }

    readonly Dictionary<MeshLayer, int> _texBase = [];

    /// <summary>All mesh layers' textures in one texel buffer (RGBA8, one uint each), with a table of offsets and sizes.</summary>
    void PackTextures(List<MeshLayer> meshLayers)
    {
        _texBase.Clear();
        var table = new List<GpuTex>(); long total = 0;
        foreach (var m in meshLayers) { _texBase[m] = table.Count; foreach (var t in m.Asset.Textures) { table.Add(new GpuTex { Offset = (int)total, Width = t.Width, Height = t.Height }); total += (long)t.Width * t.Height; } }
        var texels = new uint[Math.Max(1, total)];
        var i = 0;
        foreach (var m in meshLayers)
            foreach (var t in m.Asset.Textures)
            {
                System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(t.Rgba).CopyTo(texels.AsSpan(table[i].Offset));
                i++;
            }
        _data.Textures = table.Count > 0 ? [.. table] : [default]; _data.Texels = texels; _data.TextureVersion++;
    }

    static (Vector3 Lo, Vector3 Hi) WorldBounds(MeshCache c, Matrix4x4 o2w)
    {
        var root = c.Bvh.Nodes[0];
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (var i = 0; i < 8; i++)
        {
            var p = Vector3.Transform(new Vector3((i & 1) != 0 ? root.Hi.X : root.Lo.X, (i & 2) != 0 ? root.Hi.Y : root.Lo.Y, (i & 4) != 0 ? root.Hi.Z : root.Lo.Z), o2w);
            lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
        }
        return (lo, hi);
    }

    readonly Dictionary<MeshAsset, (Vector3 Centre, float Radius)> _spheres = [];

    /// <summary>The sphere about a mesh's own origin that holds all its vertices (object space): the body a look draws.</summary>
    (Vector3 Centre, float Radius) ObjectSphere(MeshLayer m)
    {
        if (_spheres.TryGetValue(m.Asset, out var s)) return s;
        float r = 0;
        foreach (var p in m.Asset.Positions) r = MathF.Max(r, p.Length());
        return _spheres[m.Asset] = (Vector3.Zero, r);
    }

    static (Vector3 U, Vector3 V) Axes(Vector3 n)
    {
        var up = MathF.Abs(n.Z) < .95f ? Vector3.UnitZ : Vector3.UnitX;
        var u = Vector3.Normalize(Vector3.Cross(up, n)); var v = Vector3.Cross(n, u);
        return (u, v);
    }

    /// <summary>
    /// A mesh light as a fixed set of points on its surface, chosen by area (same seed every frame so they do not crawl),
    /// each carrying an equal share of the emitted power out of its triangle's front face.
    /// </summary>
    static IEnumerable<GpuLight> EmitterSamples(MeshCache c, MeshLayer m, int submesh, Vector3 radiance, bool shadows)
    {
        const int N = 24;
        var idx = m.Asset.Indices; var o2w = m.ObjectToWorld();
        var tris = idx.Length / 3; if (tris == 0) yield break;
        var cdf = new double[tris]; double total = 0;
        for (var t = 0; t < tris; t++)
        {
            Vector3 a = Vector3.Transform(c.Pos[idx[t * 3]], o2w), b = Vector3.Transform(c.Pos[idx[t * 3 + 1]], o2w), d = Vector3.Transform(c.Pos[idx[t * 3 + 2]], o2w);
            if (submesh < 0 || m.Asset.TriangleSubmesh[t] == submesh) total += Vector3.Cross(b - a, d - a).Length() / 2;
            cdf[t] = total;
        }
        if (total <= 0) yield break;
        var rng = new Random(m.Id.GetHashCode());
        for (var i = 0; i < N; i++)
        {
            var x = (i + rng.NextDouble()) / N * total;
            var t = Array.BinarySearch(cdf, x); if (t < 0) t = ~t; t = Math.Min(t, tris - 1);
            double r1 = Math.Sqrt(rng.NextDouble()), r2 = rng.NextDouble();
            Vector3 a = c.Pos[idx[t * 3]], b = c.Pos[idx[t * 3 + 1]], d = c.Pos[idx[t * 3 + 2]];
            var p = a * (float)(1 - r1) + b * (float)(r1 * (1 - r2)) + d * (float)(r1 * r2);
            var n = Vector3.Normalize(Vector3.TransformNormal(Vector3.Cross(b - a, d - a), o2w));
            if (!float.IsFinite(n.X)) continue;
            var wp = Vector3.Transform(p, o2w);
            yield return new GpuLight
            {
                Type = LightKind.Sample, Shadows = shadows ? 1 : 0,
                Color = new Vector4(radiance * (float)(total / N), 0), Pos = new Vector4(wp + n * 1e-3f, 0), Dir = new Vector4(n, 0),
            };
        }
    }

    // ── Environment ─────────────────────────────────────────────────────────
    int _envW, _envH, _envSW, _envSH;
    readonly Dictionary<string, Vector3[]> _shCache = [];

    Vector3[] EnvironmentSh(LightLayer l)
    {
        var key = EnvKey(l);
        if (_shCache.TryGetValue(key, out var sh)) return sh;
        var (img, w, h) = LoadEnvironment(l, 64, 32, small: true);
        return _shCache[key] = ProjectSh(img, w, h);
    }

    static string EnvKey(LightLayer l) => l.EnvironmentPath is { } p ? "file:" + p : $"sky:{l.Color}:{l.GroundColor}";

    void UpdateEnvironment(LightLayer? env)
    {
        var key = env is null ? null : EnvKey(env);
        if (key == _envKey) return;
        _envKey = key;
        if (env is null) { _data.Env = [Vector4.Zero]; _data.EnvSmall = [Vector4.Zero]; _envW = _envH = _envSW = _envSH = 0; _data.EnvVersion++; return; }
        var (full, w, h) = LoadEnvironment(env, 2048, 1024, small: false);
        var (small, sw, shh) = Downsample(full, w, h, 64, 32);
        _data.Env = full.Select(c => new Vector4(c, 1)).ToArray(); _data.EnvSmall = small.Select(c => new Vector4(c, 1)).ToArray();
        _envW = w; _envH = h; _envSW = sw; _envSH = shh; _data.EnvVersion++;
    }

    /// <summary>The environment as linear RGB, equirectangular with +z up: u from atan2(y, x), v from the pole down.</summary>
    static (Vector3[] Img, int W, int H) LoadEnvironment(LightLayer l, int maxW, int maxH, bool small)
    {
        if (l.EnvironmentPath is { } path && File.Exists(path))
        {
            try
            {
                var (img, w, h) = Path.GetExtension(path).Equals(".hdr", StringComparison.OrdinalIgnoreCase) ? RadianceHdr.Read(path) : LdrImage(path);
                return w > maxW || h > maxH ? Downsample(img, w, h, Math.Min(maxW, w), Math.Min(maxH, h)) : (img, w, h);
            }
            // fall back to the gradient below, but say so: a picture that silently became a gradient looks like a bug in the frame
            catch (Exception ex) { Console.Error.WriteLine($"[mograph] the environment map {path} could not be read ({ex.Message}); the sky gradient is used instead"); }
        }
        int sw = small ? 64 : 256, sh = small ? 32 : 128;
        var sky = l.Color; var ground = l.GroundColor;
        var outImg = new Vector3[sw * sh];
        for (var y = 0; y < sh; y++)
        {
            var z = MathF.Cos((y + .5f) / sh * MathF.PI);
            var c = z >= 0 ? Vector3.Lerp(Vector3.Lerp(sky, Vector3.One, .55f), sky, MathF.Pow(z, .45f)) : Vector3.Lerp(ground * 1.4f, ground, MathF.Pow(-z, .5f));
            for (var x = 0; x < sw; x++) outImg[y * sw + x] = c;
        }
        return (outImg, sw, sh);
    }

    /// <summary>A PNG, JPEG or other 8-bit picture as linear RGB, decoded by ImageIO (no UI framework needed), at full size.</summary>
    static (Vector3[] Img, int W, int H) LdrImage(string path)
    {
        var tex = Mograph.Controls.Layers.TextureDecoder.FromFile(path, int.MaxValue);
        int w = tex.Width, h = tex.Height; var px = tex.Rgba;
        var img = new Vector3[w * h];
        static float Lin(byte b) { var c = b / 255f; return c <= .04045f ? c / 12.92f : MathF.Pow((c + .055f) / 1.055f, 2.4f); }
        for (var i = 0; i < img.Length; i++) img[i] = new Vector3(Lin(px[i * 4]), Lin(px[i * 4 + 1]), Lin(px[i * 4 + 2]));   // RGBA
        return (img, w, h);
    }

    static (Vector3[] Img, int W, int H) Downsample(Vector3[] img, int w, int h, int tw, int th)
    {
        var o = new Vector3[tw * th];
        for (var y = 0; y < th; y++)
            for (var x = 0; x < tw; x++)
            {
                int x0 = x * w / tw, x1 = Math.Max(x0 + 1, (x + 1) * w / tw), y0 = y * h / th, y1 = Math.Max(y0 + 1, (y + 1) * h / th);
                var s = Vector3.Zero; var n = 0;
                for (var yy = y0; yy < y1; yy++) for (var xx = x0; xx < x1; xx++) { s += img[yy * w + xx]; n++; }
                o[y * tw + x] = s / Math.Max(1, n);
            }
        return (o, tw, th);
    }

    /// <summary>Irradiance as nine spherical-harmonic coefficients (Ramamoorthi and Hanrahan), already convolved with cos.</summary>
    static Vector3[] ProjectSh(Vector3[] img, int w, int h)
    {
        var c = new Vector3[9]; double wsum = 0;
        for (var y = 0; y < h; y++)
        {
            var th = (y + .5) / h * Math.PI; var st = Math.Sin(th);
            for (var x = 0; x < w; x++)
            {
                var ph = ((x + .5) / w - .5) * 2 * Math.PI;
                float dx = (float)(st * Math.Cos(ph)), dy = (float)(st * Math.Sin(ph)), dz = (float)Math.Cos(th);
                var L = img[y * w + x] * (float)st; wsum += st;
                c[0] += L * .282095f; c[1] += L * .488603f * dy; c[2] += L * .488603f * dz; c[3] += L * .488603f * dx;
                c[4] += L * 1.092548f * dx * dy; c[5] += L * 1.092548f * dy * dz; c[6] += L * .315392f * (3 * dz * dz - 1);
                c[7] += L * 1.092548f * dx * dz; c[8] += L * .546274f * (dx * dx - dy * dy);
            }
        }
        var norm = (float)(4 * Math.PI / wsum);
        float[] band = [MathF.PI, 2.094395f, 2.094395f, 2.094395f, .785398f, .785398f, .785398f, .785398f, .785398f];
        for (var i = 0; i < 9; i++) c[i] *= norm * band[i] / MathF.PI;   // divide by π: the shader multiplies by albedo
        return c;
    }

    // ── Custom shaders ──────────────────────────────────────────────────────
    void PackCustom(List<CustomLayer> all, List<CustomLayer> visible)
    {
        // compiled in a stable order; hidden ones stay compiled (switched off) so toggling them does not recompile
        var key = string.Join("|", all.Select(c => $"{c.Id}:{c.SourceVersion}:{c.HasVolume}:{c.HasScreen}:{c.HasSpacetime}:{c.HasBackground}"));
        if (key != _data.CustomKey) { _data.CustomKey = key; _data.CustomSource = Generate(all); _data.CustomOrder = all; }
        var order = _data.CustomOrder;
        var headers = new GpuCustomHdr[Math.Max(1, order.Count)];
        var size = 0;
        foreach (var c in order) size += (c.ParamsSize + 15) / 16 * 16;
        var bytes = new byte[Math.Max(16, size)];
        var off = 0;
        for (var i = 0; i < order.Count; i++)
        {
            var c = order[i];
            c.Pack(bytes.AsSpan(off, c.ParamsSize));
            headers[i] = new GpuCustomHdr { Offset = off, Opacity = (float)c.Opacity, On = visible.Contains(c) ? 1 : 0 };
            off += (c.ParamsSize + 15) / 16 * 16;
        }
        _data.CustomParams = bytes; _data.CustomHeaders = headers;
    }

    /// <summary>Each file in its own namespace (so names cannot clash), with #line so compiler errors point into it.</summary>
    internal static string Generate(List<CustomLayer> layers)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < layers.Count; i++)
        {
            var c = layers[i];
            // #include and using lines are already in the prelude; blank them so line numbers stay true
            var src = Regex.Replace(c.Source, @"^\s*(#include\s*<metal_stdlib>|#include\s*<simd/simd.h>|using\s+namespace\s+metal\s*;|#pragma\s+once).*$", "", RegexOptions.Multiline);
            if (!Regex.IsMatch(src, @"struct\s+Params\s*\{")) src = "struct Params { float _unused; };\n" + src;
            sb.Append($"namespace cl{i} {{\n#line 1 \"{Path.GetFileName(c.Path).Replace("\"", "")}\"\n{src}\n}}\n");
        }
        sb.Append("#line 9000 \"generated\"\n");
        sb.Append("static void customVolumes(thread float3& col, thread float& Tr, VolumeIn vin, constant uchar* cp, constant CustomHdr* ch) {\n");
        for (var i = 0; i < layers.Count; i++)
            if (layers[i].HasVolume)
                sb.Append($"    if (ch[{i}].on) {{ float4 v = cl{i}::volume(vin{(layers[i].VolumeTakesParams ? $", *(constant cl{i}::Params*)(cp + ch[{i}].off)" : "")}); float o = ch[{i}].opacity;" +
                          " col += Tr * max(v.rgb, 0.f) * vin.dl * o; Tr *= exp(-max(v.a, 0.f) * vin.dl * o); }\n");
        sb.Append("}\n");
        sb.Append("static float3 customScreens(float3 col, ScreenIn sin, constant uchar* cp, constant CustomHdr* ch) {\n");
        for (var i = 0; i < layers.Count; i++)
            if (layers[i].HasScreen)
                sb.Append($"    if (ch[{i}].on) {{ sin.color = float4(col, 1.f); float4 s = cl{i}::screen(sin{(layers[i].ScreenTakesParams ? $", *(constant cl{i}::Params*)(cp + ch[{i}].off)" : "")}) * ch[{i}].opacity;" +
                          " col = col * (1.f - clamp(s.a, 0.f, 1.f)) + s.rgb; }\n");
        sb.Append("    return col;\n}\n");
        // spacetime: the first visible layer that defines one bends the rays; with none they stay straight
        string P(int i) => $"*(constant cl{i}::Params*)(cp + ch[{i}].off)";
        var st = Enumerable.Range(0, layers.Count).Where(i => layers[i].HasSpacetime).ToList();
        sb.Append("static int stActive(constant CustomHdr* ch) {\n");
        foreach (var i in st) sb.Append($"    if (ch[{i}].on) return {i};\n");
        sb.Append("    return -1;\n}\n");
        sb.Append("static float4 stLower(int s, float4 v, float3 x, constant uchar* cp, constant CustomHdr* ch) {\n");
        foreach (var i in st) sb.Append($"    if (s == {i}) return cl{i}::metric_lower(v, x, {P(i)});\n");
        sb.Append("    return flatLower(v);\n}\n");
        sb.Append("static float4 stObserver(int s, float3 x, constant uchar* cp, constant CustomHdr* ch) {\n");
        foreach (var i in st) sb.Append($"    if (s == {i}) return cl{i}::observer(x, {P(i)});\n");
        sb.Append("    return float4(1.f, 0.f, 0.f, 0.f);\n}\n");
        sb.Append("static int stTrace(int s, thread Ray& r, thread float4& e, thread float& te, constant uchar* cp, constant CustomHdr* ch) {\n");
        foreach (var i in st) sb.Append($"    if (s == {i}) return cl{i}::trace(r, e, te, {P(i)});\n");
        sb.Append("    return flatTrace(r, e, te);\n}\n");
        sb.Append("static float3 customBackground(float3 d, thread bool& has, constant uchar* cp, constant CustomHdr* ch) {\n");
        for (var i = 0; i < layers.Count; i++)
            if (layers[i].HasBackground) sb.Append($"    if (ch[{i}].on) {{ has = true; return cl{i}::background(d, {P(i)}); }}\n");
        sb.Append("    return float3(0.f);\n}\n");
        return sb.ToString();
    }
}

/// <summary>Radiance RGBE (.hdr) images, flat or run-length encoded.</summary>
internal static class RadianceHdr
{
    public static (Vector3[] Img, int W, int H) Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var pos = 0;
        string Line() { var s = pos; while (pos < bytes.Length && bytes[pos] != '\n') pos++; var l = Encoding.ASCII.GetString(bytes, s, pos - s); pos++; return l; }
        var first = Line();
        if (!first.StartsWith("#?", StringComparison.Ordinal)) throw new InvalidDataException("Not a Radiance HDR file.");
        while (Line().Length > 0) { }
        var res = Line().Split(' ', StringSplitOptions.RemoveEmptyEntries);   // "-Y h +X w"
        int h = int.Parse(res[1]), w = int.Parse(res[3]);
        var img = new Vector3[w * h];
        var scan = new byte[w * 4];
        for (var y = 0; y < h; y++)
        {
            if (w >= 8 && w < 32768 && bytes[pos] == 2 && bytes[pos + 1] == 2 && (bytes[pos + 2] & 0x80) == 0)
            {
                pos += 4;
                for (var ch = 0; ch < 4; ch++)
                    for (var x = 0; x < w;)
                    {
                        int count = bytes[pos++];
                        if (count > 128) { count -= 128; var v = bytes[pos++]; for (var k = 0; k < count; k++) scan[(x++) * 4 + ch] = v; }
                        else for (var k = 0; k < count; k++) scan[(x++) * 4 + ch] = bytes[pos++];
                    }
            }
            else { Array.Copy(bytes, pos, scan, 0, w * 4); pos += w * 4; }
            for (var x = 0; x < w; x++)
            {
                var e = scan[x * 4 + 3];
                var f = e == 0 ? 0 : MathF.ScaleB(1f, e - 136);
                img[y * w + x] = new Vector3(scan[x * 4] * f, scan[x * 4 + 1] * f, scan[x * 4 + 2] * f);
            }
        }
        return (img, w, h);
    }
}
