# Solved tier, stage 1: refinement boxes — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The field-equation solver puts resolution where each body is, with nested boxes that follow it, instead of one box whose uniform core must span every body.

**Architecture:** Level 0 stays today's stretched cube. Every massive body ("centre") gets a tower of uniform cubes, each half its parent's spacing; same-level boxes that overlap become one cube. All levels take the same time step. At every Runge–Kutta stage: covered parent nodes are overwritten from the child, child edge nodes are interpolated from the parent, then right-hand sides are evaluated. One kernel (`transfer`) does all grid-to-grid copying from per-axis tables computed on the CPU.

**Tech Stack:** C# (.NET 11), Metal compute (`NR.metal` through `MetalCompute`), xUnit (`Mograph.Tests`, Metal runs headless in tests).

**Spec:** `docs/superpowers/specs/2026-12-12-wormholes-solved-tier-design.md` (stage 1 of its Stages).

## Global Constraints

- Do not touch `Directory.Build.props`. No commits (John has not asked); the ledger records progress.
- Single precision on the GPU.
- With one grid and no refinement the solver must give what it gives today (Task 1's golden test guards this for every later task).
- Every new path is exercised by a test that fails first.
- Units: geometric (G = c = 1) inside the solver; film seconds × light speed outside, as today.

## Review Focus

- A box that reaches level 0's stretched region or its outer edge: must be refused at layout time (level 0's core is sized to contain every level-1 box), never interpolated from Sommerfeld nodes.
- Two centres approaching (boxes merge) and separating (split) while the solve runs: state must carry over; no node may be left unfilled (a NaN anywhere stops the solve with the existing "became unstable" event).
- A body leaving the region its tower can follow (ejected star): the tower stops at level 0's core edge; the solve continues at level 0 resolution for that body with a note.
- A scene with only test bodies and one small hole (one centre): exactly one tower; no merging logic may assume two.
- Memory: a layout whose buffers would exceed 48 GB is reduced (fewer levels) with a note saying which body lost resolution.

## File Structure

- `Mograph.Controls/Preview/Relativity/Grids.cs` (new): `Grid`, `GridLayout` (pure CPU: where the boxes are), `TransferTable`.
- `Mograph.Controls/Preview/Relativity/GridSet.cs` (new): the GPU side: buffers per grid, stage loop, transfers, regrid.
- `Mograph.Controls/Preview/Relativity/NR.metal` (modify): per-axis maps, edge flag, `transfer` kernel, per-grid snapshot.
- `Mograph.Controls/Preview/Relativity/SolvedSpacetime.cs` (modify): `Run` drives a `GridSet`; sampling and trackers go through it; `LightData` per grid.
- `Mograph.Controls/Preview/Kerr.metal` (modify): `nrSample` and `nrSpacing` over several grids.
- `Mograph.Tests/SolverGoldenTests.cs`, `GridLayoutTests.cs`, `TransferTests.cs`, `RefinedSolveTests.cs` (new).

---

### Task 1: A golden test of today's solver, then per-axis maps and the edge flag

**Files:** Modify `SolvedSpacetime.cs`, `NR.metal`. Test: `Mograph.Tests/SolverGoldenTests.cs`.

**Interfaces:**
- Produces: `internal static SolvedSpacetime? SolvedSpacetime.Solve(IReadOnlyList<DynamicBody> bodies, double lightSpeed, double filmSeconds, SolveOptions options, IProgress<(double, string)>? progress, CancellationToken ct)`; `public sealed record SolveOptions(int N, double HolePoints, double StarPoints, int Levels = 0, int BoxN = 64)` with `SolveOptions.For(SolveQuality)` giving today's three settings (Levels 0). The public `Solve(…, SolveQuality, …)` forwards to it.
- Produces: `internal double SolvedSpacetime.HamStart, HamEnd` (the two numbers in `Summary`).
- Kernel: every kernel that reads `map[I[a]]` reads `map[a * n + I[a]]` (buffer holds 3n entries); `NRU.flags & 8` means "edge nodes are filled by transfer: write zero right-hand side there" (both `bssn_rhs` and `hydro_rhs`).

- [ ] **Step 1: Write the golden test against the unchanged solver.** `SolverGoldenTests.OneHole_SmallGrid_IsAsBefore`: one hole (M = 1, spin 0, radius 0.5, at rest, keyframed) with `new SolveOptions(64, 3, 3)`, light speed 10, 0.4 s of film. Print, then assert to 6 significant figures, `HamStart`, `HamEnd`, `EndT`, and `At(0, 0.4).X`. A second case `TwoHoles_SmallGrid_IsAsBefore`: masses 1 and 0.5 at (±3, 0, 0) with velocities (0, ±0.9, 0)/(0, ∓1.8, 0) scene units per second, same options, 0.4 s: assert both positions at 0.4 s. Record the printed values as the expected constants (this is the one test whose expected values are captured from the code; it exists to detect change).
- [ ] **Step 2: Run it.** `dotnet test Mograph.Tests --filter SolverGolden` — Expected: FAIL to compile (`SolveOptions` missing). Add `SolveOptions` and the overload only (no behaviour change), run again, capture the constants, run again: PASS.
- [ ] **Step 3: Per-axis maps and the edge flag in the kernels; `Run` fills the 3n map.** Run the golden tests: PASS with unchanged constants.
- [ ] **Step 4: Full suite.** `dotnet test Mograph.Tests` — Expected: all pass.

### Task 2: Where the boxes go

**Files:** Create `Grids.cs`. Test: `GridLayoutTests.cs`.

**Interfaces:**
- Produces:
  - `public sealed record Centre(D3 X, double Spacing, double Reach)` — a body: where, the finest spacing it needs, the radius that must be covered at that spacing.
  - `public sealed record Box(int Level, int N, double H, D3 Origin, int Parent)` — a cube of N nodes per side, node (i, j, k) at `Origin + (i, j, k)·H`; `Parent` indexes the list (−1 for level 0). `D3 Lo => Origin`, `D3 Hi`, `bool Holds(D3 x, int margin)`.
  - `public static List<Box> GridLayout.Make(GridMap level0, IReadOnlyList<Centre> centres, int boxN, int maxLevels, long maxBytesPerVar, List<string> notes)`.
- Rules (the decisions): level l spacing = level-0 core spacing / 2^l. A centre's tower goes down to the first level with H ≤ its Spacing (at most `maxLevels`). A tower's box at level l is centred on the centre snapped to the parent's nodes, with N = boxN (odd count: boxN + 1 nodes so the centre is a node), widened so that it holds the child box plus 8 parent cells on every side and holds Reach when it is the finest. Same-level boxes closer than 8 cells are replaced by the smallest cube holding both (repeat until none). Every box's origin is a node of its parent and every box lies inside its parent's interior by ≥ 8 parent cells (level-1 boxes inside level 0's uniform core by ≥ 8 cells). A layout over `maxBytesPerVar` loses its finest level, with a note naming the centres affected.

- [ ] **Step 1: Tests.** `OneCentre_MakesANestedTower` (levels, alignment to parent nodes, nesting margins); `TwoFarCentres_MakeTwoTowersThatShareNoLevel`; `TwoNearCentres_MergeAtTheLevelsWhereTheyTouch_AndOnlyThere`; `ABoxNeverLeavesTheCore` (centre near the core edge: the tower is clipped and a note says so); `TooMuchMemory_DropsTheFinestLevel_WithANote`; `NoCentres_GivesLevel0Only`.
- [ ] **Step 2: Run** — Expected: FAIL (types missing).
- [ ] **Step 3: Implement `GridLayout.Make`.**
- [ ] **Step 4: Run** — Expected: PASS.

### Task 3: Moving data between grids

**Files:** Modify `Grids.cs`, `NR.metal`. Test: `TransferTests.cs`.

**Interfaces:**
- Produces: `public static float[] TransferTable.Make(Box dst, Box src, GridMap? srcMap, TransferKind kind)` with `enum TransferKind { Edges, All, Covered }`; layout: for each axis a, for each dst index i: 8 floats = (base index into src or −1, 6 weights, unused). `Edges`/`All`: sixth-order Lagrange in the source's index space (the source may be the stretched level 0: its index of a position comes from `GridMap.Xi`), exact single weight where nodes coincide. `Covered`: dst = parent, src = child; base ≥ 0 only where the parent node coincides with a child node at least 6 child nodes inside the child's faces.
- Kernel: `transfer(constant TRU& U, device float* dst, device const float* src, device const float* table)` with `struct TRU { int nd, Nd, ns, Ns, nv, mode, pad0, pad1; }`; mode 0: only dst nodes within 3 of a face; 1: all nodes; 2: nodes where all three bases ≥ 0. A node any of whose bases is −1 is left as it is. Zero weights are skipped.
- Produces: `internal static void GridSet.Transfer(MetalCompute.Batch bt, Grid dst, nint dstBuf, Grid src, nint srcBuf, TransferKind kind)` (used from Task 4 on).

- [ ] **Step 1: Tests.** `Edges_ReproduceAPolynomialOfDegree5_Exactly` (fill a parent with x⁵ − 2x²y³ + z⁴ per variable scaled, transfer to a child's edges, compare with the function to 1e-4 relative in single precision; interior untouched); `Edges_FromTheStretchedLevel0_AreSixthOrder` (halving the spacing reduces the error of sin(x)cos(2y) by > 40×); `Covered_CopiesCoincidentNodesExactly_AndLeavesTheRestAlone`; `All_FillsEveryNode`.
- [ ] **Step 2: Run** — FAIL. **Step 3:** implement. **Step 4:** PASS.

### Task 4: Stepping several grids together

**Files:** Create `GridSet.cs`; modify `SolvedSpacetime.cs` (`Run`). Test: `RefinedSolveTests.cs`.

**Interfaces:**
- Produces: `internal sealed class Grid { public Box Box; public GridMap? Map; public nint U, U0, T, K, Acc, Prim, Mat, Ham, MapBuf; public int N3; }`, `internal sealed class GridSet : IDisposable` with `List<Grid> Grids`, `void Step(int count)` (the stage loop of the Architecture paragraph; order within a stage: Covered transfers finest → coarsest, Edges transfers coarsest → finest, `hydro_c2p`, `bssn_rhs`, `hydro_rhs`, `rk_update`; after the last stage the same two transfer sweeps, `enforce`, `hydro_c2p`), `double HamNorm()`, `Grid Finest(D3 x)`.
- `Run` builds centres from the massive bodies (hole: Spacing M/HolePoints, Reach 3M; star: R/StarPoints, 1.5R), level 0 with core spacing chosen so the core (all centres + their level-1 boxes + 8 cells) fits in N/2 − 22 cells, `GridLayout.Make` with `options.Levels`, and fills every grid's starting data from the same `InitialData` functions it uses today. The elliptic box of `InitialData.Solve` keeps a spacing no finer than the core's (its solution is the smooth part).
- With `Levels = 0` the code path is today's (golden tests).

- [ ] **Step 1: Tests.** `OneHole_TwoLevels_HoldsStill`: one hole M = 1, `new SolveOptions(64, 6, 6, Levels: 2, BoxN: 48)`, 0.6 s at light speed 10: no crash; the hole's tracked position stays within 0.02; `HamEnd` (rms outside 1.5 M, finest grid covering each point) < 3× the value of an unrefined run at the same finest spacing (`new SolveOptions(160, 6, 6)` with the same core spacing as the refined finest level) and the refined run's GPU time is smaller. `RefinedEqualsUnrefined_WhereBothResolve`: lapse at (3, 0, 0) and (0, 5, 0) at the end agrees to 2e-3 between the two runs.
- [ ] **Step 2: Run** — FAIL. **Step 3:** implement. **Step 4:** PASS; golden tests PASS.

### Task 4b: Starting data relaxed on the boxes

**Files:** Modify `NR.metal` (kernel `relax_psi`), `GridSet.cs`, `SolvedSpacetime.cs`. Test: `RefinedSolveTests.cs`.

**Interfaces:**
- The CPU `InitialData` gives the first guess u₀ and the fixed parts (ψ_punctures, Ā^ij, the stars' ρ̃) sampled on every grid. On the grids the regular part u is then relaxed: ∂_τ²u + (η/h)∂_τ u = ∇²u + ⅛ Ā_ij Ā^ij (ψ_p + u)⁻⁷ + 2π ρ̃ (ψ_p + u)⁻³, each level with pseudo-time step 0.5 h, edges and covered nodes transferred as in the evolution, until the residual's rms on every grid (outside 1.5 M of punctures) falls below 1e-2 of its starting value or stops falling; level 0's edge keeps u₀. The BSSN starting state is built from the relaxed u.
- Produces: `double GridSet.RelaxStartingData(…)` returning the final residual; a note in `Notes` with the before/after constraint norm.

- [ ] **Step 1: Tests.** `RelaxedData_HasSmallerConstraintThanSampledData`: one hole with momentum (v = 0.3 c), `Levels: 2`: `HamStart` with relaxation is at least 3× smaller than with it switched off (`SolveOptions.RelaxData = false`). `RelaxedData_LeavesAResolvedSingleGridAlone`: `Levels: 0`, relaxation on: the golden one-hole numbers move by less than 2% (the single-grid default stays off: `RelaxData` defaults to `Levels > 0`).
- [ ] **Step 2–4:** FAIL, implement, PASS; golden tests PASS.

### Task 5: Reading the state from the CPU across grids

**Files:** Modify `SolvedSpacetime.cs`.

**Interfaces:**
- `Interp`, `Metric`, `TestRHS`, `InitTest`, `Track`, `HamNorm`, `Record` take no grid arguments: they read the finest grid whose interior (≥ 3 nodes from a face) holds the point, falling back to coarser ones and then to the exterior formula. `StarStats` integrates on level 0 (it holds the restricted data). The blow-up check tests one node per grid.

- [ ] **Step 1: Tests** (in `RefinedSolveTests.cs`). `ATestBody_OrbitsARefinedHole_AsItDoesAnUnrefinedOne`: test body at (6, 0, 0), velocity for a circular orbit, 1 s: positions agree to 0.05 between `Levels: 2` and the unrefined equal-spacing run. `Puncture_IsTrackedOnTheFinestGrid`: a hole with momentum (v = 0.3 c) moves 0.3·c·t ± 10% in 0.5 s with `Levels: 2`.
- [ ] **Step 2–4:** FAIL, implement, PASS.

### Task 5b: Apparent-horizon finder

**Files:** Create `Mograph.Controls/Preview/Relativity/Horizons.cs`; modify `SolvedSpacetime.cs`. Test: `HorizonTests.cs`.

**Interfaces:**
- Consumes: a sampler `Func<D3, double[]?>` giving the 12 numbers γ_ij (6) and K_ij (6) at a point (null outside the grids); `SolvedSpacetime` builds it from the finest grid holding the point (cubic interpolation of χ, γ̃_ij, K, Ã_ij).
- Produces: `public sealed record Horizon(D3 Centre, double Area, double Mass, double Spin, double MeanRadius, double PolarToEquator)`; `static Horizon? HorizonFinder.Find(Func<D3, double[]?> sample, D3 centre, double guessRadius, D3 axis, double spacing)` — the surface r = h(θ, ϕ) about `centre` (real spherical harmonics to l = 6, 16 × 32 points) on which the expansion Θ = D_i s^i + K_ij s^i s^j − K vanishes, by the flow h ← h − A·Θ in harmonic space; null when no surface is found. Mass = √(Area/16π) corrected for spin (Christodoulou); spin from the ratio of polar to equatorial circumference (Kerr's relation).
- `SolvedSpacetime` finds each hole's horizon at the stats interval and at the end: `internal IReadOnlyList<Horizon?> HorizonsAtEnd`; the bookkeeping mass of a hole is replaced by the measured one in `Record` once a horizon has been found; a merged pair's remnant mass and spin are the measured ones as soon as the common horizon is found (the fit formulas stay as the first value).

- [ ] **Step 1: Tests.** `Schwarzschild_IsotropicSlice_HasHorizonAtHalfM`: analytic sampler (ψ = 1 + M/2r, K_ij = 0): radius 0.5 M ± 1e-3, mass M ± 1e-3, spin < 0.02. `KerrSchild_Slice_GivesMassAndSpin`: analytic Kerr–Schild sampler a = 0.6: mass ± 1%, spin ± 0.03. `Offset_Guess_StillFinds`: centre guess off by 0.2 M. `NoHorizon_InFlatSpace_IsNull`. `ASolvedHole_KeepsItsMass` (in `RefinedSolveTests`): one hole, Levels 2, 1 s: horizon mass at the end within 2% of M, and within 1% of the unrefined run's.
- [ ] **Step 2–4:** FAIL, implement, PASS.

### Task 6: Boxes that follow their bodies

**Files:** Modify `GridSet.cs`, `SolvedSpacetime.cs`.

**Interfaces:**
- Produces: `bool GridSet.Regrid(IReadOnlyList<Centre> centres)` — makes the layout for the centres' present places; if it equals the current one returns false; otherwise builds the new grids, fills each completely from its parent (`All`), then from every old grid of the same level (`All` with tables that are −1 outside the old grid's interior), coarsest first, and disposes the old ones. A box is moved only when its centre is more than 4 parent cells from the box centre (hysteresis). Called after each sync in `Run` (every 4 steps).

- [ ] **Step 1: Tests.** `AMovingHole_KeepsItsBoxes`: the `Puncture_IsTrackedOnTheFinestGrid` case run for 1.5 s (the hole travels more than its finest box's half-width): no crash, and the finest grid holding the hole is the finest level throughout (sample every sync through a test hook `GridSet.Finest(x).Box.Level`). `TwoHoles_Merging_Boxes`: two holes approaching head-on: the layout's box count per level changes at least once and the solve reaches the merger event.
- [ ] **Step 2–4:** FAIL, implement, PASS; golden tests PASS.

### Task 7: Light through several grids

**Files:** Modify `NR.metal` (`snapshot` unchanged in content, called per grid), `SolvedSpacetime.cs` (`TakeSnapshot`, `LightData`, `Derived`), `Kerr.metal` (`nrSample`, `nrSpacing`), `KerrPreview.cs` (upload).

**Interfaces:**
- Snapshots: per sync kept, for every grid: origin, spacing (or level 0's table), ns, and 10 halves per node at a stride giving ns ≤ 49.
- `LightData` header: grid count G, slice count S, table size; level 0's table as today; then per slice: time, and per grid slot g < G: (present 0/1, ns, origin xyz, spacing, data offset in nodes). Grid slots are ordered finest first. Data: per (slice, grid) block of ns³ × 40 halves.
- `nrSample`: for each of the two bracketing slices, the first present slot whose box holds x by ≥ 1 node; trilinear as today; the two slices blended in time. `nrSpacing`: the spacing of the grid sampled.
- The renderer keeps the GPU buffer between frames and uploads only when the set of slices changes (key: first and last slice index and S).

- [ ] **Step 1: Test** (`RefinedSolveTests.LightData_FindsTheFinestGrid`): CPU mirror `SolvedSpacetime.SampleLight(D3 x, double t, float[] f)` reading the packed header and data exactly as the kernel does: at a point inside the finest box the lapse equals `Metric`'s there to 2%; just outside it, the next level's.
- [ ] **Step 2–4:** FAIL, implement (kernel mirrors the CPU sampler line for line), PASS.
- [ ] **Step 5: Render check.** `dotnet run --project Mograph -- <one-hole project> --capture out.png --solve draft --solve-span 2 --numerical --final` before (saved in Task 1 as the baseline image) and after with refinement off: images identical or differing only in the last bit of a few pixels. With `Levels` on (new `--solve-levels N` option): the shadow's radius within 2% of the unrefined image's.

### Task 8: Stage verification and defaults

**Files:** Modify `SolvedSpacetime.cs` (`SolveOptions.For`), `MainWindow.Offline.cs` (`--solve-levels`).

- [ ] **Step 1:** Choose defaults per quality from measurements: Draft/Normal/High → (N, Levels, BoxN) such that the one-hole baseline scene solves in no more GPU time than today at equal or better end constraint norm. Record the measurements in the ledger.
- [ ] **Step 2:** Two-hole orbit (the project the existing solver is used with; build one in the scratchpad if none exists): separation over 3 s of film, refined against today's Normal: difference no larger than today's Normal-against-High difference.
- [ ] **Step 3:** Two holes 60 M apart (today: "small for this scene" note): refined run keeps each hole's horizon mass (from the lapse 0.3 surface radius) within 5% for 2 s; no note.
- [ ] **Step 4:** `dotnet build Mograph.slnx`, `dotnet test Mograph.Tests`; report what passed, failed, was not checked; timing table.
