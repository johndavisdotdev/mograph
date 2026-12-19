# Headless rendering and project editing: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task by task.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A console app, `mograph`, that renders frames and films, runs solves, and edits projects with no window. It
runs on the same code as the app.

**Architecture:** The shared core lives in `Mograph.Controls`:
- `IRenderScene`, `HeadlessScene` and `FrameRenderer`;
- `SceneAnimation`, moved from the app;
- `ProjectFile`, `SceneSimulation` and `PngWriter`.

`KerrPreview` and `MainWindow` become thin UI layers over it. `Mograph.Cli` is a new console project over the same
core.

**Tech stack:** .NET 11, C#, Metal via the existing P/Invoke, xunit (`Mograph.Tests`), ffmpeg for films, and the Julia
solver dylib.

**Spec:** `docs/superpowers/specs/2026-12-18-headless-cli-design.md`. The map of today's coupling is in the ledger
directory as `coupling-map.md`; read it before Task 1.

## Global constraints

- **Never open, read, or modify `Directory.Build.props`.** It holds a licence key.
- **Filter tool output before it reaches the transcript:** `| grep -v "_KEY\|TOKEN\|setenv"`. Never keep build logs
  that print environment variables.
- **Do not commit.** The whole tree is uncommitted on `main` by design, and commits happen only when John asks. Each
  task's "commit" step is a ledger line instead.
- **Do not touch the Julia solver sources (`julia/`), `Relativity/JuliaSolver.cs` or `Relativity/SolvedSpacetime.cs`.**
  Another plan (stage 5) edits them in parallel. Call them; don't move or change them.
- **Build the solution through `Mograph.slnx`.** The stray root `mograph-dotnet.csproj` globs every `.cs` file, so
  never build it.
- **The app must keep working.** Its `--capture`, `--render-film` and `--bake-offline` flags keep their meaning. After
  each task, `dotnet build Mograph.slnx` is clean and `dotnet test Mograph.Tests` is green.
- **Wake the display before any app run:** `caffeinate -u -t 10 & sleep 3`, and run the app under `caffeinate -d -i`.
- **Exit codes:** the CLI exits 0 only on success. Usage errors exit 2, failures exit 1, with the reason on stderr.

## Review focus

1. **A project whose environment map is a PNG or JPG.** It renders the image headless, not the sky gradient (Task 2).
2. **A frame with wormholes, or at a time after keys and free fall have moved things.** It matches the app's capture;
   the motion and `Place` are carried, not stale (Tasks 3, 6, 8).
3. **A custom shader layer.** The CLI builds its shader before the first frame, so the layer is not silently missing
   (Task 3).
4. **A missing file, an unknown layer or parameter, a bad time, missing ffmpeg, or a missing solver library.** Each
   gives a nonzero exit and a sentence saying what is wrong (Task 7).
5. **`--solve` with `--numerical`.** The frame really uses the solved light, and the CLI fails if it does not, as
   `FilmRender` asserts today (Tasks 6, 7).

---

### Task 0: Golden frames from today's app

**Files:**
- Create: `Mograph.Tests/Headless/golden/{hole-disk,wormhole,falling}.json`, the three projects.
- Create: `Mograph.Tests/Headless/golden/*.png`, rendered by today's app.

**The three projects:**

| Project | Contents | Frame time |
|---|---|---|
| `hole-disk` | A `primitive:sphere` mesh with mass 1, scale 0.5 and spin 0.6; an accretion disk; a star field | t = 2 |
| `wormhole` | A `Default` wormhole layer; a star field | t = 1 |
| `falling` | Two massive spheres with free motion and a sideways start velocity | t = 3 |

Each project sets `"grid": false`.

- [ ] **Step 1: Write the projects.** Use the `mograph-project/2` format (the writer is `MainWindow.Layers.cs`
  `ProjectJson` and `WriteLayer`). Give each project camera keys and one exposure key, so animation is exercised.
- [ ] **Step 2: Capture each project with the app before any code change.**

  ```bash
  Mograph/bin/Debug/net11.0/Mograph P.json --capture P.png --at T --final --size 640x360 --no-grid
  ```

  Expected: three PNGs that aren't blank. Look at each one.
- [ ] **Step 3: Capture each project a second time.** Expected: byte-identical pixels. If they differ, ledger the
  run-to-run tolerance: it becomes this plan's comparison tolerance instead of 2/255.

### Task 1: `PngWriter` and the downscale

**Files:**
- Create: `Mograph.Controls/Imaging/PngWriter.cs`
- Test: `Mograph.Tests/PngWriterTests.cs`

**Produces:**
- `public static byte[] PngWriter.Encode(ReadOnlySpan<byte> bgra, int width, int height)`: an 8-bit RGBA PNG, filter
  0, `ZLibStream`, with CRCs.
- `public static byte[] PngWriter.Downscale(byte[] bgra, int w, int h, int factor)`: a box filter. `w` and `h` must
  be divisible by `factor`.

- [ ] **Step 1: Write the failing tests.**
  - A 7×5 gradient survives `Encode` then `TextureDecoder` decode exactly.
  - A 4×4 checker downscaled 2× gives a uniform 128 ± 1.
  - Downscaling a uniform image by 3 keeps it uniform.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run and watch them pass.**

### Task 2: Environment maps decode without Avalonia

**Files:**
- Modify: `Mograph.Controls/Preview/SceneCompiler.cs`, `LdrImage` (about lines 564-574)
- Test: `Mograph.Tests/BodyLookTests.cs` or a new test file

- [ ] **Step 1: Write the failing test.** Compile a stack holding a `LightLayer` HDRI whose `EnvironmentPath` is a 2×1
  PNG written by `PngWriter`, in a test process with no Avalonia platform. Assert that the scene's environment texels
  are that PNG's colours, not the gradient.
- [ ] **Step 2: Run and watch it fail.** Expected: today the `Bitmap` load throws inside the swallowed catch, so the
  gradient appears.
- [ ] **Step 3: Decode through `TextureDecoder.FromFile`.**
- [ ] **Step 4: Run and watch it pass.**

### Task 3: `IRenderScene`, `HeadlessScene` and `FrameRenderer`

**Files:**
- Create: `Mograph.Controls/Preview/IRenderScene.cs`, `HeadlessScene.cs`, `FrameRenderer.cs`
- Modify: `KerrPreview.cs`, so that its compile, uniforms, gravity settings and `Carried` call `FrameRenderer`
- Test: `Mograph.Tests/FrameRendererTests.cs`

**Produces:**
- `IRenderScene`. Its members are what `Uniforms`, `GravityFor`, `CompileAsync` and `Carried` read today:
  - `Camera`, `Time`, `Exposure`, `Grade`, `ShowGuides`, `LightSpeed` (clamped to [0.5, 1e6] on set);
  - `RenderNumerical`, `FieldResolution`, `Layers`, `Spacetime`, `Spin`;
  - `Place` and `Bodies` (settable);
  - the callbacks `CameraAt`, `TransformAt`, `JumpedBetween`, `WormholesThen`, `SolvedLight`, `Prepare`;
  - `SolvedHoldsWormholes`, `LightCamera`, `LightBodyIds`.
- `HeadlessScene : IRenderScene`, with plain properties.
- `FrameRenderer : IDisposable`:
  - `FrameRenderer()`, which owns one `SceneCompiler` and one `MetalKerrRenderer`;
  - `Task<(byte[] Bgra, int Width, int Height, string Summary)> RenderAsync(IRenderScene scene, FrameSettings settings)`.
- `record FrameSettings(int Width, int Height, bool Final, bool Numerical, int? Steps = null, bool? Guides = null)`.
- Inside `RenderAsync`:
  - The final settings are 1400 steps (doubled with wormholes) and `highQuality` true.
  - Solved light is fetched under today's conditions.
  - The shader is built synchronously when the custom source changed.
  - The IOSurface texture is read back as in `KerrPreview.Capture.cs` lines 92-100, with alpha forced to 255.
- `Summary` is today's `LastFinalRender` text, including "solved spacetime" when the solved light is used.
- `KerrPreview` implements `IRenderScene` and keeps its frame loop, input, status and `MetalBackend`.

- [ ] **Step 1: Write the failing tests.**
  - A `HeadlessScene` with a hole, disk and stars, built in code, renders 320×180 twice with identical bytes, with
    more than 10% of pixels non-black.
  - A `FrameSettings` of 64×36 gives exactly 64×36×4 bytes.
  - A custom-shader layer's colour appears in the first frame.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement, and route `KerrPreview` through it.**
- [ ] **Step 4: Run and watch them pass.** The app still runs: capture `hole-disk` with the app and compare it with
  its golden frame within tolerance.

### Task 4: `SceneAnimation` moves into the core

**Files:**
- Move: `Mograph/SceneAnimation.cs` to `Mograph.Controls/Animation/SceneAnimation.cs`. Its `Func<KerrPreview,…>`
  becomes `Func<IRenderScene,…>`.
- Move: `Timecode` out of `TimelineMath.cs`, into its own file.
- Move: `FilmProject.ReadCamera`, `Fps` and `Duration` into `Mograph.Controls/Animation/FilmClock.cs`. `FilmProject`
  forwards to them.
- Test: `Mograph.Tests/SceneAnimationTests.cs`

- [ ] **Step 1: Write the failing tests.** In a `HeadlessScene`, keyed camera position, exposure and a layer
  parameter apply at times between keys. `Write` then `Read` round-trips the keys.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run and watch them pass.** `MainWindow` compiles against the moved type.

### Task 5: `ProjectFile`

**Files:**
- Create: `Mograph.Controls/Project/ProjectFile.cs`
- Modify: `MainWindow.Layers.cs`. `ProjectJson` and `ReadProject` call it and keep the UI follow-ups (music,
  `CurvesChanged`, the inspector).
- Test: `Mograph.Tests/ProjectFileTests.cs`

**Produces:**
- `ProjectFile.Read(JsonNode root, IRenderScene scene, SceneAnimation anim) -> ProjectLoad`.
  - `record ProjectLoad(string Summary, IReadOnlyList<string> Problems, string? MusicPath)`.
  - It includes `MigrateBuiltInBlackHole` and the per-kind layer construction.
- `ProjectFile.Write(IRenderScene scene, SceneAnimation anim, string? musicPath, int fps, double duration) -> JsonObject`.
- `ProjectFile.IsProject(JsonNode)`.

- [ ] **Step 1: Write the failing tests.**
  - Each golden project reads headless with the right layer kinds, parameters, camera and keys, and no problems.
  - Reading then writing gives equal JSON, apart from `saved`.
  - A `mograph-project/1` file migrates to a mesh, a disk and stars.
  - An unknown layer kind is reported in `Problems` and does not throw.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run and watch them pass.** The app opens each golden project.

### Task 6: `SceneSimulation`

**Files:**
- Create: `Mograph.Controls/Preview/SceneSimulation.cs`, holding these, moved from `MainWindow.Dynamics.cs`:
  - `ApplyDynamics`, `BuildBodies`, `BuildWormholes`, `DynamicsKey`, `Shape`, `TranslationAt`, `TurnAt`;
  - the `_solved` / key bookkeeping;
  - `SolveSpacetime`'s core.
- Modify: `MainWindow.Dynamics.cs`, which keeps the status text, button, progress and tooltips, fed by `IProgress` and
  the result.
- Test: `Mograph.Tests/SceneSimulationTests.cs`

**Produces:**
- `SceneSimulation(IRenderScene scene, SceneAnimation anim)`;
- `void Apply(double t)`, which is `Prepare`;
- `double SolveSpan { get; set; }`;
- `Task<SolveResult> SolveAsync(SolveQuality q, IProgress<(double, string)>? progress, CancellationToken ct, string? loadFrom = null, string? saveTo = null)`.
  - `record SolveResult(bool Ok, string Message, ISolvedSpacetime? Solved)`.
- `bool SolvedCurrent`. It wires `scene.Prepare`, `SolvedLight`, `JumpedBetween`, `TransformAt` and `CameraAt`.
  `CameraAt` is never null, as `SetupGravity` makes it today.

- [ ] **Step 1: Write the failing tests.**
  - In the `falling` project, read headless, the two spheres move toward each other between t = 0 and t = 3.
  - A lone resting mass stays put.
  - Editing a mass makes `SolvedCurrent` false.
  - `SolveAsync` with a missing solver library returns `Ok = false` with a reason.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run and watch them pass.** The app's `falling` capture matches its golden frame.

### Task 7: `Mograph.Cli`

**Files:**
- Create: `Mograph.Cli/Mograph.Cli.csproj` (net11.0, Exe, `AssemblyName` mograph, referencing `Mograph.Controls`) and
  `Mograph.Cli/Program.cs`, plus command files as needed.
- Modify: `Mograph.slnx`; and `Mograph.Controls.csproj`, adding `InternalsVisibleTo Mograph.Cli`.
- Test: `Mograph.Tests/CliTests.cs`, which runs the built CLI as a process.

**Commands:**
- `mograph render P.json --out F.png [--at S] [--size WxH] [--supersample N] [--numerical] [--light-speed U] [--no-grid] [--solve draft|normal|high] [--solve-span S] [--solver julia|metal] [--load-solve F] [--save-solve F]`
- `mograph film P.json --out F.mp4|.mov [--from S] [--to S] [--fps N] [--size WxH] [--codec h264|prores]`, plus
  render's flags.
- `mograph solve P.json --quality draft|normal|high [--span S] --save F`
- `mograph project show P.json [--json]`
- `mograph project set P.json LAYER PARAM VALUE`
- `mograph project add-layer P.json KIND [--name N] [--param k=v]...`
- `mograph project remove-layer|hide|show P.json LAYER`
- `mograph project key P.json LAYER PARAM --at S --value V`
- `mograph project camera P.json [--pos x,y,z] [--yaw D] [--pitch D] [--roll D] [--fov D]`

**Behaviour:**
- `LAYER` is a name or an id.
- `project` commands write the file back through `ProjectFile.Write`. Add `--out` to write elsewhere.
- On non-macOS, `render` and `film` exit 1 with "rendering needs Metal (macOS); this host can edit projects and run
  solves".

- [ ] **Step 1: Write the failing tests.**
  - `render` of each golden project matches its golden PNG within tolerance.
  - `project set` then `project show --json` shows the new value.
  - `add-layer wormhole` then `render` succeeds.
  - Each Review Focus 4 case exits nonzero with a message naming the problem.
  - `film` of `hole-disk`, 0 to 0.2 s at 10 fps and 160×90, gives a file ffprobe reads as 2 or 3 frames. Skip this
    test when ffmpeg is missing.
- [ ] **Step 2: Run and watch them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run and watch them pass.**

### Task 8: The app on the core, end to end

- [ ] **Step 1: Capture the three golden projects with the app.** Compare each with its golden PNG within tolerance.
  Expected: all match.
- [ ] **Step 2: Run the full suite.** `dotnet test Mograph.Tests`: all green. Report any failure by name.
- [ ] **Step 3: Run a numerical frame, if the solver library is present.**
  - Render `falling` with `mograph render --solve draft --solver julia --numerical --at 1`.
  - Expected: the summary says "solved spacetime".
  - Time it, and ledger the time.

### Task 9: The Linux host

- [ ] **Step 1: Publish and copy.** `dotnet publish Mograph.Cli -r linux-x64 --self-contained false`, then copy the
  output to `dev@172.16.1.100:~/mograph/cli/`. Always pass `-o BatchMode=yes` to ssh.
- [ ] **Step 2: Run the project commands on the host.** Run `project show`, `set` and `key` on the golden projects
  there. Expected: they work, and `render` refuses with the macOS message.
- [ ] **Step 3: Report what `solve` on Linux would need.** That means building the solver library there with
  `julia/build.jl` (PackageCompiler, about 900 MB). **Do not run that build.** It once printed environment variables
  into its log. Ledger it as a follow-up for John to approve.
