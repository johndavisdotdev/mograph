using System.Numerics;
using System.Runtime.InteropServices;
using Mograph.Controls.Layers;
using Mograph.Controls.Preview;

namespace Mograph.Controls.Swarm;

// The swarm's GPU structs: each matches its twin in Swarm.metal byte for byte.

[StructLayout(LayoutKind.Sequential)]
internal struct GpuSwarmMat { public Vector4 Base, Emit; public int Drive, P0, P1, P2; }

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuSwarmScene
{
    public int N, NMesh, NSprite, NMat;
    public float Sigma, PlumeJ0, PaintL, C;
    public Vector4 PlumeCol, ShellCol, Lo, Hi;
    public int SpriteRoot, NPart, PartsPerCraft, NNozzles;
    public float Time, Shift, Pad2, Pad3;
    public fixed byte Mats[64 * 48];
    public void SetMat(int i, GpuSwarmMat m) { fixed (byte* p = Mats) ((GpuSwarmMat*)p)[i] = m; }
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct GpuSwarmCraft
{
    public Matrix4x4 W2C, C2W;
    public Vector4 Lo, Hi, Vel, Ch0, Ch1, Ch2, Aux0;
    public fixed float Kick[16 * 4];   // per-socket kickback trims (16 × float4)
    public fixed float Noz[64 * 4]; public fixed float Axis[64 * 4];   // position, radius; direction, drive
}

[StructLayout(LayoutKind.Sequential)]
internal struct GpuSwarmPart { public Matrix4x4 L2C, C2L; public Vector4 Lo, Hi; public int Node, Tri, NTri, Pad; }

[StructLayout(LayoutKind.Sequential)]
internal struct GpuSwarmTri { public Vector4 V0, E1, E2, N0, N1, N2; }

[StructLayout(LayoutKind.Sequential)]
internal struct GpuSwarmSprite { public Vector4 Info, J; }

/// <summary>The swarm's buffers for one frame (25–31). <see cref="Empty"/>: no swarm, nothing beyond the header is read.</summary>
public sealed class SwarmGpu
{
    internal GpuSwarmScene Scene;
    internal GpuSwarmCraft[] Crafts = [];
    internal GpuSwarmPart[] Parts = [];
    internal GpuNode[] Nodes = [];
    internal GpuSwarmTri[] Tris = [];
    internal Vector4[] Track = [];
    internal GpuSwarmSprite[] Sprites = [];
    internal int GeometryVersion;
    public static SwarmGpu Empty => new();
    public int MeshCount => Scene.NMesh;
    public int SpriteCount => Scene.NSprite;
}

/// <summary>
/// Packs the swarm for a frame (Rulings 9, 11, 13, 14). A craft is a mesh when its 14 m span is over half a pixel at its
/// distance, else a point sprite. Mesh craft are posed at their clip time and placed where they were when their light
/// left (film time less their straight-line light time); sprites carry their track over the last second before that, so
/// the kernel finds each one at the ray's own retarded time. Every position is world less the frame's origin, in double.
/// </summary>
public static class SwarmPack
{
    /// <summary>Ruling 42: full multi-part meshes while a craft spans at least this many pixels; below it, the
    /// flux-matched sprite. 0.5 px was the geometric switch (Ruling 11), but a 98-part, 1 M-triangle craft needs a
    /// threshold that keeps a crew of hundreds interactive.</summary>
    public const double LodPixels = 24, Span = 14, SigmaPixels = .6, PlumeRadius = .6, PlumePerBurn = 30, PlumeContrast = 20, Window = 1;
    public static int SwarmSpriteLeaf = 4;
    /// <summary>Nozzles the GPU takes per craft (the Keystone contract: a main, its arm pods and any RCS); v2 has 39.</summary>
    public const int MaxNozzles = 64;
    public static readonly Vector3 Xenon = new(.45f, .55f, 1f), ShellColour = new(.62f, .5f, 1f);
    const float ShellBrightness = .05f;   // × the paint (face, each crossing); the limb up to 12× that (Ruling 23)
    /// <summary>∫₀¹ e^{−3u} (0.5 + u)² du, the plume cone's length integral (Ruling 36).</summary>
    static readonly double ConeIntegral = Enumerable.Range(0, 20000).Sum(i => { var u = (i + .5) / 20000; return Math.Exp(-3 * u) * (.5 + u) * (.5 + u) / 20000; });
    /// <summary>Tests: draw every craft as a mesh (true) or a sprite (false) whatever its size; null: by size (Ruling 11).</summary>
    internal static readonly AsyncLocal<bool?> ForceMesh = new();

    sealed class AssetGpu
    {
        public GpuNode[] Nodes = []; public GpuSwarmTri[] Tris = [];
        public (int Node, int Tri, int NTri, Vector3 Lo, Vector3 Hi)[] Part = [];
        public Vector3[] Dirs = [];        // 162 view directions (craft axes)
        public Vector3[] Suns = [];        // 162 sun directions (craft axes)
        public Vector3[] Refl = [];        // [view × 162 + sun]: Σ over the visible surface of brdf·(n·l)·dA (m², rgb)
        public Vector3[] Glow = [];        // [view × 6 + drive]: the visible area of each glowing material class × its colour (m²)
        public int Version;
    }
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<KeystoneAsset, AssetGpu> Assets = new();
    static int _versions;

    static AssetGpu Geometry(KeystoneAsset a) => Assets.GetValue(a, k =>
    {
        var g = new AssetGpu { Version = Interlocked.Increment(ref _versions) };
        var nodes = new List<GpuNode>(); var tris = new List<GpuSwarmTri>(); var parts = new List<(int, int, int, Vector3, Vector3)>();
        foreach (var p in k.Parts)
        {
            var nb = nodes.Count; var tb = tris.Count;
            for (var i = 0; i < p.Bvh.NodeCount; i++)
            {
                var n = p.Bvh.Nodes[i];
                nodes.Add(new GpuNode { Lo = new Vector4(n.Lo, BitConverter.Int32BitsToSingle(n.LeftOrFirst)), Hi = new Vector4(n.Hi, BitConverter.Int32BitsToSingle(n.Count)) });
            }
            foreach (var ti in p.Bvh.Order)
            {
                Vector3 v0 = p.Pos[p.Indices[ti * 3]], v1 = p.Pos[p.Indices[ti * 3 + 1]], v2 = p.Pos[p.Indices[ti * 3 + 2]];
                tris.Add(new GpuSwarmTri
                {
                    V0 = new Vector4(v0, p.TriMaterial[ti]), E1 = new Vector4(v1 - v0, 0), E2 = new Vector4(v2 - v0, 0),
                    N0 = new Vector4(p.Nrm[p.Indices[ti * 3]], 0), N1 = new Vector4(p.Nrm[p.Indices[ti * 3 + 1]], 0), N2 = new Vector4(p.Nrm[p.Indices[ti * 3 + 2]], 0),
                });
            }
            parts.Add((nb, tb, p.Bvh.Order.Length, p.Bvh.Nodes[0].Lo, p.Bvh.Nodes[0].Hi));
        }
        g.Nodes = [.. nodes]; g.Tris = [.. tris]; g.Part = [.. parts];
        // the craft as a sprite sees it (brace pose, 3 s): for each view direction, the surface it sees (an orthographic
        // depth-buffered raster at 6 cm), and for each sun direction the light that surface sends back diffusely
        // (self-shadowing and specular glints are left out)
        var pose = k.PartPose(ClipSchedule.Brace, 3.0);
        var tri = new List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N, int Mat, double W)>();
        // a large asset (Keystone v2: millions of triangles) is sampled for the table, every step-th triangle standing
        // for the step it takes; the raster's cells stay at most 512² (Ruling 41)
        var triTotal = k.Parts.Sum(p => p.Indices.Length / 3);
        var step = Math.Max(1, triTotal / 200_000);
        for (var pi = 0; pi < k.Parts.Count; pi++)
        {
            var p = k.Parts[pi];
            for (var t = 0; t < p.Indices.Length / 3; t += step)
            {
                Vector3 a0 = Vector3.Transform(p.Pos[p.Indices[t * 3]], pose[pi]), a1 = Vector3.Transform(p.Pos[p.Indices[t * 3 + 1]], pose[pi]), a2 = Vector3.Transform(p.Pos[p.Indices[t * 3 + 2]], pose[pi]);
                var n = Vector3.Cross(a1 - a0, a2 - a0); if (n.LengthSquared() < 1e-14f) continue;
                tri.Add((a0, a1, a2, Vector3.Normalize(n), p.TriMaterial[t], step));
            }
        }
        var dirs = Sphere(162); var suns = Sphere(162); var refl = new Vector3[dirs.Length * suns.Length]; var glow = new Vector3[dirs.Length * 6];
        float half = k.SpanMetres <= 30 ? 12 : k.SpanMetres * .75f, cell = k.SpanMetres <= 30 ? .06f : 2 * half / 512; var N = (int)(2 * half / cell);
        Parallel.For(0, dirs.Length, di =>
        {
            var v = dirs[di]; var e1 = Vector3.Normalize(Vector3.Cross(MathF.Abs(v.Z) < .9f ? Vector3.UnitZ : Vector3.UnitX, v)); var e2 = Vector3.Cross(v, e1);
            var depth = new float[N * N]; Array.Fill(depth, float.MinValue); var who = new int[N * N]; Array.Fill(who, -1);
            for (var ti = 0; ti < tri.Count; ti++)
            {
                var (A, B, C, _, _, _) = tri[ti];
                float ax = (Vector3.Dot(A, e1) + half) / cell, ay = (Vector3.Dot(A, e2) + half) / cell, bx = (Vector3.Dot(B, e1) + half) / cell, by = (Vector3.Dot(B, e2) + half) / cell, cx = (Vector3.Dot(C, e1) + half) / cell, cy = (Vector3.Dot(C, e2) + half) / cell;
                float az = Vector3.Dot(A, v), bz = Vector3.Dot(B, v), cz = Vector3.Dot(C, v);
                int x0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ax, MathF.Min(bx, cx)))), x1 = Math.Min(N - 1, (int)MathF.Ceiling(MathF.Max(ax, MathF.Max(bx, cx))));
                int y0 = Math.Max(0, (int)MathF.Floor(MathF.Min(ay, MathF.Min(by, cy)))), y1 = Math.Min(N - 1, (int)MathF.Ceiling(MathF.Max(ay, MathF.Max(by, cy))));
                var den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy); if (MathF.Abs(den) < 1e-12f) continue;
                for (var y = y0; y <= y1; y++)
                    for (var x = x0; x <= x1; x++)
                    {
                        float px = x + .5f, py = y + .5f;
                        var w0 = ((by - cy) * (px - cx) + (cx - bx) * (py - cy)) / den; var w1 = ((cy - ay) * (px - cx) + (ax - cx) * (py - cy)) / den; var w2 = 1 - w0 - w1;
                        if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                        var z = w0 * az + w1 * bz + w2 * cz;   // towards the viewer: larger is nearer
                        if (z > depth[y * N + x]) { depth[y * N + x] = z; who[y * N + x] = ti; }
                    }
            }
            var acc = new Vector3[suns.Length];
            foreach (var ti in who)
            {
                if (ti < 0) continue;
                var (_, _, _, n, mi, wt) = tri[ti];
                { var gm = k.Materials[mi]; if (gm.Drive != EmitDrive.None) glow[di * 6 + (int)gm.Drive] += gm.Emit * (cell * cell * (float)wt); }
                if (Vector3.Dot(n, v) < 0) n = -n;   // both sides render
                var m = k.Materials[mi]; var diff = m.Base * (1 - m.Metallic); var f0 = Vector3.Lerp(new Vector3(.04f), m.Base, m.Metallic);
                for (var si = 0; si < suns.Length; si++) acc[si] += Brdf(n, v, suns[si], diff, f0, Math.Clamp(m.Roughness, .04f, 1)) * (float)wt;
            }
            for (var si = 0; si < suns.Length; si++) refl[di * suns.Length + si] = acc[si] * (cell * cell);
        });
        g.Dirs = dirs; g.Suns = suns; g.Refl = refl; g.Glow = glow;
        return g;
    });

    /// <summary>Kerr.metal's brdf (× N·L) on the CPU: Lambert plus GGX with Schlick's Fresnel.</summary>
    static Vector3 Brdf(Vector3 N, Vector3 V, Vector3 L, Vector3 diff, Vector3 F0, float rough)
    {
        var NL = Vector3.Dot(N, L); if (NL <= 0) return Vector3.Zero;
        var H = Vector3.Normalize(L + V); float NH = MathF.Max(Vector3.Dot(N, H), 0), NV = MathF.Max(Vector3.Dot(N, V), 1e-3f), VH = MathF.Max(Vector3.Dot(V, H), 0);
        float a = rough * rough, a2 = a * a, dd = NH * NH * (a2 - 1) + 1;
        var D = a2 / (MathF.PI * dd * dd);
        var F = F0 + (Vector3.One - F0) * MathF.Pow(1 - VH, 5);
        var kk = (rough + 1) * (rough + 1) / 8; var vis = .25f / ((NL * (1 - kk) + kk) * (NV * (1 - kk) + kk));
        return (diff / MathF.PI + D * F * vis) * NL;
    }

    static Vector3[] Sphere(int n)
    {
        var list = new List<Vector3>();
        // a Fibonacci sphere of n directions
        var golden = Math.PI * (3 - Math.Sqrt(5));
        for (var k = 0; k < n; k++) { var z = 1 - 2 * (k + .5) / n; var r = Math.Sqrt(1 - z * z); list.Add(new Vector3((float)(r * Math.Cos(golden * k)), (float)(r * Math.Sin(golden * k)), (float)z)); }
        return [.. list];
    }

    /// <summary>A packed craft's sockets and kick trims (tests read the flybys' four pod plumes).</summary>
    internal static (Vector4[] Noz, Vector4[] Axis, float[] Kick) SocketData(GpuSwarmCraft c)
    {
        var noz = new Vector4[MaxNozzles]; var ax = new Vector4[MaxNozzles]; var kick = new float[MaxNozzles];
        unsafe
        {
            float* np = c.Noz, ap = c.Axis, kp = c.Kick;
            for (var i = 0; i < MaxNozzles; i++)
            {
                noz[i] = new Vector4(np[i * 4], np[i * 4 + 1], np[i * 4 + 2], np[i * 4 + 3]);
                ax[i] = new Vector4(ap[i * 4], ap[i * 4 + 1], ap[i * 4 + 2], ap[i * 4 + 3]);
                kick[i] = kp[i];
            }
        }
        return (noz, ax, kick);
    }

    /// <summary>The scene's light at a point (rebased): irradiance (rgb, per unit radiance scale) and the direction to its
    /// strongest source. Sphere lights (the star looks): E = π L (R/d)²; point lights: I/d².</summary>
    internal static (Vector3 E, Vector3 Dir) Sunlight(GpuLight[] lights, Vector3 p)
    {
        var E = Vector3.Zero; var dir = Vector3.UnitZ; var best = -1f;
        foreach (var l in lights)
        {
            Vector3 e; Vector3 to;
            if (l.Type == LightKind.Area && l.Shape == 2) { var v = new Vector3(l.Pos.X, l.Pos.Y, l.Pos.Z) - p; var d2 = MathF.Max(v.LengthSquared(), l.Pos.W * l.Pos.W); e = new Vector3(l.Color.X, l.Color.Y, l.Color.Z) * (MathF.PI * l.Pos.W * l.Pos.W / d2); to = Vector3.Normalize(v); }
            else if (l.Type == LightKind.Point) { var v = new Vector3(l.Pos.X, l.Pos.Y, l.Pos.Z) - p; e = new Vector3(l.Color.X, l.Color.Y, l.Color.Z) / MathF.Max(v.LengthSquared(), 1e-12f); to = Vector3.Normalize(v); }
            else if (l.Type == LightKind.Directional) { e = new Vector3(l.Color.X, l.Color.Y, l.Color.Z); to = -new Vector3(l.Dir.X, l.Dir.Y, l.Dir.Z); }
            else continue;
            E += e; var m = e.X + e.Y + e.Z; if (m > best) { best = m; dir = to; }
        }
        return (E, dir);
    }

    /// <summary>A craft's radiant intensity towards a direction as a sprite: its sunlit body (the diffuse light its visible
    /// surface sends back, from the per-asset table) and its plumes (∫ j dV). Radiance·m² (the kernel divides by the distance in metres²).</summary>
    internal static Vector3 Intensity(KeystoneAsset a, Craft c, ChannelState ch, Vector3 E, Vector3 sun, Vector3 toCam, float plumeJ0, float paintL)
    {
        var g = Geometry(a);
        // the view direction in craft axes (z nose, y up)
        var z = c.Nose.ToVector3(); var y = c.Up.ToVector3(); var x = Vector3.Cross(y, z);
        var v = new Vector3(Vector3.Dot(toCam, x), Vector3.Dot(toCam, y), Vector3.Dot(toCam, z));
        var s3 = new Vector3(Vector3.Dot(sun, x), Vector3.Dot(sun, y), Vector3.Dot(sun, z));
        // the table's two nearest-direction entries, blended by angle (view nearest; sun by its four nearest)
        static int Near(Vector3[] d, Vector3 q) { var bi = 0; var bd = -2f; for (var i = 0; i < d.Length; i++) { var c = Vector3.Dot(d[i], q); if (c > bd) { bd = c; bi = i; } } return bi; }
        // blended over the table's nearby directions (angular weights), view and sun alike
        var vi = Near(g.Dirs, v);
        Vector3 body = Vector3.Zero; float wsum = 0;
        for (var di = 0; di < g.Dirs.Length; di++)
        {
            var cv = Vector3.Dot(g.Dirs[di], v); if (cv < .9f) continue;
            var wv = MathF.Pow(cv, 60);
            for (var si = 0; si < g.Suns.Length; si++)
            {
                var cs = Vector3.Dot(g.Suns[si], s3); if (cs < .9f) continue;
                var wgt = wv * MathF.Pow(cs, 60); body += g.Refl[di * g.Suns.Length + si] * wgt; wsum += wgt;
            }
        }
        body = wsum > 0 ? body / wsum * E : Vector3.Zero;
        // its own glow, as Swarm.metal's swEmit drives it (in units of the sunlit paint's radiance)
        double charge = ch.Charge, burn = ch.Burn, pulse = ch.Pulse, heat = ch.Heat;
        double[] kd = [0, 3 * charge, 30 * burn + 2 * heat, .6 * heat * heat, 8 * burn + 1.5 * heat * heat, 3 * charge + 60 * pulse];
        for (var d = 1; d < 6; d++) body += g.Glow[vi * 6 + d] * (float)(kd[d] * paintL);
        var plume = Vector3.Zero;
        // the pulse shell, when it is out: its faint violet radiance over the sphere's area (the sprite's share)
        if (ch.Shell > .05 && ch.Pulse > 0) plume += ShellColour * (float)(.05 * paintL * ch.Pulse * 2 * Math.PI * ch.Shell * ch.Shell);
        foreach (var so in a.Nozzles)
        {
            if (so.Name == "dock_service" || so.Kind == "emitter") continue;   // markers and the pulse, not thrusters
            var drive = so.Drive > 5 ? (so.Channel.StartsWith("kick") ? 2 : 1) * ch.Extra(so.Drive - 6) : ch.Burn;
            var R = so.Radius; var L = PlumePerBurn * drive * (R / PlumeRadius);
            // ∫ j dV over this cone: j0 drive L ∫₀¹ e^{−3u} π R² (0.5 + u)² / 2 du (the Gaussian's cross-section is π r²/2)
            plume += Xenon * (float)(plumeJ0 * drive * L * Math.PI * R * R / 2 * ConeIntegral);
        }
        return body + plume;
    }

    /// <summary>Pack the swarm at film time t for a camera at <paramref name="camera"/> (world, double), with the frame's
    /// origin, pixel angle (radians), light speed, the light the frame has (rebased) and the camera's wormhole time shift.</summary>
    public static SwarmGpu Pack(SwarmRuntime rt, double t, D3 origin, D3 camera, double pix, double c) => Pack(rt, t, origin, camera, pix, c, [], 0);

    /// <param name="holes">The holes' centres (world) and masses at the film time: a sprite within 60 M of one carries a full
    /// second of track (light from near a horizon arrives with long delays), the rest a quarter.</param>
    internal static SwarmGpu Pack(SwarmRuntime rt, double t, D3 origin, D3 camera, double pix, double c, GpuLight[] lights, double shift, IReadOnlyList<(D3 C, double M)>? holes = null)
    {
        if (rt.Crafts.Count == 0) return SwarmGpu.Empty;
        var a = rt.Asset;
        var bracePose = a.PartPose(ClipSchedule.Brace, 3.0);
        var es = a.Nozzles.FirstOrDefault(n => n.Kind == "emitter");
        var shellCentre = es.Kind == "emitter"
            ? Vector3.Transform(es.Local, bracePose[a.PartOfJoint(es.Joint)])
            : Vector3.Transform((a.Bounds.Min + a.Bounds.Max) / 2, bracePose[a.PartOfJoint(a.JointNames.ToList().IndexOf("body") is var bj and >= 0 ? bj : 0)]);
        if (a.Nozzles.Count > MaxNozzles) throw new InvalidOperationException($"{a.Nozzles.Count} nozzles on the craft; the engine takes up to {MaxNozzles}"); var geo = Geometry(a); var tr = rt.Tracks; var ch = a.Channels;
        var gpu = new SwarmGpu { GeometryVersion = geo.Version, Tris = geo.Tris };
        var w = rt.WormAt(t);
        Vector3 R(D3 p) => (p - origin).ToVector3();
        // the paint's radiance in the calm at the hero's station: the brightness every emission is measured against
        var (Eh, _) = Sunlight(lights, R(rt.Crafts[0].Station));
        var paintL = MathF.Max(.7f * (Eh.X * .2126f + Eh.Y * .7152f + Eh.Z * .0722f) / MathF.PI, 1e-12f);
        // the core's line-of-sight radiance at the nozzle, j0 · r(0) √(π/2), is PlumeContrast × the paint's (Ruling 14)
        var plumeJ0 = (float)(PlumeContrast * paintL / (.5 * PlumeRadius * Math.Sqrt(Math.PI / 2)));
        var crafts = new List<GpuSwarmCraft>(); var parts = new List<GpuSwarmPart>(); var sprites = new List<(GpuSwarmSprite S, Vector3 Lo, Vector3 Hi, Vector4[] Track)>();
        var todo = new List<(Craft Cr, CraftSample St, double Tr0, double D, double K, ClipState Cs)>();
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var cr in rt.RenderCrafts)
        {
            // where the craft was when the light now arriving left it (straight-line light time; the kernel refines
            // a sprite's to the ray's own time). A flyby is on its own powered path and is always a full mesh (Ruling 46).
            var craftPose = rt.PoseAt(cr, t, camera, c);
            if (craftPose is not { } pv) continue;
            var st = pv.Sample; var tr0 = pv.Time; var cs = pv.Clip;
            var D = (st.X - camera).Length;
            var mouth = w.Mouth(cr.Mouth); var rho = (st.X - mouth.C).Length;
            // craft metres per unit at the craft: proper metres (Ruling 19) over the craft scale (Ruling 38: a craft drawn S×
            // larger is S× larger in every length, its surfaces and plume cores as bright, its flux S² larger)
            var k = SwarmRuntime.MetresPerUnit * SwarmPlan.Psi(w, rho) / rt.Layer.CraftScale;
            var mesh = pv.Flyby || (ForceMesh.Value ?? a.SpanMetres / (D * k) > LodPixels * pix);
            if (st.Gone && !mesh) { /* a sprite may still show light from before the crossing */ }
            else if (st.Gone) continue;
            if (mesh)
            {
                var pose = a.PartPose(cs.Clip, cs.ClipTime);
                var z = pv.Nose; var y = pv.Up; var x = D3.Cross(y, z);
                var X = st.X - origin; var s = 1 / k;
                var c2w = new Matrix4x4((float)(x.X * s), (float)(x.Y * s), (float)(x.Z * s), 0, (float)(y.X * s), (float)(y.Y * s), (float)(y.Z * s), 0,
                    (float)(z.X * s), (float)(z.Y * s), (float)(z.Z * s), 0, (float)X.X, (float)X.Y, (float)X.Z, 1);
                // world → craft: p_c = ((p − X)·x, (p − X)·y, (p − X)·z) k, its translation in double
                var tx = -D3.Dot(X, x) * k; var ty = -D3.Dot(X, y) * k; var tz = -D3.Dot(X, z) * k;
                var w2c = new Matrix4x4((float)(x.X * k), (float)(y.X * k), (float)(z.X * k), 0, (float)(x.Y * k), (float)(y.Y * k), (float)(z.Y * k), 0,
                    (float)(x.Z * k), (float)(y.Z * k), (float)(z.Z * k), 0, (float)tx, (float)ty, (float)tz, 1);
                // the kickback trims (Ruling 40): the arms hold the craft against the pulse's recoil and the local tide
                var kickValues = new float[MaxNozzles]; Array.Fill(kickValues, 1f); var trimCh = cs.Ch;
                if (rt.TideAt is { } tideAt && a.Nozzles.Any(n => n.Kind is not "main" and not "emitter" && n.Name != "dock_service"))
                {
                    var arms = SwarmTrim.Arms(a, pose);
                    var (ext, tau) = tideAt(cr, tr0);
                    var trm = SwarmTrim.ForCraft(arms, new D3(0, 0, 1), ext, cs.Ch.Pulse, D3.From(shellCentre), cr.Id * 1009 + 17, tau);
                    var nominal = Math.Max(SwarmTrim.PulseKick * cs.Ch.Pulse, .004) / Math.Max(arms.Count, 1);
                    var kickLocal = new float[a.Nozzles.Count]; var ai = 0;
                    for (var ni = 0; ni < a.Nozzles.Count; ni++)
                    {
                        var so = a.Nozzles[ni];
                        if (so.Kind is not "pod" || so.Name == "dock_service") { kickLocal[ni] = 1; continue; }   // only the arms take kickback trims
                        var effort = trm.Thrust[ai] / Math.Max(nominal, 1e-9);
                        kickLocal[ni] = (float)Math.Clamp(effort, .2, 2.5);
                        // per-arm timing: the asset's kickT phase where it has one (the v2 contract), else the trim's own
                        var ct = a.Channels.ExtraNames.ToList().IndexOf(so.ChannelT);
                        var offset = ct >= 0 ? (cs.Ch.Extra(ct) - .5) * .12 : trm.StartOffset[ai];
                        if (Math.Abs(offset) > 1e-6)
                        {
                            var off = ClipSchedule.At(cr, tr0 - offset, rt.Timeline, ch).Ch;
                            float Drv(ChannelState q) => so.Drive > 5 ? (float)q.Extra(so.Drive - 6) : (float)q.Burn;
                            var now = Drv(cs.Ch); if (now > 1e-4) kickLocal[ni] *= Math.Clamp(Drv(off) / now, 0, 3);
                        }
                        ai++;
                    }
                    // the asset's own per-arm channels (kick_1…): set to the effort, for its driven bones and plumes
                    double e0 = trimCh.E0, e1 = trimCh.E1, e2 = trimCh.E2, e3 = trimCh.E3;
                    ai = 0;
                    for (var ni = 0; ni < a.Nozzles.Count; ni++)
                    {
                        var so = a.Nozzles[ni];
                        if (so.Kind is "main" or "emitter" || so.Name == "dock_service") continue;
                        var ci = a.Channels.ExtraNames.ToList().IndexOf(so.Channel);
                        if (ci >= 0) { var v = .5 * kickLocal[ni]; if (ci == 0) e0 = v; else if (ci == 1) e1 = v; else if (ci == 2) e2 = v; else e3 = v; kickLocal[ni] = 1; }
                        ai++;
                    }
                    trimCh = new ChannelState(trimCh.Charge, trimCh.Burn, trimCh.Pulse, trimCh.Rcs, trimCh.Heat, trimCh.Shell, e0, e1, e2, e3);
                    Array.Copy(kickLocal, kickValues, kickLocal.Length);
                }
                var reach = Math.Max(a.SpanMetres, Math.Max(Math.Max(18, PlumePerBurn * cs.Ch.Burn + 9), cs.Ch.Shell + 6)) * s;
                var bl = (X - new D3(reach, reach, reach)).ToVector3(); var bh = (X + new D3(reach, reach, reach)).ToVector3();
                lo = Vector3.Min(lo, bl); hi = Vector3.Max(hi, bh);
                var g = new GpuSwarmCraft
                {
                    W2C = w2c, C2W = c2w, Lo = new Vector4(bl, BitConverter.Int32BitsToSingle(parts.Count)), Hi = new Vector4(bh, (float)k),
                    Vel = new Vector4((st.V * (1 / c)).ToVector3(), (float)PlumePerBurn),
                    Ch0 = new Vector4((float)cs.Ch.Charge, (float)cs.Ch.Burn, (float)cs.Ch.Pulse, (float)cs.Ch.Rcs),
                    Ch1 = new Vector4((float)cs.Ch.Heat, (float)cs.Ch.Shell, a.ShellMetres, 0),
                    Ch2 = new Vector4((float)trimCh.Extra(0), (float)trimCh.Extra(1), (float)trimCh.Extra(2), (float)trimCh.Extra(3)),
                    Aux0 = new Vector4((float)shellCentre.X, (float)shellCentre.Y, (float)shellCentre.Z, 0),
                };
                unsafe
                {
                    float* kp = g.Kick, np = g.Noz, ap = g.Axis;
                    for (var ki = 0; ki < MaxNozzles; ki++) kp[ki] = kickValues[ki];
                    for (var n = 0; n < a.Nozzles.Count; n++)
                    {
                        var so = a.Nozzles[n]; var m = pose[a.PartOfJoint(so.Joint)];
                        var no = new Vector4(Vector3.Transform(so.Local, m), so.Radius);
                        var ax = new Vector4(Vector3.Normalize(Vector3.TransformNormal(so.Axis, m)), so.Kind == "emitter" || so.Name == "dock_service" ? 0 : so.Drive);
                        for (var cc = 0; cc < 4; cc++) { np[n * 4 + cc] = no[cc]; ap[n * 4 + cc] = ax[cc]; }
                    }
                }
                crafts.Add(g);
                for (var p = 0; p < a.Parts.Count; p++)
                {
                    var l2c = pose[p]; Matrix4x4.Invert(l2c, out var c2l);
                    var (nb, tb, nt, plo, phi) = geo.Part[p];
                    Vector3 qlo = new(float.MaxValue), qhi = new(float.MinValue);
                    for (var q = 0; q < 8; q++) { var v = Vector3.Transform(new Vector3((q & 1) != 0 ? phi.X : plo.X, (q & 2) != 0 ? phi.Y : plo.Y, (q & 4) != 0 ? phi.Z : plo.Z), l2c); qlo = Vector3.Min(qlo, v); qhi = Vector3.Max(qhi, v); }
                    parts.Add(new GpuSwarmPart { L2C = l2c, C2L = c2l, Lo = new Vector4(qlo - new Vector3(1e-3f), 0), Hi = new Vector4(qhi + new Vector3(1e-3f), 0), Node = nb, Tri = tb, NTri = nt });
                }
                continue;
            }
            todo.Add((cr, st, tr0, D, k, cs));
        }
        // the sprites, in parallel (each is independent), kept in the craft's order
        var made = new (GpuSwarmSprite S, Vector3 Lo, Vector3 Hi, Vector4[] Track)?[todo.Count];
        Parallel.For(0, todo.Count, ti =>
        {
            var (cr, st, tr0, D, k, cs) = todo[ti];
            made[ti] = Sprite(cr, st, tr0, D, k, cs);
        });
        foreach (var m in made) if (m is { } mm) sprites.Add(mm);
        (GpuSwarmSprite S, Vector3 Lo, Vector3 Hi, Vector4[] Track)? Sprite(Craft cr, CraftSample st, double tr0, double D, double k, ClipState cs)
        {
            // a sprite: its intensity towards the camera, and its track up to its light time
            var Xr = R(st.X);
            var (E, sun) = Sunlight(lights, Xr);
            var toCam = Vector3.Normalize((camera - st.X).ToVector3());
            var J = Intensity(a, cr, cs.Ch, E, sun, toCam, plumeJ0, paintL);
            if (J.X + J.Y + J.Z <= 0) return null;
            // the track back over the light times its rays may have: a full second for a craft near a hole or going within it
            // (the delay of light from near a horizon runs long), a quarter for the rest (the delays along other paths)
            var goneAt = tr.GoneAt(cr.Id) ?? double.MaxValue;
            var nearHole = holes?.Any(hm => (st.X - hm.C).Length < 60 * hm.M + .35 * c * (t - tr0 + Window)) ?? true;
            var window = nearHole || goneAt < tr0 + Window ? Window : .25;
            var t1 = Math.Min(tr0 + .05, goneAt);
            // before the dynamics window the craft holds its station: its window is the frame's own (a still sample)
            var t0 = tr0 <= tr.TFree ? tr0 : Math.Max(tr0 - window, tr.TFree);
            if (t1 < t0) return null;
            // times are from the film time (the kernel's ray times are), so float keeps them to a microsecond
            Vector4[] track; var info = new Vector4(0, 1, (float)(t0 - t), SwarmTracks.Rate);
            var moved = (tr.At(cr.Id, t0).X - tr.At(cr.Id, Math.Max(t0, Math.Min(t1, tr0))).X).Length;
            var pad = 5 * SigmaPixels * pix * D;
            if (t1 <= tr.TFree || moved < .05 * pix * D)
            {
                if (st.Gone) return null;
                track = [new Vector4(Xr, 0), new Vector4((st.V * (1 / c)).ToVector3(), 0)];
            }
            else
            {
                var n = Math.Max(2, (int)Math.Ceiling((t1 - t0) * SwarmTracks.Rate) + 1);
                track = new Vector4[2 * n];
                for (var q = 0; q < n; q++) { var sq = tr.At(cr.Id, Math.Min(t0 + (double)q / SwarmTracks.Rate, t1)); track[2 * q] = new Vector4(R(sq.X), 0); track[2 * q + 1] = new Vector4((sq.V * (1 / c)).ToVector3(), 0); }
                info.Y = n;
            }
            Vector3 slo = new(float.MaxValue), shi = new(float.MinValue);
            for (var q = 0; q < track.Length; q += 2) { var p3 = new Vector3(track[q].X, track[q].Y, track[q].Z); slo = Vector3.Min(slo, p3); shi = Vector3.Max(shi, p3); }
            slo -= new Vector3((float)pad); shi += new Vector3((float)pad);
            return (new GpuSwarmSprite { Info = info, J = new Vector4(J, (float)k) }, slo, shi, track);
        }
        // the sprites' tree: one box per sprite (its track's bounds, padded by 5σ at its distance)
        var nodes = new List<GpuNode>(geo.Nodes);
        var spriteRoot = -1; var ordered = new List<GpuSwarmSprite>(); var trackAll = new List<Vector4>();
        if (sprites.Count > 0)
        {
            var pos = new Vector3[sprites.Count * 3]; var idx = new int[sprites.Count * 3];
            for (var i = 0; i < sprites.Count; i++) { pos[i * 3] = sprites[i].Lo; pos[i * 3 + 1] = sprites[i].Hi; pos[i * 3 + 2] = (sprites[i].Lo + sprites[i].Hi) / 2; idx[i * 3] = i * 3; idx[i * 3 + 1] = i * 3 + 1; idx[i * 3 + 2] = i * 3 + 2; }
            var bvh = Bvh.Build(pos, idx, SwarmSpriteLeaf);
            spriteRoot = nodes.Count;
            for (var i = 0; i < bvh.NodeCount; i++)
            {
                var n = bvh.Nodes[i];
                var first = n.Count > 0 ? n.LeftOrFirst : n.LeftOrFirst + spriteRoot;   // inner nodes: absolute child index
                nodes.Add(new GpuNode { Lo = new Vector4(n.Lo, BitConverter.Int32BitsToSingle(first)), Hi = new Vector4(n.Hi, BitConverter.Int32BitsToSingle(n.Count)) });
            }
            // buffer 30: the sprites first (two float4 each), then their samples
            foreach (var si in bvh.Order)
            {
                var sp = sprites[si]; sp.S.Info.X = sprites.Count + trackAll.Count / 2;
                trackAll.AddRange(sp.Track); ordered.Add(sp.S);
            }
            trackAll.InsertRange(0, ordered.SelectMany(o => new[] { o.Info, o.J }));
        }
        gpu.Crafts = [.. crafts]; gpu.Parts = [.. parts]; gpu.Nodes = [.. nodes]; gpu.Sprites = [.. ordered]; gpu.Track = [.. trackAll];
        ref var sc = ref gpu.Scene;
        sc.N = crafts.Count + ordered.Count; sc.NMesh = crafts.Count; sc.NSprite = ordered.Count; sc.NMat = Math.Min(64, a.Materials.Count);
        sc.Sigma = (float)(SigmaPixels * pix); sc.PlumeJ0 = plumeJ0; sc.PaintL = paintL; sc.C = (float)c;
        sc.PlumeCol = new Vector4(Xenon, (float)PlumeRadius); sc.ShellCol = new Vector4(ShellColour, ShellBrightness);
        sc.Lo = new Vector4(crafts.Count > 0 ? lo : Vector3.Zero, 0); sc.Hi = new Vector4(crafts.Count > 0 ? hi : Vector3.Zero, 0);
        sc.SpriteRoot = spriteRoot; sc.NPart = parts.Count; sc.PartsPerCraft = a.Parts.Count; sc.NNozzles = a.Nozzles.Count; sc.Time = 0; sc.Shift = (float)shift;
        for (var i = 0; i < sc.NMat; i++)
        {
            var m = a.Materials[i];
            sc.SetMat(i, new GpuSwarmMat { Base = new Vector4(m.Base, m.Metallic), Emit = new Vector4(m.Emit, m.Roughness), Drive = (int)m.Drive });
        }
        return gpu;
    }
}
