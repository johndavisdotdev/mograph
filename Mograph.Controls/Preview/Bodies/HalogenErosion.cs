namespace Mograph.Controls.Preview.Bodies;

/// <summary>
/// The erosion filter: branching gullies and V-valleys cut into the height field, point by point.
///
/// <para>Reimplemented from the published description of Rune Skovbo Johansen's <i>Advanced Terrain Erosion Filter</i>
/// (March 2026), whose lineage is IQ's derivative-damped fBm → guil's "Gavoronoise" → Clay John's "Eroded Terrain
/// Noise" (2018) → Fewes (2023) → Johansen. The reference implementation is MPL-2.0 and none of it is in this
/// repository (Ruling AI): what is reproduced here is the structure the article states — point-wise samples that read
/// no neighbours; the height gradient orienting an extruded sine (cosine the height offset, sine the slope change);
/// grid cells with a random pivot, blended smoothly across neighbours; an octave ladder of lacunarity 2 and gain 0.5
/// in which each octave aligns to the slope the earlier ones left; a signed lift/carve magnitude; and a suppressing
/// mask.</para>
///
/// <para><b>Five adaptations, all forced by this renderer and none of them in the sources.</b>
/// <list type="number">
/// <item><b>Sphere, not plane.</b> The filter is 2D in the article (a height over a plane). Here the height is a
/// function of a unit direction and no 2D chart of a sphere is seam-free, so the cells are cells of the terrain's own
/// turned 3D lattice — the same lattice, hash and quintic fade as <see cref="HalogenTerrain"/>'s gradient noise. Eight
/// cells an octave (the 2×2×2 around the sample), not the reference's sixteen, because the blend is the lattice's own
/// trilinear quintic rather than a wider radial kernel. The turn is a rotation times 2.03, hence conformal, so an
/// angle — and with it the stripe direction — carries from the sphere into the lattice unchanged.</item>
/// <item><b>The octaves are the base ladder's.</b> Octaves <see cref="From"/> … <c>From + Octaves − 1</c> of
/// <see cref="HalogenTerrain"/>'s own ladder, which makes the lacunarity 2.03 rather than 2 (close to the published
/// value, and the lineage's own advice is a detuned lacunarity) and means the anchor the CPU already computes for the
/// base height serves the filter too, so the filter is exact near the camera for nothing.</item>
/// <item><b>Basin depth replaces the altitude fade</b> (Ruling BH): see <see cref="Fade"/>.</item>
/// <item><b>The gradient is df64 where the heights are</b> (Ruling BI). The stripe phase is <c>Phase·dot(r, across)</c>
/// with <c>r</c> up to a cell away from the pivot, so an error δθ in the stripe direction moves the height by about
/// <c>(added slope)·(cell size)·δθ</c> — the lever arm is a whole cell, kilometres. The land composition's chain rule
/// cancels its layers' contributions by up to 24 times, so a float gradient pass agrees with this double one to 4e-5 of
/// direction at worst, whatever the grouping: tens of millimetres of carve against a 1 mm parity bound. On the shader's
/// precise path the height is df64 under <see cref="HalogenTerrain.PreciseFootprint"/>, but the gradient pass, its
/// tangential projection and the basin-depth lookup are df64 (halEroGradD, halEroDepthAtD, agreeing with this to 6e-7)
/// only under <see cref="PreciseGradFp"/>, a quarter of it (Ruling BN); from there up, and everywhere off the precise
/// path, the float pass serves, and the bound is a tenth of the footprint. The cells' coordinate on both sides
/// is the base ladder's own Tᵏ·q, iterated in double. Measured numbers are in the task report.</item>
/// <item><b>The gradient's field has no creases</b> (Ruling BY). The carve is a function of the gradient's direction and
/// size, so wherever the gradient jumps the ground steps — by up to 490 m within a micrometre, which no march can
/// follow. The gradient is therefore read from a field whose gradient is continuous: the land band-limited to
/// <see cref="GradFp"/>, its ridged crests rounded (<see cref="RidgeSoft"/>), the ridged weights' min() and the
/// alcoves' max() rounded as well (Ruling CC), and its canyons' union, max(c1, c2) in the height, made the smooth
/// <c>c1 + c2 − c1·c2</c> (HalogenTerrain.ComposeGrad). The highland roughness is in it (Ruling CC): the gullies read
/// the slope of the cratered south's relief.</item>
/// </list></para>
/// </summary>
public static class HalogenErosion
{
    /// <summary>The base ladder's octave the gully ladder starts at: 2.03⁹ = 585 cells to the planet radius, a
    /// wavelength of 5.8 km — Ruling BL's retune (from 6, 48 km), a ladder of side canyons at the brief's Grand Canyon
    /// scale. See adaptation 2 for why the octaves are the base ladder's own.</summary>
    public const int From = 9;
    /// <summary>Octaves of gullies, the reference's default (its range is 1–8; the octave count is its main cost
    /// control). Five: 5.8 km down to 0.34 km (octaves 9–13), and all of them inside <see cref="HalogenTerrain.Land"/>,
    /// so the double-float path has their anchored coordinates already.</summary>
    public const int Octaves = 5;
    /// <summary>Amplitude ratio between one octave and the next (the reference's gain).</summary>
    public const float Gain = .5f;
    /// <summary>
    /// The lift/carve magnitude, the reference port's value. Negative carves: the delta is <c>Lift·a·(1 − cos φ)</c>, so
    /// the ground between the grooves keeps its height and the grooves cut down from it by up to 2·0.65·a. The mean
    /// lowering is <c>Lift·a</c> — "0.65 of the magnitude", carved — and it is proportional to the slope through
    /// <c>a</c>, which is what makes steep ground erode more than gentle.
    /// <para>The obvious alternative reading, a negative scale on the whole of a zero-mean <c>cos</c> delta, is
    /// <b>vacuous here and measurably so</b>: with each cell's phase measured from its own random pivot, negating the
    /// field is a relabelling. Measured over 4000 places it moved the delta's mean by 0.1 m on a ±700 m spread and
    /// changed no statistic. A "carve" that cannot be told from a "lift" is not the published one, so the magnitude is
    /// read as the offset it has to be. See the task report.</para>
    /// </summary>
    public const float Lift = -.65f;
    /// <summary>Stripe cycles per lattice cell across the slope, as radians of phase: one groove per cell.</summary>
    public const float Phase = 6.2831855f;
    /// <summary>A gully's depth at the coarsest octave, as a fraction of the ground's own drop over one wavelength of
    /// it. Dimensionless, so the filter's slope contribution is a fixed multiple of the slope it is handed and the
    /// march's <see cref="HalogenTerrain.SlopeBound"/> is bounded multiplicatively — the device Ruling AZ uses for the
    /// strata. Set by measuring the planet's steepest slope (HalogenErosionTests).</summary>
    public const float Depth = .15f;
    /// <summary>The slope at which the gully amplitude reaches its full value; under it the amplitude is proportional
    /// to the slope, so flat ground keeps no gullies — and skips the filter altogether, which on this planet is most
    /// of it (the median slope over 50 m is 0.017).</summary>
    public const float SlopeFull = .35f;
    /// <summary>The basin-depth fade's scale (km): a sample this far below its local base level keeps no gullies.</summary>
    public const float BasinKm = 1.5f;
    /// <summary>The base-level guard's scale (km): within this of the field's own floor the gullies taper out. 4 km is
    /// the smallest value for which <c>u − 2·|Lift|·Σa·smoothstep(u/FloorKm)</c> is non-negative for every u, that sum
    /// being the deepest carve the ladder can cut (2.12 km at a saturated slope) — so the height field's bound of
    /// −(RiftKm + 1) holds by construction and not by measurement. See <see cref="Fade"/>.</summary>
    public const float FloorKm = 4f;
    /// <summary>
    /// The amplitude floor (km): a gully octave is skipped where its amplitude is under this, and laid whole from
    /// <see cref="AmpHiKm"/> up, smoothstep between. It is view-independent — absolute metres, not footprints — and it is
    /// what keeps the filter off level ground, where the slope and with it the amplitude are too small for a groove to be
    /// seen: at the floor's top the finest octave's grooves tilt the ground by <c>Lift·a·Phase/λ</c> = 0.21°, the
    /// coarsest's by 0.012° — under a sun 30° up, 0.2° moves n·l by 0.7%, about two grey levels of a mid-tone, so the
    /// floor cuts nothing a frame could show.
    /// <para>It replaces Task 5b's first-round distance taper <c>clamp(2 − 3·fp·R/a, 0, 1)</c> (Ruling BJ), which compared
    /// an octave's relief with the footprint. But a gully is seen by its shading: its slope a/λ does not depend on the
    /// distance and its width λ stays resolved long after that taper had cut it, so the taper erased resolvable detail
    /// along a line that travelled with the camera — the smooth band across the middle of the drainage still.</para>
    /// </summary>
    public const float AmpLoKm = .000075f;
    /// <summary>The amplitude floor's top (km): see <see cref="AmpLoKm"/>.</summary>
    public const float AmpHiKm = .0003f;
    /// <summary>The basin-depth plane is the lake map's <see cref="HalogenLakes.Map.Depth"/> coarsened by this in each
    /// axis (3600×1800 → 900×450, <see cref="Plane"/>): depth below local base level is a basin-scale quantity, and this
    /// keeps the plane at 1.6 MB a world beside the lake map's 26 MB.</summary>
    public const int DepthStep = 4;
    /// <summary>The gully cells' layer index on the lattice (the terrain's other layers are 0 … 13).</summary>
    public const int LGully = 14;

    /// <summary>
    /// The coarsest footprint the gradient is ever taken at (planet radii, 4.66 km): <c>0.8 / 2.03⁹</c>, the footprint at
    /// which base octave 9 has faded to nothing while octave 8 (11.8 km cells) is whole — so the gradient is the slope of
    /// all the ground coarser than the gully ladder's own coarsest cell (<see cref="From"/> = 9), the highland roughness
    /// included, and none of the relief the gullies themselves are. That is the floor (Ruling CC): one octave finer and the
    /// gullies would read a slope made in part of their own band.
    /// <para><b>Why it was coarser, and what lets it be this fine.</b> A gully's amplitude is proportional to the slope, so
    /// an amplitude read from the slope inherits that slope's discontinuities — and the gradient of a ridged multifractal is
    /// discontinuous at every crestline, where abs() flips the sign of the octave's contribution, and wherever a max() or
    /// min() changes arm. At a place where the slope jumped from 0.149 to 0.389 across 50 m of ground the carve jumped by
    /// 914 m: the march's bound of 3 was broken at 18.6, and at 32.7 with the detail octaves in. Until Ruling CC the field
    /// was band-limited to 0.0115 (octave 5 and coarser, 38.9 km) to keep those corners far apart, and that left the
    /// gullies in the highlands' interiors reading slopes of 0.002 — a carve of 2 m. Ruling CC rounds every corner in
    /// the field instead: the ridged abs() (<see cref="RidgeSoft"/>), the ridged octaves' weight <c>min(2r, 1)</c> and the
    /// alcoves' <c>max(erode, 0)</c> (HalogenTerrain.SoftPos), and the canyons' union (Ruling BY). With no corner left the
    /// field's gradient is continuous at any footprint; the continuity guard
    /// (HalogenErosionTests.ErodedField_IsContinuous_WithinTheMarchBound) finds no step at 0.0115, 0.00567, 0.00279 or
    /// this, and SteepestPlaces holds.</para>
    /// <para>The value is a hair past the band edge rather than on it (<c>.8/2.03⁹</c> = 0.0013686): at exactly the edge
    /// octave 9's weight <c>clamp(2 − 2.03ᵏ·fp·2.5, 0, 1)</c> is zero to within rounding, and the shader in float and the
    /// twin in double would disagree about whether the loop breaks there. Half a per cent coarser and both sides break at
    /// the same octave whatever the rounding.</para>
    /// </summary>
    public const float GradFp = .001375f;

    /// <summary>How far the ridged crests are rounded, in units of the ridge noise, for the gradient alone: the sign in
    /// the chain rule becomes <c>x/√(x² + δ²)</c>, which makes the gradient the exact gradient of the field with
    /// <c>√(x² + δ²) − δ</c> in place of abs(). The height field keeps its sharp crestlines. 0.1 of the noise is about
    /// 1.2 km of ground at octave 8, the gradient field's finest since Ruling CC, over which the gully amplitude turns
    /// instead of jumping. HalogenTerrain.SoftPos rounds max() and min() over the same width.</summary>
    public const float RidgeSoft = .1f;

    /// <summary>The ladder's coarsest wavelength, in km: one lattice cell of octave <see cref="From"/>.</summary>
    public static double WavelengthKm(HalogenWorld w) => (float)w.RadiusKm / PowFrom;

    /// <summary>The turn table's own scale to the power <see cref="From"/>, as a float on both sides rather than each raising it for itself:
    /// the ladder's amplitudes and band limits are derived from it, and a float and a double power disagree in the last
    /// bits.</summary>
    public const float PowFrom = 585.41565f;

    /// <summary>
    /// The footprint (planet radii, 1.69 m) under which an anchored height takes the erosion's gradient in df64; from it up
    /// (to <see cref="HalogenTerrain.PreciseFootprint"/>, where the height itself goes to float) the gradient is taken in
    /// float. Ruling BN: precision follows the footprint, by the law the heights' own gate keeps. The float gradient's
    /// error does not depend on the footprint — it comes from the float direction the gradient is evaluated at and the
    /// ill-conditioned chain rule of the land composition — and the gully amplitude is proportional to the gradient, so
    /// it lands on the carve as a fixed error: under 0.01 mm at the median and 6 mm at the 99th percentile, but with a tail
    /// on the steep rift walls, where the carve is largest and the chain rule worst, to 67 mm (a 114 m carve on a slope
    /// of 1.23; 4 of 1800 places over 20 mm). The df64 gradient is needed only where that is a significant part of a
    /// pixel: from this footprint up it is under a twentieth of the footprint, a tenth with a factor of two to spare
    /// (HalogenTerrainTests.ErosionGradient_RunsInDf64_OnlyWhereFloatWouldShow). It is PreciseFootprint/4, so a
    /// 1920-pixel frame over 60° takes the df64 gradient out to 3.1 km and an 8K one out to 12.4 km, where the height's
    /// own df64 reaches 12.4 km and 50 km. Halogen.metal's halPreciseGradFp.
    /// </summary>
    public const float PreciseGradFp = 5e-7f;

    /// <summary>
    /// How much of the gullies survives at a sample: 1 on free-draining ground well above the field's floor, 0 in the
    /// floor of a basin <see cref="BasinKm"/> deep or deeper, and 0 again within reach of the floor itself.
    ///
    /// <para><paramref name="depthKm"/> is the basin depth, and it is what <b>replaces the published filter's
    /// altitude-based fade target</b> (−1 in valleys to +1 on peaks). That fade is a proxy for height above local base
    /// level and its documented failure is that it breaks where a valley sits higher than a peak — which on a planet
    /// with 25 km massifs and 9 km rifts is the common case and not an edge case.
    /// <see cref="HalogenLakes.Map.Depth"/> is the quantity itself, and Task 5 computed it in the same priority flood as
    /// the lake levels (Rulings AW, AO) so that it would be here to use.</para>
    ///
    /// <para><paramref name="aboveFloorKm"/> is how far the land lies above the lowest height the field is allowed to
    /// reach, <c>−(RiftKm + 1)</c>. It is <b>not</b> an altitude fade smuggled back in: it does not ask how high the
    /// ground is, it asks how much rock is left under it, and it is what keeps the height field's documented bound a
    /// bound by construction rather than by luck. Without it the carve took the lowest of 100,000 sampled heights from
    /// −9.129 km to <b>−10.223 km</b>, past the shell the march brackets the terrain with
    /// (HalogenTerrainTests.Heights_StayInTheirBounds). <see cref="FloorKm"/> is set so the bound holds for any carve
    /// the ladder can produce, and it is also what a canyon floor should look like: the drainage line is the base level,
    /// and nothing cuts below it.</para>
    /// </summary>
    public static double Fade(double depthKm, double aboveFloorKm)
    {
        var t = Math.Clamp(depthKm / BasinKm, 0, 1);
        var u = Math.Clamp(aboveFloorKm / FloorKm, 0, 1);
        return (1 - t * t * (3 - 2 * t)) * (u * u * (3 - 2 * u));
    }

    /// <summary>
    /// The basin-depth plane the gullies fade by, with the grid it is on: <see cref="HalogenLakes.Map.Depth"/> coarsened
    /// by <see cref="DepthStep"/> (<see cref="Plane"/>).
    /// <para><b>What it cannot see (Ruling AY), and who supplies it (Ruling BP).</b> The plane's cells are 23.7 km and
    /// the lake map's 5.9 km, so a hollow smaller than that is not in it. The fade's basin term only acts in basins at
    /// least <see cref="BasinKm"/> deep, which the lake grid resolves, and the amplitude law covers the rest: the gullies
    /// are proportional to the slope and the floor of a hollow is flat, and because the filter only lowers ground it
    /// cannot raise a rim and close a new basin. A sub-cell depth is Task 6's to build for its gas pools, which do need
    /// it. (The cheap proxy Task 5b tried — how far the sample lies under the land surface, the detail octaves left off —
    /// is not a depth at all: it is the detail term negated, a zero-mean noise with structure down to 1.2 m, and as a
    /// mask it put a 1.8 km cliff inside 50 m of ground, HalogenStrataTests.Slopes_StayUnderTheMarchsBound. Whatever
    /// multiplies this filter's delta has to be smooth at the gully's own scale.)</para>
    /// </summary>
    public readonly record struct DepthPlane(float[] Km, int Width, int Height)
    {
        /// <summary>The plane's depth (km) at a unit direction.</summary>
        public double At(D3 q) => PlaneKm(Km, Width, Height, q);
    }

    /// <summary>
    /// The basin-depth plane of a lake map: its <see cref="HalogenLakes.Map.Depth"/>, each <see cref="DepthStep"/> ×
    /// <see cref="DepthStep"/> block of cells averaged into one. Rulings AW and AO: the lake map's one priority flood
    /// yields the levels and the depth together, for the gas pools and this fade alike, and nothing floods the planet a
    /// second time. The block mean keeps the plane smooth at its 23.7 km; the grid is the lake map's divided by
    /// <see cref="DepthStep"/>, which is how the shader finds it (from lake.y and lake.z), so the two cannot disagree
    /// about its size.
    /// <para>It is the un-eroded field's depth although the lake map floods the field the shader marches, gullies and
    /// all: at the lake grid's footprint the band limit has closed every gully octave (they close from 4.6 km, the grid is
    /// 5.9 km), so the two fields are one — <c>HalogenErosionTests.LakeMap_SeesNoGullies</c>.</para>
    /// </summary>
    public static DepthPlane Plane(HalogenLakes.Map map)
    {
        const int k = DepthStep;
        if (map.Width % k != 0 || map.Height % k != 0)
            throw new ArgumentException($"a {map.Width}×{map.Height} lake map is not a whole number of {k}×{k} blocks", nameof(map));
        int w = map.Width / k, h = map.Height / k;
        var km = new float[w * h];
        for (var j = 0; j < h; j++)
            for (var i = 0; i < w; i++)
            {
                double sum = 0;
                for (var b = 0; b < k; b++)
                    for (var a = 0; a < k; a++) sum += map.Depth[(j * k + b) * map.Width + i * k + a];
                km[j * w + i] = (float)(sum / (k * k));
            }
        return new DepthPlane(km, w, h);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<HalogenLakes.Map, object> Planes = new();

    /// <summary>The plane for a world: <see cref="Plane"/> of <see cref="HalogenLakes.Of"/>'s map, built once for each
    /// map and kept as long as the map is.</summary>
    public static DepthPlane Of(HalogenWorld w) =>
        (DepthPlane)Planes.GetValue(HalogenLakes.Of(w), m => Plane(m));

    /// <summary>The depth plane sampled at a unit direction, bilinearly, longitude wrapping and latitude clamped — the
    /// same addressing as <c>halLevelAt</c>'s, without its sentinel (every cell of the plane holds a depth, zero where
    /// the ground drains freely).</summary>
    public static double PlaneKm(float[] plane, int width, int height, D3 q)
    {
        if (width <= 0 || height <= 0 || plane.Length < width * height) return 0;
        var lat = Math.Asin(Math.Clamp(q.Z, -1, 1));
        var lon = Math.Atan2(q.Y, q.X);
        if (lon < 0) lon += 2 * Math.PI;
        double x = lon * (width / (2 * Math.PI)) - .5, y = (lat + Math.PI * .5) * (height / Math.PI) - .5;
        double xf = Math.Floor(x), yf = Math.Floor(y), fx = x - xf, fy = y - yf;
        int i0 = (((int)xf % width) + width) % width, i1 = (i0 + 1) % width;
        int j0 = Math.Clamp((int)yf, 0, height - 1), j1 = Math.Clamp((int)yf + 1, 0, height - 1);
        double a = plane[j0 * width + i0], b = plane[j0 * width + i1], c = plane[j1 * width + i0], d = plane[j1 * width + i1];
        return (a + (b - a) * fx) * (1 - fy) + (c + (d - c) * fx) * fy;
    }

    /// <summary>
    /// One octave's stripe kernel at an octave coordinate: the integer cell <paramref name="cell"/> and the offset
    /// <paramref name="o"/> from it (any size), with the stripes running along <paramref name="across"/> — a unit
    /// vector in this octave's own lattice, across the slope, so that the grooves run down it.
    /// <para>The 2×2×2 cells around the sample, each with its own pivot from the lattice hash and its own phase
    /// measured from that pivot, blended by the lattice's quintic fade. Because each cell's phase is its own, the
    /// stripes break and rejoin from cell to cell instead of running on for ever; with the octaves realigning to one
    /// another's slopes, that is what makes the gullies branch.</para>
    /// <para>Returns the cosine sum (the height offset) and the sine sum (the slope change), the published extruded
    /// sine's two halves.</para>
    /// </summary>
    public static (double Cos, double Sin) Cells(D3 cell, D3 o, D3 across, uint s)
    {
        double flx = Math.Floor(o.X), fly = Math.Floor(o.Y), flz = Math.Floor(o.Z);
        double fx = o.X - flx, fy = o.Y - fly, fz = o.Z - flz;
        uint bx, by, bz;
        unchecked
        {
            bx = (uint)((int)cell.X + (int)flx) + s * 7919u;
            by = (uint)((int)cell.Y + (int)fly) + s * 104729u;
            bz = (uint)((int)cell.Z + (int)flz) + s * 1299709u;
        }
        double ux = fx * fx * fx * (fx * (fx * 6 - 15) + 10), uy = fy * fy * fy * (fy * (fy * 6 - 15) + 10),
            uz = fz * fz * fz * (fz * (fz * 6 - 15) + 10);
        double c = 0, sn = 0;
        for (var i = 0; i < 8; i++)
        {
            int dx = i & 1, dy = (i >> 1) & 1, dz = (i >> 2) & 1;
            HalogenTerrain.Pivot(bx + (uint)dx, by + (uint)dy, bz + (uint)dz, out var px, out var py, out var pz);
            double rx = fx - dx - px, ry = fy - dy - py, rz = fz - dz - pz;
            var phi = Phase * (rx * across.X + ry * across.Y + rz * across.Z);
            var wgt = (dx == 0 ? 1 - ux : ux) * (dy == 0 ? 1 - uy : uy) * (dz == 0 ? 1 - uz : uz);
            c += wgt * Math.Cos(phi); sn += wgt * Math.Sin(phi);
        }
        return (c, sn);
    }

    /// <summary>
    /// The filter's height change (km) at the unit direction <paramref name="q"/>, given the land height's own
    /// tangential gradient <paramref name="gradKm"/> (km per planet radius of arc), the sample's footprint
    /// <paramref name="fp"/> (planet radii), and how much of the gullies the basin-depth fade leaves
    /// (<paramref name="fade"/>).
    /// <para>Each octave's amplitude is <see cref="Depth"/> of the ground's own drop over that octave's wavelength,
    /// weighted by its band limit and the amplitude floor (<see cref="Weight"/>); its grooves run along the slope the
    /// octaves before it left; and its sine term turns that slope sideways for the next one, which is what branches
    /// them.</para>
    /// </summary>
    public static double DeltaKm(HalogenWorld w, D3 q, double fp, double landKm, out D3 gradKm)
    {
        gradKm = default;
        // the world's switch (Ruling BO): off, the terrain is the base field, here as in the shader
        if (w.Erosion < .5) return 0;
        // two early-outs before the gradient pass, which is the filter's cost (Ruling BJ): where the band limit has closed
        // every octave, and where the ground lies BasinKm or more under its local base level — which zeroes the fade
        // whatever the land height, so it is decided before the land height is read
        if (Band(0, fp) <= 0) return 0;
        var depth = Of(w).At(q);
        if (depth >= BasinKm) return 0;
        var fade = Fade(depth, landKm + (float)w.RiftKm + 1);
        if (fade <= 0) return 0;
        var g0 = HalogenTerrain.LandGradient(w, q, fp, out _);
        gradKm = g0 - q * D3.Dot(q, g0);
        return Gullies(w, q, fp, gradKm, out _) * fade;
    }

    /// <summary>
    /// The gully ladder laid across a tangential land gradient <paramref name="gradKm"/> (km per radian of arc) at the
    /// unit direction <paramref name="q"/>, before the fade: the carve (km), and in <paramref name="slopeKm"/> the slope the
    /// ladder leaves — the gradient it was handed plus each laid octave's own slope, which is what the octave after the
    /// last would align to. <see cref="DeltaKm"/>'s loop, callable with the gradient held, so that a test can take a
    /// central difference of an octave's carve along the across-slope direction and set it beside the slope forwarded.
    /// halEroGullies in the shader.
    /// </summary>
    public static double Gullies(HalogenWorld w, D3 q, double fp, D3 gradKm, out D3 slopeKm)
    {
        slopeKm = gradKm;
        var slope = gradKm.Length / (float)w.RadiusKm;
        if (!(slope > 0)) return 0;
        var s = unchecked((uint)(SeedOf(w) * 16 + LGully));
        var g = gradKm;
        double delta = 0;
        // the cells' coordinate is the base ladder's own, Tᵏ·q iterated in double as HalogenTerrain.GroundAt and the
        // anchor iterate it — not the float table TurnedPow, which is off by |Tᵏ|·2⁻²⁴ (3.5e-5 of a cell at octave 9,
        // 6e-4 at 13: tens of millimetres of carve), and which the anchored shader does not use either: its coordinate is
        // the anchor's exact cell and fraction plus Tᵏ·dq
        var y = q;
        for (var i = 0; i < From; i++) y = HalogenTerrain.Turned(y);
        for (var j = 0; j < Octaves; j++, y = HalogenTerrain.Turned(y))
        {
            var wk = Weight(w, j, fp, slope);
            if (wk <= 0) break;                                                     // the weight only falls with j
            var k = From + j;
            var a = Amplitude(w, j, slope);
            // the stripes run across the slope, so the grooves run down it
            var ghat = (g - q * D3.Dot(q, g)).Normalized;
            var acrossQ = D3.Cross(q, ghat).Normalized;
            // Tᵏ is 2.03ᵏ times a rotation (see halTurn's note), so the turned across-slope direction carries both the
            // direction the stripes run in and, as its length, this octave's frequency — both sides read the one table
            // rather than each raising 2.03 to a power of its own.
            var ta = HalogenTerrain.TurnedPow(k, acrossQ);
            var fk = ta.Length;
            var (c, sn) = Cells(default, y, ta * (1 / fk), s);
            // the carve. (1 − cos) is one-sided: the ground between the grooves stays where it was and the grooves go
            // down from it, which is what makes a V-valley instead of a corrugation. See Lift for why the sign of a
            // scale on a zero-mean cos cannot be the published "carve" and this can.
            delta += Lift * a * wk * (1 - c);
            // the slope this octave leaves, in q-space: the derivative of the carve it just laid, Lift·a·wk·(1 − cos φ),
            // along the across-slope direction with the cells' blend held — +Lift·a·wk·Phase·fk·sin φ, the lattice being
            // fk = 2.03ᵏ cells to the radius. This is what the next octave aligns to: on a groove's wall the downhill
            // direction turns toward the groove's axis, so the next octave's grooves run into it as tributaries, and
            // turning the slope octave by octave is what makes the gullies branch rather than run on as parallel
            // corrugations. (Task 5b's first rounds forwarded the derivative of +cos φ, the other sign, which turned the
            // finer grooves toward the ridges; Gullies_ForwardTheSlopeTheyCarve checks it against the carve itself.)
            g += acrossQ * (Lift * a * wk * Phase * sn * fk);
        }
        slopeKm = g;
        return delta;
    }

    /// <summary>Gully octave j's amplitude (km): <see cref="Depth"/> of the ground's own drop over that octave's
    /// wavelength, the slope saturating at <see cref="SlopeFull"/>.</summary>
    public static double Amplitude(HalogenWorld w, int j, double slope)
    {
        double g = 1;
        for (var i = 0; i < j; i++) g *= Gain;
        return Depth * Math.Min(slope, SlopeFull) * WavelengthKm(w) * g;
    }

    /// <summary>Gully octave j's band limit <c>clamp(2 − 2.03ᵏ·fp·2.5, 0, 1)</c>: the law every octave of the height field
    /// fades by, the octave's cells against the footprint. It is what keeps the field one function of the footprint, and
    /// it is the filter's only view-dependent law. Every band is closed from <c>fp = 2/(2.5·PowFrom)</c> (4.6 km) on, and
    /// every band whole up to <c>1/(2.5·PowFrom·2.03⁴)</c> (136 m).</summary>
    public static double Band(int j, double fp)
    {
        double fk = PowFrom;
        for (var i = 0; i < j; i++) fk *= HalogenTerrain.Lacunarity;
        return Math.Clamp(2 - fk * fp * 2.5, 0, 1);
    }

    /// <summary>Gully octave j's weight at a footprint and a slope: the band limit (<see cref="Band"/>) times the
    /// amplitude floor (<see cref="AmpLoKm"/>), which does not see the footprint at all. Both fall with j, and so does
    /// their product, which lets the ladder stop at its first empty octave.</summary>
    public static double Weight(HalogenWorld w, int j, double fp, double slope)
    {
        var t = Math.Clamp((Amplitude(w, j, slope) - AmpLoKm) / ((double)AmpHiKm - AmpLoKm), 0, 1);
        return Band(j, fp) * (t * t * (3 - 2 * t));
    }

    /// <summary>How many gully octaves a sample at this footprint and slope actually evaluates — the ladder's own cost at
    /// that sample (eight cells, one cosine and one sine each, an octave), on top of the gradient pass.</summary>
    public static int OctavesAt(HalogenWorld w, double fp, double slope)
    {
        var n = 0;
        while (n < Octaves && Weight(w, n, fp, slope) > 0) n++;
        return n;
    }

    static int SeedOf(HalogenWorld w) => (int)Math.Floor((double)(float)w.Seed + .5);
}
