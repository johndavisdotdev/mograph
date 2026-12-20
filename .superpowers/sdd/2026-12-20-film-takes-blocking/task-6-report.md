# Task 6 report: the v2 project, part 2 (the hole, wide and swarm cameras)

**Status: DONE_WITH_CONCERNS.**
- The three cameras and their exposure placeholders are in the generator. The project is regenerated and committed.
  All of `FilmV2ProjectTests` is green (19 of 19).
- **Engine fix, outside the brief's file list (§2).** The hole camera lost its carry once the throat began to collapse.
  I fixed it in `SceneSimulation`, with a red-first unit test. The controller should rule on it.
- **Ruling CK's landing jump is 5.8 units and 51°, not ≈ 0.3 units (§3).** Reported, not tuned.
- The contract's build is still blocked by the missing Metal Toolchain. **The AppTests are pending.**

Commits on `film-v2`:
- `4c243cc` Track: a camera's past path meets the throat as it was then, its keyed radius and length too.
- `a20ff90` Gargantua v2: hole, wide and swarm cameras.

## 1. The cameras (`films/gargantua/make_v2.py`)

The cameras are in this order: orbit, surface, trip, hole, wide, swarm. `cam_curves` now takes `attach`, which is
`None` for the swarm, so no `attach` key is written. `exposure.hole` and `exposure.swarm` are −12.5 and
`exposure.wide` is −6, all constant. The header docstring describes part 2.

### hole (`hole_camera`)
- It rides `bh` with constant curves (two keys each). It sits 10 M behind the hole, along −v̂ projected onto the plane
  ⟂ Ez, raised 5° towards +Ez. It looks along v̂ with up Ez, at fov 60°. Everything is written in bh's axes,
  R = Rz·Ry·Rx from the rounded rx, ry, rz.
- The offset is (−33.6019, 3.3738, 2.9546) units, which is 10.00 M. This rest-frame offset is contracted by CameraOn.
- **v̂ lies 17.09° out of the hole's disk plane,** because of the hole's rotate (Q·Rz(18°)·Rx(72°)). So the hole sits
  **22.1° below the frame's centre**, at y ≈ −0.70 of the half-height. That follows the brief, but it is low in the
  frame. It also makes the camera 12.7 units off the axis, which drives §3.
- The camera reaches the star 0.281 s after the hole. Flag for John: through the placeholder's fade, the renderer
  draws its view from inside the star's sphere.

### wide (`wide_camera`)
- It rides `planetbody`, 40 units from the planet's centre, at fov 65°.
- **The raise.** b̂ is the direction to B, and n̂ = −(â ⟂ b̂) points away from the axis, in the plane of the planet, B and
  the axis. The star is in that plane too. The opening offset is o₁ = 40(−cos 15° b̂ + sin 15° n̂). The brief does not
  say which way "out of the line" is. I chose away from the axis, which puts the star 27° from the planet after the
  swing; the other side would leave about 3°.
- **To pass + 5 s:** the camera looks at B, up away from the planet. The planet is 15° below B, at y = −0.42; A is about
  4° above B.
- **pass + 5 to pass + 35 s:** the offset turns 180° (smoothstep) about k = o₁ × â, in the plane of the offset and the
  axis. The look eases onto the planet's limb over the first 5 s and off it over the last 5.
- **After that:** the camera is on B's side. The look is turned from the planet's centre towards the star, by the angle
  that puts the planet's centre at y = −0.55 (lower third), with the star above it.
- Measured: B is at least 9.06° and A at least 13.41° beyond the planet's limb up to the pass. From star − 20 s, the
  star's limb is at least 13.98° clear of the planet's. The largest |F·ẑ| is 0.754, so there is no gimbal trouble.

### swarm (`swarm_station`, `swarm_camera`)
- **Station:** B + n_s(Rho0 + Δρ), with n_s = Q(cos 45° x̂_f + sin 45° ẑ_f). Δρ = 0.001770 units = 1.500 km, which gives
  a proper height of 3.000 km.
- **`Superluminal` is false,** so n_s did not need to move.
- **Every look lies in the (x̂_f, ẑ_f) plane:** F(θ) = Q(cos θ, 0, sin θ), with up F(θ + 90°). The θ values are:

  | Look | θ |
  |---|---|
  | The calm (tangent, pitched 10° down) | −55° |
  | The exit point | −67.5° |
  | B's centre | −135° |
  | The axis | 0° |

- **The windows overlap.** `collapse` (95.727) comes before `exit + 1` (95.967). I kept the brief's ease onto the exit
  point over enterA − 1 to exit + 1. The look then eases to B's centre over exit + 1 to exit + 2, holds it to pinch + 1,
  and eases to the axis over pinch + 1 to pinch + 4. So it reaches B's centre about 1.24 s after the collapse starts,
  not at it.
- **Wording:** under Ruling CV the mouths' spin axis lies along the hole's axis, so the exit pole is on the spin axis. The
  station is 45° from the spin axis, between the pole and the equator. The brief's "towards the mouth's spin axis"
  predates CV. The formula is used verbatim.

### Tooling
`--reuse-paths` reads the `paths.json` already written instead of running `mograph paths`. A full run (fresh paths, CLI
rebuilt) reproduced the reuse run byte for byte, and `paths.json` is unchanged. The beats are unchanged:

| reveal | split | enterA | exit | collapse | pinch | flat | pass | star | end |
|---|---|---|---|---|---|---|---|---|---|
| 24.400 | 45.574 | 94.958 | 94.967 | 95.727 | 97.327 | 98.327 | 121.667 | 273.991 | 333.991 |

## 2. Engine fix: a camera's past path meets the throat as it was then (`4c243cc`)

- **Symptom.** In the first green-attempt run, the hole test passed at exit + 1 s. At exit + 2 s the carried camera was
  767 M (2417 units) from the drawn hole: it was drawn back on A's side.
- **Cause.**
  - A frame calls `Gravity.Track`, which replays the camera's path from 0 to t.
  - `SceneSimulation`'s `WormholesThen` gave the mouths' past positions, velocities and offsets, but the throat's
    present radius and length.
  - At exit + 2 s the waist is b = 33.9 with L = 118, so RhoIn = 8.5. The camera's path (12.7 units off the axis) then
    missed mid-throat, its crossing at 95.34 s was never found, and it was not carried.
- **Fix.**
  - `Dynamics.ThroatAt(w, t)` returns (BOf(t), LOf(t)).
  - `WormholesThen` sets B and L from it. This is the code's own stated intent: "the camera's path is followed against
    the mouths as they were at each moment of it".
- **Test:** `AttachedCameraTests.AttachedCamera_StaysCarried_AfterTheThroatItCrossedHasNarrowed`.
  - The throat is keyed down from b = 1 to 0.2 over 4–5 s, after the rider (0.2 off the axis) has crossed.
  - Red first: the camera was 13.0 units from where it should be (the mouths' separation).
  - Green after: within 0.01.
- **Left as is:** the mouths' masses in `WormholesThen` are still today's, not then's. They do not affect the crossing.
- This file is outside the brief's list. It is one small change, which the controller may revert or rule on.

## 3. Ruling CK: the landing jump, measured on the real take

- **Measurement** (logged by `HoleCamera_RidesTenMBehind_AboveTheDisk`): the camera's own start-chart path reaches A's
  mid-throat sphere at **95.3436 s**, 0.386 s after the hole. That point is **13.07 units** from the hole's crossing
  point.
- At that point, the throat's own identification and the hole's rigid map differ by:
  - **5.799 units** in position;
  - **51.25°** in the forward direction. That is twice the 25.6° arc between the two points on the 29.48-unit sphere, as
    expected.
- **So the hole take has a one-frame cut at 95.34 s.** Before it, the camera looks through A's throat. After it, the
  camera is rigidly behind the hole on B's side, its view turned 51° from what the throat would show.
- **Why CK's estimate was low.** It assumed d ≈ sin 5° × 33.9 ≈ 3 units, but v̂ is 17° out of the disk plane, so d is
  about 13 units.
- **Not tuned.** Options for the controller or John:
  - raise the camera 5° from −v̂ itself rather than from the disk plane (d ≈ 3, jump ≈ 0.3);
  - change the hole's rotate;
  - accept the cut.
- **After the landing,** the rig is exact. At exit + 1 … 5 s the carried camera is 10.000 M behind the drawn hole, its
  forward 0.00° from the drawn velocity.

## 4. Tests

Each new test was watched red first. All three film tests failed with "no camera 'hole' / 'wide' / 'swarm'".

| Test | Result | Measured |
|---|---|---|
| HoleCamera_RidesTenMBehind_AboveTheDisk | green | 10.000 M; 5.00° above the disk; forward 0.00° off v, at 0 … enterA − 1. Carried 10.000 M at exit + 1 … 5 |
| Wide_KeepsThePlanet_LooksAtB_ThenTurnsToTheStar | green | the planet's centre in frame at every 1 s; B ≥ 9.06° and A ≥ 13.41° beyond the limb; the star ≥ 13.98° clear |
| Swarm_HoldsAPatchOfMouthBsThroat | green | 3.000 km proper height; the throat fills ≥ 64.6% of the frame; Superluminal false |
| AttachedCamera_StaysCarried_AfterTheThroatItCrossedHasNarrowed | green (red: 13.0 units off) | within 0.01 |

**Mograph.Tests with the contract's filter, CliTests included, under `caffeinate -i`:** 281 total, 279 passed, 2
failed, 0 skipped. The 2 failures are the baseline reds, SteepestPlaces and DrainageDensity; there are no new reds.
- FilmV2ProjectTests: 19/19.
- AttachedCameraTests: 7/7.
- CliTests: 34/34.

I ran with the detailed logger to capture the measurements. That logger prints "Test Run Failed. / Total tests" instead
of the "Failed!" line `compare-reds.sh` looks for, so I compared the failed names by hand.

**Mograph.AppTests: pending.** The full contract cannot build until the Metal Toolchain is installed.

No renders were made; the only GPU-adjacent work was the contract-filtered test run.

## 5. Other concerns

- **Sizes:** `gargantua-v2.json` grew from 8.6 to 11.4 MB, mostly the wide camera's 30 Hz yaw/pitch/roll keys
  (7,000–8,500 each). They change at every key because they track B and the star from the moving planet.
- **The hole camera's look:** v̂ is not in the disk plane, so the hole sits low in the frame (§1).
- **The contract scripts:** the Global Constraints give `contract.sh`'s path under /Users/john/mograph-dotnet, but it
  exists only in the worktree's `.superpowers` folder. That copy uses `$SEC` without setting it, so under `set -u` it
  fails as soon as it reaches that line. I ran its steps by hand instead.

## Files
- `/Users/john/mograph-film-v2/films/gargantua/make_v2.py`, `gargantua-v2.json` (`paths.json` unchanged)
- `/Users/john/mograph-film-v2/Mograph.Tests/FilmV2ProjectTests.cs`
- `/Users/john/mograph-film-v2/Mograph.Controls/Preview/Dynamics.cs`, `SceneSimulation.cs`
- `/Users/john/mograph-film-v2/Mograph.Tests/AttachedCameraTests.cs`

## Fix: DG2

**Status: position fixed; the forward turn is still 11.5°, above the 5° bound. The new test is red, and is committed red.**

- **The change** (`make_v2.py`, `hole_camera`):
  - The offset is 10 M behind the hole along −v̂, where v̂ is its direction of travel at each 30 Hz key from `paths.json`,
    in bh's axes.
  - It is tilted 5° towards +Ez about the axis ⟂ v̂ and Ez. If v̂ is within 1e-6 rad of Ez, it falls back to the axis
    ⟂ v̂ and Ex (the disk plane).
  - The look is along v̂, up Ez.
  - v̂ holds within 0.0004° of the axis through the exit, so the curves barely move. `cam.hole.*` has 250–1,060 keys at a
    compression tolerance of 1e-9, and the project is 11.7 MB.
  - Per DI2 the look stays along v̂. A side effect: the hole now sits 5° below the frame's centre, not 22°.
- **The test, first:** `HoleCamera_ThroughTheExit_JumpsLessThanAUnitAndFiveDegrees`.
  - It takes the 30 fps frames either side of the camera's own crossing of A's mid-throat, each placed as a frame
    places it (`CompileAsync`, `Carried`).
  - The frame before is taken through the throat by the throat's own identification at the camera's crossing point,
    its own path running on to the next frame.
  - That is compared with the frame after, which the hole's map carries. The bounds are under 1 unit and under 5°.
  - The old `HoleCamera_RidesTenMBehind_AboveTheDisk` now measures the 5° from −v̂, not from the disk plane.

**Before and after:**

| | Before (disk-plane offset) | After (DG2) |
|---|---|---|
| The test's result | red | red, on the turn only |
| Camera's crossing | 13.07 units from the hole's crossing point | 2.96 units off, at 95.3388 s |
| CK landing jump | 5.799 units, 51.25° | **0.297 units, 11.506°** |
| Frame-to-frame jump | 6.956 units, 51.253° | **0.678 units** (passes), **11.506°** (fails < 5°) |

After DG2, `HoleCamera_RidesTenMBehind_AboveTheDisk` is green: 10.000 M, 5.00° up from −v̂, carried exactly at exit +
1 … 5 s.

**Why the turn stays above 5°: it is the geometry, not the rig.**
- The throat's identification turns a ray that meets mid-throat at angle θ from the hole's crossing point by 2θ,
  compared with the hole's rigid map.
- θ = asin(d/ρ), where d = 33.9 sin(tilt) is the camera's distance off the line of flight and ρ = 29.48.
  - At a 5° tilt: d = 2.96, θ = 5.75°, so the turn is 11.5°.
  - To get the turn under 5°, the tilt must be at most about 2.2° (d ≤ 1.1 units).
  - Or the bound must allow about 12°.
- I have not changed either; that is the controller's call.

**Full Mograph.Tests run:** not re-run after DG2. Only `make_v2.py`, the project and the FilmV2 tests changed, and
these hole tests ran as above.

## Fix: DN

**Status: green.** The hole camera's tilt is now 2° above the direction of travel, and the 5° limit on the jump is kept.

- **Generator:** HOLE_CAM_ELEV = 2.0 in `make_v2.py`. The project is regenerated (`--reuse-paths`) and the beats are
  unchanged.
- **Tests:** `HoleCamera_RidesTenMBehind_AboveTheDisk` now checks the 2° from −v̂ (band 1.5–2.5°). It measured 10.000 M
  behind, 2.00° up from −v̂, with forward within 0.00° of v.

**The jumps:**
- The camera reaches mid-throat at 95.3386 s, 1.18 units from the hole's crossing point.
- **CK landing jump:** 0.048 units, and its forward turns 4.602° (5° tilt: 0.297 units, 11.5°).
- **Frame to frame**, the 30 fps frames 95.3333 → 95.3667 s: 0.241 units and 4.602°.
  `HoleCamera_ThroughTheExit_JumpsLessThanAUnitAndFiveDegrees` is **green**, but the turn is only 0.4° inside the 5°
  limit.
- **Framing:** the hole now sits 2° below the frame's centre.

**Suite:** Mograph.Tests with the contract's filter, CliTests included, under `caffeinate -i`: 282 total, **280 passed,
2 failed**. The 2 failures are the baseline reds, SteepestPlaces and DrainageDensity; there are no new reds.
FilmV2ProjectTests is 20/20 and CliTests 34/34. **The AppTests are still pending** until the Metal Toolchain is
installed.

## Fix round 1: DO

**Finding I-1:** since DG2/DN the hole camera sat 15.09° *below* the hole's disk. The disk's normal Ez was 17.09° from
⟂ v̂, because of the hole's rotate.

**Ruling DO:** rotate the hole so that its disk plane contains its direction of travel. The 2° camera rig is unchanged.

### The test, written first
`FilmV2ProjectTests.HoleCamera_RidesJustAboveTheDisk_ThroughThePostExitFlight`:
- It samples at 1 s from exit + 1 to `star`.
- At each sample, the camera's rest-frame offset from the hole must be 0.5°–5° above the plane ⟂ the hole's Ez.
- It also logs how the hole's map turns Ex, Ez and v.

```
$ dotnet test Mograph.Tests --no-build --artifacts-path $ART --filter "FullyQualifiedName~FilmV2ProjectTests.HoleCamera_RidesJustAbove" --logger "console;verbosity=detailed"
  Failed Mograph.Tests.FilmV2ProjectTests.HoleCamera_RidesJustAboveTheDisk_ThroughThePostExitFlight [1 m 38 s]
   Assert.InRange() Failure: Value not in range
Actual: -15.090866408274801
```

### The change
In `make_v2.py`, `build_world`, the hole's rotate is now Q·Rx(72°)·Rz(18°); it was Q·Rz(18°)·Rx(72°).
- Ez = Q(0, −sin 72°, cos 72°), which is ⟂ x̂_f, the axis and the hole's direction of travel. The disk keeps its 72°
  tilt from the finale frame's ẑ.
- The hole has spin 0 and its disk is symmetric about Ez, so the Rz(18°) now only turns the disk about its own normal.

The generator now prints:
```
[hole] offset 10.00 M in bh's axes (-32.2210, 10.4692, 1.1831); v̂ is -0.00° out of the disk plane; the hole sits 2.00° below the look (DG2, DN); it reaches the star 0.281 s after the hole
```

### Regenerated with fresh paths
```
$ caffeinate -i python3 -I films/gargantua/make_v2.py --mograph $ART/bin/Mograph.Cli/debug/mograph.dll
  [motion] Black hole went through Wormhole at film time 94.958 s, in at Wormhole mouth A and out at Wormhole mouth B, ...
[aim] run 1: star miss 0.356 units (0.0020 star radii) at 273.991 s, vector (0.319, -0.156, 0.032)
[aim] exit 94.9667 s (crossed 94.9578 s, predicted enterA 94.9669 s); pass 121.667 s at 564.4 units = 0.4783 Mkm; star 273.991 s
[timeline] reveal 24.400, split 45.574, arrive 62.961, enterA 94.958, exit 94.967, collapse 95.727, pinch 97.327, flat 98.327, pass 121.667, star 273.991, end 333.991
```
- **The beats are unchanged.**
- **`paths.json` is not byte-identical.** I compared every sample against the previous file:
  ```
  planetbody: largest position change 2.484e-05 units at sample 11400 (t = 380.000 s); samples 11401 vs 11401
  starbody: largest position change 0.000e+00 units
  bh: largest position change 0.000e+00 units
  ```
- **The largest change is 2.5e-5 units (21 m), on the planet at the end of the run.** A spin-0 Kerr–Schild field is
  rotation-invariant, so this is float rounding in the rotated local frame.

### The spin axis through the crossing (review ⚠️)
**The hole's map does turn bh's axes.** The test logs:

```
 post-exit: the hole camera 2.000–2.000° above the disk; v̂ 0.001° out of it; the hole's map turns Ex 36.0002°, Ez 179.9998°, v 0.0008°
```

**The map is a 180° rotation about v̂,** the throat's identification for an on-axis crossing:
- v̂ is kept;
- Ez is reversed;
- Ex turns 36°, twice its 18° from the plane ⟂ v̂.

**This is as intended:**
- **The rig stays rigid.** The camera's pose is carried by the same map (Ruling CF). Its offset, written in the hole's
  start-chart axes with a fixed Rᵀ, stays rigid in the hole's frame on B's side. The frame shows the same picture, with
  up = the carried Ez.
- **The disk still contains v̂.** The map keeps v̂, so the disk plane (v̂ and w) goes to itself (v̂, −w).
- **The camera stays 2° above it,** in the carried axes. In world terms it is now on the face that was below before the
  crossing, as the whole rig turned 180° about the line of flight.
- **The earlier "translation" reading was wrong.** The review read the green carried checks as showing a translation.
  They hold because the checks compare against the carried frame.

### The exit jump, re-measured
The jump is still under 5°:

```
 Ruling CK: the camera reaches mid-throat at 95.3386 s (0.3808 s after the hole), 1.18 units from the hole's crossing point; landing jump 0.048 units, its forward turned 4.602°
 the camera crosses at 95.3386 s; frames 95.3333 → 95.3667 s: jump 0.241 units, forward turned 4.602°
```

The figures are unchanged from DN, because the rig is unchanged.

### The swarm between keys (review ⚠️)
- **Method:** `swarm_between.py`, a scratch tool kept outside the repo, evaluates the committed `cam.swarm.yaw`,
  `pitch` and `roll` keys as the renderer does (linear). It runs 100 samples per 30 Hz key over enterA − 1.5 s to
  pinch + 5 s, the whole pan.
- **Result:** the largest |F·ẑ| is 0.7665, at the keys and between them. **This is under 0.98, so no flag.**
- Linear pitch keys cannot exceed the keys in |F·ẑ| = |sin pitch|.
- The interpolated look strays at most 0.057° from the intended one, at 96.72 s.

```
$ python3 -I swarm_between.py
swarm |F·ẑ|: at keys 0.7665, between keys (100 per 30 Hz key) 0.7665; largest stray of the interpolated look from the intended one 0.0574° at 96.7168 s
```

### Tests
I ran FilmV2ProjectTests, and Mograph.Tests with the contract's filter, CliTests included, under `caffeinate -i`, writing
to a private folder.

```
$ caffeinate -i dotnet test Mograph.Tests --no-build --artifacts-path $ART --filter "$F" --logger "console;verbosity=detailed"
  Failed Mograph.Tests.HalogenTerrainTests.SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits [54 s]
  Failed Mograph.Tests.HalogenErosionTests.DrainageDensity_IsMartian_AndTheFilterMovesItThere [121 ms]
 before the crossing: 10.000–10.000 M behind, 2.00–2.00° up from −v̂, forward within 0.00° of v
Total tests: 283
     Passed: 281
     Failed: 2
FilmV2ProjectTests 21 passed, 0 failed
CliTests 34 passed, 0 failed
```

- The 2 failures are the baseline reds; there are no new reds.
- The new disk test is green: 2.000° above the disk, with v̂ 0.001° out of it.
- **The AppTests are still pending** until the Metal Toolchain is installed.
- **Note:** another agent's runs share this scratchpad and its `tests.txt`, and a Task7Stills GPU test was running
  alongside mine. My first attempt at this run was stopped and rerun into its own folder.
