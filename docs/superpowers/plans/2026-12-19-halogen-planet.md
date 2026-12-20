# The halogen planet in our own shader: implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or
> superpowers:executing-plans to implement this plan task by task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Fly a camera at airliner height among 25 km peaks on a Mars-sized chlorine world, drawn by Mograph's own
shader with real terrain geometry, chlorine-coloured air from the physics, dust storms and liquid and frozen
chlorine, from orbit down to 1 km from a cliff at 8K.

**Architecture:**
- The chlorine physics lives in Julia (`MographLook`, tested against the full spectrum). It writes
  correlated-k terms that the renderer reads.
- Everything a ray needs about the terrain and the chlorine lives in one self-contained Metal file, `Halogen.metal`:
  - integer-hash noise anchored near the camera;
  - the height field, the ray march and the Cl₂ profile.

  It is spliced into the kernel and also compiled on its own with probe kernels, so C# tests can compare it against
  a C# twin (`HalogenTerrain`, `HalogenAir`).
- `Bodies.metal` glues it into the existing planet look: surface, air, shading and storms.
- A new buffer carries one `World` block per halogen planet, and another carries the lake levels.

**Tech stack:**
- Julia 1.13 (`julia/MographLook`: LinearAlgebra, Printf);
- C# / .NET 11 (`Mograph.Controls`, xunit v2 `Mograph.Tests`, xunit v3 `Mograph.AppTests`);
- Metal compiled at run time, through `MetalKerrRenderer` and `MetalCompute`.

**Spec:** `docs/superpowers/specs/2026-12-19-shader-planet-low-pass-design.md` (approved by John 2026-12-19 04:08;
its Cl₂ numbers were corrected before this plan).

## Global constraints

- Existing planets look the same. A planet whose `world` is 0 (earth-like, the default) renders exactly as before:
  - the golden frames (`Mograph.Tests/Headless/golden/*.png`) and `Mograph.AppTests` stay within 2/255;
  - every task's test run includes them.
- Layer parameters are in physical units. Defaults:

  | Parameter | Default |
  |---|---|
  | radius | 3390 km |
  | gravity | 3.71 m/s² |
  | O₂ | 0.8 bar |
  | datum temperature | 200 K |
  | lapse rate | 3 K/km |
  | tropopause | 20 km |
  | Cl₂ humidity | 0.5 |
  | peaks | 25 km |
  | rifts | 9 km |
  | storm top | 12 km |

- The physics values are fixed by the spec:

  | Quantity | Value |
  |---|---|
  | Cl₂ cross-section | Maric et al. 1993: σ(λ,T) = 10⁻²⁰ cm² · α^½ [27.3 exp(−99.0 α ln²(329.5/λ)) + 0.932 exp(−91.5 α ln²(406.5/λ))], α = tanh(402.7/T), T clamped to [195, 300] K |
  | Saturation, liquid (T ≥ 172.17 K) | ln P[kPa] = 14.2483 − 2087.76/(T − 22.32) |
  | Saturation, solid (below) | Clausius–Clapeyron from the triple point (172.17 K, 1.387 kPa) with ΔH_sub = R·T_tp²·2087.76/(T_tp − 22.32)² + 6406 J/mol |
  | Constants | k_B = 1.380649e-23 J/K; m(O₂) = 31.998 u |

- Never modify, open or print `Directory.Build.props`.
- Filter all build, test and run output with `grep -v "_KEY\|TOKEN\|setenv"`. Keep no build logs.
- Run Julia with a scrubbed environment:

  ```zsh
  env -i HOME="$HOME" USER="$USER" PATH="$PATH" TMPDIR="$TMPDIR" LANG=en_US.UTF-8 julia …
  ```

- Nothing runs on the offload host.
- Do not commit. John commits. There are no commit steps.
- Builds go into the scratchpad artifacts tree. The contract script is
  `.superpowers/sdd/2026-12-19-halogen-planet/bin/contract.sh`, written in Task 1 step 1. It runs:
  - the solution build into `$ART`;
  - `Mograph.Tests`, minus the numerical-solver classes as in the headless plan's contract;
  - `Mograph.AppTests`;
  - the Julia `MographLook` tests.

## Review focus

1. **Grazing rays at low altitude can run out of march steps.** Sky would show through mountains near the horizon.
   - Expected: a ray that meets the terrain is drawn hitting it.
   - Pinned by Task 3's `GrazingRays_HitWhereAFineMarchHits`.
2. **The camera below the terrain** (a bad path, or a user placing it). Expected: a finite frame (the rock from
   inside is black), with no NaN and no hang. Pinned by Task 4's `CameraUnderground_GivesAFiniteFrame`.
3. **The planet seen from far away** (orbit, or bent near the wormhole in the finale). The anchor is then far from
   anything seen. Expected: the planet's size and limb are unchanged, nothing is NaN, and the anchored octaves are
   faded out. Pinned by Task 4's `FromThreeRadii_TheLimbIsWhereTheShellIs`.
4. **The star below the horizon or behind a peak.** Columns to the star are infinite there. Expected: no light, not
   NaN. Pinned by Task 6's `StarBelowHorizon_ColumnIsInfinite_TransmittanceZero`.
5. **Old projects, bakes and earth-like planets with the new buffers absent or empty.** Expected: they load and
   render as before. Pinned by Task 2's `OldScene_HasNoWorlds_AndBakesRoundTrip`.

---

### Task 1: The chlorine physics and its correlated-k terms (Julia)

**Files:**
- Create: `julia/MographLook/src/Halogen.jl` (included from `MographLook.jl`)
- Modify: `julia/MographLook/src/MographLook.jl` (include and export)
- Modify: `julia/MographLook/gen.jl` (also write `Mograph.Controls/Preview/Bodies/halogen-tables.txt`)
- Test: `julia/MographLook/test/runtests.jl` (new testset "halogen world")
- Create: `.superpowers/sdd/2026-12-19-halogen-planet/bin/contract.sh`

**Interfaces:**

Produces, in `MographLook`:
- `cl2_sigma(nm, T) -> Float64`: cm².
- `cl2_psat(T) -> Float64`: Pa.
- `Base.@kwdef struct HalogenWorld`, with fields and defaults:

  | Field | Default |
  |---|---|
  | `radius_km` | 3390.0 |
  | `g` | 3.71 |
  | `o2_bar` | 0.8 |
  | `datum_K` | 200.0 |
  | `lapse_K_km` | 3.0 |
  | `trop_km` | 20.0 |
  | `humidity` | 0.5 |

- Profile functions of `(w, z_km)`:
  - `temperature(w, z_km)`;
  - `cl2_density(w, z_km)`: cm⁻³;
  - `cl2_scale_height_km(w, z_km)`;
  - `air_scale_height_km(w, T)`;
  - `frost_line_km(w)`: where T = 172.17 K.
- `cl2_kterms(teff; T = 195.0, K = 6)`:
  - returns `(flat = (k = 3×K, w = 3×K), rayleigh = (k, w))`;
  - k is in 10⁻²⁰ cm², so the transmittance of a column N (in 10²⁰ cm⁻²) in channel c is Σⱼ w[c,j]·exp(−k[c,j]·N);
  - "flat" weights by the star's flux × the channel's sensitivity; "rayleigh" also by (550/λ)⁴.
- `band_transmittance(teff, N; weighting = :flat, T = 195.0) -> Vector{Float64}(3)`: the exact spectral integral
  over 360–830 nm on the module's 5 nm grid.
- `write_halogen_tables(path; temps = 2000:100:12000, K = 6)` and `read_halogen_tables(path)`.

Consumes: the module's own `flux_spectrum`, `spectrum_to_xyz`, `xyz_to_srgb`, `CHANNEL_NM` and `GRID`.

- [ ] **Step 1: Write the contract script and the failing tests.**

  The contract is like `.superpowers/sdd/2026-12-18-headless-cli/bin/contract.sh`, plus a last line that runs the
  Julia tests with the scrubbed environment:

  ```zsh
  julia --project=julia/MographLook -e 'using Pkg; Pkg.test()'
  ```

  Tests:

  ```julia
  @testset "halogen world" begin
      @test L.cl2_sigma(329.5, 298) ≈ 2.55e-19 rtol = .01               # the band peak (JPL/IUPAC)
      @test L.cl2_sigma(450, 298) ≈ 3.9e-21 rtol = .05
      @test L.cl2_sigma(500, 195) < L.cl2_sigma(500, 298)               # colder: narrower bands
      @test L.cl2_psat(172.17) ≈ 1387 rtol = .03                         # triple point
      @test L.cl2_psat(239.1) ≈ 101325 rtol = .03                        # normal boiling point
      @test L.cl2_psat(172.0) < L.cl2_psat(172.17) < L.cl2_psat(172.4)  # continuous across the triple point
      w = L.HalogenWorld()
      @test L.temperature(w, 0) == 200 && L.temperature(w, 10) == 170 && L.temperature(w, 30) == 140
      @test L.frost_line_km(w) ≈ (200 - 172.17) / 3 rtol = 1e-9
      @test 5.0 < L.cl2_scale_height_km(w, 0) < 6.0                      # liquid branch near datum
      @test 2.5 < L.cl2_scale_height_km(w, 12) < 3.3                     # frost zone, solid branch
      @test L.cl2_density(w, 0) ≈ .5 * 12.16e3 / (1.380649e-23 * 200) * 1e-6 rtol = .02
      # above the tropopause the mixing ratio is frozen: n falls with the air
      @test L.cl2_density(w, 25) / L.cl2_density(w, 20) ≈ exp(-5 / L.air_scale_height_km(w, 140)) rtol = 1e-6
      # the k-terms reproduce the exact band transmittance of any column, both weightings
      kt = L.cl2_kterms(3100.0)
      for N in [0; 10 .^ (-4:.25:7)], (wt, t) in ((:flat, kt.flat), (:rayleigh, kt.rayleigh))
          ex = L.band_transmittance(3100.0, N; weighting = wt)
          @test all(abs.([sum(t.w[c, :] .* exp.(-t.k[c, :] .* N)) for c in 1:3] .- ex) .< .01)
      end
      @test all(sum(kt.flat.w, dims = 2) .≈ 1)                           # N = 0 transmits everything
      # blue goes first, red last
      T5 = L.band_transmittance(3100.0, 1e4)
      @test T5[3] < T5[2] < T5[1]
      p = tempname(); L.write_halogen_tables(p; temps = 3000:100:3200)
      r = L.read_halogen_tables(p)
      @test length(r) == 3 && r[2].teff == 3100 && r[2].flat.k ≈ kt.flat.k rtol = 1e-6
  end
  ```

  The second sky test checks the renderer's scheme (Task 6) against the spectrum, at datum, looking at the zenith
  and the horizon, with the star 20° up:
  - Add `inscatter_cl2!`: the `inscatter!` twin with the ratio rule of Task 6.
  - Compare the band sky (k-terms) against the spectral sky, where each wavelength gets its own σ:
    - `lum` agrees within 25%;
    - the red/green ratio agrees within 25%.

- [ ] **Step 2: Run the tests and watch them fail.**

  Run:

  ```zsh
  env -i HOME="$HOME" USER="$USER" PATH="$PATH" TMPDIR="$TMPDIR" LANG=en_US.UTF-8 julia --project=julia/MographLook -e 'using Pkg; Pkg.test()'
  ```

  Expected: errors with `UndefVarError: cl2_sigma`.

- [ ] **Step 3: Implement `Halogen.jl`.**

  `cl2_kterms` is correlated-k:
  - For channel c, the weight over the 5 nm grid is S(λ)·cmf_c(λ), or S·cmf_c·(550/λ)⁴ for the Rayleigh weighting.
    Use the module's own colour pipeline (the same weights as `band`), normalised to 1.
  - Sort the grid's σ(λ, 195 K) ascending.
  - Accumulate the weights to g ∈ [0, 1]. Place K Gauss–Legendre points on g ∈ [0, .9], or more points near
    g → 1 if the test needs them (Golub–Welsch via `eigen` of the Jacobi matrix).
  - k_j = σ at g_j, in 10⁻²⁰ cm². w_j = the weight of its g interval.

  If K = 6 cannot meet 0.01 for some weighting, raise K to at most 8, and record the K used in the table header.

- [ ] **Step 4: Run the tests and watch them pass.** Same command. Expected: `Test Summary: … halogen world | Pass`,
  and all of MographLook passes.

- [ ] **Step 5: Regenerate the tables and check the file.**

  Run:

  ```zsh
  julia -t auto --project=julia/MographLook julia/MographLook/gen.jl
  ```

  Expected:
  - it prints both paths;
  - `halogen-tables.txt` has a header `# mograph-halogen-tables/1 K=…` and one row per temperature from 2000 to
    12000 K: Teff, then the flat k(3K) and w(3K), then the rayleigh k(3K) and w(3K).

### Task 2: The halogen world type, its packing and the new buffers (C#)

**Files:**
- Create: `Mograph.Controls/Preview/Bodies/HalogenWorld.cs`:
  - the `HalogenWorld` record;
  - `HalogenAir`, the twin of the Julia profile functions;
  - `HalogenTables`, which reads the embedded tables.
- Create: `Mograph.Controls/Preview/Bodies/HalogenPack.cs`: the `GpuWorld` and `GpuOctave` structs and the world
  block packing (the anchor part comes in Task 3).
- Modify:
  - `Mograph.Controls/Layers/BodyLayers.cs`: `PlanetLayer` gets new params.
  - `Mograph.Controls/Preview/Bodies/BodyLooks.cs`: `Pack` also returns worlds, and sets `Info.W`.
  - `Mograph.Controls/Preview/SceneCompiler.cs`: `SceneData.Worlds`, `Lakes` and `LakesVersion`.
  - `Mograph.Controls/Preview/MetalInterop.cs`: upload buffers 23 and 24.
  - `Mograph.Controls/Preview/SceneBake.cs`: write and read both buffers.
  - `Mograph.Controls/Preview/Kerr.metal`:
    - `struct World`, `struct Octave`;
    - kernel params `worlds [[buffer(23)]]` and `lakes [[buffer(24)]]`;
    - `Refs.worlds` and `Refs.lakes`;
    - the marker `// @@HALOGEN@@` before `// @@BODIES@@`.
  - `Mograph.Controls/Mograph.Controls.csproj`: embed `halogen-tables.txt` and `Halogen.metal`.
- Create: `Mograph.Controls/Preview/Bodies/Halogen.metal`. For now it holds only the struct helpers this task needs.
  It is spliced in by `MetalKerrRenderer` at `// @@HALOGEN@@`.
- Test: `Mograph.Tests/HalogenWorldTests.cs`.

**Interfaces:**

Consumes: Task 1's `halogen-tables.txt` (resource `Mograph.Controls.halogen-tables.txt`).

Produces:
- `public sealed record HalogenWorld(double RadiusKm, double Gravity, double O2Bar, double DatumK, double LapseKPerKm, double TropopauseKm, double Humidity, double PeakKm, double RiftKm, double StormCover, double StormTopKm, double Seed)`.
- `public static class HalogenAir`, with the Julia names in C# casing:
  - `TemperatureK(w, zKm)` (the lapse continues below the datum, ledger Ruling N), `Cl2Density(w, zKm)` (cm⁻³),
    `Cl2ScaleHeightKm(w, zKm)`, `RayleighCoefficient(w, zKm)` (per km at 550 nm, O₂ plus Cl₂, Ruling R);
  - `AirScaleHeightKm(w, T)`, `FrostLineKm(w)`, `Cl2Sigma(nm, T)`, `Cl2Psat(T)`.
- `public static class HalogenTables`: `(float[] K, float[] W, float[] R) RgbFlat(double teff)`, `XyzFlat(double teff)` and
  `XyzRayleigh(double teff)` (ledger Ruling G: RGB for the telescoped camera-side transmittance, XYZ for starlight
  toward the camera). The arrays are 3·Kn, channel-major, linear in Teff between rows. `public static int Kn` (8).
- The struct `World` (Metal) and `GpuWorld` (C#), byte for byte:

  | Member | Contents |
  |---|---|
  | `float4 phys[5]` | (radius km, gravity, O₂ bar, datum K), (lapse K/km, tropopause km, humidity, frost km; +Inf when the air never reaches 172.17 K), (peak km, rift km, storm cover, storm top km), (seed, Kn, air H km, n₀ in 10²⁰ cm⁻² per planet radius), (σ_R,Cl₂ at 550 nm in 10⁻²⁰ cm², O₂ Rayleigh β at datum per planet radius, 0, 0) (ledger Rulings P, R) |
  | `float4 kt[54]` | for rgb-flat, xyz-flat, xyz-rayleigh in turn: k, w, r (r = the term's mean (550/λ)⁴); 3·Kn each (Kn = 8: 6 float4 each) |
  | `float4 anchor` | xyz: anchor in object space; w: \|anchor\|² − 1 |
  | `float4 camRel` | xyz: camera − anchor, object space; w: camera altitude km; zero when the planet is not anchored |
  | `int4 lake` | (offset into `lakes`, width, height, 0) |
  | `Octave oct[24]` | `int4 cell; float4 frac` per anchored octave |

- `LookInfo.W`: the index into `worlds`, or −1.
- `PlanetLayer` new params (`Mat`, numeric):

  | Param | Range | Default |
  |---|---|---|
  | `world` | 0–1, format "0" | 0 |
  | `gravity` | 0.5–30 m/s² | 3.71 |
  | `o2Bar` | 0–10 | 0.8 |
  | `datumK` | 100–320 | 200 |
  | `lapse` | 0–10 K/km | 3 |
  | `tropopauseKm` | 1–60 | 20 |
  | `humidity` | 0–1 | 0.5 |
  | `riftKm` | 0–15 | 9 |
  | `stormCover` | 0–1 | 0.3 |
  | `stormTopKm` | 1–30 | 12 |

  `relief` is the peak height.

- `SceneData.Worlds : GpuWorld[]` (default `[default]`), `SceneData.Lakes : float[]` (default `[0f]`) and
  `SceneData.LakesVersion : int`.

- [ ] **Step 1: Write the failing tests.**
  - `HalogenAir_MatchesJulia`: each function at three heights (0, 12, 25 km) against numbers copied from Task 1's
    Julia output, to 1e-6 relative. Write the Julia expressions that produced them in a comment.
  - `HalogenTables_ReadTheRow`: `RgbFlat`, `XyzFlat` and `XyzRayleigh` at 3100 equal the 3100 K row of
    `halogen-tables.txt` read independently by the test. At 3150 each is the mean of the 3100 and 3200 rows.
  - `HalogenPlanet_PacksItsWorld`: a scene with a star and a `world = 1` planet gives
    - `Worlds.Length == 2` (the world, then a zero end entry);
    - `Looks[planet].Info.W == 0`;
    - `phys[0] = (3390, 3.71, .8, 200)`;
    - `kt` equal to the three tables at the star's Teff, in the order above;
    - an earth-like planet's `Info.W == -1`.
  - `OldScene_HasNoWorlds_AndBakesRoundTrip`: `SceneData` from a scene without planets has `Worlds == [default]`
    and `Lakes == [0]`. A `SceneBake` write and read of a halogen scene gives equal buffers 23 and 24.
  - `Kernel_WithHalogen_Compiles`, like `BodyShaderTests`.
  - `Params_RoundTrip`: extend the existing test with every new param.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenWorldTests"`.
  Expected: the build fails, because the types don't exist.

- [ ] **Step 3: Implement.**
  - The Rayleigh coefficients and their scale height for a halogen planet come from the physics:
    - `air H` = `AirScaleHeightKm(w, DatumK)`;
    - density relative to Earth = n_O₂(datum)/2.547e25 m⁻³ × 0.89, the O₂/air Rayleigh ratio. This ratio is a
      ruling; ledger it.

    They override the layer's `density` and `rayleighH`. Haze stays the layer's.
  - n₀ in shader units = `Cl2Density(w, 0)` × radius in cm / 10²⁰.
  - `MetalKerrRenderer` splices `Halogen.metal` at the marker, as it does `Bodies.metal`.
  - Geometry is on for `world = 1` and off for `world = 0`, with no separate switch (the spec listed one). Ledger it
    as `Ruling: geometry follows the world type — the earth-like look must not change, and nothing needs a shaded-only
    halogen planet — cost if wrong: one more param later`.

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh` (all of it). Expected: new tests pass,
  goldens unchanged, `Mograph.AppTests` 3/3, Julia passes.

### Task 3: Anchored noise, the height field and the ray march (Halogen.metal, with a C# twin)

**Files:**
- Modify: `Mograph.Controls/Preview/Bodies/Halogen.metal`:
  - `pcg3d`, `gnoise` (gradient noise from integer cells);
  - `halHeightKm` (the height field);
  - `halAnchorFrame`, `halMarch`, `halNormal`;
  - probe kernels `halogen_height_probe` and `halogen_march_probe`.
- Create: `Mograph.Controls/Preview/Bodies/HalogenTerrain.cs`: the twin, plus `Anchor(...)`, which fills
  `GpuWorld.anchor`, `camRel` and `oct`.
- Modify: `Mograph.Controls/Preview/Relativity/MetalCompute.cs`: add `MetalCompute(params string[] resources)`,
  which concatenates the sources.
- Test: `Mograph.Tests/HalogenTerrainTests.cs`.

**Interfaces:**

Produces:
- Metal:
  - `float halHeightKm(device const World& W, float3 q, float3 dq, bool anchored, float fp)`:
    - q is the unit direction;
    - dq is the precise offset from the anchor direction (used when `anchored`);
    - fp is the footprint in planet radii.
  - `bool halMarch(device const World& W, float3 o, float3 d, float t0, float t1, bool anchored, float pix, thread float& t)`:
    - with `anchored`, o is relative to `W.anchor.xyz`;
    - d is unit, in object space (radii);
    - [t0, t1] is the shell chord.
  - `float3 halNormal(...)`: same inputs as `halHeightKm`, at the hit.
- C#:
  - `HalogenTerrain.HeightKm(HalogenWorld w, D3 q, double footprintRadii)`, in double;
  - `HalogenTerrain.Anchor(HalogenWorld w, D3 cameraObject) -> (Vector4 Anchor, Vector4 CamRel, GpuOctave[] Oct)`.

The algorithms (the signatures don't determine these):

- **Hash.** PCG3D (Jarzynski and Olano 2020):

  ```
  v = v*1664525u + 1013904223u;
  v.x += v.y*v.z; v.y += v.z*v.x; v.z += v.x*v.y;
  v ^= v >> 16u;
  v.x += v.y*v.z; v.y += v.z*v.x; v.z += v.x*v.y;
  ```

  - Gradients: `normalize(float3(h) / 2³² − .5)`.
  - Cells are `int3`. The seed is added to the cell as `int3(seed·7919, seed·104729, seed·1299709)`.

- **Octaves.**
  - Octave k's coordinate is `X_k = T^k · q · f0`, where T is the existing `lkTurn` (it scales by 2.03 per octave).
  - Octaves with f0·2.03^k > 1700 (wavelength under 2 km) are "anchored". The CPU, in double with `lkTurn`'s float
    entries, computes `A_k = T^k · qa · f0` for the anchor direction qa and stores `cell = floor(A_k)` and
    `frac = A_k − cell`.
  - The shader uses `x = frac + T^k·dq·f0`, then `cell + int3(floor(x))` and `fract(x)`.
  - Unanchored, it uses `floor` and `fract` of `T^k·q·f0` directly.
  - Anchored octaves are never domain-warped.
  - Footprint fade as in `lkFbm`: weight clamp(2 − f·fp·2.5, 0, 1).
  - Up to 24 anchored octaves; that is the finest, 1 m.

- **Precise offsets.** With a the anchor (|a| ≈ 1) and p = o + t·d relative to it:
  - r² − 1 = `anchor.w` + 2a·p + p·p;
  - alt = (r² − 1)/(r + 1);
  - dq = p/r − a·(2a·p + p·p)/((r + |a|)·r·|a|).

  The anchor is the camera's object position rounded to a 1/4096-radius grid, so it is exact in float. `anchor.w`
  and `camRel` are computed in double.

- **The height field (km)**, as structure. The recipe and its constants are the builder's, within the anti-goals:
  - provinces: low-frequency fBm, −2 to +4 km;
  - massifs: ridged multifractal, about 200 km scale, peaks to `PeakKm`;
  - rifts: canyons along domain-warped noise zero lines, depth to `RiftKm`, about 100 km wide;
  - strata: terraced walls in steps of 300–600 m;
  - detail: fBm down to the footprint.

  Bounds: −RiftKm − 1 ≤ h ≤ PeakKm + 1. The shell is [1 + (−RiftKm − 1)/R, 1 + (PeakKm + 1)/R].

- **The march.**
  - Step = max((alt − h)/L, pix·t·0.5).
  - L is the builder's slope bound. Raise it if the grazing test fails.
  - At most 512 steps. Then bisect 8 times on the sign change.
  - Detail is faded by the footprint at the current t.

- [ ] **Step 1: Write the failing tests.**
  - `GpuHeights_MatchTheTwin`: 1,000 random directions × (unanchored with fp = 1e-4; anchored with the anchor at
    each point and fp = 1e-8). |GPU − C#| < 0.5 m.
  - `AnchoredAndUnanchored_Agree_WhereBothAreExact`: at fp = 2e-4, the anchored and unanchored GPU heights agree
    within 1 m at 1,000 points within 50 km of an anchor.
  - `Heights_StayInTheirBounds`: 100,000 twin heights lie within [−RiftKm − 1, PeakKm + 1], and the highest of them
    is at least 0.8·PeakKm.
  - `NoRepeats_AtMetreScale`: the twin's height at 1 m spacing along 10 km has autocorrelation below 0.5 at every
    lag over 50 m. This shows the integer hash does not repeat.
  - `RaysHitTheTerrain_ToACentimetre`:
    - the camera at 10 km altitude, anchored;
    - a ray aimed at the twin's terrain point P (P = q(1 + h/R)) at 1 km and at 10 km range;
    - |hit − P| < 1 cm on the march probe.
  - `GrazingRays_HitWhereAFineMarchHits`: 10,000 rays from 10 km altitude within 3° of the horizon. The probe's
    hit/miss agrees with a 1 m fixed-step twin march on ≥ 99.9% of them, and hit distances agree within 1%.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenTerrainTests"`.
  Expected: the build fails, because the probe kernels and the twin are missing.

- [ ] **Step 3: Implement** the twin first, then the Metal side, with the same algorithm line for line.

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`. Expected: all pass, goldens unchanged.

### Task 4: Terrain geometry in the planet look, with the camera-relative frame

**Files:**
- Modify: `Mograph.Controls/Preview/Bodies/Bodies.metal`:
  - `looksSurfaceT`, `looksSurface` and `looksTransmit`: a halogen planet marches its terrain inside the shell;
  - `LookCtx` gets `bool first`, which is true on the camera's first ray step.
- Modify: `Mograph.Controls/Preview/Kerr.metal`: set `LC.first` on step 0.
- Modify: `Mograph.Controls/Preview/Bodies/HalogenPack.cs`: per frame, fill `anchor`, `camRel` and `oct` from
  `camera.Position` (double) through the planet's object transform.
  - Use `Matrix4x4.Invert` of `ObjectToWorld()`, with its entries widened to double.
  - Only when the camera is within 2 radii of the centre. Otherwise leave the octaves unanchored: zero `camRel`,
    `anchor.w = NaN` as the flag.
- Test: `Mograph.Tests/HalogenRenderTests.cs` (headless `FrameRenderer`, 640×360).

**Interfaces:**

Consumes:
- Task 3's `halMarch`, `halNormal` and `HalogenTerrain.Anchor`;
- Task 2's `World` buffer.

Produces:
- `looksSurfaceT` returns the terrain hit for halogen planets. The `which` and `t` semantics are unchanged.
- The rule for the first step: when `X.first`, o = `camRel.xyz`, anchored. Otherwise o = w2o·a − `anchor.xyz`
  (float), anchored only if `anchor.w` is not NaN.

- [ ] **Step 1: Write the failing tests.**
  - `Silhouettes`: a camera at 10 km looking at the horizon over a massif. A column of pixels across the massif's
    top goes from sky to ground at the row predicted from the twin's height along that line of sight, ±2 px.
  - `MovingThePlanetFarAway_ChangesNothing`: the halogen planet at the origin with the camera 2 km above a slope.
    Then the same with both moved by (1000, 0, 0). Frames agree within 2/255 on ≥ 99.9% of pixels. Without the
    anchor this fails, so run it once with anchoring forced off and record the failure in the ledger.
  - `CameraUnderground_GivesAFiniteFrame`: no NaN or Inf, and the call returns.
  - `FromThreeRadii_TheLimbIsWhereTheShellIs`: the disk's radius in pixels is within 1 px of the sphere of radius
    1 + mean height, and nothing is NaN.
  - `EarthLikePlanets_Unchanged`: the existing intro-look `c-skim.json` frame before and after, within 2/255.
    Capture the "before" in Step 2, from the current build.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenRenderTests"`.
  Expected: `Silhouettes`, `MovingThePlanetFarAway_ChangesNothing` and `FromThreeRadii…` fail, because there is no
  geometry yet. `EarthLikePlanets_Unchanged` passes before the change: it is a guard.

- [ ] **Step 3: Implement.**

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`. Expected: all pass, goldens unchanged. Then
  render a 1080p still from 10 km altitude for RHI-2043, with grey shading. Note its GPU time in the ledger.

### Task 5: Rock, frost and chlorine lakes

**Files:**
- Modify: `Bodies.metal`: in `planetGround`, a halogen branch with the albedo, frost and lake surface. The lake's
  intersection is the flat surface at the basin's level, tested before the terrain march's hit.
- Create: `Mograph.Controls/Preview/Bodies/HalogenLakes.cs`: `float[] Levels(HalogenWorld w, int width = 3600, int height = 1800)`.
  - The grid is longitude-latitude in object space: rows from the south pole up, z the pole axis, as
    `groundAlbedo`'s `q.z`.
  - Each cell holds the lake surface height in km, or NaN for no lake.
  - Priority-flood (Barnes, Lehman and Mulla 2014) on the twin's heights at a footprint of one cell, with longitude
    wrapping.
  - The SceneCompiler caches it by (world, seed).
- Test: `Mograph.Tests/HalogenLakesTests.cs`.

**Interfaces:**

Produces:
- `HalogenLakes.Levels`;
- `HalogenLakes.Fill(float[] heights, int w, int h, bool wrapX) -> float[]`: the pure priority-flood, tested on
  synthetic grids.

Liquid or frozen is decided in the shader: frozen where T(level) < 172.17 K.

Colours:
- Liquid Cl₂ is yellow-amber: its absorption follows σ(λ) per depth. Approximate it as e^(−depth·κ_c), with κ from
  the k-terms' first moment.
- Cl₂ frost is pale yellow.
- Rock comes from provinces and strata, dark basalt to pale dust.

The constants are the builder's, within the anti-goals.

- [ ] **Step 1: Write the failing tests.**
  - `Fill_Bowl_FillsToTheRim`: a 32×32 bowl with its rim at 5. Interior levels are 5. Cells at or above the rim
    hold NaN.
  - `Fill_TwoBasins_DifferentLevels`.
  - `Fill_SpillChain`: a high basin spills into a low one. Each gets its own spill height.
  - `Fill_WrapsInLongitude`.
  - `Levels_AreFlatWithinABasin`: on the real world, the cells of one connected lake share one level.
  - `NoLiquidAboveTheFrostLine`: every level above `FrostLineKm` renders as frost. Check through the GPU
    `halogen_height_probe` extended with a lake-state output.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenLakesTests"`.
  Expected: the build fails.

- [ ] **Step 3: Implement.**

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`. Expected: all pass. Then a 1080p still
  looking down into a rift lake, with plain air (Task 6 not yet done).

### Task 6: Air with chlorine (the correlated-k ratio rule)

**Files:**
- Modify: `Halogen.metal`:
  - `halCl2Density(W, altKm)`: in 10²⁰ cm⁻² per radius;
  - `halCl2Column(W, altKm, mu)`: to space, Chapman with the local Cl₂ scale height; +∞ when the ground is in the
    way;
  - `halCl2T(W, N, tauR, table)`: float3, Σ w·e^(−kN − r·tauR), table 0 rgb-flat, 1 xyz-flat, 2 xyz-rayleigh
    (ledger Ruling K: O₂ Rayleigh extinction rides on the k-terms);
  - `halCl2Light(W, src, N, tauR, rayleigh)`: float3, the linear-sRGB source colour carried to XYZ, × the XYZ table's
    transmittance of (N, tauR), and back to linear sRGB (MographLook's `xyz_to_srgb` matrix and its inverse); signed;
  - probe `halogen_air_probe`.
- Modify: `Bodies.metal`:
  - `airScatter` takes `thread float& Ncl`, the Cl₂ column from the camera so far;
  - `looksVolume` and `looksSurface` apply the rule below.
- Modify: `Kerr.metal`: a ray-level `float Ncl = 0` passed through `drawPiece`.
- Test: `Mograph.Tests/HalogenAirTests.cs`.

**Interfaces:**

Consumes: Task 1's k-terms and Task 2's `kt`.

The rule (algorithm; ledger Rulings G and K), with T_f the rgb-flat table:
- Ray state through halogen air: the cumulative Cl₂ column Ncl and Rayleigh optical depth at 550 nm τR (O₂ and Cl₂
  molecules both, ledger Ruling R) from the
  camera. Haze is grey here (dust), so exp(−τ_M) stays an ordinary factor of `Tc` and of the star side.
- `Tc` keeps T_f(Ncl, τR) folded in by telescoping: each piece multiplies `Tc` by
  T_f(Ncl_after, τR_after)/T_f(Ncl_before, τR_before). The per-RGB O₂ Rayleigh extinction is not applied separately.
- At a sample with camera-side (Ncl, τR) and star-side (Ns, τRs), with src the source colour as the renderer has it
  (β_R ⊙ star for Rayleigh, β_M ⊙ star for Mie):
  - Rayleigh in-scatter is `Tc ⊙ halCl2Light(src, Ncl + Ns, τR + τRs, rayleigh) / T_f(Ncl, τR)`;
  - Mie in-scatter is `Tc ⊙ halCl2Light(src, Ncl + Ns, τR + τRs, flat) / T_f(Ncl, τR)`.
- Ground light uses the flat XYZ form with Ns at the ground point.
- Guard the division: where T_f(Ncl) < 1e-30 in a channel, the contribution in that channel is 0, and the
  telescoping update sets that channel of `Tc` to 0 (no 0/0). The scaling by Tc/T_f comes after the XYZ step.
- The multiple-scatter glow uses the horizontal star-side column while μS ≥ −0.15 (ledger Ruling O).
- The air piece's in-scatter keeps its sign through its sum and is clamped at ≥ 0 per channel when it is added to
  the pixel. Julia's `inscatter_cl2!` (Task 1) is the twin of this rule.

- [ ] **Step 1: Write the failing tests.**
  - `Density_MatchesTheTwin`: the probe density at 0, 12 and 25 km equals `HalogenAir.Cl2Density` × the unit
    factor, to 1e-4.
  - `VerticalColumn_MatchesJulia`: the column from datum to space equals Julia's numerical column (a number copied
    in), within 3%.
  - `Transmittance_IsTheKTermSum`: `halCl2T` for each table at N = 0, 1, 10⁴ equals C#'s sum; `halCl2Light` of a
    test colour equals C#'s matrix form to 1e-5.
  - `StarBelowHorizon_ColumnIsInfinite_TransmittanceZero`.
  - `LowlandsAreOrange_SummitsYellowGreen`: render the sky at datum and at 26 km, looking at the zenith with the star
    20° up.
    - At datum: G/R < 0.35 and B/R < 0.02.
    - At 26 km: G/R larger than at datum by at least a factor of 2.

    These thresholds come from Task 1's spectral sky. Record the Julia numbers in the test.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenAirTests"`.
  Expected: the build fails, because the probe is missing.

- [ ] **Step 3: Implement.**

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`. Expected: all pass, goldens unchanged.
  Then 1080p stills at datum level, at 10 km and above the peaks, attached to RHI-2043.

### Task 7: Dust and chlorine-ice storms

**Files:**
- Modify: `Halogen.metal`: `halStorm(W, float3 q, float altKm, float time, float fp) -> float2`. It returns the
  dust and ice extinction per km, built from warped 3D noise in storm cells. Cover is `StormCover`; the tops are
  ±15% around `StormTopKm`; the cells drift.
- Modify: `Bodies.metal`: `airScatter` adds the storm's extinction and single scattering.
  - Henyey–Greenstein phase: g = 0.7 for dust, g = 0.85 for ice.
  - Albedo: dust 0.85 × rock colour; ice from the frost colour.
  - Lit with the same Cl₂ rule.
  - Shadowed by terrain with one coarse march toward the star per sample, at most 32 steps.
  - The step count inside storm layers is raised to sample them at ≤ 0.5 km.
- Test: `Mograph.Tests/HalogenStormTests.cs`.

- [ ] **Step 1: Write the failing tests.**
  - `NoStormAboveItsTop`: the probe density is 0 above StormTopKm × 1.15 + 1 at 10,000 random points.
  - `CoverIsTheParameter`: the fraction of columns with optical depth > 1 is StormCover ± 0.1, at 0.3 and 0.6.
  - `StormsDrift_WithTime`: the same point at t and t + 60 s differs. At t + 0 the result is identical.
  - `FrameTime_Bounded`: a 1080p frame at 10 km altitude with storms takes ≤ 4× its storm-free time.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenStormTests"`.
  Expected: the build fails, because `halStorm` and its probe are missing.

- [ ] **Step 3: Implement.**

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`. Then a 1080p still of a storm front for
  RHI-2043.

### Task 8: The low-pass camera path

**Files:**
- Create: `Mograph.Controls/Preview/Bodies/HalogenFlight.cs`.
- Test: `Mograph.Tests/HalogenFlightTests.cs`.

**Interfaces:**

Consumes: `HalogenTerrain.HeightKm`.

Produces: `HalogenFlight.Plan(HalogenWorld w, IReadOnlyList<(double LatDeg, double LonDeg)> route, double cruiseKm, double clearanceKm, double seconds, double sampleHz) -> FlightPath`.
- `FlightPath` holds the samples (t, object-space position as `D3`, the forward and up unit `D3`).
- `ToCameraCurves(MeshLayer planet, double fovDeg)` produces `cam.x/y/z/yaw/pitch/roll/fov` curves in
  `kerr-camera/2` form.

Algorithm:
- A spline along the route at cruise altitude (above datum).
- Where the terrain plus clearance rises above it, lift the path and steer laterally around peaks: minimise lift
  plus lateral offset on a 1 km grid of the twin's terrain, at a footprint of 200 m.
- Smooth with a 3-second window.
- Bank into turns: roll = atan(v²κ/g_eff), capped at 30°.

- [ ] **Step 1: Write the failing tests.**
  - `ClearanceHolds`: dense samples at 20 Hz along a planned 60 s route across a massif. All are ≥ clearance above
    the twin's terrain, including within 2 km either side of the path.
  - `Smooth`: speed varies by ≤ 5%. Acceleration ≤ 3 g_eff.
  - `WeavesRatherThanClimbs`: on a route through a pass, the path's top stays below the peaks' heights.
  - `Curves_RoundTrip`: the curves fed to `SceneAnimation` reproduce the sampled positions to 1 m.

- [ ] **Step 2: Run the tests and watch them fail.** Run: `contract.sh "FullyQualifiedName~HalogenFlightTests"`.
  Expected: the build fails, because `HalogenFlight` is missing.

- [ ] **Step 3: Implement.**

- [ ] **Step 4: Run the tests and watch them pass.** Run: `contract.sh`.

### Task 9: The opening project, stills and the issue

**Files:**
- Modify: `/Users/john/Movies/Mograph/gargantua/make_projects.py`: `open.json` now builds the halogen planet.
  - The planet is at rest at the origin of its own project, `world = 1`, with the Task 2 defaults.
  - The red dwarf is low over the horizon at the pass's end.
  - The camera curves come from `HalogenFlight`, through a small `mograph project` command, or from C# in a test
    helper that writes the curves. Choose whichever the CLI supports. Ledger it.

Steps:
- [ ] Draft the route over a massif, past a rift with a lake, cresting a ridge toward the star.
- [ ] Render 640×360 preview frames every 2 s. Check them, and fix anything the anti-goals rule out.
- [ ] Render 1080p stills at four moments, plus a 1080p preview film if each frame takes under 10 s.
- [ ] Attach the stills and the film to RHI-2043 and move it to In Review.
- [ ] Record the 4K and 8K frame times for RHI-2045's schedule.
