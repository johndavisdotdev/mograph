using System.Numerics;
using System.Runtime.InteropServices;
using Mograph.Controls.Layers;

namespace Mograph.Controls.Preview.Bodies;

[StructLayout(LayoutKind.Sequential)]
public struct LookInfo { public int X, Y, Z, W; }

/// <summary>One star or planet look for the shader (matches <c>Look</c> in Kerr.metal). Info: x the instance it rides
/// on (its place, at every moment of the motion history, is that instance's), y the kind (0 ends the list), z for a
/// planet the star look that lights it (−1: none), w the index into the worlds (−1: none). Lengths in the vectors are in units of the body's radius.
///
/// Star:   A (object radius, seed, Teff, —) B (granule ΔT rms K, granule size, evolution, spot coverage)
///         C (spot ΔT K, faculae, chromosphere, chromosphere height) D (corona, lens flare, —) E centre intensity rgb
///         F limb a rgb, G limb b rgb, H x_c = c₂/(λ_c Teff) rgb
/// Planet: Info.w the index of its world in the world block list (halogen planets, see HalogenPack), else −1.
///         A (object radius, seed, top of the air, multiple scattering) B (Rayleigh rgb, its scale height)
///         C (Mie scattering rgb, its scale height) D (Mie extinction rgb, g) E (ozone rgb, layer centre)
///         F (ozone half-width, ocean, relief, ice) G (vegetation, clouds, cloud height, cloud opacity) H (night glow, —)</summary>
[StructLayout(LayoutKind.Sequential)]
public struct GpuLook
{
    public LookInfo Info;
    public Vector4 A, B, C, D, E, F, G, H;
}

public static class BodyLook
{
    public const int End = 0, Star = 1, Planet = 2;

    /// <summary>A star's photometry at a temperature (from Julia's tables).</summary>
    public static StarPhotometry StarAt(double teff) => LookTables.Star(teff);

    static Vector4 V(Vector3 v, float w = 0) => new(v, w);
    static Vector3 V3(double[] a, double k = 1) => new((float)(a[0] * k), (float)(a[1] * k), (float)(a[2] * k));

    /// <summary>The looks in shader form (stars first, ended by a kind-0 entry), the light each star gives, the world
    /// blocks of the halogen planets (in look order, ended by a zero entry; one zero entry when there are none) and their
    /// lake maps end to end, which each world's <c>Lake</c> indexes into.</summary>
    internal sealed record PackedLooks(GpuLook[] Packed, List<GpuLight> Lights, GpuWorld[] Worlds, float[] Lakes)
    {
        public void Deconstruct(out GpuLook[] packed, out List<GpuLight> lights) { packed = Packed; lights = Lights; }
    }

    internal static PackedLooks Pack(IReadOnlyList<BodyLookLayer> looks, Func<MeshLayer, int> instanceOf,
        IReadOnlyList<MeshLayer> meshes, Func<MeshLayer, (Vector3 Centre, float Radius)> sphere)
    {
        var list = new List<GpuLook>(); var lights = new List<GpuLight>(); var worlds = new List<GpuWorld>();
        var lakeParts = new List<float[]>(); var lakeAt = 0;
        MeshLayer? Mesh(BodyLookLayer b) => meshes.FirstOrDefault(m => m.Id == b.TargetLayerId);
        double firstTeff = 5772;
        foreach (var s in looks.OfType<StarLayer>())
        {
            if (Mesh(s) is not { } m) continue;
            var inst = instanceOf(m); if (inst < 0) continue;
            if (list.Count == 0) firstTeff = s.Temperature;
            var ph = StarAt(s.Temperature); var (c, r) = sphere(m);
            var k = (float)(s.Brightness * s.Opacity);
            float R(double km) => (float)(km / s.RadiusKm);
            list.Add(new GpuLook
            {
                Info = new LookInfo { X = inst, Y = Star, Z = -1, W = -1 },
                A = new Vector4(r, (float)s.Seed, (float)s.Temperature, 0),
                B = new Vector4((float)s.GranuleContrast, R(s.GranuleSizeKm), (float)s.Evolution, (float)s.SpotCoverage),
                C = new Vector4((float)s.SpotContrast, (float)s.Faculae, (float)s.Chromosphere, R(s.ChromosphereKm)),
                D = new Vector4((float)s.Corona, (float)s.Flare, 0, 0),
                E = V(ph.Centre * k), F = V(V3(ph.LimbA, s.LimbDarkening)), G = V(V3(ph.LimbB, s.LimbDarkening)), H = V(V3(ph.X)),
            });
            // the disk's mean radiance, with the limb darkening as the layer sets it (1 − a/3 − b/6 of the centre)
            var mean = ph.Mean * k;
            if (s.LimbDarkening != 1)
                for (var ch = 0; ch < 3; ch++)
                {
                    double f(double l) => 1 - ph.LimbA[ch] * l / 3 - ph.LimbB[ch] * l / 6;
                    mean[ch] *= (float)(f(s.LimbDarkening) / f(1));
                }
            var o2w = m.ObjectToWorld();
            var wr = r * new Vector3(o2w.M11, o2w.M12, o2w.M13).Length();
            lights.Add(new GpuLight
            {
                Type = LightKind.Area, Shape = (int)AreaShape.Sphere, Shadows = 1, Color = new Vector4(mean, 0),
                Pos = new Vector4(Vector3.Transform(c, o2w), wr), U = new Vector4(wr, 0, 0, 0), V = new Vector4(0, wr, 0, 4 * MathF.PI * wr * wr),
            });
        }
        var firstStar = list.Count > 0 ? 0 : -1;
        foreach (var p in looks.OfType<PlanetLayer>())
        {
            if (Mesh(p) is not { } m) continue;
            var inst = instanceOf(m); if (inst < 0) continue;
            var (_, r) = sphere(m);
            // the air's band coefficients for the first star's light, scaled to this planet: per planet radius
            var (ray, mieS, mieE, oz) = LookTables.Air(firstTeff);
            var k = (float)(p.RadiusKm * 1000);
            var on = p.AtmosphereKm > 0 && p.Opacity > 0 ? 1f : 0f;   // a planet with no air (height 0) draws none
            float dens = (float)p.AirDensity * k * on, haze = (float)(p.Haze * p.AirDensity) * k * on, ozone = (float)p.Ozone * k * on;
            float R(double km) => (float)(km / p.RadiusKm);
            var rayleighKm = p.RayleighScaleKm; var world = -1;
            if (p.IsHalogen)
            {
                // a halogen planet's O₂ air is its physics', not the layer's density and scale height
                var hw = HalogenPack.WorldOf(p);
                dens = (float)HalogenAir.AirDensityRelative(hw) * k * on; rayleighKm = HalogenAir.AirScaleHeightKm(hw, hw.DatumK);
                // Ruling Q: the haze is dust, Ångström 0, so its coefficient is MographLook's own mie_scatter with no
                // wavelength term — grey in all three channels, not the Ångström table's reddened triple — and the
                // layer's haze alone sets its density. Scaling it by the layer's air density, as an earth-like planet
                // does, would move the dust with the O₂ pressure, which has nothing to do with how much dust is up.
                haze = (float)p.Haze * k * on;
                mieS = new Vector3((float)HalogenAir.GreyMie); mieE = mieS / (float)HalogenAir.MieAlbedo;
                // and no ozone: this air is O₂ and Cl₂ (MographLook's halogen_air sets ozone to 0)
                ozone = 0;
                var gw = HalogenPack.Pack(p, firstTeff);
                // the chlorine the world's basins hold, built once per (world, seed) and kept
                var lake = HalogenLakes.Of(hw);
                // and the erosion filter's basin-depth plane after it in the same buffer: the quantity Johansen's
                // altitude fade approximates, the lake map's own Depth from the one flood that found the levels (Rulings
                // AW, AO), each 4×4 block of cells averaged (HalogenErosion.Plane). Lake.W is its offset (−1 would mean
                // none, which the shader reads as no erosion) and its grid is the lake map's divided by
                // HalogenErosion.DepthStep, so the shader derives its width and height from lake.y and lake.z and needs
                // no further fields. HalogenErosion.Of keeps one plane per map, so a frame that changed nothing hands
                // the join the same arrays and nothing is uploaded again.
                var plane = HalogenErosion.Of(hw);
                gw.Lake = new LookInfo { X = lakeAt, Y = lake.Width, Z = lake.Height, W = lakeAt + lake.Shader.Length };
                lakeParts.Add(lake.Shader); lakeAt += lake.Shader.Length;
                lakeParts.Add(plane.Km); lakeAt += plane.Km.Length;
                // and the gas pools' thickness after that, on the lake map's own grid (HalogenPool.Of, kept per map):
                // the shader finds it past the depth plane from lake.y and lake.z, as it finds the plane, and reads it only
                // where phys[4].w — n_pool in its units — is set, which is the layer's switch. It is always laid in the
                // buffer, so switching the pools changes one float and uploads nothing.
                var pool = HalogenPool.Of(lake);
                lakeParts.Add(pool); lakeAt += pool.Length;
                if (p.Pools >= .5) { var ph = gw.GetPhys(4); ph.W = (float)HalogenPool.ShaderDensity(hw); gw.SetPhys(4, ph); }
                world = worlds.Count; worlds.Add(gw);
            }
            list.Add(new GpuLook
            {
                Info = new LookInfo { X = inst, Y = Planet, Z = firstStar, W = world },
                A = new Vector4(r, (float)p.Seed, 1 + R(p.AtmosphereKm), (float)p.MultipleScattering),
                B = V(ray * dens, R(rayleighKm)), C = V(mieS * haze, R(p.HazeScaleKm)), D = V(mieE * haze, (float)p.HazeAnisotropy),
                E = V(oz * ozone, R(25)),
                F = new Vector4(R(15), (float)p.Ocean, R(p.ReliefKm), (float)p.Ice),
                G = new Vector4((float)p.Vegetation, (float)p.Clouds, R(p.CloudKm), (float)p.CloudOpacity),
                H = new Vector4((float)p.NightGlow, 0, 0, 0),
            });
        }
        list.Add(default);
        worlds.Add(default);                                         // the end entry
        return new PackedLooks([.. list], lights, worlds.Count > 1 ? [.. worlds] : [default], HalogenLakes.Join(lakeParts));
    }
}
