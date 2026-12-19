# Solved tier, stage 3: spin, mouth mass, time offset, mouths that move and turn, the solved disk — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans (inline, as for stages 1–2).
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Everything the engine tier lets a wormhole mouth be (spinning, massive, moving, turning, offset in time) and
a gas torus round a hole, solved from the field equations in the Julia solver, with light and bodies through, so the
red-dwarf intro and passage can be rendered with a spinning wormhole.

**Architecture:** Starting data gain the momentum constraint on the solver's own grids (a vector potential relaxed
with the joins), which spin, moving mouths and the tilted slice all need. Spin is Bowen–York-type curvature about each
mouth, made consistent through the join; unequal spins add a winding pair of phantom components. Mouth mass is the
Ellis–Bronnikov family's second parameter. A time offset is a tilted starting slice. Mouths move and turn by the
averaged metric round them, with join tables and the light header's mouth data per sync. The disk is a
Fishbone–Moncrief torus in the existing fluid.

**Tech stack:** Julia (KernelAbstractions, Metal backend), `julia/MographSolver` + `julia/MographSolverLib`
(PackageCompiler library), .NET 11 P/Invoke (`JuliaSolver.cs`), Metal (`Kerr.metal`, `nrTrace`), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-12-wormholes-solved-tier-design.md` (stage 3 and the sections it cites:
Fields, Starting data, Time offset, Moving things through, What the solve reports).

## Global constraints

- `Directory.Build.props` is not opened or changed. No commits unless John asks (commit steps below are ledger lines).
- Single precision on the GPU; state `Float32`, slices `Float16`. Geometric units (G = c = 1); film time × light speed
  = solver time.
- Scenes without wormholes, and wormhole scenes with none of the stage 3 inputs, solve exactly as today (bit-for-bit
  tests and the wormholes testset pass unchanged). (Ruling, Task 1: the saved-solve format goes to 2 — stage 3 changes
  the saved record's types — so `passage.mgsolve` is refused with "solve again"; the new intro needs a new solve
  anyway.)
- Not to be steered (spec anti-goals): no clamping the throat, no relaxing toward the engine tier, no source terms that
  break conservation. Whatever cannot be solved is refused with the stage that brings it (throat length: stage 4).
- The red-dwarf/planet look is being built at the same time by another agent in the renderer's shading code
  (`Kerr.metal` lighting, layers, `SceneCompiler`). This plan touches `Kerr.metal` only in `nrTrace`/`nrCross` and the
  light header reader; re-read the file before each edit.
- **John (2026-12-14): "All spacetime solving and physics simulations / calculations should be in Julia."** New
  physics in this stage goes in Julia only; C# carries data. Where a task below names a C# mirror (`CrossLight`,
  `Gravity.Track`'s carry), it calls the Julia library (`mg_cross` and friends) instead of reimplementing the maths.
  Rendering logic may move to Julia where that helps.
- Engine-tier conventions are the reference: `MouthState.Spin` χ is the throat equator's speed over c seen from that
  mouth's side, J_side = χ b²/2 (`Wormholes.cs:52`); frame dragging ω = 2J/r³.

## The mathematics every task uses (additions to stage 2's)

- **Momentum constraint on the grids.** Ā^ij = Ā_BY^ij + (LW)^ij, (LW)^ij = ∂^iW^j + ∂^jW^i − ⅔δ^ij ∂_kW^k;
  `∇²W^i + ⅓∂^i∂_kW^k = 8π ψ¹⁰ S^i − ∂_jĀ_BY^ij` (the last term is zero away from bodies and nonzero only where the
  images through a join do not cancel). Phantom momentum density S_i = +Π ∂_iφ (sign −1 matter, stage 2), fluid as
  today. Join rule for W: a vector of conformal weight 0 under the inversion, `W(x) = J⁻¹ W(T x)` (so LW transforms
  as Ω Jᵀ(LW)′J, as Ā does in `totalabarw`).
- **Spin about a mouth.** Bowen–York spin term `Ā^ij = (3/ρ³)(ε^ikl S_k n_l n^j + ε^jkl S_k n_l n^i)` about each
  mouth's centre with S along the mouth's ez, |S| = J. It is divergence-free and its image through the inversion is the
  spin term of the other mouth with S′ = F_o F_mᵀ S (the antipodal map keeps an axial vector's frame components):
  so a lone throat spins as one; J_A and J_B as the engine defines them are then equal. ADM angular momentum about a
  mouth: `J_i = (1/8π) ∮ ε_ijk x^j Ā^kl n_l dA` on ρ = 6a (flat-space integral; Ā decays as 1/ρ³).
- **Unequal spins** (spec, Fields): two more phantom components, carried as state (φ₁, Π₁, φ₂, Π₂), with seed `(φ₁, φ₂) = ε g(ρ) sin θ (cos ϕ, sin ϕ)`, `(Π₁, Π₂) = ε ϖ g(ρ) sin θ (−sin ϕ, cos ϕ)`
  in the mouth's frame, g the Ellis profile's derivative bump; ε fixed by shooting until J_A − J_B is as asked. The
  pair is odd through the join (it carries the difference). Matter: the three components' energy, momentum and stress
  add, all with sign −1.
- **Mouth mass (Ellis–Bronnikov drainhole).** The static, spherically symmetric phantom family has two parameters
  (n, m). Its spatial slice is conformally flat in an isotropic radius; mouth A's far-side mass is m, mouth B's is
  fixed by the solution (−m·e^{πm/√(n²−m²)} for the lone drainhole; the test helper derives it from the metric). The
  areal throat radius is the minimum of r(l). The scene asks mouth A's mass; mouth B's follows and is reported; a
  different asked B mass is a note, never silently used.
- **Time offset** (spec, Time offset): the solver's starting slice is t = f(x)/c with f = 0 away from mouth B and
  cΔ in a ball of radius R_B about it, a C² ramp of slope ≤ 0.8 between; mouths must be farther apart than
  1.25(c|Δ|/0.8 + R_A + R_B). Seed: the engine tier's four-metric sliced along f (γ_ij = g_ij − ∂_if ∂_jf at α = 1,
  β = 0 in the seed, K_ij from the tilt), then Hamiltonian and momentum solved together. Film time on the far side of B
  = solver time − f/c, carried with mouth B's cut sphere.
- **Mouths that move and turn.** Centre velocity = ∂_t of the cut sphere's centroid of the minimal-area sphere (stage
  2's throat finder), advanced each sync by the 26-point average of the test-body right-hand side on ρ = 1.5a;
  angular velocity of the frame = ½ curl of the shift averaged on the same sphere, starting from the scene's rate.
  `maprate` gains the frames' rotation: ∂_tT = v_o + Ω_o × (T − c_o) − J (v_m + Ω_m × (x − c_m)).
- **Fishbone–Moncrief torus**: constant specific angular momentum ℓ about a Kerr hole of mass M, spin a; inner edge
  r_in, polytrope p = Kρ^Γ (Γ = 4/3), enthalpy from FM (1976) eq. (3.6); boosted with the hole when it moves (the
  torus's velocity field composed with the hole's boost at the start). Emission for the renderer: thermal
  bremsstrahlung-like j ∝ ρ²T^½ e^{−hν/kT} with T from p/ρ, as the painted disk's `blackbody` for colour.

## Review focus

1. A wormhole scene with none of the new inputs: same solve; an old saved solve is refused, not misread. Test in Task 1.
2. A spinning mouth near the grid's coarse levels: the Bowen–York term's 1/ρ³ tail sampled onto level 0 must not seed
   constraint violation at box faces (residual at faces no worse than a hole of the same J). Test in Task 3.
3. A moving mouth that would cross a refinement box face within one sync: the boxes move first (assert < 1 cell per
   sync, else shorten the sync). Test in Task 6.
4. Time offset with the camera on the far side: the renderer's slice pick uses film time, not solver time; a still at
   film time t matches the same still with Δ = 0 up to the offset. Test in Task 5.
5. A torus that a mouth swallows: rest mass accounted (arrived + swallowed by each mouth + left = start, within 2%).
   Test in Task 8.

---

### Task 1: The inputs reach the solver, and old scenes stay the same

**Files:** `julia/MographSolverLib/src/MographSolverLib.jl` (`WORMHOLE_DOUBLES` 25 → 49: b; per mouth A then B:
centre 3, frame 9, velocity 3 (fraction of c), spin χ 1, mass 1, frame angular velocity 3 (rad per solver time);
then offset Δ (film s) 1; then 2 reserved = 0), `julia/MographSolver/src/Solve.jl` (`Wormhole` gains `v`, `spin`,
`mass`, `omega` per side and `offset`; keyword constructor defaults 0), `Mograph.Controls/Preview/Relativity/JuliaSolver.cs`
(`Prepare` packs the 49 doubles; the key hashes the first 25 doubles per wormhole when doubles 26–49 are all zero,
else all 49), `SolvedSpacetime.cs` (`Prepare`: refusals of spin, mass, offset, moving and turning mouths removed for
the Julia solver only; the C# solver keeps them with "use the Julia solver"); tests
`julia/MographSolver/test/stage3_inputs.jl`, `Mograph.Tests/JuliaSolverTests.cs`.

**Interfaces — produces:** `Wormhole(name, b, xa, xb; framea, frameb, va = ZERO3, vb = ZERO3, spina = 0.0,
spinb = 0.0, massa = 0.0, massb = 0.0, omegaa = ZERO3, omegab = ZERO3, offset = 0.0)`;
`has_stage3(w::Wormhole)::Bool`.

- [ ] Test (Julia) `stage-2 wormholes are read as before`: 25-double input padded to 49 with zeros gives a `Wormhole`
  equal field-by-field to today's; `has_stage3` false. A spin of 0.3 on A: `has_stage3` true.
- [ ] Test (C#) `AStage2Scene_KeepsItsKey`: the passage scene's key is the same string as today's (record today's in
  the test before changing `Prepare`); with spin on mouth A it differs. `ASavedSolve_LoadsForTheSameScene…` still
  passes.
- [ ] Test (C#) `TheCSharpSolver_RefusesASpinningMouth_NamingJulia`.
- [ ] Run, watch fail; implement; run, pass. Rebuild the library (`julia/build.sh` as today) before the C# tests.

### Task 2: The momentum constraint on the grids

**Files:** create `julia/MographSolver/src/Momentum.jl` (relaxation of W per grid, joins for W, sources), modify
`Wormholes.jl` (`relaxwormholedata` relaxes (u, φ, W) together; Ā from `totalabarw` + LW), `Kernels/relax.jl` (W
residual and update kernels), `StartData.jl` (`fillstart!` takes Ā including LW); test `test/momentum.jl`.

**Interfaces — produces:** `relaxmomentum!(gs, at, source, abar0, within; ct, maxsweeps) -> (W per grid, before,
after, sweeps)`; `momentumnorm(gs, within)` (rms of ∂_jĀ^ij − 8πS̃^i, by volume, as `hamnorm`).

- [ ] Test `a hole's Bowen–York curvature needs no correction`: one hole, p = (0.2, 0, 0): W relaxes to ≤ 1e-6 of
  |Ā_BY| everywhere outside 2 cells of the puncture; momentum norm unchanged.
- [ ] Test `a moving star's curvature matches the box solve`: the CPU multigrid Ā (today's `InitialData`) and the grid
  relaxation agree to 2% inside the box.
- [ ] Test `a hole near a wormhole satisfies both constraints` (stage 2 Task 4's second test, now with the momentum
  constraint actually solved across the join): momentum norm near the mouths ≤ near the hole, and ≤ 0.5× the norm
  without W.
- [ ] Run, watch fail; implement; run; full wormholes testset unchanged (W is not used without moving matter or spin:
  guard so stage-2 scenes take the old path).

### Task 3: Spinning mouths, spinning as one

**Files:** `Wormholes.jl` (spin terms in `totalabarw` per mouth from `Wormhole.spin`, J = χ b²/2 along ez, images
through the join), new `Measure.jl` (`admangular`, and `dragrate`: the angular velocity ω = −g_tϕ/g_ϕϕ of zero-angular-momentum
observers about the mouth's ez in the solved metric, averaged over ϕ on the equator at radius r), `Atlas.jl` (axial vector
through the join); test `test/spin.jl`.

**Interfaces — produces:** `admangular(s::Solved, f::Field, mouth::Int, radius)::V3`, `dragrate(s, f, mouth, r)::Float64`.

- [ ] Test `the data carry the angular momentum asked`: b = 2, mouths 40 apart, χ_A = χ_B = 0.2: ADM J about each
  mouth on ρ = 6a within 3% of χ b²/2 along ez; Hamiltonian and momentum norms ≤ the non-spinning case × 1.5.
- [ ] Test `frame dragging outside a slowly spinning mouth matches the engine tier`: evolve to t = 10 b (gauge
  settles); drag rate at r = 3b, 5b, 8b within 15% of the engine's `Wormholes.Omega` for the same state (values
  copied from a C# run into the test as constants, with the command that made them in a comment).
- [ ] Test `spin at the coarse levels does not seed violation` (Review focus 2): constraint at box faces ≤ that of a
  Kerr hole of the same J at the same place.
- [ ] Run, watch fail; implement; run, pass.

### Task 4: Unequal spins (the winding pair) and mouth mass

**Files:** `Kernels/common.jl` (`PH1 = 32`, `PP1 = 33`, `PH2 = 34`, `PP2 = 35`, nv 36 when a wormhole has
unequal spins; `F_WINDING = 64`), `Kernels/bssn.jl` (the pair's right-hand sides and matter terms, guarded by
`F_WINDING`), `Kernels/join.jl` (pair odd through the join), `Wormholes.jl` (seed and shooting on ε; drainhole seed
and shooting on m), `Light.jl` unchanged (the pair is not rendered); test `test/spin_unequal.jl`,
`test/drainhole.jl`.

**Interfaces — produces:** `drainhole(l; m, n) -> (r_areal, phi, alpha)` (test helper and seed), `mouthmass(s, f,
mouth)::Float64` (ADM mass from ψ's 1/ρ term on ρ = 6a–10a, fitted).

- [ ] Test `drainhole data match the exact slice`: m = 0.2, throat radius 2: ψ and φ within 1% of `drainhole` for
  a ≤ ρ ≤ 4a; `mouthmass` A within 3% of 0.2, B within 3% of the exact value; with m = 0 equal to stage 2's Ellis.
- [ ] Test `an asked B mass that the family cannot give is reported`: notes contain "mouth B's mass follows from A's".
- [ ] Test `unequal spins are held at the start`: χ_A = 0.3, χ_B = 0.1: ADM J per mouth within 5%; with χ_A = χ_B the
  pair's amplitude is 0 and the run is bit-for-bit the Task 3 run.
- [ ] Measure `how long the difference lasts` (report, not assert beyond "finite and recorded"): e-folding time of
  J_A − J_B at two resolutions; table in the stage report.
- [ ] Run, watch fail; implement; run, pass.

### Task 5: Time offset (the tilted slice)

**Files:** create `julia/MographSolver/src/Offset.jl` (f(x), the seed slicing of the engine four-metric, coupled
Hamiltonian + momentum relaxation on a non-conformally-flat seed, film-time conversion `filmtime(s, x, t)`, the
time-machine stop), modify `Solve.jl` (bodies' starting places moved along their velocities by f; "this wormhole has
become a time machine at film time t: from here the equations have no single answer"), `Light.jl` (slice pick and
the header carry f per mouth: 1 float per mouth in a reserved slot), `Kerr.metal` `nrTrace` (time of a ray on B's far
side converted by f); test `test/offset.jl`, C# `JuliaSolverTests.AnOffsetWormhole_ShowsTheEarlierSide`.

- [ ] Test `a ray through an offset wormhole arrives Δ apart`: Δ = 2 film s, mouths 40 apart; two light pulses (null
  test bodies) through the throat and round the outside: arrival-time difference matches the engine tier's to 5%.
- [ ] Test `too little room is refused`: mouths 1.1 × the needed distance apart: refused at the start with the
  time-machine message naming film time 0.
- [ ] Test (Review focus 4) `stills agree up to the offset`.
- [ ] Run, watch fail; implement; run, pass.

### Task 6: Mouths that move and turn

**Files:** `Atlas.jl` (`MouthCut` gains `omega::V3`; `maprate` with rotation; mutable centres/frames per sync),
`Wormholes.jl` (boosted Ellis seed and Π from the boost; mouths advanced each sync; re-centre on the neck when off by
> 0.1 b), `Evolve.jl` (`regrid!` rebuilds joins; sync shortened if a mouth would move ≥ 1 cell), `Light.jl` (header:
per slice, per mouth, 16 floats — the fixed block becomes per slice; `LIGHT_MOUTH` unchanged in size, header version
bumped), `Kerr.metal` (`nrCross` reads the slice's mouths), `MographSolverLib.jl` (`mg_cross` with slice index),
`SolvedSpacetime.cs` (`CrossLight` mirror per slice); tests `test/moving.jl`, C# `JuliaSolverTests`.

- [ ] Test `a mouth near a hole falls toward it` (stage 2's Task 6 test): hole m = 1 at 10 from mouth A, 2 s: A's
  centre moves toward the hole by the test-body amount ± 30%; constraint near the mouth ≤ 3× the resting case.
- [ ] Test `a mouth given a starting velocity keeps it`: v_A = 0.3 c, lone wormhole: after 4 b the centre has moved
  0.3 × 4 b ± 10%; throat radius history within 5% of the resting wormhole's over the same proper time.
- [ ] Test `a turning mouth turns`: Ω_A = 0.05 /b about ez: frame angle after 4 b within 10%; rays through still
  match `nrCross` mirror (CPU vs C# vs header) to 1e-5.
- [ ] Test `regrid keeps the join` and (Review focus 3) `a fast mouth never jumps a cell`.
- [ ] Test (C#) `RaysThroughAMovingMouth_MatchTheEngineTier`: median direction error < 1°, worst < 4°.
- [ ] Run, watch fail; implement; run, pass.

### Task 7: Bodies, holes and the camera through moving, spinning mouths

**Files:** `Wormholes.jl` (`cross!` uses the mouths at the crossing time and `maprate` with rotation),
`Solve.jl` (`track!`), C# `Gravity.Track` carry in solved renders uses per-slice mouths; test `test/through3.jl`.

- [ ] Test `a test body through a spinning, moving wormhole as in the engine tier`: exit place within 5% of b,
  direction within 3°, crossing time within 5%.
- [ ] Test `a small hole through a spinning wormhole`: exactly one of "went through" / "was caught" is said; the
  throat history is recorded.
- [ ] Run, watch fail; implement; run, pass.

### Task 8: The solved accretion disk

**Files:** create `julia/MographSolver/src/Torus.jl` (FM torus: `fmtorus(hole::Body; rin, rmax, gamma = 4/3,
rhomax)` → node fills for D, S_i, τ; boxes that hold the torus at the hole's level), modify `Solve.jl` (a `disk`
input on a hole body: `Body(...; torus = (rin, rmax, rhomax))`), `MographSolverLib.jl` (BODY_DOUBLES gains 3 torus
doubles, zero = no torus; key unchanged when zero), `Light.jl` (fluid density and temperature in the light data when
any torus exists: 2 more halves per node, flagged in the header), `Kerr.metal` `nrTrace` (emission and absorption
march through the solved gas; the painted disk layer is not drawn for a hole that has a solved torus),
`Mograph.Controls` `AccretionDiskLayer` gains `solved: bool` (default false = painted, as today); tests
`test/torus.jl`, C# `JuliaSolverTests.ASolvedDisk_Renders`.

- [ ] Test `a torus round a hole at rest keeps its shape for ten inner orbits`: density-weighted radius and height
  within 5%; rest mass within 1% (outflow to the atmosphere counted).
- [ ] Test `a torus round a hole moving at 0.7 c`: same, measured in the hole's rest frame.
- [ ] Test (Review focus 5) `a disk carried through a wormhole is accounted`: arrived + swallowed (A, B) + left =
  start within 2%; reported in the notes as the spec says.
- [ ] Render check: a still of the torus round a hole at 0.7 c, `--final --numerical`, against the painted disk by
  eye; the stage report shows both.
- [ ] Run, watch fail; implement; run, pass.

### Task 9: The stabiliser table, the full suite, and the stage report

- [ ] Lifetime of the throat (|r − b| < 10% b) against χ ∈ {0, 0.1, 0.2, 0.4, 0.6} for a lone wormhole at Normal
  quality, two resolutions: table of lifetimes and e-folding times (spec stage 3: "lifetime of the throat against
  spin (the stabiliser question), reported as a table").
- [ ] Full Julia suite (CPU and Metal), C# `Mograph.Tests` (JuliaSolverTests and the rest), bit-for-bit tests, and
  `passage.mgsolve` loads and renders one frame identical to before (framemd5).
- [ ] Stage report in `docs/superpowers/reports/2026-12-xx-solved-tier-stage3.md`: checks passed/failed/not run,
  the tables, timings, rulings, deferred minors.
