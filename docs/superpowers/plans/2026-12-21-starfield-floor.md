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
- **S4. "Washed out" is a fade in the floor, not a new glare model.** The tone map plus the existing lens veil soften
  stars beside bright things (the surface reveal and the trip's approach), but at a constant display floor the hole
  camera's stars got *brighter* beside its disk than the surface's (the camera closes 21.6 stops, so more of the sky's
  faint stars rise over the same floor): the floor loses `fade` stops per stop the camera closes.
  `level = floor · 2^((fade − 1)·expo)`; fade 0 is the fixed floor, fade 1 is a constant physical scale. The fade is
  deterministic per frame (a function of that frame's exposure alone), so re-rendered takes match. Cost if wrong:
  change one number.
- **S5. Floor = 0.0125, fade = 0.1** (the film's `STARS_FLOOR`, `STARS_FADE`). At +6.5 a unit star enters the tone
  map at 0.0125·2^(−0.9·6.5) = 0.0064 and the brightest star of the low pass displays at 0.48 of white (median star
  0.098, p90 0.25); at the hole camera's −15 it displays 2^(−0.1·21.6) = 4.4× lower (brightest 0.44 at arrive,
  median 0.078). Candidates measured at 960×540 (open-sky stars, p50/p90/max of display white):

  | floor, fade | surface 15 s | orbit 52 s | hole 62.961 s | surface 24.4 s |
  |---|---|---|---|---|
  | 0.01, 0 | 115: .067/.169/.294 | 7: .055/.140/.220 | 292: .106/.333/.671 | 35: .071/.147/.208 |
  | 0.02, 0 | 145: .090/.246/.459 | 8: .063/.203/.357 | 358: .131/.482/.824 | 45: .098/.205/.337 |
  | 0.015, 0.0625 | 145: .090/.246/.459 | 8: .063/.199/.353 | 273: .102/.289/.604 | 45: .094/.205/.333 |
  | 0.012, 0.0625 | 135: .082/.219/.400 | 10: .055/.133/.306 | 265: .090/.252/.541 | 40: .086/.184/.286 |
  | 0.0125, 0.1 | 144: .090/.244/.455 | 8: .063/.198/.353 | 231: .082/.212/.443 | 45: .094/.204/.333 |

  0.0125/0.1 keeps the surface's brightest star at 0.45–0.48 (the brief's 0.3–0.6), its typical star at 0.09–0.10
  (the brief's 0.05–0.15), and the hole sky below the surface's. Cost if wrong: one constant and a re-render.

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
- [x] 1080p stills of the v2-metered list into `~/Movies/Mograph/gargantua/v2-stars/stills/`, before/after pairs, the
  star count per still. All 23 are rendered. `v2-stars/before/` (floor 0) is byte-identical to the existing
  `v2-metered/stills/`, so the before is the old look. Pairs for the six named shots are in `v2-stars/pairs/`.
  Star count: connected open-sky blobs where after − before ≥ 4/255, peaks ≥ 10/255; open sky = dark in the before
  (≤ 8/255, ≥ 90 % of a 21×21 neighbourhood). At 1080p: surface 15 s 175 stars (brightest 0.482), reveal 24.4 s 50
  (0.357), orbit 52 s 8 (0.349), trip 94.5 s 690 (0.235), hole 62.961 s 531 (0.443), torn surface 116.5 s 115 (0.475);
  every still with open sky has stars except the orbit's opening at 8 s, whose 0.375° telephoto field holds no star of
  the procedural sky (the floor can only raise stars that `sky()` emits; the rest of its field is the faint Milky Way
  band). Orbit 121.7 s: 6, orbit 140 s: 4. The lake and split stills (41.85 s, 45.574 s) have no dark open sky
  (the star and its flare fill them); the star is drawn by the star layer, not the field.
- [ ] Contract run (baseline reds: `SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits`,
  `DrainageDensity_IsMartian_AndTheFilterMovesItThere`).
- [ ] Linear comment on RHI-2167 with the pairs; commit; report.

## Reopening (2026-12-24): a much brighter, exposure-stable starfield

John reopened RHI-2167: the first floor was too subtle, the stars had to stay very visible round the accretion disk,
and the stars' displayed light must barely change with exposure (the old fade is too visible). Rulings S1–S3 stand;
S4 and S5 are superseded by S6–S9.

- **S6. Fade = 0.** The floor is a fixed linear display level at every exposure: the exposure term cancels exactly.
  The old fade = 0.1 dimmed the floor 2^(−0.1·21.6) = 4.4× from the surface to the hole, which is visible.
- **S7. Floor = 0.1, fade = 0** (Task 4). Chosen from 1080p comparisons at 0.06, 0.08, 0.10 and 0.12: the low pass's
  brightest star displays at 0.863 (1,844 star maxima, median 0.047, p99 0.652), the arrive disk's at 0.976 and the
  200 s disk's at 0.976; the sky between stars stays dark (median 0.020 of white in the low pass). 0.12 pushes the
  brightest stars toward white without making the disk stars read better. The tone map, the existing lens veil and
  the star profiles supply the local washout.
- **S8. Narrow fields get a fine star octave, only when the floor is on.** `sky()`'s two octaves leave a 0.375°
  telephoto field empty 80 % of the time (the field is smaller than a star cell). The floor's art-directed sky adds a
  fixed-direction fine octaves (S = 500 and 900): every cell has a star, most faint and a few bright, so a narrow
  field has stable coverage. They have no screen-space or exposure term, so they are lensed, Doppler-shifted,
  aberrated and occluded like the others. A pixel-footprint term spreads a star that is smaller than a pixel over
  that pixel with its flux kept, so resolution and field of view do not make the field sparkle; the wide sky stays
  dark between points. Encoding: the CPU sends
  the floored star scale as a negative `u.stars`; `background()` takes its magnitude and draws the fine octaves.
  A floor of 0 sends the old positive scale, so every project without a floor is bit-identical and no `Uniforms`
  field, binding or kernel signature changes.
- **S9. Default-off bit identity stays.** The fine octaves exist only in the negative (floored) path.

### Task 4 (reopened): choose the bright floor, cover narrow fields, verify

- [x] CPU, failing first: `Film_UsesBrightExposureStableFloor` (floor ≥ .05, fade 0, display level constant from
  +6.5 to −15); update `Uniforms_CarryTheFloor` for the floor's negative marker; `Level` unchanged.
- [x] GPU, failing first: brighter low pass and stars round the disk at arrive and at 200 s; narrow 0.375° orbit
  field has star maxima; the stars-only frame is byte-stable between the surface and hole exposures.
- [x] Implement S8; choose S7 from 1080p candidates; render the new set to
  `~/Movies/Mograph/gargantua/v2-stars-bright/` (night surface, low pass, arrive disk, 200 s disk, orbit,
  narrow field, contact sheet), with before = the first floor (v2-stars) and after = the new one.
- [x] Contract and flare/film suites: the full contract's first pass was 307/312, with the two baseline reds and
  three of this task's tests (a project-path error and two detectors); after fixing those, the five GPU tests pass
  5/5 (CPU 9/9), so every other contract test was already green. Linear has the media; write
  `/tmp/pi-work/work-2167-bright-stars.md`.
