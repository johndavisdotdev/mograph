# Keystone: phantom-pulse craft (asset report)

Blender 5.3 · Cycles on the CPU only (device CPU, compute device NONE, OIDN on the CPU) · 1 unit = 1 m · 24 fps.
Everything is built from the scripts in `build/`, so nothing is hand-modelled. A full rebuild takes about 1.6 s.

## Files

| Path | What |
|---|---|
| `keystone.blend` | Built scene: model, rig, 4 actions, lights, cameras, world, compositor |
| `keystone.glb` | Rig + 43 rigid-skinned meshes + 4 sampled clips, with simple PBR materials (17 MB) |
| `keystone_channels.json` | `charge/burn/pulse/rcs/heat/shell` sampled at 30 fps per clip, plus event times |
| `renders/keystone-hero.png` | Three-quarter front, KS_idle frame 0, petals closed |
| `renders/keystone-brace.png` | KS_brace_charge_pulse frame 100 (4.17 s): steady burn, petals open, coil and plates charged |
| `renders/keystone-pulse.png` | Frame 110 (4.58 s): flash decaying, lensing shell expanding |
| `renders/keystone-escape.png` | KS_escape_burn frame 72: arms folded aft, full burn |
| `renders/keystone-detail.png` | Close-up: wrist pod with a hot niobium bell plus the iridescent Casimir stack (static pose override, see below) |
| `renders/keystone-rig.png` | Solid viewport, Pose mode, bones coloured by collection, FX hidden |
| `renders/keystone-brace.mp4` | Brace action, 144 frames (6 s), 960×540, 24 fps, H.264 yuv420p, CRF 16; PNG frames in `renders/frames_brace/` |
| `build/build_all.py` | Stage runner: reset → materials → model → rig → actions → scene |
| `build/rebuild_save.py` | Full rebuild, then save `keystone.blend` |
| `build/ks_lib.py` | Layout constants, `Part` mesh builder (lathe/tube/torus/grid…), skin helpers |
| `build/ks_materials.py` | All shaders (procedural, `rest`-attribute based) and FX volumes |
| `build/ks_model.py` | Spine, details, emitter, petals, radiators, collar, arms, pistons, engine, FX meshes |
| `build/ks_rig.py` | Armature, limits, piston trackers, join + rigid skin, 51 drivers, craft lights |
| `build/ks_actions.py` | The four actions and `EVENTS` |
| `build/ks_scene.py` | World, key light, cameras, render settings, compositor bloom |
| `build/ks_pose.py` | Freezes an action frame as a static pose plus overrides (detail still) |
| `build/render_still.py` | Background still/sequence renderer driven by a JSON argument |
| `build/render_finals.sh`, `build/render_mp4.sh` | Final stills, brace MP4 |
| `build/ks_export.py` | glb + channels JSON export, then re-import verification |

Run in a terminal; nothing touches the GPU:
```
blender -b keystone.blend -P build/ks_export.py      # glb + json + verification report
build/render_finals.sh ; build/render_mp4.sh
```

## Design notes

- **Spine**: a hexagonal prism 1.6 m across the corners and 7 m long, in seven bays (aft → fore):
  - paint, paint, gold MLI, exposed carbon truss (X-braces, tank, pumps, harnesses), gold MLI, paint, MLI.
  - MLI is a displaced crinkle grid with a warped Voronoi ridge shader, tape seams and tie points.
  - Details: RCS quads fore (y 3.1) and aft (y −3.05), two star trackers with black baffles, phased-array tiles on three faces, sun sensors, beacon, grapple fixture.
  - Stencils: "KS-0417" plus the invented swarm glyph (twice), "SWARM LOT 3 · UNIT 0417 · DO NOT GRAPPLE HERE", RCS-F3 / RCS-A1 / STR-2, and arm numbers A1–A4. No real brands.
- **Emitter** (fore):
  - 12 parallel Casimir plates, radius 0.60 → 0.46 m at a 43 mm pitch, mirror-metal with a thin-film coating (330 ± 170 nm, IOR 1.7). When charged they glow in interference colours, and the rim faces brighten with charge and pulse.
  - Superconducting torus coil (R 0.78 m) with a dark blue-grey jacket. A 34° gap exposes copper windings, flanges, bands and a bore glow ring.
  - Six ogive petals hinge at R 1.0 m (0° closed iris → ~110° open flower). Outer skin is a white ceramic tile grid; the inner skin is a black high-emissivity hex pattern that warms as blackbody with `heat`.
- **Radiators**: two three-segment wings (~15 m tip to tip) with 18 coolant-pipe ribs per face, headers and hinges. Blackbody temperature is 300 K + heat·(400–500 K), so at full heat the pipes reach ~800 K: a dull red.
- **Engine**: a magnetic-nozzle fusion drive.
  - Parts: tungsten shield, gimballed reaction chamber, five coil bands, three superconducting nozzle rings and tension struts.
  - Heat tint on the tungsten, niobium and steel is a thin-film oxide driven by a per-vertex `tint` attribute (straw → blue).
  - Plume: a Cycles emission-only volume in engine-gimbal space. A white-hot core fades into a pink-violet Balmer halo; length 1.5 → 26 m with `burn`, and a smooth end fade. No shock diamonds.
- **Arms**: four arms on a rotating collar at y −2.0, at 45/135/225/315°.
  - Chain: shoulder (yaw/pitch) → upper strut 2.5 m → elbow → forearm 2.0 m → two-axis wrist → plasma pod with a niobium bell that glows orange with burn and heat.
  - Shoulder and elbow have visible hydraulic pistons (cylinder and rod bones, damped-tracking each other), plus cable bundles and service loops.
- **Wear**: procedural grime, scuffs and pitting on all paints (`KS_Wear` group, on the `rest` attribute so it stays glued under deformation), plus heat tint near the nozzles.
- **Look**:
  - Lighting: one sun at 3200 K (blackbody), 0.6° disc, no fill. Other light comes only from the craft: plume, pod, emitter and flash point lights, constrained to bones, render-only.
  - Sky: black, with sparse stars visible only to camera and glossy rays.
  - Grading: AgX, no look. Light compositor bloom (threshold 3) so only the plume core and flash glow.

## Rig (`KS_Rig`, 44 bones)

- **Required bones** (28): root, body, collar; shoulder_i, upper_i, forearm_i, wrist_i (i = 1..4); petal_1..6, rad_L, rad_R, engine_gimbal.
- **Added piston bones** (16): sh_cyl_i, sh_rod_i, el_cyl_i, el_rod_i.
- **Skinning**: every mesh part is joined per bone into `KS_<bone>`, with exactly one vertex group (its bone, weight 1.0) and an Armature modifier. It is parented to the rig *object* only; no bone parenting anywhere. FX meshes are skinned the same way.
- **Rotation limits** (local, degrees; Limit Rotation plus locked axes):

| Bone | X | Y | Z |
|---|---|---|---|
| shoulder_i | −60..80 (+ = swing aft) | locked | ±35 |
| upper_i | locked | ±90 (twist) | locked |
| forearm_i | −10..135 (elbow) | locked | locked |
| wrist_i | ±100 | locked | ±45 |
| petal_k | 0..115 (+ = open) | locked | locked |
| rad_L / rad_R | locked | ±30 (feather) | −30..60 (fold) |
| engine_gimbal | ±8 | locked | ±8 |
| collar | locked | ±180 (roll) | locked |

- **Custom properties** (0..1, on the rig object). Each drives material Value nodes `drv_<prop>`, light energies and FX scale through 51 drivers in total.

| Property | Drives |
|---|---|
| `charge` | Coil glow, plate interference glow and rim, copper windings, emitter light |
| `burn` | Main plume density and length, pod plumes, niobium bell and throat blackbody, plume and pod lights |
| `pulse` | Pulse flash volume and flash light (~0.1 s spike) |
| `rcs` | RCS puff cones |
| `heat` | Radiator and petal-inner blackbody, bell residual heat |
| `shell` (extra) | Expansion of the pulse wavefront shell, 0 → 46 m radius (a refracting thin lens with a faint violet rim) |

## Actions (24 fps, fake user, keyed on bones and properties)

| Action | Frames | Timing |
|---|---|---|
| KS_idle | 0–96 (4 s, cyclic) | Sinusoidal arm trims, radiator feather, collar roll, gimbal wander. RCS bursts at 0.42, 1.67, 2.58, 3.5 s |
| KS_brace_charge_pulse | 0–144 (6 s) | 0–1 s arms swing pods aft into the brace pose. 1.0 s ignition. 1.5 s steady burn (0.9). Petals open by 2.5 s. Charge ramps 0.05 → 1.0 and heat 0.2 → 0.96 by 4.5 s. **4.5 s pulse** (flash ≤ 0.1 s, body recoil jolt at 4.56 s, shell expanding 4.5–5.5 s). 4.6–4.72 s burn cut. Petals closed 5.8 s. Arms relaxed 6.0 s |
| KS_escape_burn | 0–96 (4 s) | 0.25 s ignition. 0.5 s full burn (1.0, 26 m plume). Arms folded aft by 0.75 s. Radiators feathered back |
| KS_flameout | 0–48 (2 s) | 0–0.95 s plume sputters out (burn flicker → 0). Arms go limp with overshoot from 0.35 s. Petals drift ~14°. Root starts a slow tumble (6t², 1.5t², 3t² degrees) and drift |

`keystone_channels.json` holds the same timings under `clips.<name>.events`.

## glTF and verification

- **Export settings**:
  - ACTIONS mode, forced sampling every frame, skins, all bones (`export_def_bones=False`), slide-to-zero, Y-up.
  - Selection: the rig plus the 43 `KS_Model` meshes. FX volumes and lights are excluded.
  - Procedural shaders are swapped for flat PBR values (each material's `ks_gltf` dict) during export only.
- **Re-import into an empty file** (`ks_export.py` prints `KS_EXPORT_REPORT`):
  - 1 armature, **44 joints**, 4 clips (KS_idle 0–96, KS_brace_charge_pulse 0–144, KS_escape_burn 0–96, KS_flameout 0–48), each with 440 bone F-curves.
  - Moving bones per clip: 32, 36, 31 and 38; piston bones animate in all four clips.
  - **43/43 meshes skinned**, each weighted 1.0 to exactly one joint. None are bone-parented. The extra "Icosphere" is the importer's bone-shape helper.
- **For the film engine** (GltfReader.cs keeps only joint TRS channels): the material, FX and light behaviour lives in the five rig properties. Feed them from `keystone_channels.json`.

## Render times (M5 Max, 18 CPU threads, Cycles CPU, 384 spp adaptive 0.012, OIDN CPU, 1920×1080)

| Still | Seconds |
|---|---|
| hero | 25.7 |
| brace | 148.0 |
| pulse | 196.5 (final; earlier pass 77.8) |
| escape | 208.2 |
| detail | 74.2 |
| brace.mp4 (144 frames, 960×540, 128 spp) | 1495 (≈10–22 s/frame) + 150 s to re-render flash frames 106–111; encode < 5 s |

Some of these ran while other work shared the CPU, so treat them as upper bounds.

## Known deviations and concerns

- **Arm span**: with braced arms the pod-tip span is ~12–14 m, not 16 m. Radiators span ~15 m. A longer reach needs `L_UP`/`L_FA` in `ks_lib.py` increased.
- **Radiator stowage**: folding the radiators fully forward would collide with the spine without a hinge standoff. Fold limits are −30..60°; the actions stay well inside that range.
- **Lights**: craft lights follow bones through Child Of constraints. They are render-only and not exported.
- **FX export**: FX volumes (plumes, flash, RCS puffs, shell) are skinned but not exported, because the engine cannot render Cycles volumes. Rebuild them in the engine from the channels JSON.
- **Additions beyond the brief**: the `shell` property and 16 piston bones.
- **Detail still pose**: `keystone-detail.png` uses a static pose override (arm 1 raised beside the emitter, burn 0.45) applied by `ks_pose.py` at render time. The actions are unchanged.
- **Pulse wavefront**: a stylised thin refracting lens (backface-inverted IOR so no total internal reflection), not a physical strain field.

## Rendering on another machine

The folder is self-contained: no external textures or linked libraries, and every script finds the asset from its own location (override with `KEYSTONE_ROOT`). Needs Blender 5.3+; ffmpeg only for `render_mp4.sh`.

```bash
cd films/gargantua/assets/keystone
# Blender is taken from $BLENDER, else `blender` on PATH, else the macOS app path.
export BLENDER=/path/to/blender
# Cycles device: CPU (default) or METAL / CUDA / OPTIX / HIP / ONEAPI. It fails loudly if that device is missing.
export KS_DEVICE=OPTIX
build/render_finals.sh            # five 1080p stills -> renders/
build/render_mp4.sh               # 6 s brace clip -> renders/keystone-brace.mp4
# One frame or a range, any action/camera (see render_still.py for the JSON keys):
$BLENDER -b keystone.blend -P build/render_still.py -- \
  '{"action":"KS_brace_charge_pulse","frame":100,"camera":"CAM_brace","out":"//renders/brace.png"}'
# Rebuild keystone.blend from source, then re-export the glb and channels:
$BLENDER -b -P build/rebuild_save.py
$BLENDER -b keystone.blend -P build/ks_export.py
```

`renders/` is git-ignored; the source of truth is `build/`, with `keystone.blend` and `keystone.glb` committed as built outputs.
