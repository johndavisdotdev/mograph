# Wormholes: design

Project 1 of 2: the engine tier (realtime, analytic). Project 2, the solved tier (evolution in the NR solver), is
scoped at the end and gets its own design.

Status: revision 3. John approved revision 2 with mouth mass and mass transfer added (2026-12-12) and asked for
implementation to proceed. Revision 3 adds them, and corrects the physics of the pull through the throat (see
"Gravity through the throat"); that correction was made after his approval and is flagged to him. Lines marked **[call]** are decisions made by the author of this document,
not by John. Lines marked **[John]** are his decisions.

## Intent

Mograph traces light and moves bodies through curved spacetime. Black holes are not a special entity: a mesh has
mass, and the horizon follows. John wants wormholes in the same spirit: a traversable shortcut between two events in
spacetime that takes part in all of the existing physics, so that a wormhole placed near a black hole shows

- light from the far side coming through the throat and being lensed by the hole, and
- the hole pulling on massive objects on the far side, because its gravity reaches through the shortcut.

Unlike a horizon, a traversable throat cannot follow from ordinary mass: it needs negative energy density. So a
wormhole is a declared layer. Everything else about it (lensing, frame dragging, clocks, the pull through the throat,
what the camera sees inside) must follow from its metric and the engine's existing machinery, not from special cases.

## What John specified

- A wormhole connects two points in space and time: a start and a finish, each with a location.
- Each mouth is a sphere that physically spins and drags frames. The two spins are independent.
- Mouths are non-stationary: they fall freely under gravity. **[John]**
- A throat ("brane") length.
- Addable in the UI.
- A Metal-backed realtime approximation, and an exact counterpart.
- Full interoperation with black holes, in both light and motion.
- The camera can fly through the wormhole, as it can fly into a black hole. **[John]**
- A mass passing through is drawn and visible inside the throat. **[John]**
- A body too large for the throat does not simply pass; the behaviour should be what physics gives. **[John]**
- Build the analytic engine tier first, then the evolved tier. **[John]**

## Goals

1. A `WormholeLayer`, added from the layers panel's Gravity menu, saved with the project, keyable, visible to the agent.
2. Light: rays bend around each mouth, run through the throat, and continue on the other side under the gravity of
   everything there. Exact for a lone wormhole with distant mouths.
3. Gravity through the throat, as physics allows it: each mouth has a mass that is conserved and changes only when
   mass passes through; a body near one mouth is felt on the other side through the tidal field that leaks through
   the throat, and through the mouths' clocks.
4. Bodies in free motion fall through the throat, are seen inside it, and come out of the other mouth.
5. The mouths themselves fall freely in the field of everything else.
6. The camera flies in one mouth, through the throat and out of the other, with a correct view all the way.
7. Time: the two mouths can be at different times, and their clocks drift apart when the mouths move or sit at
   different depths in a gravitational field.
8. A scene without a wormhole renders and simulates exactly as it does today.

## Non-goals (this project)

- Solving the wormhole from the field equations (project 2).
- Deforming or breaking meshes. Meshes stay rigid (see "Too large to pass").
- Lights shining through the throat (shadow and light sampling stay straight-line, as they are for bent rays today).
- The offline bake (`SceneBakeWriter`, `MainWindow.Offline.cs`) and custom spacetime layers: a visible custom
  spacetime layer still replaces all engine gravity, wormholes included.
- Simulating the exotic matter. The stress-energy is whatever Einstein's equations require of the metric; it is
  documented in a comment, not modelled. So a throat never collapses in this tier.
- One mouth falling through another mouth.

## Anti-goals

- A portal effect: two discs that swap rays with no geometry. The throat is space with a metric; rays, bodies and the
  camera move through it by the same equations as everywhere else.
- Any change in behaviour, performance or image for scenes with no wormhole.
- Black-hole-specific branches inside the wormhole code. Interoperation comes from one combined metric.

## Constraints

- macOS, Metal, .NET (Avalonia). The preview kernel is `Mograph.Controls/Preview/Kerr.metal`, compiled at runtime.
- Geometric units, G = c = 1. Film seconds are T divided by the scene's light speed.
- Engine conventions hold: photon state is position, covariant momentum with p_T = −1, and T; rays are traced back in
  time; forward-mode autodiff (`D3`) gives metric gradients; C# mirrors the kernel's metric (`Gravity.cs`,
  `Dynamics.cs`).
- The repository has no test project and one commit with a large uncommitted working tree. Nothing here is committed
  without John asking.

## Approaches considered

| | Approach | Light + hole | Hole's pull through throat | Spin | Moving mouths | Cost |
|---|---|---|---|---|---|---|
| 1 | Analytic composite in the engine: a spinning wormhole metric, superposed with the bodies' Kerr–Schild terms, plus mouth masses and the tidal field that leaks through the throat in closed form | yes, same accuracy as today's multi-body superposition | yes, as far as mass conservation allows: mouth masses, mass transfer, dipole leakage; finer detail lost | yes | yes | this project |
| 2 | Extend the constraint solver (`FieldSolver`, final renders) to the wormhole's topology: one static moment, phantom scalar field as source | yes | yes, solved, all multipoles | no (as today's numerical mode) | no | large |
| 3 | Evolve it in the NR solver (BSSN plus a phantom scalar field, handle topology) | yes | yes | yes | yes | project 2, very large; known result: such throats are unstable and collapse or inflate within a few light-crossing times unless held open artificially |
| 4 | Custom spacetime shader | wormhole only | no | possible | no | small, but replaces all gravity, so no black holes: rejected |

There is no known exact solution containing both a black hole and a traversable wormhole, so "exact" for the
combination can only mean numerical (2 or 3). Approach 1 is exact for the wormhole alone and for the bodies alone,
and approximate together in the same way the engine already is for two bodies.

**Chosen by John (2026-12-12):** approach 1 first, as the engine tier; then approach 3 as the solved tier, in a
second project. Approach 1 keeps both combined behaviours he named, and approach 3 needs it as the preview and as the
fallback.

Within approach 1, how the throat is represented:

| | Throat as | Camera and meshes inside | Chosen |
|---|---|---|---|
| a | a jump: a ray or body reaching a mouth is moved to the other in closed form | not possible: the inside is not a place | no (revision 1) |
| b | space: the inside of each mouth's coordinate sphere is the chart of its half of the throat | yes, by the same code as outside | **yes**, required by John's corrections |

## The model

### One wormhole

Parameters: throat radius b (areal), throat length ℓ, and per mouth a centre, an orthonormal frame E (its z axis is
the spin axis) and a spin χ.

In the throat's own coordinates (proper radial distance l, angles θ, φ about the common axis):

    ds² = −dt² + dl² + r(l)² [dθ² + sin²θ (dφ − ω(l) dt)²]

- r(l) = b for |l| ≤ ℓ/2 (a cylinder of length ℓ), and r = √(b² + s²) with s = |l| − ℓ/2 outside it (Ellis).
- ω(l) = 2J(l)/r³ (Teo's rotating wormhole). χ is the speed of the throat's equator as a fraction of c for that
  mouth's side: J_side = χ_side b²/2, |χ| ≤ 0.95 so that no ergoregion forms. **[call]**
- The cylinder turns rigidly with J_T = (J_A + J_B)/2. Outside, J runs smoothly from J_T at s = 0 to the mouth's own
  J by s = b. **[call: this is how two independent spins are joined in one continuous metric.]**
- No horizon, no redshift function of its own (g_tt = −1 apart from the dragging term).

### Where the throat is, in world coordinates

Each mouth owns a ball in the world's Cartesian chart, centred on the mouth, with coordinate radius ρ about it.

- Outside, ρ ≥ b/2: the Ellis exterior in its isotropic radius, s = ρ − b²/(4ρ), so r = ρ (1 + b²/(4ρ²)) and space is
  conformally flat with factor Ψ² , Ψ = 1 + b²/(4ρ²). The mouth's surface is the sphere ρ = b/2 (areal radius b).
- Inside, ρ_in ≤ ρ < b/2: that mouth's half of the cylinder, l running from the mouth surface to mid-throat as ρ
  runs inward. The areal radius stays b, so directions around the centre are stretched by b/ρ. The radial map and
  ρ_in are the builder's, with these requirements: the metric and its first derivative are continuous at ρ = b/2,
  and ρ_in stays a fixed, comfortable fraction of b whatever ℓ is (no exponential squeeze for long throats).
- Below ρ_in there is nothing. The two inner spheres, one per mouth, are the same sphere: mid-throat.

So the throat is ordinary charted space. A point in it has a world position (inside one of the two balls), and the
ray stepper, the mesh tests, the body integrator and the camera frame all work there unchanged, given the metric.

In 3+1 form about one mouth: lapse 1, a spherically symmetric spatial metric as above, shift β = −ω ẑ × (x − centre).

### Mid-throat: the one identification

Crossing a mouth's inner sphere moves a ray, body or camera to the other mouth's inner sphere:

- by the antipodal map in the mouth frames (the point n on one inner sphere is the point −n on the other). This is
  orientable, so nothing comes out mirrored; it favours no direction; and a spin that is right-handed about each
  mouth's own z axis is the same rotation on both sides, which makes J_T = (J_A + J_B)/2 continuous. Seen in world
  vectors a direction is turned by half a turn about the radial line, so the default frame of mouth B is turned half
  a turn about the line joining the mouths: looking along that line through A, the view out of B is upright and
  straight ahead. **[call]**
- in the rest frames of the two mouths (boost in, identify, boost out), so light through a moving mouth is
  Doppler-shifted, with p and `ray.E` rescaled to keep p_T = −1;
- with the time shift of the Time section.

The step ends on the inner sphere and the next begins on the other one; no straight segment is drawn between them.
A ray may make at most 8 such crossings before it ends black. **[call]**

### Combined with everything else

One inverse metric drives light, bodies and the camera's frame:

    g^{μν} = g_w^{μν} − Σ_bodies f_i k_i^μ k_i^ν

- g_w is the wormhole background: the spatial metric and shift of every mouth of every wormhole, superposed as
  deviations from flat space. With no wormhole this is today's metric exactly.
- The body terms are today's Kerr–Schild terms, unchanged. Inside a mouth's ball they are evaluated as for a point
  at that mouth's surface along the same radius, since a body's flat-space field has no meaning inside the throat.
  **[call]**
- The photon Hamiltonian is H = ½ g^{μν} p_μ p_ν with p_T = −1, integrated as now (RK4, autodiff gradients).

This is exact for one wormhole whose mouths are far apart compared with b, exact for bodies alone, and a
superposition otherwise.

### Gravity through the throat

Revision 2 had a body near mouth A make mouth B attract, by matching one single-valued potential through the throat.
That is wrong as dynamics. The mass of a mouth, measured on a sphere around it, is the gravitational flux through the
throat, and Gauss's law lets it change only when mass-energy crosses that sphere. A hole arriving near mouth A
crosses nothing near mouth B, so mouth B's mass cannot change. What physics gives instead is three things:

**1. Mouth masses.** Each mouth has a mass, m_A and m_B, a parameter of the layer (default 0, either sign).

- It is conserved, except that a body of mass M crossing mid-throat from A to B leaves m_A larger by M and m_B
  smaller by M (its field lines stay threaded through the throat). **[John: mass and mass transfer]**
- A mouth's mass enters the metric as one more Kerr–Schild-type term centred on the mouth, non-spinning, with the
  potential of a mass at a throat: −(m/b) atan(b/s) outside (−m/s far away), constant inside the ball. A negative
  mass repels, as the r < 0 sheet of a ring already does.
- A mouth is a source like any body: it pulls on everything, and everything pulls on it.
- A mouth whose mass exceeds b/π has f ≥ 1 at its surface: it gains a horizon by the same term, as a mesh inside
  its own horizon does. Rays and bodies are treated there as at a hole's horizon. What is inside can still leave
  through the other mouth, since the throat does not collapse in this tier.

**2. Tidal leakage.** The parts of a body's field above the monopole are not conserved quantities and do pass
through. The leading one is the dipole: a uniform field g at mouth A (the pull of everything on A's side, evaluated
at the mouth) solves Laplace's equation on the throat as a·l + c·(l atan(l/b) + b) per component, and the solution
that decays on the far side leaves, for ℓ = 0, a dipole potential there of moment b³ g′/(3π), g′ being g carried
through the identification. For ℓ > 0 the cylinder attenuates it (the l = 1 modes there go as exp(±√2 l/b)); the
builder derives the matched factor. Each mouth therefore carries a dipole term set by the field at the other mouth.
This is the hole's reach through the shortcut: real, weak (it falls as (b/d)² at the near mouth and as the cube of
the distance from the far one), and attracting on one side of the far mouth while repelling on the other.
**[call: dipole only; higher multipoles are dropped.]**

**3. Clocks.** With the mouth masses fixed by conservation, the potentials at the two ends of the throat generally
do not match, and general relativity resolves the mismatch in time, not in force: the mouths' clocks run at
different rates (see Time). This is the known result that a wormhole in an external gravitational field turns into
a time machine (Frolov and Novikov 1990).

The mouth-mass potential and the dipole factor are the author's derivations; the builder checks both numerically
(Verification). What this tier drops: multipoles above the dipole, and gravitational waves through the throat.
Project 2 recovers them.

### Time

Each mouth keeps its own clock. The throat joins equal proper times of the two mouths.

- The layer has a time offset Δ₀ (film seconds): at film time 0, mouth B's side is Δ₀ later than mouth A's.
- Each mouth's clock is the proper time of an observer at rest at mid-throat on that mouth's side, under the
  combined metric evaluated on that side (its speed and the potential there, the mouth masses' own potential
  included). The offset between the mouths is the difference of the two clocks plus Δ₀, so it drifts on its own
  when the mouths move differently (the travelling-mouth time machine) or sit at different potentials (a mouth
  parked near a hole falls behind). When the mouth masses happen to make the potential match through the throat,
  there is no gravitational drift. **[call: the drift is automatic, not a parameter.]**
- Light: a ray crossing mid-throat A → B has its time shifted by the offset at that moment (B → A, the opposite).
  What it then sees is the scene at that other film time. The motion history gains one extra window per mouth
  direction, centred on the shifted time, so meshes are drawn where they were then.
- Bodies: a body crossing mid-throat continues at the shifted time. If the offset would put it before the present,
  the forward simulation cannot place it in the past: it continues at once and the event is logged in the
  simulation's events. If the offset puts it in the future, it is absent until then. **[call: no
  closed-timelike-curve consistency solving.]**
- The camera: its crossing shifts the film time it sees the far side at, by the same offset.
- The pull through the throat uses the bodies' positions now, as today's dynamics does for all sources.

### Bodies in free motion

`Dynamics` gains the wormhole background, the mouth masses and the dipoles in `Metric` and `Accel`, with a moving mouth's field
carried along and boosted the way a moving body's is. A free body simply keeps integrating as its centre enters a
mouth's ball, crosses mid-throat by the identification, and leaves the other ball.

- It is drawn the whole way. **[John]** Its mesh is at its world position inside the ball, scaled by the chart's
  local scale at its centre (so a body of radius R occupies the fraction R/b of the throat's width, as it should).
  Its orientation is carried through the identification like any direction.
- A position inside a mouth's ball is kept relative to that mouth, so a body in the throat moves with a moving mouth.
- While a body's centre is inside a ball, its own gravity acts from that mouth's centre. **[call]** At mid-throat
  its mass is transferred between the mouths as above.
- Keyframed meshes whose keys take them into a ball are drawn there by the same rule but do not cross mid-throat:
  keys are world positions, and only free motion carries a body through. **[call]**

### Too large to pass

What physics says. The throat is a sphere of areal radius b; everything that passes must fit in its cross-section.

- Ordinary matter wider than the throat cannot pass intact. As it approaches, the space available across it shrinks
  to the throat's circumference 2πb, so it is squeezed sideways; a real object would be crushed, sheared apart, or
  pile up at the mouth. Nothing forbids the fragments or a fluid from going through.
- A black hole whose horizon is at least as wide as the throat cannot pass at all. It engulfs the mouth: the mouth
  ends up inside the horizon. More generally, any mass comparable to b/2 arriving at the throat is expected to
  overwhelm the exotic matter holding it open and collapse the throat into a black hole (the instability noted under
  approach 3).

So John's instinct is right: revision 1's "passes anyway" was wrong. What this tier does, with rigid meshes and no
exotic-matter model:

- A body with radius above b (not a hole) is stopped at the mouth surface: it stays against the mouth and moves with
  it, and the event is logged ("too wide for the throat; real matter would be crushed here"). **[call: stopping is
  the rigid-body stand-in for crushing; the engine cannot break a mesh.]**
- A hole with r₊ ≥ b that reaches a mouth swallows it by the engine's existing rule for swallowing: the mouth stays
  inside and falls with the hole. Nothing new is needed for the view: rays out of the other mouth then start inside
  the horizon, so that mouth shows what an observer inside the hole sees, and what enters it arrives inside the hole.
- A hole with r₊ < b passes like any body.
- The throat's collapse is not shown in this tier. It is one of the things project 2 exists to produce.

### The mouths in free fall

A mouth is a free body of the simulation with no mass of its own: it follows a geodesic of the field of everything
else (its own field excluded), from a start position and start velocity, exactly as a free mesh does, and with its
mouth mass as its source strength. **[John]**

- The layer has a motion mode like a mesh's: Free (the default) or Keyframed, per wormhole. **[call: keeping
  Keyframed as an option, as meshes have.]**
- A mouth's orientation and spin axis do not change as it falls (no precession); rotation stays keyable. **[call]**
- A mouth that crosses a hole's horizon is swallowed like a body and keeps falling on its geodesic; one that meets a
  singularity stops there.
- The two mouths pull on each other through ordinary space by their masses, like any two bodies. A pair with
  masses of opposite sign chases itself; that is what the equations give.

### The camera

The camera's keyed path is read as it is for black holes: `Gravity.Track` follows it from film time 0 and counts
what it has crossed.

- Inside a mouth's ball the camera is simply in the throat. Its frame comes from the combined metric there, as it
  does anywhere, so the view from inside needs no special rendering.
- When the path reaches a mouth's inner sphere, the camera has crossed mid-throat. From then on its actual pose is
  the keyed pose carried by the rigid motion that takes the crossing point and direction on the first inner sphere
  to the identified point and direction on the other (and follows the mouths as they move). So a path keyed to fly
  straight on into mouth A comes straight on out of mouth B. Crossing back undoes it; several wormholes compose.
- Each crossing shifts the film time the camera sees by the mouths' offset, and adds to its proper time as now.
- The status line names where the camera is ("in the throat", "through wormhole 1").
- Without a keyed path there is no crossing to count (as with horizons today): a hand-moved camera can enter a ball
  but is held at the inner sphere. **[call]**

## The layer and the UI

`WormholeLayer : Layer` in `Mograph.Controls/Layers/Layers.cs`. Kind label "Wormhole", glyph "∞".

| Group | Parameters | Range |
|---|---|---|
| Throat | radius (b), length (ℓ) | 0.1–20, 0–50 scene units |
| Mouth A, Mouth B | mass (start value; the simulation's transfers add to it) | −10–50 |
| Time | offset (Δ₀) | −60–60 s |
| Mouth A | start position x y z, start velocity x y z, rotation x y z, spin | ±60 units, ±20 units/s, ±180°, ±0.95 |
| Mouth B | the same | |

All are `LayerParam`s, so all are keyable. In Free motion the positions and velocities are initial conditions at film
time 0, as for meshes; in Keyframed motion the positions follow their keys and the velocities are unused. Rotation
uses the mesh layer's convention (degrees about x, then y, then z).

- Layers panel, Gravity menu: "Wormhole (two mouths joined by a throat)". It places mouth A at the placement point and
  mouth B 12 units along +x, radius 1, length 0, no spin, no offset, at rest, and adds a star field if there is none.
- Inspector: the generic parameter groups; a Free / Keyframed choice; a read-only line with the current clock offset
  between the mouths and each mouth's mass now.
- Status bar: mouths are counted with the bodies and holes.
- Persistence: kind `"wormhole"` in `MainWindow.Layers.cs`, alongside `"disk"` and `"stars"`.
- Agent: wormholes appear in `list_layers` and layer details; the system prompt's sentence that sends wormholes to
  custom spacetime shaders is corrected.
- At most 4 wormholes are sent to the GPU; more are ignored with a status message. **[call]**

## Engine changes

| File | Change |
|---|---|
| `Preview/Wormholes.cs` (new) | `WormholeState` (one wormhole at one moment, like `GravityBody`), its GPU struct, and the shared maths: the ball chart and its metric, the mid-throat identification, mouth masses and the leaked dipole, mouth clocks |
| `Preview/Kerr.metal` | `Worm` struct and buffer 21; `nWorm` in `Uniforms` (the unused `pad2`); background terms in `gravRHS`, `gravLower`, `gravObserver`; step limit in and near the balls; mid-throat crossing in `gravTrace` with a new return code for "moved without a segment" handled in the kernel loop; `gravTrace` used instead of `flatTrace` when a wormhole is present; shifted history windows in `instAt`; a camera start inside a ball or beyond a crossing |
| `Preview/SceneCompiler.cs` | build `WormholeState`s (mouth masses and dipoles now), upload; extra motion-history windows; in-throat mesh scale |
| `Preview/KerrPreview.cs`, `MetalInterop.cs` | bind the buffer, uniforms, status text; the camera's carried pose |
| `Preview/Gravity.cs` | `Norm` and `Track` include the background, mouth masses and dipoles; `Track` counts mid-throat crossings and returns the carried pose and time shift in `CameraPlace` |
| `Preview/Dynamics.cs` | background, mouth masses and dipoles in the metric; mouths as free bodies with mass; mid-throat crossing and mass transfer; mouth clocks; too-large rule; events |
| `Layers/Layers.cs`, `LayersPanel.cs`, `LayerInspector.cs` | the layer, the menu item, the motion choice, the clock line |
| `Mograph/MainWindow.Layers.cs`, `MainWindow.Dynamics.cs`, `MainWindow.Agent.cs`, `Agent/AgentChatPanel.cs` | save and load, feed mouths to the simulation and read them back, agent listing and prompt |

While a wormhole layer is visible, final renders with the numerical option on (constraint field or solved spacetime)
use this tier instead, and say so in the render status, until project 2. **[call]**

## Verification

- A test project for the C# maths (xUnit, `Mograph.Tests`). **[call: the repo has none today.]**
  - Lone Ellis mouth: the deflection of a ray with impact parameter h > b matches Δφ − π, with
    Δφ = 2 ∫ h dl / (r² √(1 − h²/r²)) from the turning point by direct quadrature (cross-check: Δφ = 2K(b/h)).
  - A ray with h < b comes out of the other mouth; reversing it returns it to its start.
  - A ray through a throat of length ℓ matches the closed form for the cylinder: great-circle advance Λℓ/(b²|p_l|)
    and time ℓE′/|p_l|, with E′ = E − ω_T L_z; null and timelike.
  - H stays zero and p_T, and L_z about a lone mouth's axis, are conserved along rays, with and without spin, across
    the mouth surface and across mid-throat. With equal spins on both mouths, L_z and E′ are continuous.
  - The chart: areal radius, proper length and the metric's first derivative are continuous at ρ = b/2.
  - Mouth mass: the potential −(m/b) atan(b/s) solves the monopole equation on the Ellis exterior, and a mouth with
    m > b/π has f ≥ 1 at its surface.
  - Dipole leakage: relax Laplace's equation on a discretised throat with a uniform field imposed on one side; the
    far side's dipole moment matches b³g/(3π) for ℓ = 0 and the builder's attenuation factor for ℓ > 0, to a few
    percent.
  - Conservation: a body approaching mouth A, without crossing, leaves both mouth masses unchanged; one that crosses
    changes them by ±M.
  - Mouth clocks: a mouth sent out at 0.6 c and brought back lags by the special-relativistic factor; a mouth at
    rest at potential φ falls behind the other at rate −φ; with matched potentials there is no drift. Light through
    a moving mouth shows the expected Doppler factor.
  - A mouth released at rest near a mass falls as a test body released there does.
  - A free body dropped radially into a lone mouth comes out of the other with its speed and direction; one wider
    than the throat stops at the surface with an event.
  - The camera: a straight keyed path into mouth A gives a carried pose that leaves mouth B straight on, and the same
    path reversed returns it.
  - With no wormhole, `Gravity.Norm`, `Gravity.Track` and `Dynamics` outputs are unchanged.
- Renders through the existing `--capture` command line: a scene without a wormhole is pixel-identical before and
  after; a lone wormhole shows the far sky inside the mouth and a ring at its edge; a wormhole beside a hole shows the
  hole's shadow through the far mouth; a free mesh released near mouth B drifts toward it after a mass has passed
  from B to A, and not before; frames with the camera at the mouth surface, inside a long throat, and just out of the far mouth are continuous
  from one to the next; a mesh is visible inside the throat from outside and from inside.
- Realtime: the preview holds its frame-rate target with one wormhole and one hole on this machine.

## As built (changes made during implementation)

Where the implementation departs from the text above, this is what it does and why.

- **Space is a product, not a sum.** γ^{ij} = Ω⁻²[δ^{ij} − (1 − S²/A²) n^i n^j], Ω the product of every mouth's S, the
  bracket for the mouth whose ball holds the point. The planned sum of deviations went negative deep in a long throat.
  Identical for one mouth. The dipole potential multiplies γ: (1 + 2φ_d) γ^{ij}.
- **The shell.** A = 2 + 4u/b + k u² at depth u = ρ₀ − ρ (C¹ at the surface); width w = (b/2)(√(1 + ℓ/b) − 1) while
  ℓ ≤ 1.25 b, else b/4 with k = 192(ℓ/2 − 5b/8)/b³.
- **Kerr–Schild terms in the chart.** A body's (or a mouth mass's) flat unit covector l is made null under γ:
  k^i = γ^{ij} l_j / √(γ^{ij} l_i l_j).
- **Mid-throat** is crossed in the local frames of observers riding the two mouths (see the plan's Fixed maths).
- **A mouth's mass sits on its surface.** The potential is constant inside the ball, so the force jumps at ρ₀. Both
  light tracers end a step on the surface and continue in the other form of the chart.
- **Bodies.** The simulation adds the bodies' existing boosted terms to the wormhole background covariantly; a moving
  mouth's field is carried, not boosted; a body in a ball is followed in that mouth's frame.
- **Too large.** A hole with r₊ ≥ b has that wormhole left out of what it moves through, and swallows a free mouth by
  the existing rule; a smaller hole passes.
- **Meshes** are scaled by the chart everywhere (1/Ω; 1/A along the radius in a ball), so their size is continuous at
  a mouth's surface. A body inside a wormhole whose far side is later is scaled to nothing until it comes out.
- **Time.** One motion history that runs on past the film time by 2Σ|Δ| + |camera shift|, in place of one window per
  mouth direction.
- **Camera.** The carry is worked out with the mouths where they are now. `--check-rays` compares the kernel's rays
  with the double-precision reference tracer (`Wormholes.Trace`).
- **Cost.** Full-quality frame at 1089×546 on this machine: 21 ms with a hole, 45 ms with a lone wormhole, 78 ms with
  both.

## Left to the builder

Struct layouts and buffer packing; the radial map inside a ball and the value of ρ_in; step-size rules in and near a
ball; how crossings are refined; the smooth-step used for J; history-window sampling; how a boosted mouth field is
evaluated in `Dynamics`; how the in-throat mesh scale is applied to an instance; inspector layout; naming.

## Project 2 (not designed here)

The solved tier for wormholes, by approach 3 (John's choice): evolution in the NR solver (`Relativity/NR.metal`,
`SolvedSpacetime.cs`) with a phantom scalar field as the exotic matter, on the wormhole's topology. Known going in:
evolved throats of this kind are unstable, so that design has to decide how the throat is held open, and it is where
a throat collapsing under a mass too large for it comes out of the equations. Until then the engine tier is what
final renders use when a wormhole is present.

Project 1 should not make project 2 harder: `WormholeState` and the layer's parameters are the single description of
a wormhole that the solved tier will also start from.
