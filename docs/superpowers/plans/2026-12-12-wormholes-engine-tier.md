# Wormholes (engine tier) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `WormholeLayer` whose two spinning, massive, free-falling mouths and throat are part of the engine's
metric, so light, bodies and the camera move through it alongside black holes.

**Architecture:** One C# file (`Wormholes.cs`) holds the wormhole's description and all of its maths in double
precision; it is the reference the tests check. `Kerr.metal` mirrors the same metric in the ray stepper. `Gravity.cs`
and `Dynamics.cs` call into `Wormholes.cs` for the camera and for bodies. The throat is charted space inside each
mouth's coordinate ball; the only special event is the identification at mid-throat.

**Tech Stack:** .NET 11, C#, Avalonia 12, Metal Shading Language (runtime-compiled), xUnit.

**Spec:** `docs/superpowers/specs/2026-12-12-wormholes-design.md` (revision 3)

## Global Constraints

- A scene with no wormhole renders and simulates exactly as before: every new code path is behind `nWorm > 0` /
  `worms.Count > 0`.
- Geometric units, G = c = 1. Photon state: x, covariant p with p_T = −1, T; rays traced back in time.
- No commits unless John asks. No changes to `Directory.Build.props`.
- At most 4 wormholes on the GPU; at most 8 mid-throat crossings per ray.
- |spin| ≤ 0.95; radius 0.1–20; length 0–50; offset ±60 s; mouth mass −10–50.
- Final renders with the numerical option on fall back to this tier while a wormhole is visible.

## Fixed maths (all tasks use exactly this)

Per mouth: centre c, frame E (columns ex, ey, ez; ez = spin axis), spin χ, mass m, velocity v. Per wormhole: b, ℓ.

**Ball chart.** ρ = |x − c|, n = (x − c)/ρ, ρ₀ = b/2, shell width w = (b/2)(√(1 + ℓ/b) − 1) for ℓ ≤ 1.25 b, else b/4;
ρ_in = ρ₀ − w.
- ρ ≥ ρ₀: A = S = 1 + b²/(4ρ²); s = ρ − b²/(4ρ); r = ρS.
- ρ_in ≤ ρ < ρ₀: S = b/ρ, r = b, s = 0; with u = ρ₀ − ρ, A = 2 + 4u/b + k u², k = 0 if ℓ ≤ 1.25 b else
  192(ℓ/2 − 5b/8)/b³; proper depth into the throat d(u) = 2u + 2u²/b + k u³/3 (d(w) = ℓ/2). A and S are C¹ at ρ₀.
- Spatial metric about one mouth: γ_ij = A² n_i n_j + S² (δ_ij − n_i n_j).
- Several mouths (as built): γ^{ij} = Ω⁻² [δ^{ij} − (1 − S²/A²) n^i n^j], Ω = Π_m S_m over every mouth, the bracket for
  the mouth whose ball holds the point (none outside). A product, not the sum of deviations first planned: the sum
  goes negative deep in a long throat.

**Spin.** J_side = χ b²/2, J_T = (J_A + J_B)/2, J(s) = J_T + (J_side − J_T) smoothstep(s/b); ω = 2J/r³;
β = −Σ_m ω_m ez_m × (x − c_m). Inside the ball ω = 2J_T/b³.

**Mouth mass.** f_m = 2U, U = (m/b) atan(b/s) for s > 0, U = πm/(2b) inside the ball; null vector from the flat unit covector l = n by
k^i = γ^{ij} l_j / √(γ^{ij} l_i l_j) (the rule every body's Kerr–Schild covector follows in this chart). Horizon when f ≥ 1 at the surface, i.e. m ≥ b/π.

**Dipole.** φ_d = Σ_m D_m·n_m / r_m². With G_m = ∇φ_ext at mouth m (bodies and other wormholes' mouth masses, flat
formula at the mouth centre), q = √2 ℓ/b, den = π cosh q + (√2 + π²/(4√2)) sinh q, t_far = 1/(3 den),
t_near = t_far (cosh q + π sinh q/(2√2)):
D_A = b³ [t_near G_A − t_far E_A E_Bᵀ G_B], D_B = b³ [t_near G_B − t_far E_B E_Aᵀ G_A].

**Hamiltonian.** H = ½[−(1 + β·p)² + (1 + 2φ_d) γ^{ij} p_i p_j] − ½ Σ f L² + φ_d, L = 1 + k·p, the sum over bodies and
mouth masses. dx/dλ = ∂H/∂p, dT/dλ = (1 + β·p) + Σ f L − 2φ_d, dp/dλ = −∇H.

**Identification (mid-throat).** A state reaching ρ = ρ_in of mouth X continues on mouth Y's inner sphere:
local n_Y = −n_X; a contravariant vector with local components v = v_r n + v_t becomes radial component reversed
relative to the outward normal and tangential part negated, i.e. world map R = E_Y · Rot_π(n_X,local) · E_Xᵀ for
directions. As built, the 4-vector's components in the frame of the observer riding mouth X at the crossing point
(4-velocity from the mouth's velocity, legs n, t₁, t₂ made orthonormal under the full metric there) become its
components in mouth Y's frame with the legs carried by R; a photon is then rescaled to p_T = −1 and its energy
factor kept. This gives the Doppler and gravitational shifts through the throat. Time: backward-traced ray entering A leaves B with film time + Δ; entering B, − Δ.

**Clocks.** rate_m = √(1 − v² − Σ_bodies f_i (l_i·U)² − π m/b) (clamped at 0), U = (1, v); τ_m = ∫ rate dt;
Δ(t) = Δ₀ + τ_A(t) − τ_B(t).

## Review Focus

- A mouth placed inside another mouth's ball, or the two mouths of one wormhole overlapping: must not produce NaNs;
  the overlapping wormhole is ignored with a status message.
- Throat radius or length keyed through 0.1 / 0 mid-film: chart functions stay finite at ℓ = 0 (w = 0, no shell).
- Camera starting (film time 0) inside a ball: frame is finite; no crossing is counted until the inner sphere.
- A ray grazing the inner sphere tangentially: ends within the crossing cap, never loops forever.
- Loading a project saved before this change, and one with a wormhole whose file lacks new fields: both load.

---

### Task 1: The maths core and its tests

**Files:** Create `Mograph.Controls/Preview/Wormholes.cs`, `Mograph.Tests/Mograph.Tests.csproj`,
`Mograph.Tests/WormholeMathTests.cs`; modify `Mograph.slnx`, `Directory.Packages.props` (xunit, xunit.runner.visualstudio,
Microsoft.NET.Test.Sdk), `Mograph.Controls/Mograph.Controls.csproj` (`InternalsVisibleTo` Mograph.Tests).

**Produces:**
- `record struct MouthState(D3 C, D3 Ex, D3 Ey, D3 Ez, double Spin, double Mass, D3 V)`
- `sealed record WormholeState(string LayerId, double B, double L, MouthState A, MouthState Bm, double Offset)` with
  `Mouth(int side)`, `Rho0`, `RhoIn`, `Shell`, `K`
- `static class Wormholes`:
  - `(double A, double S, double s, double r) Chart(WormholeState w, double rho)`
  - `double[,] InverseMetric(IReadOnlyList<WormholeState> ws, IReadOnlyList<GravityBody> bodies, D3 x)` (4×4, index 0 = T)
  - `double[,] Metric(...)` (its inverse), `double Norm(..., D3 x, double vt, D3 v)`
  - `(D3 dx, D3 dp, double dT) Rhs(ws, bodies, D3 x, D3 p)` (central-difference gradient of H)
  - `bool Cross(WormholeState w, int side, ref D3 x, ref D3 p)` (identification of a covariant momentum)
  - `D3 CrossVector(WormholeState w, int side, D3 xAtInner, D3 v)`, `Quaternion CrossRotation(w, side, xAtInner)`
  - `(D3 DA, D3 DB) Dipoles(w, D3 gA, D3 gB)`, `double ClockRate(w, side, bodies)`
  - `int InsideBall(ws, D3 x, out int side)` (index of the wormhole whose ball contains x, or −1)
  - `TraceResult Trace(ws, bodies, D3 x, D3 p, int maxSteps)` (RK4 reference tracer for tests: final x, p, T, crossings)
- GPU struct `GpuWorm` (10 × Vector4: a, aex, aey, aez, b, bex, bey, bez, k, d) and `WormholeState.Gpu(D3 dA, D3 dB, double delta)`.

- [ ] Tests first (`WormholeMathTests`), each failing for lack of the type:
  - `Chart_IsContinuousAtSurface`: A, S equal from both sides at ρ₀ for (b, ℓ) ∈ {(1,0),(1,0.5),(2,7)}; S′ continuous; d(w) = ℓ/2.
  - `Deflection_MatchesQuadrature`: b = 1, h ∈ {1.5, 3, 10}: traced deflection vs 2∫ h dl/(r²√(1 − h²/r²)) − π, tolerance 1e-3.
  - `Ray_ThroughThroat_ComesOutAndReverses`: h = 0.5 enters A, exits B (crossings = 1), reversed ray returns within 1e-3.
  - `Hamiltonian_StaysZero_AndLzConserved_WithSpin`: χ_A = χ_B = 0.6, through-going ray: |H| < 1e-4, L_z about ez (mouth frame) within 1e-3 on each side and equal across.
  - `Cylinder_TransitMatchesClosedForm`: ℓ = 4b, χ = 0: angle advanced inside the shell = Λℓ/(b²|p_l|) within 1e-2.
  - `MouthMass_HorizonThreshold`: f at surface = πm/b.
  - `Dipole_FactorAtZeroLength`: t_far = 1/(3π), t_near = 1/(3π).
  - `ClockRate_PotentialAndSpeed`: v = 0.6 → 0.8; at rest with a body of M = 1 at distance 10 → ≈ √(1 − 0.2).
  - `NoWormholes_NormMatchesGravityNorm`.
- [ ] Implement; `dotnet test Mograph.Tests` passes.

### Task 2: The layer, UI, persistence, agent

**Files:** modify `Mograph.Controls/Layers/Layers.cs`, `LayersPanel.cs`, `LayerInspector.cs`,
`Mograph/MainWindow.Layers.cs`, `Mograph/MainWindow.Agent.cs`, `Mograph/Agent/AgentChatPanel.cs`.

**Produces:** `enum WormholeMotion { Free, Keyframed }`; `sealed class WormholeLayer : Layer` with `Radius`, `Length`,
`Offset`, `Motion`, per mouth (`A`, `B` of type `WormholeMouth`): `Position`, `Velocity`, `Rotate` (Vector3), `Spin`,
`Mass`; sim outputs `SimPosition`, `SimVelocity`, `SimMass` (nullable) per mouth and `SimOffset`; `WormholeState State()`
using sim values when present. Param ids: `radius`, `length`, `offset`, and `a.`/`b.` + `tx ty tz vx vy vz rx ry rz spin mass`.

- [ ] Layer class; menu item "Wormhole (two mouths joined by a throat)" with the spec's defaults (B frame turned half a
  turn about the joining line, i.e. rotate x = 180 for the default +x placement); inspector motion choice and
  read-only clock/mass line; save/load kind `"wormhole"`; agent kind name and prompt sentence.
- [ ] Test `WormholeLayerTests`: params round-trip; ranges clamp (spin 2 → 0.95, radius 0 → 0.1); `State()` frames
  orthonormal; default B frame = Rot_x(180°).
- [ ] `dotnet build` clean; `dotnet test` passes.

### Task 3: Light in the kernel

**Files:** modify `Mograph.Controls/Preview/Kerr.metal`, `SceneCompiler.cs`, `KerrPreview.cs`, `MetalInterop.cs`.

**Consumes:** `GpuWorm`, `WormholeLayer.State()`, `Wormholes.Dipoles`, `Wormholes.InsideBall`.

- [ ] `struct Worm` (buffer 21), `nWorm` in `Uniforms.pad2`; `SceneData.Worms`, `WormList`; compile: visible
  wormhole layers → states (skip overlapping ones with a status note), dipoles, upload.
- [ ] `gravRHS`/`gravStep`/`gravLower`/`gravObserver`/`bodyKS` take the worm buffer and count; with `nw == 0` they
  execute the old expressions only.
- [ ] `gravTrace`: step limit `ds ≤ max(0.15·|ρ − ρ₀| , 0.02 b)` near a mouth and `≤ 0.25 w`-scaled inside; when the
  step ends below ρ_in: bisect back to the inner sphere, apply the identification, add ±Δ·c to `ray.T`, count the
  crossing (`ray.aux` spare or a new `Ray.hops`), return 4. Mouth-mass horizon handled as a hole's.
- [ ] Kernel loop: `gravTrace` when `nb > 0 || nw > 0`; on return 4 draw the segment up to the crossing, then
  continue without drawing a segment across the jump; escape radius includes the mouths.
- [ ] Verify with `--capture`: baseline image for a no-wormhole project is byte-identical before/after; a lone
  wormhole frame and a wormhole-plus-hole frame are saved to the scratchpad and inspected.

### Task 4: The camera

**Files:** modify `Mograph.Controls/Preview/Gravity.cs`, `KerrPreview.cs`, `Kerr.metal` (camera start state only).

- [ ] `Gravity.Norm`/`Track` take the wormholes; `CameraPlace` gains `Matrix4x4 Carry` (identity by default),
  `double TimeShift`, and the "in the throat" / "through wormhole n" text. Track: on the path reaching an inner
  sphere, compose the carry (rigid motion taking the crossing point and frame to the identified ones, following the
  mouths), add ∓Δ.
- [ ] `KerrPreview`: the uniforms' camera position and axes are the carried ones; scene time for the far side shifted;
  a hand-moved camera (no keys) is held at ρ_in.
- [ ] Tests `CameraTrackTests`: straight path into A → carried pose leaves B straight on; reversed path returns;
  start inside a ball counts nothing.

### Task 5: Bodies, mouths in free fall, mass transfer

**Files:** modify `Mograph.Controls/Preview/Dynamics.cs`, `Mograph/MainWindow.Dynamics.cs`, `SceneCompiler.cs`.

- [ ] `Dynamics` constructor takes `IReadOnlyList<DynamicWormhole>` (layer id, b, ℓ, Δ₀, per mouth: free flag, x0, v0,
  path, frame, spin, mass). Mouths are integrated as bodies with zero self-force; `Metric`/`Accel` add the wormhole
  background, mouth masses and dipoles through `Wormholes.Metric`.
- [ ] Crossing: a free body reaching ρ_in is identified to the other mouth (`Wormholes.CrossVector`), mouth masses
  change by ±M, the time rule of the spec applies, event logged. Too-large rule: radius > b stops at the surface and
  rides the mouth; hole with r₊ ≥ b swallows the mouth.
- [ ] Samples expose mouth position, velocity, mass and clock per film time; `MainWindow.Dynamics` writes them to the
  layer's `Sim*` fields and includes the layer in the dynamics key.
- [ ] In-throat drawing: `SceneCompiler` scales a mesh instance whose centre is inside a ball by 1/S (transverse) and
  1/A (radial) at its centre.
- [ ] Tests `WormholeDynamicsTests`: radial drop through a lone wormhole exits B with its speed (1e-2); approach
  without crossing leaves mouth masses unchanged; crossing changes them by ±M; a mouth released near a mass matches a
  test body released there; a body of radius 2b stops with an event.

### Task 6: Time and reporting

**Files:** modify `SceneCompiler.cs`, `Kerr.metal` (`instAt`), `KerrPreview.cs`, `LayerInspector.cs`.

- [ ] Mouth clocks accumulated in `Dynamics` (or along keyed paths when Keyframed); `SimOffset` = Δ(t).
- [ ] Motion history: one extra window per mouth direction centred on tNow ± Δ; `instAt` picks the window by which
  side of which crossing the ray is on.
- [ ] Status bar counts mouths; render status notes the numerical fallback; inspector line shows Δ and mouth masses.
- [ ] Test `ClockDriftTests`: out-and-back at 0.6 c lags by the factor 0.8; mouth at rest near M drifts at −φ.

### Task 7: Whole-feature verification

- [ ] `dotnet build`, `dotnet test`; the capture set of the spec's Verification section saved to the scratchpad;
  realtime frame time with one wormhole and one hole read from the status line.
- [ ] Report what passed, what did not, and what was not checked.
