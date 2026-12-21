# Red dwarf flare: the star's own flare and the camera's lens flare (RHI-2044) — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Two things the renderer, not Terragen, must draw. (1) **The stellar flare**: a keyable M-dwarf flare event
that makes the red dwarf brighter and bluer for minutes, everywhere the star's light goes (its disc, the planet it
lights, the lens flare). (2) **The lens flare (spec G4)**: made from where the star's images really land on the sensor
after the light has been bent, each image weighted by how much of it reaches the lens, so a ridge hides it, a
half-hidden star gives half a flare, and a Doppler-boosted star gives a bluer, stronger one.

**Architecture:**
- **The lens flare is the star's own image convolved with the lens's response.** Before the frame, the same Metal
  kernel is dispatched in a *probe mode* over small windows of the sensor. Each probe ray is traced exactly as a pixel
  is (gravity, wormholes, terrain, air, aberration, Doppler), and returns the star radiance it ended on (0 when it
  ended on anything else). The CPU groups lit probe pixels into images and writes one *flare source* per image
  (sensor position, irradiance rgb, apparent radius). The frame's `lensFlare` then draws its glare, starburst and
  ghosts from those sources instead of from the straight-line direction to the star.
- Windows: one coarse window over the frame plus a guard band (finds every image in view, including secondary images
  near a hole and the star seen through a throat), one window on the star's predicted primary image (finds a star out
  of frame or smaller than a coarse pixel), then a fine window on each image found.
- **The stellar flare** is a hot (≈ 9,000 K) blackbody kernel on the photosphere, covering a filling factor X(t) of
  the disc, with Davenport et al. (2014)'s empirical white-light light curve. It is evaluated in the shader at the time
  the light left the star (light-travel delay included), so the disc, the planet's lighting and (through the probe)
  the lens flare all follow it.

**Tech stack:** C#/.NET 11 (`Mograph.Controls`, xunit v2 `Mograph.Tests`), Metal through the headless
`FrameRenderer`, the existing CLI (`mograph render`, `mograph takes`).

**Spec:** `/Users/john/mograph-film-v2/docs/superpowers/specs/2026-12-20-gargantua-film-v2-design.md`, G3 (star reveal
with a stark lens flare) and G4 (a flare that the terrain hides), Testing → Flare. Issue RHI-2044.

## Global Constraints

- Work only in `/Users/john/mograph-wt/flare`, branch `film-v2-flare`. Nothing goes to `main`; nothing is pushed.
- Every GPU job (Metal tests, renders, benchmarks) runs through `/Users/john/mograph-wt/gpu-lock.sh <command…>`, wrapped
  in `caffeinate -i`, and renders in chunks of a few minutes.
- `Kerr.metal` changes stay at the `lensFlare` call site and the one line after the pixel's sensor coordinates
  (`sx, sy`). The `Uniforms` struct, the kernel's signature and its buffer bindings do not change (the swarm worktree
  edits them). `Bodies.metal`: new functions, and at most a few lines inside existing ones.
- Never open, print or modify `Directory.Build.props` (a link to the main tree's, as Ruling CA of the takes plan).
- Filter build/test output with `grep -v "_KEY\|TOKEN\|setenv\|SECRET\|PASSWORD"`.
- The flare event is **off by default** (peak 0). No flare event is placed in the film's timeline.
- TDD: watch each test fail first. The three G4 acceptance tests are GPU tests through `FrameRenderer`.
- Contract: `.superpowers/sdd/2026-12-21-red-dwarf-flare/bin/contract.sh` (the takes plan's, pointed at this tree,
  `ART=/private/tmp/claude-501/film-v2-flare/art`). Baseline reds are recorded in `baseline-reds.txt` beside it.

## Physics and sources

- Light curve: Davenport et al. 2014, ApJ 797:122 (arXiv:1411.3723), GJ 1243 (M4), 885 classical flares. With
  τ = (t − t_peak)/t½ (t½ the full width at half maximum):
  rise, −1 < τ ≤ 0: F = 1 + 1.941τ − 0.175τ² − 2.246τ³ − 1.125τ⁴; decay, τ > 0: F = 0.6890 e^(−1.600τ) +
  0.3030 e^(−0.2783τ); F = 0 for τ ≤ −1. Rise times 1–5 min; t½ 1–60 min in their injection tests.
- Colour: the white-light continuum is a ≈ 10⁴ K blackbody that cools towards ≈ 8,000 K (Kowalski et al. 2013, ApJS
  207:15; Hawley & Fisher 1992). Flare-rate and energy studies model it as a 9,000 K blackbody (Shibayama et al. 2013,
  ApJS 209:5; Günther et al. 2020, AJ 159:60). Default T_flare = 9,000 K.
- Amplitude: for an M4–M5 dwarf, TESS/Kepler-band flares are mostly 1–10 %, and the great flares reach ΔV ≈ 1–2 mag
  and ΔU ≈ 4–5 mag (AD Leo 1985, Hawley & Pettersen 1991, ApJ 378:725). A peak of 1.0 (the green band doubles,
  ≈ 0.75 mag) is a large but real flare.

## Rulings (builder's choices)

1. **The lens flare is computed from traced star images (a probe pass), not from the straight-line direction.** It is
   the physically right object: the in-focus image convolved with the lens's point-spread function. Terrain, meshes,
   air, gravitational bending, wormholes, aberration and Doppler all come from the tracer itself, so nothing about the
   flare has its own approximate occlusion model (the old `starVisible`, which tested spheres at the datum radius, is
   removed).
2. **Probe mode reuses the `kerr` kernel** with `debug < 0`. The window is passed in spare uniform components:
   `eF.w` = window centre sx, `eR.w` = window centre sy; the window's half-height rides in the probe's own `tanY` and
   its pixel grid in its own `res` (as built: `eU.w` stays free). No struct, signature or binding changes (merge safety
   with the swarm branch).
3. **A ray that ends on a star marks it in `Tc`** (dead after a surface hit): `looksSurface` sets
   `Tc = float3(−1 − which, 0, 0)` after drawing a star. In probe mode the kernel writes `float4(col, star index + 1)`
   for such rays and 0 otherwise, before exposure and tone mapping, into an RGBA32Float shared texture. Foreground air
   glow in `col` is < 10⁻⁴ of the photosphere's radiance and is accepted.
4. **Flare sources ride in the looks buffer after its terminator.** The terminator's `info.z` holds the source count
   (≤ 16, brightest kept); each source is a `GpuLook` with `Info = (star look, 3, 0, 0)`, `A = (sx, sy, apparent radius
   (rad), 0)`, `B = irradiance rgb` (Σ L·ΔΩ), already multiplied by the star's lens-flare strength. No new binding.
5. **The PSF is the existing one** (halo, veil, wide skirt, six-blade starburst, seven ghosts), evaluated per source:
   the flare's look is unchanged for an unhidden star at rest; only its strength, colour and position now come from the
   image.
6. **Windows:** coarse 160×90 (aspect of the frame) over the frame × 1.25; predicted primary window from flat-space
   aberration of the straight-line direction (when it is ahead, D_F > 0.05); fine windows 48×48 with half-height
   1.6 × the image's radius + 2 main pixels; windows that overlap are merged before the fine pass, so no image is
   counted twice; a fine window whose border pixels are lit is grown ×2 and probed once more.
7. **Event parameters are star-layer parameters** (`flareTime` s, `flarePeak`, `flareHalf` t½ s, `flareTemp` K,
   `flareLat`, `flareLon` deg), keyable like every layer parameter and saved in the project. `flarePeak` is the green
   (≈ 550 nm, V-like) band's fractional brightening at the peak with the kernel at disc centre; the filling factor is
   derived from it with the star's own photometry. Default peak 0 = off.
8. **The kernel is a footprint-aware Gaussian patch** of area X·πR² at (lat, lon) in the star's object frame, emitting
   B(T_flare) without limb darkening and replacing the photosphere under it. Below the pixel it spreads to the
   footprint, conserving its flux, so a sub-pixel kernel neither flickers nor vanishes.
9. **Light-travel delay is real:** the disc uses the ray's emission time; the planet's lighting uses the planet's
   emission time less |star − planet|/c (52 s in the film). The light speed rides in the star look (`H.w`).
10. **Mesh lights (GpuLight) are not boosted** by the flare (no mesh is lit by the star in the film today). Recorded as
    unresolved for the Keystone craft.
11. **Constant flare temperature** through the event (the cooling to ≈ 8,000 K in the gradual phase is not modelled).
12. **The flare event's code is compiled only into scenes that have one.** `SceneCompiler.PackCustom` appends
    `|+stellar-flare` to the custom key and prepends `#define MG_STELLAR_FLARE 1` to the custom source when a star has
    `FlarePeak > 0`; `#if MG_STELLAR_FLARE` in `Bodies.metal` guards `planetLight`'s boost and the `starFlared` call.
    Every other frame keeps its exact bytes: with the boost always compiled in, a codegen change moved 8 pixels of
    `HalogenRenderTests.EarthLikePlanets_Unchanged` by up to 59/255 with the event off. Keying the peak from 0 to > 0
    rebuilds the pipeline once.
13. **A ray heading for a body outside the escape sphere keeps going until it meets or passes it.** Found in Task 4: in
    the film the red dwarf (18,400 units out, 3.5 × 10⁻⁴ of the hole's mass) lies outside `gravTrace`'s escape sphere,
    which is centred on the mass centre (by the hole, 35,000 units from the star) with radius 1.25 × the camera's
    farthest body + 15. Rays escaped to the sky before reaching it, so the star's disc was never drawn in any take; the
    old analytic flare hid that. Now a ray beyond the sphere that is heading for a body farther out (passing within
    2 × its size + 0.1 × its distance) is traced on. Rays in no other direction change, so every other pixel and
    every golden keeps its bytes, and the film's frame time does not move (the wider sphere that also fixed it cost
    +25 % GPU on the surface take). Pinned by `LensFlareTests.AStarFarFromTheMassCentre_IsStillReached`. The
    numerical (`numTrace`) path keeps its old sphere.
14. **Lens windows.** Found in Task 4: on the trip camera at 86–94 s the star is seen only as thin arcs through mouth
    B's throat (≈ 0.0004 rad wide, ≈ 10 % of the star's unlensed flux). The coarse pass's rays are 0.015 rad apart, so
    it caught them in 1 frame of 32 at 1080p: the flare would pop on for one frame. Now every wormhole mouth in view
    (zone: the throat's angular radius asin(b/d)) and every black hole in view with a star within 5 Einstein radii (and
    the star's own size) behind it (zone: max(θ_E, the shadow 5.2M/d)) gets a 256 × 256 window of 1.25 × its zone; and in
    fine windows pixels within 1/20 of the window of each other are one image, so a dotted arc is one source. The arcs
    are found in all 32 frames; their sum is unbiased but shimmers by about ±20 % (point samples of a ring thinner than
    their spacing). Cost: one more dispatch while a lens is in view (≈ +45–95 ms at 1080p).

## Review Focus

1. **A star sub-pixel in the coarse probe and off frame** (the wide camera's glint). Expected: the predicted window
   still finds it. Pinned by Task 3's `Probe_FindsAStarOutOfFrame`.
2. **A star image cut by a window's edge** (strong lensing moves it). Expected: the window grows and the flux is whole.
   Pinned by Task 3's `Windows_GrowWhenTheImageTouchesTheEdge`.
3. **Two windows that overlap** (coarse image and prediction). Expected: one source, not two. Pinned by Task 3's
   `Windows_ThatOverlap_AreMerged`.
4. **Flare event off** (every existing project). Expected: the star's disc and the planet are pixel-identical to
   before. Pinned by Task 2's `NoEvent_DrawsTheStarAsBefore`.
5. **No star look, or lens flare strength 0.** Expected: no probe dispatch and no cost. Pinned by Task 3's
   `NoFlare_NoProbe`.

---

### Task 1: The flare event model (C#) and its parameters

**Files:** create `Mograph.Controls/Preview/Bodies/StellarFlare.cs`; modify `Mograph.Controls/Layers/BodyLayers.cs`
(StarLayer params), `Mograph.Controls/Preview/Bodies/BodyLooks.cs` (pack the spare slots); test
`Mograph.Tests/StellarFlareTests.cs`.

**Interfaces (produces):**
- `static class StellarFlare { static double Template(double tau); static double FillingFactor(double peak, double
  teff, double tFlare); static Vector3 Boost(double x, double mu, double teff, double tFlare); }`.
  `Boost` is the disc-integrated flux ratio per band (r, g, b) with the kernel at μ.
- `StarLayer`: `FlareTime`, `FlarePeak`, `FlareHalf` (120), `FlareTemp` (9000), `FlareLat`, `FlareLon`.
- Packed star look: `A.w` t_peak, `D.z` t½, `D.w` X_peak, `E.w` T_flare, `F.w` lat (rad), `G.w` lon (rad), `H.w` light
  speed (units/s; 0 = instant). `BodyLook.Pack` gains an optional `lightSpeed` argument.

- [ ] Tests: `Template_IsDavenport2014` (τ=0 → 1; τ=−1 → 0; τ=1 → 0.6890e^−1.6+0.3030e^−0.2783; τ=−2 → 0; the
  half-maximum points span ≈ 1 t½); `FillingFactor_GivesThePeak` (Boost(FillingFactor(1, 3100, 9000), μ=1).Y ≈ 2;
  peak 0 → 0); `Boost_IsBluer` (b/r ratio > 1.5 at peak 1; X=0 → (1,1,1)); `Params_RoundTripAndDefaultOff`;
  `Pack_PutsTheEventInTheSpareSlots`. Watch them fail, implement, pass, commit.

### Task 2: The flare on the star and in its light (shader)

**Files:** modify `Bodies.metal` (new `flareX`, `flareKernel`, `flareBoost`; one line in `looksSurface`'s star branch,
two in `planetLight`); test `Mograph.Tests/StellarFlareRenderTests.cs`.

- [ ] Tests (GPU): `NoEvent_DrawsTheStarAsBefore` (peak 0 vs a build-time reference: identical bytes to a frame with the
  event's time far away); `AtThePeak_TheDiscIsBrighterAndBluer`; `AtThePeak_ThePlanetIsLitBrighterAndBluer`;
  `ThePlanetSeesTheFlare_LaterByTheLightTime` (light speed set: lit ground unchanged when the camera's time is before
  t_peak + d/c − t½). Implement, pass, commit.

### Task 3: The probe pass and flare sources

**Files:** modify `Kerr.metal` (two lines), `Bodies.metal` (marker line; `lensFlare` reads sources; remove
`starVisible`), `MetalInterop.cs` (`partial`; two lines in `Render`); create
`Mograph.Controls/Preview/FlareProbe.cs` (windows, clustering, sources: pure C#), `Mograph.Controls/Preview/
MetalKerrRenderer.Flare.cs` (float texture, probe dispatch, readback); test `Mograph.Tests/FlareProbeTests.cs` (CPU)
and `Mograph.Tests/LensFlareTests.cs` (GPU).

**Interfaces:** `record struct FlareSource(int Star, double Sx, double Sy, double Radius, Vector3 Phi)`;
`FlareProbe.Windows(...)`, `FlareProbe.Sources(...)`; `MetalKerrRenderer.LastFlareSources` (for tests and the report).

- [ ] CPU tests: `Windows_ThatOverlap_AreMerged`, `Windows_GrowWhenTheImageTouchesTheEdge`, `Clusters_AreSeparated`,
  `Predicted_MatchesAberration` (camera at β toward the star: the image's angle shrinks by D).
- [ ] GPU acceptance tests on a halogen planet's ridge (the `HalogenRenderTests` massif view and its twin's silhouette):
  `StarWhollyBehindARidge_GivesNoFlare` (no sources; frame equal to the frame with lens flare 0),
  `HalfHiddenStar_GivesAboutHalfTheFlare` (ΣΦ ratio 0.5 ± 0.12 against the star just above the ridge),
  `DopplerBoostedStar_GivesABluerStrongerFlare` (camera moving at 0.6c toward the star: ΣΦ larger, b/r larger, and the
  ghost pixels bluer and brighter in the frame), `Probe_FindsAStarOutOfFrame`, `BentImages_GiveTwoSources` (a hole
  between camera and star: two sources on opposite sides of the hole), `NoFlare_NoProbe`.
- [ ] Implement, pass, run `FrameCostTests` and the goldens, commit.

### Task 4: Verification

- [ ] Contract green against the baseline; record frame-cost change (probe ms vs frame ms on the film's surface take).
- [ ] Media in `~/Movies/Mograph/gargantua/v2-flare/`: 1080p before/after stills of the surface star reveal and its
  ridge occlusions; a trip still with the Doppler-boosted flare; a 320×240 @ 10 fps clip across the reveal; a demo of
  the stellar flare forced on (a copy of the project, not the film).
- [ ] Linear comments with media on RHI-2044 (left In Progress).
