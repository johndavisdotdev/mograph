# The halogen planet in our own shader, at every altitude (RHI-2043)

## Intent

The film opens with a low pass over a planet, then crosses its horizon to the red dwarf. John's description
(2026-12-18): the camera flies at airliner height over Grand Canyon–scale features on a Mars-like, rocky world
with no plants. Mountains taller than Everest reach the stratosphere; the camera weaves smoothly between them and
catches sight of liquid and frozen halogen. Storms of dust carried in the halogen and O₂ air reach about half the
peak height. John then ruled (2026-12-19) that the planet is drawn by our own shader (`Bodies.metal`), not
Terragen, so the whole opening is one renderer, with the same light and relativity as the rest of the film.

Today's planet look is shading only: relief perturbs the normal of a perfect sphere. There are no silhouettes, no
occlusion, no shadows from terrain, and the noise loses precision below about 50 m. That is fine from orbit and
useless at 10 km altitude among 25 km peaks.

## Goals

- Real terrain geometry: rays meet the ground where the height field is, so peaks occlude, have silhouettes against
  the sky, and cast shadows in the red dwarf's low light.
- Detail down to the pixel at every distance, from orbit to 1 km from a cliff face, at 8K, with no shimmer, no
  stair-steps and no repeating patterns.
- A physically consistent chlorine world (below), with its colour coming from the physics: chlorine gas absorbs
  blue and green, so the light is amber, and the colour changes with altitude.
- Volumetric dust storms whose tops reach about 12 km.
- A camera path at airliner height that keeps a set clearance from the terrain, planned from the same terrain the
  shader draws.

## Non-goals

- Erosion simulation, rivers, plants, oceans of water.
- Changing how existing planets look: the Earth-like planets of `intro-look` keep their terrain and shading.
- The flare (RHI-2044) and the scales of the whole film (RHI-2042), except where this design needs a number from them.

## Anti-goals (a failure even if it works)

- Jitter or popping of terrain detail as the camera moves (precision or level-of-detail artefacts).
- A "noise" look: blobby fBm hills with no structure at the Grand Canyon scale.
- Colour chosen by eye where the physics fixes it.

## The world (rulings, from the physics)

| Quantity | Value | Why |
|---|---|---|
| Radius | 3,390 km (Mars) | John: Mars-like. Low gravity allows 25 km peaks. |
| Surface gravity | 3.71 m/s² | Mars. |
| Peaks | up to 25 km above datum | "taller than Everest, into the stratosphere" |
| Rifts | 8–10 km below datum | Valles Marineris scale; "Grand Canyon–scale features" |
| Air | 0.8 bar O₂ at datum, plus Cl₂ vapour | John: halogen and O₂. |
| Halogen | chlorine | Fluorine is liquid only at 53–85 K, where O₂ would also be liquid, and it attacks rock. Chlorine's liquid range (172–239 K at 1 bar) sits above O₂'s boiling point. |
| Datum temperature | 200 K | Liquid Cl₂ in basins below the ~172 K line; frozen Cl₂ above it. |
| Lapse rate | 3 K/km to a tropopause at 20 km (140 K) | Below the dry adiabat g/c_p ≈ 4 K/km, as a condensing species makes it. |
| Cl₂ vapour | humidity (0–1, default 0.5) times saturation: p_sat(T) from the NIST/Chemeo fit ln P[kPa] = 14.2483 − 2087.76/(T − 22.32) above the triple point (1.387 kPa at 172.17 K) | Lakes evaporate until the air over them is saturated; away from them it is drier. |
| Cl₂ profile | n(z) = humidity · p_sat(T(z)) / (k T(z)) below the tropopause; above it the mixing ratio is frozen at the tropopause value and n falls with the air (scale height kT/(m g)). Density scale height ≈ 5.5 km near datum, ≈ 2.9 km in the frost zone (solid branch: ΔH_sub = ΔH_vap(T_tp) from the fit + ΔH_fus 6.406 kJ/mol) | Cold-trapped like water vapour on Earth. Computed, not assumed. (Corrected 2026-12-19: the first draft's 3.2 km double-counted the air's own fall.) |
| Cl₂ absorption | Maric et al. (1993), as JPL and IUPAC recommend: σ(λ,T) = 10⁻²⁰ cm² · α^½ [27.3 exp(−99.0 α ln²(329.5/λ)) + 0.932 exp(−91.5 α ln²(406.5/λ))], α = tanh(402.7/T) | Valid 250–550 nm, 195–300 K. Beyond 550 nm the cross-section is taken as the formula's tail. |
| Frost line | Cl₂ frost on ground above the 172 K altitude (about +9 km) | "frozen halogen" on the peaks. |
| Lakes | liquid Cl₂ in closed basins below the frost line | "liquid halogen"; pale yellow-amber, Fresnel-reflective. |
| Dust storms | mineral dust plus Cl₂ ice crystals, tops near 12 km | "about half the peak height" |
| Star | the existing 3100 K red dwarf | Already in the film. |

What this predicts, before any rendering (saturated air; humidity 0.5 halves the columns): at datum the Cl₂
pressure is 12.2 kPa, about 13% of the air. Its vertical column is about 2.4×10²⁴ cm⁻², which gives an optical depth
of about 14 at 550 nm, about 0.03 at 600 nm and thousands at 450 nm. The lowlands are lit only by orange and red
light. At 10 km (170 K, in the frost zone) the column above is about 20 times smaller: τ(550) ≈ 0.8, τ(500) ≈ 30.
Above the 25 km peaks it is about 600 times smaller: τ(500) ≈ 1, τ(550) ≈ 0.02, so the light at the summits is
yellow-green. A view down into a rift looks through deeper and deeper amber. This is the physics, not a grade.
(Corrected 2026-12-19, before the plan: the first draft said 5% Cl₂ and τ(550) ≈ 3.)

## Approaches considered

**Terrain geometry**

- **A. Ray-marched height field in the look shader (chosen).** The planet stays an analytic look on a sphere. Inside
  the shell between the lowest rift and the highest peak, the ray is marched against the height field. Bounded
  steps use a Lipschitz bound, and the detail level is set by the pixel footprint. This needs no meshes, has no level-of-detail cracks or
  memory limit, and works at any altitude.
- B. Tessellated terrain meshes in the BVH. Rejected: the BVH would need rebuilding per frame as the camera moves,
  level-of-detail seams show, and 8K detail at 1 km means hundreds of millions of triangles.
- C. Terragen frames composited in. Ruled out by John.

**Chlorine colour**

- **A. Track the Cl₂ column along each path, with band transmittance tables from Julia (chosen).** Cl₂'s
  absorption changes by a factor of 1,000 across the green channel alone, so no single coefficient per channel is
  right: averaging e^(−σN) over a band is not e^(−σ̄N). Julia computes, for each RGB channel and the star's
  spectrum, the band transmittance T_c(N) of a Cl₂ column N, in two weightings (flat, and Rayleigh λ⁻⁴). The
  shader adds Cl₂ columns along each path (camera side plus sun side) and reads the table once per light path. This
  is exact for the Cl₂ part, whatever its steepness. Julia tests the result against a full spectral integration,
  as `MographLook` already does for the band sky.
- B. Render the air spectrally in 12–30 bins. Rejected: the bins would have to be under 10 nm wide near the
  absorption edge to stay accurate, at 10 times the cost, and transmittance would need that many floats in the ray state.

**Precision**

- **A. Camera-relative planet frame and anchored noise (chosen).** The CPU, in double precision, gives each planet
  look the camera's position relative to the planet's centre and the camera's altitude, split into high and low floats.
  - On the segment that starts at the camera, the shader measures everything from the camera: altitude along the ray is
    alt_cam + (|o + t d| − |o|), computed without cancellation.
  - Noise octaves finer than about 2 km are evaluated relative to an anchor near the camera. The CPU computes each
    octave's anchor lattice coordinate in double and passes its integer part, its fraction and the octave's turn.
    An integer hash (PCG3D) replaces the float hash, which repeats beyond about 10⁴.
  - Result: the error is millimetres at 1 km, against about 0.25 m pixels at 8K.
- B. Make the whole renderer camera-relative (a floating origin for every position). Rejected for now: it touches
  every integrator, the solved spacetime's grids, and spacetime layers that assume the hole at the origin. A was
  enough here because, over the kilometres of air between camera and terrain, light bending is under 10⁻⁶ rad.
  So the first segment is a straight line to within centimetres.

## Design

1. **World model (Julia, `MographLook`):**
   - the Cl₂ cross-section;
   - the saturation curve, the temperature profile and the resulting Cl₂ density profile;
   - band transmittance tables T_c(N) in two weightings, written to the look tables.

   Tests:
   - the cross-section peak is 2.55×10⁻¹⁹ cm² at 329.5 nm (298 K);
   - the triple point is right;
   - the 3.2 km scale height follows from Clausius–Clapeyron;
   - a band sky with Cl₂ agrees with the spectral sky, as the existing test does for the band sky without Cl₂.
2. **Planet layer:** a new world type, "halogen", beside today's ("earth-like"), so existing projects are unchanged.

   New parameters, in physical units:
   - datum temperature and lapse rate;
   - O₂ pressure;
   - Cl₂ on or off;
   - peak height and rift depth;
   - storm coverage and top;
   - geometry on or off.

   `BodyLook.Pack` carries them in a second look block.
3. **Terrain function (Metal, with a C# twin):**
   - Large scale: provinces, rifts (canyons cut by ridged noise along domain-warped lines, with terraced walls from
     a stepped height curve, the Grand Canyon's strata) and massifs whose peaks reach 25 km.
   - Fine scale: anchored octaves down to the pixel.
   - The C# twin uses the same integer hash and the same arithmetic in double. A GPU test kernel checks that both give
     the same height to within 0.5 m at 1,000 points.
4. **Ray–terrain intersection:**
   - Where the ray is inside the shell, march with steps bounded by (altitude − height)/L, where L is the field's
     slope bound.
   - Refine the hit by bisection.
   - Normals from footprint-scaled differences.
   - Soft shadows by a second march toward the star, using the disk's angular size.
   - Planets with geometry off keep today's sphere.
5. **Ground and lakes:**
   - rock albedo from provinces and strata;
   - Cl₂ frost above the frost line;
   - liquid Cl₂ lakes in closed basins below it: flat at the basin's spill height, with a Fresnel specular and absorption
     through the liquid.
6. **Air:** today's Rayleigh and Mie integral, plus the Cl₂ column, tracked per path and applied through the tables.
   The planet's air colour transmittance becomes (grey part, Cl₂ column) instead of an RGB product.
7. **Storms:**
   - a density field for dust and ice (warped 3D noise in storm cells, tops near 12 km);
   - marched inside the air integral with single scattering, Henyey–Greenstein phase and the dust's albedo;
   - shadowed by terrain at a coarse step.
8. **Camera path:** a planner in C# that keeps a set clearance over the twin terrain, smooths the path, and writes
   keyframes into the opening project. A test checks the clearance along the sampled path.
9. **Film:** the opening project moves to the new planet: Mars-sized at the origin of its own project, with the red
   dwarf low over the horizon. The low pass is then planned.

## Testing

- Julia tests for the physics (item 1).
- C# tests for packing, the terrain twin and the path planner.
- GPU tests, headless:
  - the terrain twin matches the shader;
  - a ray aimed at a known terrain point hits within 1 cm at 1 km and 10 km;
  - a still camera's frame is unchanged when the planet is moved far away and the camera with it (the precision
    anchor works).
- The golden frames of existing scenes stay identical (geometry off by default).
- Stills at 1080p for each milestone, attached to RHI-2043.

## Left to the builder

The noise recipes and their constants, step counts, and storm cell shapes, within the anti-goals above.
