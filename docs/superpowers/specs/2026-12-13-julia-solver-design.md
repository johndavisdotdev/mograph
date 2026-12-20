# The spacetime solver in Julia

Decided by John, 2026-12-13: "do the port to Julia and its KernelAbstractions.jl library … pinvoke the compiled julia
library from .NET as the interop layer … do the port now, compare the two, and once we've established equality, do
the [subcycling] improvements and CPU overhead improvements on the Julia version." Scope chosen: **the whole solver in
Julia.**

## Intent

Mograph's solved tier (everything under `SolvedSpacetime`: grids, starting data, evolution, joins, trackers, horizons,
closure, light slices) becomes a Julia package whose kernels are written once with KernelAbstractions and run on Apple
GPUs today (Metal.jl, single precision), on the CPU in double precision as a reference, and later on NVIDIA or AMD
cards without a rewrite. The .NET app loads it as a compiled C library. The present C#/Metal solver stays until the
Julia one is shown to compute the same thing; speed work (subcycling, CPU overhead) is then done once, in Julia.

## Goals

1. A Julia package, `MographSolver`, that solves every scene the C# solver solves today (project 2 stages 1–2: holes,
   stars as fluid, test bodies, phantom-field wormholes, joins, closure, light data).
2. A C library built from it with PackageCompiler, called from .NET by P/Invoke; the app, the renderer and
   `--render-film` use it through the same `SolvedSpacetime` surface they use now.
3. Equality with the C# solver, established by a written comparison (below), before any speed work.
4. A double-precision CPU run of the same code, used to tell truncation and rounding apart from real behaviour.

## Non-goals

Stages 3–5 of project 2 (spin, throat grids, pulses) — they resume on the Julia solver afterwards. A CUDA or ROCm
run (the code must not preclude one; none is made). Porting the renderer.

## Anti-goals

Two solvers kept alive indefinitely. A port that "passes" by loosening what equality means after the fact. A Julia
solver that only works from the Julia prompt.

## Constraints

- Julia 1.13.4 (installed). Apple GPUs have no double precision; Metal.jl rejects `Float64`.
- The compiled library carries the whole Julia runtime (GPU kernels are compiled when first used, which needs it): a
  bundle of several hundred MB, built in minutes, not seconds.
- Julia must be initialised once per process and entered only from threads it knows: the .NET side owns one solver
  thread.
- The renderer reads light data in the present format (header floats + half-float blocks).

## Approaches

**Where the line sits** (John chose the first):
1. *Whole solver in Julia* — cleanest end state; everything that costs time is Julia's to speed up. Equality can only
   be checked through what the solver exposes, so the comparison has to be built deliberately (below).
2. *Grid engine in Julia, orchestration in C#* — the existing tests would have run against both engines; rejected by
   John in favour of 1.
3. *Kernels only* — smallest; subcycling would stay in C#.

**How .NET reaches Julia:**
1. *PackageCompiler `create_library` + P/Invoke (chosen).* A C ABI of plain functions over handles; `init_julia` once.
2. *Embedding `libjulia` and evaluating source at start* — no build step, but slow start and nothing fixed to call.
3. *A separate Julia process* — immune to the two runtimes disturbing each other, but not what was asked; it is the
   fallback if the spike shows they cannot share a process.

**How equality is established** (the C# solver cannot be asked for its internals from Julia, so both sides write the
same things to disk and a comparer reads them):
- Level A, *kernels*: both solvers, given the same grid of fields (written by C#), evaluate one right-hand side, one
  join fill, one transfer, one relaxation sweep; fields compared node by node.
- Level B, *starting data*: same scene, fields after the starting-data solve.
- Level C, *short evolutions*: fields after 16 steps; then Hamiltonian norm, puncture track and horizon mass over a
  few M.
- Level D, *outcomes*: the stage 1 and stage 2 checks (hole at rest, orbit, lone Ellis, rays through, test body
  through, cut join) and the passage, by their measured figures and event times.

## Design

**Package layout** (`julia/MographSolver/`): `Kernels/` (BSSN right-hand side, hydro, phantom, RK update, transfer,
join, relax, enforce — one `@kernel` each, generic in the float type), `Grids.jl` (boxes, maps, layout, regrid),
`Atlas.jl`, `InitialData.jl`, `Evolve.jl` (stepping, syncing), `Track.jl`, `Horizons.jl`, `Wormholes.jl` (throat
measures, closure), `Light.jl` (slices, header), `CApi.jl` (`Base.@ccallable`), `test/`.

**Backends:** `MetalBackend()` with `Float32` (production here); `CPU()` with `Float64` or `Float32` (reference, and
the only backend the comparison's Level A needs in double). The float type and backend are parameters of a solve.

**C ABI (handles, no Julia objects cross):**
- `mg_solve_begin(scene_json, options_json) → handle`; runs on the solver thread; `mg_solve_progress(handle, …)`,
  `mg_solve_cancel(handle)`, `mg_solve_wait(handle)`.
- Results: `mg_summary/notes/events` (UTF-8), `mg_body_sample(handle, body, T, out)`, `mg_cross_light(…)`,
  `mg_light_data(handle, t, camera, bodyIds, out header ptr/len, out data ptr/len)` — pointers into memory Julia
  keeps alive until `mg_release`.
- Comparison: `mg_dump_fields(handle, path)`, `mg_apply_kernel(name, in_path, out_path)`.
- Errors: every call returns a code; `mg_last_error` gives the message. No Julia exception crosses.

**.NET side:** `SolvedSpacetime` becomes an interface with two implementations (`Metal`, the present code, and
`Julia`), chosen by `--solver metal|julia` and a setting; default stays `metal` until equality is signed off, then
flips, then the C# solver is deleted in a later, separate change.

**Order of work**
0. *Spike (throwaway):* a `create_library` bundle with one KernelAbstractions kernel on Metal.jl, P/Invoked from a
   .NET console app and from the Avalonia app's process; then the BSSN right-hand side alone, ported, timed against
   the Metal kernel on one 101³ grid. Answers: do the runtimes share a process; does a kernel this large compile
   for Metal; is it within 1.5× of the hand-written kernel.
1. Kernels and grid set, hole-only: Level A, then B and C for a hole at rest and an orbit.
2. Layout, regrid, starting-data relaxation, trackers, horizon finder: stage 1's checks (Level D).
3. Phantom field, atlas, joins, cut aids, throat measures, closure: stage 2's checks.
4. Fluid.
5. Light slices and header; the app and `--render-film` on the Julia solver.
6. The equality report; John signs off or not.
7. Then: CPU overhead and subcycling, per `2026-12-13-solver-speed-design.md`, re-planned for Julia.

## What "equal" means (fixed now)

- Level A (**replaced 2026-12-13 with John's approval**, after the spike showed two correct single-precision kernels
  differ by 4.8e-4 on a rough input, each 1.8e-3 from double): the Julia kernel in double precision agrees with an
  independent double-precision evaluation to 1e-10 of the field's largest magnitude (the independent evaluation is a
  native CUDA kernel where one exists, otherwise the C# kernel's formulas run in double on the CPU); and in single
  precision the Julia result is no further from the double result than the C# solver's result is (within a factor
  1.2). Away from the 3 nodes round a puncture.
- Level B: starting-data residual within 10% of C#'s; fields within 1e-4.
- Level C: after 16 steps, fields within 1e-4; over a few M, Hamiltonian norm within 10%, track within 0.5% of the
  distance travelled, horizon mass within 0.2%.
- Level D: each check passes at the tolerance the C# test uses; event times in the passage within 2%.
- The passage after closure is known to be marginal (a 1e-7 change in the input decides whether the C# solve
  survives). Equality does not require the Julia solve to survive that stretch if the C# one does or vice versa;
  the report states what each did, in single and in double precision.

## Risks

- Two managed runtimes in one process (signal handlers, thread adoption). The spike decides; fallback is a separate
  process behind the same .NET interface.
- KernelAbstractions on Metal may compile the large kernel poorly or not at all; fallback is to split it into
  several kernels.
- Speed on Metal may fall short of the hand-written kernels. If it is over 1.5× slower after tuning, John is told
  before the port goes on.
- The port is about 4,000 lines of C# and 700 of Metal; nothing runs end to end until order-of-work step 2.

## My calls (say if any is wrong)

- PackageCompiler's `create_library` (not the newer trimmed-binary compiler: GPU kernels are compiled at run time and
  need the full runtime).
- The package lives in this repository under `julia/MographSolver/`.
- Scene and options cross as JSON; fields cross as raw pointers.
- Both solvers selectable by a flag until sign-off; the C# solver is deleted only after it.
- Equality tolerances as written above.
- The paused C# subcycling plan is withdrawn; its design is re-used for Julia at step 7.
- Tests for the Julia solver are written in Julia (`test/`), ported from the C# tests' assertions; the C# tests keep
  testing the C# solver until it is deleted.

### Calls added after the builder check (2026-12-13)

- **The reference is frozen.** The C# solver as it stands on 2026-12-13 08:45 (with the per-phase timers and the
  app's `Tidy` rounding) is the reference; it is not changed during the port except to add the comparison dumps. A
  defect found in it while porting is reproduced in Julia, listed in the report, and fixed in Julia only after
  sign-off.
- **Tolerances, completed.** "Within 1e-4" at Levels B and C is relative to the field's largest magnitude on the
  grid, with Level A's exclusion round punctures. A track's tolerance has a floor of 0.05 of the finest spacing. "A
  few M" is 5 M. Level C starts from the C# solver's starting data (written to disk), so that it tests evolution
  alone; Level B tests the starting data.
- **A miss stops the work at that level.** John is told then, with the figures; a double-precision CPU run showing
  the miss is rounding is evidence for him, not a pass.
- **Fluid and light.** Fluid: Levels A–C on the hole-plus-star scene of `RefinedSolveTests`, plus baryon mass kept to
  the C# run's figure within 10% of its drift. Light data: headers equal field by field (times and offsets exactly,
  floats to 1e-6); blocks within 2e-3 relative (half floats); and the rays-through check.
- **The passage's reference input** is the test's (`AHole_GoesThroughAWormhole`), passed as the same doubles. "Went
  through" and "closed" must both happen, within 2% in time; only what follows closure is excused as marginal.
- **Edges of the port.** A body swallowed by a hole is still handed to the engine tier's `Dynamics` by the C#
  wrapper (not ported). Functions that only read the light format (`SampleLight`, `TraceLight`, `PickSlices`) stay
  in C#; `CrossLight` is implemented in Julia and checked against the C# one.
- **Where it must run.** On this machine, from the app and `--render-film`, with Julia installed. A relocatable,
  signed bundle is a later piece of work. The library is built by a script (`julia/build.jl`), not by `dotnet build`.
- **The spike's speed gate** is steady-state time per right-hand-side evaluation on a 101³ grid, compilation
  excluded, with fast-math off on both sides (as `NR.metal` is compiled today).

## What the spike settled (2026-12-13)

- ~~Julia and .NET share a process only with Julia's signal handlers off (`--handle-signals=no`).~~ **Overturned
  during the port:** with the handlers off, the first garbage collection with several Julia threads kills the process
  (Julia stops its threads through a fault on a protected page, which its own handler must take); the spike never
  collected under threads. What holds instead: Julia keeps its handlers, and is entered from **one thread only**, made
  for it by the .NET side (`JuliaSolver.On`). On a thread Julia knows, its handler takes every fault, a managed
  null-reference included, so nothing but the library calls runs there: callbacks (progress, thrust) are handed to
  pool threads, a solve is cancelled by a flag in the host's own memory (`mg_watch`), and a result is released by a
  posted call. Managed exceptions on every other thread behave as usual. Ctrl-C goes to Julia's listener.
- The library's search path is set at link time (`JULIA_CC="cc -Wl,-rpath,@loader_path -Wl,-rpath,@loader_path/julia"`);
  patching it afterwards breaks the signature under the `dotnet` launcher.
- Kernel rules, from measurement: no closures inside `@kernel` (they do not compile for GPUs); 32-bit indices; small
  loops unrolled by macro; reciprocals computed once; contracted sums accumulated as computed; advection and
  dissipation written to the output first. With these the Julia kernel matches hand-tuned native CUDA on an H200
  (1.6 ms double, 1.05 ms single per 101³ evaluation) and is 1.75× the hand-written Metal kernel on the M5 Max
  (5.2 ms against 3.0 ms). John accepted going on at 1.75× (the gate was 1.5×).
- A CUDA run is no longer hypothetical: an H200 is available over ssh. The CUDA backend with `Float64` is a tested
  target of the port from the first kernel on, and is where the double-precision references come from.
- The speed baseline of the C# solver (full passage): 2813 s wall, 2073 s GPU, joins and cut upkeep 350 s, regrid
  227 s, the rest 76 s.

## Left to the builder

File-level structure inside the package; kernel splitting; the JSON field names; how the comparer is packaged.
