using System.Diagnostics;
using System.Numerics;
using Mograph.Controls.Preview;
using Mograph.Controls.Preview.Bodies;
using Mograph.Controls.Preview.Relativity;
using Xunit.Abstractions;

namespace Mograph.Tests;

/// <summary>
/// The halogen planet's terrain: Halogen.metal's height field and ray march, compiled on their own with their probe kernels,
/// against the C# twin (<see cref="HalogenTerrain"/>, in double). The anchor keeps metre detail exact at planet scale; the
/// integer hash keeps it from repeating; the march meets the terrain where a fine march does, even at grazing angles.
/// </summary>
public class HalogenTerrainTests(ITestOutputHelper log)
{
    static readonly HalogenWorld W = new();            // 3390 km, peaks 25 km, rifts 9 km, seed 1
    const double Pix = 5.45e-4;                        // rad: 1920 px over 60°
    static double R => W.RadiusKm;

    static D3 RandomDir(Random r)
    {
        while (true)
        {
            var v = new D3(2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1, 2 * r.NextDouble() - 1);
            var l = v.Length;
            if (l > .1 && l <= 1) return v * (1 / l);
        }
    }

    /// <summary>A random unit vector tangent to the sphere at q.</summary>
    static D3 Tangent(D3 q, Random r)
    {
        var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
        var e2 = D3.Cross(q, e1);
        var a = 2 * Math.PI * r.NextDouble();
        return e1 * Math.Cos(a) + e2 * Math.Sin(a);
    }

    /// <summary>A vector as the GPU gets it (each component rounded to float).</summary>
    static D3 F(D3 v) => new((float)v.X, (float)v.Y, (float)v.Z);
    static Vector4 V(D3 v, double w) => new((float)v.X, (float)v.Y, (float)v.Z, (float)w);

    /// <summary>The world block: unanchored, or anchored at a camera (object space, planet radii).</summary>
    internal static GpuWorld WorldAt(D3 camera) => World(camera);

    static GpuWorld World(D3? camera = null)
    {
        var g = HalogenPack.Pack(W, 3100);
        if (camera is { } c) HalogenTerrain.AnchorInto(ref g, W, c);
        return g;
    }

    /// <summary>
    /// The erosion filter's basin-depth plane for <see cref="W"/>, and every world block pointed at it: the buffer the
    /// shader reads the fade from, as BodyLooks publishes it.
    /// <para>The lake levels that precede it in a frame's buffer are not here — no height reads them — but Lake.Y and
    /// Lake.Z must still be the lake map's own dimensions, because the shader derives the plane's grid from them by
    /// HalogenErosion.DepthStep. Without a plane at all (Lake.W &lt; 0) the shader erodes nothing (Ruling BO), and with
    /// the wrong grid it would read the wrong basins and disagree with the twin by up to 1.7 km.</para>
    /// </summary>
    internal static float[] Plane(GpuWorld[] gs)
    {
        var map = HalogenLakes.Of(W);
        var plane = HalogenErosion.Of(W);
        for (var i = 0; i < gs.Length; i++)
            gs[i].Lake = new LookInfo { X = 0, Y = map.Width, Z = map.Height, W = 0 };
        return plane.Km;
    }

    /// <summary>Where a ray from o (|o| inside the outer shell) leaves the shell: out through its top, or down into its
    /// floor, whichever comes first (planet radii).</summary>
    static double ShellEnd(D3 o, D3 d)
    {
        var (inner, outer) = HalogenTerrain.Shell(W);
        double b = D3.Dot(o, d), c = D3.Dot(o, o);
        var t = -b + Math.Sqrt(b * b - (c - outer * outer));
        var disc = b * b - (c - inner * inner);
        if (disc > 0 && -b - Math.Sqrt(disc) > 0) t = Math.Min(t, -b - Math.Sqrt(disc));
        return t;
    }

    /// <summary>The fine reference march in double (ledger Ruling T): steps of max(1 m, a quarter pixel), each sample's
    /// detail faded by the footprint pix·t as the probe's is, the first sign change bisected to the bottom.</summary>
    static (bool Hit, double T) FineMarch(D3 o, D3 d, double t1, double pix)
    {
        double G(double t) { var p = o + d * t; var r = p.Length; return r - 1 - HalogenTerrain.HeightKm(W, p * (1 / r), pix * t) / R; }
        double t0 = 0, g0 = G(0);
        if (g0 <= 0) return (true, 0);
        while (t0 < t1)
        {
            var t = Math.Min(t0 + Math.Max(1e-3 / R, .25 * pix * t0), t1);
            if (G(t) <= 0)
            {
                double lo = t0, hi = t;
                for (var i = 0; i < 40; i++) { var m = .5 * (lo + hi); if (G(m) > 0) lo = m; else hi = m; }
                return (true, .5 * (lo + hi));
            }
            t0 = t;
        }
        return (false, t1);
    }

    /// <summary>Halogen.metal compiled on its own, with its probe kernels: without fast math, or with the Kerr kernel's
    /// own compile options (fast math on), as it runs when spliced into the kernel.</summary>
    internal sealed unsafe class Probe(MetalCompute m, string label) : IDisposable
    {
        readonly MetalCompute _m = m;

        /// <summary>Halogen.metal compiled on its own (after HalogenProbe.metal's structs), without fast math or with the
        /// Kerr kernel's options.</summary>
        public Probe(bool kernelOptions) : this(kernelOptions
            ? MetalCompute.WithKernelOptions("Mograph.Controls.HalogenProbe.metal", "Mograph.Controls.Halogen.metal")
            : new("Mograph.Controls.HalogenProbe.metal", "Mograph.Controls.Halogen.metal"), kernelOptions ? "Kerr's options" : "no fast math") { }

        /// <summary>The probe kernels from the Kerr kernel's own library: its whole source (Kerr.metal, Bodies.metal and
        /// Halogen.metal spliced in, the custom layers as a scene without any), compiled with its options, as the renderer
        /// compiles it (only the probes' pipelines are made, not the kernel's).</summary>
        [System.Runtime.Versioning.SupportedOSPlatform("macos")]
        public static Probe InKerrsLibrary() =>
            new(MetalCompute.FromSource(MetalKerrRenderer.KernelSource().Replace("// @@CUSTOM_LAYERS@@", SceneCompiler.Generate([])), kernelOptions: true,
                kernelPrefix: "halogen_"), "Kerr's library");

        public override string ToString() => label;

        nint Worlds(GpuWorld[] worlds)
        {
            var b = _m.Buffer(worlds.Length * sizeof(GpuWorld));
            var p = MetalCompute.Ptr<GpuWorld>(b);
            for (var i = 0; i < worlds.Length; i++) p[i] = worlds[i];
            return b;
        }
        nint Floats<T>(T[] v) where T : unmanaged
        {
            var b = _m.Buffer(v.Length * sizeof(T));
            var p = MetalCompute.Ptr<T>(b);
            for (var i = 0; i < v.Length; i++) p[i] = v[i];
            return b;
        }

        /// <summary>Heights (km; the probe's hi + lo). Per point two float4s: (x, y, z, footprint), (anchored, world, mode,
        /// erosion); xyz is the unit direction, or anchored the point relative to its world's anchor; mode 0 as the march
        /// chooses, 1 float, 2 df64; erosion 0 on, 1 off.</summary>
        public double[] Heights(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 8);
            var b = _m.Begin(); b.Run("halogen_height_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new double[n];
            for (var i = 0; i < n; i++) r[i] = (double)o[2 * i] + o[2 * i + 1];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>Normals (halNormal). Per point two float4s: (x, y, z, footprint), (anchored, world, 0, 0); xyz a point
        /// on the ground, or anchored that point relative to its world's anchor.</summary>
        public D3[] Normals(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_normal_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new D3[n];
            for (var i = 0; i < n; i++) r[i] = new D3(o[i].X, o[i].Y, o[i].Z);
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>March results (t, hit, steps, 0). Per ray three float4s: (o, t0), (d, t1), (pix, anchored, world, 0).</summary>
        public Vector4[] March(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 3;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_march_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The land gradient and the erosion delta (halogen_grad_probe). Per point two float4s: (x, y, z,
        /// footprint), (anchored, world, mode, 0) — mode 0 as the heights choose (the df64 pass on the precise path), 1 the
        /// float pass. Out per point (gradient, soft land km) and (|tangential gradient|, delta km, basin depth km,
        /// |g|/|g_t|).</summary>
        public (D3 Grad, double SoftKm, double SlopeLen, double DeltaKm, double DepthKm, double Fade)[] Gradients(
            GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 32);
            var b = _m.Begin(); b.Run("halogen_grad_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (D3, double, double, double, double, double)[n];
            for (var i = 0; i < n; i++)
                r[i] = (new D3(o[2 * i].X, o[2 * i].Y, o[2 * i].Z), o[2 * i].W,
                    o[2 * i + 1].X, o[2 * i + 1].Y, o[2 * i + 1].Z, o[2 * i + 1].W);
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The gully ladder laid across a given gradient, before the fade (halogen_gully_probe, unanchored,
        /// float). Per point two float4s: (x, y, z, footprint), (gradient xyz km per radian, world). Out per point the
        /// carve (km) and the slope the ladder leaves (km per radian).</summary>
        public (double DeltaKm, D3 Left)[] Gullies(GpuWorld[] worlds, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var ib = Floats(input);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_gully_probe", n, n, wb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (double, D3)[n];
            for (var i = 0; i < n; i++) r[i] = (o[i].X, new D3(o[i].Y, o[i].Z, o[i].W));
            _m.Free(wb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>halTurn, the shader's copy of Bodies.metal's lkTurn, row-major (9 floats); its table of Tᵏ, halTurnPow
        /// (22 × 9); the table's rest for the land octaves, halTurnPowLo (11 × 9); then halSlopeBound, halMaxSteps,
        /// halPreciseFp, halBasePix and halMaxStepsCeil; then the strata's eight (halStrataKm, halStrataDip,
        /// halStrataHard, halStrataAmp, halStrataOcts, halStrataFade, halStrataGateLo, halStrataGateHi); halNoLake; the
        /// erosion filter's sixteen; halPreciseGradFp; and Mars' two spectral regimes' nine (halDetailGain, halShortGain,
        /// halShortFrom, halHighGain, halHighFrom, halHighAmp, halHighLo, halHighHi, halLHighland); and the plains
        /// roughness's two (halPlainGain, halPlainAmp); halNoiseSlopeRms.</summary>
        public float[] Turn()
        {
            const int n = 9 + 22 * 9 + 11 * 9 + 5 + 8 + 1 + 16 + 1 + 9 + 2 + 1;
            var ob = _m.Buffer(n * 4);
            var b = _m.Begin(); b.Run("halogen_turn_probe", n, n, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new float[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(ob);
            return r;
        }

        /// <summary>The lake map as the shader reads it (halogen_lake_probe). Per point two float4s: (x, y, z, 0) a unit
        /// direction, (world, 0, 0, 0); out (level km, frozen, has a lake, the cell read).</summary>
        public Vector4[] Lakes(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input); var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_lake_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The valley gas pool at a direction (halogen_pool_probe, Task 6c). Per point two float4s: (x, y, z, ground
        /// km) a unit direction and the altitude to measure from, (world, 0, 0, 0); out (top km, thickness km, the pool's
        /// own vertical Cl₂ column from that altitude up to its top in 10²⁰ cm⁻², the share of it the wet weight leaves) — all zero
        /// where no pool stands.</summary>
        public Vector4[] Pools(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input); var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_pool_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>One ray through the air, the pool and onto the surface, in linear sRGB before any exposure, tone map or
        /// clamp (halogen_pool_view_probe, Bodies.metal, so Kerr's own library only; Ruling DA). Per ray five float4s:
        /// (o xyz planet radii, look index), (d xyz, world index), (the direction to the star, its angular radius),
        /// (irradiance rgb, 0), (the surface's altitude km, the liquid standing on it km, 0, 0). Out per ray: the radiance
        /// reaching the camera, the volume's own in-scatter, the surface's radiance before the camera side, and the bare
        /// ground (the same surface with no air on either side).</summary>
        public (Vector3 Radiance, Vector3 InScatter, Vector3 Surface, Vector3 Bare)[] PoolView(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 5;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 64);
            var b = _m.Begin(); b.Run("halogen_pool_view_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
            var r = new (Vector3, Vector3, Vector3, Vector3)[n];
            for (var i = 0; i < n; i++) r[i] = (V3(o[4 * i]), V3(o[4 * i + 1]), V3(o[4 * i + 2]), V3(o[4 * i + 3]));
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        /// <summary>A terrain point's lighting (halogen_light_probe, Bodies.metal, so Kerr's own library only; Task 7), in
        /// linear sRGB before any exposure, tone map or clamp (Ruling DA), the camera at the point (no camera-side air).
        /// Per point five float4s: (q xyz the unit direction, look index), (V xyz toward the viewer, world index), (the
        /// direction to the star, its angular radius), (irradiance rgb, the terms: 1 sky, 2 AO, 4 bounce, 8 shadow),
        /// (footprint in planet radii, 0, 0, 0). The point is the terrain at q, unanchored.</summary>
        /// <summary>Storms (halStorm). Per point two float4s: (x, y, z, altitude km), (time s, footprint, world, mode); xyz
        /// the unit direction. Mode 0: (dust, ice, 0, 0), the extinction per km at the point; mode 1: the vertical
        /// column's optical depths from under the rifts to over the tops, (dust, ice, total, 0).</summary>
        public Vector4[] Storm(GpuWorld[] worlds, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var ib = Floats(input);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_storm_probe", n, n, wb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The halogen air along a ray with storms (halogen_storm_air_probe). Per ray four float4s: (start in planet
        /// radii, look), (direction, world), (to the star, its angular radius), (irradiance, mode): 0 the clear air
        /// (halAirClear), 1 halAirPiece with the storms' dust and ice masked, 2 halAirPiece. Out three: (radiance, 1 if
        /// the ray had a storm span), (transmittance, u0), (Ncl, τR, u1, 0).</summary>
        public Vector4[] StormAir(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 4;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 3 * 16);
            var b = _m.Begin(); b.Run("halogen_storm_air_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[3 * n];
            for (var i = 0; i < 3 * n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        /// <summary>The storms' depth toward the star (halogen_storm_light_probe): per point (x, time), (l, mode); mode 0 the
        /// frame's halStormToStar, 1 its unbranched twin. World 0.</summary>
        public float[] StormLight(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 4);
            var b = _m.Begin(); b.Run("halogen_storm_light_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new float[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>halSoftShadow and its branched repro (halogen_shadow_repro_probe): per point (q, fp), (l, mode), (ang, 0,
        /// 0, 0); mode 0 the shipped function, 1 halSoftShadowBranchedRepro. Out (S, occ). World 0.</summary>
        public Vector4[] ShadowRepro(GpuWorld[] worlds, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 3;
            var wb = Worlds(worlds); var lb = Floats(lakes.Length > 0 ? lakes : [0f]); var ib = Floats(input);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_shadow_repro_probe", n, n, wb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(lb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The star as the lens sees it over a halogen planet (halogen_star_probe, Bodies.metal, so Kerr's own
        /// library only; Task 8a). Per case four float4s: (camera direction, height over the terrain km), (to the star, its
        /// angular radius), (the star's mean colour, 1 to march the terrain), (look, world, 0, 0). Out: V per unit of the
        /// mean colour, the disc's share over the skyline, the centre line's angular clearance (rad), the zenith cosine the
        /// light comes from, its Cl₂ column, and the terrain's height under the camera (km).</summary>
        public (Vector3 V, float Share, float Clear, float MuV, float Ns, float GroundKm)[] Star(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 4;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 2 * 16);
            var b = _m.Begin(); b.Run("halogen_star_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (Vector3, float, float, float, float, float)[n];
            for (var i = 0; i < n; i++)
                r[i] = (new(o[2 * i].X, o[2 * i].Y, o[2 * i].Z), o[2 * i].W, o[2 * i + 1].X, o[2 * i + 1].Y, o[2 * i + 1].Z, o[2 * i + 1].W);
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        /// <summary>Camera rays' linear radiance over the terrain (halogen_view_probe, Bodies.metal; which pixels see sky). Per ray
        /// four float4s: (o planet radii, look), (d, world), (to the star, its angular radius), (irradiance, the pixel's
        /// angle). Out: the radiance, whether the ray met the ground, the camera side's in-scatter and the distance
        /// to the ground (or out of the air; planet radii).</summary>
        public (Vector3 L, bool Ground, Vector3 InScatter, float Dist)[] View(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 4;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 2 * 16);
            var b = _m.Begin(); b.Run("halogen_view_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (Vector3, bool, Vector3, float)[n];
            for (var i = 0; i < n; i++)
                r[i] = (new(o[2 * i].X, o[2 * i].Y, o[2 * i].Z), o[2 * i].W > .5f, new(o[2 * i + 1].X, o[2 * i + 1].Y, o[2 * i + 1].Z), o[2 * i + 1].W);
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        /// <summary>halSegHit on one segment of a ray (halogen_seghit_probe, Bodies.metal, so Kerr's own library only; Task 8,
        /// Ruling DZ). Per case four float4s: (a, look), (b, world), (the camera, the pixel's angle), (lo, hi, first, 0).
        /// Out: whether it hit, th (the segment's parameter) and wet (km).</summary>
        public (bool Hit, float Th, float WetKm)[] SegHit(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 4;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 16);
            var b = _m.Begin(); b.Run("halogen_seghit_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (bool, float, float)[n];
            for (var i = 0; i < n; i++) r[i] = (o[i].X > .5f, o[i].Y, o[i].Z);
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        public LightOut[] Light(GpuWorld[] worlds, GpuLook[] looks, float[] lakes, Vector4[] input)
        {
            int n = input.Length / 5;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 9 * 16);
            var b = _m.Begin(); b.Run("halogen_light_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            static Vector3 V3(Vector4 v) => new(v.X, v.Y, v.Z);
            var r = new LightOut[n];
            for (var i = 0; i < n; i++)
            {
                var p = o + 9 * i;
                r[i] = new LightOut(V3(p[0]), V3(p[1]), V3(p[2]), V3(p[3]), p[0].W, p[1].W, p[3].W, V3(p[4]), p[4].W, V3(p[5]), p[5].W,
                    V3(p[6]), p[6].W, V3(p[7]), p[7].W, p[8].X, p[8].Y);
            }
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        /// <summary>The march's step cap, halMaxStepsFor, for each pixel size.</summary>
        public int[] Caps(float[] pix)
        {
            int n = pix.Length;
            var ib = Floats(pix); var ob = _m.Buffer(n * 4);
            var b = _m.Begin(); b.Run("halogen_cap_probe", n, n, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<int>(ob);
            var r = new int[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The shading's dropped slope (halogen_dropped_probe). Per point two float4s: (x, y, z, fp) a unit
        /// direction and a footprint, (world, 0, 0, 0); out halDroppedSlope.</summary>
        public float[] Dropped(GpuWorld[] worlds, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var ib = Floats(input); var ob = _m.Buffer(n * 4);
            var b = _m.Begin(); b.Run("halogen_dropped_probe", n, n, wb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new float[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(wb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>Each world's terrain shell (halShell): its floor and its top, in planet radii.</summary>
        public (float Inner, float Outer)[] Shells(GpuWorld[] worlds)
        {
            int n = worlds.Length;
            var wb = Worlds(worlds); var ob = _m.Buffer(n * 8);
            var b = _m.Begin(); b.Run("halogen_shell_probe", n, n, wb, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new (float, float)[n];
            for (var i = 0; i < n; i++) r[i] = (o[2 * i], o[2 * i + 1]);
            _m.Free(wb); _m.Free(ob);
            return r;
        }

        /// <summary>The df64 primitives on pairs (a, b): (TwoSum hi, lo, TwoProd hi, lo), (a/b hi, lo, √a hi, lo).</summary>
        public Vector4[] Df(Vector2[] pairs)
        {
            int n = pairs.Length;
            var ib = Floats(pairs); var ob = _m.Buffer(n * 32);
            var b = _m.Begin(); b.Run("halogen_df_probe", n, n, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new Vector4[2 * n];
            for (var i = 0; i < 2 * n; i++) r[i] = o[i];
            _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The air at a point (halogen_air_probe). Per sample two float4s: (altitude km, zenith cosine μ, the Cl₂
        /// column N in 10²⁰ cm⁻², the Rayleigh depth τR at 550 nm), (world, source colour rgb — the linear-sRGB colour
        /// <c>halCl2Light</c> carries). Out per sample: the density (10²⁰ cm⁻² per planet radius), the slant column to
        /// space, the temperature (K) and the Cl₂ scale height (km); then the three tables' transmittance of (N, τR) —
        /// rgb-flat, xyz-flat, xyz-rayleigh; then <c>halCl2Light</c> of the source colour at (N, τR), flat then
        /// Rayleigh-weighted.</summary>
        public (double Density, double Column, double TempK, double ScaleKm, Vector3 Flat, Vector3 XyzFlat, Vector3 XyzRay,
            Vector3 LightFlat, Vector3 LightRay)[] Air(GpuWorld[] worlds, Vector4[] input)
        {
            int n = input.Length / 2;
            var wb = Worlds(worlds); var ib = Floats(input); var ob = _m.Buffer(n * 96);
            var b = _m.Begin(); b.Run("halogen_air_probe", n, n, wb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (double, double, double, double, Vector3, Vector3, Vector3, Vector3, Vector3)[n];
            static Vector3 V(Vector4 v) => new(v.X, v.Y, v.Z);
            for (var i = 0; i < n; i++)
                r[i] = (o[6 * i].X, o[6 * i].Y, o[6 * i].Z, o[6 * i].W, V(o[6 * i + 1]), V(o[6 * i + 2]), V(o[6 * i + 3]),
                    V(o[6 * i + 4]), V(o[6 * i + 5]));
            _m.Free(wb); _m.Free(ib); _m.Free(ob);
            return r;
        }

        /// <summary>The air's own constants, in the order <c>halogen_airconst_probe</c> writes them: the triple point, the
        /// liquid fit's A, B and C, the fusion enthalpy, the gas constant, the blocked-column sentinel, the quadrature's
        /// panels and nodes, then the two colour matrices row-major (xyz→linear sRGB, then its inverse).</summary>
        public float[] AirConstants()
        {
            const int n = 9 + 9 + 9 + 1;
            var ob = _m.Buffer(n * 4);
            var b = _m.Begin(); b.Run("halogen_airconst_probe", n, n, ob); b.Commit();
            var o = MetalCompute.Ptr<float>(ob);
            var r = new float[n];
            for (var i = 0; i < n; i++) r[i] = o[i];
            _m.Free(ob);
            return r;
        }

        /// <summary>The halogen air along one ray, in linear sRGB before any exposure, tone map or clamp (Ruling DA;
        /// halogen_air_sky_probe, which lives in Bodies.metal and so is only in Kerr's own library). Per ray four float4s:
        /// (o xyz in planet radii, look index), (direction xyz unit, world index), (the direction to the star xyz, its
        /// angular radius), (irradiance rgb, 0). Out per ray: the signed in-scattered radiance, the camera-side
        /// transmittance at the end of the path, and the ray state (Ncl, τR) it finished with.</summary>
        public (Vector3 Radiance, Vector3 Transmittance, double Ncl, double TauR)[] Sky(GpuWorld[] worlds, GpuLook[] looks,
            float[] lakes, Vector4[] input)
        {
            int n = input.Length / 4;
            var wb = Worlds(worlds); var ib = Floats(input); var lkb = Floats(looks); var lb = Floats(lakes.Length > 0 ? lakes : [0f]);
            var ob = _m.Buffer(n * 48);
            var b = _m.Begin(); b.Run("halogen_air_sky_probe", n, n, wb, lkb, lb, ib, ob); b.Commit();
            var o = MetalCompute.Ptr<Vector4>(ob);
            var r = new (Vector3, Vector3, double, double)[n];
            for (var i = 0; i < n; i++)
                r[i] = (new Vector3(o[3 * i].X, o[3 * i].Y, o[3 * i].Z), new Vector3(o[3 * i + 1].X, o[3 * i + 1].Y, o[3 * i + 1].Z),
                    o[3 * i + 2].X, o[3 * i + 2].Y);
            _m.Free(wb); _m.Free(ib); _m.Free(lkb); _m.Free(lb); _m.Free(ob);
            return r;
        }

        public void Dispose() => _m.Dispose();
    }

    /// <summary>halogen_light_probe's answer for one point: the surface radiance (all the terms asked for), its direct,
    /// sky and bounce parts, the sky visibility V (cosine-weighted, of the hemisphere over the normal), the star's
    /// visible fraction S, the blocked fraction (terrain and the ground under the horizontal), the albedo, the height
    /// (km), the irradiance a surface square to the star gets through the star-side air, N·l, the horizontal sky
    /// irradiance, the distance (km) to the occluder that binds the shadow, the normal and the curvature.</summary>
    internal readonly record struct LightOut(Vector3 Radiance, Vector3 Direct, Vector3 Sky, Vector3 Bounce, float V, float S,
        float Blocked, Vector3 Rho, float HKm, Vector3 EPerp, float MuL, Vector3 ESky, float OccluderKm, Vector3 N, float Curv, float StormT, float Anchored);

    /// <summary>The probes: Halogen.metal without fast math and with the kernel's own options, and the Kerr kernel's own
    /// library (its whole source and options).</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    internal static Probe[] Probes() => [new(false), new(true), Probe.InKerrsLibrary()];

    [Fact]
    public void ProbeStructs_AreKerrs_AndTheTurnsAreLkTurns()
    {
        if (!OperatingSystem.IsMacOS()) return;
        static string Res(string name)
        {
            using var s = typeof(MetalKerrRenderer).Assembly.GetManifestResourceStream(name)!;
            return new StreamReader(s).ReadToEnd();
        }
        static string Structs(string src) =>
            System.Text.RegularExpressions.Regex.Replace(
                string.Join("\n", src.Split('\n').Where(l => l.StartsWith("struct Octave") || l.StartsWith("struct World"))), @"\s+", " ");
        Assert.Equal(Structs(Res("Mograph.Controls.Kerr.metal")), Structs(Res("Mograph.Controls.HalogenProbe.metal")));
        using var probe = new Probe(false);
        var turn = probe.Turn();
        Assert.Equal(HalogenTerrain.Turn, turn[..9]);
        Assert.Equal(HalogenTerrain.TurnPowers, turn[9..207]);
        Assert.Equal(HalogenTerrain.TurnPowersLo, turn[207..306]);
        Assert.Equal(HalogenTerrain.Turn, HalogenTerrain.TurnPowers.Skip(9).Take(9));
        Assert.Equal([HalogenTerrain.SlopeBound, HalogenTerrain.MaxSteps, HalogenTerrain.PreciseFootprint, HalogenTerrain.BasePix,
            HalogenTerrain.MaxStepsCeiling], turn[306..311]);
        // the strata's constants live on both sides, so the probe pins them (the standing rule, as GpuShell does the shell)
        Assert.Equal([HalogenTerrain.StrataKm, HalogenTerrain.StrataDipKm, HalogenTerrain.StrataHard, HalogenTerrain.StrataAmp,
            HalogenTerrain.StrataOctaves, HalogenTerrain.StrataFade, HalogenTerrain.StrataGateLo, HalogenTerrain.StrataGateHi],
            turn[311..319]);
        // the lake map's "no lake here" is read on both sides — the shader branches on it, HalogenLakes.Packed writes it
        Assert.Equal(HalogenLakes.NoLake, turn[319]);
        // and the erosion filter's sixteen, by the same rule
        Assert.Equal([HalogenErosion.From, HalogenErosion.Octaves, HalogenErosion.Gain, HalogenErosion.Lift,
            HalogenErosion.Phase, HalogenErosion.Depth, HalogenErosion.SlopeFull, HalogenErosion.BasinKm,
            HalogenErosion.FloorKm, HalogenErosion.AmpLoKm, HalogenErosion.AmpHiKm, HalogenErosion.DepthStep,
            HalogenErosion.GradFp, HalogenErosion.RidgeSoft, HalogenErosion.PowFrom], turn[320..335]);
        Assert.Equal(HalogenErosion.LGully, turn[335]);
        // and the footprint under which the erosion's gradient is taken in df64 (Ruling BN)
        Assert.Equal(HalogenErosion.PreciseGradFp, turn[336]);
        // and the spectral regimes' gains and the highland roughness (Ruling BS)
        Assert.Equal([HalogenTerrain.DetailGain, HalogenTerrain.ShortGain, HalogenTerrain.ShortFrom, HalogenTerrain.HighlandGain,
            HalogenTerrain.HighlandFrom, HalogenTerrain.HighlandAmp, HalogenTerrain.HighlandLo, HalogenTerrain.HighlandHi,
            HalogenTerrain.LHighland], turn[337..346]);
        // and the plains roughness's (Ruling BV)
        Assert.Equal([HalogenTerrain.PlainsGain, HalogenTerrain.PlainsAmp], turn[346..348]);
        Assert.Equal(HalogenTerrain.NoiseSlopeRms, turn[348]);
    }

    [Fact]
    public void GpuShell_MatchesTheTwin()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // The shell bounds the look's march (looksSurfaceT clips to its top, lookOuter sizes the body by it), and the
        // shader computes it from the packed phys[2] while the twin computes it from the world's own fields: two copies of
        // one recipe quantity, which the turn probe can't pin because it depends on the world. Worlds whose radius, peaks
        // and rifts all differ, so a drifted constant on either side shows up: the default, a small planet with low relief,
        // a large one with deep rifts, and the extremes of the layer's own ranges.
        HalogenWorld[] ws = [W, W with { RadiusKm = 1200, PeakKm = 4, RiftKm = 1.5 }, W with { RadiusKm = 9000, PeakKm = 30, RiftKm = 20 },
            W with { PeakKm = 0, RiftKm = 0 }, W with { RadiusKm = 150, PeakKm = 25, RiftKm = 9 }];
        var gs = ws.Select(w => HalogenPack.Pack(w, 3100)).ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var shells = probe.Shells(gs);
                for (var i = 0; i < ws.Length; i++)
                {
                    var t = HalogenTerrain.Shell(ws[i]);
                    log.WriteLine($"{probe}: radius {ws[i].RadiusKm} km, peaks {ws[i].PeakKm} km, rifts {ws[i].RiftKm} km: " +
                        $"GPU ({shells[i].Inner:0.00000000}, {shells[i].Outer:0.00000000}), twin ({t.Inner:0.00000000}, {t.Outer:0.00000000})");
                    // float against double: equal to a few ulps of 1, far under the ~1e-3 a drifted constant would move them
                    Assert.True(Math.Abs(shells[i].Inner - t.Inner) < 1e-6, $"{probe}: shell floor {shells[i].Inner} against the twin's {t.Inner}");
                    Assert.True(Math.Abs(shells[i].Outer - t.Outer) < 1e-6, $"{probe}: shell top {shells[i].Outer} against the twin's {t.Outer}");
                }
            }
    }

    [Fact]
    public void StepCap_ScalesWithThePixel_TheSameOnBothSides()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // the cap at 1080p (60° across 1920 px, and the tests' Pix), at 8K (60° across 7680 px), for a telephoto view (5° at
        // 1080p), past the ceiling (1° at 8K), and for pix = 0, a negative pix and a huge one
        float[] pix = [(float)Pix, (float)(Math.PI / 3 / 1920), (float)(Math.PI / 3 / 7680), (float)(2 * Math.Tan(2.5 * Math.PI / 180) / 1080),
            (float)(2 * Math.Tan(.5 * Math.PI / 180) / 4320), 0, -1, 1];
        var twin = pix.Select(HalogenTerrain.MaxStepsFor).ToArray();
        Assert.Equal([4096, 4096, 16371, 27609, 65536, 65536, 65536, 4096], twin);
        foreach (var probe in Probes()) using (probe)
            Assert.Equal(twin, probe.Caps(pix));
    }

    [Fact]
    public void DoubleFloat_IsExact_UnderBothCompileOptions()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // TwoSum and TwoProd must be exact, and the division and root good to ~48 bits, also with the kernel's fast math
        // (which, unprotected, folds TwoSum's error term to 0)
        var rng = new Random(23);
        var pairs = new Vector2[4096];
        pairs[0] = new Vector2(1, 1e-8f);
        for (var i = 1; i < pairs.Length; i++)
            pairs[i] = new Vector2((float)((rng.NextDouble() + .01) * Math.Pow(2, rng.Next(-20, 20))), (float)((rng.NextDouble() - .5) * Math.Pow(2, rng.Next(-30, 20))));
        foreach (var probe in Probes())
            using (probe)
            {
                var r = probe.Df(pairs);
                double worstDiv = 0, worstSqrt = 0; var worstAt = 0;
                for (var i = 0; i < pairs.Length; i++)
                {
                    double a = pairs[i].X, b = pairs[i].Y;
                    Assert.True((double)r[2 * i].X + r[2 * i].Y == a + b, $"{probe}: TwoSum({a:R}, {b:R}) = {r[2 * i].X:R} + {r[2 * i].Y:R}");
                    Assert.True((double)r[2 * i].Z + r[2 * i].W == a * b, $"{probe}: TwoProd({a:R}, {b:R}) = {r[2 * i].Z:R} + {r[2 * i].W:R}");
                    var div = Math.Abs(((double)r[2 * i + 1].X + r[2 * i + 1].Y) / (a / b) - 1);
                    if (div > worstDiv) { worstDiv = div; worstAt = i; }
                    worstSqrt = Math.Max(worstSqrt, Math.Abs(((double)r[2 * i + 1].Z + r[2 * i + 1].W) / Math.Sqrt(a) - 1));
                }
                log.WriteLine($"{probe}: TwoSum, TwoProd exact; worst relative error of a/b {worstDiv:E2} ({pairs[worstAt].X:R}/{pairs[worstAt].Y:R} = {r[2 * worstAt + 1].X:R} + {r[2 * worstAt + 1].Y:R}), of √a {worstSqrt:E2}");
                Assert.True(worstDiv < 1e-13 && worstSqrt < 1e-13, $"{probe}: a/b to {worstDiv:E2}, √a to {worstSqrt:E2}");
            }
    }

    [Fact]
    public void GpuHeights_MatchTheTwin()
    {
        if (!OperatingSystem.IsMacOS()) return;
        const int n = 1000;
        var rng = new Random(3);
        var qs = Enumerable.Range(0, n).Select(_ => RandomDir(rng)).ToArray();

        // anchored, so in df64: points on the twin's terrain, random ones and steep ones (rift walls with their terrace
        // risers, massif flanks), each seen from a camera 1 km above the terrain, at the footprint pix·distance: out to
        // where the gate still admits df64 (PreciseFootprint/Pix = 12.4 km at 1920 px over 60°).
        // Ruling BN narrows the millimetre: it is a claim about the df64 height with the df64 erosion gradient, which runs
        // under HalogenErosion.PreciseGradFp (3.1 km at this pixel). From there out to the height's own gate the gradient
        // is taken in float, and the bound is the one the gates keep — a tenth of the footprint — as FloatHeights and the
        // gradient gate's own test have it. Half the points are on each side of that line, and a tenth at the camera.
        var reach = HalogenTerrain.PreciseFootprint / Pix * R;
        var gradReach = HalogenErosion.PreciseGradFp / Pix * R;
        var pts = qs.Concat(SteepPlaces(rng, 100, 100, 1)).ToArray();
        var worlds = new GpuWorld[pts.Length];
        var input = new Vector4[2 * pts.Length];
        var twin = new double[pts.Length]; var km = new double[pts.Length]; var fps = new double[pts.Length];
        for (var i = 0; i < pts.Length; i++)
        {
            var q = pts[i];
            km[i] = i % 10 == 0 ? 0 : i % 2 == 1 ? .99 * gradReach * rng.NextDouble()
                : gradReach * 1.01 + (.99 * reach - gradReach * 1.01) * rng.NextDouble();
            var fp = (float)Math.Max(1e-8, Pix * km[i] / R);
            fps[i] = fp;
            Assert.True(fp < HalogenTerrain.PreciseFootprint);
            var p = q * (1 + HalogenTerrain.HeightKm(W, q, fp) / R);
            var cq = (q * Math.Cos(km[i] / R) + Tangent(q, rng) * Math.Sin(km[i] / R)).Normalized;
            worlds[i] = World(cq * (1 + (HalogenTerrain.HeightKm(W, cq, 1e-6) + 1) / R));
            var a = new D3(worlds[i].Anchor.X, worlds[i].Anchor.Y, worlds[i].Anchor.Z);
            var rel = F(p - a);
            input[2 * i] = V(rel, fp); input[2 * i + 1] = new Vector4(1, i, 0, 0);       // mode 0: as the march chooses
            twin[i] = HalogenTerrain.HeightKm(W, (rel + a).Normalized, fp);
        }

        foreach (var probe in Probes())
            using (probe)
            {
                // unanchored: the direction as the GPU gets it, footprint 1e-4 radii (339 m)
                GpuWorld[] w1 = [World()];
                var gu = probe.Heights(w1, Plane(w1), qs.SelectMany(q => new[] { V(q, 1e-4), new Vector4(0, 0, 0, 0) }).ToArray());
                var du = qs.Select((q, i) => Math.Abs(gu[i] - HalogenTerrain.HeightKm(W, F(q), 1e-4)) * 1000).ToArray();

                var ga = probe.Heights(worlds, Plane(worlds), input);
                var da = ga.Select((h, i) => Math.Abs(h - twin[i]) * 1e6).ToArray();
                bool Df(int i) => fps[i] < HalogenErosion.PreciseGradFp;
                string Worst(Func<int, bool> which) { var v = da.Where((_, i) => which(i)).ToArray(); return $"{v.Max():0.0000} mm (mean {v.Average():0.0000}, {v.Length} points)"; }
                var tenth = da.Select((d, i) => Df(i) ? 0 : d / (fps[i] * R * 1e6 / 10)).Max();

                log.WriteLine($"{probe}: |GPU − twin|: unanchored worst {du.Max():0.0000} m, mean {du.Average():0.0000} m");
                log.WriteLine($"{probe}: anchored, df64 height and gradient (0 to {gradReach:0.0} km): random places {Worst(i => Df(i) && i < n)}, " +
                    $"steep places {Worst(i => Df(i) && i >= n)}; at the camera {Worst(i => km[i] == 0)}");
                log.WriteLine($"{probe}: anchored, df64 height and float gradient ({gradReach:0.0} to {reach:0.0} km): random places " +
                    $"{Worst(i => !Df(i) && i < n)}, steep places {Worst(i => !Df(i) && i >= n)}; the worst is {tenth:0.000} of a tenth of its footprint");
                Assert.True(du.Max() < .5, $"{probe}: unanchored: worst |GPU − twin| {du.Max():0.000} m");
                Assert.True(da.Where((_, i) => Df(i)).Max() < 1, $"{probe}: anchored (df64, df64 gradient): worst |GPU − twin| {da.Where((_, i) => Df(i)).Max():0.000} mm");
                Assert.True(tenth < 1, $"{probe}: anchored (df64, float gradient): a height is {tenth:0.000} tenths of its footprint off the twin");
            }
    }

    /// <summary>The twin's normal at q: central differences of the terrain surface q·(1 + h/R) over ±eps along two
    /// tangents, the heights at footprint fp.</summary>
    static D3 TwinNormal(D3 q, double fp, double eps)
    {
        var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
        var e2 = D3.Cross(q, e1);
        D3 S(D3 v) { var u = v.Normalized; return u * (1 + HalogenTerrain.HeightKm(W, u, fp) / R); }
        var n = D3.Cross(S(q + e1 * eps) - S(q - e1 * eps), S(q + e2 * eps) - S(q - e2 * eps)).Normalized;
        return D3.Dot(n, q) < 0 ? n * -1 : n;
    }

    static double AngleDeg(D3 a, D3 b) => Math.Atan2(D3.Cross(a, b).Length, D3.Dot(a, b)) * 180 / Math.PI;

    [Fact]
    public void GpuNormals_MatchTheTwin_OnSmoothGround()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // the shaded ground's normal (halNormal), against the twin's central differences at the same footprint and step,
        // where the ground is smooth at that step (the twin's normal over ±eps and over ±4·eps agree within 0.3°): unanchored
        // at 339 m and 34 m footprints, anchored (df64 and float) from a camera 1 km up, 0 to 200 km away
        const int n = 600;
        var rng = new Random(29);
        var pts = new List<(D3 Q, double Fp, bool Anchored, D3 Cam)>();
        for (var i = 0; i < n; i++)
        {
            var q = RandomDir(rng);
            if (i % 3 == 0) { pts.Add((q, i % 2 == 0 ? 1e-4 : 1e-5, false, default)); continue; }
            var km = i % 3 == 1 ? 43 * rng.NextDouble() : 43 + 157 * rng.NextDouble();
            var cq = (q * Math.Cos(km / R) + Tangent(q, rng) * Math.Sin(km / R)).Normalized;
            pts.Add((q, Math.Max(1e-8, Pix * km / R), true, cq * (1 + (HalogenTerrain.HeightKm(W, cq, 1e-6) + 1) / R)));
        }
        double Eps(double fp, bool anchored) =>
            Math.Max(fp, anchored && fp < HalogenTerrain.PreciseFootprint ? 3e-10 : anchored ? 3e-8 : 3e-6);
        var worlds = new GpuWorld[pts.Count + 1]; worlds[^1] = World();
        var input = new Vector4[2 * pts.Count];
        var twin = new D3[pts.Count]; var smooth = new bool[pts.Count];
        for (var i = 0; i < pts.Count; i++)
        {
            var (q, fp, anchored, cam) = pts[i];
            var p = q * (1 + HalogenTerrain.HeightKm(W, q, fp) / R);
            var eps = Eps(fp, anchored);
            twin[i] = TwinNormal(q, fp, eps);
            smooth[i] = AngleDeg(twin[i], TwinNormal(q, fp, 4 * eps)) < .3;
            if (anchored)
            {
                worlds[i] = World(cam);
                var a = new D3(worlds[i].Anchor.X, worlds[i].Anchor.Y, worlds[i].Anchor.Z);
                input[2 * i] = V(F(p - a), fp); input[2 * i + 1] = new Vector4(1, i, 0, 0);
            }
            else { input[2 * i] = V(p, fp); input[2 * i + 1] = new Vector4(0, pts.Count, 0, 0); }
        }
        log.WriteLine($"{smooth.Count(x => x)} of {pts.Count} places smooth at the normal's step");
        foreach (var probe in Probes())
            using (probe)
            {
                var g = probe.Normals(worlds, Plane(worlds), input);
                var err = g.Select((v, i) => AngleDeg(v, twin[i])).ToArray();
                string Worst(Func<int, bool> which)
                {
                    var v = err.Where((_, i) => smooth[i] && which(i)).ToArray();
                    return v.Length == 0 ? "none" : $"{v.Max():0.000}° (mean {v.Average():0.000}°, {v.Length})";
                }
                log.WriteLine($"{probe}: |GPU − twin| on smooth ground: unanchored {Worst(i => !pts[i].Anchored)}, anchored df64 " +
                    $"{Worst(i => pts[i].Anchored && pts[i].Fp < HalogenTerrain.PreciseFootprint)}, anchored float " +
                    $"{Worst(i => pts[i].Anchored && pts[i].Fp >= HalogenTerrain.PreciseFootprint)}; everywhere (rough too) worst {err.Max():0.000}°");
                Assert.All(g, v => Assert.True(Math.Abs(v.Length - 1) < 1e-4 && double.IsFinite(v.Length)));
                var worst = err.Where((_, i) => smooth[i]).Max();
                Assert.True(worst < 1, $"{probe}: worst normal on smooth ground {worst:0.000}°");
            }
    }

    [Fact]
    public void AnchoredAndUnanchored_Agree_WhereBothAreExact()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var rng = new Random(5);
        var worlds = new List<GpuWorld>();
        List<Vector4> anchored = [], plain = [];
        for (var a = 0; a < 50; a++)
        {
            var cam = RandomDir(rng) * (1 + 20 * rng.NextDouble() / R);
            var g = World(cam); worlds.Add(g);
            var anchor = new D3(g.Anchor.X, g.Anchor.Y, g.Anchor.Z);
            var qc = cam.Normalized;
            for (var i = 0; i < 20; i++)
            {
                // a point within 50 km of the anchor (on the datum sphere; the height is a function of the direction)
                var ang = 50 / R * Math.Sqrt(rng.NextDouble());
                var p = (qc * Math.Cos(ang) + Tangent(qc, rng) * Math.Sin(ang)).Normalized;
                anchored.Add(V(p - anchor, 2e-4)); anchored.Add(new Vector4(1, a, 0, 0));
                plain.Add(V(p, 2e-4)); plain.Add(new Vector4(0, a, 0, 0));
            }
        }
        var ws = worlds.ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var ha = probe.Heights(ws, Plane(ws), [.. anchored]);
                var hu = probe.Heights(ws, Plane(ws), [.. plain]);
                var d = ha.Select((h, i) => Math.Abs(h - hu[i]) * 1000).ToArray();
                log.WriteLine($"{probe}: |anchored − unanchored| over {d.Length} points: worst {d.Max():0.0000} m, mean {d.Average():0.0000} m");
                Assert.True(d.Max() < 1, $"{probe}: worst |anchored − unanchored| {d.Max():0.000} m");
            }
    }

    /// <summary>Steep places, found by sampling the twin: rift walls (below the plateaus, their terrace risers included) and
    /// massif flanks (above 8 km), where the height's slope over 100 m is at least <paramref name="minSlope"/>.</summary>
    static List<D3> SteepPlaces(Random rng, int walls, int flanks, double minSlope)
    {
        List<D3> w = [], f = [];
        while (w.Count < walls || f.Count < flanks)
        {
            var q = RandomDir(rng);
            var h = HalogenTerrain.HeightKm(W, q, 1e-6);
            var isWall = h < -1 && h > -8.5 && w.Count < walls;
            var isFlank = h > 8 && f.Count < flanks;
            if (!isWall && !isFlank) continue;
            var e1 = Tangent(q, rng); var e2 = D3.Cross(q, e1);
            double s1 = HalogenTerrain.HeightKm(W, (q + e1 * (.1 / R)).Normalized, 1e-6) - h, s2 = HalogenTerrain.HeightKm(W, (q + e2 * (.1 / R)).Normalized, 1e-6) - h;
            if (Math.Sqrt(s1 * s1 + s2 * s2) / .1 < minSlope) continue;
            (isWall ? w : f).Add(q);
        }
        return [.. w, .. f];
    }

    [Fact]
    public void TwoAnchors_GiveTheSameHeights()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // The anchor snaps to a new grid point every ~0.8 km of camera travel; a height that jumps there flickers in the film.
        // At each steep place, two cameras ~1 km apart get different anchors; points within 2 km of the place, on the twin's
        // terrain, are given to the GPU relative to each anchor, on a 2⁻³⁰-radius grid so both offsets are exact in float
        // (the same point, to the bit, from either anchor). Their heights must agree within 1 mm, and match the twin's within
        // 1 mm. Ruling BN: the millimetre is a claim about the df64 erosion gradient, so the footprint, 1e-8 (3.4 cm), must
        // be under the gradient's gate; from the gate up, the float gradient's anchor-to-anchor difference is bounded by
        // ErosionGradient_RunsInDf64_OnlyWhereFloatWouldShow's twentieth of a footprint, which covers it.
        Assert.True(1e-8 < HalogenErosion.PreciseGradFp, "TwoAnchors' footprint is not under the erosion gradient's df64 gate");
        var rng = new Random(19);
        var sites = SteepPlaces(rng, 6, 6, 1);
        var worlds = new List<GpuWorld>();
        List<Vector4> fromA = [], fromB = [];
        var twin = new List<double>();
        const double Grid = 1.0 / (1 << 30);
        foreach (var q in sites)
        {
            var h = HalogenTerrain.HeightKm(W, q, 1e-8);
            var camA = q * (1 + (h + .5) / R);
            GpuWorld a, b;
            do
            {
                a = World(camA);
                b = World(camA + Tangent(q, rng) * (1 / R));
            } while (a.Anchor == b.Anchor);
            D3 ancA = new(a.Anchor.X, a.Anchor.Y, a.Anchor.Z), ancB = new(b.Anchor.X, b.Anchor.Y, b.Anchor.Z);
            int ia = worlds.Count; worlds.Add(a); worlds.Add(b);
            for (var i = 0; i < 16; i++)
            {
                var ang = 2 / R * Math.Sqrt(rng.NextDouble());
                var dir = (q * Math.Cos(ang) + Tangent(q, rng) * Math.Sin(ang)).Normalized;
                var x0 = dir * (1 + HalogenTerrain.HeightKm(W, dir, 1e-8) / R) - ancA;
                var pa = new D3(Math.Round(x0.X / Grid) * Grid, Math.Round(x0.Y / Grid) * Grid, Math.Round(x0.Z / Grid) * Grid);
                var pb = pa + ancA - ancB;
                Assert.Equal(pa, F(pa)); Assert.Equal(pb, F(pb));
                fromA.Add(V(pa, 1e-8)); fromA.Add(new Vector4(1, ia, 0, 0));
                fromB.Add(V(pb, 1e-8)); fromB.Add(new Vector4(1, ia + 1, 0, 0));
                twin.Add(HalogenTerrain.HeightKm(W, (pa + ancA).Normalized, 1e-8));
            }
        }
        var ws = worlds.ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var ha = probe.Heights(ws, Plane(ws), [.. fromA]);
                var hb = probe.Heights(ws, Plane(ws), [.. fromB]);
                var d = ha.Select((x, i) => Math.Abs(x - hb[i]) * 1e6).ToArray();
                var dt = ha.Select((x, i) => Math.Abs(x - twin[i]) * 1e6).ToArray();
                var worstAt = Array.IndexOf(d, d.Max());
                log.WriteLine($"{probe}: {d.Length} points at {sites.Count} steep places: |anchor A − anchor B| worst {d.Max():0.0000} mm (at {twin[worstAt]:0.000} km), mean {d.Average():0.0000} mm; |anchor A − twin| worst {dt.Max():0.0000} mm");
                Assert.True(d.Max() < 1, $"{probe}: worst |anchor A − anchor B| {d.Max():0.000} mm");
                Assert.True(dt.Max() < 1, $"{probe}: worst |anchor A − twin| {dt.Max():0.000} mm");
            }
    }

    [Fact]
    public void Heights_StayInTheirBounds()
    {
        var rng = new Random(7);
        double lo = double.MaxValue, hi = double.MinValue;
        int above20 = 0, belowMinus5 = 0;
        for (var i = 0; i < 100_000; i++)
        {
            var h = HalogenTerrain.HeightKm(W, RandomDir(rng), 1e-7);
            lo = Math.Min(lo, h); hi = Math.Max(hi, h);
            if (h > .8 * W.PeakKm) above20++;
            if (h < -5) belowMinus5++;
        }
        log.WriteLine($"100,000 heights: {lo:0.000} to {hi:0.000} km; above {.8 * W.PeakKm} km: {above20}; below −5 km: {belowMinus5}");
        Assert.True(lo >= -W.RiftKm - 1, $"lowest {lo} km");
        Assert.True(hi <= W.PeakKm + 1, $"highest {hi} km");
        Assert.True(hi >= .8 * W.PeakKm, $"highest {hi} km, under 0.8 of the peaks");
    }

    /// <summary>The highest (sign +1) or lowest (sign −1) height a climb from q reaches on the rendered field: steps of
    /// 30 km down to 30 m along eight headings, each step taken while it gains.</summary>
    static (double Km, D3 Q) Climb(D3 q, int sign)
    {
        var best = sign * HalogenTerrain.HeightKm(W, q, 1e-7);
        foreach (var stepKm in (double[])[30, 15, 8, 4, 2, 1, .5, .25, .12, .06, .03])
            for (var gained = true; gained;)
            {
                gained = false;
                var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
                var e2 = D3.Cross(q, e1);
                for (var j = 0; j < 8; j++)
                {
                    var e = e1 * Math.Cos(j * Math.PI / 4) + e2 * Math.Sin(j * Math.PI / 4);
                    var q2 = (q * Math.Cos(stepKm / R) + e * Math.Sin(stepKm / R)).Normalized;
                    var v = sign * HalogenTerrain.HeightKm(W, q2, 1e-7);
                    if (v > best) { best = v; q = q2; gained = true; }
                }
            }
        return (sign * best, q);
    }

    /// <summary>The planet's highest (sign +1) or lowest (sign −1) points: climbs from the most extreme of 200,000 random
    /// points, most extreme first.</summary>
    static (double Km, D3 Q)[] Extremes(int sign, int climbs)
    {
        var rng = new Random(sign > 0 ? 2501 : 901);
        var qs = Enumerable.Range(0, 200_000).Select(_ => RandomDir(rng)).ToArray();
        var hs = new double[qs.Length];
        Parallel.For(0, qs.Length, i => hs[i] = sign * HalogenTerrain.HeightKm(W, qs[i], 1e-7));
        var starts = Enumerable.Range(0, qs.Length).OrderByDescending(i => hs[i]).Take(climbs).ToArray();
        var found = new (double Km, D3 Q)[climbs];
        Parallel.For(0, climbs, i => found[i] = Climb(qs[starts[i]], sign));
        return [.. found.OrderByDescending(f => sign * f.Km)];
    }

    [Fact]
    public void Massifs_ReachThePeakHeight()
    {
        // The spec's character (plan: massifs "peaks to PeakKm"): the planet's highest summit stands within 1 km of the
        // layer's peak height. Found as the best of 64 climbs from the highest of 200,000 random points.
        var top = Extremes(1, 64);
        log.WriteLine($"highest summits: {string.Join(", ", top.Take(5).Select(t => $"{t.Km:0.000}"))} km (peaks {W.PeakKm} km)");
        Assert.True(Math.Abs(top[0].Km - W.PeakKm) <= 1, $"the highest summit is {top[0].Km:0.000} km, not within 1 km of {W.PeakKm} km");
    }

    [Fact]
    public void Rifts_ReachTheRiftDepth()
    {
        // The spec's character (plan: rifts "depth to RiftKm"): the planet's deepest rift floor lies within 1 km of the
        // layer's rift depth. Found as the best of 64 descents from the lowest of 200,000 random points.
        var low = Extremes(-1, 64);
        log.WriteLine($"deepest floors: {string.Join(", ", low.Take(5).Select(t => $"{t.Km:0.000}"))} km (rifts {W.RiftKm} km)");
        Assert.True(Math.Abs(low[0].Km + W.RiftKm) <= 1, $"the deepest floor is {low[0].Km:0.000} km, not within 1 km of −{W.RiftKm} km");
    }

    [Fact]
    public void Canyons_AreGrandCanyonScale()
    {
        // The spec's character: canyons on the Grand Canyon's scale exist — at least 1.5 km deep and 10 km rim to rim.
        // Profiles across the 16 deepest floors in eight headings, ±60 km at 250 m (each height at a footprint of one
        // spacing): the floor the lowest point within 2 km of the centre, a rim the highest point on each side, the depth
        // the lower rim above the floor and the width the rims' separation. Without the rifts (RiftKm 0) the deepest floors
        // are the plains' and the test fails.
        const double spacing = .25, reach = 60;
        const int half = (int)(reach / spacing);
        var floors = Extremes(-1, 16);
        var best = (Depth: 0.0, Width: 0.0);
        foreach (var (_, q) in floors)
        {
            var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
            var e2 = D3.Cross(q, e1);
            for (var j = 0; j < 8; j++)
            {
                var e = e1 * Math.Cos(j * Math.PI / 8) + e2 * Math.Sin(j * Math.PI / 8);
                var h = new double[2 * half + 1];
                Parallel.For(0, h.Length, i =>
                {
                    var a = (i - half) * spacing / R;
                    h[i] = HalogenTerrain.HeightKm(W, (q * Math.Cos(a) + e * Math.Sin(a)).Normalized, spacing / R);
                });
                var floor = h.Skip(half - 8).Take(17).Min();
                int left = 0, right = half;
                for (var i = 0; i <= half; i++) if (h[i] > h[left]) left = i;
                for (var i = half; i < h.Length; i++) if (h[i] > h[right]) right = i;
                var depth = Math.Min(h[left], h[right]) - floor;
                var width = (right - left) * spacing;
                if (depth >= 1.5 && width >= 10 && depth > best.Depth) best = (depth, width);
            }
        }
        log.WriteLine($"deepest canyon profile at least 10 km rim to rim: {best.Depth:0.00} km deep, {best.Width:0.0} km rim to rim");
        Assert.True(best.Depth >= 1.5, "no canyon profile is at least 1.5 km deep and 10 km rim to rim");
    }

    [Fact]
    public void NoRepeats_AtMetreScale()
    {
        // ledger Ruling D: heights along 10 km are dominated by the massifs, so test the detail the hash makes: the residual
        // after a 100 m running mean. If the integer hash repeated, the residual would correlate with itself at the period.
        var rng = new Random(11);
        const int n = 10_001, half = 50;
        for (var line = 0; line < 3; line++)
        {
            var q0 = RandomDir(rng); var e = Tangent(q0, rng);
            var h = new double[n];
            for (var i = 0; i < n; i++) h[i] = HalogenTerrain.HeightKm(W, (q0 + e * (i * 1e-3 / R)).Normalized, 1e-9);
            var res = new double[n - 2 * half];
            for (var i = half; i < n - half; i++)
            {
                double s = 0;
                for (var j = -half; j <= half; j++) s += h[i + j];
                res[i - half] = h[i] - s / (2 * half + 1);
            }
            var mean = res.Average();
            for (var i = 0; i < res.Length; i++) res[i] -= mean;
            var v = res.Sum(x => x * x);
            double worst = double.MinValue; var at = 0;
            for (var lag = 51; lag <= res.Length / 2; lag++)
            {
                double c = 0;
                for (var i = 0; i + lag < res.Length; i++) c += res[i] * res[i + lag];
                c /= v * (res.Length - lag) / res.Length;
                if (c > worst) { worst = c; at = lag; }
            }
            log.WriteLine($"line {line}: residual rms {Math.Sqrt(v / res.Length) * 1e5:0.00} cm; highest autocorrelation past 50 m {worst:0.000} at {at} m");
            Assert.True(worst < .5, $"line {line}: autocorrelation {worst:0.000} at a lag of {at} m");
        }
    }

    [Fact]
    public void RaysHitTheTerrain_ToACentimetre()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // A camera at 10 km altitude, anchored, and a ray aimed at the twin's terrain point at 1 km and at 10 km range. The
        // GPU gets the camera relative to its anchor, and the ray's direction, in float: so that the twin marches the very
        // ray the GPU does, the camera is put where its float offset from the anchor puts it (under a millimetre away), and
        // P is where that exact ray meets the twin's terrain (its fine march, bisected to the bottom): still a point of the
        // twin's surface, but not the one aimed at, which the float ray misses by up to a millimetre (centimetres along a
        // grazing ray). |hit − P| < 1 cm.
        // Ruling BN narrows the centimetre to the footprints under HalogenErosion.PreciseGradFp, where the erosion's
        // gradient is df64 as well: the 1 km ray (1.6e-7). The 10 km ray's footprint, 1.61e-6, is under the height's own
        // gate but over the gradient's, so its gullies are read off the float gradient, and the claim there is the gates'
        // own: the miss under a tenth of the footprint (55 cm). Both scopes are asserted, so a gate that moves past a ray
        // fails here rather than leaving a bound that no longer means what it says.
        Assert.True(Pix * 1.0 / R < HalogenErosion.PreciseGradFp, "the 1 km ray is not under the erosion gradient's df64 gate");
        Assert.True(Pix * 10.0 / R >= HalogenErosion.PreciseGradFp, "the 10 km ray is under the erosion gradient's df64 gate");
        var rng = new Random(13);
        var cams = new List<D3>(); var ds = new List<D3>(); var ps = new List<D3>(); var ranges = new List<double>(); var worlds = new List<GpuWorld>();
        foreach (var range in new[] { 1.0, 10.0 })
        {
            // Ruling W's centimetre is a claim about the df64 path, so the gate must still cover these ranges: at 2e-6 the
            // 10 km ray's footprint is 1.61e-6, 80% of the gate, and one doubling of PreciseFootprint (which
            // FloatHeights_StayUnderATenthOfTheFootprint permits) would put it on the float path, where nothing claims a
            // centimetre. Fail here rather than let the bound quietly stop meaning what it says.
            Assert.True(Pix * range / R < HalogenTerrain.PreciseFootprint,
                $"the {range} km ray's footprint {Pix * range / R:0.000e+00} is not under PreciseFootprint {HalogenTerrain.PreciseFootprint:0.000e+00}: " +
                "this test's 1 cm bound no longer covers the df64 path");
            for (var found = 0; found < 8;)
            {
                var q = RandomDir(rng);
                var h = HalogenTerrain.HeightKm(W, q, Pix * range / R);
                if (Math.Abs(10 - h) > .8 * range) continue;
                var aim = q * (1 + h / R);
                double rc = 1 + 10 / R, rho = range / R, pl = aim.Length;
                var cb = (rc * rc - pl * pl - rho * rho) / (2 * rho * pl);
                var world = World(aim + (q * cb + Tangent(q, rng) * Math.Sqrt(1 - cb * cb)) * rho);
                var cam = new D3(world.Anchor.X, world.Anchor.Y, world.Anchor.Z) + new D3(world.CamRel.X, world.CamRel.Y, world.CamRel.Z);
                var d = F((aim - cam).Normalized);
                var (hit, t) = FineMarch(cam, d, ShellEnd(cam, d), Pix);
                if (!hit || Math.Abs(t - rho) * R > 1e-3) continue;   // something else is in the way
                cams.Add(cam); ds.Add(d); ps.Add(cam + d * t); ranges.Add(range); worlds.Add(world); found++;
            }
        }
        var ws = worlds.ToArray();
        var input = new List<Vector4>();
        for (var i = 0; i < cams.Count; i++) { input.Add(ws[i].CamRel with { W = 0 }); input.Add(V(ds[i], ShellEnd(cams[i], ds[i]))); input.Add(new Vector4((float)Pix, 1, i, 0)); }
        // the GPU's own height at (the float point nearest) P, against the twin's there: how much of a miss is the height
        // field; and the ray's angle to the surface, which divides it
        var pf = ps.Select((p, i) => F(p - new D3(ws[i].Anchor.X, ws[i].Anchor.Y, ws[i].Anchor.Z))).ToArray();
        var twinAtP = pf.Select((p, i) => HalogenTerrain.HeightKm(W, (p + new D3(ws[i].Anchor.X, ws[i].Anchor.Y, ws[i].Anchor.Z)).Normalized, Pix * ranges[i] / R)).ToArray();
        var incidence = ps.Select((p, i) =>
        {
            var q = p.Normalized; var e1 = Tangent(q, rng); var e2 = D3.Cross(q, e1);
            double fp = Pix * ranges[i] / R, h0 = HalogenTerrain.HeightKm(W, q, fp);
            double g1 = (HalogenTerrain.HeightKm(W, (q + e1 * (1e-3 / R)).Normalized, fp) - h0) / 1e-3, g2 = (HalogenTerrain.HeightKm(W, (q + e2 * (1e-3 / R)).Normalized, fp) - h0) / 1e-3;
            var n = (q - e1 * g1 - e2 * g2).Normalized;
            return Math.Asin(Math.Abs(D3.Dot(ds[i], n))) * 180 / Math.PI;
        }).ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var res = probe.March(ws, Plane(ws), [.. input]);
                var hg = probe.Heights(ws, Plane(ws), pf.SelectMany((p, i) => new[] { V(p, Pix * ranges[i] / R), new Vector4(1, i, 0, 0) }).ToArray());
                double worst = 0, worstFar = 0;
                for (var i = 0; i < cams.Count; i++)
                {
                    var miss = (cams[i] + ds[i] * res[i].X - ps[i]).Length * R * 1e5;
                    var fp = Pix * ranges[i] / R;
                    log.WriteLine($"{probe}: range {ranges[i],4} km: hit {res[i].Y}, steps {res[i].Z,4}, ray–surface angle {incidence[i],5:0.0}°, |hit − P| {miss:0.0000} cm, GPU − twin height at P {(hg[i] - twinAtP[i]) * 1e5:0.0000} cm");
                    Assert.Equal(1, res[i].Y);
                    if (fp < HalogenErosion.PreciseGradFp) worst = Math.Max(worst, miss);
                    else worstFar = Math.Max(worstFar, miss / (fp * R * 1e5 / 10));
                }
                log.WriteLine($"{probe}: under the gradient's gate worst |hit − P| {worst:0.0000} cm; over it, the worst is {worstFar:0.0000} of a tenth of the footprint");
                Assert.True(worst < 1, $"{probe}: worst |hit − P| {worst:0.000} cm");
                Assert.True(worstFar < 1, $"{probe}: over the gradient's gate a ray misses by {worstFar:0.000} tenths of its footprint");
            }
    }

    [Fact]
    public void GrazingRays_HitWhereAFineMarchHits()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // ledger Ruling T: 2,000 rays (at most 2 may disagree), the reference stepping max(1 m, a quarter pixel). Ruling AB:
        // the rays are within 3° of the visible horizon, dip = acos(R/(R + h)) below the horizontal (4.4° from 10 km), so
        // half of them come down on the plains, rifts and terraced walls far off and the rest skim the land beyond the
        // horizon, the march's longest. The half below the horizon meets the datum sphere, so about 1000 rays hit (1202
        // with this draw, the rest on massifs); at least MinHits must hit in the reference, so the agreement is judged on
        // real hits and a draw that drifts back to trivial misses fails.
        const int n = 2000, MinHits = 1000;
        var dip = Math.Acos(1 / (1 + 10 / R));
        var rng = new Random(17);
        var cams = new D3[n]; var ds = new D3[n]; var t1 = new double[n];
        var worlds = new GpuWorld[n]; var input = new Vector4[3 * n];
        for (var i = 0; i < n; i++)
        {
            // a camera 10 km above the datum, in the open air (over the massifs that reach 10 km, it would be inside one)
            D3 q;
            do q = RandomDir(rng); while (HalogenTerrain.HeightKm(W, q, 0) > 9.5);
            cams[i] = q * (1 + 10 / R);
            var el = -dip + (6 * rng.NextDouble() - 3) * Math.PI / 180;
            ds[i] = F(Tangent(q, rng) * Math.Cos(el) + q * Math.Sin(el));
            t1[i] = ShellEnd(cams[i], ds[i]);
            worlds[i] = World(cams[i]);
            input[3 * i] = worlds[i].CamRel with { W = 0 }; input[3 * i + 1] = V(ds[i], t1[i]); input[3 * i + 2] = new Vector4((float)Pix, 1, i, 0);
        }
        var clock = Stopwatch.StartNew();
        var refs = new (bool Hit, double T)[n];
        Parallel.For(0, n, i => refs[i] = FineMarch(cams[i], ds[i], t1[i], Pix));
        clock.Stop();
        var refHits = refs.Count(r => r.Hit);
        log.WriteLine($"fine march: {refHits} of {n} rays hit, at {refs.Where(r => r.Hit).Min(r => r.T) * R:0.0} to {refs.Where(r => r.Hit).Max(r => r.T) * R:0.0} km; {clock.Elapsed.TotalSeconds:0.0} s");
        Assert.True(refHits >= MinHits, $"only {refHits} of {n} rays hit in the reference march");

        foreach (var probe in Probes())
            using (probe)
            {
                var res = probe.March(worlds, Plane(worlds), input);
                int disagree = 0, hits = 0, capped = 0, maxAt = 0; double worstRel = 0, maxSteps = 0;
                for (var i = 0; i < n; i++)
                {
                    var hit = res[i].Y > .5;
                    if (res[i].Z > maxSteps) { maxSteps = res[i].Z; maxAt = i; }
                    if (res[i].Z >= HalogenTerrain.MaxStepsFor((float)Pix)) capped++;
                    if (hit != refs[i].Hit) { disagree++; log.WriteLine($"{probe}: ray {i}: probe {(hit ? "hit" : "miss")} at {res[i].X * R:0.000} km ({res[i].Z} steps), fine march {(refs[i].Hit ? "hit" : "miss")} at {refs[i].T * R:0.000} km"); continue; }
                    if (!hit) continue;
                    hits++;
                    var rel = Math.Abs(res[i].X - refs[i].T) / refs[i].T;
                    if (rel > .01) log.WriteLine($"{probe}: ray {i}: probe hit at {res[i].X * R:0.000} km, fine march at {refs[i].T * R:0.000} km");
                    worstRel = Math.Max(worstRel, rel);
                }
                var order = Enumerable.Range(0, n).OrderByDescending(i => res[i].Z).Take(3).ToArray();
                log.WriteLine($"{probe}: most steps " + string.Join(", ", order.Select(i => $"{res[i].Z} (ray {i}, {(res[i].Y > .5 ? "hit" : "miss")} at {res[i].X * R:0.0} km, el {Math.Asin(D3.Dot(ds[i], cams[i].Normalized)) * 180 / Math.PI:0.00}°)")));
                var hs = Enumerable.Range(0, n).Where(i => res[i].Y > .5).Select(i => (double)res[i].Z).OrderBy(x => x).ToArray();
                var ms = Enumerable.Range(0, n).Where(i => res[i].Y <= .5).Select(i => (double)res[i].Z).OrderBy(x => x).ToArray();
                log.WriteLine($"{probe}: steps: hits median {hs[hs.Length / 2]}, 99th {hs[(int)(hs.Length * .99)]}, max {hs[^1]}; misses median {ms[ms.Length / 2]}, 99th {ms[(int)(ms.Length * .99)]}, max {ms[^1]}");
                log.WriteLine($"{probe}: {n} rays, {hits} hit in both; {disagree} disagree; worst hit-distance difference {worstRel:P3}; most steps {maxSteps} (cap {HalogenTerrain.MaxStepsFor((float)Pix)}; ray {maxAt}, {(res[maxAt].Y > .5 ? "a hit" : "a miss")} at {res[maxAt].X * R:0.0} km), {capped} at the cap");
                Assert.True(disagree <= 2, $"{probe}: {disagree} of {n} rays disagree on hit or miss");
                Assert.True(worstRel < .01, $"{probe}: hit distances differ by up to {worstRel:P3}");
                Assert.Equal(0, capped);
            }
    }

    /// <summary>Halogen.metal's probe library (HalogenProbe.metal's structs, then Halogen.metal, as <see cref="Probe"/>
    /// compiles them) with one line of the march changed: a reference to march the same rays against.</summary>
    static Probe ProbeWith(string label, string line, string with)
    {
        static string Read(string name)
        {
            using var stream = typeof(MetalCompute).Assembly.GetManifestResourceStream(name)!;
            return new StreamReader(stream).ReadToEnd();
        }
        var source = Read("Mograph.Controls.HalogenProbe.metal") + "\n" + Read("Mograph.Controls.Halogen.metal");
        Assert.True(source.Split(line).Length == 2, $"the probe source has no single line \"{line}\" to change");
        return new Probe(MetalCompute.FromSource(source.Replace(line, with), kernelOptions: true), label);
    }

    const string BoundLine = "constant float halSlopeBound = 3.f;";

    [Fact]
    public void SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Ruling BX: the march's slope bound (3, 71.6°) is judged by what it does to the render. A step is the clearance
        // over the bound, so on a wall steeper than the bound a step can end inside the ground; the march then bisects
        // from the last sample above it, so it still finds the wall. What it can lose is a feature thinner than a step,
        // stepped clean over, and that is what this looks for, where it is likeliest: at the steepest places of two
        // million random ones (SlopeAngles_StayUnderTheMarchBound's sample, Random(8181), and Random(9191)), eroded, the
        // eight steepest of each. Each is looked at from 1 km away, from eight directions round it, by rays coming down at
        // 0.5°, 1°, 2° and 5° onto a point 2, 10 and 30 m over its ground — grazing the walls and skimming the crests — at
        // 8K's pixel (60° over 7680 px), with the production march (Kerr's compile options, bound 3) and with the same
        // march at bound 6, which steps half as far and refines the same way (the near-miss look, 8 bisections and a
        // secant). They must agree on every ray: hit or miss alike, and the hits within 1 m or half a pixel at 8K there,
        // whichever is smaller. A march at bound 0.5 (steps of twice the clearance) misplaces 261 hits, at 12 of the 16
        // places. What no march can follow is a field that is not continuous — a slab of ground thinner than a step,
        // between two samples that both stand well over it, leaves nothing for a back-off to see — and the eroded field's
        // continuity is HalogenErosionTests.ErodedField_IsContinuous_WithinTheMarchBound (Ruling BY).
        const double Pix8K = Math.PI / 3 / 7680, RangeKm = 1;
        const int perSeed = 8;
        double[] elevations = [.5, 1, 2, 5], overKm = [.002, .01, .03];
        var places = new[] { 8181, 9191 }.SelectMany(seed => HalogenErosionTests.Slopes(seed, 1_000_000, true)
            .OrderByDescending(x => x.Deg).Take(perSeed).Select(x => (Seed: seed, x.Q, x.Deg, x.Up))).ToArray();
        var worlds = new List<GpuWorld>(); var input = new List<Vector4>(); var owner = new List<int>();
        for (var pi = 0; pi < places.Length; pi++)
        {
            var (_, q, _, up) = places[pi];
            var side = D3.Cross(q, up);
            var h = HalogenTerrain.HeightKm(W, q, Pix8K * RangeKm / R);
            for (var az = 0; az < 8; az++)
            {
                var horiz = up * Math.Cos(az * Math.PI / 4) + side * Math.Sin(az * Math.PI / 4);
                foreach (var el in elevations)
                    foreach (var z in overKm)
                    {
                        var target = q * (1 + (h + z) / R);
                        var d = (horiz * -Math.Cos(el * Math.PI / 180) - q * Math.Sin(el * Math.PI / 180)).Normalized;
                        var cam = target - d * (RangeKm / R);
                        if ((cam.Length - 1) * R - HalogenTerrain.HeightKm(W, cam.Normalized, 0) < .002) continue;   // in the open air
                        var world = World(cam);
                        var df = F(d);
                        worlds.Add(world);
                        input.Add(world.CamRel with { W = 0 }); input.Add(V(df, ShellEnd(cam, df))); input.Add(new Vector4((float)Pix8K, 1, worlds.Count - 1, 0));
                        owner.Add(pi);
                    }
            }
        }
        var ws = worlds.ToArray();
        int n = ws.Length;
        using var production = new Probe(true);
        using var reference = ProbeWith("bound 6", BoundLine, "constant float halSlopeBound = 6.f;");
        Assert.Equal(3f, production.Turn()[306]);
        Assert.Equal(6f, reference.Turn()[306]);
        var a = production.March(ws, Plane(ws), [.. input]);
        var b = reference.March(ws, Plane(ws), [.. input]);
        int disagree = 0, misplaced = 0, hits = 0;
        double worst = 0, worstTol = 0;
        for (var pi = 0; pi < places.Length; pi++)
        {
            int pHits = 0, pRays = 0; double pWorst = 0; float pSteps = 0, pRefSteps = 0;
            for (var i = 0; i < n; i++)
            {
                if (owner[i] != pi) continue;
                pRays++;
                bool ha = a[i].Y > .5f, hb = b[i].Y > .5f;
                pSteps = Math.Max(pSteps, a[i].Z); pRefSteps = Math.Max(pRefSteps, b[i].Z);
                if (ha != hb)
                {
                    disagree++;
                    log.WriteLine($"  place {pi}, ray {i}: production {(ha ? "hit" : "miss")} at {a[i].X * R * 1000:0.000} m, bound 6 {(hb ? "hit" : "miss")} at {b[i].X * R * 1000:0.000} m");
                    continue;
                }
                if (!ha) continue;
                pHits++; hits++;
                double diffM = Math.Abs((double)a[i].X - b[i].X) * R * 1000, tolM = Math.Min(1, .5 * Pix8K * b[i].X * R * 1000);
                pWorst = Math.Max(pWorst, diffM);
                if (diffM / tolM > worst / Math.Max(worstTol, 1e-12)) { worst = diffM; worstTol = tolM; }
                if (diffM > tolM)
                {
                    misplaced++;
                    log.WriteLine($"  place {pi}, ray {i}: production hit at {a[i].X * R * 1000:0.000} m, bound 6 at {b[i].X * R * 1000:0.000} m: {diffM:0.000} m apart, over {tolM:0.000} m");
                }
            }
            var pl = places[pi];
            log.WriteLine($"place {pi} (Random({pl.Seed})): {pl.Deg:0.0}°, height {HalogenTerrain.HeightKm(W, pl.Q, 0):0.000} km; {pRays} rays, {pHits} hit; "
                + $"worst |production − bound 6| {pWorst * 1000:0.000} mm; most steps {pSteps} (bound 6: {pRefSteps})");
        }
        log.WriteLine($"{n} rays at {places.Length} places, {hits} hit in both; {disagree} disagree on hit or miss, {misplaced} hits apart by more than "
            + $"min(1 m, half an 8K pixel); the worst is {worst * 1000:0.000} mm against {worstTol * 1000:0.0} mm");
        Assert.True(hits >= n * 3 / 4, $"only {hits} of {n} rays hit: the rays do not reach the steep places");
        Assert.True(disagree == 0, $"{disagree} of {n} rays disagree with the march at bound 6 on hit or miss");
        Assert.True(misplaced == 0, $"{misplaced} of {hits} hits are further from the march at bound 6's than min(1 m, half an 8K pixel)");
    }

    [Fact]
    public void NoiseSlopeRms_IsTheBasissOwn()
    {
        // Ruling CR: the dropped slope's per-octave RMS slope is the basis's own, not a factor fitted to the terrain. This
        // measures it from the noise alone: the RMS of N's analytic gradient over 400,000 random points and seeds (in
        // lattice units), times √(2/3) for the tangential part of an isotropic 3-D gradient. Pinned to 0.5%.
        var rng = new Random(1);
        double g2 = 0; const int count = 400_000;
        for (var i = 0; i < count; i++)
        {
            double x = rng.NextDouble() * 1000 - 500, y = rng.NextDouble() * 1000 - 500, z = rng.NextDouble() * 1000 - 500;
            HalogenTerrain.NG(x, y, z, (uint)rng.Next(0, 1000), out var g);
            g2 += D3.Dot(g, g);
        }
        var rms = Math.Sqrt(g2 / count);
        var tangential = rms * Math.Sqrt(2.0 / 3);
        log.WriteLine($" RMS |∇N| {rms:0.0000} per lattice unit; tangential {tangential:0.0000}; NoiseSlopeRms {HalogenTerrain.NoiseSlopeRms}");
        Assert.True(Math.Abs(tangential / HalogenTerrain.NoiseSlopeRms - 1) < .005,
            $"the basis's tangential RMS slope is {tangential:0.0000}, NoiseSlopeRms {HalogenTerrain.NoiseSlopeRms}");
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    public void DroppedSlope_CarriesTheFadedReliefOfEveryLayer()
    {
        // Ruling CM: the shading folds the slope of the octaves the footprint has faded out into its roughness, so relief
        // too fine to draw is still seen as roughness (halDroppedSlope). That slope must be the relief the march really
        // drops — every layer that runs through the dropped octaves, the highland and plains roughness as well as the
        // detail. Ruling CR: and the prediction must be unbiased, with no fitted factor — within 0.8–1.25 of the measured
        // slope in the highlands and on the plains. Measured here against the field itself: at places in each province,
        // off the massifs and the canyons, the dropped relief is the full-resolution base height less the height at the
        // footprint, and its slope is a central difference (5 cm, against the finest octave's 1.2 m cells) along two
        // perpendicular tangents; the RMS over the places, against DroppedSlope's RMS.
        var rng = new Random(3131);
        var regions = new List<(string Name, List<D3> Qs)> { ("highlands", []), ("plains", []) };
        while (regions.Any(r => r.Qs.Count < 300))
        {
            var q = RandomDir(rng);
            var m = HalogenTerrain.MasksAt(W, q);
            if (m.Massif > 1e-9 || m.Canyon > 1e-9) continue;
            if (m.Highland > .999 && regions[0].Qs.Count < 300) regions[0].Qs.Add(q);
            else if (m.Highland < .001 && regions[1].Qs.Count < 300) regions[1].Qs.Add(q);
        }
        var qs = regions[0].Qs;
        var misses = new List<string>();
        foreach (var (name, places) in regions)
            foreach (var fp in (double[])[1e-4, 1e-5])
            {
                var eps = 5e-5 / R;
                double measured = 0, predicted = 0;
                foreach (var q in places)
                {
                    var e1 = D3.Cross(q, Math.Abs(q.X) < .9 ? new D3(1, 0, 0) : new D3(0, 1, 0)).Normalized;
                    var e2 = D3.Cross(q, e1);
                    double Dropped(D3 p) => HalogenTerrain.BaseHeightKm(W, p, 0) - HalogenTerrain.BaseHeightKm(W, p, fp);
                    double Along(D3 e) => (Dropped((q + e * eps).Normalized) - Dropped((q - e * eps).Normalized)) / (2 * eps * R);
                    double g1 = Along(e1), g2 = Along(e2);
                    measured += g1 * g1 + g2 * g2;
                    var s = HalogenTerrain.DroppedSlope(W, q, fp);
                    predicted += s * s;
                }
                measured = Math.Sqrt(measured / places.Count); predicted = Math.Sqrt(predicted / places.Count);
                var ratio = predicted / measured;
                log.WriteLine($" {name}, footprint {fp * R * 1000:0} m, {places.Count} places: the dropped relief's RMS slope {measured:0.0000} "
                    + $"(central difference), DroppedSlope's RMS {predicted:0.0000}, ratio {ratio:0.000}");
                if (ratio < .8 || ratio > 1.25)
                    misses.Add($"{name}, {fp * R * 1000:0} m footprint: DroppedSlope's RMS {predicted:0.0000} against the measured "
                        + $"{measured:0.0000}, ratio {ratio:0.000}, outside 0.8–1.25");
            }
        // and the shader's is the twin's: the same places and footprints through halogen_dropped_probe
        if (OperatingSystem.IsMacOS())
        {
            var worlds = new[] { World(qs[0] * (1 + 10 / R)) };
            var input = new List<Vector4>();
            var fps = (double[])[1e-4, 1e-5, 1e-6];
            foreach (var fp in fps) foreach (var q in qs) { input.Add(new Vector4((float)q.X, (float)q.Y, (float)q.Z, (float)fp)); input.Add(Vector4.Zero); }
            foreach (var probe in Probes())
                using (probe)
                {
                    var gpu = probe.Dropped(worlds, [.. input]);
                    double worst = 0;
                    for (var i = 0; i < gpu.Length; i++)
                    {
                        var twin = HalogenTerrain.DroppedSlope(W, qs[i % qs.Count], fps[i / qs.Count]);
                        worst = Math.Max(worst, Math.Abs(gpu[i] - twin) / twin);
                    }
                    log.WriteLine($" {probe}: halDroppedSlope against the twin at {gpu.Length} points, worst relative difference {worst:0.0e+0}");
                    if (worst > 1e-4) misses.Add($"{probe}: halDroppedSlope differs from the twin by {worst:0.0e+0} of it");
                }
        }
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    [Fact]
    public void GrazingRays_At8K_StayUnderTheStepCap()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // The march's least step is half the pixel footprint, so at 8K (7680 px over the 60° the cap was sized at, 4× finer
        // than Pix) a horizon-skimming ray takes up to ~4× the steps it does at 1080p. Rays from 10 km within 3° of the
        // visible horizon (Ruling AB), and as many within 0.3° of it, where the misses skim the land longest: none may reach
        // the cap (a capped ray stops short and shows sky where a far massif is).
        const double Pix8K = Math.PI / 3 / 7680;
        const int n = 10_000;
        var dip = Math.Acos(1 / (1 + 10 / R));
        var rng = new Random(31);
        var worlds = new GpuWorld[2 * n]; var input = new Vector4[3 * 2 * n]; var el = new double[2 * n];
        for (var i = 0; i < 2 * n; i++)
        {
            D3 q;
            do q = RandomDir(rng); while (HalogenTerrain.HeightKm(W, q, 0) > 9.5);
            var cam = q * (1 + 10 / R);
            el[i] = (i < n ? 6 * rng.NextDouble() - 3 : .6 * rng.NextDouble() - .3) * Math.PI / 180;
            var d = F(Tangent(q, rng) * Math.Cos(-dip + el[i]) + q * Math.Sin(-dip + el[i]));
            worlds[i] = World(cam);
            input[3 * i] = worlds[i].CamRel with { W = 0 }; input[3 * i + 1] = V(d, ShellEnd(cam, d)); input[3 * i + 2] = new Vector4((float)Pix8K, 1, i, 0);
        }
        foreach (var probe in Probes())
            using (probe)
            {
                var res = probe.March(worlds, Plane(worlds), input);
                foreach (var (name, from, to) in new[] { ("within 3°", 0, n), ("within 0.3°", n, 2 * n) })
                {
                    var hits = Enumerable.Range(from, to - from).Where(i => res[i].Y > .5).Select(i => (double)res[i].Z).OrderBy(x => x).ToArray();
                    var misses = Enumerable.Range(from, to - from).Where(i => res[i].Y <= .5).Select(i => (double)res[i].Z).OrderBy(x => x).ToArray();
                    var most = Enumerable.Range(from, to - from).MaxBy(i => res[i].Z);
                    log.WriteLine($"{probe}: 8K, {to - from} rays {name} of the horizon: hits {hits.Length} (steps median {hits[hits.Length / 2]}, 99th {hits[(int)(hits.Length * .99)]}, max {hits[^1]}), " +
                        $"misses {misses.Length} (median {misses[misses.Length / 2]}, 99th {misses[(int)(misses.Length * .99)]}, max {misses[^1]}); most steps {res[most].Z} " +
                        $"({(res[most].Y > .5 ? "a hit" : "a miss")} at {res[most].X * R:0.0} km, {el[most] * 180 / Math.PI:+0.000;-0.000}° from the horizon); cap {HalogenTerrain.MaxStepsFor((float)Pix8K)}");
                }
                var capped = res.Count(r => r.Z >= HalogenTerrain.MaxStepsFor((float)Pix8K));
                Assert.True(capped == 0, $"{probe}: {capped} of {2 * n} rays reached the step cap {HalogenTerrain.MaxStepsFor((float)Pix8K)} at 8K");
            }
    }

    [Fact]
    public void FloatHeights_StayUnderATenthOfTheFootprint()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Where the gate goes (Ruling AS). An anchored height runs in df64 under the footprint PreciseFootprint and in float
        // from it up, and the footprint the gate is given is the pixel's own footprint at the sample (pix·t). The float
        // height's error is nearly constant in metres — it comes from the float fraction of large lattice coordinates, not
        // from the distance — so the gate must be where that error stops being a significant part of a pixel: under a tenth
        // of the footprint. Below, the same places and cameras at every footprint of a doubling grid, float (mode 1) against
        // df64 (mode 2), which is the very choice the gate makes; steep places (rift walls with their strata risers, massif
        // flanks) and random ones, 0 to 300 km from their anchors. PreciseFootprint must not be below the smallest footprint
        // of the grid from which the error stays under a tenth — below it, float error gets into a pixel. Above it the gate
        // only costs: df64 over a wider band than it needs (the measured cost is 3× the GPU time at 1080p, 6× at 8K), so the
        // upper side is bounded too. It needs both: the strata that replaced the terrace profile cut the float error from
        // 0.35 m worst to 0.092 m, which moved the threshold the measurement asks for from 1e-6 down to 2.5e-7, while
        // Ruling AS pins the gate at 2e-6 — three doublings of headroom, all of it on the safe side, and the price is df64
        // over a band three doublings wider than it needs. The upper side is held at those three doublings: it is there to
        // catch a gate raised past what the ruling fixed, not to chase the measurement down.
        var rng = new Random(29);
        var places = SteepPlaces(rng, 60, 60, 1).Concat(Enumerable.Range(0, 120).Select(_ => RandomDir(rng))).ToList();
        double[] fps = [6.25e-8, 1.25e-7, 2.5e-7, 5e-7, 1e-6, 2e-6, 4e-6, 8e-6, 1.6e-5, 3.2e-5, 6.4e-5, 1.28e-4, 2.56e-4];
        double[] kms = [0, 3, 30, 100, 300];

        var worlds = new List<GpuWorld>(); var anchors = new List<D3>(); var qs = new List<D3>();
        foreach (var q in places)
            foreach (var km in kms)
            {
                var g = World((q * Math.Cos(km / R) + Tangent(q, rng) * Math.Sin(km / R)) * (1 + 10 / R));
                worlds.Add(g); anchors.Add(new D3(g.Anchor.X, g.Anchor.Y, g.Anchor.Z)); qs.Add(q);
            }
        List<Vector4> flt = [], df = [];
        foreach (var fp in fps)
            for (var i = 0; i < worlds.Count; i++)
            {
                var p = F(qs[i] * (1 + HalogenTerrain.HeightKm(W, qs[i], fp) / R) - anchors[i]);
                flt.Add(V(p, fp)); flt.Add(new Vector4(1, i, 1, 0));                      // mode 1: float
                df.Add(V(p, fp)); df.Add(new Vector4(1, i, 2, 0));                        // mode 2: df64
            }

        var ws = worlds.ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var hf = probe.Heights(ws, Plane(ws), [.. flt]);
                var hd = probe.Heights(ws, Plane(ws), [.. df]);
                var worst = new double[fps.Length];
                for (var k = 0; k < fps.Length; k++)
                {
                    var err = Enumerable.Range(k * worlds.Count, worlds.Count).Select(i => Math.Abs(hf[i] - hd[i]) * 1000).OrderBy(x => x).ToArray();
                    worst[k] = err[^1];
                    log.WriteLine($"{probe}: footprint {fps[k] * R * 1000,8:0.000} m ({fps[k]:0.000e+00}): |float − df64| median {err[err.Length / 2]:0.0000} m, " +
                        $"99th {err[(int)(err.Length * .99)]:0.0000} m, worst {err[^1]:0.0000} m = {100 * err[^1] / (fps[k] * R * 1000):0.00}% of the footprint");
                }
                // the smallest footprint of the grid from which the error stays under a tenth of it, for it and every larger one
                var k0 = fps.Length;
                while (k0 > 0 && worst[k0 - 1] < .1 * fps[k0 - 1] * R * 1000) k0--;
                Assert.True(k0 < fps.Length, $"{probe}: the float error is a tenth of the footprint or more at every footprint measured");
                log.WriteLine($"{probe}: float stays under a tenth of the footprint from {fps[k0]:0.000e+00} ({fps[k0] * R * 1000:0.00} m) up; " +
                    $"PreciseFootprint is {HalogenTerrain.PreciseFootprint:0.000e+00} ({HalogenTerrain.PreciseFootprint * R * 1000:0.00} m)");
                Assert.True(HalogenTerrain.PreciseFootprint >= .999 * fps[k0] && HalogenTerrain.PreciseFootprint <= 8 * fps[k0],
                    $"{probe}: PreciseFootprint {HalogenTerrain.PreciseFootprint:0.000e+00} is not within three doublings of {fps[k0]:0.000e+00}, " +
                    $"the smallest footprint from which the float error stays under a tenth of it");
            }
    }

    [Fact]
    public void ErosionGradient_RunsInDf64_OnlyWhereFloatWouldShow()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // Ruling BN: precision follows the footprint. Under PreciseFootprint the height runs in df64, and the erosion's
        // gradient — the costliest part of it — is taken wholly in df64 only under HalogenErosion.PreciseGradFp; from there up
        // to PreciseFootprint it is the mixed pass of Ruling CQ: the octaves under 6 in float, octaves 6 on and the highland
        // layer in df64, the sums and the composition in df64 (it was all float until the highland layer and octaves 6–8
        // entered the gradient's field and the float error passed the bound, fix round 1). That is safe where its error on
        // the carve is under a tenth of the footprint, with a factor of two to spare: under a twentieth. Measured here as
        // FloatHeights measures the height's gate, GPU against GPU: the same df64 height with the gradient mixed (mode 5)
        // and in df64 (mode 3), and the all-float pass (mode 4) logged beside, at 300 steep places and 600 random ones, 0
        // and 30 km from their anchors, at the gate and at doublings either side. Asserted: from the gate up, the
        // difference is under a twentieth of the footprint; and the height the march takes (mode 2) is the mixed one from
        // the gate up and the df64 one under it, to the bit. Where the mixed pass would already hold is logged.
        var gate = (double)HalogenErosion.PreciseGradFp;
        var rng = new Random(31);
        var places = SteepPlaces(rng, 150, 150, 1).Concat(Enumerable.Range(0, 600).Select(_ => RandomDir(rng))).ToList();
        double[] fps = [.. new[] { 1 / 8.0, 1 / 4.0, 1 / 2.0, 1, 2, 3.98 }.Select(m => (double)(float)(gate * m))];
        Assert.True(fps[^1] < HalogenTerrain.PreciseFootprint);
        double[] kms = [0, 30];
        var worlds = new List<GpuWorld>(); var anchors = new List<D3>(); var qs = new List<D3>();
        foreach (var q in places)
            foreach (var km in kms)
            {
                var g = World((q * Math.Cos(km / R) + Tangent(q, rng) * Math.Sin(km / R)) * (1 + 10 / R));
                worlds.Add(g); anchors.Add(new D3(g.Anchor.X, g.Anchor.Y, g.Anchor.Z)); qs.Add(q);
            }
        Vector4[] Input(int mode)
        {
            var input = new List<Vector4>();
            foreach (var fp in fps)
                for (var i = 0; i < worlds.Count; i++)
                {
                    var p = F(qs[i] * (1 + HalogenTerrain.HeightKm(W, qs[i], fp) / R) - anchors[i]);
                    input.Add(V(p, fp)); input.Add(new Vector4(1, i, mode, 0));
                }
            return [.. input];
        }
        var ws = worlds.ToArray();
        foreach (var probe in Probes())
            using (probe)
            {
                var plane = Plane(ws);
                var hDf = probe.Heights(ws, plane, Input(3));
                var hFl = probe.Heights(ws, plane, Input(5));       // Ruling CQ: the mixed pass the march takes above the gate
                var hFloat = probe.Heights(ws, plane, Input(4));    // the all-float pass it replaced, for the log
                var hMarch = probe.Heights(ws, plane, Input(2));
                var worst = new double[fps.Length];
                int notGated = 0;
                for (var k = 0; k < fps.Length; k++)
                {
                    var idx = Enumerable.Range(k * worlds.Count, worlds.Count).ToArray();
                    var err = idx.Select(i => Math.Abs(hFl[i] - hDf[i]) * 1e6).OrderBy(x => x).ToArray();     // mm
                    worst[k] = err[^1];
                    var errF = idx.Select(i => Math.Abs(hFloat[i] - hDf[i]) * 1e6).OrderBy(x => x).ToArray();
                    var want = fps[k] >= gate ? hFl : hDf;
                    var off = idx.Count(i => hMarch[i] != want[i]);
                    notGated += off;
                    log.WriteLine($"{probe}: footprint {fps[k] * R * 1000,7:0.000} m ({fps[k]:0.000e+00}, {fps[k] / gate:0.###} of the gate): " +
                        $"|mixed gradient − df64 gradient| median {err[err.Length / 2]:0.0000} mm, 99th {err[(int)(err.Length * .99)]:0.0000} mm, " +
                        $"worst {err[^1]:0.0000} mm = 1/{fps[k] * R * 1e6 / err[^1]:0} of the footprint; the march's height is the " +
                        $"{(fps[k] >= gate ? "mixed" : "df64")}-gradient one at {idx.Length - off} of {idx.Length}; the all-float pass's worst {errF[^1]:0.0000} mm");
                }
                {
                    // where the tail is: the worst place, what ground it is, and how many places are over 5 and 20 mm
                    var e0 = Enumerable.Range(0, worlds.Count).Select(i => Math.Abs(hFl[i] - hDf[i]) * 1e6).ToArray();
                    var wi = Array.IndexOf(e0, e0.Max());
                    var gq = HalogenTerrain.GroundAt(W, qs[wi], fps[0], true);
                    var slope = HalogenTerrain.LandGradient(W, qs[wi], fps[0], out _).Length / R;
                    log.WriteLine($"{probe}: worst at place {wi / kms.Length} ({(wi / kms.Length < 300 ? "steep" : "random")}, {kms[wi % kms.Length]} km from its anchor): " +
                        $"height {gq.Km:0.000} km, carve {gq.ErosionKm * 1000:0.0} m, land slope {slope:0.000}; places over 5 mm {e0.Count(x => x > 5)}, over 20 mm {e0.Count(x => x > 20)} of {e0.Length}");
                }
                for (var k = 0; k < fps.Length; k++)
                    if (fps[k] >= gate)
                        Assert.True(worst[k] < fps[k] * R * 1e6 / 20,
                            $"{probe}: at {fps[k]:0.000e+00} the mixed gradient's carve is {worst[k]:0.000} mm off, over a twentieth of the footprint");
                var k0 = fps.Length;
                while (k0 > 0 && worst[k0 - 1] < fps[k0 - 1] * R * 1e6 / 20) k0--;
                log.WriteLine($"{probe}: under a twentieth of the footprint from {fps[k0]:0.000e+00} ({fps[k0] * R * 1000:0.000} m) up; the gate is {gate:0.000e+00} ({gate * R * 1000:0.000} m)");
                // Ruling CQ fixed the precision above the gate and kept the gate: the mixed pass now holds below it too, so
                // where the gate could stand is information, not an assertion (it was one while the float pass set it)
                if (gate > 4.001 * fps[k0])
                    log.WriteLine($"{probe}: the mixed pass already holds from {fps[k0]:0.000e+00}, more than two doublings under the gate "
                        + $"{gate:0.000e+00} (kept by Ruling CQ)");
                Assert.True(notGated == 0, $"{probe}: {notGated} heights are not the gradient the gate picks for their footprint");
            }
    }
}
