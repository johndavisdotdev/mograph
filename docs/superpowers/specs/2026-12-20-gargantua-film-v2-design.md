# Gargantua, take two: the storyboard, five camera takes, and matter that tears (RHI-2045)

Status: draft for John's approval (2026-12-20). Execution method: subagent-driven, per standing direction.

## Intent

John's film follows one storyboard (memory `gargantua-film-storyboard.md`, 2026-12-20 02:37–02:48):

1. It opens on empty space. The planet's orbit slowly brings it into frame.
2. At 10 s it cuts to a camera at airliner height that crosses the planet slowly, until the red dwarf appears with a
   stark lens flare.
3. The planet is a barren wasteland. Toxic gas pools at the bottom of canyons deeper than the Grand Canyon.
4. A frozen sulfur-and-chlorine lake reflects the red dwarf with an eerie, otherworldly tinge.
5. Over the horizon the wormhole is first a faint smudge. The camera accelerates until it is clearly a rotating
   wormhole.
6. The camera slows to a pause in front of the wormhole, and for a moment all is calm.
7. A black hole slides into view at the far end of the wormhole.
8. The hole enters the wormhole. The throat's tides shred its disk from the outside in, leaving only a thin ring that
   the hole's gravity holds.
9. The wormhole collapses behind it as a smooth, elastic tear lasting about 2 s, like a droplet falling into a lake,
   run backwards.
10. During the passage a camera rides over the hole's shoulder, just above the disk's equator. Spacetime bends around
    that camera and closes shut.
11. The finale watches the planet, with the red dwarf in view, as the hole's gravity tears it apart. A second camera
    sits farther back to take in the chaos.
12. Every camera is rendered whole, as its own take, and John cuts the film in post.

Last night's preview (`~/Movies/Mograph/gargantua/full/gargantua-full-640x480-15fps.mp4`) has the right overall shape
but differs from this storyboard in ten places (listed under Goals). Two of them need a capability the engine does not
have: matter that moves on its own. Today the hole's disk is a painted Novikov–Thorne image fixed to the hole, and the
planet is a shaded sphere fixed in its own free-fall frame. Neither can be shredded or torn.

## Goals

- G1. **Five takes on one film clock.**
  - space cam, 0–10 s;
  - hero cam, 10 s to the end;
  - hole cam (over the shoulder);
  - planet cam;
  - wide cam.
  - Each take is rendered whole, with 2 s of handle at each end, as ProRes 422 HQ with a QuickTime timecode track equal
    to film time, so the takes line up in an editor.
  - Each take also gets an H.264 preview.
- G2. **Opening shot (0–10 s).**
  - The planet moves at its real orbital speed: 41.2 km/s around a 0.20 M☉ star at 0.104 AU. In 10 s the limb moves
    only 0.12 of the planet's radius, whatever the lens.
  - So the space cam is a tight telephoto: about a 0.5° field at about 100,000 km, so the frame is about 850 km wide.
  - It opens on black and ends with the sunlit limb about halfway across the frame.
  - The camera is static in the star's frame. In the scene's chart, where the planet is held still, that means the
    camera moves at −41.2 km/s.
- G3. **Surface pass from 10 s.**
  - The hero cam flies at airliner height along the halogen-planet plan's low-pass path (its Task 8).
  - It includes the star reveal with a stark lens flare, the gas pooled in canyons (that plan's Task 6), and the frozen
    lake.
- G4. **A flare that the terrain hides.**
  - The lens flare dims with how much of the star's disc is visible along the actual curved ray to the star.
  - Its colour and strength follow the star's apparent temperature and intensity, including aberration and Doppler
    (D ≈ 2.3 on the trip).
  - Today the flare shines through terrain and ignores both.
- G5. **The lake's tint is chemistry, not paint.**
  - In excess chlorine, sulfur ends as sulfur dichloride (SCl₂), a cherry-red liquid: S₂Cl₂ + Cl₂ ⇌ 2 SCl₂.
  - Dissolved in the chlorine and frozen into the ice, its absorption tints the lake. Scattering inside translucent ice
    gives the lit-from-within look.
  - The ice does not emit light.
  - This change lands in the halogen-planet plan, which owns `Halogen.metal` and the lake (see Sequencing).
- G6. **The pause.**
  - The hero cam slows to rest in front of mouth B.
  - The calm lasts at least 3 s before the hole appears through the throat.
  - Today the hole is already in view during the approach, so the hole's path is re-timed.
- G7. **The disk is shredded by the throat, from the outside in.**
  - From a hand-off time T_h, before the hole reaches mouth A, the disk is particles.
  - The tidal estimate, with the hole's mass M = 3.39 units (2,873 km, 1,946 M☉) and throat radius b = 58.96 units:
    - the hole's pull, M/r², equals the throat's tidal pull, about r/b², at r_t = (M b²)^(1/3) = 6.7 M, about 19,300 km;
    - the innermost stable orbit is at 6 M for a hole with no spin;
    - so a thin ring at 6–6.7 M should survive.
  - The simulation decides the real answer. The estimate is the check.
  - The throat's spin (χ = 0.6) winds the stripped gas into spirals.
- G8. **The collapse is the reverse droplet, about 2.0 s from first ring to stillness** (see the timeline under
  Design).
  - It is continuous: no snap, no flash, nothing left behind.
  - After it, both mouths are flat space.
  - It must run on John's ~2 s timing. The physical response time (light crosses the throat in 0.167 s) would be
    under a second.
- G9. **The hole cam.**
  - It rides with the hole at a fixed offset in the hole's rest frame: about 10 M from the hole, a few degrees above the
    disk plane, looking along the travel direction past the hole.
  - It has to fit through a 17.4 M throat, so it rides inside the stripping zone, and stripped gas streams past it.
  - The collapse front is just behind it. Spacetime visibly bends around it as the neck closes.
- G10. **The planet tears for real.**
  - The hole emerges heading for the planet at 0.35c. It reaches closest approach about 27 s after leaving mouth B
    (2.8 Mkm at 104,900 km/s).
  - Its tidal kick at pass distance p, Δv ≈ 2GMR/(p²v):
    - 2.1 km/s at 2.8 Mkm (invisible);
    - 16.7 km/s at 1 Mkm;
    - 67 km/s at 0.5 Mkm, so rock moves about 670 km in 10 s (a fifth of the planet's radius);
    - 185 km/s at 0.3 Mkm.
  - The pass distance is p = 0.5 Mkm. The builder may tune it within 0.3–1.0 Mkm for legibility, and must not leave
    that range.
  - Before the pass the planet's visible response is honest: about 0.1 km, which is nothing on screen (John's choice,
    02:48).
- G11. **The takes run 60 s past the exit.**
  - John asked for at least 30 s past the hole leaving the wormhole.
  - The pass alone takes 27 s, so 60 s shows the tearing and the debris spreading.
- G12. **The defects from the first preview are gone:**
  - the 63.87 s snap, where the hole leaves mouth B in one frame;
  - the 67.1–67.7 s jitter of the disk near the collapsed mouth;
  - the leftover pinprick throat (b = 2.95 units) that drags the disk's image into a flickering teardrop.

## Non-goals

- Full numerical relativity for the matter, or GRMHD. The Julia solver stays out of this film's matter.
- Radiative transfer beyond emission, absorption and single scattering in the particle volumes.
- Surface relief in the debris finer than the reference-mapped shading described below.
- Audio, titles, colour grading and the edit itself. John cuts in post.
- The 8K final. This design gets the 640×480 @ 15 fps preview takes right first, and the 8K takes follow on approval.

## Anti-goals (a failure even if it works)

- A jump anywhere in a take: a snap, a pop, a one-frame change of lighting or geometry. Cuts belong to John.
- Disk or planet motion that the particle physics did not produce. The only art-directed exceptions are the collapse's
  timing and its inward rings.
- A particle simulation that has to be re-run for each camera. One saved run serves all five takes.
- Takes whose timecodes do not line up with film time.
- Matter sampled at the frame's time instead of the ray's. Rays already carry retarded time, and matter is looked up at
  the time the light left it.
- A painted disk and a particle disk that visibly differ at the hand-off.

## Approaches considered

**Matter (chosen by John, 02:50: A).**
- **A. A GPU particle simulation in the engine's own spacetime (chosen).**
  - Particles follow geodesics of the same metric the rays use: superposed, boosted Kerr–Schild bodies plus the
    wormhole chart, including the mid-throat identification.
  - Pressure and viscosity come from SPH. The planet's self-gravity is Newtonian in its own weak field.
  - It runs on Metal, is simulated once and saved, and is rendered by every take.
  - Cost: the largest new system, several days of work. Risk: the Mac rebooted twice on 2026-12-20 (watchdog resets,
    cause unproven) while GPU work was running.
- B. The same simulation in Julia on the offload host. It frees the Mac's GPU, but it needs a Julia twin of the
  wormhole metric kept in step with Metal's, and it runs 10–50× slower.
- C. The Julia BSSN solver with gas. It is the most faithful option for the disk in the throat, but its wormhole and
  gas run already crashes near mouth B. It cannot also hold a 3,400 km planet and a 2.8 Mkm path. Ruled out.

**The collapse.**
- Keyframing the throat radius and length (today's way) cannot make a neck, and it leaves a pinprick. Rejected.
- A time-dependent throat shape in the metric. Chosen.

**Drawing the planet as it tears.**
- Particles only: about 55 km spacing at a million particles, which loses the 25 km relief and the canyons for the
  whole film. Rejected.
- The heightfield planet through a fitted affine map, then particles. Chosen.
  - A tidal field is linear in position across the planet, so until it breaks up the planet deforms almost affinely
    (the Roche-ellipsoid phase).
  - Rays can be carried exactly into the planet's reference frame by the inverse map, so the existing heightfield
    march keeps all its detail at almost no cost.

**Takes.**
- One project file per camera duplicates the scene and drifts. Rejected.
- Named cameras inside one project. Chosen.

## Design

### Matter: particles in the engine's spacetime

- **Particles.**
  - Each carries: position and 4-velocity in the world chart, a sheet (which side of the throat it is on), mass,
    smoothing length, internal energy, a material (disk gas, iron, basalt, frost, chlorine ice), and its reference
    position (where it began, in its group's rest frame).
  - Two groups: the disk (from T_h) and the planet (from t = 0).
- **Motion.**
  - The geodesic equation of the engine's metric. The ray stepper's Hamiltonian form is reused on the massive mass
    shell, so particles and light see the same spacetime, including crossing at mid-throat.
  - Non-gravitational accelerations (SPH pressure, viscosity, self-gravity) are added as projected proper
    accelerations, as `Dynamics.cs` already does for thrust.
- **SPH.**
  - Wendland C2 kernel (Dehnen & Aly 2012) with Monaghan-style artificial viscosity (Monaghan 1992).
  - Equation of state: Tillotson for iron and basalt, as in planetary-disruption SPH (Benz & Asphaug 1999), and an
    ideal gas for disk gas.
  - Planet structure: Mars-like, with an iron core inside basalt. Total GM = 42,828 km³/s² (the scene's 5.62e-10
    units) and R = 3,390 km, relaxed to hydrostatic equilibrium before t = 0.
- **Self-gravity.** For the planet group only: a Barnes–Hut tree built on the GPU from Morton-sorted particles (Karras
  2012), opening angle ≤ 0.5.
- **Budget.** About a million particles in total, roughly half disk and half planet. The builder may change the split
  to fit the measured cost.
- **Steps.**
  - The disk needs about 200 steps per orbit at the innermost stable orbit (0.88 s), so about 4 ms of film time.
  - The planet is limited by its sound speed until the pass, then by debris speed.
  - Individual or block time steps are used.
- **Saved run.**
  - The run is checkpointed, so a reset loses minutes, not hours.
  - Snapshots are kept densely enough to interpolate to any ray's retarded time.
- **Disk hand-off at T_h.**
  - Particles start on circular Kerr orbits of the hole, from the innermost stable orbit to 40 M.
  - Their temperature comes from the painted disk's Novikov–Thorne profile.
  - Their emission is calibrated so a frame rendered with the particles matches the painted-disk frame at T_h.
- **Drawing the matter.**
  - Each frame, each group's particles are deposited into a sparse brick volume in its rest frame: density, emission,
    material, and reference position.
  - The curved ray march samples the volume at each step at the ray's own time.
  - Disk gas emits a blackbody at its temperature. Debris is lit by the star and the disk, coloured by the halogen
    terrain at its reference position, and glows if shock-heated.
- **Planet hand-off.**
  - The heightfield planet is drawn through the affine map fitted to the planet particles at the ray's time.
  - When the fit's residual exceeds a pixel-scale threshold for the take, the take cross-fades to the particle volume
    over a window in which both agree.

### The collapse (the reverse droplet)

```
0.0 s     rings run inward onto mouth B (art-directed: the time-reversed form of today's ripple burst)
~0.5 s    the hole leaves B; the throat lengthens and its waist thins into a neck drawn out behind it
~1.0 s    the neck pinches off, smoothly, after the hole's horizon has wholly left the throat; no flash
1.0–2.0 s each mouth, now a closed dimple, springs back with a damped overshoot and settles to flat space
```

- The throat's areal radius gains a waist profile r(l, t) = b · w(l, t) along l. Its length L(t) grows.
- After the pinch the identification at mid-throat ends, and each mouth's interior relaxes A, S → 1 with a damped
  oscillation of about two visible cycles.
- Every parameter is C² in time.
- The mouths' masses follow the existing flux rule: mass crossing the throat moves the mass from one mouth to the
  other.

### Cameras and takes

- The project gains `cameras`: each named camera has its own curves (`cam.<id>.x` … `fov`). The current camera
  becomes `hero`.
- `mograph film P.json --camera <id>` renders one take.
- Every take on a scene reads the same saved matter run.
- ProRes 422 HQ (the existing encoder) with a timecode track equal to film time, plus an H.264 preview.

### Timeline

All times are on the film clock. The plan re-times them from the cameras' and hole's paths, keeping the beats' order
and these spans:

| Beat | Take | Span |
|---|---|---|
| Empty space, the limb creeps in | space | 0–10 s |
| Surface pass, star reveal, lake | hero | 10 s on |
| Smudge, then acceleration (0.6–0.74c), then slowing | hero | as today, shifted |
| Pause in front of mouth B | hero | ≥ 3 s calm |
| Hole slides into view through the throat | hero, hole, planet, wide | T_h, a few s before entry |
| Entry, shredding, the 2 s collapse, exit (T_x) | all but space | ≈ T_x − 2 s to T_x |
| Closest approach to the planet, p ≈ 0.5 Mkm | planet, wide, hero, hole | ≈ T_x + 27 s |
| Debris spreading | all but space | to T_x + 60 s |

## Testing (TDD, headless, no windows)

- **Geodesics.**
  - A particle on a circular Kerr orbit keeps its energy and angular momentum within a stated drift per orbit.
  - A particle crossing the throat matches the C# twin (`Dynamics.cs`'s integrator, extended to the throat) within
    tolerance.
- **SPH.**
  - The relaxed planet holds its radius to 1% over 10 dynamical times (25 minutes each).
  - A polytrope on a parabolic orbit about a point mass reproduces the published bound-mass fractions against
    penetration factor β at two or three β values (Guillochon & Ramirez-Ruiz 2013).
- **Stripping.**
  - The ring that survives the traversal has an outer radius within a stated band of the truncation radius computed
    from the metric's own tidal tensor.
  - The estimate, 6.7 M, is the cross-check.
- **Hand-offs.**
  - At T_h, the painted-disk and particle-disk frames differ by at most a stated per-pixel tolerance.
  - The planet's cross-fade happens only where the affine and particle renders agree within tolerance.
- **Collapse.**
  - Its parameters are C² in time.
  - The mouth's apparent radius changes by less than a stated number of pixels per 15 fps frame.
  - First ring to stillness is 2.0 ± 0.2 s.
  - Afterwards the metric at both mouths equals flat space within ε: no pinprick.
- **Continuity.** The hole's image moves less than a stated number of pixels between consecutive frames across the
  exit: the 63.87 s snap test. The disk near the closed mouth shows no frame-to-frame jitter beyond its own motion.
- **Takes.**
  - Named cameras round-trip through the project file.
  - Every take's timecode equals film time.
  - Two takes rendered at the same instant read the same matter snapshot.
- **Flare.** A star wholly behind a ridge gives no flare. A half-hidden star gives a flare about half as strong. A
  Doppler-boosted star gives a bluer, stronger flare.

## Sequencing and constraints

- **The halogen-planet plan keeps the main tree** (Task 5c running, then 6–9).
  - This film work needs its Task 6 (pooled gas) and Task 8 (the low-pass path) before the hero take's surface part
    is final.
  - G5 (lake tint) becomes an amendment to that plan, which owns `Halogen.metal`.
- **This work changes the engine files:** `Wormholes.cs`, `Kerr.metal` (worm, disk and flare), `Dynamics.cs`, the
  project format, the CLI, a new matter module, and new Metal kernels.
  - It runs in its own worktree of the shadow repository, so it does not collide with the planet plan's implementer.
  - It is merged back by patch at task boundaries.
  - Nothing is committed to `main`. John commits.
- **The Mac's GPU** has shown two watchdog resets.
  - Simulations checkpoint.
  - Renders run in chunks of a few minutes.
  - GPU work is never run in both trees at once.
- **Preview cost.** About 5,000 frames across the five takes at 640×480, at the first film's 5–11 s per frame plus the
  volume sampling: most of a day on the Mac.

## Left to the builder

- Tree, kernel and time-step details within the methods named above.
- The particle split, the volume brick sizes, and snapshot spacing.
- Exact framing of each take inside its beat.
- The pass distance within 0.3–1.0 Mkm.
- The neck and ring profiles within the timeline above.
- Material constants within published Tillotson values.
- The root cause of the 63.87 s snap, found by systematic debugging, not by keyframing around it.
