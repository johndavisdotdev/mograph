# Procedural (per-sample, closed-form) erosion terrain functions for a GPU ray-marched planetary heightfield

Scope note: ~20 tool calls; several publisher pages (Eurographics DL) returned 403, so for Grenier 2024 and Tzathas 2024 only abstract-level snippets via search were available. Anything not backed by a link is placed under Inferences or Gaps, not Cited Findings.

## 1. What are the current per-pixel "erosion noise" methods?

### Takeaway
The live lineage is: IQ derivative-damped fBm (2008-era, foundational) -> guil "Gavoronoise" -> Clay John "Eroded Terrain Noise" (2018) -> Fewes (2023) -> Rune Skovbo Johansen's Phacelle noise (Jan 2026) and Advanced Terrain Erosion Filter (Mar 2026). The Johansen filter is a point-wise, derivative-returning, octave-loop filter on top of any height function; it is the closest drop-in match for the target renderer. Academic parallels: Grenier et al. CGF 2024 (Phasor-based, GPU, needs a coarse input terrain) and Dendry (2019, point-wise but far too slow for a shader).

### Cited Findings
- **IQ derivative-damped fBm** (foundational, pre-2018): each octave is value noise returning height and 2 partial derivatives; derivatives are summed (`d += dn`) and each octave's amplitude is divided by `1 + dot(d,d)` (`a += b*n/(1+dot(d,d))`), so steep areas lose fine detail and flat areas stay smooth. Article uses 15 octaves and a 2x2 rotation per octave. Cost is near plain value noise plus a few multiplies/octave. Gives analytic normals; analytic derivatives are quoted as ~5x faster than central differences. Warns that the cubic fade 3x²-2x³ has discontinuous 2nd derivatives (visible seams in fBm) so use the quintic; `abs()`-style shaping (ridged) breaks the simple derivative-accumulation rule — [IQ morenoise](http://iquilezles.org/articles/morenoise/)
- **Lineage of the erosion filter**: Clay John's 2018 "Eroded Terrain Noise" (shadertoy.com/view/MtGcWh) derived from guil's gavoronoi4 (Gavoronoise, shadertoy.com/view/llsGWl), refined by Fewes 2023 (shadertoy.com/view/7ljcRW), adapted by Johansen 2025; Gavoronoise was inspired by Gabor and Voronoi noise and uses cosine-only kernels with a global (not per-pixel) stripe direction — [Johansen, Phacelle post](https://blog.runevision.com/2026/01/); [Johansen, erosion filter post](https://blog.runevision.com/2026/03/); [runevision gist](https://gist.github.com/runevision/c867c458f06284ad4c0f8aa3b974bc59)
- **Phacelle noise (Jan 2026)** ("phase"+"cell"): directional stripe noise developed for erosion. Simple Phacelle: 16 inner-loop iterations (4x4 cells), 1 input sample; Sampled Phacelle: 16 loops and 16 input samples; vs Phasor Shadertoy 400 (5x5x16) or corrected 144 (3x3x16) loops and input samples. Interpolates both cosine and sine kernels so output can be normalised to constant amplitude. Phacelle weights are shifted so they reach zero at cutoff (fixes Phasor's grid-line artifacts). Simple Phacelle shows stripe discontinuities where input direction changes — acceptable because masked in erosion. Author notes multiplying the direction vector onto the interpolated result gives derivatives cheaply. Phasor co-author notes Phacelle gives no frequency guarantees or isotropy control. No licence stated on that page — [Johansen, Phacelle](https://blog.runevision.com/2026/01/)
- **Advanced Terrain Erosion Filter (Mar 2026)**: point-wise noise adding branching gullies/ridges on top of *any* height function; each sample independent (GPU/chunk friendly). Height gradient orients stripes (extruded sine: cosine = height offset, sine = slope). Each octave adds smaller stripes aligned to slopes left by earlier octaves; lacunarity typically 2. Grid cells with random pivot (Worley-like), neighbours blend smoothly. Released under MPL-2.0. Reference shaders: Shadertoy wXcfWn (advanced), 33cXW8 (clean/frequency approach), sf23W1, t3dyWl (Phacelle animation) — [Johansen, erosion filter](https://blog.runevision.com/2026/03/)
- **Port with parameters/costs** (bevy_erosion_filter, WGSL, MPL-2.0): defaults octaves=5 (range 1-8, "main cost control"), lacunarity 2.0, gain 0.5; each octave = 16 cell evaluations each with ~1 cos, 1 sin and a few multiplies → 80 cell evaluations at default, "a few hundred ALU ops per fragment"; reads no neighbouring samples; base height fbm returns vec3(h, dh/dx, dh/dy); filter returns `delta` (height + slope change) added to base; normal = normalize(vec3(-d.y, -d.z, 1)); suggests fewer octaves for shadow passes; no AA/LOD handling described; suggests small guard band on cube-map face UVs — [bevy_erosion_filter README](https://docs.rs/crate/bevy_erosion_filter/latest/source/README.md)
- **Grenier, Guérin, Galin, Sauvage, "Real-time Terrain Enhancement with Controlled Procedural Patterns", CGF 43(1) 2024 (e14992)**: structured noise built on Phasor noise adapted to slope orientation/water flow; adds spatially varying erosion-like ravines to a *low-resolution input terrain* in real time; patterns cascade (narrow nested in wide); palette of control maps; GPU implementation; CC BY-NC 4.0; no code/project page found — [EG DL abstract via search](https://diglib.eg.org/handle/10.1111/cgf14992)
- **Dendry** (Gaillard, Benes, Guérin, Galin, Rohmer, Cani; I3D 2019): procedural function evaluated locally at a single point, returns distance to an implicitly built tree, small memory; produces heightfields with coherent river networks; ~10 s for 512x512 on a quad-core CPU; code at mgaillard/Noise — [Purdue CGVLab page](https://cs.purdue.edu/cgvlab/www/publications/Gaillard19I3D); [PDF](https://www.cs.purdue.edu/cgvlab/www/resources/papers/Gaillard-2019-Dendry_A_Procedural_Model_for_Dendritic_Patterns.pdf); [code](https://github.com/mgaillard/Noise)
- **Ridged/hybrid multifractal** (Musgrave, 1989-2003, foundational): a Musgrave terrain PDF exists but was not fetched — [Musgrave notes](https://klasses.cs.uchicago.edu/archive/2015/fall/23700-1/final-project/MusgraveTerrain00.pdf) (no claims taken from it here).

### Per-technique summary table (cost per height sample; derivatives; point-wise?)
| Technique | Reproduces | Cost / sample | Analytic derivs | Point-wise in march loop |
|---|---|---|---|---|
| IQ damped fBm (pre-2018) | flat plains vs rugged slopes | N octaves of value noise (15 in article) | yes (exact, for smooth fade) | yes |
| Ridged/hybrid multifractal (Musgrave) | sharp ridges, detail-by-altitude | N octaves | only if shaped carefully (abs breaks IQ rule) | yes |
| Clay John/Fewes erosion (2018/2023) | slope-aligned gully stripes | octaves × ~16 cell kernels (per Johansen/bevy lineage) | yes (approximate) | yes |
| Johansen Phacelle + Erosion Filter (2026) | gullies, V-valleys, pointed peaks, ridge/drainage map | ~16 cells/octave, 5 octaves default = 80 + base fBm | yes, author says "not very accurate" | yes (no neighbours read) |
| Grenier 2024 (Phasor-based) | cascaded erosion ravines | Phasor-based (cost not retrieved) | not retrieved | needs coarse input terrain; per-pixel GPU eval claimed |
| Dendry 2019 | dendritic river networks | ~10 s / 512² on 4 cores | not stated | yes in principle, far too slow for shader |

### Inferences
- For the target kernel the practical path is: keep the existing 22-octave gradient-noise fBm as the base height *with analytic gradient* and apply the erosion filter as an additive delta using that gradient; the filter needs only height+gradient, not neighbours.
- Johansen's filter is 2D (height over a plane). On a sphere it must be fed a per-cube-face or tangent-plane 2D domain (the bevy README's cube-map guard-band remark is the only cited hint); seam handling and double-float local origin are unaddressed in sources.
- The author's own caveat that derivatives are "not very accurate" matters: use finite differences or a normal from the eroded gradient only at the final hit, not for step-size/Lipschitz bounds.
- 80 extra cell evals/sample (+ base) on every march step at 8K is likely too costly; apply erosion octaves only near the surface (e.g. after coarse march converges, or on a distance-tapered octave count).

### Gaps
- Exact Shadertoy code and per-sample ALU counts for Advanced Erosion Filter not retrieved (only README + blog).
- Grenier 2024 full text (cost, derivatives, how it handles a high-res base) was 403; unverified.
- No source found for derivative-damped IQ fBm being Lipschitz-safe for sphere tracing.

## 2. How do production systems model canyons, mesas, buttes, strata, terraces, cliffs, talus, alluvial fans, sediment fill in closed form?

### Takeaway
I found few citable primary sources for closed-form production recipes. The generic method is a stepped/banded function of height perturbed by low-frequency noise and masked by slope. Talus, alluvial fans and sediment fill appear mainly as simulation outputs or as fade/mask rules rather than published shader formulas.

### Cited Findings
- Houdini's Strata/terrace tools apply bands over the whole map unless masked; default erosion tends to erode terraces away; feature masks by slope or height localise terraces — [Houdini heightfield docs](https://www.sidefx.com/docs/houdini/heightfields_cop/strata.html)
- Real-time terrain shaders compute height, slope and normal per pixel for texturing (Frostbite/Andersson, SIGGRAPH 2007) — [Andersson notes](https://www.advances.realtimerendering.com/s2007/Andersson-TerrainRendering(Siggraph07)-CourseNotes.pdf)
- Paris et al. TOG 2019 "Terrain Amplification with Implicit 3D Features" generates caves, overhangs, cliffs, arches from a 2D heightfield via an implicit model; related work on stratified erosion and invasion percolation for slot canyons, sea arches, stratified cliffs, hoodoos — [HAL](https://hal.archives-ouvertes.fr/hal-02273097); [UCT PDF](https://people.cs.uct.ac.za/~Jgain/wp-content/papercite-data/pdf/paris2019.pdf)
- Johansen's filter uses an altitude-based "fade target" (−1 valleys to +1 peaks) so gullies fade toward valleys; this gives V-shaped valleys and crisp peaks and effectively implements a height-above-local-base mask. Limitation: fails when a valley is higher than a peak; curvature-based fade considered but costly — [Johansen](https://blog.runevision.com/2026/03/)
- Johansen: the bevy port's `-0.65*magnitude` lift/carve and suppression of erosion by a mask (e.g. below sea level) — [README](https://docs.rs/crate/bevy_erosion_filter/latest/source/README.md)

### Inferences
- (From general knowledge, uncited) Terrace/strata closed form: `h' = h + A * (smoothstep-staircase(h/period + noise) - h/period)`, with period/phase perturbed by low-freq noise, strength gated by `smoothstep(slope)` so strata show on cliffs, plus layer-dependent erodibility (alternating hard/soft bands changing local slope). Must be applied before the gradient-driven erosion filter or it will be erased/misaligned (matches Houdini note that erosion removes terraces).
- Rift canyons with terraced strata: carve with a distance-to-rift-axis profile (flat floor via clamp/smooth-min = sediment fill; steep walls); apply stair function in the wall region only; the erosion filter then adds gullies on walls.
- Talus: slope-gated detail attenuation (IQ damping) + concave apron `h += k*smooth(min(slope threshold))` at cliff base; alluvial fans as radial-cone additions at gully outlets are not available point-wise without the drainage map — the filter's `ridge_map` (drainage) is the only cited point-wise proxy.

### Gaps
- No primary source found for GDC talks (Horizon Zero Dawn, Ghost Recon Wildlands, Far Cry) on these specifics; not searched deeply.
- No citable closed-form for alluvial fans / talus / sediment flats.

## 3. Academic work 2018–2026: erosion realism, closed-form vs grid

### Takeaway
Most erosion-realistic academic work needs a grid (simulation or learned). Point-wise exceptions: Dendry (2019), Grenier 2024 (given a coarse base), Johansen (non-academic), and InfiniteDiffusion (claims constant-time random access but via heavy neural inference, not shader-feasible).

### Cited Findings
- Galin, Guérin, Peytavie, Cordonnier, Cani, Benes, Gain, "A Review of Digital Terrain Modeling", CGF 38(2) 2019 (EG STAR), pp. 553–577: classifies methods as procedural, physically-based simulation, example-based; compares on landform variety, realism, scale, control, performance — [Purdue PDF](https://www.cs.purdue.edu/homes/bbenes/papers/Galin19CGF.pdf); [EG DL](https://diglib.eg.org/handle/10.1111/cgf13657)
- Schott, Paris, Fournier, Guérin, Galin, "Large-scale Terrain Authoring through Interactive Erosion Simulation", TOG 42 (2023): terrain defined by uplift; relief from stream-power erosion; speed from approximating drainage area/flow routing; incremental editing. **Grid-based** — [project page](https://h-schott.github.io/publications/uplift/publi_uplift.html)
- Cordonnier et al. 2016 (EG) "Large Scale Terrain Generation from Tectonic Uplift and Fluvial Erosion": crust uplift + stream power. **Grid** — [PDF](https://www.cs.purdue.edu/homes/bbenes/papers/Cordonier16CGF.pdf)
- Schott, Galin, Guérin, Peytavie, Paris, "Terrain Amplification using Multi-Scale Erosion", TOG 43(4) (SIGGRAPH 2024): low-res input → hydrologically consistent high-res via fast approximation of thermal + stream-power erosion with deposition at several scales. **Grid** — [project page](https://h-schott.github.io/publications/mserosion/publi_mserosion.html)
- Tzathas, Gailleton, Steer, Cordonnier, "Physically-based Analytical Erosion for fast Terrain Generation", CGF 43(2) 2024 (EG 2024): uses analytical stream-power solutions to give terrain at a chosen time without time-stepping; but extension to 2D heightmaps uses a multigrid-accelerated iterative process plus landslide/hillslope treatments. **Not per-sample** — [EG DL via search](https://diglib.eg.org/handle/10.1111/cgf15033); [PDF](https://diglib7.eg.org/bitstream/handle/10.1111/cgf15033/v43i2_31_15033.pdf)
- Learned: Lochner et al. 2023 (diffusion, heightfield authoring, drainage evaluation), Terrain Diffusion Network (AAAI-24, multi-level), TerraFusion (2025, joint height+texture) — [arXiv 2308.16725](https://arxiv.org/pdf/2308.16725v1.pdf); [AAAI-24](https://ojs.aaai.org/index.php/AAAI/article/view/29150/30175); [arXiv 2505.04050](https://arxiv.org/abs/2505.04050). All grid/tile outputs.
- Goslin, "InfiniteDiffusion" / Terrain Diffusion (arXiv 2512.08309, Dec 2025): hierarchy of diffusion models + Laplacian encoding; claims seamless infinite extent, seed consistency, constant-time random access, real-time on consumer GPU — [arXiv](https://arxiv.org/abs/2512.08309)
- Dendry and Génevaux-line river-network work: see §1.

### Inferences
- Closed-form per-sample & shader-viable: Johansen filter, IQ damped fBm, ridged multifractal. Needs precomputed grid: Cordonnier 2016, Schott 2023/2024, Tzathas 2024, GAN/diffusion work, Grenier 2024 (needs coarse input). Possible hybrid for a 6,780 km planet: a coarse (e.g. 8–32 km cell) simulated uplift/drainage grid (Schott/Cordonnier style) baked once to a cube-map texture to drive massif placement, rift axes and drainage direction, with per-sample erosion filter supplying everything below ~1 km. This matches Grenier's architecture (coarse input + procedural enhancement).
- Learned methods are not usable inside a ray-march loop; they could only generate offline base-grid inputs.

### Gaps
- Actual Tzathas per-sample cost and whether their solution can be queried point-wise: not retrieved (403).
- Lochner 2023 details and GAN-based (e.g. pre-2023) work not verified in depth.
- Cordonnier 2016 and Paris 2019 are pre-2020/early; Paris 2019 is a volumetric/implicit method, not a pure heightfield function.

## 4. Visual tells of plain fBm/ridged noise vs real eroded terrain, and fixes

### Takeaway
Cited sources directly name: no erosion/weathering signs ("pristine"), lack of drainage networks, and uniform roughness; the fixes are slope-feedback damping, slope-aligned gullies with drainage/ridge maps, and altitude/slope fade.

### Cited Findings
- Procedural terrains "tend to appear pristine and lack signs of erosion and weathering" — summarised from learned-terrain literature (search snippet; [AAAI-24 Terrain Diffusion Network](https://ojs.aaai.org/index.php/AAAI/article/view/29150/30175), [TerraFusion](https://arxiv.org/abs/2505.04050))
- Dendry paper motivation: earlier procedural methods needed simulation or context-dependent evaluation to get coherent river networks; plain noise lacks globally consistent branching — [Purdue Dendry page](https://cs.purdue.edu/cgvlab/www/publications/Gaillard19I3D)
- IQ: derivative feedback gives flat areas next to rugged ones (plain fBm has uniform roughness) — [IQ morenoise](http://iquilezles.org/articles/morenoise/)
- Johansen: gully stripes aligned to slope, V-valleys and pointed peaks, drainage lines from the ridge map; frequency-approach flaw: bulges at valley bottoms; fade approach fixes it. Residual tells: broken ridge lines, drainage lines stopping partway down slopes, parameter sensitivity, 2nd-order discontinuities hidden by multiple octaves — [Johansen](https://blog.runevision.com/2026/03/)

### Inferences
- (Uncited, general) Additional tells: statistical self-similarity at all scales, symmetric up/down slopes, no sediment flats (valleys as rough as peaks), no scale break between hillslope and channel, no stratigraphic control, isotropic noise ignoring flow direction. Fixes: valley-floor flattening (soft-min / clamp by height-above-base), slope-dependent amplitude, strata, flow-aligned anisotropy.
- The filter reproduces gullies and V-valleys, but not true sediment flats or fans; add via explicit mask (height-above-base below threshold → smooth/lower amplitude).

### Gaps
- No quantitative comparison (power spectrum, hypsometry) source found.

## 5. Anti-aliasing / band-limiting by pixel footprint

### Takeaway
Sources confirm octave-by-octave accumulation as the band-limiting mechanism, but none gives a footprint-based fade rule for erosion filters; the bevy port explicitly describes no AA/LOD handling beyond octave count.

### Cited Findings
- IQ: adding detail one octave at a time is "an easy way to band limit our shapes for the purposes of LOD"; suggests detuned lacunarity (2.01/1.99) and rotating the domain per octave in 2D to break repetition; no footprint rule given — [IQ fBm](https://iquilezles.org/articles/fbm/)
- bevy port: no anti-aliasing/LOD; octave count is the only cost knob; shadow passes should use fewer octaves — [README](https://docs.rs/crate/bevy_erosion_filter/latest/source/README.md)
- Johansen's article states it doesn't cover anti-aliasing or band-limiting — [Johansen](https://blog.runevision.com/2026/03/)

### Inferences (not cited)
- Standard practice: weight each octave by `w = clamp((λ_o/ (k·footprint)) − 1, 0, 1)` or smoothstep on `f_o·footprint`, with footprint = pixel angle × ray distance; stop the loop when w=0. For the erosion filter, fade the *delta* contribution of octave o the same way and, because octaves feed forward (each octave's faded output is next fade target), freezing at the cutoff octave is consistent. Footprint at 1 km range, 8K (7680 px), 60° FOV ≈ 1000·2·tan30°/7680 ≈ 0.15 m/pixel; at 10 km altitude ≈ 1.5 m/pixel. With base lacunarity 2.03 and 22 octaves, the finest octave wavelength should be ~0.3 m; the 5-octave erosion filter should start at ~wavelength 1–2 km and bottom out near ~60–120 m, so the filter's octaves fall inside the range already faded by the base fBm.
- Damped/derivative-feedback fBm and filter outputs do change when octaves are dropped (slope feedback), so fading changes the macro look slightly; fade smoothly, don't hard-cut, to avoid shimmering in film.

### Gaps
- No source for derivative-aware octave fading, nor for temporal stability of erosion filters under camera motion.
- No cited method for double-float domain handling with the cell-hash noise; hashing needs integer cell IDs relative to a local origin (inference).

## Feasibility versus the target renderer (consolidated inference)
- Closest match: Johansen erosion filter (MPL-2.0) + existing analytic-gradient fBm. Per-sample extra cost ≈ 16 × octaves cell evals (80 at default). Budget: apply during final surface refinement, and use a reduced octave count during marching; cull by distance (footprint fade).
- Hybrid architecture: low-res baked planetary drainage/uplift grid (cube-map) + point-wise filter below; use grid to supply gradient direction/fade target for rifts and massifs, avoiding the filter's valley-higher-than-peak failure.
- Not feasible per-sample: simulation-based (Cordonnier/Schott/Tzathas), learned (diffusion/GAN), and Dendry at shader rates (~10 s/512² CPU).
- Risks flagged by sources: inaccurate derivatives, parameter sensitivity, no AA guidance; sphere mapping and double-float handling are unspecified in any source.
