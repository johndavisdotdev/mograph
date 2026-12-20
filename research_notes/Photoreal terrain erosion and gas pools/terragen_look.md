# Terragen 4: published techniques behind its photoreal planetary landscape look

Method note: sources are Planetside's official wiki (docs.planetside.co.uk; the older planetside.co.uk/wiki/... URLs 301-redirect there), Planetside tutorial/blog pages and forum threads. Wiki pages were read through a summarising fetch tool, so exact numbers should be re-checked against the page before being relied on. No Terragen code was consulted.

## Terrain: Power Fractal, warps, strata, erosion, Compute Terrain, displacement

### Takeaway
Terragen builds terrain as a procedural shader network (multifractal noise + warps + strata), optionally baked to a heightfield and eroded, then displaced at sub-pixel scale by a micropolygon renderer. Compute Terrain supplies the normals and displaced texture coordinates that later slope/altitude shading depends on.

### Cited Findings
- Power Fractal v3 — Feature scale: "the dominant features in the fractal pattern occur at the feature scale"; smaller features lose amplitude at a rate set by roughness. Lead-in scale "should always be the largest feature that is visible". Smallest scale is the limit for detail (below it the surface is smooth if this is the only fractal). Noise octaves: each adds a doubling of frequency. — [Power Fractal Shader v3](https://docs.planetside.co.uk/wiki/Power_Fractal_Shader_v3)
- Power Fractal v3 — Displacement tab: amplitude is the full range in metres (±half); offset shifts all displacement along its direction; "Displacement roughness" <1 reduces roughness; "Spike limit" dampens steep spiky features (like a gradient limit) and "Continue spike limit" carries it into smaller octaves. Directions: along vertical, along normal, vertical only, lateral only, lateral normalized (last three need Compute Terrain/Compute Normal upstream). — [Power Fractal Shader v3](https://docs.planetside.co.uk/wiki/Power_Fractal_Shader_v3)
- Power Fractal v3 — Noise flavours: Perlin, Perlin billows, Perlin ridges, Perlin mix 1/2, Voronoi billows/ridges. Billows = rounded tops with sharp gullies; ridges invert that. Ridge/gully smoothing available. — [Power Fractal Shader v3](https://docs.planetside.co.uk/wiki/Power_Fractal_Shader_v3)
- Power Fractal v3 — Noise variation: 0 = small and large features evenly distributed; higher = uneven (multifractal-style). Variation methods: clamped multifractal, unclamped multifractal, multi-scale modulator. "Buoyancy from variation" applies only to the multi-scale modulator: it raises rough peaks and lowers/smooths valleys (no effect on multifractal methods). "Clumping of variation" produces distinct plains vs mountains. — [Power Fractal Shader v3](https://docs.planetside.co.uk/wiki/Power_Fractal_Shader_v3)
- Power Fractal v3 — Warping tab: "Lead-in warp" (1-octave Perlin warp at lead-in scale, swirl patterns, affects colour and displacement); "Distort by normal" distorts colour by slope only. Better displacement continuity removes C1 kinks in ridged/billow flavours. — [Power Fractal Shader v3](https://docs.planetside.co.uk/wiki/Power_Fractal_Shader_v3)
- Fractal Warp shader distorts the 2D texture coordinates of upstream shaders (e.g. turns a Simple Shape into a winding river or shapes a mountain). Scale default 1000 m; Warp amount; Variation (default 1; lower = more chaotic); Roughness default 1, range 0–2 (near 2 can give unpredictable vertical stretching); Scale modulator removes largest octaves. — [Fractal Warp Shader](https://docs.planetside.co.uk/wiki/Fractal_Warp_Shader)
- Planetside's "Terrain Techniques – Detail, Warp, Erode" workflow: base form from Simple Shape / Image Map, reshaped with Twist & Shear, Fake Stones, Strata & Outcrops; Fractal Warp below the last base node; Heightfield Generate (resolution by Number of Points, distant terrain needs fewer points); erosion; then re-add detail lost to erosion. Recommends Fractal Warp roughness 0.8–1.0 for realism (lower gives blocky detail). — [Terrain Techniques – Detail, Warp, Erode](https://planetside.co.uk/?p=1294995)
- Multi-pass erosion trick: downsample heightfield to ~10% (example 110×110), erode (coarse main drainage), upsample (1,100×1,100) and erode again with different settings (finer branching). Sufficient resolution preserves flat areas near peaks that would otherwise erode away. Merge shader can blend uneroded and eroded terrain (e.g. by altitude). Erosion/deposition maps can mask Surface Layers (e.g. rocks on talus but not where water flowed). — [Terrain Techniques](https://planetside.co.uk/?p=1294995)
- Heightfield Erode v3 parameters (defaults from page): Flow distance (length of eroded channel; examples 100, 1000); Duration 1 (time, more = more erosion/interaction); Erosion power 0.25 (1 = maximum possible over Duration); Deposition 1 (fraction of eroded material redeposited; 1 "most accurate"); Deposition rate 1 (bias of deposition toward start/end of channel); Diffusion 3 (random flow-direction variation, simulates roughness, makes flows interact); Diffusion adapts to slope (less on gentle slopes); Slip at angle 45° (thermal/talus slip; lower erodes steep slopes faster, 90° = off). Result mode can output only the Difference (Erosion Field) for merging/animating. — [Heightfield Erode v3](https://docs.planetside.co.uk/wiki/Heightfield_Erode_v3)
- Strata and Outcrops shader: displaces to give "the impression of hard layers of rock". Hard layer altitude, depth (~¼ of spacing), spacing (~4× depth), steepness (0 = invisible layers), plateau buildup (0 = flat plateaus), octaves (each adds finer layers at half size), tilt direction/angle. — [Strata and Outcrops Shader](https://docs.planetside.co.uk/wiki/Strata_and_Outcrops_Shader)
- Compute Terrain: (1) calculates surface normals (displacement along normal; slope constraints in Surface Layer and distribution shader use it); (2) updates texture coordinates to the displaced shape so cliff sides are not stretched, because "all colour and non-displacement shading effects happen after all the displacement". Also outputs smoothed coordinates for Surface Layer "Smooth"/"Intersect underlying". Parameter: Patch size (scale over which the normal changes; raise to ~100 m for 100 m spikes). Apply large-scale displacement before it, colour after it. Roughly 3× cost on its input network, compounding per use. Compute Normal is the same without texture-coordinate update. — [Compute Terrain](https://docs.planetside.co.uk/wiki/Compute_Terrain)
- Surface Layer: altitude constraints (min/max with fuzzy zones), slope constraints (min/max angle with fuzzy zones; slope key = final normal, terrain normal, or planet normal; "Use Y" measures slope vs Y axis for planet-wide effects), mask by shader, coverage 0–1 (colour and displacement), fractal breakup (assigned nodes break up coverage; "only breakup colour"), displacement multiplier/offset, "Smoothing effect" and "Intersect underlying" (Favor depressions / rises / displacement intersection) with intersection zone/shift for natural layer boundaries. — [Surface Layer](https://docs.planetside.co.uk/wiki/Surface_Layer)
- Rendering: micropolygon splitting into sub-pixel polygons, "ideal for rendering procedural data because it helps to limit how much needs to be rendered"; detail matched to camera distance with the goal of "a polygon somewhat smaller than a pixel"; handles heavy displacement; used by default for terrain and water. Ray tracing is "not as efficient" for displacement and terrain traced alone "renders blockily, even at high levels of detail"; objects default to raytracing with bump only. Terragen is a hybrid: micropolygon primary surfaces + raytraced secondary rays. — [Rendering Methods](https://docs.planetside.co.uk/wiki/Rendering_Methods)
- Render Subdiv Settings: Ray detail multiplier (0–1, default 0.25) sets micropolygon size for secondary rays (reflection, GI, shadows) – lower = larger polys, faster; "Fully adaptive" subdivision helps big displacements (faceted if off; stills only); microvertex jittering ON for stills; detail jittering ON for stills; detail blending 0 for fastest stills, 0.5–1 for animation; displacement filter recommended 1. — [Render Subdiv Settings](https://docs.planetside.co.uk/wiki/Render_Subdiv_Settings)

### Inferences
- The "smallest scale" + octaves + spike limit trio is Terragen's band-limit: detail is generated down to roughly pixel scale for the current camera, not beyond. A ray-marcher can mimic this by clamping fBm octave count to those whose wavelength exceeds the pixel footprint at the hit distance (LOD-by-distance).
- Buoyancy-from-variation / noise variation / clumping = "multifractal" amplitude modulation: high areas rough, low areas smooth and flat (plains/canyon floors). This carries over directly to a procedural height function (amplitude of high-frequency octaves scaled by lower-octave height or slope).
- Billow/ridge flavours + warp + erosion in Terragen replace what a per-pixel kernel can't do cheaply (true hydraulic erosion). For a single Metal kernel, the analogue is derivative-aware ("erosion-like") fBm (gradient-damped octaves, domain warp, ridged noise with strata terraces), or a pre-baked eroded heightfield texture + procedural detail on top (matches Terragen's own bake-then-add-detail workflow).
- Compute Terrain's role (normals + displaced texture coordinates for slope/altitude masks) corresponds in a ray-marcher to computing the analytic/finite-difference normal at the hit and using hit-point altitude and slope to drive material masks; no equivalent texture-coordinate stretch problem exists if colour is evaluated in 3D at the hit position.
- Micropolygon/bucket architecture (adaptive subdivision, ray detail multiplier, subdiv cache, bucket-based rendering) does NOT carry over; the ray-march analogue is step-size ∝ pixel footprint and relaxed cone/sphere tracing.

### Gaps
- No official pages found for Terrace, Crumple or Redistribute shaders (the Redistribute wiki URL 404'd); not described here. Simple Shape and Distortion shader pages were not fetched.
- "Buoyancy" semantics are only as above; no numeric recommended values from Planetside.
- No numeric defaults for Power Fractal feature scale/roughness were captured.

## Surface shading: Default shader, Reflective, rock vs dust, fractal breakup

### Takeaway
Colour comes from layered Surface Layers (altitude/slope/mask constrained) over a base, using the Default shader's PBR-style model (base colour, metalness, Fresnel, GGX roughness); breakup nodes (fractal masks) break up coverage so material boundaries aren't uniform.

### Cited Findings
- Default shader: base colour = albedo; metalness 1 for metals / 0 for non-metals; IOR (1.5 works well in most cases); Fresnel reflectivity default 0.75 in 4.5; roughness models Beckmann TG 2, Beckmann TG 4.5 (better energy consistency / multiple-scattering approximation) and GGX (default for new projects); roughness 0 = mirror, up to 1 blurry; colour sources (base, image, function) multiply; luminosity = self-illumination. — [Default Shader](https://docs.planetside.co.uk/wiki/Default_Shader)
- Surface Layer coverage + "fractal breakup" make a layer (e.g. dust/sand over rock) cover non-uniformly, with fuzzy altitude and slope bands (e.g. dust on flat/low, bare rock on steep) and breakup applied to colour only if desired. — [Surface Layer](https://docs.planetside.co.uk/wiki/Surface_Layer)
- Erosion deposition/flow maps can be assigned to Surface Layer masks so e.g. small rocks sit on talus but not in water channels. — [Terrain Techniques](https://planetside.co.uk/?p=1294995)

### Inferences
- A Mars-like look maps to: bright dust layer (high albedo, rough, low slope, valley floors/deposition zones), dark basalt/rock on steep slopes (slope > ~30–40°), strata-banded colour on canyon walls (altitude-keyed), with fractal-noise breakup of coverage boundaries. All are evaluable in-kernel from hit altitude, slope and a noise function.
- Rough, mostly diffuse surfaces mean specular/Fresnel is minor for rocky Mars; Default-shader details matter less than lighting and aerial perspective.

### Gaps
- The Reflective shader page and the Default shader's "ambient"/"bump" details were not captured (Default shader page does not cover ambient or bump). No Planetside text on rock-vs-dust colour values.

## Lighting: GI, sun, atmosphere, planet

### Takeaway
Terragen's look rests on a GI cache (irradiance-cache-style, two-pass) that also integrates sky/atmosphere, plus a ray-marched physically motivated atmosphere with exponential-height density and a finite-size sun for soft shadows.

### Cited Findings
- GI = Enviro Light in GI mode. GI relative detail ≥1 enables GI (0 disables; integer). GI cache detail controls pre-pass sample spacing (lower = blurrier GI, can miss areas -> black patches). GI sample quality default 2 (rays ≥ 6× the setting), raise for high-quality finals (6+ architecture); affects final-pass time much more than cache detail. GI blur radius default 8. Surface details (image pass) adds fine shadow detail and light bouncing between closely spaced surfaces (indirect only), seconds for typical images. GI cache files enable flicker-free animation. — [Terragen 4 Global Illumination](https://docs.planetside.co.uk/wiki/Terragen_4_Global_Illumination)
- Atmosphere and cloud multiple scattering are approximated using the GI cache; surfaces and volumes integrate (surface light can light the atmosphere and vice versa). — [Terragen 4 Global Illumination](https://docs.planetside.co.uk/wiki/Terragen_4_Global_Illumination)
- Sunlight node: angular diameter sets disc size; "Do soft shadows" with soft shadow diameter (degrees; typically matches angular diameter), samples default 9 (>20 not recommended), jitter; default colour slightly blue so it appears yellowish after atmospheric attenuation; glow in atmosphere and clouds on by default; atmosphere/cloud shadows on terrain on. — [Sunlight](https://docs.planetside.co.uk/wiki/Sunlight)
- Planet Atmosphere: Haze density 1 (haze converges to haze horizon colour); Bluesky density 2.5 (Rayleigh-style blue scattering; also suits very fine smoke); Bluesky exp height 8000 m (≈ Earth); Haze exp height 2000 m default scene (~100 for low fog, with much higher haze density); exp height = altitude where density falls to ~37%; ceiling/floor (floor −16,000 m; floor casts solid shadow so planets shadow their atmosphere); Bluesky additive (inscatter), Redsky decay (outscatter/reddening), horizon colours linked; Rayleigh phase function on by default (brightens toward/away from sun, darkens at 90°); ozone factor 0.5 (bluer sunsets); Haze glow amount 1.5/power 1.0; Enviro light on atmosphere; Number of samples (ray-marching) and "Receive shadows from surfaces" (off by default; better realism, significant render cost). Enable primary = camera-visible atmosphere; enable secondary = atmospheric GI/reflections/shadows (turning off loses sunset reddening and correct dark-side lighting). — [Planet Atmosphere](https://docs.planetside.co.uk/wiki/Planet_Atmosphere)
- Planetside describes Terragen as a hybrid micropolygon/raytracing renderer optimised for large displacements and very large landscapes. — [Feature Tour](https://planetside.co.uk/terragen-feature-tour)

### Inferences
- For a Mars-like world the controlling physics differs: thin CO2 atmosphere with dust. Terragen's knobs map to: Rayleigh-like term with *red/butterscotch* sky colouring (Terragen's bluesky additive/redsky decay colours can be set reddish/greyish) and a strong haze (Mie-like) term with larger exp height from suspended dust, modelled as absorbing/scattering exponential density. Terragen's haze/bluesky two-component, exponentially falling density is directly portable to a ray-marched atmosphere in one kernel (optical depth by analytic exp integral along the ray, single scatter + sun transmittance).
- Soft sun shadows: Terragen samples (default 9). A kernel can mimic with a soft-shadow ray march using the sun's angular diameter (~0.35° from Mars ≈ 21 arcmin) via penumbra estimation (min(h/t) cone technique) rather than multiple rays.
- Terragen's GI cache has no direct single-kernel analogue; cheap equivalents: sky-visibility/AO from heightfield horizon (a few marched rays or horizon angle samples) tinted by the sky colour, and a fill term from bounce off the sunlit canyon walls. Canyon realism comes largely from this fill/AO term (see "why photoreal").

### Gaps
- "Ray traced atmosphere" option not found on the Planet Atmosphere page. Multiple-suns usage and the Planet node were not found in fetched pages.
- No Planetside-published Mars/dusty atmosphere parameter set found.

## Clouds and fog

### Takeaway
Cloud Layer v3 is a voxel-buffer volumetric with an approximate multiple-scatter model; low fog is handled by Planet Atmosphere haze with a small haze exp height (or low cloud layers), not a dedicated documented fog node on the cloud page.

### Cited Findings
- Cloud Layer v3: cloud altitude = midpoint; cloud depth = total layer height split above/below (1000 m alt + 1000 m depth = 500–1500 m); density shader (a fractal assigned by default); Cloud density is the primary opacity control (docs recommend it over edge sharpness); coverage adjust; sun glow amount/power; "multiple scattering approximates many internal scatters within one cloud volume" but limits bounces between layers; ray-marching quality default 0.5 (≈1.0 in many scenes; ≤0.1 makes self-shadowing too light); sample jitter trades banding for noise; "receive shadows from surfaces" off by default; acceleration cache recommended None; voxel buffer mandatory ("millions of voxels" trade detail vs RAM/time); taper top/base profile; flatter base. — [Cloud Layer v3](https://docs.planetside.co.uk/wiki/Cloud_Layer_v3)
- Cloud GI quality: each step doubles samples and time; Voxel scattering quality default 100 recommended; Cloud GI max ray depth default 2 (keep 1–2 with many layers). — [Terragen 4 Global Illumination](https://docs.planetside.co.uk/wiki/Terragen_4_Global_Illumination)
- Cloud Fractal Shader v3 is a specialised Power Fractal v3 whose defaults are tuned for realistic cloud forms. — [Cloud Fractal Shader v3](https://docs.planetside.co.uk/wiki/Cloud_Fractal_Shader_v3)
- Low fog: haze exp height ~100 with much higher haze density approximates low-lying fog in Planet Atmosphere. — [Planet Atmosphere](https://docs.planetside.co.uk/wiki/Planet_Atmosphere)
- Atmosphere "receive shadows from surfaces" lets terrain and clouds shadow the atmosphere (god-rays/valley shadow in haze) at significant cost. — [Planet Atmosphere](https://docs.planetside.co.uk/wiki/Planet_Atmosphere)

### Inferences
- For the target renderer (no clouds specified), the transferable pieces are: exponential-height ground fog/dust (haze exp height small, density high) and shadowed in-scatter from terrain (marching a shadow ray per atmosphere sample or approximating with heightfield-shadow lookups) – this produces valley "gas pools" with visible light shafts.

### Gaps
- "Cloud layer altitude with negative depth" and "Density fractal shader for fog" were not found in docs fetched; the Cloud Layer v3 page explicitly says it does not cover fog setups. Cloud Layer v2/Easy Cloud pages were only seen in search snippets (Easy Cloud: shader approximates "hundreds of scatters" within a volume but limits bounces between layers/surfaces).
- Acceleration cache and 2D shadow map details beyond the above not elaborated.

## Render settings affecting photorealism

### Takeaway
Detail (micropolygon size) and anti-aliasing dominate cost/quality; with Defer All Shading, default MPD 0.5 and AA 4–6 suffice for terrain/clouds. GI sample quality drives final-pass time. Published exposure/tone-mapping guidance is thin and comes from forums.

### Cited Findings
- Render node: Detail controls micropolygon size, normal range 0–1, 0.8 called high quality; Anti-aliasing: square of the value = max primary rays/pixel (3→9, 8→64), adaptive sampling skips low-contrast samples; "one of the most important settings". Render is bucketed across threads. Subdiv cache 100–150 MB per thread suggested. — [Render Node (TG3)](https://docs.planetside.co.uk/wiki/Render_Node_(TG3))
- Rendering Optimization Guide: default MPD 0.5 usually sufficient with Defer All Shading; AA 4 or 6 for terrain and clouds with few objects, 8–12 for fine geometry (vegetation); use the lowest AA possible; soft shadow samples default 4 in 4.4 ("a good starting place"); path tracing may take "several hours even on high-end hardware" and benefits mostly vegetation/complex objects, not terrain with strong direct sun; get exposure right in-render. — [Rendering Optimization Guide](https://docs.planetside.co.uk/wiki/Rendering_Optimization_Guide)
- Exposure/tone: forum advice (non-official) keeps gamma 2.2 for sRGB display; soft clip and contrast alter only the LDR output, not the EXR. — [Forum thread](https://planetside.co.uk/forums/index.php?msg=227690)
- Render-time anecdote: one forum user guessed a 4K image at AA 4 / detail 0.78 might exceed 10 hours (scene-specific guess, not a benchmark). — [Search-result summary of forum thread, Terragen 4 performance](https://planetside.co.uk/forums/index.php?msg=234839)

### Inferences
- Photoreal cost drivers in Terragen are sub-pixel geometry + many AA samples + GI; the kernel analogue is stochastic/jittered multi-sample per pixel with footprint-aware band-limiting (avoids aliasing on fine rock detail), and linear-light shading with filmic/soft-clip tone mapping plus a fixed exposure.

### Gaps
- No official 4K high-quality render-time figures found. Bucket size, motion blur and tone-mapping/"soft clip" semantics not documented in fetched pages. Camera exposure node behaviour not found.

## Why Terragen reads as photoreal vs game terrain; what carries over

### Takeaway
Planetside attributes the look to its displacement + atmospherics engines and GI that includes the atmosphere; I found no Planetside post that explains it in more depth, so most of the "why" below is inference.

### Cited Findings
- Planetside markets Terragen's displacement and atmospherics engines as accurate and photo-real; hybrid micropolygon/ray tracing optimised for extreme procedural displacement. — [Feature Tour](https://planetside.co.uk/terragen-feature-tour)
- Two-pass GI with a spatial GI cache; GI in volumes integrates with surface GI. — [Terragen 4 Global Illumination](https://docs.planetside.co.uk/wiki/Terragen_4_Global_Illumination)
- Forum caution: global displacement values that are too strong ruin realism. — [Forum thread](https://forum.world-machine.com/t/still-trying-for-that-pefect-canyon/5077) (third-party forum, not Planetside)

### Inferences (carry-over table)
Carries over to a single Metal ray-marching kernel:
- Band-limited multifractal height (feature/lead-in scale, octaves, roughness, variation/buoyancy so plains are smooth, peaks rough; spike/gradient limit).
- Domain warp (Fractal Warp analogue) and ridged/billow flavours; strata terracing (hard-layer spacing/depth ratio ~4:1, tilt) for canyon walls.
- Slope/altitude fuzzy-banded material layers with fractal breakup; dust-in-lows / rock-on-steep.
- Two-component exponential-height atmosphere (haze + Rayleigh-like), outscatter reddening, sun transmittance, aerial perspective, Rayleigh phase; near-ground haze with small exp height for valley fog; optional terrain shadowing of haze.
- Finite-size sun soft shadows; sky/bounce fill and AO for canyons (GI substitute); fine-scale "surface details" AO.
- Multi-sample AA and tone mapping with fixed exposure.
Depends on Terragen's micropolygon/bucket/GI-cache architecture (not portable): adaptive sub-pixel tessellation and ray-detail multiplier, subdiv cache, Compute Terrain texture-coordinate mechanics, offline heightfield erosion operator (replace with baked eroded texture or analytic erosion-like noise), GI cache and cloud voxel buffers.
Likely reasons Terragen looks real versus game terrain (inference, not sourced as Planetside statement): sub-pixel displacement removes polygon silhouettes and normal-map flatness; indirect/sky fill makes canyon shadows blue/warm rather than black; continuous aerial perspective and haze give depth cues; soft sun shadows; erosion-derived drainage patterns and strata give plausible geomorphology.

### Gaps
- No Planetside talk, release-note or VFX-breakdown source explaining the realism rationale explicitly was retrieved; release notes (4.x) were only surfaced in search results (e.g. Rayleigh phase function mentioned as 4.5.x on the Planet Atmosphere page) and not read.
