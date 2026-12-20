# Gargantua v2, Plan 1: six camera takes and the blocking pass — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Six named cameras (`orbit`, `surface`, `trip`, `hole`, `wide`, `swarm`), each rendered as a full-length take
of one Gargantua v2 project. The first deliverable is a 320×240 @ 15 fps blocking pass (John, 04:37: 320×240 first, 640×480 after), made with today's engine.

**Architecture:**
- The project format gains named cameras: `cameras`, `cam.<id>.*` and `exposure.<id>`.
- A camera can ride a simulated body (the hole or the planet):
  - its offset curves are in that body's rest frame;
  - it keeps that frame through a wormhole.
- `mograph takes` renders every camera, one frame at a time, to PNG:
  - it can resume after a stop;
  - it renders a frame that two cameras share only once;
  - it encodes each take to ProRes 422 HQ and to H.264, with a timecode track equal to film time.
- A standard-library Python generator builds the project in two stages:
  1. it writes the scene;
  2. it asks the engine (`mograph paths`) where the free bodies go: the hole, and the planet and star that the hole
     kicks. It moves the star sideways until the hole's line runs through the star's core;
  3. it writes the six cameras from those paths.
- **The route (John, 04:28):**
  - Mouth B lies on the far side of the planet from the star.
  - The hole comes out of B and passes the planet at 0.5 Mkm, which flings the planet.
  - About 150 s later it flies through the red dwarf's core.
  - The film ends 60 s after the hole passes through the star.
- C# geometry tests check the result without opening a window.

**Tech stack:**
- C#/.NET 11: `Mograph.Controls`, `Mograph.Cli`, and xunit v2 `Mograph.Tests`;
- Metal, through the headless `FrameRenderer`;
- ffmpeg and ffprobe 9.0.2 in `/opt/homebrew/bin`;
- the Python 3.15 standard library, run as `python3 -I`.

**Spec:** `/Users/john/mograph-dotnet/docs/superpowers/specs/2026-12-20-gargantua-film-v2-design.md`
- Approved 2026-12-20 03:39.
- G10 was amended by the controller: the hole kicks the planet as a whole by about 11,000 km/s.
- Execution: subagent-driven (spec line 4).

**Scope: Plan 1 of 2.**

| | Items |
|---|---|
| In scope | G1 (six cameras, as takes) · G2 · G3 (surface camera keyframed, riding the planet) · G6 · G9 (framing only) · G10's bulk motion (planet and star free) · G11 (now 60 s after the star passage) · G13 · the `swarm` placeholder (John: a camera on the Keystone craft) · E4 · the new route (B beyond the planet, the planet pass at 0.5 Mkm, the hole through the star's core) and its timing · the blocking pass |
| Out of scope (Plan 2) | E1–E3 · the time-dependent collapse · particles and matter rendering · fragments · the terrain-hidden flare (G4) · the lake tint (G5) · the snap and jitter fixes (G12) · the Keystone craft themselves · **the star's tearing by the hole, and the disk it re-forms** (in Plan 1 the star is a point mass that the hole swallows or flings, and its look is faded out as a placeholder; see Task 5) |

**Where the work runs:**
- Work in a worktree of the shadow repository at `/Users/john/mograph-film-v2`, on branch `film-v2`.
  - The shadow's git directory is `/Users/john/mograph-dotnet/.superpowers/sdd/2026-12-19-halogen-planet/shadow/.git`.
  - The controller creates the worktree. Implementers do not.
- Every relative path below is relative to `/Users/john/mograph-film-v2`.
- Commit steps commit to `film-v2`. Nothing is ever committed to `/Users/john/mograph-dotnet`.

## Global Constraints

These are the controller's rules, verbatim:
- Tests never open windows. Headless GPU runs are wrapped in `caffeinate -i`.
- Never open, print or modify `Directory.Build.props`.
- Filter every build, test and run output with `grep -v "_KEY\|TOKEN\|setenv\|SECRET\|PASSWORD"`. Keep no build logs.
- Julia, if ever run: `env -i HOME="$HOME" USER="$USER" PATH="$PATH" TMPDIR="$TMPDIR" LANG=en_US.UTF-8 julia …`.
- Implementers never use the offload host (172.16.1.100).
- zsh pitfalls: BSD sed; quote heredocs `<<'EOF'`.
- The Mac reset twice on 2026-12-20 (watchdog). Keep GPU runs short and chunked, checkpoint long work, and never start
  a long GPU run without the controller's go-ahead (another plan shares the GPU).
- TDD: watch each test fail first.

**The worktree and the build:**
- The shadow does not track `Directory.Build.props`, so the worktree has none.
  - Do not create, copy or link one.
  - If the build fails for lack of it, stop and report to the controller.
- Run the contract script by its absolute path:
  `/Users/john/mograph-dotnet/.superpowers/sdd/2026-12-20-film-takes-blocking/bin/contract.sh`
  (written in Task 1). It builds into `ART=${ART:-/private/tmp/claude-501/film-v2/art}`.
- The worktree's base already has red tests. At shadow `76fbc93` they are:
  - `DrainageDensity_IsMartian_AndTheFilterMovesItThere`;
  - `SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits`.

  Task 1 records the base's own list. A contract run passes when no other test is red.
- Contract runs render on the GPU (golden frames, `CliTests`, the halogen render tests). They count as GPU work, and the
  controller schedules them around the planet plan's GPU work. Between contract runs, run only your own test class
  (`--filter "FullyQualifiedName~ClassName"`).

**Fixed decisions:**
- **Units:** 1 unit = 847.5 km; light speed c = 353.737 units/s.
- **Bodies:**

  | Body | Value |
  |---|---|
  | Hole | M = 3.39 units, 0.35c |
  | Throat | b = 58.96 units, spin 0.6 |
  | Mouth B | 3300 units from the planet, **on the far side from the star**: the hole's line from B passes the planet at 0.5 Mkm and runs on through the star's core |
  | Mouth A | 2358 units beyond B, on the same axis |
  | Planet | radius 4 units (3390 km), GM = 5.62e-10 units, free |
  | Star | red dwarf, radius 150,000 km (177 units), 18,412 units (15.6 Mkm) from the planet, free |

- **Timeline:** the hole reaches the star about 150 s after the planet pass (15.6 Mkm at 0.35c). The film ends
  60 s after that, about 310 s in.

- **Project format** (mograph-project/2):
  - A top-level `cameras` object holds the named cameras, in order. Each holds `pos`, `yaw`, `pitch`, `roll` and
    `fov`, plus an optional `attach` naming a layer.
  - The curves are named `cam.<id>.x|y|z|yaw|pitch|roll|fov`, plus `exposure.<id>`. The global `exposure` is the
    fallback.
  - A file with no `cameras` loads as one camera, `main`, and writes back unchanged.
- **The six cameras, in this order:**

  | Id | Attached to | Role |
  |---|---|---|
  | `orbit` | `planetbody` | telephoto opening, then follows the planet's flight (G2) |
  | `surface` | `planetbody` | low pass, then a hover at airliner height (G3) |
  | `trip` | `planetbody` | identical to `surface` until the split (after the star reveal and the lake), then turns away from the star and flies round the planet to rest in front of mouth B (G6) |
  | `hole` | `bh` | 10 M behind the hole, a few degrees above its disk, through the planet pass and into the star (G9) |
  | `wide` | `planetbody` | the planet in the foreground throughout; it looks at B until the pass, then swings round the planet to look at the star (G13) |
  | `swarm` | nothing (mouth B is keyframed and still) | Keystone station about 3 km above mouth B's throat (placeholder) |

- **CLI:**
  - `mograph film P.json --camera <id>`. An unknown id is an error that lists the ids. The default is the first camera,
    or `main`.
  - `mograph takes`, with `--from`, `--to`, `--fps`, `--size` and `--cameras a,b`, as in Task 4.
- **Auto-exposure:** the time constant is 1 s opening and 0.33 s closing. The camera opens no further than +6.5 EV.
- **Python:** standard library only, run as `python3 -I`.
- **Docs:** look up ffmpeg and ffprobe options with Context7 (`/websites/ffmpeg_ffmpeg-all`) before using an
  unfamiliar one.
- **Preview cost:**
  - Six takes of about 310 s at 15 fps come to about 27,200 frames, after `surface` and `trip` share their first
    ≈ 684.
  - The meter's probes add about 16,700 frames at 80×60.
  - At the first film's 3.5–7.3 s a frame (640×480, supersample 3), that is 27–56 h of the Mac's GPU. Task 8's dry run
    measures the real cost at supersample 1, and the controller may cut the meter to 1 fps.
  - Disk space: about 25 GB under the output folder.

## Review Focus

1. **A Mac reset in the middle of writing a frame.** It leaves a truncated PNG in a take's folder.
   - Expected: the next `takes` run renders that frame again. It never counts it as done, and never encodes it.
   - Pinned by Task 4's `IsComplete_OnlyWhenTheFileEndsWithIEND` and `Takes_ATruncatedFrame_IsRenderedAgain`.
2. **Re-running `takes` into an output folder made at another size, fps or supersample.**
   - Expected: a refusal that names both settings. Frames are never mixed.
   - Pinned by Task 4's `Takes_IntoAFolderOfAnotherSize_Refuses`.
3. **A mistyped, unknown or repeated camera id** in `--camera` or `--cameras`.
   - Expected: an error that lists the project's cameras, before anything renders.
   - Pinned by Task 4's `Film_UnknownCamera_ListsTheCameras` and `Takes_UnknownOrRepeatedCamera_IsRefusedFirst`.
4. **Old projects with no `cameras` and no `duration`.**
   - Expected: they load as camera `main`, render and film exactly as before, and save back unchanged.
   - Pinned by Task 2's `LegacyProject_IsOneCameraMain_AndRoundTrips`.
5. **The surface path over terrain that the planet plan's Task 5c changed.** The old path was cleared at 2.98 km against
   the old terrain.
   - Expected: at least 1 km of clearance everywhere the camera flies low.
   - Pinned by Task 5's `Surface_ClearsTheGroundByAKilometre`.

---

### Task 1: Throat clamps lifted (E4), the contract, the baseline

**Files:**
- Modify: `Mograph.Controls/Layers/Layers.cs:351-352` (`WormholeLayer.Params`, radius and length)
- Test: `Mograph.Tests/WormholeLayerTests.cs`
- Create: `/Users/john/mograph-dotnet/.superpowers/sdd/2026-12-20-film-takes-blocking/bin/contract.sh`
- Create: `/Users/john/mograph-dotnet/.superpowers/sdd/2026-12-20-film-takes-blocking/baseline-reds.txt`

**Interfaces:**
- Produces: a throat of any radius ≥ 0.1 and any length ≥ 0 reaches `WormholeLayer.State` and the simulation unclamped.
  The sliders' ranges are 0.1–200 and 0–500.

- [ ] **Step 1: Write the contract script.**

  Copy `/Users/john/mograph-dotnet/.superpowers/sdd/2026-12-19-halogen-planet/bin/contract.sh` and change it so that:
  - it `cd`s to `/Users/john/mograph-film-v2`;
  - `ART=${ART:-/private/tmp/claude-501/film-v2/art}`;
  - it drops the Julia step, keeping the same exclusion filter and the same `Mograph.AppTests` step;
  - its last line runs `python3 -I films/gargantua/test_meter_ae.py` when that file exists.

  Make it executable.

- [ ] **Step 2: Build and run the contract once on the untouched worktree.**

  Run:

  ```zsh
  caffeinate -i <contract.sh> 2>&1 | grep -v "_KEY\|TOKEN\|setenv\|SECRET\|PASSWORD" | tail -40
  ```

  Write the names of the red tests to `baseline-reds.txt`. If the build fails because `Directory.Build.props` is
  missing, stop and report.

- [ ] **Step 3: Write the failing tests** in `WormholeLayerTests`:

  ```csharp
  [Fact] public void Throat_AtFilmScale_IsNotClamped()
  //   P(w,"radius").Set(58.96); P(w,"length").Set(176.9);
  //   Assert.Equal(58.96, w.State(353.737).B, 9); Assert.Equal(176.9, w.State(353.737).L, 9);
  //   Assert.Equal(29.48, w.State(353.737).Rho0, 9);
  //   P(w,"radius").Set(0) still gives 0.1; P(w,"length").Set(-3) still gives 0
  [Fact] public void KeyedFilmScaleThroat_ReachesTheLayer()
  //   a HeadlessScene holding WormholeLayer.Default(origin); an anim with SyncLayer(w);
  //   layer.<id>.radius keyed 58.96 at 0 s and 1 s; layer.<id>.length keyed 0 at 0 s and 176.9 at 1 s;
  //   anim.Apply(1, scene) → w.Length == 176.9 (1e-9);
  //   Wormholes.BallAt([w.State(353.737)], new D3(25, 0, 0), 0) finds mouth A (inside a 29.48 ball; outside a clamped 10)
  ```

- [ ] **Step 4: Run them and watch them fail.**

  Run `dotnet test Mograph.Tests --artifacts-path "$ART" --filter "FullyQualifiedName~WormholeLayerTests"` (filtered).
  Expected: both fail, with 20 instead of 58.96 and 50 instead of 176.9.

- [ ] **Step 5: Lift the clamps.**
  - Radius: `Math.Max(.1, v)`, slider range .1–200.
  - Length: `Math.Max(0, v)`, slider range 0–500.

  `Params_RoundTrip_AndClamp` must still pass.

- [ ] **Step 6: Run `WormholeLayerTests` and see them pass. Then run the contract and compare it with the baseline.**

- [ ] **Step 7: Commit.**

  ```zsh
  git add Mograph.Controls/Layers/Layers.cs Mograph.Tests/WormholeLayerTests.cs
  git commit -m "E4: lift the throat clamps"
  ```

---

### Task 2: Named cameras, the telephoto floor, the film's end

**Files:**
- Modify: `Mograph.Controls/Animation/SceneAnimation.cs` (properties, `CameraAt`, `Apply`, `HasCameraKeys`,
  `KeyCamera`, `Write`, `ProbeState`)
- Modify: `Mograph.Controls/Project/ProjectFile.cs` (`Write`, `ReadCoreAsync`, `ProjectLoad`)
- Modify: `Mograph.Controls/Preview/KerrScene.cs` (`KerrMath.Interpolate` clamp, new `MinFov`)
- Modify: `Mograph.Cli/ProjectCommands.cs:221` (the `--fov` range)
- Modify: `Mograph.Cli/Session.cs:48` (save with the project's own end)
- Test: create `Mograph.Tests/NamedCameraTests.cs`; extend `Mograph.Tests/ProjectFileTests.cs`

**Interfaces:**

Produces:
- `KerrMath.MinFov = 0.1` (degrees).
  - Every fov clamp becomes [MinFov, 110]: `CameraAt`, `ProbeState`, `Interpolate` and the CLI's `--fov` check.
  - Code contradiction: the orbit camera needs a 0.375° vertical field, but the clamp was 10°.
- `AnimatedProperty.CameraId : string?`:
  - `"main"` on `cam.*`;
  - `<id>` on `cam.<id>.*` and `exposure.<id>`;
  - null otherwise, including the global `exposure`.
- `SceneAnimation`:

  | Member | Behaviour |
  |---|---|
  | `const string MainCamera = "main"` | |
  | `IReadOnlyList<string> CameraIds` | `["main"]` until a named camera exists; after that, the named ids in the order they were added |
  | `string ActiveCamera { get; set; }` | defaults to `CameraIds[0]`; setting an unknown id throws `ArgumentException`, whose message lists `CameraIds` |
  | `void AddCamera(string id, KerrCamera rest, string? attach = null)` | id must match `^[a-z][a-z0-9_-]*$` and be neither `main` nor a repeat, else `ArgumentException`; adds the 7 `cam.<id>.*` properties (`Set` null, yaw and roll as angles) and `exposure.<id>` (`Set` writes `Exposure`); the first named camera becomes active |
  | `KerrCamera RestOf(string id)` | the camera's `pos`/`yaw`/`pitch`/`roll`/`fov` from the file: the fallback for its unkeyed components |
  | `string? AttachedTo(string id)` | the layer the camera rides, or null |
  | `static string CameraCurveId(string camera, string component)` | `("main","x")` → `cam.x`; `("orbit","x")` → `cam.orbit.x`; `("main","exposure")` → `exposure`; `("orbit","exposure")` → `exposure.orbit` |
  | `KerrCamera CameraAt(string camera, double time, KerrCamera now)` | the existing `CameraAt(time, now)` becomes `CameraAt(ActiveCamera, time, now)`; unkeyed components fall back to `now` for `main` and to `RestOf(id)` for named cameras |
  | `double ExposureAt(string camera, double time, double now)` | `exposure.<camera>` if keyed, else `exposure` if keyed, else `now` |
  | `Func<string, KerrCamera, double, KerrCamera?>? Attach` | `(layerId, restPose, t)` gives the world pose, or null when that layer is not simulated; Task 3 sets it |

- How an attached camera is evaluated: `CameraAt` builds the keyed pose as a rest pose:
  - `Position` is the offset, in the body's axes;
  - `Yaw`, `Pitch` and `Roll` are relative to the body's axes;
  - pitch and fov are clamped.

  It returns `Attach(layer, rest, t)`. If that is null, or `Attach` is unset, it returns the rest pose unchanged.
- `HasCameraKeys` is true when the active camera has any keyed component or is attached.
- `KeyCamera` keys the active camera.
- `Apply`:
  - sets every keyed property whose `Set` is not null and whose `CameraId` is null;
  - then sets `Exposure` from `exposure.<active>` when that is keyed;
  - then sets the camera from `CameraAt(ActiveCamera, …)`.
- `Write` bakes its `frames` from the active camera.
- `ProjectLoad(string Summary, IReadOnlyList<string> Problems, string? MusicPath, double? End = null)`:
  - `End` is `animation.duration`, or null when it is absent.
  - `Session.Save` writes `Load.End ?? FilmClock.Duration`.
- `ProjectFile`:
  - **Read:** layers, then `cameras` (each one through `AddCamera`, in file order), then the animation. Curves name
    cameras that exist by then, so the curve reader no longer drops them.
  - A camera whose `attach` names no layer is added unattached, with the problem:
    `camera “<id>” is attached to “<layer>”, which the project has no layer for`.
  - **Write:** emits `cameras` only when named cameras exist, so legacy files are byte-for-byte unchanged apart from
    `saved`.

Steps:

- [ ] **Step 1: Write the failing tests.**

  ```csharp
  // NamedCameraTests
  [Fact] public void LegacyProject_IsOneCameraMain_AndRoundTrips()            // Review Focus 4
  //   each golden: Open → CameraIds == ["main"], ActiveCamera == "main", load.End == the file's animation.duration
  //   (null when the key is removed); writing it back gives JSON equal apart from "saved" and with no "cameras" key
  [Fact] public void NamedCameras_RoundTripThroughTheProjectFile()
  //   AddCamera("orbit", rest), AddCamera("hole", rest, attach: <golden mesh id>); keys on cam.orbit.x,
  //   cam.hole.z, exposure.orbit;
  //   write → read into a fresh scene and anim → write: the two writes are equal apart from "saved";
  //   CameraIds == ["orbit","hole"]; AttachedTo("hole") == <mesh id>; RestOf("orbit") == rest
  [Fact] public void CameraAt_FollowsTheActiveCamera_AndExposureFallsBack()
  //   orbit keyed x 10 → 20 over 2 s; surface keyed x 0; exposure keyed 1; exposure.orbit keyed 3;
  //   ActiveCamera = "orbit": Apply(1) → Camera.Position.X == 15, Exposure == 3;
  //   ActiveCamera = "surface": Apply(1) → X == 0, Exposure == 1
  [Fact] public void CameraAt_KeepsATelephotoField()
  //   cam.orbit.fov keyed 0.375 → CameraAt("orbit", 0, …).Fov == 0.375 (was clamped to 10)
  [Fact] public void BadCameraIds_AreRefused()
  //   AddCamera("main"), AddCamera("Orbit"), AddCamera("1a"), a repeated id → ArgumentException;
  //   ActiveCamera = "nope" → ArgumentException whose message contains every id
  [Fact] public void AttachedCamera_IsWhatTheAttachHookSays()
  //   AddCamera("hole", rest, "bh"); with Attach unset, CameraAt gives the rest pose;
  //   with Attach = (l, r, t) => r with { Position = r.Position + new Vec3(100, 0, 0) }, X grows by 100;
  //   HasCameraKeys is true with no keys at all
  [Fact] public void AttachedToAMissingLayer_IsAProblem_AndTheCameraIsUnattached()
  ```

- [ ] **Step 2: Run them and watch them fail.** The members do not exist yet.

- [ ] **Step 3: Implement the interfaces above.**

- [ ] **Step 4: Make `NamedCameraTests` and `ProjectFileTests` pass, then run the contract.**

  The goldens and `ReadThenWrite_GivesEqualJsonApartFromSaved` must stay green. The app builds unchanged: it still
  counts `Set is null` properties, and a legacy file holds exactly the same properties as before.

- [ ] **Step 5: Commit** (`git add` the files above): `"Named cameras in the project; fov floor 0.1°; the film's end"`.

---

### Task 3: Cameras that ride a body, through a wormhole

**Files:**
- Modify: `Mograph.Controls/Preview/Wormholes.cs` (`Rigid.Inverse`)
- Modify: `Mograph.Controls/Preview/Dynamics.cs` (`BodySample.Carry`, `Crossing`, `Crossings`, the `Record` and `At`
  interpolation guard)
- Modify: `Mograph.Controls/Preview/KerrScene.cs` (`KerrMath.FromBasis`)
- Modify: `Mograph.Controls/Preview/SceneSimulation.cs` (`BodyFrame`, `BodyAt`, `CameraOn`; the constructor sets
  `anim.Attach`; the dynamics rebuild is pulled out of `Apply` into a private `EnsureDynamics()` that both use)
- Test: create `Mograph.Tests/AttachedCameraTests.cs`; extend `Mograph.Tests/WormholeDynamicsTests.cs`

**Interfaces:**

Consumes, from Task 2: `SceneAnimation.Attach`, `AddCamera` and `CameraAt`.

Produces:
- `Rigid Rigid.Inverse()`.
- `BodySample(..., Rigid? Turn = null, Rigid? Carry = null)`. `Carry` is every crossing so far, composed, translation
  included: `_carry[i] = Rigid.Through(wh, side, xc).After(_carry[i])`, kept beside `_turn` at `Dynamics.cs:649`. It is
  null when the body has not crossed.
- `public readonly record struct Crossing(int Body, int Wormhole, int Side, double Time, D3 At, WormholeState Throat)`
  and `Dynamics.Crossings : IReadOnlyList<Crossing>`.
  - `Time` is in film seconds.
  - `At` is the point on the mid-throat sphere.
  - `Throat` is the wormhole's state at that moment.
- `KerrCamera KerrMath.FromBasis(Vec3 position, Vec3 forward, Vec3 up, double fov)`: the yaw, pitch and roll whose
  `Basis` gives that forward and up. It is the inverse of `Basis` away from the poles.
- `public readonly record struct BodyFrame(D3 X, D3 V, D3 Ex, D3 Ey, D3 Ez, Rigid? Carry, Crossing? Through)`:
  - X, V and the axes are in the chart the body started in, mapped back by `Carry.Inverse()`, so they are continuous
    through a crossing.
  - V is in units per film second.
  - The axes come from the body's `BodyState` (`Ez`, `Ex`, and `Ey = Ez × Ex`).
  - Where the body is drawn: `Carry?.Point(X) ?? X`.
- `BodyFrame? SceneSimulation.BodyAt(string layerId, double t)`: null when the layer is not in the motion.
- `KerrCamera? SceneSimulation.CameraOn(string layerId, KerrCamera rest, double t)`. The constructor sets
  `anim.Attach = CameraOn`.

The algorithm for `CameraOn`, which neither the signature nor the tests determine:
1. `f = BodyAt(layerId, t)`; return null if it is null.
2. The offset: `o = f.Ex·rest.X + f.Ey·rest.Y + f.Ez·rest.Z`.
3. Contract it along `β̂ = f.V/|f.V|`, with `γ` from `|f.V|/c`: `o' = o + (1/γ − 1)(o·β̂)β̂`.
4. `q = f.X + o'`. The forward and up vectors are `KerrMath.Basis(rest)` rewritten in the body's axes.
5. If `f.Through` is null, return `FromBasis(q, F, Up, rest.Fov)`.
6. Otherwise, find where the camera's own start-chart line `q + f.V·(s − t)` first meets the mid-throat sphere of mouth
   `Through.Side` (centre `Through.Throat.Mouth(side).C`, radius `Through.Throat.RhoIn`): take the earlier root `s_c`.
   - If there is no root, or `s_c > t`, the camera has not crossed yet: return the step 5 pose.
   - Otherwise:
     - `at = q + f.V·(s_c − t)`;
     - `K = Rigid.Through(Through.Throat, side, at)`, which is the map `Gravity.Track` will apply to the camera;
     - `Mp = K.Inverse().After(f.Carry)`;
     - return `FromBasis(Mp.Point(q), Mp.Vector(F), Mp.Vector(Up), rest.Fov)`.

Why step 6 is needed:
- `Track` carries the camera with K. The camera then lands at `f.Carry` applied to (q, F, Up): the body's own map. So
  the offset stays rigid in the body's frame.
- Without it, the camera and the body cross at different points of the throat and come out on lines that diverge.
  For the film, that is hundreds of units by the end of the hole take.
- The method assumes the offset holds steady over the second of the crossing, and the throat as the body met it.

Steps:

- [ ] **Step 1: Write the failing tests.**

  ```csharp
  // AttachedCameraTests
  [Fact] public void RigidInverse_UndoesTheMotion()
  //   a Rigid from Rigid.Through(WormholeMathTests.Worm(1, 0), 0, a point on A's sphere 30° off the axis):
  //   R.Inverse().After(R) is the identity within 1e-12; R.Inverse().Point(R.Point(p)) == p within 1e-12
  [Fact] public void FromBasis_IsTheInverseOfBasis()
  //   200 random poses with |pitch| ≤ 80: FromBasis(pos, Basis(c).F, Basis(c).Up, fov) gives the same F and Up within 1e-9
  [Fact] public void AttachedCamera_IsItsBodyPlusTheContractedOffset()
  //   HeadlessScene, LightSpeed 10; a free massless "ball" at (-5,0,0) moving at (2,0,0); a SceneSimulation;
  //   AddCamera("rider", rest = pos (-0.6, 0.2, 0), yaw 0, pitch 0, roll 0, fov 60, attach "ball");
  //   at t = 1: CameraAt equals ball.X + (-0.6/γ, 0.2, 0) within 1e-9, with γ = 1/√(1 − 0.04);
  //   forward == +x within 1e-9
  [Fact] public void AttachedCamera_KeepsItsOffset_AfterBothHaveCrossed()
  //   the same scene plus WormholeLayer.Default(origin), radius 1 (Rho0 0.5): the ball goes through on the axis, and the
  //   rider's line meets the sphere 23.6° off the axis;
  //   at t = 6: pl = Gravity.Track([], s => anim.CameraAt(s, scene.Camera).Position.ToVector3(), 6, 10, true, [w.State(10)]);
  //   carried = Vector3.Transform(path(6), pl.Carry);
  //   f = sim.BodyAt("ball", 6); drawn = f.Carry.Point(f.X);
  //   |carried − (drawn + f.Carry.Vector(o'))| < 0.01; the carried forward is within 0.01 rad of f.Carry.Vector(+x);
  //   the carried velocity (two Track calls 1/240 s apart) is within 1e-3·|V| of f.Carry.Vector(f.V)
  // WormholeDynamicsTests
  [Fact] public void CarryInverse_ContinuesTheIncomingLine()
  //   the OffAxis set-up ((-5,.2,.1) at (2,0,0), radius 1, length 0): Crossings has one entry;
  //   at its Time ± 1/240, Carry⁻¹(X) is continuous (jump ≤ 2·|V|/240 + 1e-6);
  //   the angle between Carry⁻¹(V) just after and V just before is < 1e-3
  ```

- [ ] **Step 2: Run them and watch them fail.** For the first run, use a `CameraOn` without step 6: the
  after-crossing test must fail by much more than 0.01, which shows that it tests the throat.

- [ ] **Step 3: Implement the interfaces and the algorithm above.**

  `Dynamics.At` already returns the nearer sample when `a.Turn != b.Turn`. That also covers `Carry`, which changes at
  the same sample.

- [ ] **Step 4: Run `AttachedCameraTests`, `WormholeDynamicsTests` and `CameraTrackTests` and see them pass. Then run
  the contract.**

- [ ] **Step 5: Commit:** `"Cameras that ride a body, with its frame kept through a wormhole"`.

---

### Task 4: Takes: `--camera`, timecoded sequences, `mograph takes`

**Files:**
- Modify: `Mograph.Cli/RenderCommands.cs`:
  - make the class `static partial`;
  - `SceneValued` gains `--camera`;
  - `SceneOptions` gains `string? Camera`;
  - `PrepareAsync` sets `s.Anim.ActiveCamera`;
  - `film --to` defaults to `s.Load.End ?? FilmClock.Duration`, resolved after the session opens.
- Create: `Mograph.Cli/RenderCommands.Takes.cs` (`RenderCommands.Takes`)
- Modify: `Mograph.Cli/Program.cs`: the `takes` command, its usage text, `--camera ID` on render and film, and `takes`
  in the unknown-command list.
- Modify: `Mograph.Controls/Preview/FilmEncoder.cs` (`SequenceArguments`, `EncodeSequence`)
- Create: `Mograph.Controls/Project/Takes.cs`
- Test: `Mograph.Tests/FilmEncoderTests.cs`, create `Mograph.Tests/TakesTests.cs`, `Mograph.Tests/CliTests.cs`

**Interfaces:**

Consumes, from Task 2: `ActiveCamera`, `CameraIds`, `CameraAt(camera, …)`, `ExposureAt` and `ProjectLoad.End`.

Produces:
- `static string FilmEncoder.SequenceArguments(string pattern, int startNumber, int frames, int fps, string timecode, string output, FilmCodec codec)`:

  ```
  -y -loglevel error -framerate {fps} -start_number {n} -i "{pattern}" -frames:v {frames} -timecode {tc} <codec part> "{output}"
  ```

  The codec part is exactly `FfmpegArguments`' string for that codec. Share it through a private helper.
- `static void FilmEncoder.EncodeSequence(string pattern, int startNumber, int frames, int fps, string timecode, string output, FilmCodec codec, string? ffmpeg = null)`:
  - it writes `<output>.partial<ext>`, then moves it into place;
  - on a non-zero exit it throws `IOException` with ffmpeg's stderr.
- `Mograph.Controls.Project.Takes`, a static class:

  | Member | Behaviour |
  |---|---|
  | `string FramePath(string outDir, string camera, int n)` | `<out>/<camera>/frames/{n:D6}.png` |
  | `bool IsComplete(string path)` | the file exists and ends with the PNG IEND chunk `00 00 00 00 49 45 4E 44 AE 42 60 82` |
  | `(int First, int End) FrameRange(double from, double to, int fps)` | `First = ⌈from·fps − 1e-9⌉`, `End = ⌈to·fps − 1e-9⌉` (exclusive); frame n is always film time n/fps, so chunks and re-runs line up |
  | `readonly record struct CameraState(KerrCamera Before, KerrCamera At, KerrCamera After, double Exposure)` | |
  | `CameraState StateOf(SceneAnimation a, IRenderScene s, string camera, double t)` | poses at `max(0, t − 1/240)`, t and `t + 1/240` (the renderer's velocity samples), and `ExposureAt` |
  | `int SharedThrough(SceneAnimation a, IRenderScene s, string c1, string c2, int fps, int end)` | the last frame n < end such that the two states are equal at every frame 0..n; −1 if they differ at frame 0 |
  | `sealed record TakesManifest(int Fps, int Width, int Height, int Supersample)` | `static TakesManifest? Read(string outDir)` and `void Write(string outDir)`; file `<out>/takes.json`, `"format": "mograph-takes/1"` |

The command, `static Task<int> RenderCommands.Takes(IReadOnlyList<string> words)`:

```
mograph takes PROJECT.json --out DIR [--cameras ID,ID] [--from S] [--to S] [--fps N] [--size WxH]
              [--supersample N] [--ffmpeg PATH] [--no-encode] [scene options]
```

- Defaults:

  | Option | Default |
  |---|---|
  | `--from` | 0 |
  | `--to` | `Load.End ?? FilmClock.Duration` |
  | `--fps` | `FilmClock.Fps` |
  | `--size` | 1920x1080 |
  | `--cameras` | every camera, in file order |

- Checks, before anything renders:
  - An unknown id is a `CliException`: `the project has no camera “x”; its cameras are: a, b, …`. The same message is
    used for `--camera`.
  - A repeated id is a `UsageException`.
  - A `takes.json` with other settings is a `CliException`:
    `DIR holds takes at 64×48, 10 fps, supersample 1; this run asks for 32×24, 10 fps, supersample 1: use another --out`.
- The loop goes frame by frame, and within each frame camera by camera, in list order. For frame n and camera c:
  - if `IsComplete(path)`, it is skipped;
  - else, if an earlier camera c′ in the list has `SharedThrough(c′, c) ≥ n` and its frame n is complete, it is copied
    (`.tmp`, then a move);
  - else it is rendered: `ActiveCamera = c`, then `FrameAsync`, `Downscale` when supersampled, `PngWriter.Encode`, and
    a `.tmp` file moved into place.

  Compute `SharedThrough` once per pair, at the start.
- Progress goes to stderr every 10 renders.
- Unless `--no-encode` is given:
  - every frame from `First` to `End − 1` must be complete. Otherwise it is a `CliException` naming the first missing
    frame;
  - each camera is then encoded to `<out>/<id>.mov` (ProRes) and `<out>/<id>.mp4` (H.264), with the timecode
    `Timecode.Format(First/(double)fps, fps)`.
- Stdout gets one line per camera: `{id}: {r} rendered, {u} reused, {d} on disk[; {id}.mov, {id}.mp4]`.

Steps:

- [ ] **Step 1: Write the failing tests.**

  ```csharp
  // FilmEncoderTests
  [Fact] public void SequenceArguments_AreATakeWithItsTimecode()
  //   Assert.Equal("-y -loglevel error -framerate 15 -start_number 30 -i \"f/%06d.png\" -frames:v 3 -timecode 00:00:02:00 -c:v prores_ks -profile:v 3 -vendor apl0 -pix_fmt yuv422p10le \"o.mov\"",
  //     FilmEncoder.SequenceArguments("f/%06d.png", 30, 3, 15, "00:00:02:00", "o.mov", FilmCodec.ProRes));
  //   and the H.264 variant ends with the libx264 part of FfmpegArguments
  [Fact] public void Sequence_BecomesATakeWithATimecodeTrack()   // returns early when ffmpeg is missing, as Frames_BecomeAFilm does
  //   three 64×48 PngWriter frames numbered 30–32 → .mov and .mp4;
  //   ffprobe -count_frames: nb_read_frames=3;
  //   ffprobe -show_entries stream_tags=timecode:format_tags=timecode prints a line with timecode=00:00:02:00, for both
  // TakesTests (no GPU)
  [Fact] public void FramePath_IsSixDigitsUnderTheCamera()
  [Fact] public void IsComplete_OnlyWhenTheFileEndsWithIEND()     // Review Focus 1
  //   a PngWriter frame → true; the same bytes cut by 1 and by half → false; a missing file → false
  [Fact] public void FrameRange_IsOnTheFilmClock()
  //   (2.0, 2.2, 15) → (30, 33); (0, 128.3, 15) → (0, 1925); (0.1, 0.3, 10) → (1, 3)
  [Fact] public void SharedThrough_StopsAtTheFirstDifference()
  //   two named cameras keyed identically (linear) at 0, 0.5 and 1.0 s, then x differs at 1.5 s
  //   → SharedThrough(…, 30, 60) == 29 (frame 30's t + 1/240 sample already differs)
  [Fact] public void Manifest_RoundTrips()
  // CliTests (GPU; 64×48; each project is golden "wormhole" plus cameras near, far and twin, where twin = near's keys)
  [Fact] public void Film_UnknownCamera_ListsTheCameras()          // Review Focus 3: exit 1, message as above
  [Fact] public void Render_ByCamera_IsThatCamerasView()
  //   --camera far differs from near (MaxDiff > 0.05); with no --camera the render equals --camera near
  [Fact] public void Takes_RenderEveryCamera_ShareResumeAndEncode()
  //   takes P --out D --from 0.1 --to 0.3 --fps 10 --size 64x48 → near/far/twin frames 000001 and 000002;
  //   stdout says "twin: 0 rendered, 2 reused"; six files: near.mov, near.mp4, …;
  //   ffprobe: 2 frames each, timecode=00:00:00:01;
  //   a second identical run → "0 rendered" for all three, and the frames' mtimes are unchanged
  [Fact] public void Takes_ATruncatedFrame_IsRenderedAgain()       // Review Focus 1
  //   after a --no-encode run, cut near/frames/000002.png to 100 bytes → re-run → it is complete again and the stdout
  //   for near says "1 rendered"
  [Fact] public void Takes_IntoAFolderOfAnotherSize_Refuses()      // Review Focus 2: exit 1, message names 64×48 and 32×24
  [Fact] public void Takes_UnknownOrRepeatedCamera_IsRefusedFirst() // Review Focus 3
  //   --cameras near,nope → exit 1 listing near, far, twin, and no D/near folder;
  //   --cameras near,near → exit 2
  ```

- [ ] **Step 2: Run them and watch them fail.** Wrap the CLI tests in `caffeinate -i`.

- [ ] **Step 3: Implement the encoder, then `Takes.cs`, then the CLI, as specified above.**

- [ ] **Step 4: Run `FilmEncoderTests`, `TakesTests` and `CliTests` and see them pass. Then run the contract.**

- [ ] **Step 5: Commit:** `"mograph takes: per-camera takes, resumable, shared frames, timecoded ProRes and H.264"`.

---

### Task 5: The v2 project, part 1: world, paths, timing, and the `orbit`, `surface` and `trip` cameras

**Files:**
- Create: `Mograph.Cli/PathsCommand.cs` and register `paths` in `Mograph.Cli/Program.cs`, with its usage text
- Create: `films/gargantua/make_v2.py`
- Generated, then committed: `films/gargantua/gargantua-v2.json` and `films/gargantua/paths.json`
- Create: `Mograph.Tests/Headless/Frustum.cs` (test helpers)
- Create: `Mograph.Tests/FilmV2ProjectTests.cs`
- Test: `Mograph.Tests/CliTests.cs` (`paths`)

**Interfaces:**

Consumes:
- from Task 1: the unclamped throat;
- from Task 2: `cameras`, `ProjectLoad.End` and `CameraAt(camera, …)`;
- from Task 3: `BodyAt` and `CameraOn` (the planet-attached cameras);
- from Task 4: `Takes.SharedThrough`.

Produces:
- `static int PathsCommand.Paths(IReadOnlyList<string> words)`:
  - usage: `mograph paths PROJECT.json --layers ID,ID --out FILE.json [--fps N] [--to S]`;
  - `--fps` defaults to 30, `--to` to `Load.End ?? FilmClock.Duration`;
  - it needs no Metal.
  - It writes `{"format":"mograph-paths/1","fps":30,"layers":{"<id>":{"t":[…],"x":[[…]…],"v":[[…]…],"crossed":null|s}}}`.
    Here `x` and `v` are where the body is drawn (`Carry` applied to `BodyAt`, double precision, units and units/s),
    and `crossed` is `Through.Time`.
  - A layer that is not simulated is a `CliException` that lists the simulated layers.
- `Frustum`, a static test helper:
  - `(double X, double Y, bool Front) Project(KerrCamera c, D3 p, double aspect)`: normalized frame coordinates, inside
    when |X|, |Y| ≤ 1;
  - `D3 Ray(KerrCamera c, int i, int j, int w, int h)`: a pinhole ray through pixel centres;
  - `bool HitsSphere(D3 origin, D3 dir, D3 centre, double r)`.
- A `"timeline"` object at the top of `gargantua-v2.json`, in film seconds; the engine ignores it:

  | Key | Meaning | Source |
  |---|---|---|
  | `split` | the trip leaves the low pass | generator |
  | `arrive` | the trip comes to rest | generator |
  | `enterA` | the hole reaches mouth A's mid-throat sphere | predicted, then measured |
  | `exit` | T_x | measured from `paths.json` |
  | `collapse` | the first key change of the throat radius | generator |
  | `pinch` | | generator |
  | `pass` | the hole's closest approach to the planet | measured from `paths.json` |
  | `star` | T_star, the hole's closest approach to the star's centre (or the moment it swallows the star) | measured from `paths.json` |
  | `end` | T_star + 60 | from `star` |

  `animation.duration` equals `end`.

**The generator, `make_v2.py`.** It starts from `/Users/john/Movies/Mograph/gargantua/full/make_full.py`.

Run it as `python3 -I films/gargantua/make_v2.py --mograph "$ART/bin/Mograph.Cli/debug/mograph.dll"`. Confirm the
dll's path with `ls` after the build. It runs three stages:
1. **World:** it writes the layers, the wormhole, the hole and the collapse keys, plus the predicted `timeline`.
2. **Paths and aim:** it runs
   `dotnet <dll> paths films/gargantua/gargantua-v2.json --layers planetbody,starbody,bh --fps 30 --to 340 --out films/gargantua/paths.json`.
   - It measures the miss at the star: take the relative position and velocity of the hole and the star when they
     are first 1,770 units (10 star radii) apart, and extrapolate them in a straight line. That gives the miss vector
     at closest approach.
   - It moves the star's initial position by minus that vector, rewrites the world, and runs `paths` again.
   - It stops when the miss is below 0.02 star radii (3.5 units), or after 5 runs. If it has not converged by then,
     it stops and prints the misses.
   - The planet pass does not change, because only the star moves: at most about 20 units out of 18,412.
3. **Cameras:** it reads `paths.json`, measures `exit`, `pass` and `star`, sets `end`, and writes the cameras, the
   exposure placeholders, the star placeholder keys and the full `timeline`.

Its header lists every change from `make_full.py`:
- **The port:** numpy is replaced by small vector helpers, catmull, interpolation by bisect, and unwrap.
- **Kept:** the units; the planet, star and mouth layers and the hole layer; `WAYPOINTS`; `ground_speed`; `altitude`;
  `PITCH_KEYS`; `S_DEPART = 248` km (the split); and the trip's `PHI_MAX = atanh(0.74)`, `RAMP = 2.5` and `HOLD = 1.5`.
- **Changed:**
  - **The bodies are free (G10, controller).**
    - `planetbody` is `"motion": "free"`, at rest.
    - `starbody` is `"motion": "free"`, with velocity −41.2 km/s · v̂ = −0.04861 units/s · v̂, where v̂ = nrm(ẑ × ŝ).
      In the planet's starting rest frame, the star moves at the orbital speed.
    - The hole still kicks both: the planet by about 11,000 km/s (2GM(1+β²)/(pv) at p = 0.5 Mkm), and the star by
      about 480 km/s.
  - **The route (John, 04:28):** B now lies beyond the planet from the star. It was 40° above the star, as seen from
    the departure point.
    - The axis is the line from B through the star's position at `star`. The planet sits `PASS_MKM = 0.5` Mkm
      (590 units) off that line, 3300 units from B.
    - The axis's sideways direction around the star line is a free choice. Take it in 5° steps, choosing the
      direction that puts B highest above the departure point's horizon. B must be at least +3°, so that the trip
      camera can see it. Print the angle.
    - The old rule, keeping the path at least 10 Mkm from the star, is gone: the hole now goes through the star.
    - If the measured p falls outside 0.45–0.55 Mkm, adjust `PASS_MKM` and say so.
  - **The star after the hole (placeholder).** Dynamics treats the star as a point:
    - its centre comes within a few M of the hole, which swallows it (`Dynamics.cs:748`) or flings it;
    - a swallowed body rides with the hole, so the star's 177-unit sphere would wrap the hole for the rest of the
      film.

    Plan 1 therefore keys `layer.star.brightness` from its value to 0, and `layer.star.radiusKm` from 150,000 down to
    the 10,000 floor, linearly over [`star`, `star` + 1 s]. The remaining 11.8-unit sphere lies inside the hole's
    shadow, which is about 17.6 units across. Plan 2 replaces this with the tearing and the re-formed disk.
  - **The hole is on the axis:** `hole0_f = (−MOUTH_X − MOUTH_R/2 − V_HOLE·T_enter, 0, 0)`, so it reaches A's sphere
    at `T_enter`. It was 10.6 units off the axis. An off-axis entry comes out turned by the throat's geodesics and the
    identification (`Wormholes.CrossVector`), which a standard-library generator cannot predict. On the axis it comes
    out along the axis.
  - **The trip turns away from the star and comes to rest.**
    - It still leaves the low pass at `S_DEPART`, over the frozen lake at 45.57 s, so the star reveal (25–30 s) and
      the lake (41.4–46.1 s) come first.
    - Its look turns from the star to B over `TRIP_TURN = 3` s after the split.
    - The flight no longer goes straight to B, because a straight line from the departure point towards the far
      side would graze the planet. The path is a quadratic Bézier: from the departure point, with its control point
      `TRIP_CLIMB = 3` planet radii above the departure point, to the rest point.
    - Speed along the path follows the old `trip_profile` (rapidity up to `PHI_MAX`, then down to 0), applied over
      the Bézier's arc length.
    - It holds at `TRIP_REST_F = (53.0, 2.0, 0.9)·S_F` in B's frame (`arrive`). The old drift is gone. The lateral
      (2.0, 0.9)·S_F makes the hole pass about 19 M from the camera.
  - **The calm:** `CALM = 3.0` and `SLIDE = 2.0`, so `T_enter = arrive + 5.0`.
  - **The collapse keys** keep the first film's offsets from the hole's entry: start `T_enter + 0.76`, waist
    `T_enter + 2.06` (radius 33.9, length 117.9), pinch `T_enter + 2.36` (radius 2.95, length 176.9).
  - **Exit, star and end:**
    - `exit` is the first `paths.json` sample at or after the hole's `crossed` time that lies outside B's ball
      (radius = keyed radius/2) and nearer B than A.
    - `star` is the time of the closest approach in the aim stage's extrapolation.
    - `end = star + 60`.
  - **Keys:** `KEY_RATE = 30` Hz, linear. A curve that holds still gets only its end keys.
- **The cameras in this task.** The offsets are in `planetbody`'s rest frame. The planet is unrotated, so its axes are
  the world's, and its origin is the planet's centre.
  - **`orbit`:**
    - **Distance and field:** 100,000 km (118 units) from the centre. The field is 0.5° wide, so the vertical fov is
      2·atan(0.75·tan 0.25°) = 0.375°.
    - **Position:** in the planet's frame the camera drifts at −41.2 km/s · v̂. Its line of sight ô is perpendicular
      to v̂, at 100° from ŝ (just on the night side).
    - **Opening:** the orientation holds still for 0–10 s, aimed so that:
      - frame 0 has no planet pixels;
      - the first limb point to enter is sunlit;
      - by 10 s the limb is about halfway across.

      The generator searches the aim with the same ray test the C# test uses.
    - **After the opening:** over 10–20 s the aim eases to the planet's centre and the fov to 6°, and it stays so to
      the end. Because the camera rides the planet, it follows its flight (about 30 planet radii per 10 s after the
      pass).
  - **`surface`:**
    - Up to `split`: the low pass from `make_full.py`, in planet-centred coordinates.
    - After it: ground speed eases from `ground_speed(S_DEPART)` to 0 over `HOVER_EASE = 20` s, along the track (and
      straight on past its end), at 19 km above the datum.
    - Framing: the look stays on the star and the horizon, and the fov eases from 45° to 70°. B lies behind, on the
      far side of the planet, so the surface camera does not frame it.
    - Planet-plan Task 8 will replace this path later.
    - If the clearance test fails, raise `altitude()` locally by the shortfall plus 1 km, never moving the waypoints,
      and note it in the header.
  - **`trip`:**
    - Up to `split`, its curves are `surface`'s keys, copied exactly.
    - After the split, its world path is the climbing Bézier flight described above. It looks at B and, from `exit` to
      `exit + 3` s, eases to look along the hole's direction of flight, which leads towards the planet and the star
      beyond.
    - The generator writes this world path as planet-frame offsets: `o = w + (γ−1)(w·β̂)β̂`, where w = world point −
      planet position, and the planet's position and velocity come from `paths.json`. So the trip rests in the world
      while it stays attached to the planet: it shares `surface`'s frames before the split, and it stays at rest in
      front of B after it.
- `"camera"` (the legacy object) is `surface` at t = 0.
- **Exposure placeholders:** +6.5 for `orbit` and `surface`; the first film's ramp for `trip`; −12.5 for `hole` and
  `swarm`; −6 for `wide`. Task 7's meter replaces them.
- **Printed:** every timeline beat; p; the star miss of each aim run; B's elevation from the departure point; the
  trip's top speed and its lowest clearance over the planet; the hole's pass distance from the trip camera; the
  planet's speed 10 s after the pass; the star's speed just before `star`.

Steps:

- [ ] **Step 1: Write the failing CLI test, then the `paths` command.**

  ```csharp
  [Fact] public void Paths_FollowTheSimulation()
  //   golden "falling": its first free mesh; paths --layers <id> --fps 10 --to 1 --out p.json → 11 samples;
  //   sample 5 equals sim.BodyAt(id, 0.5) (drawn position, velocity) within 1e-9;
  //   --layers nope → exit 1, listing <id>
  ```

  Run it and watch it fail, then implement `PathsCommand`. Run `CliTests~Paths` and see it pass.

- [ ] **Step 2: Write `make_v2.py`, run it, and read what it prints.** The predicted `enterA` and the measured
  `exit` should agree within 1/30 s, because L = 0 at the crossing, so mid-throat is the ball's surface.

- [ ] **Step 3: Write the failing geometry tests.**

  The helper `Open()` loads `films/gargantua/gargantua-v2.json`, found from the test file with `[CallerFilePath]` as
  `Golden.cs` does, and returns `(HeadlessScene, SceneAnimation, SceneSimulation, ProjectLoad, JsonNode root)`.
  Measured beats:
  - `Exit()` is `exit`, computed as defined above, but from `sim.BodyAt("bh", t)` at 240 Hz around `timeline.enterA`;
  - `EnterA()` is the earlier of: the first time the start-chart X is inside A's ball, and `Through.Time`.

  Planet and hole positions are the drawn positions, `f.Carry?.Point(f.X) ?? f.X`. Write
  `M = 3.39` and `R = 4.0000004`.

  ```csharp
  [Fact] public void ExitLine_PassesThePlanetAt0p3To1Mkm()
  //   min over t ∈ [Exit, end] at 30 Hz of |hole − planet| (both moving) ∈ [354, 1180] units;
  //   its time − Exit ∈ [22, 32] s; printed
  [Fact] public void ExitLine_GoesThroughTheStarsCore()
  //   rStar = the star layer's radiusKm / 847.5 (≈ 177 units; printed);
  //   at the first 30 Hz sample where |hole − star| < 10·rStar: the straight-line closest approach of the relative
  //   motion < 0.1·rStar (15,000 km); its time = timeline.star within 1/15 s;
  //   timeline.star − timeline.pass ∈ [130, 170] s; printed with the measured miss
  [Fact] public void MouthB_IsBeyondThePlanetFromTheStar()
  //   at t = 0: angle(B − planet, star − planet) > 160°
  [Fact] public void Planet_TakesTheHolesKick()
  //   |BodyAt("planetbody", pass + 10).V| · 847.5 ∈ [9,350, 12,650] km/s (11,000 ± 15%); printed with the star's final speed
  [Fact] public void Trip_RestsInFrontOfMouthB_ForThreeSecondsBeforeTheHoleEnters()
  //   for t ∈ [EnterA − 3, EnterA] at 30 Hz: |CameraAt("trip", t+1/240) − CameraAt("trip", t−1/240)|/(2/240) < 0.001·353.737;
  //   from arrive to end: |trip − B| > 2·Rho0
  [Fact] public void Trip_TheHolePassesItAt15To25M()
  //   min over [Exit, end] of |hole − trip| ∈ [15M, 25M]
  [Fact] public void End_IsSixtySecondsAfterTheStar()
  //   Assert.InRange(load.End!.Value, star + 60 − 1/15.0, star + 60 + 1/15.0), where star is the time measured in
  //   ExitLine_GoesThroughTheStarsCore, not the timeline value
  [Fact] public void Trip_SplitsAfterTheStarRevealAndTheLake()
  //   reveal = the first time the star's centre is above the surface camera's geometric horizon
  //   (elevation > −acos(R_local/|rest|)); reveal < split;
  //   lake: HalogenLakes.Of(HalogenPack.WorldOf(planet)) sampled under the ground track (Map.Level ≠ NoLake and
  //   Level ≥ terrain) is crossed at some time in [split − 6, split]. If the track crosses no lake at all, the failure
  //   message says "no lake under the low pass: planet-plan Task 8 owns the route" (the implementer reports it and
  //   does not re-route)
  [Fact] public void Trip_GoesRoundThePlanet_AndSeesB()
  //   after the split: |trip − planet| ≥ 4 + 50/847.5 units until the trip is 60 km up, then ≥ 4 + 1 units;
  //   B is inside the trip's frame from split + TRIP_TURN to arrive
  [Fact] public void Orbit_OpensOnBlack_TheLimbCreeps_ThenFollowsThePlanet()
  //   the orientation is constant over 0–10 s;
  //   creep = angle(planet − cam at 0, planet − cam at 10)·D/R ∈ [0.10, 0.14];
  //   at 0 s no 640×480 ray hits the sphere R + 25 km about the planet;
  //   the first ray to hit (searched at 0.1 s steps) lands where normal·ŝ > 0;
  //   at 10 s, 25–75% of a 64×48 ray grid hits;
  //   at every 1 s sample from 20 s to the end, the planet's whole disc is inside the frame
  [Fact] public void SurfaceAndTrip_AreOneTakeUntilTheSplit()
  //   Takes.SharedThrough(anim, scene, "surface", "trip", 15, frames to end) ∈ [split·15 − 1, split·15 + 1];
  //   |surface − trip| > 1 unit at split + 1 s
  [Fact] public void Surface_ClearsTheGroundByAKilometre()        // Review Focus 5
  //   surface over [0, end] and trip over [0, split], at 60 Hz while below 60 km:
  //   rest = uncontract(cam − planet, planet V); altitude = |rest|·847.5 − 3390;
  //   altitude − HalogenTerrain.HeightKm(HalogenPack.WorldOf(planet layer), rest.Normalized, 1e-5) ≥ 1 km;
  //   the minimum is printed with its time
  [Fact] public void Surface_StaysAtItsAltitudeAboveTheMovingPlanet()
  //   at every 1 s sample from split + 20 s to the end: the rest-frame altitude is 19 ± 0.1 km, while the planet's
  //   drawn position moves more than 300 units over the same span (asserted);
  //   speed relative to the planet < 0.01 units/s; the horizon and the star (until `star`) project inside the frame
  ```

- [ ] **Step 4: Run `FilmV2ProjectTests` and watch them fail.** Before the generator's camera stage exists, the project
  has no cameras. Then complete the generator until every test passes.
  - Tune only the constants named above, and record each value in the header.
  - Stop and report to the controller, with the printed numbers, when a test fails for an engine reason. A tuning
    reason is not a stop. The engine reasons are:
    - `Planet_TakesTheHolesKick` fails because Dynamics stalls, or the planet's look stays at the origin;
    - the aim stage does not converge because Dynamics flings the star before the hole arrives.

- [ ] **Step 5: Run the contract.**

- [ ] **Step 6: Commit** `make_v2.py`, both JSON files, the tests and the `paths` command:
  `"Gargantua v2 project: B beyond the planet, the hole through the star, orbit/surface/trip cameras"`.

---

### Task 6: The v2 project, part 2: the `hole`, `wide` and `swarm` cameras

**Files:**
- Modify: `films/gargantua/make_v2.py` (camera stage); regenerate and commit `films/gargantua/gargantua-v2.json`
- Test: `Mograph.Tests/FilmV2ProjectTests.cs`

**Interfaces:**

Consumes, from Task 5: `Open()`, `Exit()`, `EnterA()`, `Frustum`, `timeline` and `paths.json`. From Task 3:
`FrameRenderer.CompileAsync` and `FrameRenderer.Carried` (CPU only, as `RenderAsync` runs them before it draws).

Produces three cameras in the generator's camera stage:
- **`hole`:**
  - `attach: "bh"`. Its curves are constant.
  - The offset is `HOLE_CAM_M = 10` M behind the hole: along −v̂ projected onto the disk plane, then raised
    `HOLE_CAM_ELEV = 5`° towards the hole's +Ez.
    - The disk plane is perpendicular to the hole's Ez. The axes are R·x̂, R·ŷ, R·ẑ, with R = Rz·Ry·Rx from `bh`'s
      `rx`, `ry` and `rz`, as `euler_xyz` writes them. These are the axes `BodyAt` reports.
    - The offset is written in those axes.
  - The look is along v̂, also written in those axes. fov 60°.
- **`wide`:**
  - `attach: "planetbody"`, at `WIDE_DIST = 40` units from the planet's centre, with fov 65°.
  - B and the star lie on opposite sides of the planet, so no single pose holds both. The offset therefore swings
    round the planet:

    | When | Where the camera is | What it holds |
    |---|---|---|
    | 0 to `pass + 5` | on the star's side, raised 15° out of the B–star line, looking past the planet at B | the planet in the lower third, B and A beyond, the hole coming at the camera |
    | `pass + 5` to `pass + 35` | the offset turns 180° about the planet (smoothstep), in the plane of the offset and the axis; the look stays on the planet's limb | the planet |
    | to the end | on B's side, looking past the planet at the star | the planet in the lower third, the star beyond and clear of it, the hole receding into the star |

- **The `hole` camera flies into the star at `star`** (10 M behind, so about 0.27 s later). Flag for John: through
  the placeholder's fade, the renderer will draw its view from inside the star's sphere.
- **`swarm`** (the Keystone placeholder):
  - Unattached. Mouth B is keyframed and still.
  - **Station:** the direction n_s = cos 45°·x̂_f + sin 45°·ẑ_f, mapped by Q. That is 45° from the exit pole, towards
    the mouth's spin axis, where the frame dragging is weaker than at the equator.
  - **Position:** B + n_s·(Rho0 + Δρ), with Δρ set so that the proper height above the mid-throat sphere,
    (ρ − ρ₀) + (b²/4)(1/ρ₀ − 1/ρ), is `SWARM_KM = 3.0` km. Δρ ≈ 1.5 km = 0.00177 units.
  - **Framing:**

    | When | Look |
    |---|---|
    | The calm, to `enterA − 1` | tangent to the sphere towards the exit pole, pitched 10° down into the throat, up = n_s |
    | `enterA − 1` to `exit + 1` | eases to the hole's exit point (B + Rho0 along the axis) |
    | `collapse` to `pinch + 1` | B's centre |
    | Then to the end | eases to look along the axis towards the receding hole |

  - fov 60°.

Steps:

- [ ] **Step 1: Write the failing tests.**

  ```csharp
  [Fact] public void HoleCamera_RidesTenMBehind_AboveTheDisk()
  //   at 1 s samples over [0, EnterA − 1]: f = BodyAt("bh", t); w = CameraAt("hole", t).Position − f.X;
  //   uncontract along f.V; |rest| ∈ [9M, 11M];
  //   the elevation of rest above the plane ⟂ f.Ez ∈ [2°, 8°]; forward within 15° of f.V;
  //   at 1 s samples over [Exit + 1, Exit + 5]: await renderer.CompileAsync(scene, false, false) after Anim.Apply(t);
  //   FrameRenderer.Carried(scene).X − the hole's drawn position, uncontracted, ∈ [9M, 11M];
  //   the carried forward is within 15° of the drawn velocity
  [Fact] public void Wide_KeepsThePlanet_LooksAtB_ThenTurnsToTheStar()
  //   at every 1 s sample over [0, end]: the planet's centre is inside the 4:3 frame, in front;
  //   over [0, pass]: B and A are inside the frame, each more than (the planet's angular radius + 2°) from the
  //   planet's centre;
  //   over [star − 20, end]: the star's centre is inside the frame and, until `star`, more than the planet's angular
  //   radius + its own from the planet's centre (not covered)
  [Fact] public void Swarm_HoldsAPatchOfMouthBsThroat()
  //   at every 1 s sample over [0, collapse): proper height above B's mid-throat sphere ∈ [0.3, 5] km;
  //   ≥ 10% of a 64×48 ray grid meets the sphere (centre B, radius RhoIn(t));
  //   after CompileAsync, scene.Place.Superluminal is false (a static observer can hold station there)
  ```

- [ ] **Step 2: Run them and watch them fail.** The cameras do not exist yet.

- [ ] **Step 3: Add the three cameras to the generator, regenerate, and repeat until all of `FilmV2ProjectTests` passes.**

  If `Superluminal` is true at the station, move n_s nearer the spin axis in 5° steps and record the angle. Do not
  raise the height above 5 km.

- [ ] **Step 4: Run the contract.**

- [ ] **Step 5: Commit:** `"Gargantua v2: hole, wide and swarm cameras"`.

---

### Task 7: Per-camera auto-exposure, metered from the renderer

**Files:**
- Create: `films/gargantua/meter_ae.py`, ported from `/Users/john/Movies/Mograph/gargantua/full/meter_ae.py` (standard
  library only)
- Create: `films/gargantua/test_meter_ae.py`

**Interfaces:**

Consumes: `gargantua-v2.json` (`timeline.split`, the six cameras) and Task 4's `takes` output layout.

Produces:
- `python3 -I films/gargantua/meter_ae.py probes` writes `films/gargantua/meter/probe{14,1,-12}.json`.
  - Each is a copy of the project with `scene.exposure` and every `exposure` and `exposure.<id>` curve replaced by one
    constant key: 14, 1 or −12.
- `python3 -I films/gargantua/meter_ae.py meter ROOT` reads each `ROOT/probe{e}/<id>/frames/*.png`.
  - Each probe is decoded with `ffmpeg -v error -framerate 3 -start_number N -i …/%06d.png -f rawvideo -pix_fmt rgb48le -`
    into an `array('H')`.
  - It writes `exposure.<id>` keys (linear, at 15 fps) into `gargantua-v2.json`, and every intermediate to
    `films/gargantua/meter/ae.json`.
- Kept from the old meter:
  - `PROBES = (14, 1, -12)`;
  - `EXPO_MIN, EXPO_MAX = 17.27 − 30, 17.27 + 7`;
  - `TAU_OPEN, TAU_CLOSE = 1.0, 0.33`;
  - `KEY = 0.18`, `HL_FRAC = 0.005`, `HL_LEVEL = 4`, `CAP = 6.5`;
  - ACES and gamma inverted by a table; the most exposed unclipped probe (display value < 0.92) wins;
  - `target = clamp(min(e_hl, CAP))`.
- `METER_FROM`:
  - 0 for `orbit`, `hole`, `wide` and `swarm`;
  - `timeline.split` for `surface` and `trip`, which hold +6.5 before it. Their keys are therefore identical up to
    the split, so `takes` still shares those frames.
- Functions under test:
  - `aces(x)`, `aces_inv(y)`;
  - `merge(probe_pixels) -> luminance`;
  - `target(lums) -> ev`;
  - `lag(times, targets, start_ev, fps) -> [(t, ev)]`.

Steps:

- [ ] **Step 1: Write the failing tests.** Run them with `python3 -I films/gargantua/test_meter_ae.py`. The test loads
  `meter_ae.py` by its absolute path with `importlib.util.spec_from_file_location`, because `-I` leaves the script's
  folder off `sys.path`.

  ```python
  def test_aces_inverse_round_trips(self)          # 1e-4 ≤ x ≤ 100: |aces_inv(aces(x)) − x| ≤ 1e-6·max(1, x)
  def test_merge_takes_the_most_exposed_unclipped_probe(self)
  def test_lag_opens_in_one_second_and_closes_in_a_third(self)   # a +4 EV step: 63 ± 2 % after 1.0 s; a −4 EV step: 63 ± 2 % after 0.33 s
  def test_surface_and_trip_keys_agree_until_the_split(self)
  def test_probe_projects_hold_one_exposure(self)
  ```

- [ ] **Step 2: Watch them fail, implement `meter_ae.py`, and watch them pass.** Then run the contract, whose last line
  now runs these tests.

- [ ] **Step 3: Commit:** `"Per-camera auto-exposure meter (stdlib)"`.

---

### Task 8: The blocking pass (controller-scheduled GPU work)

The controller starts each GPU step after checking that no planet-plan GPU job is running. It splits steps 2 and 5
into chunks of at most about 10 minutes each.

**Files:**
- Output: everything goes under `~/Movies/Mograph/gargantua/v2-blocking/` (abbreviated `$OUT` below). About 25 GB
  is needed. Check `df -h ~` before step 2.
- Commit: `films/gargantua/gargantua-v2.json` with the metered keys, and `films/gargantua/meter/ae.json`.

**Interfaces:**

Consumes: every task above.

Produces six `.mov` (ProRes 422 HQ, with a timecode track) and six `.mp4` takes, plus six contact sheets:
`$OUT/{orbit,surface,trip,hole,wide,swarm}.{mov,mp4}` and `$OUT/<id>-contact.png`.

- [ ] **Step 1: Write the probe projects:** `python3 -I films/gargantua/meter_ae.py probes`.

- [ ] **Step 2: Render the probes in chunks.** For each e in 14, 1 and −12, run:

  ```zsh
  caffeinate -i dotnet "$ART/bin/Mograph.Cli/debug/mograph.dll" takes films/gargantua/meter/probe$e.json \
    --out "$OUT/meter/probe$e" --fps 3 --size 80x60 --no-encode --from A --to B
  ```

  A stop costs only the chunk that was running: re-run the same command.

- [ ] **Step 3: Meter, check and commit.**
  - Run `python3 -I films/gargantua/meter_ae.py meter "$OUT/meter"`.
  - Run `FilmV2ProjectTests`. It must stay green, because exposure moves no camera.
  - Commit: `"Metered exposure for the six takes"`.

- [ ] **Step 4: The dry run.** Render 2 s of every camera:

  ```zsh
  caffeinate -i … takes films/gargantua/gargantua-v2.json --out "$OUT/dry" --fps 15 --size 320x240 --to 2
  ```

  Expected:
  - six takes of 30 frames each;
  - ffprobe shows `nb_read_frames=30` and `timecode=00:00:00:00` for every `.mov` and `.mp4`;
  - `trip` reports `30 reused`;
  - `orbit`'s frame 0 is black.

  Report the per-frame cost from the stderr progress lines. The controller then picks the chunk length (default
  supersample 1).

- [ ] **Step 5: The full run, in chunks.**

  ```zsh
  caffeinate -i … takes films/gargantua/gargantua-v2.json --out "$OUT" --fps 15 --size 320x240 --no-encode --from X --to Y
  ```

  Work from 0 up to `end` in consecutive chunks. After a reset, re-run the same chunk.

- [ ] **Step 6: Encode.** Run the same command with no `--from`, `--to` or `--no-encode`. Expected: `0 rendered` for
  every camera, then the six `.mov` and six `.mp4`.

- [ ] **Step 7: Verify.** For each id:
  - ffprobe gives `nb_read_frames` = `⌈end·15⌉`, and a line `timecode=00:00:00:00`, for both files.
  - Make the contact sheet:

    ```zsh
    ffmpeg -v error -i "$OUT/<id>.mp4" -vf "fps=1/5,scale=160:120,tile=6x5" -frames:v 1 "$OUT/<id>-contact.png"
    ```

  - Look at every sheet with the Read tool, against the beats:

    | Take | Beats to see |
    |---|---|
    | `orbit` | black, then the limb creeping in by 10 s, then the planet followed through its flight |
    | `surface` | the low pass, the star reveal, the lake, the hover facing the star until the star fades |
    | `trip` | the split after the lake, the turn away from the star, the flight round the planet, the rest in front of B, the hole passing, the look after it |
    | `hole` | the disk below the camera, the throat, the exit, the planet's pass, the long run in to the star |
    | `wide` | the planet in the foreground; B until the pass, the swing, then the star until it fades |
    | `swarm` | the throat patch during the calm, the hole coming through, the collapse below |

    The star's fade at `star` is the Plan 1 placeholder. Report how it reads, not as a fault.

  Report what matches and what does not. The framing is John's to judge.

- [ ] **Step 8: Report to the controller.** Include the twelve paths, the frame counts, the measured cost per frame,
  the total GPU time, and the sheets.

---

### Task 6b: Profile the frame loop and make it fast (John, 05:55: "Add a profiling task before any renders take place")

Runs after Task 6, before Task 8's GPU pass and before Task 7's probes.

**Why.** A 320×240 frame costs ≥ 4 s end to end, although its GPU dispatch measures about 0.11 s. Task 8 is about 20,000 frames, so most of a frame's time is going somewhere other than drawing.

**Files:**
- whatever the profile implicates (expected: `FrameRenderer.cs`, `SceneSimulation.cs`, `Gravity.cs`, `Dynamics.cs`, `RenderCommands.Takes.cs`, `FilmEncoder.cs`);
- a new `Mograph.Tests/FrameCostTests.cs`.

**Interfaces.** Nothing new is consumed or produced. Every output must be pixel-identical, except where a ruling accepts a stated difference.

- [ ] **Step 1: Measure.**
  - Render 30 frames of `gargantua-v2.json` at 320×240 from `hole`, `surface` and `wide`, under `caffeinate -i`, with nothing else on the GPU.
  - Break each frame's wall time into:
    - project and simulation setup per frame;
    - the camera's three pose samples (`StateOf`: t − 1/240, t, t + 1/240);
    - `Gravity.Track` and the attach lookups;
    - shader compile or pipeline-state creation (once, or per frame?);
    - buffer uploads;
    - the GPU dispatch;
    - readback, `Downscale`, `PngWriter.Encode`, and the file write and move.
  - Use `Stopwatch` spans or `dotnet-trace` (Context7 for its usage). Write the table to the report.
- [ ] **Step 2: Rank** the spans and name the top three. For each, give the cause, read from the code: e.g. a simulation rebuilt per frame, `BodyAt` rebuilding its key string (a Task 3 minor), a pipeline recompiled per frame, a synchronous wait on the GPU, PNG encoding on the render thread.
- [ ] **Step 3: For each cause, a test that pins the cost, written first.** For example:
  - a counter showing the simulation is built once per take, not once per frame;
  - the pipeline compiled once per process;
  - `FrameCostTests.Takes_CostPerFrame_IsNearItsGpuTime`: 30 frames at 64×48 take less than (the measured GPU time + a stated overhead budget).

  Watch each test fail.
- [ ] **Step 4: Fix** each cause, without changing any output. The goldens and `CliTests` stay green, and a takes run's PNGs are byte-identical before and after on 10 sample frames.
- [ ] **Step 5: Re-measure** Step 1's table, and print the before and after per-frame time and the projected time for Task 8: 320×240, 10 fps, six cameras, the full film.
- [ ] **Step 6: Contract, then commit.**
  ```bash
  git commit -m "Frame loop: <the causes fixed>; <before> → <after> per 320x240 frame"
  ```

**Done when:** the per-frame time is within 2× of the GPU dispatch time plus encode, or the report names what remains and why it can't move without a design change.
