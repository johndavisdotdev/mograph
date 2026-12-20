using System.Numerics;
using System.Runtime.InteropServices;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview.Bodies;

/// <summary>One anchored octave of a halogen planet's terrain (matches <c>Octave</c> in Kerr.metal): the integer lattice cell
/// and the fractional offset of the anchor.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuOctave { public LookInfo Cell; public Vector4 Frac; }

/// <summary>
/// A halogen planet's world block for the shader (matches <c>World</c> in Kerr.metal, buffer 23, byte for byte; 1760 bytes):
/// <code>
///   phys[5]  (radius km, gravity, O₂ bar, datum K) (lapse K/km, tropopause km, humidity, frost line km: +Inf if never)
///            (peak km, rift km, storm cover, storm top km) (seed, Kn, air H km, n₀: Cl₂ column per planet radius, 10²⁰ cm⁻²)
///            (σ_R,Cl₂ at 550 nm in 10⁻²⁰ cm², O₂ Rayleigh β at the datum per planet radius, erosion: 1 on, 0 off,
///             n_pool: the gas pools' density per planet radius, 10²⁰ cm⁻², 0 = no pools; BodyLook sets it)
///   kt[54]   rgb-flat, xyz-flat, xyz-rayleigh in turn: k, w, r (3·Kn floats each; r = the term's mean (550/λ)⁴)
///   anchor   xyz the anchor in object space, w |anchor|² − 1; w = NaN: the planet is not anchored
///   camRel   xyz camera − anchor in object space, w the camera's altitude km; zero when not anchored
///   lake     (offset into lakes, width, height, the basin-depth plane's offset; the pools' thickness follows it)
///   oct[24]  per anchored octave k = 0 … 21: cell.xyz the anchor's lattice cell, frac.xyz its fraction (hi); for the land
///            octaves (k ≤ 10) the fraction's rest (lo) in cell.w (as float bits), frac.w and slot k % 8 of oct[22 + k/8]
///            (cell.xyzw as float bits, then frac.xyzw), for the df64 heights near the camera (HalogenTerrain.Anchor)
/// </code>
/// The arrays are fixed buffers of floats (the octaves' ints ride as float bits); the accessors read them as float4s.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct GpuWorld
{
    public const int Octaves = 24;
    public fixed float Phys[20];
    public fixed float Kt[216];
    public Vector4 Anchor, CamRel;
    public LookInfo Lake;
    public fixed float Oct[Octaves * 8];

    public readonly Vector4 GetPhys(int i) { fixed (float* p = Phys) return new Vector4(p[4 * i], p[4 * i + 1], p[4 * i + 2], p[4 * i + 3]); }
    public void SetPhys(int i, Vector4 v) { fixed (float* p = Phys) { p[4 * i] = v.X; p[4 * i + 1] = v.Y; p[4 * i + 2] = v.Z; p[4 * i + 3] = v.W; } }
    public readonly Vector4 GetKt(int i) { fixed (float* p = Kt) return new Vector4(p[4 * i], p[4 * i + 1], p[4 * i + 2], p[4 * i + 3]); }
    /// <summary>Float <paramref name="i"/> of the octaves' storage (cell ints as bits, then frac, eight to an octave).</summary>
    public readonly float GetOct(int i) { fixed (float* p = Oct) return p[i]; }
    public void SetOctave(int i, GpuOctave o)
    {
        fixed (float* p = Oct)
        {
            p[8 * i] = BitConverter.Int32BitsToSingle(o.Cell.X); p[8 * i + 1] = BitConverter.Int32BitsToSingle(o.Cell.Y);
            p[8 * i + 2] = BitConverter.Int32BitsToSingle(o.Cell.Z); p[8 * i + 3] = BitConverter.Int32BitsToSingle(o.Cell.W);
            p[8 * i + 4] = o.Frac.X; p[8 * i + 5] = o.Frac.Y; p[8 * i + 6] = o.Frac.Z; p[8 * i + 7] = o.Frac.W;
        }
    }
    internal void SetKt(ReadOnlySpan<float> all) { fixed (float* p = Kt) all[..216].CopyTo(new Span<float>(p, 216)); }
}

public static class HalogenPack
{
    /// <summary>The planet layer's physical parameters as a <see cref="HalogenWorld"/> (<c>relief</c> is the peak height).</summary>
    public static HalogenWorld WorldOf(PlanetLayer p) => new(p.RadiusKm, p.Gravity, p.O2Bar, p.DatumK, p.LapseKPerKm, p.TropopauseKm, p.Humidity,
        p.ReliefKm, p.RiftKm, p.StormCover, p.StormTopKm, p.Seed, p.Erosion);

    /// <summary>The world block of a halogen planet lit by a star of effective temperature <paramref name="teff"/>. It is
    /// unanchored (anchor.w = NaN, camRel and the octaves zero) until the geometry fills the anchor in per frame.</summary>
    public static GpuWorld Pack(PlanetLayer p, double teff) => Pack(WorldOf(p), teff);

    /// <summary>The world block of a halogen world lit by a star of effective temperature <paramref name="teff"/>, unanchored
    /// (<see cref="HalogenTerrain.AnchorInto"/> anchors it at a camera).</summary>
    public static GpuWorld Pack(HalogenWorld w, double teff)
    {
        var kn = HalogenTables.Kn;
        if (kn * 9 * 3 != 216) throw new InvalidOperationException($"halogen-tables.txt has K = {kn}; the world block holds 8 terms per channel");
        var g = new GpuWorld();
        var airH = HalogenAir.AirScaleHeightKm(w, w.DatumK);
        g.SetPhys(0, new Vector4((float)w.RadiusKm, (float)w.Gravity, (float)w.O2Bar, (float)w.DatumK));
        g.SetPhys(1, new Vector4((float)w.LapseKPerKm, (float)w.TropopauseKm, (float)w.Humidity, (float)HalogenAir.FrostLineKm(w)));
        g.SetPhys(2, new Vector4((float)w.PeakKm, (float)w.RiftKm, (float)w.StormCover, (float)w.StormTopKm));
        g.SetPhys(3, new Vector4((float)w.Seed, kn, (float)airH, (float)(HalogenAir.Cl2Density(w, 0) * w.RadiusKm * 1e5 / 1e20)));
        g.SetPhys(4, new Vector4((float)HalogenAir.Cl2Rayleigh550, (float)HalogenAir.O2RayleighBeta(w), w.Erosion >= .5 ? 1 : 0, 0));
        var kt = new List<float>(216);
        foreach (var (k, ww, r) in new[] { HalogenTables.RgbFlat(teff), HalogenTables.XyzFlat(teff), HalogenTables.XyzRayleigh(teff) }) { kt.AddRange(k); kt.AddRange(ww); kt.AddRange(r); }
        g.SetKt([.. kt]);
        g.Anchor = new Vector4(0, 0, 0, float.NaN);
        return g;
    }

    /// <summary>Within this many planet radii of its centre the camera anchors a halogen planet (farther, its march is
    /// unanchored: the footprint is coarse enough for float).</summary>
    public const double AnchorRadii = 2;

    /// <summary>
    /// Every frame: anchor each halogen planet's world block at the camera (<paramref name="camera"/>, world units, double),
    /// so the shader's first step marches from camRel, the camera less the anchor, computed here in double. The camera is
    /// taken into the planet's object space through its instance's world-to-object transform (Matrix4x4.Invert of
    /// ObjectToWorld, the very matrix the kernel uses), its entries widened to double, and scaled to planet radii by the
    /// look's object radius. A camera <see cref="AnchorRadii"/> or more from the centre leaves the planet unanchored:
    /// anchor.w = NaN, camRel and the octaves zero.
    /// </summary>
    internal static void AnchorAt(GpuWorld[] worlds, GpuLook[] looks, GpuInst[] instances, Vec3 camera)
    {
        foreach (var l in looks)
        {
            if (l.Info.Y != BodyLook.Planet || l.Info.W < 0 || l.Info.W >= worlds.Length || l.Info.X < 0 || l.Info.X >= instances.Length) continue;
            ref var g = ref worlds[l.Info.W];
            var m = instances[l.Info.X].W2O;
            double x = camera.X, y = camera.Y, z = camera.Z, r = l.A.X;
            var c = new D3(
                (x * (double)m.M11 + y * (double)m.M21 + z * (double)m.M31 + m.M41) / r,
                (x * (double)m.M12 + y * (double)m.M22 + z * (double)m.M32 + m.M42) / r,
                (x * (double)m.M13 + y * (double)m.M23 + z * (double)m.M33 + m.M43) / r);
            if (c.Length < AnchorRadii) HalogenTerrain.AnchorInto(ref g, g.GetPhys(0).X, c);
            else
            {
                g.Anchor = new Vector4(0, 0, 0, float.NaN); g.CamRel = Vector4.Zero;
                for (var k = 0; k < GpuWorld.Octaves; k++) g.SetOctave(k, default);
            }
        }
    }
}
