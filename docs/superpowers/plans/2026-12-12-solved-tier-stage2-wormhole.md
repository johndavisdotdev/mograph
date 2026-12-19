# Solved tier, stage 2: the phantom field and joined spheres — implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans (inline; John chose all five stages).
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A wormhole (ℓ = 0, massless, non-spinning, no time offset) solved from the field equations with a phantom
scalar field, with light, test bodies and black holes passing through it, and a video export; then John's film.

**Architecture:** The outer chart loses a ball around each mouth; the two balls' surroundings are identified by an
inversion composed with the antipodal map (the engine tier's point-to-opposite-point join). Grid nodes just inside
each ball are *joined nodes*, filled every Runge–Kutta stage from the other mouth's surroundings with the tensor
rules; deeper nodes are frozen. The phantom field (φ, Π) is two more state variables whose stress–energy enters the
BSSN right-hand side with sign −1. Starting data are relaxed on the same grids with the same joins.

**Tech stack:** .NET 11, Metal compute (`NR.metal`, `MetalCompute`), xUnit; ffmpeg at `/opt/homebrew/bin/ffmpeg`.

**Spec:** `docs/superpowers/specs/2026-12-12-wormholes-solved-tier-design.md`

## Global constraints

- `Directory.Build.props` is not opened or changed. No commits unless John asks.
- Single precision on the GPU; state is `float`, snapshots `half`.
- Scenes without wormholes must solve exactly as after stage 1 (golden tests pass unchanged).
- What stage 2 cannot hold is refused with a message naming the stage that brings it, never solved as something
  else: throat length ℓ > 0 (stage 4), mouth mass or spin (stage 3), time offset (stage 3), keyed b/ℓ/offset.
- Geometric units in the solver (G = c = 1); scene units = solver units; film time × `LightSpeed` = solver time.

## The mathematics every task uses

- Mouth `m` of a wormhole has centre `c_m`, frame `F_m` (columns Ex, Ey, Ez) and conformal radius `a = b/2`.
- **Join map** from mouth `m`'s surroundings to the other mouth `o`'s:
  `T(x) = c_o + F_o · ( −(a²/ρ²) · F_mᵀ (x − c_m) )`, `ρ = |x − c_m|`. It is its own inverse (with m ↔ o), conformal
  with factor `Ω = a²/ρ²`, orientation-preserving. Jacobian `J = ∂T/∂x = −Ω F_o (1 − 2 n nᵀ) F_mᵀ`, `n` the unit
  radius in mouth m's frame. Sphere ρ = a ↔ sphere ρ′ = a.
- **Evolved** nodes: ρ ≥ a_in for both mouths, `a_in = a − w`, `w = 4·h_f` (h_f the finest spacing at the mouth).
  **Joined** nodes: a_in − 3·h_f ≤ ρ < a_in (stencils are along the axes, ±3). **Frozen** nodes: deeper. The band a_in ≤ ρ ≤ a²/a_in is
  covered twice (once near each mouth); reports and renders use ρ ≥ a only. A donor point T(x) of a joined node has
  ρ′ > a²/a_in, so its 6-point stencil (±3 cells) lies wholly in evolved nodes: needs `a²/a_in − a_in ≥ 3·h_f·√3 + h_f`.
  Mouth centres ask for spacing `a/16` (Centre.Spacing; with a/8 the joined band would reach the ball's centre, whose
  donors are at infinity), reach `1.5·a²/(a_in − 3h_f)`. Mouths must be at least 2.5 × the sum of their donor reaches
  `a²/(a_in − 3h_f)` apart.
- **Fill rules** at a joined node x with x′ = T(x), fields with a prime read at x′:
  - scalars α, K, Π: as read. φ: `φ = φ′ + s·P`, `P = √π/2` (the field's period round the handle), s = +1 filling
    mouth A's nodes, −1 filling mouth B's.
  - physical γ_ij = γ̃_ij/χ and K_ij = (Ã_ij + γ̃_ij K/3)/χ: `γ = Jᵀ γ′ J`, `K_ij = Jᵀ K′ J`; then split again
    (χ = det γ^(−1/3), γ̃ = χγ, K = γ^ij K_ij, Ã = χ(K_ij − γ_ij K/3)).
  - β: `β = J⁻¹ (β′ + ∂_t T)`, where `∂_t T` is the map's time derivative at fixed x (from the mouths' velocities).
  - Γ̃^i: recomputed at joined nodes from the filled γ̃ by differences where the stencil allows (ρ ≥ a_in − 1.5 h_f·√3),
    else by pushing Γ̃′ with J⁻¹ plus the conformal map's inhomogeneous term (closed form for an inversion).
  - fluid (when present): D, τ, DX_s scale by |det J| (densitized); S_i = Jᵀ S′.
- **Phantom field:** `∂_t φ = β^k ∂_k φ − αΠ`, `∂_t Π = β^k ∂_k Π − α D²φ − D^iα D_iφ + αKΠ`. Matter, sign −1:
  `ρ = −½(Π² + D_iφ D^iφ)`, `S_i = +Π D_iφ`, `S_ij = −(D_iφ D_jφ + ½γ_ij(Π² − D_kφ D^kφ))`.
- **Exact Ellis** (the check): ψ² = 1 + a²/ρ² (χ = (1 + a²/ρ²)⁻²), φ = (arctan(l/b) − π/2)/√(4π) with
  `l = ρ − a²/ρ`, α = 1, β = 0, K_ij = 0.
- **Starting data** (K_ij from holes only; mouths at rest; Π = 0): unknowns u (ψ = ψ_p + u, ψ_p the holes' 1/2r
  terms) and φ. Equations: `∇²u = π|∂φ|²ψ − ⅛ Ā² ψ⁻⁷ − 2πψ⁵ρ_fluid`, `∇²φ = −2 ∂ψ·∂φ/ψ`. Joined nodes:
  `ψ(x) = (a/ρ) ψ(T x)` (then u = ψ − ψ_p), φ as above. Seed: `ψ = √(1 + Σ_mouths a²/ρ_m²) · ψ_holes`, φ = g(ρ_A) −
  g(ρ_B), g the Ellis profile. The holes' Bowen–York Ā_ij is corrected by a vector potential W (Ā = Ā_BY + LW,
  `∇²W^i + ⅓∂^i ∂_k W^k = 0` outside, joined by `Ā_ij(x) = (a/ρ)²·Jᵀ-transform` of the total Ā) so that the momentum
  constraint holds across the joins.
- **Lapse at the start:** α = (ψ/ψ₀)⁻², ψ₀ the conformal factor solved with the same φ and no holes (a function on
  the joined space, 1 with no holes; ψ^(−2) alone is not).

## Review focus

1. A wormhole whose mouths are closer than the overlap allows (bands of the two mouths intersect): refused with a
   message, not solved wrongly. Test in Task 1.
2. A puncture's place inside a mouth's ball: its tracked place, boxes and horizon search move to T(x). Test in Task 7.
3. Two wormholes, or a wormhole plus stars: joins compose; fluid crossing a join keeps its rest mass to 2%. Test in
   Task 7 (two wormholes: starting residual only).
4. Regridding while joined-node tables exist: tables are rebuilt for the new grids. Test in Task 6.
5. A render whose camera is inside a mouth's ball: the camera is moved through the join. Test in Task 8.

---

### Task 1: The atlas

**Files:** Create `Mograph.Controls/Preview/Relativity/Atlas.cs`; test `Mograph.Tests/AtlasTests.cs`.

**Interfaces — produces:**
- `record struct MouthCut(D3 C, D3 V, D3 Ex, D3 Ey, D3 Ez, double A, double AIn, int Wormhole, int Side)`
- `sealed class Atlas(IReadOnlyList<MouthCut> mouths)`: `Mouths`; `int Other(int m)`; `D3 Map(int m, D3 x)`;
  `void Jacobian(int m, D3 x, Span<double> j9)`; `D3 MapRate(int m, D3 x)` (∂_t T); `int Inside(D3 x, double radius)`
  (index of the mouth with ρ < its radius factor, else −1; `InsideA`, `InsideAIn` helpers);
  `(D3 X, int Crossings) Resolve(D3 x)` (maps until outside every ball of radius AIn, at most 4 times);
  `static string? Check(IReadOnlyList<MouthCut>)` (null, or why these mouths cannot be held);
  `const double Period = 0.886226925452758` (√π/2).
- `JoinTable.Make(Grid g, GridSet gs, Atlas atlas, int nv)` → `(int Count, nint Buffer)`: per joined node of `g`:
  destination index, donor grid index, donor interpolation row (as `TransferTable`: 3 × 8 floats), J (9), ∂_t T (3),
  φ shift, flags. Donor = finest grid holding T(x) whose stencil is evolved.

- [ ] Tests: `Map` is its own inverse to 1e-12; `Jacobian` equals differences of `Map` to 1e-6; JᵀJ = Ω²·1;
  det J > 0; sphere ρ = a maps to sphere ρ′ = a with n → −n in the frames; exact Ellis ψ and φ satisfy the fill rules
  (ψ(x) = (a/ρ)ψ(Tx), φ(x) = φ(Tx) + P) to 1e-12; `Check` refuses mouths 2.2·a apart and accepts 6·a.
- [ ] Run, watch fail; implement; run, pass.

### Task 2: Joined nodes on the GPU

**Files:** `NR.metal` (kernel `join`, struct `JNU {int count, nv, N, flags}`), `GridSet.cs` (`Atlas? Atlas`,
`JoinTabs`, `Join(bt, buf)` called inside `Sync` after the edge fills; frozen-node mask: `flags & 16` and a per-grid
mask buffer read by `bssn_rhs`/`rk_update` so frozen and joined nodes get zero right-hand side); test
`Mograph.Tests/JoinTests.cs`.

- [ ] Test `ExactEllis_IsAFixedPointOfTheJoin`: one wormhole (b = 2, mouths 12 apart), level 0 96³ + boxes; fill
  every grid with exact Ellis about each mouth *in its own neighbourhood* (ρ_m < 3a; elsewhere anything smooth); run
  `Join`; joined nodes equal the exact fields (χ, γ̃, Ã = 0, K = 0, α, φ) to 2e-4 relative.
- [ ] Test `AVectorAndATensor_CrossTheJoin`: analytic β and K_ij fields defined on both sides consistently
  (pull-back of a smooth field near B); filled values match to 1e-3.
- [ ] Implement; golden tests unchanged.

### Task 3: The phantom field in the evolution

**Files:** `NR.metal` (`#define PH 30`, `#define PP 31`, `NV 32`; `flags & 32`: phantom on; its right-hand sides and
its matter terms inside `bssn_rhs`; KO dissipation and advection as the other variables; Sommerfeld for φ − φ_∞ = 0,
Π), `GridSet.cs` (nv = 32 when a wormhole is present), `SolvedSpacetime.cs` (state size).

- [ ] Test `AScalarWave_InFlatSpace_Travels` (`PhantomTests.cs`): no bodies, a small Gaussian pulse of φ (amplitude
  1e-4, so gravity is negligible): after t = 4 the pulse matches the spherical-wave solution to 2%; constraint stays
  < 1e-6.
- [ ] Test `PhantomEnergy_IsNegative`: with the same pulse at amplitude 0.05, the Hamiltonian constraint computed
  *with* the matter terms stays < 1e-3 over t = 2 while with the sign flipped (debug flag) it does not.
- [ ] Implement; golden tests unchanged (phantom off ⇒ identical code path: `flags & 32` guards).

### Task 4: Starting data with a wormhole

**Files:** Create `Mograph.Controls/Preview/Relativity/InitialDataRelax.cs` (move `RelaxStartingData` here; add the
φ equation, the join fills between sweeps, the second solve for ψ₀, the vector potential W for holes' momenta),
`NR.metal` (`relax_res` gains φ and W slots; `join_data` kernel for ψ, φ, W), `SolvedSpacetime.cs` (`Solve(...,
IReadOnlyList<DynamicWormhole>? wormholes = null)`, refusals from Global constraints, `FillStart` for φ, Π, α).

- [ ] Test `EllisData_MatchTheExactSolution` (`WormholeDataTests.cs`): b = 2, mouths 80 apart: ψ² within 1% of
  1 + a²/ρ² for a ≤ ρ ≤ 4a about each mouth; φ within 1% of exact (up to the additive constant); Hamiltonian
  residual after relaxation < 2e-2 × before or < 1e-5.
- [ ] Test `AHoleNearAWormhole_SatisfiesBothConstraints`: hole (m = 0.3, speed 0.3 c toward mouth A, 6 from it):
  Hamiltonian and momentum constraint norms near the mouths no larger than near the hole.
- [ ] Test `Unsupported_IsRefused`: ℓ = 1, or mouth mass 0.1, or offset 1 → `InvalidOperationException` naming the
  stage.
- [ ] Implement. If the coupled relaxation stalls (residual > 0.98 × last for 300 sweeps above the target), fall
  back to Newton on the same grids (linearise, relax the linear problem) and say which was used in the notes.

### Task 5: The evolved wormhole

**Files:** `SolvedSpacetime.cs` (`Throats`: per wormhole per sync `(time, areal radius, lapse, centre)`; events
"radius halved/doubled", "a horizon formed at mouth A of W", "W pinched off"; `ThroatRadius(m)` = √(min over
coordinate spheres a_in ≤ ρ ≤ a²/a_in of area/4π), area by the horizon finder's quadrature with the solved metric;
pinch-off = radius < 0.05 b or lapse at the neck < 0.05; horizon at a mouth = `HorizonFinder` about the mouth with
guess 1.5a, sampling through `Atlas.Resolve`), `Horizons.cs` (sampler takes resolved points).

- [ ] Test `Ellis_HoldsItsRadius_ThenDeparts` (`WormholeEvolutionTests.cs`): b = 2, mouths 16 apart, Draft-like
  grid: |r/b − 1| < 1% until t₁; report t₁ and the fitted e-folding time τ of |r − b|; assert t₁ ≥ 3 b and
  0.3 b < τ < 3 b.
- [ ] Test `Departure_ConvergesWithResolution`: τ at two resolutions (h, h/1.5) differs by < 15%.
- [ ] Test `HoleOnlyScenes_AreUnchanged`: the stage-1 refined one-hole test's numbers with `wormholes: []` equal
  those with `null`.
- [ ] Implement.

### Task 6: Mouths that move

**Files:** `SolvedSpacetime.cs` (mouth centres advanced with `TestRHS` in the metric averaged over the sphere
ρ = 1.5a (26 points); re-centre on the neck — the centroid of the minimal-area sphere found in Task 5 — when they
differ by > 0.1 b; join tables rebuilt each sync and after `Regrid`; ∂_t T from the centres' velocities),
`GridSet.cs` (`Regrid` rebuilds joins; newly evolved nodes were joined nodes one sync earlier — assert the move per
sync < 1 cell).

- [ ] Test `AMouthNearAHole_FallsTowardIt`: hole m = 1 at 10 from mouth A, 2 s: the mouth's centre moves toward the
  hole by the test-body amount ± 30%; constraint near the mouth stays within 3× the resting case.
- [ ] Test `Regrid_KeepsTheJoin`: force a regrid; exact-Ellis fixed-point test of Task 2 still passes on the new
  grids.
- [ ] Implement.

### Task 7: Bodies through

**Files:** `SolvedSpacetime.cs` (`Track`: a test body or puncture with ρ < a about a mouth is moved to T(x), its
velocity/momentum by J; `BodySample.Turn`/`Sheet` not used — the solved tier has one outer chart; events "went
through W" / "was caught when W closed"; `Centres()` uses resolved places), `Atlas.cs`.

- [ ] Test `ATestBody_GoesThrough_AsInTheEngineTier`: lone wormhole b = 2, body aimed at mouth A at 0.5 c: exit
  place and direction at mouth B against `Dynamics` (engine tier) within 5% of b and 3°, crossing time within 5%.
- [ ] Test `ASmallHole_GoesThrough`: m = 0.15 b at 0.6 c from 4 b: reports whether it emerged (event) and the
  throat radius history; asserts no crash, the puncture is on the finest level throughout, and exactly one of the
  two events is raised.
- [ ] Test `TwoWormholes_StartingDataSettle` and `Fluid_CrossesAJoin` (rest mass within 2% after crossing).
- [ ] Implement.

### Task 8: Light through, and the camera

**Files:** `SolvedSpacetime.cs` (`LightData` header gains the mouths: per slice, per mouth: centre, frame, a;
`SampleLight` unchanged in role; new `CrossLight(ref D3 x, ref D3 p, header, slice)` mirror), `Kerr.metal`
(`nrTrace`: after each step, if ρ < a about a mouth: x → T(x), p → J⁻ᵀ p, with the mouth data of the slice at the
ray's time; step size capped at 0.25·(ρ − a_in) near a mouth), `KerrPreview.cs` (solved light allowed with
wormholes when the solve holds them; camera inside a ball is moved through), `SolvedSpacetime.TakeSnapshot` (box
snapshots holding a mouth use a stride with 2·stride·h ≤ a − a_in + 3h).

- [ ] Test `CrossLight_MirrorsTheAtlas`: CPU mirror equals `Atlas.Map`/J⁻ᵀ to 1e-5.
- [ ] Test `RaysThroughEllis_MatchTheEngineTier`: 16 × 9 rays from a camera at 10 b toward mouth A, traced on the
  CPU through the stored slices at t = 0 against `Wormholes` (engine tier) exit directions: median error < 1°,
  worst < 4° (grazing rays excluded as the engine check does).
- [ ] Render check: `--capture … --final --numerical --solve draft` on a wormhole scene vs the engine render by eye
  and `--check-rays`.
- [ ] Implement.

### Task 9: Video export

**Files:** Create `Mograph/FilmRender.cs`; modify `Mograph/MainWindow.Offline.cs`, `KerrPreview.cs` (reuse uploaded
slices when `LightData` returns the same arrays).

`Mograph project.json --render-film out.mp4 [--fps 30] [--size 1920x1080] [--numerical] [--solve q] [--from s] [--to s]`:
solve once if asked, render each frame with the final-quality path, pipe raw RGBA frames to ffmpeg
(`-f rawvideo -pix_fmt rgba -s WxH -r fps -i - -c:v libx264 -pix_fmt yuv420p -crf 16`). Missing ffmpeg → message and
exit code 2. Progress line every 10 frames.

- [ ] Test (`FilmRenderTests.cs`): `FfmpegArguments(1920, 1080, 30, "out.mp4")` is the string above; missing binary
  path → `FileNotFoundException` with "ffmpeg".
- [ ] Check: a 1 s, 640×360 film of the one-hole scene plays (ffprobe: 30 frames, h264, yuv420p).

### Task 10: The film

- [ ] Scene (scratchpad project, then saved where John can open it): wormhole b, mouths apart along x; camera
  beyond mouth B looking at it; hole beyond mouth A moving toward it; stars. `LightSpeed` chosen so the story fills
  30 s.
- [ ] Search (script over `Solve`, Draft): hole mass m/b ∈ {0.1, 0.15, 0.2, 0.3}, speed ∈ {0.5, 0.7, 0.85} c, start
  distance ∈ {3, 5, 8} b: record for each whether the hole emerged, when the throat pinched off, and the margin
  between the two. Pick the passage that finishes latest before pinch-off; if none passes, the film shows the
  capture and the report says so.
- [ ] Solve the chosen case at High; render 900 frames 1920×1080 at 30 fps; ffprobe the result; look at frames
  0, 300, 600, 899.
- [ ] Stage report: checks passed/failed/not run, timing table, the search table, rulings, deferred minors.
