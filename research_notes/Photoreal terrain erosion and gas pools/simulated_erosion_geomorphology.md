# Simulated terrain erosion, arid/Mars-like geomorphology, and feeding a procedural GPU renderer

Scope note: about 17 tool calls. Several primary PDFs could not be read in full: the Eurographics PDF returned 403, the Cordonnier 2023 PDF exceeded the fetch size limit, and the FastFlow PDF was unreadable. Most method details below therefore come from abstracts and search summaries. Where a number is missing it is listed under Gaps and not guessed. Items marked "(background, unsourced)" are standard knowledge or my own arithmetic and are not backed by a fetched source.

## Q1. Which GPU/stream-power/hydraulic/thermal/aeolian/glacial erosion methods are current, and what do they cost (grid size, run time)?

### Takeaway
The current large-scale approach (2023–2024) is stream-power-law erosion driven by an uplift map. Flow routing is approximated (Schott 2023), accelerated on the GPU (FastFlow 2024), or bypassed with analytic or multigrid solutions (Tzathas 2024). Pipe-model hydraulic erosion (Št'ava 2008, Vanek 2011) is the older interactive GPU baseline. Published abstracts and snippets give almost no hard timing numbers, so those are a gap.

### Cited Findings
- Tzathas, Gailleton, Steer and Cordonnier, "Physically-based Analytical Erosion for fast Terrain Generation" (CGF / Eurographics 2024, vol. 43 no. 2), uses analytical solutions of the stream power law to produce eroded terrain at a chosen time directly. Time is a function parameter ("slider"), not a stopping criterion. It extends 1D analytic solutions to 2D heightmaps. — [Eurographics DL](https://diglib.eg.org/handle/10.1111/cgf15033); [search summary of abstract](https://diglib7.eg.org/bitstream/handle/10.1111/cgf15033/v43i2_31_15033.pdf)
- That method is implemented as a multigrid-accelerated iterative process. Cells are processed in order from the domain boundary upstream along the river network. It adds treatments for landslides and hillslope processes that complement the stream power law. — [Eurographics DL](https://diglib.eg.org/handle/10.1111/cgf15033)
- Steer's earlier 2021 ESurf short communication ("Salève") pursued the same 1D-to-2D analytic idea using a directed acyclic graph of nodes along flow paths. — [ESurf 2021](https://esurf.copernicus.org/articles/9/1239/2021/esurf-9-1239-2021.pdf)
- Schott, Paris, Fournier, Guérin and Galin, "Large-scale terrain authoring through interactive erosion simulation" (ACM TOG 2023, DOI 10.1145/3592787): the user paints an *uplift* map instead of editing elevation, and relief comes from simulated stream-power erosion. Speed comes from a fast approximation of drainage area and flow routing, enabling incremental authoring. Code is public (github H-Schott/StreamPowerErosion). — [SIGGRAPH history archive](https://history.siggraph.org/learning/large-scale-terrain-authoring-through-interactive-erosion-simulation-by-schott-paris-fournier-guerin-and-galin); [project page](https://h-schott.github.io/publications/uplift/publi_uplift.html); [code](https://github.com/H-Schott/StreamPowerErosion)
- Jain, Kerbl, Gain, Finley and Cordonnier, "FastFlow: GPU Acceleration of Flow and Depression Routing for Landscape Simulation" (Pacific Graphics 2024, CGF 43(7), DOI 10.1111/cgf.15243): a GPU flow-routing method reported as 5x faster than competing GPU implementations on a 1024x1024 terrain, plus an implicit time-stepping scheme that reduces the number of steps. It describes Schott 2023 as an approximate discharge-based stream-power variant that propagates discharge by only a few cells per time step. — [search summary of paper](https://people.cs.uct.ac.za/~Jgain/wp-content/papercite-data/pdf/jain2024.pdf) (benchmark figures are from the abstract as relayed by search; the PDF itself was unreadable)
- Schott, Galin, Guérin, Peytavie and Paris, "Terrain Amplification using Multi-Scale Erosion" (ACM TOG 43(4), SIGGRAPH 2024): takes a low-resolution terrain and produces a high-resolution, hydrologically consistent one. It uses fast approximations of thermal, stream-power, hillslope erosion and deposition at several scales. This is the closest published match to "bake coarse, amplify fine". — [project page](https://h-schott.github.io/publications/mserosion/publi_mserosion.html); [Adobe Research](https://research.adobe.com/publication/terrain-amplification-using-multi-scale-erosion)
- Cordonnier, Jouvet, Peytavie, Braun, Cani et al., "Forming Terrains by Glacial Erosion" (ACM TOG 42(4), SIGGRAPH 2023, DOI 10.1145/3592422): simulates glaciers over multiple glacial/interglacial cycles. It pairs a deep-learning estimate of high-order ice flow with multi-scale advection, and adds finer-scale erosion for debris from cliffs. It reproduces U-shaped and hanging valleys, fjords and glacial lakes. — [HAL hal-04090644](https://hal.archives-ouvertes.fr/hal-04090644/); [SIGGRAPH history](https://history.siggraph.org/learning/forming-terrains-by-glacial-erosion-by-cordonnier-jouvet-peytavie-braun-cani-et-al/)
- Older foundations, marked as pre-2018:
  - Št'ava et al. 2008 ("Interactive Terrain Modeling Using Hydraulic Erosion") ran on the GPU at interactive rates. — [paper](https://www.cs.purdue.edu/homes/bbenes/papers/Stava08SCA.pdf)
  - Vanek and Beneš 2011 did large-scale GPU hydraulic erosion editing with adaptive tiles. — [paper](https://www.cs.purdue.edu/homes/bbenes/papers/Vanek11CaG.pdf)
  - Cordonnier et al. 2016 is the stream-power uplift model ("Large Scale Terrain Generation from Tectonic Uplift and Fluvial Erosion", CGF). — [paper](https://www.cs.purdue.edu/homes/bbenes/papers/Cordonier16CGF.pdf)
- Related ML approach: Guérin et al. 2017 used a conditional GAN to approximate erosion on large terrains. — [paper](https://www.cs.purdue.edu/homes/bbenes/papers/Guerin17ToG.pdf)
- Production tools: Gaea's erosion runs mainly on the CPU in parallel. Its docs say a 512x512 preview keeps essential parity with a 4K/8K build, and 4K preview is "experimental". Gaea 1.3 added tiled builds beyond 8K, and nodes that use screen-space operations must be baked through TileGate nodes first. After a TileGate you can add a Fast Erosion Wizard at 1:1 resolution to hide upscaling artifacts. For outputs beyond 16K, the docs recommend preparing terrains for tiled build. — [Gaea Resolutions](https://docs.quadspinner.com/Guide/Using-Gaea/Resolutions.html); [Gaea Tiled](https://docs.quadspinner.com/Guide/Build/Tiled.html); [Gaea Erosion](https://docs.quadspinner.com/Guide/Using-Gaea/Erosion.html)
- Aeolian: HiRISE/DLR sources describe yardangs as streamlined erosional landforms shaped by abrasion from windblown sediment. Typical length-to-width is about 3:1, and the long axes are parallel to the prevailing wind. Becquerel crater yardangs are estimated to have formed over about 6 Myr from current dune sediment fluxes. Martian dune migration rates reported across fields range from 0.1 to 12 m per Mars year. — [HiRISE Becquerel](https://hirise.lpl.arizona.edu/ESP_034419_2015); [DLR yardangs](https://www.dlr.de/en/latest/news/2026/where-lava-flowed-and-winds-blow-hrsc-view-of-mars-amazonis-mensa-region/shaped-by-wind-erosion-yardangs-at-amazonis-mensa-on-mars); [Cornwall et al. 2018](https://pure.ulster.ac.uk/ws/files/12423600/Cornwall_et_al_Icarus_article_2018.pdf)

### Inferences
- Stream-power methods are drainage-network problems, not per-cell stencil problems. GPU cost is dominated by flow routing and depression filling, which is why FastFlow targets that step. Pipe-model hydraulic erosion is local, cheap per cell and fast to iterate, but it needs very many steps to carve large-scale valleys.
- For an offline precompute that runs once, none of these methods needs real-time speed. Even a CPU run at 4K–16K cells per side with iterations in seconds-to-minutes would be acceptable (background, unsourced).
- No published aeolian method found here simulates yardang fields directly. They would be authored as procedural, wind-aligned fluting on weak layers.

### Gaps
- Exact resolutions and run times (ms/step, steps to converge, GPU model) for Schott 2023, Tzathas 2024, Cordonnier 2023 and Schott 2024. The PDFs were unreadable or too large; they need a manual read.
- Whether Tzathas 2024 is truly closed-form per cell. The abstract says it is "analytical" but implemented with a multigrid-accelerated iterative process, so it is not iteration-free in the strict sense. It avoids time-stepping, not graph traversal.
- No source found on Mei et al. 2007 grid sizes or on Houdini/World Machine/Unreal erosion internals.
- The arXiv 2401.04113 hit I fetched turned out to be a different paper (a PNAS 2023 minimalist landscape evolution model with a channelization index), not Tzathas 2024. Do not cite it as Tzathas.

## Q2. How can a planet-scale scene (R = 3390 km) use simulation, and what do memory/precision look like?

### Takeaway
Simulate or author at coarse scale in regional tiles, store elevation plus a few derived channels, and let the shader add closed-form detail below it. Memory is cheap at 1 km posts and expensive at 100 m globally, so only keep 100 m data where the camera can go.

### Cited Findings
- Gaea's workflow is the production template: build coarse, bake, then add fine erosion at full resolution. It uses tiled builds with a baking gate (TileGate) for very large worlds. — [Gaea Tiled](https://docs.quadspinner.com/Guide/Build/Tiled.html); [Gaea Resolutions](https://docs.quadspinner.com/Guide/Using-Gaea/Resolutions.html)
- Schott 2024 is the published version of the same idea (coarse input amplified to high resolution while staying hydrologically consistent). — [project page](https://h-schott.github.io/publications/mserosion/publi_mserosion.html)
- Valles Marineris scale (for sizing the region): NASA captions give 6000 km length for the system and an 8 km-plus drop from the Ophir Planum plateau to the Coprates floor. A slide deck reports trough wall heights from about 4.5 to 10.5 km. — [JPL PIA10074](https://www.jpl.nasa.gov/images/pia10074-the-layer-cake-walls-of-valles-marineris/); [JPL PIA00814](https://www.jpl.nasa.gov/images/pia00814-coprates-chasma/); [slide deck](https://www.slideshare.net/JrnAJernslettenDrPhi/drphilosdisputas)

### Inferences (background arithmetic, unsourced)
- Planet area is 4π(3390 km)² ≈ 1.44e8 km².
  - Global 1 km posts: 1.44e8 cells, about 289 MB at R16, 578 MB at R32F.
  - Global 100 m posts: 1.44e10 cells, about 29 GB at R16. Too large; use regional tiles only.
  - A 4000 x 600 km canyon region (~2.4e6 km²) at 100 m is 2.4e8 cells, about 480 MB at R16.
- Height precision: the range is about 34 km (peaks to 25 km, canyons to -9 km). R16 gives ~0.52 m steps, which is fine at 1 km spacing. At 100 m spacing that is ~0.3° slope quantization, so smooth or dither it.
- float32 pitfall: measured from the planet center, radius 3.39e6 m leaves only ~0.25–0.5 m ulp. A shader that ray-marches in absolute planet coordinates will jitter at 1 km range. Use camera-relative coordinates or altitude above the reference sphere.
- Recommended stored channels per tile: height (R16 or R32F), flow accumulation/drainage area (R16, log-encoded), and optionally a rock-layer or uplift index (R8) and a distance-to-channel hint. This lets the shader place gullies, talus aprons and strata bands under the coarse surface.

### Gaps
- No source found on how Houdini Heightfields or Unreal Landscape handle planet-scale data. World Machine was not researched.
- No hard figures for how much sub-grid detail is needed for photoreal close-up at 1 km range.

## Q3. Is there an analytic/closed-form erosion result that avoids iteration?

### Takeaway
Partly. Tzathas et al. 2024 evaluate the stream-power solution at any time directly, without time-stepping. They still need a drainage-graph ordering pass and a multigrid iteration. It is a one-off bake step, not a per-pixel shader function.

### Cited Findings
- See Q1: analytical stream-power solutions with time as a parameter, a multigrid-accelerated process, and extra handling for landslides and hillslopes. — [Eurographics DL](https://diglib.eg.org/handle/10.1111/cgf15033)
- The older analytic precedent is Steer 2021 in ESurf. — [ESurf](https://esurf.copernicus.org/articles/9/1239/2021/esurf-9-1239-2021.pdf)

### Inferences
- A true per-pixel closed form is not available. The analytic route needs the upstream drainage structure, which is non-local. A shader can use the baked drainage area as an input to a local formula, for example channel depth ~ a power of drainage area (the stream-power form, from background knowledge).

### Gaps
- Exact runtime of Tzathas 2024 versus iterative stream power (the paper claims "fast" but I did not read the numbers).

## Q4. Measured real-world statistics for arid canyon country and Mars

### Takeaway
Grand Canyon strata alternate cliff-forming and slope-forming units, with a few thicknesses well documented. Valles Marineris walls are 4.5–10.5 km high with active landsliding. Terrestrial talus repose angles are about 28–33°, and a HiRISE study finds lower values (about 17–25°) on Mars. Several numbers asked for (cliff angles 60–90°, alluvial fan slopes, drainage density) were not found in sources and are left as gaps.

### Cited Findings
- Grand Canyon walls: about 5,000 ft (1,500 m) from rim to river. The total rock thickness, if all present in one place, exceeds 15,000 ft. — [NPS](https://www.nps.gov/articles/000/grcatime-layered-paleozoic-rock.htm)
- Redwall Limestone: red cliff-former, 500–800 ft thick. Hermit Formation: nonresistant slope-former, 100–900 ft (siltstone/mudstone with sandstone). Tapeats Sandstone: resistant, cliff-forming. Bright Angel Shale: slope-forming, partly covered by talus. Muav Limestone: forms the lowest dark ledges. Supai Group: alternates slope (siltstone) and cliff (sandstone) units. — [MiraCosta stratigraphy page](https://gotbooks.miracosta.edu/gonp/coloradoplateau/grandcanyon_strat.htm); [NPS](https://www.nps.gov/articles/000/grcatime-layered-paleozoic-rock.htm)
- Talus is common below the Kaibab, Coconino, Redwall and Tapeats cliffs. USGS mapping gives talus-related deposit thickness of 10–200 ft (3–60 m). — [USGS map pamphlet i2766](https://pubs.usgs.gov/imap/i2766/i2766_pamphlet.pdf)
- Talus angle of repose: 28.0–33.4° on Earth versus 16.7–24.7° on Mars, from HiRISE-based transects (0.25–0.50 m/px) at Terra Sabaea and Dacono crater. The study judged the Mars talus active, with bouncing, rolling and sliding transport. — [Reference Global, mgrsd-2025-0032](https://reference-global.com/article/10.2478/mgrsd-2025-0032?tab=article)
- Valles Marineris: NASA captions describe the steep walls as failing in giant landslides, with HiRISE showing exposed layers. Coprates caption: stratified flank ridges suggest multiple collapses, not one. A modeling study (as relayed by search) finds meteorite-impact shaking is the main trigger for most landslides and that wall rock masses have strengths comparable to Earth equivalents. — [HiRISE ESP_022632_1670](https://hirise.lpl.arizona.edu/ESP_022632_1670); [HiRISE ESP_089701_1660](https://www.uahirise.org/ESP_089701_1660); [UCM postprint](https://www.ucm.es/data/cont/docs/1366-2018-02-13-54-Marte%2018-desl-POSTPRINT.pdf)
- Antarctic Dry Valleys: regolith erosion of 0.2–4.7 m/Myr from cosmogenic nuclides, and 0.7–12 m/Myr for sublimation degradation of ice-rich deposits (Morgan thesis 2009). High-elevation bedrock erosion is under 0.3 m/Myr. The stable upland zone is dominated by sublimation polygons. — [Morgan 2009](https://intranet.ess.uw.edu/content/people/student_publications_files/morgan--daniel/morgan_daniel_phd_2009.pdf); [Fountain et al. 2014](https://www.glaciers.pdx.edu/fountain/MyPapers/FountainEtAl2014_LandscapeAtRisk_DryValleysAntarctica.pdf)
- Yardangs and dunes: see Q1 (3:1 aspect ratio, wind-parallel, dune migration 0.1–12 m per Mars year). — [DLR](https://www.dlr.de/en/latest/news/2026/where-lava-flowed-and-winds-blow-hrsc-view-of-mars-amazonis-mensa-region/shaped-by-wind-erosion-yardangs-at-amazonis-mensa-on-mars)

### Inferences
- Testable renderer targets from the numbers above: (1) strata should alternate between near-vertical cliff bands and slopes near the repose angle, with talus aprons where a slope unit sits under a cliff; (2) talus slopes should sit at about 28–33° for an Earth-like rock and plausibly lower for a low-gravity analog; (3) canyon wall relief in the Valles Marineris test region should stay within 4.5–10.5 km; (4) yardangs should have about 3:1 length-to-width and align with one wind direction.
- The 17–25° Mars repose value is notably below the 30–35° usually quoted. It is one study; treat it as a contested single source. Gravity on Mars is lower, but repose angle is not strictly gravity-dependent, so the cause is unclear.
- Grand Canyon talus slopes in the 30s of degrees and cliffs at 60–90° are standard geomorphology (background, unsourced) and were not confirmed here.

### Gaps
- Wall slope angles in degrees for Valles Marineris. The slide deck says they were computed but the values were not visible.
- Cliff angle distributions (60–90°), alluvial fan slopes, drainage density, and a Grand Canyon unit-by-unit thickness table beyond the few above. Not found.
- Atacama statistics: not researched at all.
- A general slope-histogram for Mars canyon terrain (for example from MOLA/HRSC DTMs): not found.

## Q5. Erosion agents and landforms on a chlorine-atmosphere world (liquid and frozen Cl2, no water, no plants)

### Takeaway
Cl2 has a liquid range at moderate pressure, so liquid-Cl2 runoff is physically possible but only near its triple point or boiling point. Wind abrasion, thermal and frost-driven breakdown, and sublimation are the more robust agents. No literature on chlorine-world geomorphology exists; everything below is analogy.

### Cited Findings
- Cl2 melting point 171.6 K (−101.5 °C), boiling point 239.11 K (−34.04 °C); triple point about 172.2 K and 1.38–1.39 kPa. — [Wikipedia Cl](https://en.wikipedia.com/wiki/Cl); [CoolProp Chlorine](https://coolprop.org/fluid_properties/fluids/Chlorine.html)
- Solid Cl2 density 2030 kg/m³; liquid at boiling point 1.5625 g/cm³ (about 1.56x water). — [WebElements](https://winter.group.shef.ac.uk/webelements/chlorine/index.html); [Wikipedia Cl](https://en.wikipedia.com/wiki/Cl)
- Terrestrial analog for sublimation: Antarctic Dry Valleys sublimation polygons and sublimation degradation of ice-rich deposits (Q4). — [Fountain et al. 2014](https://www.glaciers.pdx.edu/fountain/MyPapers/FountainEtAl2014_LandscapeAtRisk_DryValleysAntarctica.pdf)
- Martian wind abrasion analogs: yardangs and dune-yardang interaction (Q1). — [HiRISE Becquerel](https://hirise.lpl.arizona.edu/ESP_034419_2015)
- I did not retrieve the Mars CO2 "Swiss cheese" sublimation pit literature in this session. That analogy rests on the user's own prompt, not a fetched source.

### Inferences (labeled reasoning, not sourced)
- Liquid Cl2 runoff: stable only between 172 K and 239 K at suitable pressure. It would be dense and low-viscosity, so it could carve channels near its triple/boiling range. Expect dendritic or short, flashy channels and alluvial fans where it occurs, only where surface temperature and pressure allow.
- Wind abrasion: a dense Cl2 atmosphere would give high dynamic pressure at modest wind speed, so saltation and yardang/ventifact formation could be efficient (needs a threshold-friction-velocity calculation, not done).
- Frost wedging and thermal cycling: freezing Cl2 in cracks, and sublimation of Cl2 ice from shaded walls, would undercut layered cliffs. This predicts talus aprons and scalloped, pitted ice-rich surfaces.
- Chemical weathering: Cl2 is strongly reactive, so chloride crusts on rock are plausible. This was not researched.

### Gaps
- No published geomorphology for chlorine environments; all of Q5 is analogy.
- No quantitative threshold wind speeds, channel-formation conditions or sublimation rates for Cl2.

## Renderer recommendation (target: Metal kernel ray-marching a spherical heightfield, R = 3390 km, peaks 25 km, canyons 9 km, views from ~10 km altitude down to ~1 km from cliffs, up to 8K)

All numbers in this section are my engineering estimates (unsourced), built on the arithmetic above and the cited methods.

1. **Worth precomputing: a coarse regional bake.** Run stream-power erosion offline on a cube-map or regional tile at about 1 km posts for the planet (~289 MB at R16) and 100–250 m posts for hero canyon regions. Use Schott 2023 or Tzathas 2024 style methods; the bake time is not a runtime concern. Store height plus log drainage area.
2. **Do not simulate at runtime.** Even with FastFlow-style GPU routing (5x speedup on 1024² per its abstract), iterating erosion inside a ray-marching kernel is not practical.
3. **Closed-form detail below the bake.** In the shader, use the baked height as the base and add procedural detail whose amplitude and gully spacing are driven by drainage area, local slope and a rock-layer index: strata banding with cliff/slope alternation, talus aprons capped near repose angle (use 28–33° as a test target; Mars HiRISE study suggests lower), and ridge/valley noise aligned to flow direction (Schott 2024 is the offline analogue).
4. **Precision:** store height as R16 normalized over about -10 to +26 km or as R32F; render in camera-relative coordinates to avoid float32 jitter at planet radius.
5. **Test against measurable stats** (Q4 inferences): wall height 4.5–10.5 km in Valles Marineris, talus slope histogram peaking near the repose angle, strata alternating cliff and slope, yardang 3:1 aspect ratio, and dune migration or erosion rates only if animating geology.
6. **Open work before committing:** read the full Schott 2023/2024, Tzathas 2024 and FastFlow papers for real timings; obtain MOLA/HRSC slope histograms for Valles Marineris; pick Cl2 agents deliberately because no precedent exists.
