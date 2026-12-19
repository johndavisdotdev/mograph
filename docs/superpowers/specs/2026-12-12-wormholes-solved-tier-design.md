# Wormholes in the solved spacetime (project 2) — design

Follows `2026-12-12-wormholes-design.md` (the engine tier, built). This is the tier that solves Einstein's equations.

## Intent

Everything a wormhole layer can be in the engine tier — two mouths anywhere, each with a spin and a mass, a throat of
any length, mouths that move, a time offset between them, bodies and the camera going through — must also come out of
the field equations, in the solver that already evolves black holes and fluid stars. The first film it must make:
1080p, 30 fps, 30 s; a black hole flies into one mouth while the camera, beyond the other mouth, looks through and
watches it come; the wormhole collapses behind it.

Why: Mograph's rule is that nothing is special-cased. A hole is a mesh smaller than its horizon; a wormhole must be a
solution of the same equations, and what it does when something heavy goes through (it collapses) must be found, not
drawn.

## Goals

- A scene with wormhole layers can be solved (`Solve` button, `--numerical` renders) instead of falling back.
- Starting data satisfies the constraint equations for: any number of wormholes (the engine tier's limit of 4 stays),
  mouths with spin, mass, velocity; throat length; holes, stars, test bodies as today.
- Light, test bodies, fluid and holes pass through the throat in the solved data. The camera flies through.
- The solve reports what happened in words (throat pinched off at film time t; a horizon formed around mouth A; the
  hole got through / was caught), as it does for mergers today.
- Scenes are no longer limited to bodies close together: resolution follows each body and mouth.
- A film can be rendered to a video file from the command line.

## Non-goals

- Quantum sources of negative energy; modified gravity.
- Keeping a wormhole open by decree. What holds it is a field obeying its equation; if that fails, it fails on screen.
- Evolving a time machine (see Time offset). The solver stops there and says why.
- Real-time. A solve takes minutes to hours.

## Anti-goals

- A wormhole that looks solved but is steered: no relaxing toward the engine tier's geometry, no clamping the throat
  radius, no source terms that break energy–momentum conservation.
- Silent fallback to the engine tier inside a "solved" render. If a part cannot be solved the status line says which.
- Changing what hole-only scenes produce beyond resolution: every stage re-checks them against today's solver.

## Constraints

- .NET 11, Metal compute (`NR.metal`, `MetalCompute`), single precision on the GPU, this machine's memory (128 GB).
- `Directory.Build.props` is not touched. No commits unless asked.
- The engine tier stays as the preview and is the reference where the two should agree (weak fields, short times).

## What holds the throat (decided with John)

1. **Base: a phantom scalar field** — a massless scalar whose stress–energy enters Einstein's equations with the
   opposite sign (Ellis 1973, Bronnikov 1973). The static, spherically symmetric, massless case is the Ellis wormhole,
   which is the engine tier's ℓ = 0 geometry exactly. It is unstable: it collapses to a black hole or inflates. That is
   accepted as the physics.
2. **Spin as a stabiliser** — not a mechanism to build; stage 3 measures how long spinning wormholes last.
3. **Maintenance pulses (stage 5)** — ingoing shells of the same phantom field placed in the starting data so that
   they arrive at the throat and prop it. They obey the equations; their timing and strength are found by trial
   solves.

## Approaches considered

1. **One box, two cut spheres joined.** Smallest build. Mouths must be within 2–3 throat radii, throats shorter than
   about one radius, holes no smaller than about a quarter of the throat. Rejected: cannot hold what the engine tier
   holds.
2. **Refinement boxes that follow each mouth and body, with joined spheres.** Mouths anywhere, small holes. Throats up
   to about two radii (the engine chart squeezes a long throat into a thin shell no box grid resolves).
3. **Approach 2 plus a grid along each throat.** Any throat length. Largest build. **Chosen by John**, all stages.

## Architecture

### Charts and transitions (the one new idea everything hangs on)

Space with wormholes is not ℝ³, so no single grid covers it. The solver holds an **atlas**:

- the **outer chart**: today's Cartesian coordinates, minus a ball around each mouth;
- per wormhole, a **throat chart**: coordinates (s, and a point on the unit sphere), s the distance along the throat,
  running from beyond mouth A's surface to beyond mouth B's.

Charts overlap near each mouth. Every grid belongs to one chart. A grid's edge nodes that lie in an overlap are
**filled from the other chart's grids**: interpolate the state there, rebuild the physical γ_ij and K_ij, transform
them with the Jacobian of the transition map (scalars as they are; vectors and tensors by their rules), and split
again into the conformal variables. Two things are not tensors and are treated as such: the shift, when the map moves
(β′ = J β − ∂_t x′), and Γ̃^i, which is recomputed at filled nodes from the filled conformal metric's derivatives (the
fill is deep enough for that) or by its inhomogeneous law with the map's second derivatives.

**Where a mouth is (decided by John: mouths follow geodesics).** A mouth's centre is not a point of the solved space
(it is inside the cut), so the rule is: the centre of a mouth's cut sphere is advanced with the test-body equations
(the solver's `TestRHS`) in the metric averaged over a sphere just outside the mouth; this reduces to the engine tier
in weak fields, and a hole nearby pulls the mouth. The rule only places the cut: the neck goes where the equations
take it, and the solve re-centres the cut on the measured neck (the field's level-set sphere, reported each sync)
whenever the two drift apart by more than a tenth of b. The refinement boxes follow the centre; the transition map
depends on time and the shift rule above applies. The time-machine stop uses these centres.

Gauge: 1+log slicing is chart-independent. The Gamma-driver shift is not (it uses Γ̃^i of the chart it is evaluated
in), so the shift would obey a different rule on either side of a transition, and a kink in the shift feeds straight
back into Γ̃^i through its second derivatives. The stage 2 map (inversion with the antipodal map) is conformal, so
there the mismatch is only as large as the departure from conformal flatness, and the plain driver is used. From
stage 4 on (throat grids, whose coordinates are not conformal to the boxes') the driver is the tensorial one: built on
Γ̃^i minus the seed geometry's connection, which transforms as a vector.

### Grids

- **Level 0:** today's stretched n³ box, unchanged in role (outer boundary, wave zone).
- **Refinement boxes:** uniform cubes, each half the spacing of its parent, nested around every mouth, hole and star
  (a "centre"). Boxes of one level that would overlap are replaced by their bounding box. Boxes move with their centre
  in whole parent cells; newly exposed nodes are filled from the parent.
- **One time step for all levels** (the finest level's). No sub-cycling: simpler and exactly synchronous at every
  Runge–Kutta stage, at the cost of stepping coarse levels more often than they need. Revisit only if solve time
  demands it.
- Each Runge–Kutta stage: fill fine edges from the parent (fifth-order interpolation), fill chart-transition nodes,
  evaluate right-hand sides, then copy fine values onto the parent nodes they cover.
- **Throat grids (stage 4):** s × a cubed sphere (six patches), uniform in proper length along s at the level's
  spacing; angular spacing matched to the neighbouring boxes at the mouths. Tensors keep components in the patch's own
  coordinates.

The kernels become grid-agnostic: a grid is (n per axis, spacing or stretch table, origin, chart id); the state
buffers are per grid.

### Fields

- 21 BSSN variables and 9 fluid variables as today.
- **Phantom field:** φ and Π = −(∂_t φ − β^k ∂_k φ)/α, evolved by the wave equation in the curved metric. Its energy
  density, momentum density and stress enter the BSSN right-hand sides through the existing matter slot with sign −1.
- **Unequal spins (stage 3).** With one real, axisymmetric field the angular momentum through every cross-section of
  a lone throat is the same, so its two mouths spin as one. A difference between them has to be carried by matter in
  the throat: a winding pair (φ₁, φ₂) ∝ (cos mϕ, sin mϕ) with Π ≠ 0, added to the field that holds the throat (three
  components in all; the pair vanishes on the axis, so it cannot be the support itself). A massless field has no bound
  state, so the pair is expected to radiate away within about a light-crossing time, after which the mouths spin as
  one. Stage 3 builds it and reports how long the difference lasts; it is not expected to last.

### Starting data

Conformal method on the same grids and transitions as the evolution:

- **Seed geometry:** the engine tier's space (ball charts multiplied together) times the punctures' conformal factor;
  mouth masses and spins seeded as in the engine tier; holes' and mouths' momenta and spins as Bowen–York-type terms.
- **Seed field:** per wormhole, φ odd along the throat with the Ellis profile scaled to the throat radius, Π = 0; for
  moving mouths, the profile boosted.
- **Solve:** the Hamiltonian constraint for the conformal factor and the momentum constraint for the vector potential
  of the extrinsic curvature, by hyperbolic relaxation (the constraint residual drives a damped wave equation to rest)
  on the GPU, each level with its own pseudo-time step. This reuses the evolution's stencils, edge filling and
  transitions. It is introduced in **stage 1** for holes and stars (ordinary matter, where the relaxation is known to
  settle), because the existing CPU solve is one uniform box and cannot feed fine boxes without leaving constraint
  error at every level; the CPU solve remains as its coarse first guess and as the check. (John: "Move the GPU
  relaxation solver into stage 1.") As built: a damped wave in a made-up time whose step is each node's own, i.e.
  Jacobi sweeps with momentum 0.9, the step transferred between grids along with the unknown; momentum 0.97 is
  unstable at box faces. Stage 1 relaxes the Hamiltonian constraint (the conformal factor); the stars' momentum
  constraint stays with the CPU solve until stage 2 brings the vector equation to the GPU.
- **Phantom matter makes the solve delicate** (stage 2): the usual argument that the conformal equations have one
  solution relies on positive energy. For the static Ellis seed the field's gradient term exactly cancels the seed's
  curvature term, leaving no restoring force; the kinetic term (moving mouths, pulses, the winding pair) enters with
  the sign that grows under the usual scaling. Stage 2 therefore: fixes the Ellis family's free parameters (radius,
  mass) by conditions on the throat rather than leaving them to the relaxation; chooses the kinetic term's conformal
  scaling for a damping linearisation; and checks every solve by its residual, falling back to a Newton iteration on
  the same grids if relaxation stalls.
- Check: a lone massless ℓ = 0 wormhole reproduces the Ellis solution (conformal factor² = 1 + b²/4ρ²).

### Throat length (decided by John: an openly dynamic throat)

A phantom scalar cannot hold a long throat. On a moment of time symmetry the Hamiltonian constraint makes the scalar
curvature of space 16π × energy density; a stretch of constant radius b has curvature 2/b² > 0, so it needs
**positive** energy density with a tension along the throat, which the phantom field (negative density) cannot give:
held still, the throat must widen at once (the Ellis shape). Solving the constraints from a long, still seed would
pinch it (to roughly 0.4 b for ℓ = 4b, 0.01 b for ℓ = 12b).

So in the solved tier **ℓ is the throat's proper length at the start, and the throat is in motion from the first
step.** The constant-radius stretch is made legal by shear in the extrinsic curvature: with K = 0, Ã_ll = +2s along
the throat and Ã_θθ = Ã_ϕϕ = −s around it (mixed components), 6s² = 2/b² − 16πρ, s > 0. John's choice of sign: **it
starts narrowing while lengthening** (with the solver's convention ∂_t γ̃_ij = −2αÃ_ij; a one-step test pins the sign:
the areal radius at mid-throat falls). It changes on a time b/c. Consequences:

- Starting data have K_ij ≠ 0 wherever ℓ > 0, so the momentum constraint is solved from the first stage that has
  ℓ > 0 (stage 4), not only for spin.
- Stage 2 and its film use ℓ = 0 (exact Ellis, K_ij = 0).
- Stage 4's checks are: constraints satisfied at the start; the mid-throat radius falling at the rate the shear
  gives; the evolution converging with resolution. (Not a transit time against the engine tier's closed form: light
  takes longer than b/c to cross ℓ = 4b.)
- Alternatives not taken: magnetic flux along the throat (ordinary matter that can hold a long throat, but gives the
  mouths charge and mass of order b and needs Maxwell's equations); no length at all in the solved tier.

### Time offset

A join that is simultaneous in solver time is all the evolution can hold. An offset Δ is put into the **slicing**: the
solver's starting slice is film time 0 everywhere except in a ball around mouth B, where it is film time Δ, with a
ramp between whose slope stays below the speed of light (f(x): 0 far away and around A, cΔ inside the ball around B,
flat near each mouth). That needs room for the ramp: the mouths farther apart than c|Δ| plus the two balls, with
margin 1.25. Consequences, all part of stage 3:

- The starting slice is not a moment of time symmetry and not conformally flat (γ_ij picks up −∂_i f ∂_j f, K_ij ≠ 0
  with a varying trace), so the Hamiltonian and momentum constraints are solved coupled, from a seed made by slicing
  the engine tier's four-metric along f.
- "Film time" away from the far field is a convention. It is defined as solver time − f/c with f carried along with
  mouth B (it follows the mouth's cut sphere). Renders and body tracks convert with it.
- Bodies' starting places are moved along their velocities by f.
- When the room for the ramp is missing at the start, or the mouths later come within it, the solve stops with: "this
  wormhole has become a time machine at film time t: from here the equations have no single answer".

### Moving things through

- **Light:** the renderer's solved-slice tracer learns the grid hierarchy (finest stored grid containing the point)
  and the transitions (momentum transformed by the transition's Jacobian; no tetrads are needed because the solved
  metric is the same tensor on both sides). Stored slices are per grid, down-sampled as today.
- **Test bodies:** as light.
- **Holes:** a puncture is followed by the shift as today; when its place passes a transition it is re-expressed in
  the other chart and its refinement boxes are re-rooted there.
- **Fluid:** crosses by the same edge filling; densities transform with the Jacobian's determinant.
- **Camera:** `Gravity.Track`'s carry is replaced, in solved renders, by the transition maps along the path.

### What the solve reports

Per wormhole, each sync: the throat (the smallest sphere of the field's level sets around each mouth) and its areal
radius; the lapse there. Events: radius halved / doubled; "a horizon formed at mouth A of W at film time t" (lapse
collapse, as for stars); "W pinched off"; per hole: "went through W" or "was caught when W closed". After pinch-off
the mouths are tracked as holes.

### Video

`Mograph project.json --render-film out.mp4 [--fps 30] [--size 1920x1080] [--numerical] [--from s] [--to s]`: solves
once if asked, renders each frame with the final-quality path, pipes frames to the local ffmpeg (H.264, yuv420p).
Fails with a clear message if ffmpeg is missing.

## Stages

Each stage ends with the existing hole-only scenes re-checked, its own checks below passing, and a short report. Each
gets its own implementation plan.

1. **Refinement boxes.** Grid-agnostic kernels, box hierarchy, edge filling, restriction, moving boxes, starting data
   relaxed on the boxes, multi-grid slices in the renderer. An apparent-horizon finder (John's decision) measures each hole's
   mass (from its horizon's area) and spin (from its shape) across the box hierarchy; later stages use it for "a
   horizon formed at mouth A" and "pinched off". Checks: one hole at rest (constraint norm and horizon mass no worse than the single grid at
   equal finest spacing; better at equal cost); two-hole orbit matches today's to the tolerance today's solver changes
   by between Normal and High; a hole far from another (not possible today) keeps its mass.
2. **Phantom field, joined spheres, starting data, light and bodies through, video.** Checks: Ellis starting data
   against the exact solution; the evolved Ellis wormhole holds its radius to 1% for the first few light-crossing
   times the measured growth rate and the starting error allow (the instability e-folds in about b/c; single
   precision leaves about 14 e-folds) and then departs at a rate that converges with resolution; rays through the solved Ellis wormhole against the
   engine tier with `--check-rays`; a test body through against the engine tier's simulation; a small hole through.
   **The film is rendered here.**
3. **Spin, mouth mass, offset.** Two-component field, momentum-constraint data with spin, tilted slices. Checks: frame
   dragging outside a slowly spinning mouth against the engine tier; ADM mass and angular momentum of the data against
   what was asked; a ray through an offset wormhole arrives Δ apart; lifetime of the throat against spin (the
   stabiliser question), reported as a table.
   **Solved accretion disk (John's decision, 2026-12-13; the stage 2 film uses the painted disk).** After the
   fluid-through-a-join check deferred from stage 2: a torus in equilibrium (Fishbone–Moncrief) set up round a moving
   hole; refinement boxes that hold the disk at the hole's resolution and follow it through the throat; the renderer
   marches the solved gas and emits from its density and temperature. No magnetic fields, so the torus orbits and is
   torn by tides but does not accrete. Checks: a torus round a hole at rest keeps its shape for ten orbits of its
   inner edge; the same torus round a hole moving at 0.7 c; a disk carried through a wormhole, reported as it comes
   out (how much mass arrives, how much each mouth swallows).
4. **Throat grids.** Cubed-sphere × s grids, box↔throat transitions, re-rooting of holes into and out of a throat
   grid. Checks: ℓ = 4b and ℓ = 12b starting data; transit time of light against the closed form; the stage 2 checks
   repeated with a throat grid in place of the joined spheres.
5. **Maintenance pulses.** Ingoing phantom shells in the starting data; a search over strength and arrival time that
   maximises how long the throat stays within 10% of its radius. Check: lifetime at least doubled for a lone
   wormhole; with the search off nothing changes.

## Risks, stated plainly

- **Gauge kink at transitions.** If the shift's differing rule on the two sides of a transition seeds growth, the
  fallback is a shift condition that does not depend on the chart near transitions (the driver built on the
  difference from the seed geometry's connection, which is a tensor), accepted cost: more terms in the kernel.
- **A puncture crossing a transition** passes its singular point through interpolated nodes. Fallback: widen the
  overlap so the transition surface can be moved out of the hole's way while it passes.
- **Single precision.** The wormhole's balance is a cancellation between curvature and field energy. If round-off
  seeds the instability too early for a 30 s film, the film's time scale is shortened (light speed in scene units)
  rather than the physics altered.
- **The film's story is not guaranteed.** Whether the hole emerges before the throat closes is found by solving. The
  hole's speed and mass will be varied to look for a passage; if none exists the film shows the capture, and that is
  reported, not hidden.
- **Unequal spins** rest on the two-component field carrying angular momentum stably enough to be worth showing;
  stage 3 reports what it does.
- **Size.** This is several times the existing solver. Stages are independently useful so that it can stop at any of
  them with working software.

## My calls (not decided by John; say if any is wrong)

- One time step for all levels instead of sub-cycling.
- Starting data by GPU relaxation instead of extending the CPU multigrid.
- A winding pair of field components for unequal spins, expected to be short-lived.
- The offset as a tilted slicing around mouth B, film time defined by convention, with the time-machine stop.
- The mouth-centre rule's details (averaging sphere at 1.5 b, re-centring at 0.1 b).
- The stars' momentum constraint stays on the CPU in stage 1.
- Video export as a command-line option, not a UI panel.
- Stage 2's film uses ℓ = 0.
- John, on the film: there is no dial for how strongly the throat is held (a massless phantom field has none: the
  Ellis balance is fixed by b). The film is found by searching the hole's mass relative to b, its speed and its
  starting distance for a passage that finishes just before the throat pinches off: "the black hole makes the
  journey but closes the door behind it". A lone throat collapses by itself after a few b/c, so the hole starts
  close and moves fast.

## Left to the builder

- Interpolation orders and stencil details; box sizes per quality; how often boxes move.
- The exact inward extension of the stage 2 map, provided it is smooth, orientation-preserving and the Jacobian is
  analytic.
- Storage format of per-grid slices and how the render kernel finds the finest grid.
- Names, file split (expected: `Relativity/Grids.cs`, `Atlas.cs`, `PhantomField` kernels in `NR.metal` or a second
  shader file, `InitialDataRelax.cs`, `Mograph/FilmRender.cs`).
