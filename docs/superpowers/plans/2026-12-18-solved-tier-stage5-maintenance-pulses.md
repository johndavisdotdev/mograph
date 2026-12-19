# Solved tier stage 5: maintenance pulses — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ingoing shells of the phantom field in the starting data that arrive at a wormhole's throat and prop it, with
a search over their strength and arrival time that keeps the throat within 10% of its radius as long as it can.

**Architecture:** A pulse is an ingoing spherical wave of the throat's own field φ about each mouth, mirror-symmetric
through the throat, φ_p = F(ρ + t)/ρ, laid on top of the static field the relaxation already solves. The starting data
are solved in two passes: the static (ψ, φ) as today, then ψ alone with φ held (the drainhole's existing `hold` mode)
and the pulse's Π̃² energy added, with the momentum constraint sourced by −Π∂φ. The evolution needs nothing new (φ
and Π are evolved already). A search runs trial solves that stop when the throat leaves its 10% band, and builds a
train of pulses greedily, one at a time.

**Tech Stack:** Julia (MographSolver, KernelAbstractions; CPU Float64 and Metal Float32), the MographSolverLib dylib,
C# (.NET 11) for the layer parameter and the library record.

**Spec:** `docs/superpowers/specs/2026-12-12-wormholes-solved-tier-design.md` (stage 5, "What holds the throat" 3).

## Global Constraints

- Single precision on the GPU; every test runs on the CPU (Float64) and the physics tests also on Metal.
- No steering: a pulse is phantom field obeying its wave equation, placed only in the starting data; no source terms,
  no clamping of the throat, no relaxing toward the engine tier (spec anti-goals).
- With no pulses asked for, a solve is bit-for-bit what it was before this plan.
- `Directory.Build.props` is not touched. No commits unless John asks.
- A wormhole is still described by `WORMHOLE_DOUBLES = 49`; pulses use its reserved doubles (no format change for
  wormholes without pulses).
- Units: solver units (c = 1, lengths in the throat radius's units) inside Julia; film seconds only in reports.

## Review Focus

1. A pulse wide enough to reach the join sphere at the start: refused with a message, not laid across the join.
2. A pulse crossing coarse levels on its way in (under-resolved, dispersive): its width follows the coarsest level it
   crosses (at least 6 points), or the solve says why it cannot.
3. A wormhole with a winding pair (unequal spins) and pulses together: both fields' energies enter the data, neither
   drops the other.
4. A pulse train whose outer shells start beyond level 0's core: refused, naming the farthest arrival time possible.
5. The search finds no pulse that helps: the solve reports the bare lifetime and lays no pulse, rather than the least
   harmful one.

---

### Task 1: Throat lifetime (shared with stage 3 Task 9)

**Files:**
- Modify: `julia/MographSolver/src/Wormholes.jl` (after `measurethroats!`)
- Test: `julia/MographSolver/test/pulses.jl` (new; add to `test/runtests.jl`)

**Interfaces:**
- Produces: `throatlifetime(s::Solved, wi; band = 0.1) -> Float64`: the first sample time at which |r − b| > band·b
  (solver time), or `Inf` if it never leaves; `SolveOptions(stopband = nothing)`: when a number, the solve ends once
  every wormhole's throat has left that band (and records `s.endt`).

- [ ] **Step 1: Failing tests.** `throatlifetime` on a hand-made `s.throats[1]` (radii 2.0, 2.05, 2.19, 2.25 at t 0,
  1, 2, 3 with b = 2) is 3.0; on radii that stay within 10% it is `Inf`. A lone Ellis wormhole (b = 2, draft grids)
  with `stopband = 0.1` ends within one interval after `throatlifetime` and earlier than the same solve without it.
- [ ] **Step 2: Run, watch them fail** (`UndefVarError: throatlifetime`).
- [ ] **Step 3: Implement both.**
- [ ] **Step 4: Run, watch them pass**; CPU `wormholes.jl` still 229/229.

### Task 2: The pulse field

**Files:**
- Create: `julia/MographSolver/src/Pulses.jl` (include in `MographSolver.jl` after `Winding.jl`)
- Test: `julia/MographSolver/test/pulses.jl`

**Interfaces:**
- Produces: `struct Pulse; wormhole::Int; arrival::Float64; amplitude::Float64; width::Float64; end` (arrival in solver
  time at the join sphere, amplitude signed and dimensionless, width in solver lengths);
  `pulsefield(ps::Vector{Pulse}, at::Atlas, x) -> (φ, Π̃)`;
  `pulseenergy(ps, at, x) -> Float64`: Π̃² only (the Hamiltonian's `extra` term; the gradient terms, cross term with
  the static field included, come from the held φ = φ_s + φ_p that the relaxation's kernel already differentiates);
  `pulsecheck(ps, at, gs) -> Union{Nothing,String}` (the refusals of Review Focus 1, 2, 4).
- Profile about each mouth m of the pulse's wormhole: F(u) = A·a·exp(−((u − R₀)/w)²), R₀ = a + arrival,
  φ_p = s_m F(ρ)/ρ, Π̃ = −s_m F′(ρ)/ρ, with s_A = +1 and s_B = −1 (the mirror through the throat, as the static field's
  own sign is), zero beyond 4w of R₀.

- [ ] **Step 1: Failing tests.** (a) Π̃ equals −∂_tφ of F(ρ + t)/ρ at t = 0 by central differences (rel. 1e-6);
  (b) φ_p at B's point mapped from A's is −φ_p at A's; (c) |φ_p| < 1e-6·A on ρ ≤ 1.1a for a legal pulse, and
  `pulsecheck` refuses a pulse whose 4w reaches 1.1a ("reaches the join sphere"); (d) `pulsecheck` refuses a width
  under 6 points of the coarsest level between R₀ + 4w and a, and an R₀ + 4w beyond level 0's core, each naming the
  limit.
- [ ] **Step 2: Run, watch them fail.**
- [ ] **Step 3: Implement `Pulses.jl`.**
- [ ] **Step 4: Run, watch them pass.**

### Task 3: Starting data with pulses

**Files:**
- Modify: `julia/MographSolver/src/Solve.jl` (the wormhole data block near `relaxwormholedata`, ~l.1024–1085),
  `julia/MographSolver/src/StartData.jl` (`fillstart!`: φ += φ_p, Π = Π̃ψ⁻² at slot `PP`)
- Test: `julia/MographSolver/test/pulses.jl`

**Interfaces:**
- Consumes: Task 2's `pulsefield`, `pulsecheck`.
- Produces: `MographSolver.solve(...; pulses = Pulse[])`; the data pass: (1) static (ψ, φ_s) as today; (2) the
  momentum constraint with source −8πψ⁴Π̃∂_j(φ_s + φ_p) through `relaxmomentum` and `withimages`; (3)
  `relaxwormholedata` again in `hold` mode with φ seeded as φ_s + φ_p, `extra` = Π̃², and Ā from (2). With
  `pulses` empty none of (2)–(3) runs.

- [ ] **Step 1: Failing tests.** (a) Bit-for-bit: a lone wormhole with `pulses = Pulse[]` gives the same starting
  `g.u` on every grid as before this task (reference arrays saved by a step-0 script before any edit, in the test's
  fixture directory); (b) with one pulse (A = 0.02, arrival 2a, w = 0.4a): the Hamiltonian and momentum residual rms
  over the evolved region is ≤ 1.5× the pulse-free data's; (c) the ADM mass changes by what the pulse brings, sign included:
  M_ADM(pulse) − M_ADM(none) within 20% of −(1/2)∫(Π̃² + 2∂φ_s·∂φ_p + |∂φ_p|²)ψ d³x on the seed (the same
  normalisation as the Hamiltonian source π(Π̃² + |∂φ|²)ψ; the cross term makes either sign possible); (d) a winding
  pair and a pulse together: the data's residual rms stays ≤ 1.5× the pair-only data's (Review Focus 3).
- [ ] **Step 2: Run, watch them fail.**
- [ ] **Step 3: Implement the pass.** Hold mode's existing flag (`hold`, today only for drainholes) is set for pass (3).
- [ ] **Step 4: Run, watch them pass;** CPU `wormholes.jl`, `spin.jl`, `spin_unequal.jl`, `drainhole.jl` unchanged.

### Task 4: The pulse arrives and moves the throat

**Files:**
- Test: `julia/MographSolver/test/pulses.jl` (a Metal-gated section, as `moving.jl` does)

**Interfaces:**
- Consumes: Tasks 1–3.

- [ ] **Step 1: Write the tests** (they should pass if Tasks 2–3 are right; if one passes before Task 3 exists, it
  tests nothing: check by running it with `pulses = Pulse[]` and seeing it fail). (a) The throat radius of a
  pulsed run departs from the bare run's by more than 1% first within ±0.3a of the predicted arrival (`arrival` plus
  the Shapiro delay of the seed's ψ, integrated along the radius); (b) amplitudes +A and −A move the radius in
  opposite directions at first (the first-order coupling to the static field's gradient); (c) the solve's Hamiltonian
  constraint norm at the end is within 2× the bare run's at the same time.
- [ ] **Step 2: Run on CPU and Metal; read the radii.** If (a) fails, rule on whether the prediction or the data
  is wrong before touching either.

### Task 5: The search

**Files:**
- Modify: `julia/MographSolver/src/Pulses.jl`
- Test: `julia/MographSolver/test/pulses.jl` (Metal-gated)

**Interfaces:**
- Produces: `searchpulses(be, FT, bodies, film, wormholes, q; count = 1, until = Inf) -> (pulses::Vector{Pulse},
  table::Vector{NamedTuple})`. Per wormhole asking for pulses: the bare lifetime T₀ (a trial with `stopband = 0.1`),
  then for pulse k: a coarse scan of arrival ∈ {0.5, 0.7, 0.9, 1.1}·T_{k−1} × amplitude ∈ ±{0.005, 0.01, 0.02,
  0.04} (width the smallest `pulsecheck` allows), then a golden-section refinement of the best on each axis
  (6 trials each). A pulse is kept only if it lengthens the lifetime by 5% or more (Review Focus 5). Stops at `count`
  pulses or once the lifetime passes `until`. `table` has one row per trial: arrival, amplitude, width, lifetime.

- [ ] **Step 1: Failing tests.** (a) A lone wormhole (b = 2, draft): the best single pulse at least doubles the
  lifetime (spec stage 5's check); (b) `count = 3`: the lifetimes after each kept pulse increase; (c) a wormhole whose
  `pulsecheck` refuses every scanned arrival reports it and lays none.
- [ ] **Step 2: Run, watch them fail** (`UndefVarError: searchpulses`).
- [ ] **Step 3: Implement.** Trials reuse one grid layout (same `SolveOptions`), stop at the band, and are
  checkpointed by `ct` so the host can cancel.
- [ ] **Step 4: Run on Metal, watch them pass;** record the table in the ledger.

### Task 6: From the layer to the solve

**Files:**
- Modify: `julia/MographSolver/src/Solve.jl` (`wormholefromdoubles`: reserved doubles 43 = pulses asked for, 44 =
  keep open until, film s), `julia/MographSolverLib/src/MographSolverLib.jl` (run `searchpulses` when asked, then the
  solve with the pulses found; notes), `Mograph.Controls/Layers/Layers.cs` (wormhole layer params `pulses` (0–8,
  default 0) and `keepOpenUntil` (film s, 0 = as long as it can)), `Mograph.Controls/Preview/Relativity/JuliaSolver.cs`
  (pack them), `Mograph.Controls/Preview/Relativity/SolvedSpacetime.cs` (the C# solver notes that pulses are the
  Julia solver's only)
- Test: `julia/MographSolverLib/test/runtests.jl`, `Mograph.Tests/JuliaSolverTests.cs`

**Interfaces:**
- Consumes: Task 5's `searchpulses`.
- Produces: solve notes "W's throat is held by N phantom pulses (arrivals …, amplitudes …): it stays within 10% of its
  radius until film time t s (t₀ s without them)".

- [ ] **Step 1: Failing tests.** Library: doubles 43–44 round-trip into the `Wormhole`; zeros give no search and the
  old result. C#: a wormhole layer with `pulses = 1` solved by the Julia solver has the note, and its last throat
  sample inside the band comes later than without (draft, short film).
- [ ] **Step 2: Run, watch them fail.**
- [ ] **Step 3: Implement; rebuild the dylib** (`julia -t 8 --project=julia/env-build julia/build.jl`, output
  filtered and not kept).
- [ ] **Step 4: Run library tests and the C# Julia tests, watch them pass.**

### Task 7: Suite and stage report

- [ ] CPU and Metal Julia suites, library tests, C# `Mograph.Tests`; bit-for-bit check of a pulse-free film frame
  against one rendered before this plan (framemd5).
- [ ] Report `docs/superpowers/reports/2026-12-xx-solved-tier-stage5.md`: bare and pulsed lifetimes, the search
  table, how far a train can carry a throat on this machine's grids, rulings, deferred minors.
