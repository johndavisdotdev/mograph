# Photoreal rock-terrain shading and lighting for a heightfield ray-marcher

Scope note: research budget was ~20 tool calls. Items marked **[est]** are my own engineering estimates (no source); items marked **[unverified]** are recalled from background knowledge and were not confirmed by a fetched source. Cost arithmetic assumes the brief's figures: ~2 ns/height sample (float), ~13 ns (double-float), 8K = 33.2 M pixels.

## 1. Surface BRDFs for rock, regolith, dust, frost, liquid

### Takeaway
For a single-kernel marcher, use a cheap rough-diffuse (EON approximate, or Lommel-Seeliger/Lunar-Lambert-style) plus an explicit opposition-surge/backscatter term. Full Hapke is the physically grounded reference for airless regolith but is expensive and its B0/h parameters are poorly constrained. The brief's IOR 1.37 for liquid Cl2 could not be verified (see Gaps).

### Cited Findings
- EON (Portsmouth, Kutz, Hill) is an energy-preserving Oren–Nayar variant, published in JCGT 14(1), 2025 (arXiv v3 revised Dec 2025). It adds analytical energy compensation to qualitative Oren–Nayar (QON). Ships GLSL for evaluation and "CLTC" importance sampling. — [arXiv abs](https://arxiv.org/abs/2410.18026)
- QON and fullON are reciprocal but not energy preserving: QON loses significant energy at high roughness and gains energy (albedo > 1) at grazing angles/low roughness. Fujii's FON still loses ~20% at high roughness. EON passes the white-furnace test. — [EON v3 HTML](https://arxiv.org/html/2410.18026v3)
- EON was chosen as the rough-diffuse model for the OpenPBR über-shader specification. — [EON v3 HTML](https://arxiv.org/html/2410.18026v3)
- EON cost (paper Table 1, CPU ns/call): evaluation QON 6.3 ns, EON-approx 20.8 ns (~3.3× QON), EON-exact 108.7 ns; approx EON ~7× faster than fullON. No lookup tables; polynomial/rational fits only. — [EON v3 HTML](https://arxiv.org/html/2410.18026v3)
- Oren–Nayar-type models have a backscatter peak at grazing configs where incident and view directions are nearly opposite and parallel to the surface; EON keeps this. — [EON v3 HTML](https://arxiv.org/html/2410.18026v3)
- Hapke (1986) attributes the opposition surge to shadow-hiding (extinction shadows), even for transparent particles. — [NASA NTRS 19870014000](https://ntrs.nasa.gov/citations/19870014000)
- Hapke form: phase function P(g), shadow-hiding term B(g) with amplitude B0 and width h, Chandrasekhar H-function for multiple scattering, plus macroscopic roughness θ. — [arXiv 2610.28755](https://arxiv.org/pdf/2610.28755); [Hapke parameters (Wikipedia)](https://Www.wikipedia.org/wiki/Hapke_parameters)
- B(g) can be neglected at phase angles ≥ ~15° (meteorite spectra study). — [arXiv 2401.10377](https://arxiv.org/pdf/2401.10377)
- Real-time lunar regolith rendering exists in Unity3D comparing a full Hapke shader and a cheaper Hapke–Lommel-Seeliger shader; full Hapke is "expensive but accurate", the LS variant cheaper and less accurate; targets opposition effect and lack of limb darkening. — [CU Boulder paper (search snippet; PDF too large to fetch)](https://www.colorado.edu/ness/sites/default/files/attached-files/efficient_photometric_models_of_the_lunar_regolith_for_virtual_reality_simulation.pdf)
- JPL (AAS GNC 2023) says Unreal Engine 5 can host user-defined reflectance models such as Hapke for planetary image rendering, with approximations. — [JPL Villa et al. 2023](https://robotics.jpl.nasa.gov/media/documents/Villa_ea_Image_Rendering_AAS_GNC_2023.pdf)
- Example fitted Hapke values (non-lunar): Phobos B0≈2.28, h≈0.057 ([arXiv 2403.12156](https://arxiv.org/pdf/2403.12156)); 90 Antiope ω≈0.064, h=0.051, B0≈2.38 ([arXiv 0905.0631](https://arxiv.org/pdf/0905.0631)).
- Lunar: single-scattering albedo lower on dark mare than highlands; h largest for mare. — [NASA NTRS 19870013999](https://ntrs.nasa.gov/api/citations/19870013999/downloads/19870013999.pdf)
- Conventions for h conflict between sources (lunar-dust review: more fines → larger B0, smaller h; CRISM Mars paper ties h to porosity/grain uniformity). Check the convention per paper. — [arXiv 2511.08503](https://arxiv.org/pdf/2511.08503); [arXiv 1408.5301](https://arxiv.org/pdf/1408.5301)
- Mars: Pancam rover studies (Johnson et al. 2006) find broad backscattering phase functions for soils/red rocks (dust coatings); Opportunity outcrop ω up to 0.9 at 753 nm, spherule soils ≤0.6; Mars B0 was underconstrained in rover fits. Orbital Mars phase-function work adopts ω≈0.85 for bright dust with c=0.6, b=0.12. — [USGS Opportunity](https://pubs.usgs.gov/publication/70028858); [USGS Spirit](https://pubs.usgs.gov/publication/70030953); [arXiv 1208.4518](https://arxiv.org/pdf/1208.4518); [arXiv 1303.4549](https://arxiv.org/pdf/1303.4549)
- Snow/frost: grain-scattering models (Müller et al. 2016 GSDF), discrete-flake glint models, and the real-time multiscale glint work of Zirr & Kaplanyan (I3D 2016) are the relevant techniques; no frost-specific BRDF source was found. — [Müller supplemental](https://cs.dartmouth.edu/wjarosz/publications/muller16efficient-supplemental.pdf); [Zirr & Kaplanyan](https://research.nvidia.com/sites/default/files/pubs/2016-02_Real-time-Rendering-of/ZirrKaplanyan_MultiscaleI3D2016.pdf); [Waterloo snow-sparkle survey](https://cs.uwaterloo.ca/sites/default/files/uploads/documents/cs-2024-02_0.pdf)
- Snow albedo is driven by grain size/shape; light penetration ~6 cm fine vs 12 cm coarse snowpack. — [Copernicus TC preprint](https://tc.copernicus.org/preprints/tc-2021-310/tc-2021-310-manuscript-version5.pdf)
- Liquid chlorine density ≈1.47–1.57 g/cm³ depending on source/temperature. Gas-phase refractive index 1.000773. — [Chlorine Institute](https://chlorineinstitute.org/chlorine-chemical-properties); [PDG](https://pdg.lbl.gov/2010/AtomicNuclearProperties/HTML_PAGES/017.html); [WebElements](https://winter.group.shef.ac.uk/webelements/chlorine/physics.html)

### Inferences
- **Recommended stack [est]:** diffuse = EON-approx (≈3× QON ALU, but ALU is negligible next to ~10–40 height samples at 2–13 ns each); backscatter = a Hapke-style B(g) = B0/(1+tan(g/2)/h) multiplier on the diffuse/single-scatter term (one tan, one divide) with B0≈1–2, h≈0.05–0.1 starting points from the Phobos/Antiope fits; limb brightness via Lommel–Seeliger (μ0/(μ0+μ)) weighting rather than Lambert, which is what removes "CG" flat-disc look on airless-style regolith. Full H-function is rarely worth it (can be approximated with Hapke's closed-form H(x)≈1/(1−ωx[r0+(1−2r0x)/2·ln((1+x)/x)])). **[unverified]** closed form recalled from Hapke's book.
- Because the sun is a red dwarf, the phase angle seen by the camera varies strongly between views; the opposition surge only matters within ~15°, so it is a cheap conditional.
- For rock facets (not regolith) a GGX specular lobe with low F0 (~0.04) is adequate; the dominant realism cue is the diffuse term + shadowing, not specular.
- Frozen chlorine: no specific BRDF was found. Treat as a high-albedo, wavelength-dependent (absorbs blue; yellow-green tint) diffuse-dominant layer with a weak dielectric specular and optional sparkle; modelled on snow/frost literature above. Colour is an artistic/spectral input rather than something a BRDF paper will give.
- Liquid: dielectric Fresnel (Schlick is fine, F0=((n−1)/(n+1))²). If n=1.37, F0≈0.0242 (arith. check). Cost is trivial.
- Production practice: OpenPBR (EON diffuse + GGX/multiple-scatter specular) is the current standard rock/planet material in offline renderers; real-time planetary work (UE5/JPL) plugs custom Hapke-like models into the shading stage.

### Gaps
- Liquid Cl2 refractive index (brief says ≈1.37): not confirmed by any fetched source; only gas-phase n and density found. Need a handbook/DECHEMA primary value.
- Frozen-Cl2 optical constants/BRDF: no source found.
- Authoritative lunar Hapke parameter table (B0, h, b, c, θ): not obtained (CU Boulder PDF exceeded fetch size). Hapke's book / Warell 2004 / Sato et al. 2014 are the places to look (**[unverified]** that those hold the tables).
- No quantified GPU cost of full Hapke vs simplified found.
- Production-renderer statements about rocky planets beyond OpenPBR/UE5-JPL were not found.

## 2. Multi-scale detail and filtering (bump/normal, roughness from unresolved slope, anti-aliasing)

### Takeaway
Add sub-resolution relief as procedural bump on the shading normal, and fold the variance of the *unresolved* normals into roughness (Toksvig/LEAN/slope-domain NDF filtering) so detail fades into roughness rather than aliasing; fade octaves by pixel footprint analytically since a procedural source has no mip chain.

### Cited Findings
- LEAN mapping (Olano & Baker, I3D 2010) stores the distribution of bump normals so standard MIP/aniso filtering can be used, maps parameters back to Blinn-Phong; costs two textures plus extra precision and math. — [UMBC](https://www.csee.umbc.edu/~olano/papers/lean); [Self Shadow](https://blog.selfshadow.com/page/14/)
- Toksvig (2004/05) uses the length of the averaged (mipped) normal to estimate variance and widen the specular lobe; doesn't work with two-component normal formats. — [NVIDIA brief](https://developer.download.nvidia.com/whitepapers/2006/Mipmapping_Normal_Maps.pdf); [Self Shadow](https://blog.selfshadow.com/page/13)
- LEADR extends LEAN to displacement-mapped surfaces (accounts for visibility/shadowing of displacement). — [LEADR, SIGGRAPH Asia 2013](https://perso.liris.cnrs.fr/victor.ostromoukhov/publications/pdf/SAsia2013-LEADR.pdf)
- Kaplanyan et al. (2016) prefilter normal distributions in the slope domain. — [NVIDIA research](https://research.nvidia.com/sites/default/files/pubs/2016-06_Filtering-Distributions-of/NDFFiltering.pdf) (PDF unreadable via fetch; only the abstract-level summary from search is cited).
- Frostbite (DICE, SIGGRAPH 2007) drives procedural shader splatting with height, slope (1 − n.y) and painted masks. — [Andersson 2007](https://www.advances.realtimerendering.com/s2007/Andersson-TerrainRendering(Siggraph07)-CourseNotes.pdf)
- Heightfield pre-displacement of a cube-sphere mesh can reduce view-ray steps by up to ~100× (lunar terrain renderer). — [Schrempp, arXiv 2005.06671](https://ar5iv.labs.arxiv.org/html/2005.06671)

### Inferences
- **Procedural filtering [est]:** for fBm detail, evaluate octave k only if its wavelength > ~2 pixel footprints (footprint = pixel angle × distance); fade amplitude smoothly over one octave. The cut-off octave's residual slope variance σ² = Σ over dropped octaves of (a_k·2π/λ_k)²/2 adds to roughness: α_eff² = α² + 2σ² (Toksvig-like, GGX variance form). Needs no extra textures; the analytic derivative of the noise gives the slopes.
- Bump (shading normal) rather than true displacement below the marched resolution: geometry below ~1 px at 10 km altitude is invisible anyway, and bump costs no extra marching. At ~1 km from cliffs, true geometry from the heightfield octaves is needed; bump takes over below the finest marched octave.
- Shimmer in motion/8K comes mostly from (a) hit-point jitter from the march stopping criterion — use a footprint-scaled tolerance, and refine hit by a few secant/bisection steps; (b) undersampled high octaves — footprint fade as above; (c) shadow-ray self-intersection — offset by footprint. Temporal AA/accumulation at 8K hides the rest; a stable (world-anchored, not screen-space) noise basis is essential.
- Cost: normals by finite differences = 3–4 extra height samples (forward/central) at the hit; if analytic noise derivatives exist, 0 extra.

### Gaps
- Could not read the Kaplanyan/Olano paper bodies; per-pixel costs and temporal-stability claims not verified.
- No source specifically about band-limiting procedural heightfield ray-marchers at 8K was found.
- Displacement-vs-bump guidance in production renderers is not sourced.

## 3. Material distribution (slope/altitude/curvature masks, strata, varnish)

### Takeaway
Industry practice is rule-based masks from height, slope and (additionally) curvature/AO, blended with noise; sourced evidence found is limited to Frostbite splatting and Guerrilla's data-driven placement.

### Cited Findings
- Frostbite shader splatting: materials selected by height, slope, world-space normal and painted masks. — [Andersson 2007](https://www.advances.realtimerendering.com/s2007/Andersson-TerrainRendering(Siggraph07)-CourseNotes.pdf)
- Horizon Zero Dawn (Guerrilla, GDC 2017): GPU procedural *placement* driven by 2D generated, paintable, streamed maps; data-driven, deterministic, locally stable; 500+ asset types, 100k+ objects/scene, ~250 µs average GPU busy load; 0.5 m height layers. — [Guerrilla](https://www.guerrilla-games.com/read/gpu-based-procedural-placement-in-horizon-zero-dawn); [80.lv](https://80.lv/articles/real-time-procedural-placement-in-horizon-zero-dawn/)

### Inferences
- **Mask recipe [est]:** cliff = smoothstep(slope); talus = mid-slope band below cliffs (use upslope contributing "height above local base" ≈ cheap via max-mip/AO-derived); dust/regolith = low slope AND concave (positive Laplacian of height, or AO>threshold); frost = shaded (n·sun below threshold, or shadow-mask history) AND altitude/temperature band — shaded slopes are a physical choice because ice stability depends on insolation. Strata = colour/roughness from a function of absolute height (or height along a tilted bedding-plane normal) with per-layer noise-warped thresholds, giving banding that follows the geology instead of screen-aligned stripes. Desert varnish = dark, low-albedo streaks on steep exposed faces, e.g. albedo *= 1 − k·mask(slope>θ)·streakNoise(x, y stretched vertically).
- Curvature and AO needed by these masks reuse samples already taken for normals/AO (no extra marching): Laplacian from the 4-tap finite-difference stencil used for normals.
- Masks should be evaluated from the unfiltered (analytic) low-frequency terrain, with the detail octaves only modulating thresholds, so transitions don't flicker with footprint changes.

### Gaps
- No source found on strata banding, desert varnish or weathering rules for procedural terrain; no Microsoft Flight Simulator, Star Citizen, or Far Cry terrain-shading talk was retrieved (searches returned FlightGear/patent material only).
- Horizon's slope/altitude shading specifics unverified.

## 4. Shadows and ambient occlusion for heightfields

### Takeaway
Shadow rays with Quilez/Aaltonen penumbra are cheap to add per march step; heightfield-specific max-mipmap searches (Schrempp) cut shadow ray cost to ~15–18 samples (author's settings). Horizon-based AO/horizon maps give sky occlusion at a fixed small direction count.

### Cited Findings
- Quilez soft shadows: keep the minimum of k·h/t along the shadow ray; Aaltonen's improvement estimates the closest approach using the previous distance: y = h²/(2p), d = √(h²−y²), penumbra = d/(w·max(0, t−y)); removes banding/light leaks at caster corners; extra cost is "a few arithmetic ops and one stored value per step". w ties to the light's solid angle. — [Quilez](http://iquilezles.org/articles/rmshadows/)
- Schrempp (arXiv 2005.06671): treats soft shadowing as a global minimisation of ray-to-terrain height gap using dynamic programming over a max-mipmap; one shadow ray per pixel; disc-light occlusion model compared to LRO imagery; 5 mip levels, up to 3 passes for long shadows; frame time 5.4 ms vs 18.2 ms (100 uniform steps) at 1080p on a GTX 970M; author-reported artifacts near shadow edges; per-frame max-mip regeneration needed. Sample count (≈15–18) is the summariser's reading of the settings, not a paper-stated figure. — [Schrempp](https://ar5iv.labs.arxiv.org/html/2005.06671)
- Snyder & Nowrouzezahrai (MSR): soft shadows on heightfields via horizon maps and multi-resolution processing; consecutive horizon angles form visibility wedges; targets large lights/environment lighting. — [MSR TR](https://www.microsoft.com/en-us/research/?p=153239); [Fast Soft Self-Shadowing](https://www.microsoft.com/en-us/research/?p=344873)
- HBAO (Bavoil et al. 2008) assumes locally continuous heightfield so rays under the horizon need no intersection tests; derived from horizon mapping. — [HBAO PDF](https://www.cse.chalmers.se/edu/year/2018/course/TDA361/Advanced%20Computer%20Graphics/Image-Space%20Horizon-Based%20Ambient%20Occlusion.pdf)
- Horizon computation for a full terrain costs O(s·n(log₂n + s)) for s sectors (offline precompute). — [Stewart, Queen's](https://research.cs.queensu.ca/home/jstewart/papers/terrains.pdf)
- RTSDF generates SDFs in real time for soft shadows (alternative if a distance field is cached). — [arXiv 2210.04449](https://arxiv.org/pdf/2210.04449)

### Inferences (cost in height samples) **[est]**
- Primary view ray: not counted here (already needed for geometry).
- Hit normal: 3–4 samples (0 if analytic).
- Soft shadow by sphere-tracing-style heightfield march (step = height-gap × safety): ~16–48 samples/ray typical, up to ~100 for grazing sun on long shadows. With Aaltonen penumbra added: same count, a handful of ALU ops. With max-mip skipping (Schrempp-style): ~15–25.
- Horizon-based AO/sky visibility: 8 azimuth directions × 4–6 samples with geometric spacing = 32–48 samples; 4 directions × 6 = 24 acceptable with per-pixel rotated directions + temporal accumulation.
- Total typical per pixel: 4 (normal) + 32 (shadow) + 32 (AO) ≈ 70 samples → 8K float: 33.2 M × 70 × 2 ns ≈ 4.6 s/frame (throughput-equivalent); with double-float near camera ×6.5 ≈ 30 s/frame. Shadow + AO therefore dominate cost over the view ray itself, so they should use the float path (relative positions from the hit point are small; shade in camera-relative coordinates) and reduced-resolution/temporal reuse for AO.
- Sun is a finite disc (red dwarf at unknown angular size — not given in the brief): penumbra width w should be set from the actual angular diameter; if the dwarf is large/close the penumbras are wide and cheap AO-style approximations get closer to correct.
- At 10 km altitude, shadows are mostly visible as crisp cast edges across ridges; at 1 km close to cliffs, penumbra softness matters; contact shadows from bump detail need a short micro-shadow step using the same bump height (slope-based self-shadow term, e.g. Sloan/Hapke-style "macroscopic roughness" shadowing) rather than marching.

### Gaps
- No timing for Quilez/HBAO on heightfield marching in the references; all counts above are estimates.
- Improvements to Quilez's technique beyond Aaltonen (e.g. 2018–2026 papers) not found.
- Horizon-map storage/lookup for a *procedural* (non-stored) spherical heightfield is not addressed in any source found.

## 5. Global illumination / bounce light in canyons

### Takeaway
No source quantified bounce for albedo 0.2–0.4 rock; published heightfield-GI work exists (Microsoft Research, 36 Hz at 512²) but is for stored, dynamic heightfields. A first-order analytic estimate shows bounce is ~5–15% of direct irradiance on shaded walls, which is dominant on those walls if they receive no direct sun and sky light is dim.

### Cited Findings
- Fast Global Illumination on Dynamic Height Fields (MSR): indirect lighting and non-diffuse surfaces; 512×512 heightfields at 36 Hz; visibility and indirect radiance along azimuthal directions via "casting sets" projected on normalized Legendre polynomials; a multi-resolution pyramid for direct shadows and another per bounce. — [MSR](https://www.microsoft.com/en-us/research/?p=363272)
- Game-engine patents describe a top-down "bounce map" with a depth map (blur causes leakage from occluded surfaces) and a cone-plane approximation of ground bounce. — [US12263404B2](https://patents.google.com/patent/US12263404)

### Inferences **[est]**
- One-bounce estimate: radiosity of a sunlit wall B ≈ ρ·E_sun·cosθ_i/π·π = ρ·E_sun·cosθ_i. A shaded wall facing it with form factor F_ij receives E ≈ F_ij·ρ·E_sun·cosθ_i. For two facing parallel strips of a deep slot F can approach ~0.3–0.5; for typical canyon geometry F≈0.1–0.3. With ρ=0.2–0.4 and cosθ_i≈0.5–1: E_bounce ≈ (0.01–0.15)·E_sun. Second bounce multiplies by ≈ρ·F ≈ 0.02–0.12 (so ≤12% extra) — one bounce plus a geometric-series fudge 1/(1−ρ·F̄) is enough.
- Cheap implementation: use the AO horizon pass: the same directions that give sky visibility V also give the *fraction of the hemisphere blocked by terrain*, 1−V. Bounce ≈ ρ̄·(1−V)·L_lit where L_lit is the sun-lit radiance of the occluder: approximate by ρ̄·E_sun·⟨cosθ_i⟩ with ⟨cosθ_i⟩ taken at the horizon-hit point's normal (needs 1 extra normal evaluation per direction ≈ 3 samples × 8 dirs = 24 samples) or simply a constant "average lit-wall" factor of 0.3–0.5 (zero extra samples). This replaces ambient with a warm (rock-coloured) bounce tint on walls, the most visible realism cue in canyons; tint by occluder albedo.
- At 8K the bounce is low frequency: compute at 1/4 res and upsample, or temporally accumulate; it doesn't need per-pixel accuracy.
- The Cl2 atmosphere's skylight contribution (Rayleigh-like tint, yellow-green) is likely comparable to or larger than rock bounce on shaded walls at 10 km altitude; this is a scene-specific unknown not covered by the sources.

### Gaps
- No quantitative canyon-GI measurement or albedo-vs-bounce study found.
- No source for multi-bounce accuracy of horizon-based approximations.
- Atmosphere sky radiance for a chlorine atmosphere around a Teff≈3100 K star: out of scope here and unsourced.

## 6. Camera/exposure realism and tone mapping

### Takeaway
Photoreal reads come from physically scaled exposure with a filmic view transform that desaturates highlights rather than hue-skewing; AgX and ACES-like transforms differ mainly in saturation/hue behavior, and evidence found is community/Blender-documentation level.

### Cited Findings
- AgX (Blender) desaturates highly exposed colors to mimic film response; AgX Base is less saturated than ACES Filmic by design; Blender's old Filmic had hue skew ("Notorious Six"), AgX does not; ACES view transform does not behave well with wide gamut per a Blender developer; ACES 2.0 reportedly has a less aggressive tone scale and gentler roll-off, narrowing the gap. — [Blender docs](https://docs.blender.org/manual/en/dev/render/color_management/displays_views.html); [three.js forum](https://discourse.threejs.org/t/is-agx-tonemapping-implemented-correctly/60609); [Blender devtalk](https://devtalk.blender.org/t/blender-support-for-aces-academy-color-encoding-system/13972/209); [AgX code](https://www.github.com/MrLixm/AgXc)
- Reported caveat: scenes lit for ACES Filmic won't automatically improve when swapped to AgX; contrast may need a bump. — [three.js forum](https://discourse.threejs.org/t/is-agx-tonemapping-implemented-correctly/60609)

### Inferences
- **Exposure [est]:** a red-dwarf-lit scene is very low in blue; with an auto-exposure (average-luminance) the scene would look neutral, destroying the cue of a dim, red sun. Use a fixed physical exposure (EV from the star's irradiance at the planet) or a bounded auto exposure and let white balance stay near a daylight/fixed point so the red/yellow-green cast remains. Chromatic adaptation fully to the illuminant removes the alien look; apply only partial adaptation.
- AgX-like transform is preferable here because highly saturated yellow-green/red illumination under ACES hue-skews toward orange/yellow; AgX's desaturating highlights keeps sunlit bright frost from clipping to a saturated hue (cost: one 3×3 matrix, a log2 curve + sigmoid, ≈ 50 ALU, per pixel, negligible).
- Lens effects that sell photoreal at low cost: slight bloom (energy-conserving, in HDR before tone map), vignette/cos⁴ falloff, mild film grain/dither at 8K to avoid banding in dark gradients, and atmospheric perspective (aerial perspective with the yellow-green scattering — the strongest depth cue at 10 km altitude). Chromatic aberration/lens flare are optional and risk looking "CG" if overdone. **[unverified as to production practice]**.

### Gaps
- No peer-reviewed or production-talk source on exposure for non-solar-spectrum lighting found.
- No GDC/SIGGRAPH terrain camera-realism talk retrieved.

## Cross-cutting summary of per-pixel budget [est]
| Stage | Height samples | Notes |
|---|---|---|
| Normal (finite diff) | 0–4 | 0 with analytic noise derivatives |
| Soft shadow (Aaltonen penumbra) | 16–48 (≤100 grazing) | max-mip skipping → ~15–25 |
| Horizon AO / sky visibility | 24–48 | 4–8 dirs × 4–6 steps; temporal rotation |
| Bounce estimate | 0–24 | reuse AO directions |
| Total | ≈50–120 | 8K float: 3.3–8 s/frame throughput-equivalent at 2 ns; ×6.5 if double-float |

(33.2 M px × N samples × 2 ns; e.g. N=70 → 4.6 s.) These are arithmetic on the brief's per-sample costs, not measurements.
