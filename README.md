# Mograph

**A physically accurate, general-relativistic ray tracer and film tool.** Mograph renders black holes, binary
black-hole mergers, spinning traversable wormholes, stars and planets by tracing every light ray backwards through
curved spacetime. The spacetime comes from Einstein's field equations: either one of their exact solutions, or a
numerical solution that Mograph's own Julia solver evolves on the GPU.

![A spinning black hole and its accretion disk, 4K](docs/imgs/still-4k.png)

<sub>A spinning black hole at 3840×2160. The far side of the disk is lensed over the shadow and under it, and the
approaching side is brightened by Doppler beaming.</sub>

▶ **Watch the one-minute showcase [on YouTube](https://youtu.be/bNV29ULi3TM):** the planet, the red dwarf rising with its
lens flare, the wormhole and a black hole's crossing.

> [!NOTE]
> Mograph is a research-grade project under active development. Every claim below is tied to code in this repository,
> and the [limitations](#known-limitations) section lists what does not work yet. Issue numbers (RHI-…) refer to
> the project's Linear tracker. A sample image that names an issue comes from an attachment on that issue; the rest
> (in [`docs/imgs`](docs/imgs) and [`docs/media`](docs/media)) are the author's own renders.

---

## Contents

- [Goals](#goals)
- [How the physics is computed](#how-the-physics-is-computed)
- [Coordinate systems: the spacetime comes first](#coordinate-systems-the-spacetime-comes-first)
- [Julia: the star of the show](#julia-the-star-of-the-show)
- [Architecture: an Avalonia app that crosses over to Julia](#architecture-an-avalonia-app-that-crosses-over-to-julia)
- [What it renders](#what-it-renders)
  - [Kerr black holes](#kerr-black-holes)
  - [Binary black-hole collisions](#binary-black-hole-collisions)
  - [Non-stationary spinning wormholes](#non-stationary-spinning-wormholes)
  - [Black holes traversing a wormhole](#black-holes-traversing-a-wormhole)
  - [Stars](#stars)
  - [Close-up planets](#close-up-planets)
  - [A relativistic camera](#a-relativistic-camera)
  - [Films](#films)
- [Procedural planets with custom shaders](#procedural-planets-with-custom-shaders)
- [Beyond the event horizon: the Cauchy horizon](#beyond-the-event-horizon-the-cauchy-horizon)
- [The equations](#the-equations)
- [Meshes, textures and Blender](#meshes-textures-and-blender)
- [The GUI and realtime preview](#the-gui-and-realtime-preview)
- [The command line](#the-command-line)
- [Hardware acceleration: Metal, CUDA and the Alveo V80](#hardware-acceleration-metal-cuda-and-the-alveo-v80)
- [Building and testing](#building-and-testing)
- [Repository layout](#repository-layout)
- [Known limitations](#known-limitations)

---

## Goals

Mograph aims to be a complete, physically accurate relativistic renderer: a tool in which a filmmaker places masses,
spins, wormholes and a camera, and the pictures follow from the physics instead of from artistic special cases.

1. **No special entities.** A black hole is not a sprite: a mesh has mass, and if it fits inside its own horizon
   radius, the horizon follows. A wormhole is a declared layer only because a traversable throat needs exotic matter;
   everything else about it (lensing, frame dragging, clocks, the pull through the throat) comes from its metric.
2. **Light follows null geodesics.** Every pixel is a photon traced backwards from the camera through the metric, so
   lensing, Einstein rings, shadows, Doppler shift, gravitational redshift and aberration all appear on their own.
3. **Dynamic spacetimes are solved.** Two holes that collide, or a hole that falls through a wormhole, are evolved
   with the full Einstein equations in the BSSN formulation, with real matter where there is matter.
4. **Real scale and timing.** Light has a finite speed in the scene. Scenes may be at planetary scale (a 3,390 km
   planet, a red dwarf 15.6 million km away) and at black-hole scale in the same take.
5. **A film tool, not only a renderer.** A timeline, keyframes, named cameras, shots and a headless CLI turn renders
   into edited films.
6. **Interactive where the maths allows it.** Analytic spacetimes preview in realtime on the GPU. Solved spacetimes
   render offline from a saved solve.

## How the physics is computed

Gravity in Mograph comes from Einstein's field equations,

```math
G_{\mu\nu} \;=\; R_{\mu\nu} - \tfrac12 R\, g_{\mu\nu} \;=\; 8\pi\, T_{\mu\nu}
\qquad (G = c = 1),
```

in one of two tiers:

| Tier | What it is | Used for | Speed |
|---|---|---|---|
| **Engine tier** (analytic) | Exact closed-form solutions of the field equations (Kerr in Kerr–Schild form; the Ellis and Ellis–Bronnikov "drainhole" wormholes), evaluated in Metal shaders. With several bodies the engine superposes their fields: an approximation, labelled "superposed" in the viewport, not a solution. | Single holes, wormholes, preview, interactive work | Realtime to interactive |
| **Solved tier** (numerical relativity) | The full field equations, evolved as an initial-value problem: BSSN with moving-puncture gauge, a Valencia-form perfect fluid, and a phantom scalar field for exotic matter. Written in Julia. | Binary collisions, holes through wormholes, accretion gas, anything where spacetime itself changes | Minutes to hours per solve |

The ray tracer, the camera's observer frame, the redshift of every photon and the motion of test bodies all read
whichever metric the scene uses. The rays are geodesics of that metric, not a lens model laid over a flat render.

> [!IMPORTANT]
> **Where the field equations stop.** Gravity, light transport through curved spacetime, redshift, aberration and
> the motion of bodies come from the field equations. Some parts of a frame are other physics or are artistic, and
> are labelled as such:
> - **Radiative physics that is not gravity**: stellar spectra (Planck, limb darkening), planetary air (Rayleigh, Mie,
>   ozone, Cl₂ correlated-k absorption), terrain and erosion. These come from their own physical models in
>   `MographLook`, not from GR.
> - **Engine-tier conveniences**: in the current goal-film draft the wormhole's collapse is hand-keyed, and its
>   pinch-off wave is a renderer effect (it moves at c and bends light like a weak-field wave, but it is not solved).
>   The solved passage is tracked as RHI-2038.
> - **The camera's lens flare** is an optical effect of the camera and ignores terrain and relativity.

## Coordinate systems: the spacetime comes first

A ray tracer for curved spacetime cannot draw anything until it knows the metric, and a metric is always written in
some coordinate system. The choice is not cosmetic: a bad chart puts infinities where nothing physical happens, and
a ray that meets one stops.

**One spinning hole: Kerr–Schild coordinates.** The textbook form of the Kerr metric, in Boyer–Lindquist
coordinates, blows up at the event horizon: $g_{rr} \propto 1/\Delta$, and $\Delta = r^2 - 2Mr + a^2$ vanishes
there. That is a defect of the chart, not of spacetime. Mograph uses the Cartesian **Kerr–Schild** form instead,
which is the Cartesian version of ingoing Eddington–Finkelstein coordinates:

```math
g_{\mu\nu} \;=\; \eta_{\mu\nu} + f\, l_\mu l_\nu ,
\qquad f = \frac{2Mr^3}{r^4 + a^2 z^2} ,
```

where $l$ is an ingoing null vector and $r$ solves $r^4 - (x^2 + y^2 + z^2 - a^2)\,r^2 - a^2 z^2 = 0$. Every
component stays finite at both horizons, so a ray, or the camera, can be followed straight across them. The
time-reversed (outgoing) chart covers a white hole and the universe it opens into; [the Cauchy horizon
section](#beyond-the-event-horizon-the-cauchy-horizon) uses both charts. See the header of
[`Gravity.cs`](Mograph.Controls/Preview/Gravity.cs).

![A spinning black hole with the coordinate grid shown](docs/imgs/efs.png)

<sub>A spinning hole with the viewport's coordinate grid switched on. The grid is a flat plane in the coordinates,
and every line of it is bent by the same geodesics that bend the disk.</sub>

**Two holes: no closed form, so the field equations are solved first.** No exact solution exists for two black holes
in motion. Superposing two Kerr–Schild fields is a useful preview, but it is not a solution of Einstein's equations.
For a real binary, Mograph first builds starting data that satisfies the constraint equations (Brandt–Brügmann
punctures with Bowen–York momenta). It then evolves the metric with BSSN on nested grids before a single ray is
traced; the renderer reads the solved metric back slice by slice.

In the solved tier the coordinates are themselves part of the solution. The lapse and shift (1+log slicing and a
Gamma-driver shift, see [the gauge section](#moving-puncture-gauge)) decide how each time slice is laid down and how
the grid points drift, and they are evolved with the metric. The guides below are drawn in those coordinates:

| | | |
|:-:|:-:|:-:|
| ![Two black holes with the coordinate grid and ray guides](docs/imgs/perturbation-00000.png) | ![The pair's combined lensing with the grid](docs/imgs/perturbation-00060.png) | ![The pair, guides off](docs/imgs/perturbation-00066.png) |
| <sub>Frame 0: two holes, with the coordinate grid and traced guide lines.</sub> | <sub>Frame 60: the combined lensing of the pair, grid on.</sub> | <sub>Frame 66: the same pair with the guides off.</sub> |

Each hole's shadow is distorted by the other, and there is a bright bridge of lensed light between them. Neither
effect appears in a picture of two single holes placed side by side: both come from the curvature of the joint
spacetime.

## Julia: the star of the show

All of the heavy mathematics in Mograph is written in **Julia**. C# runs the application, and Metal shaders draw the
pixels. The equations themselves (the constraint solves, the evolution, horizon finding, the wormhole joins, the
hydrodynamics, the stellar and atmospheric physics) are Julia code, tested in Julia.

Julia earns that role in three ways:

- **One kernel source, every backend.** The solver's kernels are written once with
  [KernelAbstractions.jl](https://github.com/JuliaGPU/KernelAbstractions.jl) and run unchanged on **Metal** (Apple
  GPUs, single precision), **CUDA** (NVIDIA GPUs), or the **CPU** in single or double precision. The test suite picks
  the backend with an environment variable, so each backend is checked against the same expectations.
- **Notation that reads like the paper.** The BSSN right-hand side, the Bowen–York curvature and the drainhole
  formulas read close to how they are written on paper (`ψ`, `Ā`, `α`, `β`, `χ` are real identifiers). That makes
  reviewing the physics practical.
- **Native speed, shipped as a C library.** [PackageCompiler.jl](https://github.com/JuliaLang/PackageCompiler.jl)
  compiles the solver ahead of time into `libmographsolver.dylib`, so the app loads it like any native library.

The Julia side is a family of packages under [`julia/`](julia):

| Package | Role |
|---|---|
| [`MographSolver`](julia/MographSolver) | The numerical-relativity solver: BSSN + moving-puncture gauge, puncture and wormhole initial data, Berger–Oliger-style nested grids with per-level time steps, horizon finding, Valencia hydrodynamics (Fishbone–Moncrief tori), the phantom field, spinning mouths and the winding pair, light-data export for the renderer, and save/load of solves. |
| [`MographSolverLib`](julia/MographSolverLib) | The C ABI over `MographSolver`: plain functions over integer handles, return codes, no Julia object or exception crossing the boundary. Built by [`julia/build.jl`](julia/build.jl). |
| [`MographLook`](julia/MographLook) | The radiative physics of stars and planets: Planck spectra through the CIE 1931 observer, Eddington limb darkening, Rayleigh/Mie/ozone air, the Cl₂ atmosphere of the halogen planet with correlated-k terms. Writes the tables the Metal shaders read, and tests the shader's own model against the full spectrum. |
| [`acceleration-v80`](julia/acceleration-v80) | Host side of the Alveo V80 FPGA engine on macOS: bindings to the DriverKit QDMA driver, queues, the HBM layout, one right-hand-side evaluation per Runge–Kutta stage. |
| `env-metal`, `env-cuda`, `env-build` | Environments that pin the GPU backends and the library build. |

## Architecture: an Avalonia app that crosses over to Julia

```mermaid
flowchart LR
  subgraph NET[".NET 11 (C#)"]
    UI["Avalonia UI<br/>viewport, layers, timeline,<br/>inspector, assistant"]
    CLI["mograph CLI<br/>(headless)"]
    CORE["Mograph.Controls<br/>scene compiler, dynamics,<br/>project files, film encoder"]
    JS["JuliaSolver.cs<br/>P/Invoke on one Julia thread"]
  end
  subgraph GPU["Metal shaders"]
    KERR["Kerr.metal<br/>geodesic ray tracer"]
    BODIES["Bodies.metal / Halogen.metal<br/>stars, planets, air"]
  end
  subgraph JL["Julia (AOT-compiled)"]
    LIB["libmographsolver<br/>(MographSolverLib)"]
    SOLV["MographSolver<br/>BSSN · hydro · wormholes"]
    KA["KernelAbstractions<br/>Metal · CUDA · CPU"]
  end
  LOOK["MographLook<br/>(tables at build time)"]
  UI --> CORE
  CLI --> CORE
  CORE --> KERR
  KERR --- BODIES
  CORE --> JS --> LIB --> SOLV --> KA
  LIB -- "light data<br/>(solved metric)" --> CORE
  LOOK -- "look-tables.txt" --> BODIES
```

**The GUI is cross-platform .NET.** The application ([`Mograph/`](Mograph)) and its controls
([`Mograph.Controls/`](Mograph.Controls)) are built on [Avalonia UI](https://avaloniaui.net/), so the window, the
timeline, the inspector and the docking layout are one C# codebase. The same core (scene compiler, dynamics, project
format, frame renderer) also runs with no window in the [`mograph` CLI](#the-command-line), which has been run on a
Linux host (RHI-2058).

**The maths crosses over to Julia through a narrow C ABI.** [`JuliaSolver.cs`](Mograph.Controls/Preview/Relativity/JuliaSolver.cs)
loads `libmographsolver.dylib` and binds its exports as `delegate* unmanaged[Cdecl]` function pointers. The contract
([`MographSolverLib.jl`](julia/MographSolverLib/src/MographSolverLib.jl)) is deliberately plain:

- Every function takes and returns plain numbers, pointers to `double` buffers and integer handles. No Julia object
  and no Julia exception crosses. A negative return code means failure, and `mg_last_error` gives the message.
- **Julia is entered from one thread only.** Julia's garbage collector stops its threads through a fault on a
  protected page, which Julia's own signal handler must take. On a thread Julia knows, that handler takes *every*
  fault, a managed null reference included. So `JuliaSolver` owns a dedicated 64 MB-stack thread on which nothing but
  the solver calls runs, and callbacks from Julia (progress, thrust) are handed to the .NET thread pool.
- **Cancellation without calling in.** `mg_watch` gives Julia a pointer to a host-owned flag. To stop a solve, .NET
  sets memory; it never re-enters Julia from a second thread.
- **Results flow back as light data**: the solved metric, packed (Float32 header, Float16 samples) for the Metal ray
  tracer. Solves can be saved (`.mgsolve`) and re-rendered without solving again.

**Pixels stay in Metal.** The realtime and offline ray tracer ([`Kerr.metal`](Mograph.Controls/Preview/Kerr.metal)
and the spacetime layers under [`Preview/Spacetimes`](Mograph.Controls/Preview/Spacetimes)) runs on the GPU from C#.
The look physics from `MographLook` reaches it as precomputed tables
([`look-tables.txt`](Mograph.Controls/Preview/Bodies/look-tables.txt)).

## What it renders

### Kerr black holes

A rotating black hole is the Kerr solution in ingoing Kerr–Schild Cartesian coordinates, where the horizon is regular
and rays can be followed across it. The disk is a thin Novikov–Thorne disk with Doppler beaming and gravitational
redshift. Spin, disk radius, temperature and Doppler strength are live parameters in the inspector, written as
`@param` annotations in [`kerr-black-hole.metal`](Mograph.Controls/Preview/Spacetimes/kerr-black-hole.metal).

![A Kerr black hole with a thin accretion disk](docs/imgs/kerr-black-hole.jpg)

<sub>A Kerr black hole (spin a/M = 0.6) with a Novikov–Thorne disk, rendered headless by the `mograph` CLI at
3840×2160 and downscaled to 1080p (RHI-2056).</sub>

The disk's far side is lensed over the shadow, the secondary image wraps under it, and the approaching side is
brightened by Doppler beaming.

### Binary black-hole collisions

Two or more holes are **Brandt–Brügmann punctures** with **Bowen–York** extrinsic curvature for their momenta and
spins. The Hamiltonian constraint is solved for the regular part of the conformal factor, then the pair is evolved
with BSSN and moving-puncture gauge on nested grids that follow each hole. The solver tracks apparent horizons,
detects the merger (`mergedinto`), and fits the remnant's spin as its horizon settles.

> [!NOTE]
> No render of a binary black-hole merger is attached to a Linear issue yet, so this section has no merger sample.
> The closest attached frame is the same two-body machinery on two massive bodies that are not holes:

![Two free-falling masses in a spacetime solved by the Julia solver](docs/imgs/two-body-julia-solved.jpg)

<sub>Two free-falling massive spheres in a spacetime solved by the Julia library (draft quality, film time 1 s). The
solve took 107 s and the frame 698 ms of GPU time at 1080p; Julia and Metal-native solves agree to within 4/255
(RHI-2057).</sub>

### Non-stationary spinning wormholes

A traversable wormhole needs negative energy density. In Mograph it is held open by a **phantom scalar field**: a
massless scalar whose kinetic term has the "wrong" sign. With no mouth mass the static solution is the
**Ellis wormhole**; with mass it is the **Ellis–Bronnikov drainhole**, whose two mouths carry masses $m$ and
$`-m\,e^{m\pi/a}`$.

The two mouths are joined across the throat on the solver's own grid ([`Atlas.jl`](julia/MographSolver/src/Atlas.jl),
[`Kernels/join.jl`](julia/MographSolver/src/Kernels/join.jl)). As the design asks, they are **non-stationary**: each
mouth falls freely under gravity ([`Mouths.jl`](julia/MographSolver/src/Mouths.jl)), and each mouth **spins** with
Bowen–York spin curvature and drags frames. In vacuum, angular momentum that flows in through one mouth flows out
through the other ($`J_B = -J_A`$). Any other pair of spins needs matter in the throat that carries angular momentum.
Mograph supplies it as a rotating **winding pair** of phantom-field components
([`Winding.jl`](julia/MographSolver/src/Winding.jl)).

![A black hole's disk seen through a spinning wormhole mouth](docs/imgs/wormhole-hole-enters.jpg)

<sub>A black hole and its disk seen through the near mouth of a spinning wormhole (engine tier, 1080p, RHI-2045).</sub>

![A wormhole whose two mouths fall freely](docs/imgs/wormhole-free-fall.jpg)

<sub>One wormhole with both mouths in free fall, lensing the star field (golden frame, 1080p, RHI-2049).</sub>

The exotic matter is solved, not drawn. This is the starting data for a throat with one ingoing **maintenance
pulse** of its own phantom field. Panels (d) and (e) show what remains of the Hamiltonian and momentum constraints
after the solve:

![Starting data with a maintenance pulse of phantom field](docs/imgs/phantom-pulse-initial-data.jpg)

<sub>A slice through mouth A: the pulse in φ, its momentum, the curvature it carries, and the constraint residuals
(Hamiltonian rms 7.2e-5; ADM mass change −0.0313 against −0.0310 predicted). Metal, Float32 (RHI-2028).</sub>

### Black holes traversing a wormhole

A black hole, with its accretion gas, can be sent through a wormhole. In the solved tier the hole is a puncture on the
same grids as the throat, the gas is a Fishbone–Moncrief torus evolved as a Valencia perfect fluid, and the phantom
field holds the mouths open while the hole crosses. The solver measures throats, horizons around the mouths and bodies
going through ([`Wormholes.jl`](julia/MographSolver/src/Wormholes.jl)).

![The disk bursts through the far mouth](docs/imgs/wormhole-disk-bursts.jpg)

<sub>The goal film's draft: the hole's disk bursts out of the mouth toward the camera (engine tier; the collapse after
this point is hand-keyed in the draft; RHI-2045).</sub>

The passage below is 30 seconds of the crossing (film time 24–54 s), rendered by the headless CLI at 640×480 and
15 fps from a saved draft-quality solve, 36 time slices of a spacetime with a wormhole, a black hole and its disk.
No solving happened during the render: every ray read the stored metric. The 450 frames took 33 min 39 s
(4.5 s a frame).

[![The passage: a black hole crossing a wormhole (click to play on YouTube)](docs/media/passage-poster.jpg)](https://youtu.be/YxyGMGroEQA)

<sub>Click to play the passage [on YouTube](https://youtu.be/YxyGMGroEQA) (30 s, 640×480, 15 fps). The hole's shadow and its lensed disk sit inside
the mouth's rings of lensed sky.</sub>

As the camera closes in, the lensing stacks image inside image: each ring is the sky, or the disk, seen through one
more turn of light around the throat.

| | |
|:-:|:-:|
| ![The disk lensed into nested rings inside the mouth](docs/imgs/black-hole-wormhole-traversal-1.png) | ![Closer in: the disk wraps around the frame](docs/imgs/black-hole-wormhole-traversal-2.png) |
| <sub>From 5 units out: the hole's disk, its photon rings, and the rings around them.</sub> | <sub>From 3.5 units: the inner images grow, and the outer disk wraps past the edge of the frame.</sub> |

<sub>Both are viewport captures at full quality, 1089×546, which took 497 ms and 766 ms of GPU time.</sub>

> [!NOTE]
> No full-quality solve of the passage (BSSN + hydro + phantom field) exists yet: its close-out is RHI-2039, and the
> current solve still crashes at mouth B at t ≈ 5.53 (RHI-2036). The video above uses an earlier draft solve.

### Stars

A star is a look attached to a massive sphere ([`docs/star-and-planet.md`](docs/star-and-planet.md)). Its colour is
Planck's law for its effective temperature, seen through the CIE 1931 2° observer. Its limb darkening comes from the
grey Eddington atmosphere, fitted per channel to the quadratic law. Like everything else it is drawn where the
simulation put it when the light left it, and it is lensed.

![A 3,100 K red dwarf rising over the planet](docs/imgs/red-dwarf-flare.jpg)

<sub>A 3,100 K red dwarf rising over the planet, with the camera's lens flare (1080p, RHI-2045).</sub>

### Close-up planets

Planets render from orbit to a few kilometres above the ground in one shader, with no hand-off to another renderer.
The **halogen planet** (RHI-2043) is a Mars-sized world (3,390 km radius) with:

- terrain whose base statistics are matched to Mars, with an erosion filter;
- rock, frost and **liquid-chlorine lakes**, with valley gas pools;
- an atmosphere with Cl₂, whose absorption enters through correlated-k terms per colour channel;
- dust and chlorine-ice storms, soft star shadows, ambient occlusion and bounce light.

![The halogen planet from low altitude](docs/imgs/planet-below.jpg)

<sub>The planet below, in Mograph's own planet shader (RHI-2045).</sub>

![The halogen planet's sky at low sun](docs/imgs/planet-low-sun-sky.jpg)

<sub>The lowland sky at low sun, 1080p. The Cl₂ column matches the Julia reference to within 0.3% at 0, 12 and
26 km (RHI-2133).</sub>

![A dust storm front on the halogen planet](docs/imgs/planet-storm-front.jpg)

<sub>A storm front, 1080p, 9.4 s of GPU time. A storm frame costs about 3.4× a clear-air frame (RHI-2134).</sub>

### A relativistic camera

The camera is an observer with a 4-velocity, not a pinhole. At high speed the sky ahead bunches and shifts blue
(aberration and Doppler shift), and clocks follow proper time ($\tau$ is shown in the viewport).

![The approach to the wormhole at 0.74c](docs/imgs/approach-0.74c.jpg)

<sub>Accelerating at up to 0.74c toward a spinning mouth (RHI-2045).</sub>

### Films

Mograph is built to make films: a timeline with topics, beats, shots and events; keyframed layers; named cameras
that can ride a body, even through a wormhole; per-camera auto-exposure; and H.264 or ProRes output. The goal film
(RHI-2045) is one continuous take, from a low pass over liquid chlorine, through a red-dwarf rise, to a 0.74c trip into
the wormhole:

![Contact sheet of the 72.8 s goal-film preview](docs/imgs/film-contact-sheet.jpg)

<sub>72.8 s, 1,092 frames at 640×480 and 15 fps, supersampled 3×. 1 h 35 min on a shared GPU (RHI-2045).</sub>

## Procedural planets with custom shaders

A planet in Mograph is not a texture on a sphere or a mesh loaded from disk. It is a look attached to a massive body:
a block of parameters, plus Metal shader code that the ray tracer calls when a ray reaches the body. Everything on
the surface is computed per pixel, at whatever distance the camera happens to be. The same code draws the whole disc
from a million kilometres out and a single boulder from a few metres away, with no tiles, levels of detail or
hand-off between renderers.

The halogen planet ([`Halogen.metal`](Mograph.Controls/Preview/Bodies/Halogen.metal), with a double-precision C#
twin in [`HalogenTerrain.cs`](Mograph.Controls/Preview/Bodies/HalogenTerrain.cs) that the tests check it against)
shows how the pieces fit:

| Layer | How it is made |
|---|---|
| **Shape** | A ladder of noise octaves on the unit sphere. Each octave is rotated and scaled 2.03× from the last, from 3,390 km features at octave 0 to about 1 m at octave 21. Provinces, mountain belts, rifts, domes and tributaries are separate layers in the ladder. |
| **Erosion and strata** | An erosion filter cuts gullies and drainage into the slopes, and strata terrace them ([`HalogenErosion.cs`](Mograph.Controls/Preview/Bodies/HalogenErosion.cs)). |
| **Precision** | Float can't hold the planet's coordinates to a centimetre, so near the camera the noise is evaluated relative to an anchor point, and the coarse octaves run in double-float (df64, about 48 bits). This costs about 7× a float height (13 ns against 1.9 ns on an M5 Max), and matches the twin to about 0.1 mm. |
| **Ray march** | The ray steps along the height field by (altitude − height) / L, with L a slope bound, and never by less than half a pixel. |
| **Materials** | Basalt and dust albedos taken from Mars TES measurements, frost, and liquid-chlorine lakes that reflect the sky and the star ([`HalogenLakes.cs`](Mograph.Controls/Preview/Bodies/HalogenLakes.cs)). |
| **Air** | Rayleigh and Mie scattering, and Cl₂ absorption by correlated-k terms per colour channel. The slant column is integrated along each ray and matches the Julia reference (`MographLook`) to within 0.3%. |
| **Weather** | Dust and chlorine-ice storms, and heavier-than-air gas that pools in the valleys. |

The 72.8-second goal-film preview flies low over this world. This frame is 38 s in: the red dwarf rises over a
frozen chlorine lake, with the camera's lens flare.

![A red dwarf over a frozen chlorine lake](docs/imgs/planet-full-t38.png)

<sub>Film time 38 s of the goal-film preview, 640×480.</sub>

[![The goal-film showcase (click to play on YouTube)](docs/media/gargantua-poster.jpg)](https://youtu.be/bNV29ULi3TM)

<sub>Click to play the showcase [on YouTube](https://youtu.be/bNV29ULi3TM): a little of everything, from the low pass
over the planet and the red dwarf rising with its lens flare to the wormhole and the black hole's crossing.</sub>

From orbit, the same shader draws the limb, the thin band of air on the horizon and the storm systems:

[![A 4K flyover above the planet's limb (click to play on YouTube)](docs/media/flyover-4k-poster.jpg)](https://youtu.be/BZ7-9IbX6Ek)

<sub>Click to play the flyover [on YouTube](https://youtu.be/BZ7-9IbX6Ek) (10 s, 3840×2160, 30 fps).</sub>

## Beyond the event horizon: the Cauchy horizon

A spinning (Kerr) black hole has two horizons, not one. They sit where $\Delta = r^2 - 2Mr + a^2 = 0$:

```math
r_\pm \;=\; M \pm \sqrt{M^2 - a^2} .
```

The outer one, $r_+$, is the familiar **event horizon**: once inside, nothing can return to the universe it came
from. The inner one, $r_-$, is the [**Cauchy horizon**](https://en.wikipedia.org/wiki/Cauchy_horizon), named because
past it the future is no longer fixed by the initial data: the spacetime can no longer be predicted from what came
before (see also [Kerr metric](https://en.wikipedia.org/wiki/Kerr_metric)).

Between the two horizons, $r$ behaves like time: everything is carried inward, as surely as clocks move forward, and
no engine can stop it. Inside $r_-$, $r$ is a space coordinate again. A traveller there can hover, fire engines and
choose a direction. Deeper still is the ring singularity, and through the disc it spans lies a region with $r < 0$
where gravity repels.

The surprising part is the way out. A traveller inside $r_-$ who thrusts outward cannot go back the way they came:
that would mean moving backwards in time. In the exact, idealised Kerr solution they cross $r_-$ outward through its
*other* branch, which is the inner horizon of a **white hole**. The white hole then expels them, and they leave
through its outer horizon into **a new universe**, the next one in the infinite chain of the maximally extended Kerr
spacetime.

Mograph follows this exactly. Its Kerr–Schild metric has two charts, and the ray tracer and the camera switch between
them ([`Gravity.cs`](Mograph.Controls/Preview/Gravity.cs)):

```mermaid
flowchart LR
  A["Our universe"] -->|"cross r₊"| B["Between horizons<br/>r is time-like"]
  B -->|"cross r₋"| C["Inside the<br/>Cauchy horizon"]
  C -->|"thrust outward:<br/>other branch of r₋"| D["White hole"]
  D -->|"expelled through r₊"| E["A new universe"]
```

- The **ingoing chart** covers our universe, the region between the horizons and the region inside $r_-$.
- The **outgoing chart** is its time reverse. It covers the white hole and the universe it opens into.
- When a worldline leaves $r < r_-$ outward, the camera switches to the outgoing chart and the universe counter goes
  up by one. Every universe past ours has its own sky, turned and tinted its own way, and the viewport reports where
  the camera is (`inside the Cauchy horizon`, `inside a white hole`).

[![Escaping through the Cauchy horizon (click to play on YouTube)](docs/media/cauchy-horizon-poster.jpg)](https://youtu.be/eCdaQsGLSyU)

<sub>Click to play [on YouTube](https://youtu.be/eCdaQsGLSyU) (2 min 30 s). A loose depiction of the trip: a ship plunges
past the disk and through the event horizon. Inside the Cauchy horizon it fires its engines, rides out through the
white hole and into a new universe.</sub>

> [!CAUTION]
> This is the textbook geometry of an **eternal, isolated** Kerr hole, and Mograph renders it as such. In a real hole
> that formed from collapsing matter, radiation falling in piles up at the Cauchy horizon ("mass inflation"), which
> is expected to turn the inner horizon into a singularity. Whether anything could pass through is an open question,
> and the white hole and the next universe may not exist at all. The video depicts the idealised solution, not a
> prediction.

## The equations

### 3+1 split and the BSSN system

The solver evolves the spatial metric $\gamma_{ij}$ and extrinsic curvature $K_{ij}$ of slices of constant time:

```math
ds^2 = -\alpha^2\,dt^2 + \gamma_{ij}\,(dx^i + \beta^i dt)(dx^j + \beta^j dt).
```

The BSSN variables are the conformal factor $`\chi = \gamma^{-1/3}`$, the conformal metric
$`\tilde\gamma_{ij} = \chi\,\gamma_{ij}`$, the trace $K$, the trace-free conformal curvature $\tilde A_{ij}$, and the
contracted Christoffels $`\tilde\Gamma^i = -\partial_j\tilde\gamma^{ij}`$: 21 fields per node. Their evolution
equations, with $`\mathcal L_\beta`$ the Lie derivative along the shift, are

```math
\begin{aligned}
\partial_t \chi &= \tfrac23\,\chi\,(\alpha K - \partial_k\beta^k) + \beta^k\partial_k\chi,\\
\partial_t \tilde\gamma_{ij} &= -2\alpha\tilde A_{ij} + \mathcal L_\beta\tilde\gamma_{ij},\\
\partial_t K &= -D^iD_i\alpha + \alpha\big(\tilde A_{ij}\tilde A^{ij} + \tfrac13K^2\big) + 4\pi\alpha\,(E + S) + \beta^k\partial_kK,\\
\partial_t \tilde A_{ij} &= \chi\big[-D_iD_j\alpha + \alpha\,(R_{ij} - 8\pi S_{ij})\big]^{\mathrm{TF}} + \alpha\big(K\tilde A_{ij} - 2\tilde A_{ik}\tilde A^k{}_j\big) + \mathcal L_\beta\tilde A_{ij},\\
\partial_t \tilde\Gamma^i &= \tilde\gamma^{jk}\partial_j\partial_k\beta^i + \tfrac13\tilde\gamma^{ij}\partial_j\partial_k\beta^k - 2\tilde A^{ij}\partial_j\alpha \\
&\quad + 2\alpha\big(\tilde\Gamma^i{}_{jk}\tilde A^{jk} - \tfrac32\tilde A^{ij}\partial_j\ln\chi - \tfrac23\tilde\gamma^{ij}\partial_jK - 8\pi\,\tilde\gamma^{ij}S_j\big) + \beta^k\partial_k\tilde\Gamma^i - \tilde\Gamma^k\partial_k\beta^i + \tfrac23\tilde\Gamma^i\partial_k\beta^k,
\end{aligned}
```

where $E$, $S_i$, $S_{ij}$ (and $`S = \gamma^{ij}S_{ij}`$) are the energy, momentum and stress that the matter
measures in the normal frame.

### Moving-puncture gauge

1+log slicing and a Gamma-driver shift, exactly as in
[`Kernels/bssn.jl`](julia/MographSolver/src/Kernels/bssn.jl):

```math
\partial_t\alpha = \beta^k\partial_k\alpha - 2\alpha\,(K - K_0),\qquad
\partial_t\beta^i = \beta^k\partial_k\beta^i + \tfrac34\big(\tilde\Gamma^i - \tilde\Gamma^i_0\big) - \eta\,\big(\beta^i - \beta^i_0\big).
```

$K_0$, $\tilde\Gamma^i_0$ and $\beta^i_0$ are zero except on a time offset's tilted slice, whose stationary gauge they
are. Derivatives are fourth-order centred (lopsided for advection), with sixth-order Kreiss–Oliger dissipation. The
outer boundary is radiative (Sommerfeld). Time integration is the classical fourth-order Runge–Kutta method, with the
grids tied together at every stage.

### Constraints and initial data

Initial data must satisfy the Hamiltonian and momentum constraints:

```math
\mathcal H \equiv R + K^2 - K_{ij}K^{ij} - 16\pi E = 0,\qquad
\mathcal M^i \equiv D_j\big(K^{ij} - \gamma^{ij}K\big) - 8\pi S^i = 0.
```

Black holes are punctures. The conformal factor is $`\psi = 1 + \sum_n \frac{m_n}{2r_n} + u`$, the curvature of each
hole with momentum $P$ and spin $S$ is Bowen–York,

```math
\bar A^{ij} = \frac{3}{2r^2}\Big[P^i n^j + P^j n^i - (\delta^{ij} - n^in^j)\,P_k n^k\Big]
+ \frac{3}{r^3}\Big[\epsilon^{ikl}S_k n_l n^j + \epsilon^{jkl}S_k n_l n^i\Big],
```

and the regular part $u$ solves the Hamiltonian constraint. With wormholes and stars, the conformal factor and the
phantom field are solved together:

```math
\nabla^2 u = \pi\,|\partial\phi|^2\,\psi \;-\; \tfrac18\,\bar A_{ij}\bar A^{ij}\,\psi^{-7} \;-\; 2\pi\,\tilde\rho\,\psi^{-3},
\qquad \nabla\!\cdot\!\big(\psi^2\,\nabla\phi\big) = 0 .
```

### Exotic matter: the phantom field

A phantom field is a scalar whose stress-energy has the opposite sign to an ordinary scalar's. That violates the null
energy condition, which is exactly what a throat needs:

```math
T_{\mu\nu} = -\Big(\nabla_\mu\phi\,\nabla_\nu\phi - \tfrac12\,g_{\mu\nu}\,\nabla^\alpha\phi\,\nabla_\alpha\phi\Big),
\qquad \Box\phi = 0 .
```

It is evolved in first-order form with $`\Pi = -(\partial_t - \beta^k\partial_k)\phi/\alpha`$. The static
**Ellis–Bronnikov drainhole** it supports, with $`r^2 = s^2 + a^2`$, $`\alpha(s) = (\pi/2 - \arctan(s/a))/a`$ and
$`n^2 = a^2 + m^2`$, is

```math
ds^2 = -e^{-2m\alpha(s)}\,dt^2 + e^{2m\alpha(s)}\big(ds^2 + r^2\,d\Omega^2\big),
\qquad \phi = -\frac{n}{\sqrt{4\pi}}\,\alpha(s),
```

and $m = 0$ gives the Ellis wormhole $`ds^2 = -dt^2 + d\ell^2 + (\ell^2 + b^2)\,d\Omega^2`$.

### Matter: Valencia hydrodynamics

Accretion gas and stars are a perfect fluid, $`p = (\Gamma - 1)\rho\varepsilon`$, evolved in conservation form

```math
\partial_t \mathbf U + \partial_i \mathbf F^i(\mathbf U) = \mathbf S,\qquad
\mathbf U = \sqrt\gamma\,\big(\rho W,\; \rho h W^2 v_j,\; \rho h W^2 - p - \rho W\big),
```

whose matter terms feed back into the field equations as $`E = \rho h W^2 - p`$, $`S_i = \rho h W^2 v_i`$ and
$`S_{ij} = \rho h W^2 v_iv_j + p\,\gamma_{ij}`$.

### Light: null geodesics

Rays are traced backwards with the geodesic Hamiltonian

```math
H = \tfrac12\, g^{\mu\nu}(x)\, p_\mu p_\nu = 0,\qquad
\frac{dx^\mu}{d\lambda} = \frac{\partial H}{\partial p_\mu},\qquad
\frac{dp_\mu}{d\lambda} = -\frac{\partial H}{\partial x^\mu},
```

integrated with RK4, with metric gradients from forward-mode automatic differentiation. For Kerr the inverse metric is
in Kerr–Schild form,

```math
g^{\mu\nu} = \eta^{\mu\nu} - f\,k^\mu k^\nu,\qquad
f = \frac{2Mr^3}{r^4 + a^2z^2},\qquad
k_\mu = \Big(1,\ \frac{rx + ay}{r^2 + a^2},\ \frac{ry - ax}{r^2 + a^2},\ \frac{z}{r}\Big).
```

What a ray picks up is shifted by the ratio of photon energies at the emitter and at the camera, and intensity
transforms through the Lorentz invariant $`I_\nu/\nu^3`$:

```math
g = \frac{(p_\mu u^\mu)_{\text{camera}}}{(p_\mu u^\mu)_{\text{emitter}}},\qquad
I_{\text{observed}} = g^{4}\, I_{\text{emitted}} \quad\text{(bolometric)}.
```

### Stars

A star's spectrum is Planck's law and its limb darkening comes from the grey (Eddington) atmosphere:

```math
B_\lambda(T) = \frac{2hc^2}{\lambda^5}\,\frac{1}{e^{hc/\lambda k T} - 1},\qquad
T^4(\tau) = \tfrac34\,T_{\text{eff}}^4\Big(\tau + \tfrac23\Big),\qquad
\frac{I(\mu)}{I(1)} = 1 - a(1 - \mu) - b(1 - \mu)^2 .
```

## Meshes, textures and Blender

The physics is computed from the field equations, but **scene content does not have to be**. Mograph imports
arbitrary meshes and textures, so models built in Blender, Houdini, Maya or a USD pipeline can be placed in curved
spacetime and are lensed, redshifted and occluded like everything else.

| Format | How it is read |
|---|---|
| OBJ, STL, glTF / GLB | Parsed directly ([`MeshImporter.cs`](Mograph.Controls/Layers/MeshImporter.cs), [`GltfReader.cs`](Mograph.Controls/Layers/GltfReader.cs)) |
| USD, USDA, USDC, USDZ | Flattened with macOS's `usdcat --flatten` (references, payloads and nested USDZ composed), then parsed by [`UsdaReader.cs`](Mograph.Controls/Layers/UsdaReader.cs) |
| FBX | Converted to GLB with the Assimp command-line tool, or with Blender if Assimp is not installed |
| Textures | Decoded by [`TextureDecoder.cs`](Mograph.Controls/Layers/TextureDecoder.cs) and uploaded with the mesh |
| Animated clips | Imported as posed geometry over time ([`ClipImport.cs`](Mograph.Controls/Layers/ClipImport.cs)) |

Meshes are stored in a BVH ([`Bvh.cs`](Mograph.Controls/Layers/Bvh.cs)) and intersected along the bent rays. A mesh
can be given mass and free motion, so an imported model also *gravitates*. The Keystone craft in the goal film
(RHI-2146) was modelled, rigged and animated in Blender, then brought in this way.

## The GUI and realtime preview

> [!NOTE]
> No screenshot of the app is attached to a Linear issue yet, so this section describes the window in words. A
> screenshot will be added once one is attached to an issue.

The app is a docked Avalonia workspace:

- **Viewport**: the ray-traced preview, with orbit, pan, dolly and fly navigation. Its overlay shows the camera
  position, the camera's proper time τ, the spacetime in use ("exact Kerr", "superposed", "solved") and the GPU time
  of each frame.
- **Layers and Inspector**: meshes, disks, star fields, wormholes, star and planet looks, custom shader layers. Each
  parameter can be keyed.
- **Timeline**: timecode, topics, beats, shots, events and music tracks, plus an animation curve editor.
- **Assistant**: an agent panel that can read and edit the scene.
- **Shader editor**: a custom spacetime or layer is a Metal file with a small interface (`metric_lower`, `observer`,
  `trace`, `background`) and `@param` annotations that become inspector controls.

**Realtime for analytic metrics.** Spacetimes with a closed-form metric (exact Kerr, the engine-tier wormholes)
trace interactively in the viewport, which you can orbit and fly through while it renders. For scale, the Kerr frame
at the top of this page was rendered headless at 3840×2160 (2× supersampled 1080p) in 0.64 s of wall time, process
start-up included (RHI-2056).

Solved spacetimes are not realtime: they are solved first (minutes to hours), then played back and rendered from the
saved solve.

## The command line

`mograph` renders frames and films, runs solves and edits projects with no window:

```text
mograph render P.json --out F.png [--at S] [--size WxH] [--supersample N] [--numerical] [--light-speed U]
               [--solve draft|normal|high] [--solve-span S] [--solver julia|metal] [--load-solve F] [--save-solve F]
mograph film   P.json --out F.mp4|.mov [--from S] [--to S] [--fps N] [--size WxH] [--codec h264|prores]
mograph solve  P.json --quality draft|normal|high --save F [--span S] [--light-speed U]
mograph project show|set|add-layer|remove-layer|hide|show|key|camera P.json ...
```

For example, to solve a scene once and render a frame from the saved solve:

```bash
mograph solve scene.json --quality draft --save scene.mgsolve --span 15
mograph render scene.json --numerical --load-solve scene.mgsolve --at 6 --size 1920x1080 --out frame.png
```

## Hardware acceleration: Metal, CUDA and the Alveo V80

| Backend | What runs on it | Precision | Status |
|---|---|---|---|
| **Apple Metal** | The ray tracer (all tiers), the look shaders, and the Julia solver through KernelAbstractions | Single | Primary target: used for all renders shown here |
| **NVIDIA CUDA** | The Julia solver's kernels (same source, `CUDABackend()`), and the offline `kerr-dngr` renderer that reads Mograph scene bakes | Double or single | Supported in the solver's tests (`MOGRAPH_BACKEND=cuda`) and in `kerr-dngr`. The app's own solver library currently loads the Metal backend |
| **CPU** | The Julia solver | Double or single | Reference backend for the tests |
| **AMD Alveo V80 (FPGA)** | The BSSN right-hand side, one evaluation per Runge–Kutta stage | Double (IEEE 754 binary64) | In development (see below) |

### The Alveo V80 accelerator

The V80 is a custom FPGA engine for the most expensive part of the solve: evaluating the right-hand side of the
Einstein equations at every grid node, in **double precision**, for each stage of the solver's **fourth-order
Runge–Kutta** step. Per [`RTL/docs/ENGINE_HOST.md`](RTL/docs/ENGINE_HOST.md):

- One call reads the state of an $n^3$ grid ($n \le 128$) from HBM and writes $F(u)$, the rate of change of all 23
  card-side fields (21 BSSN fields plus the phantom field's $\phi$ and $\Pi$), plus the Hamiltonian constraint.
- Nine HBM pseudo-channels hold the fields, the gauge, the fluid's sources and the results, each a 64-byte word of
  eight little-endian doubles per node.
- The design target is 4 cycles per node at 350 MHz, about 11.4 ns per node, or about 24 ms for a 128³ grid.
- The engine is written in C++ for Vitis HLS ([`RTL/hls/rhs`](RTL/hls/rhs)): eleven pipelined block kinds at an
  initiation interval of 4, stitched into one engine and built for the V80 with Vivado. [`RTL/BUILD.md`](RTL/BUILD.md)
  regenerates everything from source (HLS 1–2 h, out-of-context synthesis about 2 h, the full build 5–7 h).
- The host side is a macOS **DriverKit** port of AMD's QDMA Linux driver ([`RTL/macos`](RTL/macos)), used over
  Thunderbolt 5, with `dmactl` tools and a status app. Julia drives it through
  [`julia/acceleration-v80`](julia/acceleration-v80). The host keeps the RK4 bookkeeping, the fluid and the winding
  pair; the card does the right-hand side.

> [!WARNING]
> The V80 engine has **not yet run on silicon**. As of 2026-12-20 the bitstream is still in place and route. Its C
> model matches the CPU solver bit for bit, but the whole-engine RTL simulation and back-to-back calls are still to be
> confirmed. Throughput figures are design targets, not measurements. Tracked as RHI-2148.

## Building and testing

Requirements: macOS on Apple silicon (for Metal), the .NET 11 SDK (see [`global.json`](global.json)), and Julia 1.13.

```bash
# the .NET app, the CLI and the tests
dotnet build Mograph.slnx

# the Julia solver as a C library (about ten minutes)
julia -t 8 --project=julia/env-build julia/build.jl

# run the app
dotnet run --project Mograph
```

The app finds the solver library at `julia/build/mographsolver/lib/libmographsolver.dylib`, or wherever
`MOGRAPH_JULIA_LIB` points.

```bash
# .NET tests (unit, golden frames, headless app)
dotnet test Mograph.Tests
dotnet test Mograph.AppTests

# Julia solver tests: MOGRAPH_BACKEND = cpu (default), metal or cuda
MOGRAPH_BACKEND=metal julia --project=julia/MographSolver -e 'using Pkg; Pkg.test()'

# look physics tests
julia --project=julia/MographLook -e 'using Pkg; Pkg.test()'
```

## Repository layout

```text
Mograph/                 Avalonia app: main window, docking, assistant, offline film render
Mograph.Controls/        shared core: layers, importers, timeline, scene compiler, dynamics,
  Preview/               Metal ray tracer (Kerr.metal), spacetime layers, star/planet shaders
  Preview/Relativity/    C# side of the solved tier: grids, horizons, JuliaSolver P/Invoke
Mograph.Cli/             headless `mograph` command
Mograph.Tests/           unit and golden-frame tests
Mograph.AppTests/        headless app tests
julia/MographSolver/     numerical-relativity solver (BSSN, hydro, wormholes)
julia/MographSolverLib/  C ABI over the solver, compiled by julia/build.jl
julia/MographLook/       star and planet radiative physics, writes the look tables
julia/acceleration-v80/  Alveo V80 host side in Julia
RTL/                     Alveo V80 engine: HLS sources, Vivado build, macOS DriverKit QDMA driver
docs/                    design specs, plans, look docs, README images
```

## Known limitations

**Rendering and solving times are the main limitation.** Measured examples:

| Job | Time | Source |
|---|---|---|
| Kerr frame, 3840×2160, headless, analytic | 0.64 s wall, start-up included | RHI-2056 |
| Two-body solved frame, 1920×1080 | 698 ms GPU (105 ms at 640×360) | RHI-2057 |
| Two-body draft solve, Julia library / native Metal solver | 107 s / 351 s | RHI-2057 |
| Halogen planet storm frame, 1920×1080 | 9.4 s GPU | RHI-2134 |
| Goal-film preview: 72.8 s, 640×480, 15 fps, 3× supersampling | 1 h 35 min | RHI-2045 |
| Spinning-throat starting data, one wormhole, draft | stopped after 38 min, unfinished | RHI-2026, RHI-2059 |

The spread runs from under a second for an analytic frame to hours for a short film or a spinning-throat solve.
Scaling the film preview's cost by pixel count (an extrapolation, not a measurement), the same 72.8 s at 4K would take
about 43 hours on one GPU, and 8K about four times that. A solved spacetime also has to be solved before its first
frame can be drawn.

Other known limitations:

- **Single precision on Metal.** Apple GPUs have no fast double precision, so Metal solves run in Float32. Double
  precision is available on the CPU and CUDA backends, and is the purpose of the V80 engine.
- **The V80 accelerator is not yet on silicon** (see above).
- **CUDA is not wired into the app's solver library yet.** The solver kernels run on CUDA in Julia, but
  `libmographsolver` is built against Metal.
- **Long solves drift.** Holes lose mass over long solves (RHI-2037). A disk going through a wormhole crashes at mouth B
  at t ≈ 5.53 (RHI-2036). The maintenance pulses that keep a throat open are still being searched for (RHI-2030), and
  a wormhole-join instability near t ≈ 13–14 blocks that search.
- **Wormhole collapse is hand-keyed in the film draft.** The solved passage of the hole as the near mouth closes is
  RHI-2038. The pinch-off wave in the draft is a renderer effect.
- **The renderer clamps the throat** to radius ≤ 20 and length ≤ 50 scene units.
- **Planet artefacts**: blocky lake shorelines from the 5.9 km lake grid, and a faint dark rectangle in the ground
  (RHI-2135). Near-ground lighting costs 46–57% extra frame time (RHI-2149).
- **The lens flare** ignores terrain and relativity.
- **macOS for the GUI renders.** The Avalonia UI is cross-platform, but the ray tracer is Metal, so interactive
  rendering needs a Mac. The headless CLI runs elsewhere (RHI-2058), and `kerr-dngr` covers CUDA offline rendering.
