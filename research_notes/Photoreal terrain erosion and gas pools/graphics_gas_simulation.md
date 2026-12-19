# Graphics literature on dense (heavier-than-air) gas settling into terrain, and procedural density fields for a ray-marcher

Scope note: ~19 tool calls. The Pixar library site (graphics.pixar.com/library/*) now 301-redirects every URL to a generic page, so Pixar paper text could not be read. Pixar items below are limited to what search results and the SIGGRAPH history archive confirmed. Anything not backed by a fetched or search-result source is in Inferences or Gaps. Older foundational work is marked **[older]**.

## Q1. What has Pixar published on fluid simulation, smoke/gas, volumetric modelling and rendering?

### Takeaway
Pixar's published volume work is about rendering (production path-traced volumes, RenderMan), not dense-gas simulation. I found no Pixar paper on heavy gas, gravity currents or fog settling in terrain. The most relevant Pixar items are the 2017 Production Volume Rendering course and the 2023 Elemental volume talk.

### Cited Findings
- "Production Volume Rendering", SIGGRAPH 2017 course, by Julian Fong (Pixar), Magnus Wrenninge (Pixar), Christopher Kulla (Sony Pictures Imageworks) and Ralf Habel (Walt Disney Animation Studios). It focuses on path tracing: fundamentals for adding volume rendering to an existing path tracer, plus optimization techniques. ACM DOI 10.1145/3084873.3084907. — [Pixar library listing (search result)](https://graphics.pixar.com/library/ProductionVolumeRendering), [SIGGRAPH history archive](https://history.siggraph.org/?p=61006)
- The 2017 course says ray marching and precomputed lighting/shadowing, as discussed at the 2011 course, are "not advisable for production purposes in 2017" (this is the search tool's paraphrase of the course intro, not a direct quote I read). — [Pixar PVR course](https://graphics.pixar.com/library/ProductionVolumeRendering)
- The course notes include sections on motion blur (smeared, microvoxel, Eulerian). — search result summary of [Pixar PVR course](https://graphics.pixar.com/library/ProductionVolumeRendering)
- "Volume Rendering for Pixar's Elemental", SIGGRAPH 2023 talk by Julian Fong. It describes updates to RenderMan's volume renderer, driven by complicated volumetric assets in Soul and Elemental, including water-based characters. — [Pixar library](https://graphics.pixar.com/library/ElementalVolume), [SIGGRAPH history](https://history.siggraph.org/learning/volume-rendering-for-pixars-elemental-by-fong)
- "Art-Directable Multiple Volumetric Scattering" by Magnus Wrenninge (DOI 10.1145/2775280.2792512). The abstract says multiple scattering is essential for high-albedo media, optically thick media need scatter orders "upwards of 100 bounces", and anisotropic effects must be handled. It builds on wavefront tracking (Miller et al. 2012) and the shadow-based "contrast approximation" from "Oz: The Great and Volumetric" (SIGGRAPH 2013 talk, Wrenninge, Kulla, Lundqvist, Sony Pictures Imageworks). — [SIGGRAPH history](https://history.siggraph.org/learning/art-directable-multiple-volumetric-scattering-by-wrenninge), [Unpaywall record](https://unpaywall.org/10.1145%2F2775280.2792512)
- The 2011 SIGGRAPH volume courses ("Fundamentals", "Systems") were taught by Wrenninge and Nafees Bin Zafar. Wrenninge later wrote the book *Production Volume Rendering: Design and Implementation* (CRC Press, 2012). — search-result summary citing [history.siggraph.org](https://history.siggraph.org/?p=61006)
- The 2011 notes describe a common pipeline in which simulations are run first and written as caches that feed the normal rendering pipeline. — [2011 Systems notes](https://cg.informatik.uni-freiburg.de/intern/seminar/volumeRenderingProductionSystems2011.pdf)
- Pixar's technology page lists these open-source releases: OpenUSD, OpenSubdiv, OpenTimelineIO. None is a volume or fluid tool. It points to research.pixar.com for publications, which did not load for me. — [pixar.com/technology-libraries](https://www.pixar.com/technology-libraries), [research.pixar.com](https://research.pixar.com/)
- RenderMan docs say the density of the volume is the most typically used variable for smoke. — [RenderMan wiki](https://rmanwiki.pixar.com/x/TosNB) (search-result snippet only)

### Inferences
- Pixar's volume work (cached grids, deep multiple scattering) assumes the density comes from a stored or simulated field. None of it addresses a procedural, simulation-free fog layer. Inference from the absence of such an item in my results, not a proven negative.
- The only directly transferable Pixar items are the scattering approximations (Wrenninge's multi-bounce approximation and the 2013 "contrast approximation") and the tracking and sampling material in the 2017 course.
- OpenVDB is not in Pixar's open-source list on the page I read. My belief is that it is a DreamWorks project, but I did not verify that.

### Gaps
- I could not read the text of the 2017 course or the Elemental talk. I do not have verified statements from them about delta/ratio tracking or grazing-angle handling.
- I could not confirm the year of "Art-Directable Multiple Volumetric Scattering". The DOI suggests SIGGRAPH 2015 talks, which is unverified.
- I could not load the full Pixar publications list (research.pixar.com failed to load). There may be Pixar fluid or noise papers I did not find.

## Q2. Standard graphics methods for buoyancy-driven flow with negative buoyancy

### Takeaway
Stam-style smoke solvers already include a density-proportional downward force (the sign convention is the one that makes heavy gas sink), so negative buoyancy is a parameter choice in grid solvers. The graphics literature has no dedicated dense-gas or gravity-current method that I could find. Physics-side, gravity currents are modelled with shallow-water equations plus a front condition.

### Cited Findings
- **[older]** Fedkiw, Stam, Jensen, "Visual Simulation of Smoke", SIGGRAPH 2001. Buoyancy is modelled as f_buoy = −α ρ z + β (T − T_amb) z, with z = (0,0,1) pointing up, T_amb the ambient temperature, and α, β positive constants. The force is zero when ρ = 0 and T = T_amb. The paper says "Heavy smoke tends to fall downwards due to gravity while hot gases tend to rise due to buoyancy." It also introduces a vorticity confinement term to restore small-scale rolling features lost on coarse grids. It uses inviscid Euler equations and semi-Lagrangian advection. — [paper PDF (Eq. 8, read via local pdftotext)](http://web.stanford.edu/class/cs237d/smoke.pdf), [project page](https://www.graphics.stanford.edu/papers/smoke/)
- **[older]** Foster and Metaxas (SIGGRAPH 1997) address hot-gas convection, turbulence and vorticity with thermal buoyancy. This is the hot-gas lineage, not dense gas. — [paper](https://pages.cs.wisc.edu/~chaol/data/cs777/foster-metaxas-turbulent_gas.pdf) (search-result summary)
- Gravity currents "may be simulated by the shallow water equations", with the leading edge needing special treatment because it behaves as a discontinuity. — [Wikipedia: Gravity current](https://en.wikipedia.org/wiki/Gravity_current)
- Front speed relation: Fr = u_f / √(g′h), with g′ the reduced gravity and h the current height. Fr is usually near 1 (about 0.7–1.4), found from experiment, not derived. — [Wikipedia: Gravity current](https://en.wikipedia.org/wiki/Gravity_current)
- Heavy-gas dispersion in the atmosphere is described as a gravity current with an initial gas-to-air density ratio of about 1.5 to 5. Chlorine at about 2.45× air falls inside that range. — [Wikipedia: Gravity current](https://en.wikipedia.org/wiki/Gravity_current)
- SideFX Pyro docs describe buoyancy as an upward force scaled by the difference between ambient and voxel temperature, so hotter gas gets more lift and cooler gas sinks (via search-result summary). The background page says "Hot gas is less dense and rises due to buoyancy" and describes pressure projection, advection, and a sparse solver tracking an active region by a mask field. It does not state that cool gas sinks. — [Pyro background](https://www.sidefx.com/docs/houdini/pyro/background.html), [Pyro Solver node](https://www.sidefx.com/docs/houdini/nodes/dop/pyrosolver)
- SideFX forum posts suggest a negative buoyancy direction or negative temperature to make smoke sink. These are user posts, not documentation. — [forum thread](https://www.sidefx.com/forum/topic/30471/)

### Inferences
- With Fedkiw's convention, a heavy gas needs the density term (−α ρ z) to dominate, or a negative-temperature emitter in a Pyro-style solver. This only works inside a grid solver.
- For a procedural renderer, the shallow-water relations (g′ = g·(ρ_gas − ρ_air)/ρ_air, with ρ_gas/ρ_air ≈ 2.45 giving g′ ≈ 1.45 g) can set the layer's depth scale and front speed. This is my derivation from the cited reduced-gravity definition. The depth scale is then something to match to the 9 km canyons by choice.
- Vorticity confinement and wavelet turbulence are grid-solver add-ons. They need a base velocity field and a grid, so they do not fit a per-sample procedural evaluator.

### Gaps
- I did not retrieve the text of Boussinesq-based variable-density or low-Mach graphics solvers, wavelet turbulence (Kim et al. 2008), or Schechter and Bridson (SCA 2008, found in search but not read). I cannot cite their treatment of heavy gas.
- No graphics paper specifically on dense-gas gravity currents turned up. Searches returned only Fedkiw 2001 and general gravity-current physics.
- Houdini's docs, as far as I read them, do not explain "cooler than ambient sinks" outside the search-result summary.

## Q3. Graphics work on ground fog, valley fog, mist in hollows, or heavy gas pooling in terrain

### Takeaway
I found no peer-reviewed graphics paper on valley fog or gas pooling in terrain. The practical state of the art is height-based exponential fog with analytic integration, plus noise and engine-level height or volume controls.

### Cited Findings
- Analytic height fog: density d(y) = a·e^(−b·y). The integral along a ray has the closed form fogAmount = (a/b)·e^(−ro.y·b)·(1 − e^(−t·rd.y·b))/rd.y. It costs one extra division over plain fog, and low-altitude parts get more fog. — [Inigo Quilez, "Better Fog"](https://iquilezles.org/articles/fog/)
- Quilez's articles also cover terrain as a heightfield y = f(x,z) and analytic sphere density instead of ray-marching. — [terrain marching](https://iquilezles.org/articles/terrainmarching), [sphere density](https://iquilezles.org/articles/spheredensity/) (search-result summaries only)
- Analytic integrals for constant and linear-density fog are derived in a blog post. — [Analytic Fog Density](https://blog.demofox.org/2014/06/22/analytic-fog-density/)
- A thesis notes the weakness of height and depth fog: uniform density, so it cannot be animated. — [core.ac.uk thesis](https://core.ac.uk/download/237085222.pdf) (search-result snippet)
- Unreal Engine local fog volumes combine radial and height density with a Height Fog Falloff control. CryEngine volumetric fog has a bottom and top height. — [Unreal docs](https://dev.epicgames.com/documentation/unreal-engine/local-fog-volumes-in-unreal-engine), [CryEngine docs](https://cryengine.com/docs/static/engines/cryengine-5/categories/23756816/pages/56660014)
- A Three.js developer built terrain-following ground fog on the GPU using noise-varied density. — [discourse.threejs.org](https://discourse.threejs.org/t/high-performance-ground-fog-for-games-three-js/88522)
- A Eurographics 2011 paper on height-field volume rendering (Baboud et al.) appears in results. I did not read it. — [Baboud 2011](https://graphics.tudelft.nl/~eisemann/publications/Baboud2011HeightField/article.pdf)

### Inferences
- A constant fog base level fails for this project because the planet's canyons are deep and the layer must follow each canyon's local floor, not one global altitude.
- The one-division analytic form suggests a cheap special case: if the gas layer is a flat-topped fill (top at a level, density exponential below it), transmittance along a segment can be computed in closed form with no marching of the gas itself.

### Gaps
- No source found for valley-specific fog techniques in the literature. The terrain-anchored fog-volume patent in the search results was not read in detail.
- Baboud et al. 2011 was not read, so I cannot say whether it solves heightfield-bounded media.

## Q4. Divergence-free procedural fields and biasing density into concavities

### Takeaway
Curl noise (Bridson 2007) gives a cheap, evaluate-anywhere divergence-free velocity field that respects solid boundaries. I found no published technique that biases a procedural fog field to fill terrain depressions. Combining a concavity or AO mask with height-based density is a standard shader idea with no paper I could cite.

### Cited Findings
- **[older]** Bridson, Hourihan, Nordenstam, "Curl-Noise for Procedural Fluid Flow", ACM TOG 26(3), 2007. The curl of a vector noise field gives a divergence-free velocity field without Fourier transforms. It respects solid boundaries and supports spatially modulated amplitude. It cites Kniss and Hart as earlier curl-of-noise work. The motivation is cheap, repeatable evaluation of velocity "anywhere in space and time". — [SIGGRAPH history](https://history.siggraph.org/?p=115355), [DNeg PDF](https://www.dneg.com/wp-content/uploads/2022/11/2007.pdf)
- Descendants: Schechter and Bridson, turbulence for fluid animation (SCA 2008) [PDF](https://www.cs.ubc.ca/~rbridson/docs/schechter-sca08-turbulence.pdf); Brochu and Bridson, SCA 2009 smoke [PDF](https://www.cs.ubc.ca/~rbridson/docs/brochu-sca09-smoke.pdf). I did not read either.
- Chang, Partono, Azevedo, Batty, "Curl-Flow: Boundary-Respecting Pointwise Incompressible Velocity Interpolation for Grid-Based Fluids", ACM TOG 2022. — [arXiv 2104.00867](https://ar5iv.arxiv.org/html/2104.00867)
- Ding and Batty, "Differentiable Curl-Noise: Boundary-Respecting Procedural Incompressible Flows Without Discontinuities", Proc. ACM CGIT (I3D 2023), vol 6 no 1, DOI 10.1145/3585511. It is a C1 method for strictly incompressible 2D flows. It says Bridson's original and Chang 2022 are often non-smooth near obstacles because of the Euclidean-distance or closest-point function. It handles concavities and close obstacles. The paper is 2D, polygonal obstacles. — [UWSpace](https://uwspace.uwaterloo.ca/handle/10012/20648), [PDF](https://cs.uwaterloo.ca/~c2batty/papers/Ding2023/Differentiable_Curl_Noise.pdf)
- Bærentzen et al., "Curl Noise Jittering" is in the SIGGRAPH archive (not read). — [history.siggraph.org](https://history.siggraph.org/?p=214450)
- Terrain tools separate curvature (local topology) from ambient occlusion (a "probability map" depending on surrounding terrain). Negative curvature marks dents, valleys, depressions. — [TerraformFX docs](https://docs.insydium.ltd/terraformfx/ambient-occlusion) (search-result snippet; a commercial tool, not a paper)
- A student project computed pseudo-ambient-occlusion directly from the terrain noise function via per-octave absolute-value creases, evaluated per fragment. — [Brown CS1950-v project](https://cs.brown.edu/courses/csci1950-v/projects/warp/edwallac/index.html)

### Inferences
- Because curl noise is analytic in position, it can advect or warp the density lookup position in a ray marcher (domain warp) without any grid. I derived this from the cited "evaluate anywhere" property. Time-varying storms would need a time-dependent noise argument.
- The "boundary-respecting" part of curl noise relies on a distance or closest-point function to the surface. For a procedural spherical heightfield, you would need a cheap approximation: the difference between the point's radius and the terrain height at its (lat, lon) is available directly as "height above ground", which can serve as the ramp.
- A candidate concavity bias (my design, no citation): density = base × exp(−(r − h_terrain(p) ) / H) × smoothstep(basin_depth), where basin_depth = max(0, h_rim(p) − h_terrain(p)) and h_rim comes from a coarse low-pass or max-filter of the same heightfield evaluated at a few offsets. This costs several extra terrain samples per gas sample, so it should be precomputed to a 2D lat-lon texture if affordable (a 2D map is not a voxel grid).
- The physical story supports it: gas fills a canyon to a fill level set by the volume released, with a flat top. A per-canyon fill level is the natural parameter, not a global altitude.

### Gaps
- No paper found on biasing procedural fog or noise to follow terrain depressions. This question remains open in my results.
- Curl-noise papers beyond Ding and Batty were not read, and none was verified to address 3D curved-domain boundaries such as a sphere.

## Q5. Rendering: lighting and ray-marching dense thin layers at grazing angles

### Takeaway
Production practice (per the 2017 course and the 2018 Eurographics STAR) is unbiased null-collision tracking, with equiangular sampling for lights near the medium and approximate multiple scattering for thick media. Documented material on a thin, dense, strongly absorbing layer at grazing angles specifically was not retrieved.

### Cited Findings
- Novák, Georgiev, Hanika, Jarosz, "Monte Carlo Methods for Volumetric Light Transport Simulation", Eurographics 2018 STAR, Computer Graphics Forum 37(2), pp. 551–576, DOI 10.1111/cgf.13383. It covers free-path sampling, transmittance estimators (expected-value, collision, track-length), the rendering algorithms built on them, and null-collision methods with fictitious matter. A SIGGRAPH 2018 course covers the same ground. — [paper page](https://cs.dartmouth.edu/wjarosz/publications/novak18monte.html), [Disney Research](https://studios.disneyresearch.com/2018/04/16/monte-carlo-methods-for-volumetric-light-transport-simulation/)
- Kulla and Fajardo, "Importance Sampling Techniques for Path Tracing in Participating Media", Computer Graphics Forum 31(4) (EGSR 2012). Equi-angular sampling takes equal angular steps along the ray and avoids the singularity near point lights. It is unbiased and needs no extra memory. For heterogeneous media the paper decouples ray marching from light calculations by computing a transmittance-function representation, at the cost of a small bias. The sampling techniques can be combined via MIS. — [EG DL](https://diglib.eg.org/handle/10.1111/v31i4pp1519-1528), [slides](https://www.autodesk.com/blogs/wp-content/uploads/sites/40/s2011_equiangular_slides.pdf), [paper PDF](https://fpsunflower.github.io/ckulla/data/egsr_2012_volume_paper.pdf)
- Wrenninge's art-directable multiple scattering (above): high-albedo thick media need very high scatter orders, which motivates an approximation. — [SIGGRAPH history](https://history.siggraph.org/learning/art-directable-multiple-volumetric-scattering-by-wrenninge)
- Quilez's analytic fog avoids marching entirely for exponential density along a ray. — [iquilezles.org/articles/fog](https://iquilezles.org/articles/fog/)

### Inferences
- Chlorine is a coloured absorber with low albedo (my assumption, not cited), so the very high scatter orders in Wrenninge's abstract apply to white cloud and dust, not to the chlorine layer. For absorption-dominated gas, single scattering plus Beer-Lambert transmittance is probably enough, and multiple scattering matters mainly for the dust storms.
- At 10 km camera height looking across a thin dense layer, the layer's optical depth along a grazing ray is large over a short physical height. Two things follow from the cited material: (a) early termination once transmittance falls below a threshold bounds the cost, and (b) a majorant that tracks the exponential height profile (cheap to bound analytically) keeps delta-tracking efficient. Both are my reasoning from the tracking definitions, not from a source that discusses this geometry.
- Ratio or delta tracking evaluates the density function at each collision. A procedural density costs one noise evaluation per sample, so the overall cost is set by the density function, not by grid memory. This is why a procedural field suits the renderer, if the noise octave count is small.
- Intersecting the ray with the analytic gas-top shell (sphere of radius R + fill level) before marching shrinks the marched interval. This is standard bounded-medium practice and I have no citation for it in this context.

### Gaps
- I could not read the Novák STAR text or the 2017 course notes, so there are no verified quotes on residual or ratio tracking, majorant grids, or handling of dense media at grazing angles.
- No source found for production handling of "thin dense absorbing layer at grazing angle" as such.
- Equiangular sampling matters only for lights inside or near the medium. For a distant sun it likely adds nothing, which is an inference. I found no source on this.

## Bottom line for the Metal ray-marcher (inference summary)
- Nothing in the literature I could verify provides a ready-made procedural dense-gas pooling field. The defensible design is: terrain-referenced exponential height profile, a basin or fill-level mask from the heightfield, and curl-noise-style or fBm domain warping for texture and storm motion.
- Physical parameters that can be sourced: density ratio ≈ 2.45 sits inside the 1.5–5 heavy-gas range, front Froude number ≈ 1, and reduced gravity g′ = g(ρ_gas − ρ_air)/ρ_air.
- Closed-form integration is possible only for the pure height profile. Once noise and basin masks are added, the field needs marching or tracking.
