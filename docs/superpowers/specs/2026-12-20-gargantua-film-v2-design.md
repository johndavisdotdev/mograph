# Gargantua, take two: the storyboard, five camera takes, and matter that tears (RHI-2045)

Status: approved by John 2026-12-20 03:39 ("Otherwise, I love it"), with the five full-duration cameras folded in.
First deliverable: full-duration 640×480 @ 15 fps takes from all five cameras (03:40). Execution method:
subagent-driven, per standing direction.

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

- G1. **Five cameras, every one running the whole film (John, 03:39).**
  - All five run from 0 to the end (G11) on one film clock. The storyboard's cuts, such as orbit → surface at 10 s, are
    John's edit, made from these takes.
  - Each take is ProRes 422 HQ with a QuickTime timecode track equal to film time, plus an H.264 preview.
  - The cameras:
    1. `orbit`: tracks the planet in its orbit (G2).
    2. `surface`: airliner height over the planet. It reveals the star and stays at the planet for the whole film, so
       we see the planet torn apart from its surface (G3).
    3. `trip`: identical to `surface` until the split. At the moment the flight would accelerate towards the wormhole,
       it splits off, flies to the pause in front of mouth B, and watches the hole's passage (G6). Its frames before
       the split are `surface`'s frames, rendered once.
    4. `hole`: over the black hole's shoulder from the start. It covers the approach to the wormhole, the passage, the
       disk's shredding, staying just ahead of the collapse, and a front-row seat at the planet's destruction (G9).
    5. `wide`: farther back. Five things are in frame (G13):
       - the planet;
       - the wormhole, and later what remains of it;
       - the collapse's reverse-teardrop wave;
       - the black hole;
       - the glint of the red dwarf.
  - **First deliverable (John, 03:40).** Full-duration 640×480 @ 15 fps takes from all five cameras, produced first
    with the engine as it is today (a blocking pass for framing and timing), then again at each milestone of the plan.
- G2. **The orbit camera.**
  - The planet moves at its real orbital speed: 41.2 km/s around a 0.20 M☉ star at 0.104 AU. In 10 s its limb moves
    only 0.12 of the planet's radius, whatever the lens.
  - So the take opens on a tight telephoto: about a 0.5° field at about 100,000 km, a frame about 850 km wide. It opens
    on black, and by 10 s the sunlit limb has crept about halfway across.
  - The camera is static in the star's frame. In the scene's chart, where the planet is held still, it moves at
    −41.2 km/s.
  - After the opening it keeps tracking the planet, widening as needed, through the tearing to the end.
- G3. **The surface camera.**
  - It flies at airliner height along the halogen-planet plan's low-pass path (that plan's Task 8).
  - It includes the star reveal with a stark lens flare, the gas pooled in canyons (that plan's Task 6), and the frozen
    lake.
  - After the split it stays at the planet, still at airliner height, framed to keep the horizon and the sky towards the
    wormhole and the hole.
  - It rides the local ground through the tearing. Its position follows its reference point through the planet's
    deformation (the affine map, then its fragment's map).
  - The rendering below must therefore hold up close: at 10 km above a planet that is coming apart.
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
- G6. **The trip camera and the pause.**
  - The trip camera accelerates as today (0.6–0.74c) and then slows to rest in front of mouth B.
  - The calm lasts at least 3 s before the hole appears through the throat.
  - Today the hole is already in view during the approach, so the hole's path is re-timed.
  - The camera stays to the end. The hole passes it at about 19 M, and it then looks back along the hole's path towards
    the planet.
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
- G9. **The hole camera.**
  - It rides with the hole for the whole film, at a fixed offset in the hole's rest frame: about 10 M from the hole, a
    few degrees above the disk plane, looking along the travel direction past the hole.
  - Through the throat:
    - it has to fit through a 17.4 M throat, so it rides inside the stripping zone, and stripped gas streams past it;
    - the collapse front is just behind it, and spacetime visibly bends around it as the neck closes.
  - Afterwards it gets a front-row seat as the hole passes the planet at p ≈ 0.5 Mkm and 0.35c, with the aberration and
    lensing that speed and that hole impose.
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
  - **The whole planet is flung, not only torn** (controller's finding, 04:19).
    - The numbers above are the tidal spread. The pull on the planet as a whole is Δv ≈ 2GM(1+β²)/(p v) ≈ 11,000
      km/s at p = 0.5 Mkm, about 3.7% of c and 270× its orbital speed. Peak acceleration is about 10⁵ g, so the kick
      lands in about 10 s.
    - The debris cloud leaves the star system, moving towards the hole's path at about 30 planet radii per 10 s.
    - Nothing is swallowed: at 0.5 Mkm the hole's escape speed is 0.11c, and the debris passes at 0.35c.
    - Riding along in free fall, the surface camera feels only the tides. The orbit and wide cameras must follow or
      frame the flight.
    - Planet and star are `free` bodies, so the engine's own dynamics carry the kick. They are no longer held in place.
  - **The star gets a kick, not a tearing.**
    - The hole's path passes 10.4 Mkm from the star, about 110 s before the planet pass. The first film chose that
      geometry so the star is not disrupted.
    - The tide peaks at 5.8% of the star's surface gravity. It is an impulse (about 100 s, against the star's 357 s
      dynamical time) that sets the star ringing.
    - The star's total kick is about 530 km/s, near the Milky Way's local escape speed, which makes the red dwarf a
      runaway star.
    - On screen the star moves about 0.2° during the film, a third of its own width. Nobody would see it.
- G14. **The hole goes through the star (John, 04:28).**
  - The route is mouth B → the planet at p ≈ 0.5 Mkm (torn and flung, as in G10) → straight through the red dwarf's
    core, about 150 s later (15.6 Mkm at 0.35c). Mouth B sits on the far side of the planet from the star.
  - Why through the core (controller's call): gas only stays with a hole moving at 0.35c if it starts within the
    Bondi–Hoyle accretion radius, 2GM/v² ≈ 47,000 km, which is a third of the star's radius. A fly-by outside the star
    would tear it, but every bit of it would fly off unbound, as the planet does. Going through the core:
    - the hole plows through a nearly intact star, because its 30 s crossing is far shorter than the star's 357 s
      dynamical time;
    - it captures the column of gas inside the accretion radius, a few percent to tens of percent of the star's mass;
    - that gas, with angular momentum from the star's density gradient and the offset of the path, rebuilds the
      stripped disk as a hot, thick torus;
    - the rest of the star, shocked and torn by the tide, is stretched into a streamer, flung after the hole, and dims
      as it cools.
  - The particle simulation decides how much gas is captured and the torus's shape. The estimate above is the check.
  - The wide camera turns from the planet to the star after the planet pass and follows the tearing.
  - The film ends 60 s after the hole passes through the star (this replaces G11's end).
- G11. **The film runs 60 s past the exit.**
  - John asked for at least 30 s past the hole leaving the wormhole.
  - The pass alone takes 27 s, so 60 s shows the tearing and the debris spreading.
- G13. **The wide camera.**
  - All five of its subjects stay in frame for the whole film.
  - Seen from the planet, mouth B is about 40° from the star, and mouth A lies beyond B. So the planet is in the
    foreground, with B, A and the star's glint across a field of about 60–70°.
  - From 2.8 Mkm the planet would be under a pixel at 640×480, which is why it is the foreground subject.
  - The reverse-teardrop wave is seen by its lensing of the hole's and the disk's own light. The red dwarf's glare keeps
    the background star field dark, as last night's film found.
- G15. **The Keystone swarm (John, 04:08; the model approved 05:42). Approved by John 05:47.**
  - **The craft.**
    - Keystone is the asset in `/Users/john/Movies/Mograph/gargantua/assets/keystone/`. It is 12–14 m across when
      braced, carries a 44-joint rig, and has four clips: idle, brace, escape and flameout.
    - The engine draws its plumes, flash and pulse shell from `keystone_channels.json`.
    - Plumes are xenon-blue-violet, from electric thrusters. A chemical burn would be almost invisible in vacuum.
  - **How many, and where.**
    - About 3,000 craft sit on B's and A's mid-throat spheres (radius b/2 ≈ 25,000 km) and along the throat.
      That is ~1.6e10 km² between them, so each is ~2,500–3,500 km from its neighbours.
    - At that spacing no other camera resolves a craft. They appear only as pinpricks when a burn or pulse fires.
    - For the close camera, craft work in crews: a hero craft plus 4–8 others within 0.2–5 km, holding one patch of
      the brane. Crews are spaced as above.
  - **The swarm camera.** It is the sixth take and runs the whole film, unattached, at Plan 1's station (45° from the
    exit pole). It sits 40–80 m off the hero craft, so the craft fills about a third of a 60° frame, and the crew's
    burns read behind it.
  - **30 s more screen time.**
    - The calm before the hole enters A grows from 3 s to 30 s.
    - In that time the crews brace (a 2.5 s burn ramp), pulse (the shell flash, every ~6 s, staggered across crews,
      so the throat sparkles from the wide camera), and settle.
    - Every take gets the same 27 s, so all cuts stay on one clock. The film's end moves out by 27 s.
  - **The collapse.**
    - At the first collapse key, every craft fires `escape`: a full burn away from the throat, toward its own mouth.
    - The physics decides who escapes, with no scripting. Craft on the far side when the throat pinches off are on
      the wrong mouth for good: separated, still burning.
    - Craft in the hole's path are captured. For a stationary body and a hole at β = 0.35, the capture impact
      parameter is about 4M/β ≈ 11 M ≈ 33,000 km. That is about 44% of the throat's cross-section, so "most of
      those in the throat fall in" is physical, not a choice.
  - **At the horizon.**
    - A captured craft appears to stop at the horizon and fades. Its light is redshifted with an e-folding time of
      about 4GM/c³ ≈ 38 ms for this 1,946 M☉ hole, so brightness falls 1000× in about 0.07 s.
    - The swarm camera shows this overcranked about 40× (600 fps shown at 15 fps), so the fade lasts about 3 s on
      screen. It is marked in the take's timecode as slow motion.
  - **Engine work this needs (Plan 2):**
    - instanced skinned meshes (one asset, ~3,000 poses);
    - per-instance clip offsets;
    - point sprites for distant burns;
    - per-craft geodesic motion: free bodies under the hole and the throat, so capture and separation come from the
      dynamics;
    - a redshift and dimming term for emitters near a horizon;
    - a take-level time-scale segment for the overcrank.
  - Plan 1's `swarm` camera stays the placeholder until Plan 2 lands.
- G12. **The defects from the first preview are gone:**
  - the 63.87 s snap, where the hole leaves mouth B in one frame;
  - the 67.1–67.7 s jitter of the disk near the collapsed mouth;
  - the leftover pinprick throat (b = 2.95 units) that drags the disk's image into a flickering teardrop.

## Engine changes this needs (from the builder check, 2026-12-20)

The goals above assume four things the engine does not do yet.

- **E1. Moving bodies at each ray's own time.**
  - Today bodies reach the GPU with no velocity (`GpuBody`, `Gravity.cs:26`; `Body`, `Kerr.metal:472`), fixed where
    they are at frame time. The throat's radius and length are fixed per frame too. Only meshes, the disk's rotation and
    the ripple use the ray's time.
  - With the hole moving at 0.35c, its ring and gas would come apart from its shadow by about 0.35 × the light-travel
    distance: about 3.5 M in the hole take and about 10⁵ km in the others.
  - So rays see each body boosted and placed along its path at the ray's own time, and the throat's shape at that time.
  - This needs a time-dependent stepper in `gravTrace` and in its C# twin `Wormholes.Trace`, because the photon's
    energy p_T is no longer conserved.
  - The particles integrate in this same metric.
  - Controller's call, following John's standing direction for realistic physics. Cost: several days in the core
    tracer.
- **E2. Gravity through the throat.**
  - Today a body's pull exists only on its own side of the throat, plus a small dipole leak (`Wormholes.cs:456–497`).
  - With the throat's length 0, the hole's whole field jumps from A to B when its centre crosses mid-throat.
  - Inside a long throat, a body is moved to the mouth's centre and its field is read on the mouth's surface
    (`Wormholes.BodyPoint`, `SceneCompiler`, `Dynamics.From`). Its pull is then flat, and it has no horizon where it
    actually is.
  - No exact solution exists. The model, the controller's call: method of images.
    - A body near or inside a throat acts on both sheets. Its image is placed through the identification.
    - The two are blended smoothly across mid-throat, so the pull is continuous and the hole keeps its own field and
      horizon at its own position.
  - This is shared by the tracer, the particles and the C# twin.
- **E3. The mouths' masses at the collapse.**
  - The flux rule (`Dynamics.AtMouths`) leaves mouth A at +3.39 units and mouth B at −3.39 once the hole is through.
  - A relaxed mouth would keep that as a point mass, and the tracer already turns a mouth into a black hole when
    πM ≥ b (`Kerr.metal:989–997`).
  - So mouth A would end as a 1,946 M☉ black hole 4.8 Mkm from the planet, and mouth B as a negative-mass lens in the
    hero take's foreground.
  - Controller's call, within John's collapse exception: the collapse's wave burst carries the flux masses away, so
    both ramp to 0 over the same 2 s as the shape. That makes it the third art-directed element of the collapse, with
    its timing and the inward rings.
  - The alternative, keeping the remnants, is physically arguable but has no exact solution. It is offered to John
    with this design.
- **E4. The throat clamps.**
  - The repository still clamps the throat to radius ≤ 20 and length ≤ 50 units.
  - Last night's preview rendered from shadow snapshot `da42e7b` plus `wormhole-clamps.diff`.
  - The clamps are lifted in the repository, with tests at the film's scale (radius 58.96 units).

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
- The heightfield planet through a fitted affine map, then the same idea piece by piece. Chosen.
  - A tidal field is linear in position across the planet, so until it breaks up the planet deforms almost affinely
    (the Roche-ellipsoid phase).
  - Rays can be carried exactly into the planet's reference frame by the inverse map, so the existing heightfield
    march keeps all its detail at almost no cost.
  - When the planet breaks up, its particles are grouped into fragments by connectivity. Each fragment gets its own
    fitted affine map and is drawn as the original planet clipped to its reference region:
    - the surface heightfield where the fragment reaches the surface;
    - the interior's layers (crust strata, basalt mantle, iron core) on its broken faces.
  - Only fine debris and dust are drawn as a particle volume.
  - This keeps the surface camera's view at 10 km meaningful, where 55 km particles would read as blobs. It matches how
    rock behaves under tides: blocks that move nearly rigidly, plus dust.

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
  - When the fit's residual exceeds a pixel-scale threshold for the take, the take moves to fragment maps (each
    fragment's own affine map, as above). The move is continuous: at the switch, every fragment's map equals the
    whole-planet map.
  - Fragments whose particles disperse below a size threshold become volume debris.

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

- The project gains `cameras`: each named camera has its own curves (`cam.<id>.x` … `fov`). The five are `orbit`,
  `surface`, `trip`, `hole` and `wide`. The current camera's curves seed `surface` and `trip`.
- `surface` and `trip` share their curves until the split. The renderer renders the shared span once and both takes
  reuse those frames.
- A camera may be attached to a body (`hole` to the hole) or to a reference point on the planet (`surface` after the
  split). Its position and orientation are then that body's or that point's frame, composed with the camera's own
  offset curves.
- `mograph film P.json --camera <id>` renders one take.
- Every take on a scene reads the same saved matter run.
- ProRes 422 HQ (the existing encoder) with a timecode track equal to film time, plus an H.264 preview.

### Timeline

All times are on the film clock, and all five cameras run the whole of it. The plan re-times the beats from the
cameras' and the hole's paths, keeping the beats' order and these spans:

| Beat | Span |
|---|---|
| Empty space; the limb creeps into `orbit` | 0–10 s |
| Surface pass, star reveal, lake (`surface`, and `trip` until the split) | from 0 s, the edit cuts in at 10 s |
| Split; `trip` sees the smudge, accelerates (0.6–0.74c), slows | as today, shifted |
| Pause in front of mouth B | ≥ 3 s calm |
| Hole slides into view through the throat | T_h, a few s before entry |
| Entry, shredding, the 2 s collapse, exit (T_x) | ≈ T_x − 2 s to T_x |
| Closest approach to the planet, p ≈ 0.5 Mkm | ≈ T_x + 27 s |
| Tearing and debris spreading | to T_x + 60 s, the film's end |

## Testing (TDD, headless, no windows)

- **Geodesics.**
  - A particle on a circular Kerr orbit keeps its energy and angular momentum within a stated drift per orbit.
  - A particle crossing the throat matches the C# twin (`Dynamics.cs`'s integrator, extended to the throat) within
    tolerance.
- **SPH.**
  - The relaxed planet holds its radius to 1% over 10 dynamical times (25 minutes each).
  - A polytrope on a parabolic orbit about a point mass reproduces the published bound-mass fractions against
    penetration factor β at two or three β values (Guillochon & Ramirez-Ruiz 2013).
- **Gravity through the throat (E2).**
  - A test particle's acceleration is continuous across mid-throat: no jump beyond ε as the hole's centre crosses.
  - The hole's horizon stays at the hole's position inside a long throat.
- **Stripping.**
  - A ring survives the traversal, with its outer radius in a sanity band of 6–10 M around the estimate of 6.7 M.
  - Outside that band, the builder must explain the cause before it is accepted, and the explanation is ledgered as a
    ruling.
  - Comparing with the metric's own tidal tensor would be circular, so the band is fixed in M.
- **Moving bodies (E1).**
  - A boosted lone hole drawn by the time-dependent tracer matches the same hole drawn at rest in its own frame, after
    the aberration and Doppler transform.
  - The ring stays centred on its hole's shadow in every take.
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
- **Fragments.** At the switch to fragment maps, consecutive frames differ by no more than the scene's own motion
  explains (no jump). A fragment's broken face shows the interior layer at its reference depth.
- **Attached cameras.**
  - `hole`'s offset, measured in the hole's rest frame, stays constant to tolerance across the throat crossing.
  - `surface` stays at its altitude above its reference point's ground through the tearing.
- **Takes.**
  - Named cameras round-trip through the project file.
  - `surface` and `trip` frames are identical before the split.
  - Every take's timecode equals film time.
  - Two takes rendered at the same instant read the same matter snapshot.
- **Flare.** A star wholly behind a ridge gives no flare. A half-hidden star gives a flare about half as strong. A
  Doppler-boosted star gives a bluer, stronger flare.

## Sequencing and constraints

- **The halogen-planet plan keeps the main tree** (Task 5c running, then 6–9).
  - This film work needs its Task 6 (pooled gas) and Task 8 (the low-pass path) before the hero take's surface part
    is final.
  - G5 (lake tint) becomes an amendment to that plan, which owns `Halogen.metal`.
- **This work changes the engine files:** `Wormholes.cs`, `Kerr.metal` (tracer, worm and disk), `Gravity.cs`,
  `SceneCompiler.cs`, `Dynamics.cs`, the project format, the CLI, a new matter module, and new Metal kernels.
  - It runs in its own worktree of the shadow repository, so it does not collide with the planet plan's implementer.
  - It is merged back by patch at task boundaries.
  - Nothing is committed to `main`. John commits.
- **Three features live in the planet plan's files** (`Bodies.metal`, `Halogen.metal`):
  - the flare hidden by terrain (`lensFlare`, `looksTransmit`);
  - the heightfield planet drawn through the affine map (`drawPiece` and the terrain march);
  - debris coloured by the terrain at its reference position.
  - The planet plan's Tasks 6 and 7 still edit those files, so these three come last in this plan, after the planet
    plan finishes.
  - Everything else goes first: E1–E4, the collapse, the particle simulation, the disk hand-off, cameras and takes.
  - So the planet and wide takes' final versions wait on the planet plan. Their particle-only parts do not.
- **The Mac's GPU** has shown two watchdog resets.
  - Simulations checkpoint.
  - Renders run in chunks of a few minutes.
  - GPU work is never run in both trees at once.
- **Preview cost.**
  - Five full-length takes of about 130 s at 15 fps is about 9,000 frames, after `surface` and `trip` share their
    first part.
  - At the first film's 5–11 s per frame, plus volume sampling, that is about a day of the Mac's GPU per full preview
    set. Previews run in chunks and are scheduled around the planet plan's GPU work.
  - Note for later (not this design): five full-length 8K takes would take weeks. The practical path is to render at 8K
    only the frames John's cut uses, from his edit decision list.

## Left to the builder

- Tree, kernel and time-step details within the methods named above.
- The particle split, the volume brick sizes, and snapshot spacing.
- Exact framing of each take inside its beat.
- The pass distance within 0.3–1.0 Mkm.
- The neck and ring profiles within the timeline above.
- Material constants within published Tillotson values.
- The root cause of the 63.87 s snap, found by systematic debugging, not by keyframing around it.
