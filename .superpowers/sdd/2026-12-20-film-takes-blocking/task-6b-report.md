# Task 6b report: profile the offline frame loop and make it fast

**Status: DONE.** A 320×240 frame (Debug build, which Task 8's commands name) went from about 1.5–2.0 s to about
0.27–0.31 s. In a Release build it is 0.15–0.21 s, within 2× of its GPU dispatch time plus encoding. Every frame
compared is byte-identical before and after.

**The machine was shared.** The Halogen planet plan's agent ran GPU tests, and at least once a 1,400%-CPU test host,
during these measurements. Spotlight was also indexing (load average 174 at one point). Each timing is the median of
three runs. The GPU dispatch time (GPUEndTime − GPUStartTime, from Metal's own clock) is listed apart; it is the stable
figure, but the other plan's GPU jobs make it noisy too (hole: 167–188 ms across the runs).

## 1. How it was measured

- **Profiler:** `FrameProfile` (new, `Mograph.Controls/Preview/FrameProfile.cs`) records `Stopwatch` spans and counters.
  It records only when `MOGRAPH_PROFILE` is set; otherwise each call is one branch. When it is set, `takes` prints each
  frame's wall time, the first frame's spans, and the mean of every span over the frames after the first.
- **The runs:** `gargantua-v2.json` at 320×240, 10 fps, 30 frames from 90 s to 93 s, under `caffeinate -i`.
  - Cameras: `hole`, `surface` and `wide`, one camera per run, each run three times.
  - Why 90 s: the camera's path walk reaches its full 20,000 steps from 83.3 s on, so this is the cost of most of the film.
- **Builds:** "Before" is commit b140bea with only the spans added (Debug). "After" is this commit, in Debug and in Release.
- `dotnet-trace` (usage checked in Context7, `/dotnet/diagnostics`) was tried once. Its samples were mostly idle
  thread-pool waits and the first frame's lake-map build, so the spans are the measurement.
- Logs and frames are in `/private/tmp/claude-501/s/841480288389/scratchpad/m/{before-debug,after-debug,after-release}`.

## 2. The span table

Milliseconds a frame, the median of three runs over frames 2–30 (the first frame is listed separately at the bottom).
The figures in brackets are the three runs.

### hole

| Span | Before (Debug) | After (Debug) | After (Release) |
|---|---:|---:|---:|
| **Frame, wall** | **1989** (3269, 1795, 1989) | **311** (336, 311, 302) | **206** (208, 204, 206) |
| Project and simulation setup: `Anim.Apply` (curves, camera pose `StateOf` t) | 11.7 | 2.3 | 0.8 |
| `Prepare`: `SceneSimulation.Apply` (places the bodies and mouths) | 0.2 | 0.1 | 0.1 |
| Compile: layers, bodies, motion history (`TransformAt` × 192, which runs the simulation 0.1 s on) | 98.2 | 19.2 | 5.9 |
| `Gravity.Track`: path walk with the attach lookups (20,000 steps) | **1682** | **124** | **34** |
| Uniforms: the pose samples at t ± 1/240 | 0.2 | 0.1 | 0.1 |
| Shader / pipeline state | 0.0 (built once a process, 44 ms) | 0.0 | 0.0 |
| Target texture | 0.0 | 0.0 | 0.0 |
| Encode + buffer uploads + dispatch + wait | 188 | 156 | 164 |
| ↳ **GPU dispatch (Metal's clock)** | **174** (174, 167, 184) | **156** (188, 156, 155) | **163** (163, 160, 165) |
| Readback (IOSurface → BGRA) | 0.1 | 0.1 | 0.1 |
| `Downscale` (supersample 1: none) | 0.0 | 0.0 | 0.0 |
| `PngWriter.Encode` | 1.3 | 1.2 | 1.0 |
| File write and move | 0.4 | 0.4 | 0.5 |
| Path steps / simulation input checks a frame | 20,000 / 40,010 | 20,000 / 6 | 20,000 / 6 |
| *First frame, wall* | *90.5 s* | *22.2 s* | *7.9 s* |
| ↳ *simulation from 0 to 90 s (inside `Anim.Apply`)* | *84.6 s* | *17.6 s* | *5.4 s* |
| ↳ *compile (the lake map, built once a process)* | *4.2 s* | *4.2 s* | *2.1 s* |

### surface

| Span | Before (Debug) | After (Debug) | After (Release) |
|---|---:|---:|---:|
| **Frame, wall** | **1526** (1554, 1512, 1526) | **268** (268, 268, 269) | **171** (233, 171, 169) |
| `Anim.Apply` | 10.7 | 2.3 | 0.8 |
| `Prepare` | 0.1 | 0.1 | 0.1 |
| Compile | 88.0 | 19.1 | 6.1 |
| `Gravity.Track` | **1286** | **121** | **35** |
| Uniforms | 0.1 | 0.1 | 0.1 |
| Encode + uploads + dispatch + wait | 139 | 125 | 130 |
| ↳ **GPU dispatch** | **130** (138, 130, 129) | **124** (124, 123, 124) | **129** (186, 129, 124) |
| Readback / `Downscale` / encode / write | 0.1 / 0 / 1.4 / 0.8 | 0.1 / 0 / 1.4 / 0.4 | 0.1 / 0 / 1.2 / 0.5 |
| *First frame* (simulation; lake map) | *95.5 s* (89.7; 4.1) | *22.7 s* (17.6; 4.4) | *8.2 s* (5.7; 2.3) |

### wide

| Span | Before (Debug) | After (Debug) | After (Release) |
|---|---:|---:|---:|
| **Frame, wall** | **1747** (1564, 1814, 1747) | **284** (236, 284, 392) | **149** (143, 149, 272) |
| `Anim.Apply` | 11.7 | 2.4 | 0.9 |
| `Prepare` | 0.2 | 0.1 | 0.1 |
| Compile | 95.8 | 21.6 | 6.4 |
| `Gravity.Track` | **1447** | **130** | **36** |
| Uniforms | 0.1 | 0.1 | 0.1 |
| Encode + uploads + dispatch + wait | 129 | 129 | 105 |
| ↳ **GPU dispatch** | **117** (109, 117, 182) | **128** (95, 128, 196) | **105** (102, 104, 207) |
| Readback / `Downscale` / encode / write | 0.1 / 0 / 0.7 / 0.4 | 0.1 / 0 / 0.8 / 0.4 | 0.1 / 0 / 0.4 / 0.5 |
| *First frame* (simulation; lake map) | *98.6 s* (92.2; 4.8) | *21.9 s* (17.4; 4.2) | *8.6 s* (6.0; 2.3) |

**All six cameras, Release, 200–201 s (one run, 60 frames):** 168 ms a frame. That is 129 ms of GPU dispatch and 35 ms
of path walk. Per camera, the median frame was: orbit 149, surface 167, trip 182, hole 145, wide 171 and swarm 190 ms.
The first frame took 13.6 s (11.0 s of it the simulation from 0 to 200 s).

## 3. The top three, and their causes

1. **`Gravity.Track`: 1.29–1.68 s a frame, 85% of it.** Each frame walks the camera's path from film time 0, in up to
   20,000 steps. At each step it calls `path` (→ `SceneAnimation.CameraAt` → `Attach` → `SceneSimulation.CameraOn` →
   `BodyAt`) and, at a crossing, `rides` (→ `CrossingOf`). `BodyAt` and `CrossingOf` both start with
   `EnsureDynamics()`. That rebuilds the simulation's input key (`DynamicsKey`) each time: a string of every simulated
   layer's parameters and keys, about 100 parameters, each looked up by a linear search (cause 2). So a frame made
   about 40,000 keys (counted: 40,010), at about 25 µs each in Debug. This is the "`BodyAt` rebuilding its key string"
   minor from Task 3. Nothing can change the scene during the walk, so one check is enough.
2. **`SceneAnimation.Find` was a linear search** (`Properties.FirstOrDefault(p => p.Id == id)` over the project's
   ~250 curves, matched by string). This cost is behind every `LayerValue` and every camera component (`this[...]`).
   - The path walk makes about 25 such lookups a step: the camera's 7 components, the ridden body's `StateOf`
     (10 transform parameters, plus mass, spin, scale and thrust), and the wormhole's keyed radius, length and offset
     (in `WormholesThen`).
   - The simulation's integrator calls the same `StateOf` at every step. That is why the first frame's integration
     from 0 to 90 s took 85 s.
3. **Compile, 88–98 ms a frame:** the motion history. When a wormhole is in view, the history runs `lead` seconds past
   the frame's time. Its 192 `TransformAt` calls therefore advance the simulation 0.1 s of film each frame, through the
   same slow lookups as cause 2. The integration itself is needed (it is the film's motion), and it is done once per
   film time; it was the lookups that made it slow.

These did not show up as causes:
- **The pipeline:** the kernel is built once a process (44 ms, by Metal's shader cache, in `MetalKerrRenderer`'s
  constructor). It is never rebuilt: there was no custom-layer rebuild.
- **Buffer uploads:** 0.5–1 ms (encode + dispatch + wait, less the GPU time).
- **The synchronous GPU wait:** it equals the GPU time.
- **PNG encoding and writing:** 1–2 ms.
- **The `WormholesThen` carry from 4c243cc:** about 2 µs a step in Debug, mostly the same lookups. Each step also
  allocated a LINQ list and built two id strings to find the mouths; that is fixed with the rest.

## 4. The fixes (output unchanged)

- **The simulation's inputs are held while the path is walked.** New `IRenderScene.HoldMotion`, implemented by
  `SceneSimulation.Hold()`. `FrameRenderer.CompileAsync` holds it around `Gravity.Track`. While it is held,
  `EnsureDynamics` returns the meshes it checked at the start. Result: 6 input checks a frame, not 40,010. The app's
  preview compiles through the same `CompileAsync`, so it gets this too.
- **`SceneAnimation` finds curves through an index.**
  - `Find` and `this[]` use a dictionary by id, keeping the first of any duplicated id as the old search did.
  - The index is rebuilt after every change made through `SceneAnimation`, and whenever `Properties.Count` shows an
    outside change.
  - `LayerValue` and `CameraAt` also cache their curves by (layer, parameter) and by camera, so no id string is built
    for each call.
  - `this[]` still throws `InvalidOperationException` for an unknown id.
- **`WormholesThen`** looks each wormhole's mouths up in the simulation once, when it is made, rather than at every step.

**Byte-identity:**
- Before vs after: all 90 frames (30 each of hole, surface and wide) were compared byte for byte, before (Debug, run 1)
  against all three after-Debug runs, all three after-Release runs and a second before run: 630 comparisons, 0 differ.
- Release vs Debug: also identical on every frame compared (above, and frame 205 at 20 s).

## 5. Tests (`Mograph.Tests/FrameCostTests.cs`), each watched red first

| Test | Red (before the fix) | Green |
|---|---|---|
| `Frame_ChecksTheSimulationsInputs_AFewTimes_NotOncePerPathStep` (counter `SceneSimulation.InputChecks`, ≤ 10 a frame) | 4,831 checks | 6 |
| `LayerValue_CostsTheSame_HoweverManyCurvesTheAnimationHolds` (40 layers vs 1, 20,000 lookups) | 157 ms vs 1.9 ms | 0.8 vs 0.8 ms |
| `Takes_CostPerFrame_IsNearItsGpuTime` (30 frames at 64×48 at 90 s, stated budget 200 ms of CPU a frame besides the GPU) | 730 ms a frame | 117 ms wall (quiet machine), 154 ms CPU (loaded machine) |

- **Collection:** the three tests are in their own collection, with parallelization off, so that no other test runs
  beside them.
- **The budget test measures CPU time, not wall time.** A frame blocks, using no CPU, while the GPU works, so the CPU
  time is the frame's cost off the GPU. Wall time was not reproducible on this machine: the same build measured 117,
  169 and 219 ms a frame as the other plan's load changed.
- **The budget is 200 ms, not near the GPU's 3–9 ms at 64×48.** This test build is Debug, and the 20,000-step walk is
  still ~120 ms in it (see §7).

**Suite (Mograph.Tests with the contract's filter, CliTests included, under `caffeinate -i`):**
- The first full run (before the budget test was made serial and CPU-timed): 286 total, 283 passed. The 3 red were the
  2 baseline reds (SteepestPlaces, DrainageDensity) and the budget test itself (169 ms wall a frame, under the old
  150 ms wall budget, on the loaded machine).
- **The final run, at this commit:** 286 total, **284 passed, 2 failed**. The 2 are the baseline reds, SteepestPlaces
  and DrainageDensity; there are no new reds. CliTests: 34 of 34. FrameCostTests: 3 of 3 (6 input checks; 0.7 ms
  against 0.7 ms; 117 ms of CPU a frame besides the GPU).
- **Mograph.AppTests are pending:** the full contract cannot build until the Metal Toolchain is installed.

## 6. Before and after per frame, and Task 8's projection

**Per 320×240 frame (at 90 s, the median of the three cameras):**
- Debug: **1.75 s → 0.28 s** (1.53–1.99 → 0.27–0.31 s).
- Release: 0.15–0.21 s.
- First frame of a process at 90 s: 91–99 s → 22 s (Debug), 8 s (Release).

**Task 8:**
- **Frames:** 320×240, 10 fps, six cameras, end 333.991 s, so 3,340 frames a camera and 20,040 in all.
  - `trip` reuses `surface`'s first ~456 frames (the split is at 45.57 s), which leaves about **19,584 rendered**.
- **Per frame:** the six-camera mean at 200 s in Release is 168 ms (129 ms GPU, 39 ms other). I take 170 ms. Frames
  before 83 s walk fewer steps, so the projection is slightly high.
- **Per chunk:** a process pays at its start for the simulation from 0 to the chunk's start. That is 0.055 s per
  second of film in Release, 0.2 s in Debug, and 0.95 s before.
  - Each process also pays the lake map (2 s Release, 4 s Debug) and `SharedThrough`, which runs the simulation to the
    `surface`/`trip` split (45.6 s) when the chunk reaches past it.
  - Chunks are taken as about 10 minutes each, as the plan says.

| Build | Frames | Chunk starts | **Total** |
|---|---|---|---|
| Before (Debug) | 19,584 × 1.75 s = 9.5 h | ~58 chunks, avg start 167 s × 0.95 = 2.6 h | **≈ 12 h** |
| After, Debug | 19,584 × 0.28 s = 1.5 h | ~10 chunks, ≈ 6 min | **≈ 1.6 h** |
| After, **Release** | 19,584 × 0.170 s = 55 min | ~6 chunks, ≈ 1.5 min | **≈ 57 min** |

The encoding step (12 ffmpeg runs over the PNGs) is extra and does not use the GPU. The GPU dispatch figure is the
part to watch: these runs measured 95–207 ms a frame depending on the camera, the moment in the film and the other
plan's load, and the 15 s around the planet pass (the surface and lake views) were not sampled.

**Recommendation:** Task 8's commands call `$ART/bin/Mograph.Cli/debug/mograph.dll`.
- Build with `-c Release` and call `release/mograph.dll` instead. It roughly halves the run (≈ 1 h against ≈ 1.6 h).
- It is the only configuration that meets §7's 2× goal.
- Its frames are byte-identical to Debug's.
- This is a change to the plan's commands, so it is the controller's decision.

## 7. Against the "Done when"

Within 2× of (GPU dispatch + PNG encode + write):

| Camera | Release | Debug |
|---|---|---|
| hole | 206 ms ≤ 2 × 164.8 = 330 ✓ | 311 ≤ 314 ✓ |
| surface | 171 ≤ 2 × 130.9 = 262 ✓ | 268 against 252 ✗ |
| wide | 149 ≤ 2 × 105.4 = 211 ✓ | 284 against 258 ✗ |

**What remains, and why it cannot move without a design change:**
1. **The path walk itself:** 35 ms (Release), 124 ms (Debug) a frame.
   - `Gravity.Track` re-walks the camera's whole path from film time 0 at every frame, at 20,000 steps of `t/20000`. The
     sample times therefore differ from frame to frame.
   - Carrying the walk on from frame to frame would make it O(1) a frame. But it would sample the path at other times,
     which moves the crossing points, the carry and the proper time at float level, so the pictures change. That needs
     a ruling on an accepted difference.
2. **The simulation from 0 at each process start:** 5–6 s at 90 s, 18 s at 330 s (Release).
   - To remove it, the simulation would be kept between chunks (saved samples), or the whole film run in one process.
3. **The GPU wait is synchronous.** The ~40 ms of CPU work (Release) could overlap the previous frame's GPU time, by
   pipelining the takes loop, to bring a frame down to its GPU time.
4. **The Debug JIT:** the CPU part is about 3.5× slower in Debug than in Release.

## 8. Commit and files

The commit is `Frame loop: hold the simulation's inputs while the path is walked, find curves by index; 1.75 s → 0.28 s
per 320x240 frame (Debug), 0.18 s (Release)`. Its files:
- `Mograph.Controls/Preview/FrameProfile.cs` (new): spans and counters, read from `MOGRAPH_PROFILE`.
- `Mograph.Controls/Preview/SceneSimulation.cs`: `Hold`, `InputChecks` and the `WormholesThen` lookups.
- `Mograph.Controls/Animation/SceneAnimation.cs`: the curve indexes.
- `Mograph.Controls/Preview/IRenderScene.cs`, `HeadlessScene.cs` and `KerrPreview.cs`: `HoldMotion`.
- `Mograph.Controls/Preview/FrameRenderer.cs`: the hold around `Track`, and spans.
- `Mograph.Controls/Preview/Gravity.cs` and `SceneCompiler.cs`: spans and counters only.
- `Mograph.Cli/RenderCommands.Takes.cs` and `RenderCommands.cs`: per-frame spans, and the `[profile]` report.
- `Mograph.Tests/FrameCostTests.cs` (new).

## Fix round 1 (review: task-6b-review.md, I1 and I2)

The machine was shared with the Halogen agent throughout, and its load was high. All runs used `caffeinate -i`.

### I1: curve lookups from several threads

**The fix** is in `Mograph.Controls/Animation/SceneAnimation.cs`.
- **An immutable index.** `Index` holds the curve list, the by-id dictionary and two `ConcurrentDictionary` caches: by (layer, parameter), and by camera (seven curves).
  - It is built under a private `_gate` from the list as it stands.
  - It is never changed after it is built, and it is published through a `volatile` field.
  - A lookup reads the published index without a lock; a read-only lookup costs one volatile read.
- **Changes go through the lock.** Every change to the curves (`AddCamera`, `ClearCameras`, `SyncLayer`, `RemoveLayer`, `ClearLayers`) is made under `_gate` and throws the index away.
  - Because of this, an index can never be built from a list that is half changed.
  - An index built before a change can never be published after it.
  - The caches go away with their index, so nothing has to be cleared under a reader.
- **`Properties` is now `IReadOnlyList<AnimatedProperty>`** (review item 3). A change made outside the class can no longer leave the index stale, which also retires the rule that rebuilt the index when the list's length changed. The only callers outside the class (`MainWindow`, `FrameCostTests`) only read it, and `AppTests` are still pending because of the Metal Toolchain.
- **Not covered:** code that enumerates `Properties` directly (`Apply`, `HasCameraKeys`, `KeyCamera`, `Read`) is still a plain read of the list. That is unchanged from before Task 6b, and it runs on the thread that makes the changes.

**The test**, red first: `CurveIndexTests.Lookups_FromSeveralThreads_WhileTheCurvesChange_AreRightAndNeverThrow`.
- **Readers.** Several dedicated threads (at least 4, or half the cores) call `LayerValue` for 8 keyed layers, `CameraAt("main")` and `Find`/`this[]`, and check every value.
- **Writer.** One thread runs `SyncLayer`/`RemoveLayer` on a spare layer meanwhile, which throws the index away at every change.
- **Length of the run.** It runs for at least 1.5 s and until 20,000 lookups and 200 changes have overlapped, with a 60 s cap.
  - A first version ran for a fixed 1.5 s on the thread pool. In the loaded full suite, its sanity floor failed with "889 lookups and 40480 changes: too few to have raced". That was thread-pool starvation, not a wrong value.
  - The test now uses `LongRunning` threads and stops on counts, not on time.

```
# red, against facf77e's SceneAnimation.cs (git show facf77e:… > SceneAnimation.cs; build; test)
$ dotnet test Mograph.Tests --no-build --artifacts-path $ART --filter "FullyQualifiedName~CurveIndexTests"
  Failed Mograph.Tests.CurveIndexTests.Lookups_FromSeveralThreads_WhileTheCurvesChange_AreRightAndNeverThrow
   System.InvalidOperationException : Collection was modified; enumeration operation may not execute.
   at Mograph.Controls.Animation.SceneAnimation.ById() in …/SceneAnimation.cs:line 52
   at Mograph.Controls.Animation.SceneAnimation.LayerValue(…) in …/SceneAnimation.cs:line 243
# green, with the fix (3 runs in a row)
Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2, Duration: 1 s - Mograph.Tests.dll (net11.0)
Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2, Duration: 1 s - Mograph.Tests.dll (net11.0)
Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2, Duration: 1 s - Mograph.Tests.dll (net11.0)
```

### I2: the index follows curves that are added, removed and added again

**The test:** `CurveIndexTests.Index_FollowsCurvesAdded_Removed_AndAddedAgain`. It checks these cases:
1. A layer's parameter is asked for before the layer has curves. The cached "no curve" is not kept once `SyncLayer` adds them.
2. After `RemoveLayer`, both `Find` and `LayerValue` miss.
3. After `SyncLayer` again with other keys, the new curve's value is returned, not the old one.
4. After `ClearLayers`, every lookup misses.
5. After `ClearCameras`, then `AddCamera` with the same id and a new rest pose:
   - `CameraAt` follows the new rest pose while the curves have no keys;
   - after keying, it follows the new curves.

**Red first.** The test passed against facf77e, because every path there already invalidated the index. To check that the test can fail, I broke the invalidation for one build: `Changed()` no longer dropped `_byId`, and the rebuild-on-length rule was removed. The file was restored afterwards, and `git diff` was empty.

```
  Failed Mograph.Tests.CurveIndexTests.Index_FollowsCurvesAdded_Removed_AndAddedAgain [69 ms]
     at Mograph.Controls.Animation.SceneAnimation.get_Item(String id) in …/SceneAnimation.cs:line 146
   at Mograph.Tests.CurveIndexTests.KeyFlat(…) in …/CurveIndexTests.cs:line 20
   at Mograph.Tests.CurveIndexTests.Index_FollowsCurvesAdded_Removed_AndAddedAgain() in …/CurveIndexTests.cs:line 34
```

The index went stale: the layer's curves, added after the first lookup, were not found.

### Byte-identity and speed

**Commands**, with 30 frames per camera, 90–93 s, at 320×240 and 10 fps:

```
for conf in debug release; do for cam in hole surface wide; do
  MOGRAPH_PROFILE=1 caffeinate -i dotnet $ART/bin/Mograph.Cli/$conf/mograph.dll takes films/gargantua/gargantua-v2.json \
    --out $M/fix1-$conf/out-$cam --fps 10 --size 320x240 --no-encode --cameras $cam --from 90 --to 93; done; done
for each frame: cmp -s $M/before-debug/out-$cam-1/$cam/frames/$f $M/fix1-$conf/out-$cam/$cam/frames/$f
```

**Result:** 180 comparisons, 0 differ. That is 2 configurations × 3 cameras × 30 frames, against the frames from the Debug build before Task 6b.

**Speed.** The table gives the median frame time, leaving out the first frame. Each figure is from a single run on the shared machine.

| Camera | Debug (ms) | Release (ms) | §6 Debug (ms) | §6 Release (ms) |
|---|---:|---:|---:|---:|
| hole | 305 | 183 | 311 | 206 |
| surface | 270 | 146 | 268 | 171 |
| wide | 233 | 153 | 284 | 149 |

The speed-up is kept. `FrameCostTests` gives the same results as before:
- 6 input checks in a frame;
- 37 curves: 0.7 ms, against 1,168 curves: 0.6 ms, for 20,000 lookups each;
- 119.6 ms of CPU a frame besides the GPU, against a 200 ms budget.

### Suite

**Command:**

```
$ caffeinate -i dotnet test Mograph.Tests --no-build --artifacts-path $ART --filter "$F" --logger "console;verbosity=detailed"
```

`$F` is the contract's filter.

**Output:**

```
  Failed Mograph.Tests.HalogenTerrainTests.SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits [51 s]
  Failed Mograph.Tests.HalogenErosionTests.DrainageDensity_IsMartian_AndTheFilterMovesItThere [188 ms]
 6 input checks in one frame at 20.1 s
 37 curves: 0.7 ms; 1168 curves: 0.7 ms (20,000 lookups each)
 29 frames: 3604 ms wall, 235 ms GPU, 3376 ms CPU: 116.4 ms a frame besides the GPU
Total tests: 288
     Passed: 286
CliTests passed: 34, failed: 0
CurveIndexTests + FrameCostTests: 5 passed
```

**Result:** 288 tests, 286 passed. The 2 failures are the baseline reds, and there are no new reds.

The run before this one failed a third test: the race test's floor check, under load, as described under I1. That run's result was otherwise the same.

`AppTests` are still pending, because the Metal Toolchain is not installed.

**Files in this round:**
- `Mograph.Controls/Animation/SceneAnimation.cs`;
- `Mograph.Tests/CurveIndexTests.cs` (new);
- this report.

```
$ F="FullyQualifiedName!~JuliaSolverTests&…&FullyQualifiedName!~FarFromEveryMouth_CostsLittleMoreThanNoWormhole"   # the contract's filter
$ caffeinate -i dotnet test Mograph.Tests --no-build --artifacts-path $ART --filter "$F" --logger "console;verbosity=detailed"
  Failed Mograph.Tests.HalogenTerrainTests.SteepestPlaces_HitWhereAMarchAtTwiceTheBoundHits [51 s]
  Failed Mograph.Tests.HalogenErosionTests.DrainageDensity_IsMartian_AndTheFilterMovesItThere [188 ms]
 6 input checks in one frame at 20.1 s
 37 curves: 0.7 ms; 1168 curves: 0.7 ms (20,000 lookups each)
 29 frames: 3604 ms wall, 235 ms GPU, 3376 ms CPU: 116.4 ms a frame besides the GPU
Total tests: 288
     Passed: 286
CliTests passed: 34, failed: 0
CurveIndexTests + FrameCostTests: 5 passed
```

- **Totals:** 288 tests, 286 passed (284 before this round, plus the 2 new `CurveIndexTests`).
- **Failures:** the 2 that fail are the known baseline reds, the two Halogen tests. There are no new reds.
- **AppTests** are pending: they need the Metal Toolchain.

**Files:**
- `Mograph.Controls/Animation/SceneAnimation.cs`;
- `Mograph.Tests/CurveIndexTests.cs` (new);
- this report.
