# Solver speed Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task (inline; John's standing choice).

**Goal:** Each refinement level steps at its own time step, and the CPU work between GPU batches falls under 10% of wall time, with results unchanged beyond truncation error.

**Architecture:** `GridSet` gains a recursive, per-level Runge–Kutta step. A level that has stepped keeps the dense output of its step (three buffers); its children's edges, and joins that read a coarser level, are filled from that at each child stage. Levels coarser than a cap share one step, tied together as today. The solve loop runs its trackers at "fine" times (finest levels current) and its whole-hierarchy work (regrid, slices, atlas changes, closure) at "aligned" times (every level current).

**Tech Stack:** C# / .NET 11, Metal compute kernels (`NR.metal`), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-13-solver-speed-design.md`

## Global Constraints

- `SolveOptions.Subcycle = false` reproduces today's stepping exactly (same kernels, same order).
- No commit unless John asks. Do not open or modify `Directory.Build.props`.
- Long solves (over 10 minutes) run only behind `MOGRAPH_LONG_TESTS=1`.
- Every measured figure quoted in a test comment or the ledger carries the run it came from.

## Review Focus

1. A scene with one level only (no boxes): subcycling on must change nothing.
2. A box that moves (regrid) between aligned times: must not happen; regrid only at aligned times.
3. A join whose source lies on a finer level than its destination: must read a level no finer than the destination's.
4. A closing wormhole (Sever) while levels are out of step: must happen at an aligned time.
5. Fluid across a subcycled edge: conserved mass is reported before/after, not promised.

---

### Task 1: Profile, then cut the CPU work between batches

**Files:** Modify `Mograph.Controls/Preview/Relativity/SolvedSpacetime.cs`; Test `Mograph.Tests/SolverSpeedTests.cs` (create).

**Interfaces:** Produces `SolvedSpacetime.Phases` (`double[8]`, seconds: 0 cut upkeep, 1 queueing, 2 waiting on GPU, 3 tracking, 4 record/closure/throats, 5 regrid, 6 slices), `SolvedSpacetime.Syncs`, `SolvedSpacetime.GpuSeconds`, and a note "time by part …".

- [ ] Step 1: per-phase timers in the solve loop (done before this plan was written; ledgered).
- [ ] Step 2: run the short passage (`MOGRAPH_LONG_TESTS=1 MOGRAPH_TEST_SECONDS=0.2 MOGRAPH_TEST_HOLEPOINTS=15`, filter `AHole_GoesThroughAWormhole`); record the note's figures in the ledger.
- [ ] Step 3: write `SolverSpeedTests.TheCpuBetweenBatches_IsASmallPart`: a two-level solve of one hole at rest for 2 M (Draft, `Levels = 2`); assert `Phases[0] + Phases[3] + Phases[4] + Phases[5] + Phases[6] < 0.25 × (Phases[2] + that sum)` — and, once Step 4 is done, `< 0.10`. Run: expect FAIL at 0.10 if the profile says the CPU part is larger; if it already passes, the app-only overhead is elsewhere and Step 4 targets what Step 2 shows.
- [ ] Step 4: for each phase over 2% of wall in Step 2's figures, reduce it: run it at its own cadence, or read fewer nodes. Each change: its figure before and after in the ledger.
- [ ] Step 5: run the test (PASS), then the default suite (green).

### Task 2: Dense output of a step

**Files:** Modify `NR.metal` (kernels `rk_dense_acc`, `rk_dense_eval`), `GridSet.cs`; Test `Mograph.Tests/SubcycleTests.cs` (create).

**Interfaces:** Produces on `Grid`: `nint D1, D2, D3` (state-sized). `GridSet.DenseEval(Batch bt, Grid g, float theta, nint into)`: `into = U0 + dt·(θ·D1 + θ²·D2 + θ³·D3)` where over a step with stage slopes k1…k4: `D1 = k1`, `D2 = −3/2·k1 + k2 + k3 − 1/2·k4`, `D3 = 2/3·(k1 − k2 − k3 + k4)`. `StepTogether` accumulates them when `keepDense` is set.

- [ ] Step 1: test `DenseOutput_MatchesTheStepAtItsEnds_AndAHalfStepInBetween`: one grid, one hole at rest; take one step of dt with dense on; assert `DenseEval(θ = 0)` equals `U0` and `DenseEval(θ = 1)` equals `U` to 2e-6 relative (max over nodes away from the puncture); take the same start with two steps of dt/2 and assert `DenseEval(θ = ½)` agrees with it to within 20× the difference between one step of dt and two of dt/2 at the end. Run: FAIL (no such members).
- [ ] Step 2: implement. Step 3: run: PASS.

### Task 3: Per-level stepping without wormholes

**Files:** Modify `GridSet.cs`, `SolvedSpacetime.cs` (`SolveOptions.Subcycle`, `SolveOptions.SubcycleLevels = 5`), Test `SubcycleTests.cs`.

**Interfaces:** Produces `GridSet.StepAligned(Batch bt, Action? fine = null)`: one step of the coarsest group (dt × 2^min(levels, SubcycleLevels)), every finer level subcycled 2:1 beneath it, every level current at the end. `GridSet.AlignedSteps` (finest steps per aligned step). The solve loop calls trackers that read only the finest levels through `fine` every 4 finest steps, and regrid/slices/constraint norms at aligned times.

Order inside a level's step (levels sharing a time step are one "group", tied as today): for each stage — dense-evaluate the parent group's grids that have children here into their `T`; fill edges from that; evaluate, update. After the last stage: step the child level twice; restrict it; enforce.

- [ ] Step 1: tests: `OneLevel_SubcyclingChangesNothing` (bit-equal Hamiltonian norm on/off, no boxes); `AHoleAtRest_Subcycled_KeepsItsMassAndConstraint` (Draft, 3 levels, 20 M: horizon mass within 0.5% of the together run, constraint norm no more than 1.5× it); `AMovingHole_Subcycled_FollowsTheSameTrack` (0.3 c, 15 M of travel: position within 1% of the travel of the together run). Run: FAIL.
- [ ] Step 2: implement. Step 3: PASS; then `RefinedSolveTests` and `SolverGoldenTests` with `Subcycle` on by default (green, or tolerances changed by ruling with old and new figures).

### Task 4: Joins and the atlas under subcycling

**Files:** Modify `Atlas.cs` (`JoinTable.Make`: a join's source is the finest grid holding the donor point whose level is no finer than the destination's), `GridSet.cs` (joins run per group; a coarser source is read from its dense `T`), `SolvedSpacetime.cs` (bulges, soft points, `Sever`, `SetAtlas` at aligned times only; the bulge's move tolerance in terms of the aligned interval).

- [ ] Step 1: tests with `Subcycle` on: `Ellis_HoldsItsRadius_ThenDeparts`, `ATestBody_GoesThrough_AsInTheEngineTier`, `AWormholeWhoseJoinIsCut_GoesOnAsTwoBlackHoles`, `TwoWormholes_StartingDataSettle`, `AHoleNearAWormhole_StartsWithTheConstraintSatisfied` at their existing tolerances; new `AJoin_ReadsNoFinerLevelThanItFills`. Run: FAIL or throw.
- [ ] Step 2: implement. Step 3: PASS.

### Task 5: The passage, and the figures

- [ ] Step 1: `MOGRAPH_LONG_TESTS=1` `AHole_GoesThroughAWormhole` with `Subcycle` on: through, closed, stable to the end; event times within 2% of the together run's (0.455, 0.528, 0.619, 0.681, 0.682 s). If it fails near a mouth: step together while a hole is within 2.5 radii of a mouth or a wormhole is closing, and record the gain lost.
- [ ] Step 2: wall and GPU seconds, together against subcycled, in the ledger and the report.
- [ ] Step 3: default suite green; `Subcycle` default on.

### Task 6: Whole-work review (fresh reviewer, most capable model), one fix pass, report.
