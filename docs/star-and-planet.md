# Star and planet looks

Two layer kinds draw a mesh as a red dwarf or as a rocky planet with air. A look is attached to a mesh layer. The mesh
is normally `primitive:sphere`, with Motion Free and Mass > 0. The look is drawn as the exact sphere about the mesh's
origin that holds the mesh. It is placed with the mesh's motion history, so it is wherever the simulation put the mesh
when the light left it. It turns with the mesh and is lensed like everything else. The mesh's triangles are hidden;
its mass and motion stay.

The physics lives in Julia (`julia/MographLook`), and so do its tests. Julia writes
`Mograph.Controls/Preview/Bodies/look-tables.txt`. C# reads that table (`LookTables.cs`) and packs it for the GPU
(`BodyLooks.cs`). Per-pixel shading is in `Mograph.Controls/Preview/Bodies/Bodies.metal`, which is spliced into
Kerr.metal.

## Project JSON

```json
{ "id": "starmesh", "kind": "mesh", "path": "primitive:sphere", "motion": "keyframed", "params": { "scale": 30, "mass": 0.01 } },
{ "id": "planetmesh", "kind": "mesh", "path": "primitive:sphere", "motion": "free",
  "params": { "scale": 8, "mass": 1e-5, "tx": 1500, "vy": 0.0258, "rx": 98, "rz": 80 } },
{ "id": "star", "kind": "star", "target": "starmesh", "params": { "temperature": 3100, "brightness": 3000 } },
{ "id": "planet", "kind": "planet", "target": "planetmesh", "params": { "radiusKm": 6371, "clouds": 0.5 } }
```

`target` is the mesh layer's id. Parameters that are left out take their defaults. Projects without these kinds load
and render exactly as before.

In the app, select a sphere mesh and choose Gravity > "Star surface on the selected mesh" or "Planet surface and air
on the selected mesh". The inspector lets you change the target mesh.

## Star (`kind: "star"`)

| param | default | meaning |
|---|---|---|
| temperature | 3100 K | Effective temperature. Colour, limb darkening and the light it casts all follow from it. |
| brightness | 400 | Mean disk radiance as a luminance. It scales the whole star, including the light it casts and the flare. |
| limb | 1 | Multiplies the grey-atmosphere limb darkening (see below). |
| radiusKm | 150000 | Physical radius. It sets the scale of the granules and the chromosphere. |
| granuleContrast, granuleSize, evolution | 70 K, 300 km, 1 | Convection cells (Voronoi). The pattern is a temperature change, turned into brightness with Planck's law per channel. |
| spots, spotContrast, faculae | 0.08, 500 K, 1 | Coverage, umbral cooling and the bright facular rings around spots (visible toward the limb). |
| chromosphere, chromosphereKm, corona | 1, 2000 km, 1 | The Hα rim with spicules, and the faint corona (falls off as r⁻⁵, with streamers). |
| flare | 1 | Lens flare: glare, a six-blade starburst and iris ghosts. 0 turns it off. |

The star is also the scene's light. It is one spherical area light (with shadows) at the mesh's simulated position,
coloured with the disk's mean radiance. While any star look is present, the default headlight is off.

## Planet (`kind: "planet"`)

| param | default | meaning |
|---|---|---|
| radiusKm | 6371 | Physical radius. All air heights are scaled from it. |
| ocean, relief, ice, vegetation | 0.6, 6 km, 0.5, 0.5 | Sea fraction, mountain height, polar caps and snow, dark plant cover. |
| atmosphereKm, density | 100 km, 1 | Top of the air, and the column density relative to Earth (0 height means no air). |
| rayleighH, haze, hazeH, hazeG | 8 km, 1, 1.2 km, 0.8 | Molecular scale height; aerosol amount, scale height and anisotropy. |
| ozone, multiScatter | 1, 1 | Chappuis-band ozone; the approximate multiple-scattering term. |
| clouds, cloudKm, cloudOpacity | 0.5, 4 km, 1 | Cover, deck height and thickness. |
| nightGlow | 2e-4 | Airglow and starlight on the night side, as a fraction of the day's light. |

The planet is lit by the first star look in the stack. That star gives the direction (from both bodies' simulated
positions), the irradiance (mean radiance × π (r/d)²) and the star's angular size (the edge of the disk is soft as it
sets).

## Models and coefficients

### Star colour

The star's colour is Planck's law seen through the CIE 1931 2° observer (the Wyman, Sloan and Shirley 2013 fit), in
linear sRGB with a D65 white.

### Limb darkening

Limb darkening comes from a grey (Eddington) atmosphere, T⁴(τ) = ¾ Teff⁴ (τ + ⅔), with I(μ) = ∫ B(T(μ s)) e⁻ˢ ds. This
is fitted per channel to the quadratic law with μ-weighted least squares.

At 3100 K the coefficients are:

| channel | a | b |
|---|---|---|
| R | 1.072 | −0.199 |
| G | 1.274 | −0.353 |
| B | 1.634 | −0.663 |

That puts the V-band limb at about 0.10 of the centre. At 5772 K it is about 0.33, close to the Sun's.

A grey atmosphere darkens an M dwarf's limb somewhat more than non-grey PHOENIX models do (Claret, Hauschildt and
Witte 2012, A&A 546, A14). Set `limb` below 1 to match them.

### Starlight spectrum

The star's light is the grey atmosphere's emergent flux spectrum, which is slightly bluer than a pure Planck spectrum.

### Air coefficients

The air uses Bruneton's Earth values, extended across the spectrum:

- **Rayleigh:** 13.558e-6 m⁻¹ at 550 nm, scaling as λ⁻⁴, scale height 8 km.
- **Mie:** 3.996e-6 m⁻¹ at 550 nm, Ångström exponent 0.8, single-scattering albedo 0.9, scale height 1.2 km,
  Cornette–Shanks phase with g = 0.8.
- **Ozone:** 2.3e-6 m⁻¹ peak near 590 nm, in a layer 25 ± 15 km up.

The shader works in three bands. Each band's coefficient is weighted by the star's own spectrum,
β_c = RGB_c[S β] / RGB_c[S], so a red dwarf's sky comes from scattering a red dwarf's light.

At 3100 K, per metre at the ground:

| coefficient | R | G | B |
|---|---|---|---|
| Rayleigh | 7.6e-6 | 14.2e-6 | 34.6e-6 |
| Mie (scattering) | 3.6e-6 | 4.0e-6 | 4.9e-6 |

### Optical depth and scattering

Optical depth toward the star uses the Chapman function, √(πx/2) erfcx(√(x/2) μ). Below the horizon it uses the
identity 2Ch(x₀, 0) e^(x−x₀) − Ch(x, −μ). This is within 0.5 % of direct integration.

Along the view ray, single scattering is integrated with 2 × 14 samples, crowded toward the point of closest approach.
A rough multiple-scattering source term is added. The view ray is split where it crosses the cloud deck.

Julia's tests check that this three-band model agrees with a 95-wavelength reference. Hue ratios agree within 15 % and
luminance within 25 %.

### Lens flare

The flare is added in HDR before tone mapping. It is scaled by the star's irradiance on the lens and by how much of
the star's disk can be seen past each planet. That visibility uses 13 points on the disk; each point is blocked by the
planet's ground or reddened through its air.

- **Glare:** a narrow halo, the veiling glare of the glass, and a faint wide skirt. Each integrates to a fixed fraction
  of the irradiance.
- **Starburst:** six spikes from a six-blade iris. Their reach scales with wavelength, so red spikes are longer.
- **Ghosts:** seven iris ghosts along the line through the frame centre. They are vignetted, and they fade as the
  star leaves the frame. Each one is made less perfect:
  - Lateral colour: R, G and B are imaged slightly apart along the axis and at slightly different sizes. The offset
    grows with distance from the centre but is capped at about 0.3 of the ghost's radius, so it reads as a fringe.
  - Soft edges, and per-ghost shape (hexagon to round) and rotation.
  - The rim is brighter on the side toward the star.
  - Coating tints vary between magenta, green and amber.
  - The larger ghosts have a mottled coating and dust texture.
  - A small fixed offset from the line, the same in every frame.

## Regenerating the tables and running the tests

```
julia --project=julia/MographLook -e 'using Pkg; Pkg.test()'           # the physics (129 checks)
julia -t auto --project=julia/MographLook julia/MographLook/gen.jl     # rewrites look-tables.txt (about 20 s)
dotnet test Mograph.Tests --filter "FullyQualifiedName~BodyLook|FullyQualifiedName~LookTables|FullyQualifiedName~BodyShader"
```

## Rendering options added for this work

- `--capture out.png --final --size WxH [--supersample N]` renders a still at a given size. With `--supersample`, it
  renders N times as large and scales the picture down.
- `--render-film out.mp4 --size WxH --supersample N` does the same for every frame of a film; ffmpeg scales the
  frames down with Lanczos.
- Exposure is clamped to ±4 by the app's slider. For a close-up of the star, lower the star's `brightness` instead.

## Limits

- The offline bake (`--bake-offline`, `SceneBake`) does not carry looks yet.
- Looks are spheres. A non-spherical mesh is drawn as its bounding sphere about its origin.
- Only the first star lights the planets. The air's bands are weighted for that star's temperature.
- Clouds are one deck, shaded as a thin layer; there is no volumetric cloud structure.
- There is one sample per pixel, so use `--supersample` for clean edges. A few dark speckles can remain on cloud
  edges.
