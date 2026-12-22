# Gargantua v2: a starfield in every take (RHI-2167) — implementation plan

> **For agentic workers:** steps use checkbox (`- [ ]`) syntax for tracking. TDD: watch each test fail first.

**Goal:** stars in the open sky of every render of the Gargantua v2 film, including the sunlit-surface shots at +6.5,
"if a tad bit washed out" next to very bright things (John, 2026-12-21 ~13:10). The stars stay lensed,
Doppler-shifted, aberrated and hidden by bodies exactly as now; only their level changes.

**Why they are gone today:** the star field layer is `brightness` 3.5e-7 (`STARS_BRIGHTNESS`, the physical sky next to
a red dwarf's sunlit planet). The kernel multiplies `sky(d)` by it, then by `2^expo · 0.9`, then tone-maps (ACES fit,
then gamma 2.2). At +6.5 the brightest star is about 2.5e-4 of display white before the tone map's toe, below one
8-bit level. At the hole camera's −15 it is 22 stops further down. The 23 v2-metered stills have no star pixel at all
(the top-left 300×200 of every still measured: max 0–3 of 255).

**Architecture:** an exposure-relative floor on the star field's scale, computed on the CPU per frame.
- `StarFieldLayer` gains an optional parameter `floor` (default 0): the linear, pre-tone-map display level of a unit
  `sky()` star. It is a layer parameter, so it is saved with the layer's params, it can be keyed
  (`layer.<id>.floor`), and every project without it loads as 0.
- `SceneCompiler` sums it over the visible star layers, as it sums `brightness` (`SceneData.StarsFloor`).
- `FrameRenderer.Uniforms` hands the kernel `Stars = StarFieldLayer.Level(scene.Stars, scene.StarsFloor, s.Exposure)`:
  `max(stars, floor / (0.9 · 2^expo))`, and exactly `stars` when the floor is 0 (bit-identical uniforms, so
  bit-identical frames). The kernel, the `Uniforms` struct and the bindings do not change.
- Because it is a `max`, the floor only bites where the physical sky would fall below it: a camera that opens far
  enough to see the physical stars (the orbit take's starlight-only opening, Ruling O10 on the orbit branch) sees them
  as they are.
- The meter (`meter_ae.py probes`) zeroes the floor in its probe projects: the meter measures the physical scene, and
  a floor that follows the probe's exposure would otherwise read as scene light that changes with the probe.
- `make_v2.py` sets `STARS_FLOOR` on the stars layer; `gargantua-v2.json` gets the same one line (it is not
  regenerated here, so the metered exposure keys stay).

**Merge footprint:** kept small so it merges into the swarm (RHI-2147), flare (RHI-2044) and orbit (RHI-2166) branches:
`Layers.cs` (StarFieldLayer only), one field and one line in `SceneCompiler.cs`, one changed line in
`FrameRenderer.cs`, the probe function in `meter_ae.py`, one constant and one dict in `make_v2.py`, one line in
`gargantua-v2.json`, and new test files.

## Rulings

- **S1. The floor is a stars-layer parameter, not a `scene` setting.** It belongs to the star field (two star layers
  would each carry their own), it is keyable for free, and the existing params read/write carries it with no
  ProjectFile change. Cost if wrong: a moved key.
- **S2. The floor is display-referred and linear, before the tone map.** `floor = 0.02` means a `sky()` star of value
  1 enters the tone map at 0.02, whatever the exposure. Cost if wrong: a re-tuned number.
- **S3. The meter's probes carry no floor.** Exposure is metered from the physical scene only. Cost if wrong: one
  re-meter.
- **S4. "Washed out" comes from the tone map, the existing lens veil and the sky's own contrast, plus nothing else
  unless the stills show the need** (decided in Task 3 from the comparison stills; recorded there).
- **S5. The floor value** is chosen in Task 3 by measurement and by eye (recorded there).

## Tasks

### Task 1: the floor maths and the layer parameter (CPU)

**Files:** `Mograph.Controls/Layers/Layers.cs`, `Mograph.Controls/Preview/SceneCompiler.cs`,
`Mograph.Controls/Preview/FrameRenderer.cs`, test `Mograph.Tests/StarFloorTests.cs`.

- [ ] Write the failing tests:
  - `Level_IsThePhysicalScale_WhenTheFloorIsOff` (bit-equal, several exposures);
  - `Level_HoldsTheDisplayLevel_AcrossExposures` (`Level(1e-12, .02, e) · 0.9 · 2^e == .02` for e in −15…+20);
  - `Level_LeavesBrighterPhysicalStarsAlone` (stars above the floor are untouched);
  - `Floor_RoundTrips_AndDefaultsToZero` (a stars layer with and without `floor` through ProjectFile; negative clamps to 0);
  - `Uniforms_WithTheFloorOff_AreByteIdentical` (KerrUniforms bytes with floor 0 equal those of a layer that never
    had it, at +6.5 and −15);
  - `Uniforms_CarryTheFloor_AtTheCamerasExposure` (exposure +6.5 → `Stars == .02 / (0.9 · 2^6.5)`).
- [ ] Watch them fail; implement; watch them pass; run `ProjectFileTests`, `NamedCameraTests`, `FilmV2ProjectTests`.
- [ ] Commit.

### Task 2: the meter's probes, the project, the GPU tests

**Files:** `films/gargantua/meter_ae.py`, `films/gargantua/test_meter_ae.py`, `films/gargantua/make_v2.py`,
`films/gargantua/gargantua-v2.json`, test `Mograph.Tests/StarFloorRenderTests.cs`.

- [ ] Python, failing first: `test_probe_projects_carry_no_star_floor`.
- [ ] GPU, under the lock, failing first:
  - `SunlitSurface_ShowsStarsInTheOpenSky` (surface camera at 15 s, +6.5: star-like local maxima in the open sky);
  - `FloorOff_RendersAsAProjectWithoutIt` (floor 0 and no floor key: byte-identical frames);
  - `HoleSide_OnlyTheSkyChanges` (hole camera at the arrive beat: the frame changes by a stated bound, and only where
    the sky shows).
- [ ] Commit.

### Task 3: choose the floor, stills, measurement

- [ ] Comparison stills at a few floor values on the surface low pass, the orbit and the hole; measure the brightest
  and the typical star's display level and the sky's; choose; record S4 and S5.
- [ ] 1080p stills of the v2-metered list into `~/Movies/Mograph/gargantua/v2-stars/stills/`, before/after pairs, the
  star count per still.
- [ ] Contract run (baseline reds: `SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits`,
  `DrainageDensity_IsMartian_AndTheFilterMovesItThere`).
- [ ] Linear comment on RHI-2167 with the pairs; commit; report.
