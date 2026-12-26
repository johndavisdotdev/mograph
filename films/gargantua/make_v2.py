#!/usr/bin/env python3
"""Gargantua, take two (RHI-2045): the v2 project — the world, the hole's route, the aim loop, the timeline, and the
six cameras: `orbit`, `surface` and `trip` (part 1), `hole`, `wide` and `swarm` (part 2). Writes gargantua-v2.json and
paths.json next to this script.

    python3 -I films/gargantua/make_v2.py --mograph "$ART/bin/Mograph.Cli/debug/mograph.dll" [--reuse-paths]

--reuse-paths reads the paths.json already written instead of running `mograph paths` (the world of stage 1 is
deterministic, so it is the same run as long as nothing before the camera stage changed).

Three stages:
  1. World: the layers, the wormhole, the hole and the collapse keys, and the predicted timeline.
  2. Paths and aim: `mograph paths` traces planetbody, starbody and bh; the star's start is moved by minus the miss
     (the hole–star closest approach, extrapolated in a straight line from where they are first 10 star radii apart)
     until the miss is under 0.02 star radii, or 5 runs.
  3. Cameras: exit, pass and star measured from paths.json, end = star + 60, the cameras, the exposure placeholders,
     the star placeholder keys and the full timeline.

Started from /Users/john/Movies/Mograph/gargantua/full/make_full.py (the first film). What changed:

THE PORT. numpy is gone (python3 -I, standard library only): small vector helpers on tuples, the centripetal
Catmull–Rom, interpolation by bisect (np.interp's clamping), and unwrap.

KEPT. The units (1 unit = 847.5 km, c = 353.737 units/s); the planet, star and mouth layers and the hole layer and its
disk; WAYPOINTS; ground_speed; altitude; PITCH_KEYS; LOOK_AHEAD_KM; S_DEPART = 248 km (the split); the trip's
PHI_MAX = atanh(0.74), RAMP = 2.5 s and HOLD = 1.5 s (trip_profile); the collapse values (R_MID, R_END, LEN_MID,
LEN_END), the ripple, and the throat spin 0.6.

CHANGED.
- The bodies are free (G10, controller). planetbody is "motion": "free", at rest. starbody is "motion": "free" with
  velocity -41.2 km/s · v̂ (-0.04861 units/s), v̂ = nrm(ẑ × ŝ): in the planet's starting rest frame the star moves at the
  orbital speed. The hole kicks both, through the engine's own dynamics.
- The route (John, 04:28): mouth B lies beyond the planet from the star. The axis is the line from B through the
  star's position at `star`; the planet sits PASS_MKM off it, 3300 units from B. The axis's sideways direction round
  the star line is taken in 5° steps, the one that puts B highest above the departure point's horizon (at least +3°).
  The old rule (the path at least 10 Mkm from the star) is gone: the hole goes through the star.
- The star after the hole (placeholder): layer.star.brightness goes to 0 and layer.star.radiusKm to its 10 000 km floor,
  linearly over [star, star + 1 s]. Plan 2 replaces this with the tearing and the re-formed disk.
- The hole is on the axis: hole0_f = (-MOUTH_X - MOUTH_R/2 - V_HOLE·(T_enter - delay), 0, 0) in the finale frame, so it
  reaches A's mid-throat sphere (L = 0 then: the ball's surface) at T_enter and comes out along the axis. delay
  (conformal_delay, ≈ 0.24 s) is what the mouths' stretch of space (S = 1 + b²/4ρ²) costs the hole on its run in: without
  it the hole crossed 0.23 s after T_enter.
- The mouths' spin axis (their z) lies along the hole's axis (mouth rotate = Q·Ry(90°)). With z across the axis, as in
  the first film, the throat's frame dragging swung the on-axis hole 30 units sideways in its last 100 units, into A's
  side, and it came out of B going back towards A.
- The trip turns away from the star and comes to rest. It leaves the low pass at S_DEPART; its look turns from the
  star to B over TRIP_TURN; it flies a quadratic Bézier from the departure point, control point TRIP_CLIMB planet radii
  above it, to TRIP_REST_F (finale frame), with trip_profile's speed (rapidity up to PHI_MAX and back to 0) over the
  Bézier's arc length. The old drift and blend are gone. The rest point's lateral (2.0, 0.9)·S_F puts the hole's
  path about 19 M from the camera.
- The calm: CALM = 30 s (controller's Ruling CL: the Keystone swarm, G15) and SLIDE = 2 s, so T_enter = arrive + 32.
- The collapse keys keep the first film's offsets from the hole's entry: start T_enter + 0.76, waist T_enter + 2.06
  (radius R_MID, length LEN_MID), pinch T_enter + 2.36 (R_END, LEN_END).
- Exit, star, end: exit is the first paths.json sample at or after the hole's crossing that lies outside B's ball and
  nearer B than A; star is the aim stage's closest approach; end = star + 60.
- Keys: KEY_RATE = 30 Hz, linear; a curve that holds still gets only its end keys.
- The cameras (orbit, surface, trip): offsets in planetbody's rest frame (unrotated: its axes are the world's).
  orbit: 100 000 km out, 0.5° wide, drifting at -41.2 km/s · v̂, line of sight ⟂ v̂ at 100° from ŝ; a still telephoto
  for 0–10 s aimed by the same ray test the C# test uses (no planet in frame 0, a sunlit limb enters first, about half
  the frame by 10 s), then over 10–20 s it eases to the planet's centre and a 6° fov.
  surface: the low pass to the split, then a hover: ground speed eases to 0 over HOVER_EASE along the track (straight on
  past its end) at altitude(s) (19 km here); the look eases to the star and the horizon and the fov from 45° to 70°.
  trip: surface's keys to the split, then the Bézier flight (a world path, written as planet-frame offsets
  o = w + (γ−1)(w·β̂)β̂ from paths.json's planet), looking at B, and from exit to exit + 3 s along the hole's flight.
- Exposure placeholders: +6.5 for orbit and surface; the first film's ramp for trip; −12.5 for hole and swarm and −6
  for wide (Task 7's meter replaces them).

PART 2: THE HOLE, WIDE AND SWARM CAMERAS.
- hole (attached to bh): HOLE_CAM_M = 10 M behind the hole along −v̂, v̂ its direction of travel at each 30 Hz key,
  tilted HOLE_CAM_ELEV = 2° towards +Ez about the axis ⟂ v̂ and Ez (Rulings DG2, DN; the brief's disk-plane offset put the
  camera 12.7 units off the line of flight, and its landing through the throat jumped 5.8 units and 51°); the look along
  v̂; fov 60°. Offset and look are written in bh's axes, R = Rz·Ry·Rx from its rx, ry, rz (the axes BodyAt reports); the
  offset is a rest-frame one, which CameraOn contracts. The hole sits 2° below the frame's centre. Ruling DO: the
  hole's rotate is Q·Rx(72°)·Rz(18°) (it was Q·Rz(18°)·Rx(72°)), so its Ez is ⟂ x̂_f and its disk plane holds v̂: the
  camera rides 2° above the disk, not 15° below it. The camera crosses
  the throat just after the hole, carried by the hole's own map (Ruling CK), and flies into the star 0.28 s after it:
  through the placeholder's fade the renderer draws its view from inside the star's sphere.
- wide (attached to planetbody, WIDE_DIST = 40 units out, fov 65°): to pass + 5 s on the star's side, the offset
  −b̂ raised WIDE_RAISE = 15° out of the B–star line, away from the axis, looking at B (the planet 15° below it, in the
  lower third; A 4° above B). Over pass + 5…35 s the offset turns 180° (smoothstep) about k = o × â, in the plane of the
  offset and the axis, and the look eases onto the planet's limb over the first 5 s and off it over the last 5. After
  that it is on B's side, the look turned from the planet's centre towards the star by the angle that puts the planet's
  centre at WIDE_PLANET_Y = −0.55 of the half-height, the star above it.
- swarm (unattached; Keystone placeholder until the engine work): the station B + n_s·(Rho0 + Δρ), n_s = Q(cos 45° x̂_f +
  sin 45° ẑ_f), Δρ = 0.00177 units (1.50 km) for a proper height of SWARM_KM = 3 km above the mid-throat sphere. Every look
  lies in the (x̂_f, ẑ_f) plane: the calm's tangent towards the exit pole pitched 10° down (up n_s), an ease over
  enterA − 1…exit + 1 onto the exit point, then onto B's centre over exit + 1…exit + 2 (the collapse starts 0.24 s before
  exit + 1, so B's centre is held from exit + 2 to pinch + 1), then over pinch + 1…pinch + 4 along the axis after the
  receding hole. NOTE: with the mouths' spin axis along the hole's axis (Ruling CV), the exit pole is on the spin axis,
  so this station is 45° from the spin axis, between the pole and the throat's equator.
- RHI-2169 (lore): the wormhole is stable once formed; Keystone craft confine and position the exotic matter during
  formation and support the throat only while a black hole passes. The builders use the holes as weapons against
  planets. The formation is its own 36 s take (gargantua-formation.json); the main timeline is unchanged.
- RHI-2147 (lore): from 86.0–94.5 s the swarm camera accelerates to the border and four hero craft fly past on full
  four-arm burn, racing to the wormhole before the passage. The older "always holding a collapsing wormhole open"
  motivation is superseded.

TUNED (each value as used): PASS_MKM = 0.5 (measured p = 0.4783 Mkm, inside 0.45–0.55: unchanged); altitude() unchanged
(the surface camera's lowest clearance is 3.26 km, at 33.8 s); the orbit opening's limb point, 26.94° from v̂, is found
by the ray search (50.0% of the frame at 10 s). The aim converges on its first run (miss 0.36 units).

THE ENGINE (Ruling CU): a crossing body does not feel the ±M its own crossing leaves on the mouths (its own flux
threading the throat); every other body does; the mouths' flux masses fade to 0 from the pinch to flat space
(SceneSimulation.SettleSeconds = SETTLE = 1 s after it). The timeline's `flat` beat is pinch + SETTLE.

THE REVEAL: the timeline's `reveal` is the first 30 Hz frame where the star's centre is in the surface frame and above
the horizon (star_reveal); it stays in frame to the split.

THE STAR (Rulings DB, DF): the star is an extended body. It feels the hole through the linearised field of a uniformly
moving mass in harmonic gauge, with a Plummer softening a = 0.6 R (Dynamics.ExtendedSoftening), and is never
point-captured (capture is only for bodies narrower than the horizon). Kerr–Schild stays for compact bodies. The
~480 km/s band was a fly-by figure and is dropped; the ingoing Kerr–Schild field's 11 575 km/s was a gauge artefact.

MEASURED: the hole leaves mouth B at 0.35c on the spot; the collapse's shrinking throat (its stretch falling while the
hole climbs out) then takes 2.6%, to 0.3408c, which it keeps (Ruling DC: accepted as physics). The pass comes 26.7 s
after the exit, the star 152.3 s after the pass; the film ends at 333.9 s. The star's centre passes 0.36 units from the
hole; its |Δv| over ±60 s is 146 km/s, 1.28× a Newtonian Plummer pass (114 km/s).
"""
# This script builds a world as a dictionary of computed values; pyright's type model cannot follow it (the values
# are tuples, functions and numbers by key). It is run, tested and read by the film's tests, not typed.
# pyright: reportGeneralTypeIssues=false, reportOptionalIterable=false, reportCallIssue=false, reportOperatorIssue=false, reportUnboundVariable=false, reportArgumentType=false, reportIndexIssue=false, reportOptionalOperand=false
import argparse, bisect, json, math, os, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.join(HERE, "gargantua-v2.json")
PATHS = os.path.join(HERE, "paths.json")

# ═══════════════════════════════ units and bodies (kept) ═══════════════════════════════
C_KMS = 299792.458
UNIT_KM = 847.5
C = C_KMS / UNIT_KM                      # 353.737 units per film second
GM_SUN = 1.32712440018e11
GM_MARS = 4.282837e4
def geom(gm): return gm / C_KMS ** 2 / UNIT_KM

OBJ_R = 1.0000001
PLANET_SCALE = 4.0
R_P_KM = 3390.0
R_P = PLANET_SCALE * OBJ_R               # 4.0000004
KM = R_P / R_P_KM
M_P = geom(GM_MARS)

T_STAR, R_STAR_KM, M_STAR_SUN = 3100.0, 150000.0, 0.2
T_DATUM, BOND_ALBEDO = 200.0, 0.25
D_STAR_KM = R_STAR_KM / 2 * (T_STAR / T_DATUM) ** 2 * math.sqrt(1 - BOND_ALBEDO)
D_STAR = D_STAR_KM / UNIT_KM             # ≈ 18 412 units
STAR_SCALE = R_STAR_KM / UNIT_KM / OBJ_R
R_STAR = R_STAR_KM / UNIT_KM             # 177 units
M_STAR = geom(M_STAR_SUN * GM_SUN)
STAR_KMS = 41.2                          # orbital speed (G2)
V_STAR = STAR_KMS / UNIT_KM              # 0.04861 units/s
STAR_RADIUS_FLOOR_KM = 10000.0           # the star look's smallest radiusKm

S_F = (C_KMS / 12.0) / UNIT_KM           # 29.478 units per finale unit
V_HOLE = 0.35 * C
M_HOLE = 0.115 * S_F                     # 3.39 units
HOLE_SCALE = 0.002 * S_F
MOUTH_R = 2.0 * S_F                      # 58.96
MOUTH_X = 40.0 * S_F                     # mouths ±1179 from the middle
LEN_MID, LEN_END = 4.0 * S_F, 6.0 * S_F
R_MID, R_END = 1.15 * S_F, 0.1 * S_F
RIPPLE_LEN = 2.0 * S_F
D_MOUTH = 3300.0

# ═══════════════════════════════ design choices ═══════════════════════════════
WAYPOINTS = [(319.55, 42.85), (319.95, 43.60), (320.12, 44.40), (320.25, 45.05), (320.55, 45.33),
             (321.30, 45.36), (322.20, 45.45), (323.00, 45.65), (323.70, 45.85)]
O_LON, O_LAT = 320.5, 45.0
def ground_speed(s): return 6.0 - 1.0 * sstep((s - 100.0) / 40.0)
def altitude(s): return 10.0 + 8.8 * sstep((s - 108.0) / 72.0) + 0.2 * sstep((s - 180.0) / 30.0)
PITCH_KEYS = [(0, -9.0), (100, -7.0), (140, -5.0), (170, -1.0), (195, 1.0), (240, -2.0), (400, -2.0)]
LOOK_AHEAD_KM = 4.0
S_DEPART = 248.0
STAR_AZ, STAR_EL = 65.0, 6.0

PHI_MAX = math.atanh(0.74)
RAMP, HOLD = 2.5, 1.5

PASS_MKM = 0.5                           # the planet's distance from the axis (Mkm)
PSI_STEP = 5.0                           # degrees: the axis's sideways direction round the star line
B_MIN_ELEV = 3.0                         # degrees above the departure point's horizon
TRIP_TURN = 3.0
TRIP_CLIMB = 3.0                         # planet radii
TRIP_REST_FF = (53.0, 2.0, 0.9)          # × S_F, finale frame
CALM, SLIDE = 30.0, 2.0                  # Ruling CL
COLLAPSE_START, COLLAPSE_WAIST, COLLAPSE_PINCH = 0.76, 2.06, 2.36
SETTLE = 1.0                             # the engine's SceneSimulation.SettleSeconds: flat space 1 s after the pinch
KEY_RATE = 30
AIM_TO = 380.0                           # Ruling CO
AIM_RUNS, AIM_TOL = 5, 0.02 * R_STAR     # 3.5 units
STAR_SPHERE = 10.0 * R_STAR              # 1770 units: where the miss is extrapolated from

FOV = 45.0
ORBIT_D = 100000.0 / UNIT_KM             # 118 units
ORBIT_WIDE = 0.5                         # degrees across
ORBIT_FOV0 = math.degrees(2 * math.atan(0.75 * math.tan(math.radians(ORBIT_WIDE / 2))))   # 0.375° vertical
ORBIT_FOV1 = 6.0
ORBIT_LOS = 100.0                        # degrees from ŝ
ORBIT_MARGIN_KM = 25.0 + 1.0             # frame 0 clears the sphere R + 25 km (the test's) by another km
HOVER_EASE = 20.0
SURFACE_FOV1 = 70.0
TRIP_LOOK_EASE = 3.0

STAR_BRIGHTNESS = 400.0
L_RATIO_5600 = 40.71
DISK_LUM_PER_BRIGHTNESS = 1.74
DISK_BRIGHTNESS = STAR_BRIGHTNESS * L_RATIO_5600 / DISK_LUM_PER_BRIGHTNESS
STARS_BRIGHTNESS = 3.5e-7
# RHI-2167 (John: stars in every render, "if a tad bit washed out"): the star field's display floor, a unit sky() star's
# linear pre-tone-map level at exposure 0, losing STARS_FADE stops per stop the camera closes (Rulings S4, S5): the
# sunlit surface (+6.5) shows its brightest stars at ~0.45 of white, the hole camera beside its disk (-15) a little less
STARS_FLOOR, STARS_FADE = 0.0125, 0.1
DISK_RATE = C / M_HOLE
EXPOSURE_LOW_PASS = 6.5
EXPOSURE_FINALE = -12.5
EXPOSURE = {"orbit": 6.5, "surface": 6.5, "hole": -12.5, "swarm": -12.5, "wide": -6.0}   # trip: the ramp
HOLE_CAM_M = 10.0                        # the hole camera: 10 M behind the hole along −v̂ (DG2), which lies in its disk (DO),
HOLE_CAM_ELEV = 2.0                      # tilted 2° towards the hole's +Ez, off −v̂ (Ruling DN; DG2 had 5°)
HOLE_FOV = 60.0
WIDE_DIST = 40.0                         # the wide camera: 40 units from the planet's centre
WIDE_FOV = 65.0
WIDE_RAISE = 15.0                        # degrees out of the B–star line, away from the axis
WIDE_TURN = (5.0, 35.0)                  # the 180° swing round the planet, seconds after the pass
WIDE_EASE = 5.0                          # the look's eases onto the limb and off it, at either end of the swing
WIDE_PLANET_Y = -0.55                    # after the swing: the planet's centre this far down the frame (lower third)
SWARM_LAT = 45.0                         # the swarm's station: n_s = cos·x̂_f + sin·ẑ_f, 45° from the exit pole
SWARM_KM = 3.0                           # proper height above mouth B's mid-throat sphere
SWARM_PITCH = 10.0                       # the calm's look: tangent towards the exit pole, pitched down into the throat
SWARM_FOV = 60.0
SWARM_TO_CENTRE = 1.0                    # seconds: the look's ease from the exit point to B's centre, from exit + 1
SWARM_TO_AXIS = 3.0                      # seconds: the ease from B's centre to the axis, from pinch + 1
# Plan 2 (RHI-2147): the Keystone swarm layer and its camera (Rulings 15–17)
# The craft live beside this script in assets/ (v1 is in git; v2 is copied in, not committed: see assets/.gitignore).
# KEYSTONE_DIR / KEYSTONE_V2_DIR override them; the old ~/Movies folders are the last resort.
def _asset_dir(env, name):
    for d in (os.environ.get(env), os.path.join(HERE, "assets", name),
              os.path.expanduser(os.path.join("~/Movies/Mograph/gargantua/assets", name))):
        if d and os.path.isdir(d):
            return os.path.abspath(d)
    return os.path.join(HERE, "assets", name)
KEYSTONE_DIR = _asset_dir("KEYSTONE_DIR", "keystone")
KEYSTONE_V2_DIR = _asset_dir("KEYSTONE_V2_DIR", "keystone-v2")
# RHI-2168: the production craft replaces v1 once its contract lands. V1 is the stand-in until then, drawn at v2's size
# (Ruling 38: ×15 of 14 m ≈ 210 m; v2 is 211 m and keeps scale 1).
V2_READY = os.path.exists(os.path.join(KEYSTONE_V2_DIR, "CONTRACT.md")) and os.path.exists(os.path.join(KEYSTONE_V2_DIR, "keystone.glb"))
SWARM_ASSET = KEYSTONE_V2_DIR if V2_READY else KEYSTONE_DIR
def _project_path(p):
    """A path inside this folder is written relative to it (the engine reads it from the current directory, so render
    from films/gargantua); anything else stays absolute."""
    r = os.path.relpath(p, HERE)
    return p if r.startswith("..") else r
SWARM_SUMMARY = os.path.join(os.path.dirname(os.path.abspath(__file__)), "swarm-summary.json")
SWARM_CAM_M = 45.0                       # (Ruling 17, superseded by Ruling 39) metres (proper) from the hero
# Ruling 39 (John, 2026-12-21: "a wider camera … the crafts bigger … the layout of the crews"): a wide camera over a patch
# of crews about the station, the craft drawn larger than life (Ruling 38)
SWARM_WIDE_FOV = 90.0                    # degrees (vertical; 106° across at 4:3)
SWARM_BACK_KM = 16.0                     # proper km from the station across the sphere, towards the star (the crews lit)
SWARM_CAM_H_KM = 6.0                     # proper height above mid-throat (the crews are at 0.3–5 km)
SWARM_PATCH_CREWS, SWARM_PATCH_KM, SWARM_CRAFT_SCALE, SWARM_CRAFT_SPAN = 80, 12.0, 1.0 if V2_READY else 15.0, 211.0 if V2_READY else 14.0
# Ruling 46 (John, 2026-12-22): the camera accelerates towards the wormhole's border while the hole makes its approach,
# and a few hero craft fly past it to reach the wormhole before the passage. The camera's path and the flybys are in
# film time; the slow-motion time map is unchanged.
SWARM_ACCEL_FROM, SWARM_ACCEL_TO, SWARM_END_H_KM = 86.0, 94.5, 1.5
FLYBY_PASSES = [(86.6, 88.8, -1, 350.0), (88.9, 91.1, 1, 400.0), (90.9, 93.1, -1, 300.0), (92.7, 94.45, 1, 350.0)]
# RHI-2169: the formation take's close passes, during the arrival and the release/edge transition
FORMATION_PROJECT = os.path.join(HERE, "gargantua-formation.json")
FORMATION_FIELD = os.path.join(HERE, "formation-field.metal")
FORMATION_FLYBY_PASSES = [(0.8, 3.4, -1, 300.0), (3.6, 5.8, 1, 350.0), (21.8, 24.0, -1, 300.0),
                          (24.2, 26.4, 1, 350.0), (26.6, 28.8, -1, 300.0), (29.0, 31.2, 1, 350.0)]
SWARM_CAM_OFF = 30.0                     # degrees off the hero's axis (its nose, radial), towards the star
SWARM_HERO_X = 0.40                      # the hero at this fraction of the width from the left (centred-left)
SLOW_SPEED, SLOW_PAD, SLOW_CAP, SLOW_EASE = 1 / 40.0, 0.2, 1.0, 0.1   # Ruling 16

# ═══════════════════════════════ helpers (the port) ═══════════════════════════════
def clamp(x, a, b): return a if x < a else b if x > b else x
def sstep(u):
    u = clamp(u, 0.0, 1.0); return u * u * u * (u * (6 * u - 15) + 10)
def add(a, b): return (a[0] + b[0], a[1] + b[1], a[2] + b[2])
def sub(a, b): return (a[0] - b[0], a[1] - b[1], a[2] - b[2])
def mul(a, k): return (a[0] * k, a[1] * k, a[2] * k)
def dot(a, b): return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
def cross(a, b): return (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])
def norm(a): return math.sqrt(dot(a, a))
def nrm(a):
    n = norm(a); return (a[0] / n, a[1] / n, a[2] / n)
def lerp3(a, b, w): return add(mul(a, 1 - w), mul(b, w))
def matvec(M, v): return tuple(M[i][0] * v[0] + M[i][1] * v[1] + M[i][2] * v[2] for i in range(3))
def matmul(A, B): return [[sum(A[i][k] * B[k][j] for k in range(3)) for j in range(3)] for i in range(3)]
def columns(a, b, c): return [[a[i], b[i], c[i]] for i in range(3)]
def angle(a, b): return math.degrees(math.acos(clamp(dot(nrm(a), nrm(b)), -1.0, 1.0)))

def interp(x, xs, ys):
    """np.interp: linear, clamped at the ends (xs increasing)."""
    if x <= xs[0]: return ys[0]
    if x >= xs[-1]: return ys[-1]
    i = bisect.bisect_right(xs, x) - 1
    w = (x - xs[i]) / (xs[i + 1] - xs[i])
    return ys[i] + (ys[i + 1] - ys[i]) * w

def interp3(x, xs, ps):
    if x <= xs[0]: return ps[0]
    if x >= xs[-1]: return ps[-1]
    i = bisect.bisect_right(xs, x) - 1
    return lerp3(ps[i], ps[i + 1], (x - xs[i]) / (xs[i + 1] - xs[i]))

def unwrap_deg(vals):
    out = list(vals)
    for i in range(1, len(out)):
        d = out[i] - out[i - 1]
        out[i] -= 360.0 * round(d / 360.0)
    return out

def unit(lon, lat):
    lo, la = math.radians(lon), math.radians(lat)
    return (math.cos(la) * math.cos(lo), math.cos(la) * math.sin(lo), math.sin(la))

def enu(lon, lat):
    lo, la = math.radians(lon), math.radians(lat)
    up = (math.cos(la) * math.cos(lo), math.cos(la) * math.sin(lo), math.sin(la))
    e = (-math.sin(lo), math.cos(lo), 0.0)
    return e, cross(up, e), up

def lonlat(p):
    r = norm(p)
    return math.degrees(math.atan2(p[1], p[0])) % 360, math.degrees(math.asin(p[2] / r)), r

def star_dir(lon, lat, az, el):
    e, n, up = enu(lon, lat); a, l = math.radians(az), math.radians(el)
    return add(mul(add(mul(e, math.sin(a)), mul(n, math.cos(a))), math.cos(l)), mul(up, math.sin(l)))

_E, _N, _U = enu(O_LON, O_LAT)
def to_plane(lon, lat):                  # azimuthal equidistant about O (km)
    p = unit(lon, lat); c = clamp(dot(p, _U), -1, 1); ang = math.acos(c)
    t = nrm(sub(p, mul(_U, c)))
    return (dot(t, _E) * ang * R_P_KM, dot(t, _N) * ang * R_P_KM)

def from_plane(xy):
    d = math.hypot(xy[0], xy[1]); ang = d / R_P_KM
    dirn = mul(add(mul(_E, xy[0]), mul(_N, xy[1])), 1 / max(d, 1e-15))
    return add(mul(_U, math.cos(ang)), mul(dirn, math.sin(ang)))

def catmull(P, n_per=400, alpha=0.5):    # centripetal Catmull–Rom through P (2-D), end tangents by reflection
    P = [tuple(p) for p in P]
    def s2(a, b, k=1.0, j=1.0): return (a[0] * k + b[0] * j, a[1] * k + b[1] * j)
    P = [s2(P[0], P[1], 2, -1)] + P + [s2(P[-1], P[-2], 2, -1)]
    out = []
    for i in range(1, len(P) - 2):
        p0, p1, p2, p3 = P[i - 1], P[i], P[i + 1], P[i + 2]
        d = lambda a, b: math.hypot(b[0] - a[0], b[1] - a[1]) ** alpha
        t0 = 0.0; t1 = t0 + d(p0, p1); t2 = t1 + d(p1, p2); t3 = t2 + d(p2, p3)
        for k in range(n_per):
            t = t1 + (t2 - t1) * k / n_per
            A1 = s2(p0, p1, (t1 - t) / (t1 - t0), (t - t0) / (t1 - t0))
            A2 = s2(p1, p2, (t2 - t) / (t2 - t1), (t - t1) / (t2 - t1))
            A3 = s2(p2, p3, (t3 - t) / (t3 - t2), (t - t2) / (t3 - t2))
            B1 = s2(A1, A2, (t2 - t) / (t2 - t0), (t - t0) / (t2 - t0))
            B2 = s2(A2, A3, (t3 - t) / (t3 - t1), (t - t1) / (t3 - t1))
            out.append(s2(B1, B2, (t2 - t) / (t2 - t1), (t - t1) / (t2 - t1)))
    out.append(P[-2]); return out

def euler_xyz(R):
    """Degrees (rx, ry, rz) with R = Rz·Ry·Rx (column vectors): a mesh's or mouth's rotate."""
    ry = -math.asin(clamp(R[2][0], -1.0, 1.0))
    rx = math.atan2(R[2][1], R[2][2]); rz = math.atan2(R[1][0], R[0][0])
    return math.degrees(rx), math.degrees(ry), math.degrees(rz)

def rot(axis, deg):
    a = math.radians(deg); c, s = math.cos(a), math.sin(a)
    return {"x": [[1, 0, 0], [0, c, -s], [0, s, c]], "y": [[c, 0, s], [0, 1, 0], [-s, 0, c]],
            "z": [[c, -s, 0], [s, c, 0], [0, 0, 1]]}[axis]

def camera_angles(f, u):
    """Yaw, pitch, roll (deg) of a KerrCamera looking along f with u up (KerrMath.FromBasis)."""
    f = nrm(f); u = nrm(sub(u, mul(f, dot(u, f))))
    yaw = math.atan2(f[1], f[0]); pitch = math.asin(clamp(f[2], -1.0, 1.0))
    rt = nrm(cross(f, (0.0, 0.0, 1.0))); up0 = cross(rt, f)
    roll = math.atan2(-dot(u, rt), dot(u, up0))
    return math.degrees(yaw), math.degrees(pitch), math.degrees(roll)

def basis(yaw, pitch, roll):
    """KerrMath.Basis: forward, right, up."""
    y, p, r = math.radians(yaw), math.radians(pitch), math.radians(roll)
    f = (math.cos(p) * math.cos(y), math.cos(p) * math.sin(y), math.sin(p))
    rt = nrm(cross(f, (0.0, 0.0, 1.0))); up = cross(rt, f)
    return f, add(mul(rt, math.cos(r)), mul(up, math.sin(r))), sub(mul(up, math.cos(r)), mul(rt, math.sin(r)))

def slerp(a, b, w):
    a, b = nrm(a), nrm(b); om = math.acos(clamp(dot(a, b), -1.0, 1.0))
    if om < 1e-9: return a
    return add(mul(a, math.sin((1 - w) * om) / math.sin(om)), mul(b, math.sin(w * om) / math.sin(om)))

def ray(F, R, U, fov, i, j, w, h):
    """A pinhole ray through pixel (i, j)'s centre, as the renderer and Frustum.Ray make it."""
    ty = math.tan(math.radians(fov) / 2)
    sx = ((i + .5) / w * 2 - 1) * ty * w / h; sy = (1 - (j + .5) / h * 2) * ty
    return nrm(add(F, add(mul(R, sx), mul(U, sy))))

def hit_sphere(o, d, c, r):
    """The nearest forward hit of the ray o + λd (d unit) on the sphere (c, r), or None."""
    oc = sub(o, c); b = dot(oc, d); q = dot(oc, oc) - r * r; disc = b * b - q
    if disc < 0: return None
    lam = -b - math.sqrt(disc)
    if lam < 0: lam = -b + math.sqrt(disc)
    return lam if lam >= 0 else None

# ═══════════════════════════════ the low pass (kept, ported) ═══════════════════════════════
class LowPass:
    def __init__(self):
        P = [to_plane(lo, la) for lo, la in WAYPOINTS]
        self.d = catmull(P)
        self.s = [0.0]
        for a, b in zip(self.d, self.d[1:]): self.s.append(self.s[-1] + math.hypot(b[0] - a[0], b[1] - a[1]))
        self.L = self.s[-1]
        self.dx = [p[0] for p in self.d]; self.dy = [p[1] for p in self.d]
        ds = 0.02; n = int(math.floor((self.L + ds) / ds - 1e-9)) + 1
        self.sg = [k * ds for k in range(n)]
        self.tg = [0.0]
        for k in range(n - 1): self.tg.append(self.tg[-1] + ds / ground_speed(self.sg[k] + ds / 2))
        self.T = self.tg[-1]
        # the track's end direction in the plane, for "straight on past its end"
        e0, e1 = self.xy(self.L - 1.0), self.xy(self.L)
        g = math.hypot(e1[0] - e0[0], e1[1] - e0[1]); self.end_dir = ((e1[0] - e0[0]) / g, (e1[1] - e0[1]) / g)

    def s_at(self, t): return interp(t, self.tg, self.sg)
    def t_at(self, s): return interp(s, self.sg, self.tg)
    def xy(self, s): return (interp(s, self.s, self.dx), interp(s, self.s, self.dy))
    def xy_on(self, s):
        """The track in the plane, straight on past its end."""
        if s <= self.L: return self.xy(s)
        e = self.xy(self.L); return (e[0] + self.end_dir[0] * (s - self.L), e[1] + self.end_dir[1] * (s - self.L))

    def pos_km(self, t):
        """Planet-centred position (km) at film time t (the low pass; t ≤ T here)."""
        s = self.s_at(min(t, self.T))
        return mul(from_plane(self.xy(s)), R_P_KM + altitude(s))

    def look(self, t):
        s = self.s_at(min(t, self.T))
        a = self.xy(min(s + LOOK_AHEAD_KM + 3.0, self.L))
        b = self.xy(max(min(s + LOOK_AHEAD_KM - 3.0, self.L - 6.0), 0.0))
        here = from_plane(self.xy(s))
        lo, la, _ = lonlat(here)
        e, n, up = enu(lo, la)
        g = (a[0] - b[0], a[1] - b[1]); hd = math.atan2(g[0], g[1])
        hor = nrm(add(mul(_E, math.sin(hd)), mul(_N, math.cos(hd)))); hor = nrm(sub(hor, mul(up, dot(hor, up))))
        pitch = math.radians(interp(s, [k for k, _ in PITCH_KEYS], [v for _, v in PITCH_KEYS]))
        return add(mul(hor, math.cos(pitch)), mul(up, math.sin(pitch))), up

# ═══════════════════════════════ the relativistic trip (kept, ported) ═══════════════════════════════
def accel_shape(tau, ramp, hold):
    if tau < ramp: return sstep(tau / ramp)
    if tau < ramp + hold: return 1.0
    return 1.0 - sstep((tau - ramp - hold) / ramp)

def phase(dphi, ramp=RAMP, hold=HOLD, phi0=0.0, dtau=1e-4):
    alpha = C * dphi / (hold + ramp)
    n = int(math.floor((2 * ramp + hold + dtau) / dtau - 1e-9)) + 1
    phi = [phi0]; t = [0.0]; x = [0.0]
    for k in range(n - 1):
        phi.append(phi[-1] + (alpha / C) * accel_shape(k * dtau + dtau / 2, ramp, hold) * dtau)
        pm = (phi[-1] + phi[-2]) / 2
        t.append(t[-1] + math.cosh(pm) * dtau); x.append(x[-1] + C * math.sinh(pm) * dtau)
    return phi, t, x, alpha

def trip_profile(L, phi_end=0.0):
    """Coordinate time from the split → distance along the path and speed: rapidity up to PHI_MAX, cruise, down to phi_end."""
    phA, tA, xA, aA = phase(PHI_MAX)
    phD, tD, xD, aD = phase(phi_end - PHI_MAX, phi0=PHI_MAX)
    cruise = (L - xA[-1] - xD[-1]) / (C * math.tanh(PHI_MAX))
    if cruise < 0: raise SystemExit(f"the trip is too short for 0.74c: {L:.0f} < {xA[-1] + xD[-1]:.0f} units")
    n = max(2, int(cruise * 1000))
    tC = [cruise * k / (n - 1) for k in range(n)]
    t = tA + [tA[-1] + u for u in tC[1:]] + [tA[-1] + cruise + u for u in tD[1:]]
    x = xA + [xA[-1] + C * math.tanh(PHI_MAX) * u for u in tC[1:]] + [xA[-1] + C * math.tanh(PHI_MAX) * cruise + u for u in xD[1:]]
    ph = phA + [PHI_MAX] * (n - 1) + phD[1:]
    return t, x, [C * math.tanh(p) for p in ph], dict(accel=aA, decel=-aD, cruise=cruise, xA=xA[-1], xD=xD[-1], tA=tA[-1], tD=tD[-1])

class Bezier:
    """The trip's climbing flight: a quadratic Bézier, by arc length."""
    def __init__(self, p0, p1, p2, n=20000):
        self.p = (p0, p1, p2)
        self.u = [k / n for k in range(n + 1)]
        pts = [self.at(u) for u in self.u]
        self.s = [0.0]
        for a, b in zip(pts, pts[1:]): self.s.append(self.s[-1] + norm(sub(b, a)))
        self.L = self.s[-1]
    def at(self, u):
        p0, p1, p2 = self.p
        return add(add(mul(p0, (1 - u) ** 2), mul(p1, 2 * u * (1 - u))), mul(p2, u * u))
    def at_s(self, s): return self.at(interp(s, self.s, self.u))

class Trip:
    def __init__(self, p0, up0, rest):
        self.bez = Bezier(p0, add(p0, mul(up0, TRIP_CLIMB * R_P)), rest)
        self.tt, self.xx, self.vv, self.info = trip_profile(self.bez.L, 0.0)
        self.duration = self.tt[-1]
    def at(self, tau):                   # world point, tau s after the split
        return self.bez.at_s(interp(tau, self.tt, self.xx))

# ═══════════════════════════════ the world ═══════════════════════════════
def geometry(lp, star_at_star):
    """Mouth B, the axis, the finale frame Q, and the sideways angle psi, for the star's position at `star`."""
    t_dep = lp.t_at(S_DEPART)
    dep = mul(lp.pos_km(t_dep), KM)
    lo, la, _ = lonlat(dep); _, _, up_d = enu(lo, la)
    S = star_at_star; s_hat = nrm(S); dS = norm(S)
    p = PASS_MKM * 1e6 / UNIT_KM
    # theta: the angle at the planet between B and -ŝ; the line B→S passes the planet at p
    def miss(th):
        B = D_MOUTH * math.sin(th); along = D_MOUTH * math.cos(th) + dS
        return D_MOUTH * dS * math.sin(th) / math.hypot(B, along) - p
    lo_t, hi_t = 1e-9, math.pi / 2
    for _ in range(200):
        mid = (lo_t + hi_t) / 2
        if miss(mid) > 0: hi_t = mid
        else: lo_t = mid
    th = (lo_t + hi_t) / 2
    e1 = nrm(cross(s_hat, (0.0, 0.0, 1.0))); e2 = cross(s_hat, e1)
    best = None
    for k in range(int(round(360 / PSI_STEP))):
        psi = k * PSI_STEP; e = add(mul(e1, math.cos(math.radians(psi))), mul(e2, math.sin(math.radians(psi))))
        B = mul(add(mul(s_hat, math.cos(th)), mul(e, math.sin(th))), -D_MOUTH)
        el = math.degrees(math.asin(clamp(dot(nrm(sub(B, dep)), up_d), -1, 1)))
        if best is None or el > best[0] + 1e-12: best = (el, psi, B)
    el, psi, B = best
    if el < B_MIN_ELEV: raise SystemExit(f"mouth B is only {el:.2f}° above the departure point's horizon (needs {B_MIN_ELEV}°)")
    a = nrm(sub(S, B))
    zf = nrm(sub(up_d, mul(a, dot(up_d, a)))); yf = cross(zf, a)
    Q = columns(a, yf, zf)                                   # finale frame → world (rotation)
    B_f = (MOUTH_X, 0.0, 0.0)
    def W(p_f): return add(B, matvec(Q, sub(p_f, B_f)))
    return dict(t_dep=t_dep, dep=dep, up_dep=up_d, theta=math.degrees(th), psi=psi, B_elev=el, B=B, A=W((-MOUTH_X, 0.0, 0.0)),
                a=a, Q=Q, W=W, s_hat=s_hat, p=p)

def conformal_delay(run, n=200000):
    """Seconds the mouths' stretch of space (Ω = S_A·S_B, S = 1 + b²/4ρ²) adds to the hole's run of `run` units along the
    axis to mouth A's sphere, at a constant proper speed V_HOLE (the mouths have no mass then, so no lapse)."""
    b = MOUTH_R; total = 0.0
    for k in range(n):
        x = run * (k + .5) / n                       # distance before A's sphere
        rA = b / 2 + x; rB = rA + 2 * MOUTH_X
        total += ((1 + b * b / (4 * rA * rA)) * (1 + b * b / (4 * rB * rB)) - 1) * run / n
    # the far tail beyond the start: ∫ b²/4ρ² from the start to infinity is under b²/(4·run); left out
    return total / V_HOLE

def build_world(star_offset=(0.0, 0.0, 0.0), planet_at_split=None):
    """Stage 1. Returns the world description; the star's start is its nominal place plus star_offset (the aim's)."""
    lp = LowPass()
    s_hat = nrm(star_dir(O_LON, O_LAT, STAR_AZ, STAR_EL))
    v_hat = nrm(cross((0.0, 0.0, 1.0), s_hat))
    star_v = mul(v_hat, -V_STAR)
    star0_nominal = mul(s_hat, D_STAR)
    # the axis goes through the star's place at `star`; that time depends on the axis, so a few rounds
    t_star = 150.0
    for _ in range(8):
        g = geometry(lp, add(star0_nominal, mul(star_v, t_star)))
        X_rest = g["W"](mul(TRIP_REST_FF, S_F))
        p0 = add(planet_at_split or (0.0, 0.0, 0.0), g["dep"])
        trip = Trip(p0, g["up_dep"], X_rest)
        T_arr = g["t_dep"] + trip.duration
        T_enter = T_arr + CALM + SLIDE
        S_at = add(star0_nominal, mul(star_v, t_star))
        t_star = T_enter + (norm(sub(S_at, g["B"])) - MOUTH_R / 2) / V_HOLE
    # the mouths stretch space (S = 1 + b²/4ρ² each, outside their balls): the hole's coordinate speed there is V/Ω, so it
    # starts nearer by what that stretch costs, and reaches A's sphere at T_enter (the brief's formula alone is late by
    # about b/2V = 0.24 s)
    delay = conformal_delay(V_HOLE * T_enter)
    hole0 = g["W"]((-MOUTH_X - MOUTH_R / 2 - V_HOLE * (T_enter - delay), 0.0, 0.0))
    hole_v = mul(g["a"], V_HOLE)
    Q = g["Q"]
    return dict(delay=delay, lp=lp, g=g, s_hat=s_hat, v_hat=v_hat, star_v=star_v, star0=add(star0_nominal, star_offset),
                star_offset=star_offset, trip=trip, X_rest=X_rest, T_arr=T_arr, T_enter=T_enter, t_star_pred=t_star,
                hole0=hole0, hole_v=hole_v, hole_rot=euler_xyz(matmul(matmul(Q, rot("x", 72.0)), rot("z", 18.0))),   # Ruling DO: Ez ⟂ x̂_f, the disk holds v̂
                mouth_rot=euler_xyz(matmul(Q, rot("y", 90.0))))

def R6(v, k=6): return round(float(v), k)

def curve(cid, keys, interp="linear", nd=9):
    """A curve's keys; one that holds still gets only its end keys."""
    keys = [(float(t), float(v)) for t, v in keys]
    if len(keys) > 2 and all(abs(v - keys[0][1]) == 0 for _, v in keys): keys = [keys[0], keys[-1]]
    return {"id": cid, "keys": [{"t": round(t, 6), "v": round(v, nd), "interp": interp} for t, v in keys]}

def project_json(w, end, cameras=None, cam_curves=(), star_keys=None, timeline=None):
    g = w["g"]; T_enter = w["T_enter"]
    pinch = T_enter + COLLAPSE_PINCH
    A, B = g["A"], g["B"]; mr, hr = w["mouth_rot"], w["hole_rot"]
    wh = {"radius": MOUTH_R, "length": 0.0, "offset": 0.0, "pinch": pinch, "ripple": 0.05, "rippleLength": RIPPLE_LEN}
    for m, P in (("a", A), ("b", B)):
        wh.update({f"{m}.tx": P[0], f"{m}.ty": P[1], f"{m}.tz": P[2], f"{m}.rx": mr[0], f"{m}.ry": mr[1], f"{m}.rz": mr[2],
                   f"{m}.spin": 0.6, f"{m}.mass": 0.0})
    h0, hv, s0, sv = w["hole0"], w["hole_v"], w["star0"], w["star_v"]
    legacy = None
    if cameras and "surface" in cameras: legacy = cameras["surface"]
    p = {
        "format": "mograph-project/2", "saved": "2026-12-20T12:00:00Z", "music": None,
        "timeline": timeline or {},
        "camera": legacy or {"pos": [0.0, 0.0, 10.0], "yaw": 0.0, "pitch": 0.0, "roll": 0.0, "fov": FOV},
        "scene": {"exposure": EXPOSURE_LOW_PASS, "grade": False, "grid": False, "lightSpeed": R6(C, 9)},
        "layers": [
            {"id": "planetbody", "name": "Halogen planet (body)", "visible": True, "kind": "mesh", "path": "primitive:sphere",
             "motion": "free", "params": {"scale": PLANET_SCALE, "mass": float(f"{M_P:.6e}"), "tx": 0.0, "ty": 0.0, "tz": 0.0,
                                           "vx": 0.0, "vy": 0.0, "vz": 0.0}},
            {"id": "planet", "name": "Halogen planet", "visible": True, "kind": "planet", "target": "planetbody",
             "params": {"world": 1, "radiusKm": R_P_KM, "relief": 25, "riftKm": 9, "seed": 1, "atmosphereKm": 0, "clouds": 0}},
            {"id": "starbody", "name": "Red dwarf (body)", "visible": True, "kind": "mesh", "path": "primitive:sphere",
             "motion": "free", "params": {"scale": R6(STAR_SCALE), "mass": float(f"{M_STAR:.6e}"),
                                          "tx": R6(s0[0], 9), "ty": R6(s0[1], 9), "tz": R6(s0[2], 9),
                                          "vx": R6(sv[0], 9), "vy": R6(sv[1], 9), "vz": R6(sv[2], 9)}},
            {"id": "star", "name": "Red dwarf", "visible": True, "kind": "star", "target": "starbody",
             "params": {"temperature": T_STAR, "brightness": STAR_BRIGHTNESS, "radiusKm": R_STAR_KM, "granuleContrast": 70,
                        "granuleSize": 300, "spots": 0.08, "spotContrast": 500, "chromosphere": 1, "corona": 1, "flare": 1, "seed": 3}},
            {"id": "stars", "name": "Stars", "visible": True, "kind": "stars", "params": {"brightness": STARS_BRIGHTNESS, "floor": STARS_FLOOR, "fade": STARS_FADE}},
            {"id": "wh", "name": "Wormhole", "visible": True, "kind": "wormhole", "motion": "keyframed",
             "params": {k: R6(v, 9) for k, v in wh.items()}},
            {"id": "bh", "name": "Black hole", "visible": True, "kind": "mesh", "path": "primitive:sphere", "motion": "free",
             "params": {"scale": R6(HOLE_SCALE), "mass": R6(M_HOLE), "spin": 0, "tx": R6(h0[0], 9), "ty": R6(h0[1], 9), "tz": R6(h0[2], 9),
                        "vx": R6(hv[0], 9), "vy": R6(hv[1], 9), "vz": R6(hv[2], 9), "rx": R6(hr[0]), "ry": R6(hr[1]), "rz": R6(hr[2])}},
            {"id": "dk", "name": "Accretion disk", "visible": True, "kind": "disk", "target": "bh",
             "params": {"opacity": 1.0, "inner": 0, "outer": 40, "temperature": 5600, "rate": R6(DISK_RATE, 4), "doppler": 1.0,
                        "brightness": R6(DISK_BRIGHTNESS, 1)}},
        ],
        "animation": {"format": "kerr-camera/2", "duration": R6(end), "curves": [
            curve("layer.wh.radius", [(0, MOUTH_R), (T_enter + COLLAPSE_START, MOUTH_R), (T_enter + COLLAPSE_WAIST, R_MID), (pinch, R_END), (end, R_END)]),
            curve("layer.wh.length", [(0, 0.0), (T_enter + COLLAPSE_START, 0.0), (T_enter + COLLAPSE_WAIST, LEN_MID), (pinch, LEN_END), (end, LEN_END)]),
            *(star_keys or []),
            *cam_curves,
        ]},
    }
    if cameras: p["cameras"] = cameras
    return p

def write_json(path, obj):
    tmp = path + ".tmp"
    # ast-grep-ignore: unchecked-throwing-call-python — a failed write must stop the film being made, not pass as one
    with open(tmp, "w") as fh: json.dump(obj, fh, indent=1)
    os.replace(tmp, path)

# ═══════════════════════════════ paths ═══════════════════════════════
def run_paths(dll):
    cmd = ["dotnet", dll, "paths", PROJECT, "--layers", "planetbody,starbody,bh", "--fps", "30", "--to", f"{AIM_TO:g}", "--out", PATHS]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0: raise SystemExit(f"mograph paths failed ({r.returncode}):\n{r.stderr}")
    for line in r.stderr.splitlines():
        if line.startswith("[motion]") and any(k in line for k in ("went through", "came out", "event horizon", "singularity", "stalled")): print("  " + line)
    # ast-grep-ignore: unchecked-throwing-call-python — the paths this run just wrote are ours to read
    with open(PATHS) as fh: return Paths(json.load(fh))

class Paths:
    def __init__(self, j):
        self.fps = j["fps"]; L = j["layers"]
        self.t = L["bh"]["t"]
        self.x = {k: [tuple(p) for p in v["x"]] for k, v in L.items()}
        self.v = {k: [tuple(p) for p in v["v"]] for k, v in L.items()}
        self.crossed = {k: v["crossed"] for k, v in L.items()}
    def at(self, layer, t):              # position, by cubic Hermite between samples
        h = 1.0 / self.fps; k = int(math.floor(t * self.fps))
        k = max(0, min(k, len(self.t) - 2)); s = (t - self.t[k]) / h
        a, b, va, vb = self.x[layer][k], self.x[layer][k + 1], self.v[layer][k], self.v[layer][k + 1]
        s2, s3 = s * s, s * s * s
        return add(add(mul(a, 2 * s3 - 3 * s2 + 1), mul(va, (s3 - 2 * s2 + s) * h)), add(mul(b, -2 * s3 + 3 * s2), mul(vb, (s3 - s2) * h)))
    def vel(self, layer, t):
        h = 1.0 / self.fps; k = int(math.floor(t * self.fps)); k = max(0, min(k, len(self.t) - 2)); s = (t - self.t[k]) / h
        return lerp3(self.v[layer][k], self.v[layer][k + 1], s)

def star_miss(P):
    """The hole–star miss: their relative motion when first STAR_SPHERE apart, extrapolated in a straight line.
    Returns (miss vector star − hole at closest approach, its time, the sample index)."""
    for k, t in enumerate(P.t):
        r = sub(P.x["starbody"][k], P.x["bh"][k])
        if norm(r) < STAR_SPHERE:
            wv = sub(P.v["starbody"][k], P.v["bh"][k])
            tau = -dot(r, wv) / dot(wv, wv)
            return add(r, mul(wv, tau)), t + tau, k
    raise SystemExit("the hole never comes within 10 star radii of the star")

def measure(P, w):
    g = w["g"]; Rho0 = MOUTH_R / 2
    crossed = P.crossed["bh"]
    if crossed is None: raise SystemExit("the hole never went through the wormhole")
    exit_t = None
    for k, t in enumerate(P.t):
        if t < crossed: continue
        x = P.x["bh"][k]
        if norm(sub(x, g["B"])) > Rho0 and norm(sub(x, g["B"])) < norm(sub(x, g["A"])): exit_t = t; break
    if exit_t is None: raise SystemExit("the hole never came out of mouth B")
    best = (1e30, None)
    for k, t in enumerate(P.t):
        if t < exit_t: continue
        d = norm(sub(P.x["bh"][k], P.x["planetbody"][k]))
        if d < best[0]: best = (d, t)
    miss, t_star, _ = star_miss(P)
    return dict(exit=exit_t, crossed=crossed, p=best[0], pass_t=best[1], star=t_star, miss=miss)


# ═══════════════════════════════ the cameras ═══════════════════════════════
def compress(keys, fixed=(), tol=1e-9):
    """Drop keys a straight line through their neighbours already gives (within tol), never those at `fixed` times."""
    if len(keys) <= 2: return list(keys)
    out = [keys[0]]; a = 0; fixed = set(round(f, 9) for f in fixed)
    slope = None
    for j in range(1, len(keys)):
        ta, va = keys[a]; tj, vj = keys[j]
        if slope is None: slope = (vj - va) / (tj - ta); continue
        if abs(vj - (va + slope * (tj - ta))) <= tol and round(keys[j - 1][0], 9) not in fixed: continue
        out.append(keys[j - 1]); a = j - 1; slope = (vj - keys[a][1]) / (tj - keys[a][0])
    out.append(keys[-1]); return out

def cam_curves(cid, ts, pos, look, fov, fixed=(), attach="planetbody", tol=1e-9):
    """Linear 30 Hz curves for a camera: pos (offsets in the attach layer's body axes, or world points when attach is
    None), look [(f, u)] in the same axes, fov [deg]."""
    ang = [camera_angles(f, u) for f, u in look]
    yaw = unwrap_deg([a[0] for a in ang]); pitch = [a[1] for a in ang]; roll = unwrap_deg([a[2] for a in ang])
    out = []
    for comp, vals in (("x", [p[0] for p in pos]), ("y", [p[1] for p in pos]), ("z", [p[2] for p in pos]),
                       ("yaw", yaw), ("pitch", pitch), ("roll", roll), ("fov", fov)):
        out.append(curve(f"cam.{cid}.{comp}", compress(list(zip(ts, vals)), fixed, tol)))
    rest = {"pos": [R6(pos[0][i], 9) for i in range(3)], "yaw": R6(yaw[0], 9), "pitch": R6(pitch[0], 9), "roll": R6(roll[0], 9),
            "fov": R6(fov[0], 9)}
    if attach: rest["attach"] = attach
    return out, rest

def key_times(end, extra=()):
    ts = [k / KEY_RATE for k in range(int(math.floor(end * KEY_RATE + 1e-9)) + 1)]
    for e in list(extra) + [end]:
        if all(abs(e - t) > 1e-9 for t in ts): bisect.insort(ts, e)
    return ts

def uncontracted(w, beta_v):
    """The rest-frame offset whose contraction along the planet's motion (CameraOn's) is w: o = w + (γ−1)(w·β̂)β̂."""
    b = norm(beta_v) / C
    if b <= 0: return w
    bh = nrm(beta_v); g = 1 / math.sqrt(1 - b * b)
    return add(w, mul(bh, (g - 1) * dot(w, bh)))

def orbit_camera(w, ts):
    s_hat, v_hat = w["s_hat"], w["v_hat"]
    o_hat = add(mul(s_hat, math.cos(math.radians(ORBIT_LOS))), mul(nrm(cross(s_hat, v_hat)), math.sin(math.radians(ORBIT_LOS))))
    def off(t): return add(mul(o_hat, -ORBIT_D), mul(v_hat, -V_STAR * t))
    w2 = nrm(cross(o_hat, v_hat))
    if dot(w2, s_hat) < 0: w2 = mul(w2, -1.0)
    half = math.radians(ORBIT_FOV0 / 2)
    def aim(phi):
        n = add(mul(v_hat, math.cos(phi)), mul(w2, math.sin(phi)))
        c0 = off(0.0); d0 = nrm(mul(c0, -1.0)); nperp = nrm(sub(n, mul(d0, dot(d0, n))))
        al = math.asin((R_P + ORBIT_MARGIN_KM * KM) / norm(c0)) + half
        return add(mul(d0, math.cos(al)), mul(nperp, math.sin(al))), add(mul(d0, -math.sin(al)), mul(nperp, math.cos(al))), n
    def hits(F, U, t, w_, h_, r, rows=None):
        Rt = cross(F, U); o = off(t); n = 0; first = None
        for j in (rows if rows is not None else range(h_)):
            for i in range(w_):
                d = ray(F, Rt, U, ORBIT_FOV0, i, j, w_, h_)
                lam = hit_sphere(o, d, (0.0, 0.0, 0.0), r)
                if lam is not None:
                    n += 1
                    if first is None: first = nrm(add(o, mul(d, lam)))
        return n, first
    lo, hi = 0.0, math.radians(85.0)
    for _ in range(40):
        mid = (lo + hi) / 2; F, U, _ = aim(mid)
        cov = hits(F, U, 10.0, 64, 48, R_P)[0] / (64 * 48)
        if cov > 0.5: lo = mid
        else: hi = mid
    phi = (lo + hi) / 2; F0, U0, n_ref = aim(phi)
    cover10 = hits(F0, U0, 10.0, 64, 48, R_P)[0] / (64 * 48)
    blank0 = hits(F0, U0, 0.0, 640, 480, R_P + 25.0 * KM)[0]
    first_t, first_n = None, None
    for k in range(1, 101):
        n, fh = hits(F0, U0, k / 10, 640, 480, R_P, rows=range(440, 480))
        if n: first_t, first_n = k / 10, fh; break
    lit = dot(first_n, s_hat) if first_n else float("nan")
    if blank0 or first_t is None or lit <= 0:
        raise SystemExit(f"the orbit opening fails its ray test: {blank0} hits at 0 s, first hit {first_t}, normal·ŝ {lit}")
    creep = angle(off(0), off(10)) * math.pi / 180 * ORBIT_D / R_P
    print(f"[orbit] limb point {math.degrees(phi):.2f}° from v̂; frame 0 clear; first hit {first_t:.1f} s at normal·ŝ {lit:.3f}; "
          f"{cover10:.1%} covered at 10 s; creep {creep:.3f} R")
    pos, look, fov = [], [], []
    for t in ts:
        o = off(t); pos.append(o)
        fc = nrm(mul(o, -1.0))
        if t <= 10: F = F0
        elif t < 20: F = slerp(F0, fc, sstep((t - 10) / 10))
        else: F = fc
        look.append((F, nrm(sub(n_ref, mul(F, dot(F, n_ref))))))
        fov.append(ORBIT_FOV0 + (ORBIT_FOV1 - ORBIT_FOV0) * sstep((t - 10) / 10))
    return pos, look, fov

def surface_track(w, P, ts, split):
    """The surface camera: the low pass, then the hover. Returns pos (planet rest frame), look, fov."""
    lp = w["lp"]; gs0 = ground_speed(S_DEPART); f_s, u_s = lp.look(split)
    def hover_s(t):
        tau = t - split; x = tau / HOVER_EASE
        I = x ** 6 - 3 * x ** 5 + 2.5 * x ** 4 if x <= 1 else 0.5 + (x - 1)
        return S_DEPART + gs0 * (tau - HOVER_EASE * I)
    pos, look, fov = [], [], []
    for t in ts:
        if t <= split:
            pos.append(mul(lp.pos_km(t), KM)); look.append(lp.look(t)); fov.append(FOV); continue
        s = hover_s(t); c = mul(from_plane(lp.xy_on(s)), (R_P_KM + altitude(s)) * KM); pos.append(c)
        up = nrm(c); d = nrm(sub(P.at("starbody", t), add(P.at("planetbody", t), c)))
        h = nrm(sub(d, mul(up, dot(d, up))))
        el = math.asin(clamp(dot(d, up), -1, 1)); dip = math.acos(min(1.0, R_P / norm(c)))
        p = (el - dip) / 2
        f_star = add(mul(h, math.cos(p)), mul(up, math.sin(p)))
        k = sstep((t - split) / HOVER_EASE)
        look.append((slerp(f_s, f_star, k), slerp(u_s, up, k))); fov.append(FOV + (SURFACE_FOV1 - FOV) * k)
    return pos, look, fov

def star_reveal(w, P, ts, split, surf):
    """The star reveal: the first 30 Hz frame before the split where the star's centre is in the surface frame (640×480,
    the C# test's pinhole) and above the geometric horizon. The star stays in frame from then to the split, or this
    stops."""
    tanY_of = lambda fov: math.tan(math.radians(fov / 2)); aspect = 640 / 480
    def seen(k, t):
        c = surf[0][k]; F, U = surf[1][k]; Rt = cross(F, U)
        d = nrm(sub(P.at("starbody", t), add(P.at("planetbody", t), c)))
        z = dot(d, F); ty = tanY_of(surf[2][k])
        if z <= 0: return False
        x, y = dot(d, Rt) / z / (ty * aspect), dot(d, U) / z / ty
        return abs(x) <= 1 and abs(y) <= 1 and math.asin(clamp(dot(d, nrm(c)), -1, 1)) > -math.acos(min(1.0, R_P / norm(c)))
    reveal = None
    for k, t in enumerate(ts):
        if t > split: break
        if seen(k, t):
            if reveal is None: reveal = t
        elif reveal is not None: raise SystemExit(f"the star leaves the surface frame at {t:.3f} s, after its reveal at {reveal:.3f} s")
    if reveal is None: raise SystemExit("the star never enters the surface frame before the split")
    return reveal

def star_kick(P, star):
    """The star's kick: |Δv| between its in- and out-asymptotes, 60 s either side of the closest approach (km/s)."""
    return norm(sub(P.vel("starbody", star + 60.0), P.vel("starbody", star - 60.0))) * UNIT_KM

def trip_track(w, P, ts, split, surf, exit_t):
    """The trip: surface's keys to the split, then the Bézier flight to rest in front of B (world points, as planet-frame
    offsets), looking at B, then along the hole's flight."""
    g = w["g"]; trip = w["trip"]; B = g["B"]; up_fin = matvec(g["Q"], (0.0, 0.0, 1.0))
    lp = w["lp"]; f_s, u_s = lp.look(split)
    f_hole = nrm(sub(P.at("bh", exit_t + 5.0), P.at("bh", exit_t)))
    spos, slook, sfov = surf
    pos, look, fov = [], [], []
    for k, t in enumerate(ts):
        if t <= split: pos.append(spos[k]); look.append(slook[k]); fov.append(sfov[k]); continue
        wp = trip.at(t - split)
        pos.append(uncontracted(sub(wp, P.at("planetbody", t)), P.vel("planetbody", t)))
        f_b = nrm(sub(B, wp)); kt = sstep((t - split) / TRIP_TURN)
        F = slerp(f_s, f_b, kt); U = slerp(u_s, up_fin, kt)
        if t > exit_t: F = slerp(F, f_hole, sstep((t - exit_t) / TRIP_LOOK_EASE))
        look.append((F, U)); fov.append(FOV)
    return pos, look, fov

def hole_camera(w, P, ts):
    """The hole camera (attached to bh; Ruling DG2): HOLE_CAM_M behind the hole along −v̂, v̂ its direction of travel at
    each key (paths.json), tilted HOLE_CAM_ELEV towards +Ez about the axis ⟂ v̂ and Ez (if v̂ is within 1e-6 rad of Ez,
    about the disk-plane axis ⟂ v̂ and Ex instead); the look along v̂, up Ez. Offset and look are written in bh's axes
    (R = Rz·Ry·Rx from its rx, ry, rz: the axes BodyAt reports). The offset is a rest-frame one, which CameraOn contracts.
    Keeping the camera near the line of flight keeps its own crossing of the throat near the hole's, so the hole's map
    and the throat's own identification nearly agree there (Ruling CK's landing jump)."""
    rx, ry, rz = w["hole_rot"]
    R = matmul(matmul(rot("z", R6(rz)), rot("y", R6(ry))), rot("x", R6(rx)))
    Rt = [[R[j][i] for j in range(3)] for i in range(3)]
    ez, ex = (0.0, 0.0, 1.0), (1.0, 0.0, 0.0)
    e = math.radians(HOLE_CAM_ELEV)
    pos, look, fov = [], [], []
    for t in ts:
        v_b = nrm(matvec(Rt, P.vel("bh", t)))
        side = ez if norm(cross(v_b, ez)) > 1e-6 else ex
        up = nrm(sub(side, mul(v_b, dot(side, v_b))))
        pos.append(mul(add(mul(v_b, -math.cos(e)), mul(up, math.sin(e))), HOLE_CAM_M * M_HOLE))
        look.append((v_b, ez)); fov.append(HOLE_FOV)
    v0 = look[0][0]
    return pos, look, fov, math.degrees(math.asin(clamp(dot(v0, ez), -1, 1)))

def wide_camera(w, P, ts, pass_t, star):
    """The wide camera (attached to planetbody, WIDE_DIST from its centre). To pass + WIDE_TURN[0]: on the star's side,
    raised WIDE_RAISE out of the B–star line (away from the axis), looking at B. Then the offset turns 180° about the
    planet (smoothstep over WIDE_TURN) in the plane of the offset and the axis, the look easing onto the planet's limb and
    off it again; then on B's side, the look turned from the planet's centre towards the star so that the planet's centre
    sits at WIDE_PLANET_Y in the frame, the star above it."""
    g = w["g"]; B = g["B"]; a = g["a"]
    b_hat = nrm(B)                                           # B from the planet at 0 (the planet has barely moved by the pass)
    n_hat = mul(nrm(sub(a, mul(b_hat, dot(a, b_hat)))), -1.0)  # out of the B–star line, away from the axis
    r = math.radians(WIDE_RAISE)
    o1 = mul(add(mul(b_hat, -math.cos(r)), mul(n_hat, math.sin(r))), WIDE_DIST)
    k = nrm(cross(o1, a))
    def turn(v, th):                                         # Rodrigues about k (k ⟂ v for every v used here)
        return add(add(mul(v, math.cos(th)), mul(cross(k, v), math.sin(th))), mul(k, dot(k, v) * (1 - math.cos(th))))
    q1 = nrm(sub(sub(B, o1), mul(nrm(mul(o1, -1.0)), dot(sub(B, o1), nrm(mul(o1, -1.0))))))   # ⟂ p̂, towards B
    t0, t1 = pass_t + WIDE_TURN[0], pass_t + WIDE_TURN[1]
    beta_s = math.atan(-WIDE_PLANET_Y * math.tan(math.radians(WIDE_FOV / 2)))
    def frame(F, U):
        F = nrm(F); return F, nrm(sub(U, mul(F, dot(U, F))))
    def towards(p_hat, target, ang):                         # p̂ turned by ang towards target; up away from the planet
        q = nrm(sub(target, mul(p_hat, dot(target, p_hat))))
        return frame(add(mul(p_hat, math.cos(ang)), mul(q, math.sin(ang))), add(mul(p_hat, -math.sin(ang)), mul(q, math.cos(ang))))
    def blend(L1, L2, wgt):
        return frame(slerp(L1[0], L2[0], wgt), slerp(L1[1], L2[1], wgt))
    pos, look, fov = [], [], []
    for t in ts:
        th = math.pi * sstep((t - t0) / (t1 - t0))
        o = turn(o1, th); p_hat = nrm(mul(o, -1.0))
        planet = P.at("planetbody", t); cam = add(planet, o)
        pos.append(uncontracted(o, P.vel("planetbody", t)))
        to_b = nrm(sub(B, cam))
        LB = frame(to_b, mul(p_hat, -1.0))
        ang_r = math.asin(R_P / WIDE_DIST)
        LL = towards(p_hat, turn(q1, th), ang_r)
        LS = towards(p_hat, nrm(sub(P.at("starbody", t), cam)), beta_s)
        L = blend(blend(LB, LL, sstep((t - t0) / WIDE_EASE)), LS, sstep((t - (t1 - WIDE_EASE)) / WIDE_EASE))
        look.append(L); fov.append(WIDE_FOV)
    return pos, look, fov

def swarm_station(w):
    """Keystone placeholder station: B + n_s·(Rho0 + Δρ), n_s = Q(cos·x̂_f + sin·ẑ_f) at SWARM_LAT, with Δρ giving a proper
    height SWARM_KM above the mid-throat sphere, (ρ − ρ₀) + (b²/4)(1/ρ₀ − 1/ρ). Returns the station, Δρ and the frame."""
    g = w["g"]; Q = g["Q"]; b = MOUTH_R; rho0 = b / 2; h = SWARM_KM * KM
    lo, hi = rho0, rho0 + h
    for _ in range(200):
        mid = (lo + hi) / 2
        if (mid - rho0) + b * b / 4 * (1 / rho0 - 1 / mid) < h: lo = mid
        else: hi = mid
    d_rho = (lo + hi) / 2 - rho0
    L = math.radians(SWARM_LAT)
    n_s = matvec(Q, (math.cos(L), 0.0, math.sin(L)))
    return add(g["B"], mul(n_s, rho0 + d_rho)), d_rho, n_s

def swarm_camera(w, ts, tl):
    """The swarm (unattached; mouth B is keyed and still). Every look lies in the (x̂_f, ẑ_f) plane through the station:
    F(θ) = Q(cos θ x̂_f + sin θ ẑ_f), up F(θ + 90°). The calm, to enterA − 1: tangent towards the exit pole pitched
    SWARM_PITCH down (θ = lat − 90° − pitch); to exit + 1 it eases onto the hole's exit point (B + Rho0 along the axis);
    from exit + 1, over SWARM_TO_CENTRE, to B's centre (θ = lat − 180°: the collapse falls after exit + 1 by
    about 0.24 s, so B's centre is held from then to pinch + 1); then, over SWARM_TO_AXIS, along the axis after the
    receding hole (θ = 0)."""
    g = w["g"]; Q = g["Q"]; rho0 = MOUTH_R / 2
    station, d_rho, n_s = swarm_station(w)
    lat = SWARM_LAT
    rc = rho0 + d_rho
    e_f = (rho0 - rc * math.cos(math.radians(lat)), -rc * math.sin(math.radians(lat)))   # exit point − station, (x_f, z_f)
    th_calm = lat - 90.0 - SWARM_PITCH
    th_exit = math.degrees(math.atan2(e_f[1], e_f[0]))
    th_centre = lat - 180.0
    th_axis = 0.0
    enterA, exit_t, pinch = tl["enterA"], tl["exit"], tl["pinch"]
    def theta(t):
        th = th_calm
        th += (th_exit - th_calm) * sstep((t - (enterA - 1)) / (exit_t + 1 - (enterA - 1)))
        th += (th_centre - th_exit) * sstep((t - (exit_t + 1)) / SWARM_TO_CENTRE)
        th += (th_axis - th_centre) * sstep((t - (pinch + 1)) / SWARM_TO_AXIS)
        return th
    def F(th):
        r = math.radians(th); return matvec(Q, (math.cos(r), 0.0, math.sin(r)))
    # Ruling 39: the camera SWARM_BACK_KM (proper) from the station across the sphere towards the star, SWARM_CAM_H_KM above
    # mid-throat, looking at the station (the patch's centre) over the crews; fov SWARM_WIDE_FOV
    rho = rho0 + d_rho; psi = 1 + MOUTH_R * MOUTH_R / (4 * rho * rho)
    sun = nrm(sub(w["star_calm"], station))
    t_sun = nrm(sub(sun, mul(n_s, dot(sun, n_s))))
    h = SWARM_CAM_H_KM * KM; rho_c = (h + math.sqrt(h * h + MOUTH_R * MOUTH_R)) / 2
    ang = SWARM_BACK_KM * KM / psi / rho                      # radians across the sphere (proper km → coordinate)
    d_cam = add(mul(n_s, math.cos(ang)), mul(t_sun, math.sin(ang)))
    cam = add(g["B"], mul(d_cam, rho_c))
    # Ruling 46: from SWARM_ACCEL_FROM to TO the camera accelerates in towards the border (radially, on a spherical arc,
    # so it never enters the mouth) from 6 km to SWARM_END_H_KM above mid-throat, then holds that place for the rest of
    # the film. Smoothstep: it starts and ends at rest.
    h_end = SWARM_END_H_KM * KM
    rho_end = (h_end + math.sqrt(h_end * h_end + MOUTH_R * MOUTH_R)) / 2
    half_w = math.atan(math.tan(math.radians(SWARM_WIDE_FOV / 2)) * 4.0 / 3.0)
    yaw_off = math.atan((0.5 - SWARM_HERO_X) * 2 * math.tan(half_w))
    border = add(g["B"], mul(n_s, rho0))
    def cam_at(t):
        u = sstep((t - SWARM_ACCEL_FROM) / (SWARM_ACCEL_TO - SWARM_ACCEL_FROM))
        d = nrm(lerp3(d_cam, n_s, u))
        return add(g["B"], mul(d, rho_c + (rho_end - rho_c) * u))
    def calm_look(cam_t, t):
        # the look eases from the station (hero left of centre) to the border itself as the camera arrives, so the
        # throat stays in frame through the acceleration (Ruling 47)
        u = sstep((t - SWARM_ACCEL_FROM) / (SWARM_ACCEL_TO - SWARM_ACCEL_FROM))
        target = lerp3(station, border, u)
        f0 = nrm(sub(target, cam_t))
        n_c = nrm(sub(cam_t, g["B"]))
        u0 = nrm(sub(n_c, mul(f0, dot(n_c, f0))))
        r0 = cross(f0, u0)
        off = yaw_off * (1 - u)
        return nrm(add(mul(f0, math.cos(off)), mul(r0, math.sin(off)))), u0
    t0, t1 = enterA - 1, exit_t + 1
    def look_at(t):
        th = theta(t)
        plan1 = (F(th), F(th + 90.0))
        calm = calm_look(cam_at(t), t)
        wgt = sstep((t - t0) / (t1 - t0))
        return calm if wgt <= 0 else plan1 if wgt >= 1 else (nrm(slerp(calm[0], plan1[0], wgt)), nrm(slerp(calm[1], plan1[1], wgt)))
    pos, look, fov = [], [], []
    for t in ts:
        pos.append(cam_at(t))
        look.append(look_at(t))
        fov.append(SWARM_WIDE_FOV)
    return pos, look, fov, {"station": station, "d_rho": d_rho, "n_s": n_s, "th": (th_calm, th_exit, th_centre, th_axis),
                            "cam": cam, "psi": psi, "cam_at": cam_at, "look_at": look_at}

def flyby_paths(sw, passes, id0):
    """Hero craft passes relative to a moving camera: full-mesh Keystone v2 craft on KS_escape_burn (all four pods),
    with clearance built into the camera-relative path (Rulings 46 and 48)."""
    out = []
    for i, (t0, t1, side, up_m) in enumerate(passes):
        n = int(math.ceil((t1 - t0) * KEY_RATE))
        keys = []
        for j in range(n + 1):
            t = t0 + (t1 - t0) * j / n
            f, u = sw["look_at"](t)
            r = nrm(cross(f, u))
            frac = (t - t0) / (t1 - t0)
            across = side * 1600.0 * (0.5 - frac)   # off frame at both ends, so a pass never pops in
            along = 600.0 + 100.0 * (frac - 0.5)   # ahead of the camera throughout the pass (550…650 m)
            up = up_m
            # proper metres → coordinate units at the camera (ψ ≈ 2 at the throat)
            k = 1.0 / (847500.0 * sw["psi"])
            p = add(sw["cam_at"](t), add(mul(r, across * k), add(mul(f, along * k), mul(u, up * k))))
            keys.append({"t": R6(t, 6), "x": [R6(p[0], 9), R6(p[1], 9), R6(p[2], 9)],
                         "nose": [R6(f[0], 9), R6(f[1], 9), R6(f[2], 9)], "up": [R6(u[0], 9), R6(u[1], 9), R6(u[2], 9)],
                         "clip": R6(0.5 + (t - t0), 6)})
        out.append({"craft": id0 + i, "clip": "KS_escape_burn", "keys": keys})
    return out

def swarm_flybys(sw, tl):
    """Ruling 46: four hero craft fly past the swarm camera during its acceleration, on their way to the wormhole.
    The paths are relative to the moving camera, so clearance is built in; the keys are film time."""
    return flyby_paths(sw, FLYBY_PASSES, 3000)

def formation_camera(w, sw, ts, mouth="B"):
    """The formation take's camera: outside the named mouth, looking at its centre as the bottle forms, a slow
    orbit and a small dolly in. The same mouth frame the toroidal stations use (Ruling 48). Mouth A uses its own
    outward axis, so the other end of the wormhole is framed the same way."""
    g = w["g"]
    C = g[mouth]
    Q = g["Q"]
    axis = nrm(matvec(Q, (0.0, 0.0, 1.0)))
    if mouth == "A":
        axis = mul(axis, -1.0)
    n_s = sw["n_s"]
    def cam_at(t):
        u = sstep(t / 36.0)
        ang = math.radians(25.0) * u
        v = add(mul(n_s, math.cos(ang)), mul(cross(axis, n_s), math.sin(ang)))
        return add(C, add(mul(v, MOUTH_R * 1.5), mul(axis, MOUTH_R * (0.6 - 0.2 * u))))
    def look_at(t):
        c = cam_at(t)
        f = nrm(sub(C, c))
        u = nrm(sub(axis, mul(f, dot(axis, f))))
        return f, u
    pos, look, fov = [], [], []
    for t in ts:
        pos.append(cam_at(t))
        look.append(look_at(t))
        fov.append(50.0)
    return pos, look, fov, {"cam_at": cam_at, "look_at": look_at, "psi": 2.0}

def write_formation(w, tl, base, sw):
    """RHI-2169: a dedicated formation take (36 s) with its own camera and timeline; the main film's beats are untouched.
    Both mouths run the same formation clock (the other mouth's craft are in the same layer, on their own torus).
    The wormhole's radius is keyed from a point to MOUTH_R between release and open, so the opening is real scene
    geometry, not a shader trick."""
    import copy
    p = copy.deepcopy(base)
    end = 36.0
    p["timeline"] = {"arrive": 8.0, "settle": 16.0, "release": 22.0, "open": 26.0, "edge": 30.0, "end": end}
    p["scene"]["exposure"] = 0.0
    fts = key_times(end, [])
    fpos, flook, ffov, fsw = formation_camera(w, sw, fts)
    fc, frest = cam_curves("formation", fts, fpos, flook, ffov, fixed=[], attach=None)
    fpos_a, flook_a, ffov_a, fsw_a = formation_camera(w, sw, fts, "A")
    fc_a, frest_a = cam_curves("formation_a", fts, fpos_a, flook_a, ffov_a, fixed=[], attach=None)
    curves = [c for c in p["animation"]["curves"] if c["id"].startswith("layer.star.")]
    curves.append(curve("layer.wh.radius", [(0, 0.001), (22, 0.001), (26, MOUTH_R), (end, MOUTH_R)]))
    curves.append(curve("layer.wh.length", [(0, 0.0), (end, 0.0)]))
    curves += fc + fc_a
    curves.append(curve("exposure.formation", [(0, 0.0), (end, 0.0)]))
    # mouth A looks at the disk's dark side; lift its own preview camera so the other end of the formation reads.
    curves.append(curve("exposure.formation_a", [(0, 3.0), (end, 3.0)]))
    p["animation"] = {"format": "kerr-camera/2", "duration": R6(end), "curves": curves}
    p["camera"] = frest
    p["cameras"] = {"formation": frest, "formation_a": frest_a}
    for layer in p["layers"]:
        if layer["kind"] == "wormhole":
            layer["params"].update({"radius": 0.001, "length": 0.0, "pinch": 0.0, "ripple": 0.0})
        elif layer["kind"] == "swarm":
            layer["params"].update({"count": 3000, "crews": 460, "seed": 15, "craftScale": 1.0, "craftSpan": 211.0,
                                    "patchCrews": SWARM_PATCH_CREWS, "patchKm": SWARM_PATCH_KM})
            layer["flybys"] = flyby_paths(fsw, FORMATION_FLYBY_PASSES, 3000)
            layer["formation"] = {"arrive": 8.0, "settle": 16.0, "release": 22.0, "open": 26.0, "edge": 30.0, "end": end,
                                  "major0": 0.25, "majorStep": 0.05, "minor": 0.05, "scatter": 0.15, "rings": 20, "perRing": 150}
    B = w["g"]["B"]
    axis = nrm(matvec(w["g"]["Q"], (0.0, 0.0, 1.0)))
    p["layers"].append({"id": "formationfield", "name": "Toroidal confinement", "visible": True, "kind": "custom", "path": FORMATION_FIELD,
                        "params": {"p.center.0": B[0], "p.center.1": B[1], "p.center.2": B[2],
                                   "p.axis.0": axis[0], "p.axis.1": axis[1], "p.axis.2": axis[2],
                                   "p.major": MOUTH_R * 0.35, "p.minor": MOUTH_R * 0.16,
                                   "p.release": 22.0, "p.open": 26.0, "p.strength": 0.8}})
    write_json(FORMATION_PROJECT, p)
    print(f"[formation] {FORMATION_PROJECT}: 20 toroidal rings × 150 craft on each mouth; release 22 s, open 26 s, edge 30 s; "
          f"{len(FORMATION_FLYBY_PASSES)} close passes")

def swarm_slow_motion(tl):
    """Ruling 16: one segment at 1/40 from the first apparent capture − 0.2 s to the last + 0.2 s (film), capped at 1 s,
    eased over 0.1 s; None until the swarm run's summary (mograph swarm --summary swarm-summary.json) exists."""
    if not os.path.exists(SWARM_SUMMARY): return None
    # ast-grep-ignore: unchecked-throwing-call-python — the swarm run just wrote this summary
    with open(SWARM_SUMMARY) as fh: sm = json.load(fh)
    seen = sorted(c["apparent"] for c in sm["captures"] if c.get("apparent") is not None)
    if not seen: return None
    t0 = seen[0] - SLOW_PAD; t1 = min(seen[-1] + SLOW_PAD, t0 + SLOW_CAP)
    print(f"[swarm] {len(seen)} captures seen from the swarm camera, {seen[0]:.3f}–{seen[-1]:.3f} s; slow motion ×{1 / SLOW_SPEED:.0f} over {t0:.3f}–{t1:.3f} s")
    return {"from": R6(t0), "to": R6(t1), "speed": SLOW_SPEED, "ease": SLOW_EASE}

def stage_cameras(w, P, m, misses, formation=False):
    g = w["g"]; split = g["t_dep"]
    # the trip starts where the planet has the low pass at the split (the hole's pull has moved the planet a little)
    w["trip"] = Trip(add(P.at("planetbody", split), g["dep"]), g["up_dep"], w["X_rest"])
    arrive = split + w["trip"].duration
    star = m["star"]; end = star + 60.0
    enterA = m["crossed"]
    for k, t in enumerate(P.t):
        if norm(sub(P.x["bh"][k], g["A"])) < MOUTH_R / 2: enterA = min(enterA, t); break
    ts = key_times(end, [split])
    o = orbit_camera(w, ts)
    surf = surface_track(w, P, ts, split)
    reveal = star_reveal(w, P, ts, split, surf)
    tl = dict(reveal=R6(reveal), split=R6(split), arrive=R6(arrive), enterA=R6(enterA), exit=R6(m["exit"]),
              collapse=R6(w["T_enter"] + COLLAPSE_START), pinch=R6(w["T_enter"] + COLLAPSE_PINCH),
              flat=R6(w["T_enter"] + COLLAPSE_PINCH + SETTLE), **{"pass": R6(m["pass_t"])}, star=R6(star), end=R6(end))
    trip = trip_track(w, P, ts, split, surf, m["exit"])
    *hole, h_vtilt = hole_camera(w, P, ts)
    h_off = hole[0][0]
    wide = wide_camera(w, P, ts, m["pass_t"], star)
    w["star_calm"] = P.at("starbody", tl["arrive"] + 15)
    *swarm, sw = swarm_camera(w, ts, tl)
    curves, cameras = [], {}
    for cid, (pos, look, fov), cts, attach in (("orbit", o, ts, "planetbody"), ("surface", surf, ts, "planetbody"),
                                               ("trip", trip, ts, "planetbody"), ("hole", hole, ts, "bh"),
                                               ("wide", wide, ts, "planetbody"), ("swarm", swarm, ts, None)):
        cc, rest = cam_curves(cid, cts, pos, look, fov, fixed=[split], attach=attach)
        curves += cc; cameras[cid] = rest
    curves.append(curve("exposure.orbit", [(0, EXPOSURE["orbit"]), (end, EXPOSURE["orbit"])]))
    curves.append(curve("exposure.surface", [(0, EXPOSURE["surface"]), (end, EXPOSURE["surface"])]))
    e0, e1 = split + 0.5, arrive - 1.0
    ramp = [(0.0, EXPOSURE_LOW_PASS)] + [(e0 + 0.5 * k, EXPOSURE_LOW_PASS + (EXPOSURE_FINALE - EXPOSURE_LOW_PASS) * sstep(0.5 * k / (e1 - e0)))
                                          for k in range(int(math.floor((e1 - e0) / 0.5 + 1e-9)) + 1)] + [(end, EXPOSURE_FINALE)]
    curves.append(curve("exposure.trip", ramp, nd=4))
    for cid in ("hole", "wide", "swarm"):                    # placeholders until Task 7's meter
        curves.append(curve(f"exposure.{cid}", [(0, EXPOSURE[cid]), (end, EXPOSURE[cid])]))
    star_keys = [curve("layer.star.brightness", [(star, STAR_BRIGHTNESS), (star + 1, 0.0)]),
                 curve("layer.star.radiusKm", [(star, R_STAR_KM), (star + 1, STAR_RADIUS_FLOOR_KM)])]
    legacy = dict(cameras["surface"]); legacy.pop("attach")
    # the swarm (Plan 2): its layer, the camera's floating origin, and the slow-motion span from the swarm run's summary
    cameras["swarm"]["origin"] = "camera"
    slow = swarm_slow_motion(tl)
    if slow: cameras["swarm"]["timescale"] = [slow]
    proj = project_json(w, end, cameras=cameras, cam_curves=curves, star_keys=star_keys, timeline=tl)
    swarm_params = {"opacity": 1.0, "count": 3000, "crews": 460, "seed": 15,
                    "hx": R6(sw["station"][0], 9), "hy": R6(sw["station"][1], 9), "hz": R6(sw["station"][2], 9),
                    "arrive": tl["arrive"], "collapse": tl["collapse"], "free": R6(tl["enterA"] - 1), "freeTo": R6(tl["flat"] + 2),
                    "craftScale": SWARM_CRAFT_SCALE, "patchCrews": SWARM_PATCH_CREWS, "patchKm": SWARM_PATCH_KM}
    if V2_READY: swarm_params["craftSpan"] = SWARM_CRAFT_SPAN
    proj["layers"].append({"id": "swarm", "name": "Keystone swarm", "visible": True, "kind": "swarm", "path": _project_path(SWARM_ASSET), "target": "wh",
                           "params": swarm_params, "flybys": swarm_flybys(sw, tl)})
    proj["camera"] = legacy
    write_json(PROJECT, proj)

    # what the film is, printed
    trip_w = w["trip"]
    top = max(trip_w.vv) / C
    low = min((norm(sub(trip_w.at(t - split), P.at("planetbody", t))) - R_P) * UNIT_KM
              for t in [split + k / 240 for k in range(1, int((arrive - split) * 240))])
    hole_trip = min((norm(sub(P.at("bh", t), w["X_rest"])), t) for t in [m["exit"] + k / 240 for k in range(int(20 * 240))])
    pv = norm(P.vel("planetbody", m["pass_t"] + 10)) * UNIT_KM
    sv = ", ".join(f"{norm(P.vel('starbody', star - dt)) * UNIT_KM:.0f}" for dt in (60, 30, 10, 3, 1))
    print("[timeline] " + ", ".join(f"{k} {v:.3f}" for k, v in tl.items()))
    print(f"[timeline] calm: arrive → enterA {enterA - arrive:.3f} s; exit − predicted enterA {m['exit'] - w['T_enter']:+.4f} s")
    print(f"p = {m['p']:.1f} units = {m['p'] * UNIT_KM / 1e6:.4f} Mkm, {m['pass_t'] - m['exit']:.2f} s after exit; "
          f"star − pass {star - m['pass_t']:.2f} s")
    print("star miss by aim run: " + ", ".join(f"{x:.3f}" for x in misses) + " units")
    print(f"B {g['B_elev']:.2f}° above the departure point's horizon (psi {g['psi']:.0f}°)")
    print(f"trip: top speed {top:.4f} c; lowest clearance over the planet after the split {low:.2f} km (from the centre's radius)")
    print(f"the hole passes the trip camera at {hole_trip[0]:.2f} units = {hole_trip[0] / M_HOLE:.2f} M at {hole_trip[1]:.3f} s")
    print(f"planet {pv:.0f} km/s 10 s after the pass; star {sv} km/s at star − 60, 30, 10, 3 and 1 s")
    print(f"the star's kick, |Δv| between star − 60 s and star + 60 s: {star_kick(P, star):.0f} km/s")
    hv = ", ".join(f"{norm(P.vel('bh', t)) / C:.4f}" for t in (m["exit"] - 5, m["exit"] + 1, m["exit"] + 5, m["pass_t"], star - 5))
    print(f"the hole's speed (c) at exit − 5 s, exit + 1 s, exit + 5 s, the pass and star − 5 s: {hv}")
    print(f"[hole] offset {norm(h_off) / M_HOLE:.2f} M in bh's axes ({h_off[0]:.4f}, {h_off[1]:.4f}, {h_off[2]:.4f}); v̂ is {h_vtilt:.2f}° out of "
          f"the disk plane; the hole sits {HOLE_CAM_ELEV:.2f}° below the look (DG2, DN); it reaches the star "
          f"{HOLE_CAM_M * M_HOLE / norm(P.vel('bh', star - 5)):.3f} s after the hole")
    wf = [abs(F[2]) for F, _ in wide[1]]; sf = [abs(F[2]) for F, _ in swarm[1]]
    print(f"[wide] {WIDE_DIST:.0f} units out, fov {WIDE_FOV:.0f}°; the swing over pass + {WIDE_TURN[0]:.0f}…{WIDE_TURN[1]:.0f} s; "
          f"largest |F·ẑ| {max(wf):.3f}")
    print(f"[swarm] camera {SWARM_BACK_KM:.0f} km (proper; ψ = {sw['psi']:.4f}) from the station towards the star, {SWARM_CAM_H_KM:.0f} km up, fov {SWARM_WIDE_FOV:.0f}°; "
          f"accelerates {SWARM_ACCEL_FROM:.1f}–{SWARM_ACCEL_TO:.1f} s to {SWARM_END_H_KM:.1f} km above the border; "
          f"{len(FLYBY_PASSES)} flybys {FLYBY_PASSES[0][0]:.1f}–{FLYBY_PASSES[-1][1]:.2f} s; "
          f"{SWARM_PATCH_CREWS} crews in {SWARM_PATCH_KM:.0f} km; craft ×{SWARM_CRAFT_SCALE:g}; origin: camera" +
          ("" if V2_READY else " (v1 stand-in for Keystone v2)"))
    print(f"[swarm] station {SWARM_LAT:.0f}° from the exit pole, Δρ = {sw['d_rho']:.6f} units = {sw['d_rho'] * UNIT_KM:.3f} km for "
          f"{SWARM_KM:.1f} km proper; looks θ = " + ", ".join(f"{x:.1f}°" for x in sw["th"]) + f" (calm, exit point, centre, axis); "
          f"largest |F·ẑ| {max(sf):.3f}")
    if formation:
        write_formation(w, tl, proj, sw)
    return tl

# ═══════════════════════════════ main ═══════════════════════════════
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mograph", required=True, help="the mograph CLI dll")
    ap.add_argument("--stage", type=int, default=3, help="stop after this stage (1, 2 or 3)")
    ap.add_argument("--formation", action="store_true", help="also write gargantua-formation.json (RHI-2169)")
    ap.add_argument("--reuse-paths", action="store_true",
                    help="read the paths.json already written (from this same world) instead of running mograph paths")
    args = ap.parse_args()

    # Stage 1: the world
    w = build_world()
    g = w["g"]
    end_pred = w["t_star_pred"] + 60
    tl = dict(split=R6(g["t_dep"]), arrive=R6(w["T_arr"]), enterA=R6(w["T_enter"]), collapse=R6(w["T_enter"] + COLLAPSE_START),
              pinch=R6(w["T_enter"] + COLLAPSE_PINCH), flat=R6(w["T_enter"] + COLLAPSE_PINCH + SETTLE), star=R6(w["t_star_pred"]),
              end=R6(end_pred))
    write_json(PROJECT, project_json(w, end_pred, timeline=tl))
    print(f"[world] B {norm(g['B']):.1f} units from the planet, theta {g['theta']:.3f}°, psi {g['psi']:.0f}°, "
          f"B {g['B_elev']:.2f}° above the departure point's horizon; axis–planet {g['p']:.1f} units")
    print(f"[world] split {g['t_dep']:.3f} s, trip {w['trip'].bez.L:.1f} units in {w['trip'].duration:.3f} s, arrive {w['T_arr']:.3f} s, "
          f"T_enter {w['T_enter']:.3f} s (the hole starts {w['delay']:.4f} s nearer for the mouths' stretch), star (predicted) {w['t_star_pred']:.2f} s")
    if args.stage < 2: return

    # Stage 2: paths and aim
    offset = (0.0, 0.0, 0.0); misses = []
    for run in range(1, AIM_RUNS + 1):
        if args.reuse_paths and run == 1:
            # ast-grep-ignore: unchecked-throwing-call-python — our own paths file
            with open(PATHS) as fh: P = Paths(json.load(fh))
        else: P = run_paths(args.mograph)
        miss, t_star, k = star_miss(P); misses.append(norm(miss))
        print(f"[aim] run {run}: star miss {norm(miss):.3f} units ({norm(miss) / R_STAR:.4f} star radii) at {t_star:.3f} s, "
              f"vector ({miss[0]:.3f}, {miss[1]:.3f}, {miss[2]:.3f})")
        if norm(miss) < AIM_TOL: break
        if run == AIM_RUNS: raise SystemExit(f"the aim did not converge in {AIM_RUNS} runs")
        offset = sub(offset, miss)
        w = build_world(offset)
        write_json(PROJECT, project_json(w, end_pred, timeline=tl))
    m = measure(P, w)
    print(f"[aim] exit {m['exit']:.4f} s (crossed {m['crossed']:.4f} s, predicted enterA {w['T_enter']:.4f} s); "
          f"pass {m['pass_t']:.3f} s at {m['p']:.1f} units = {m['p'] * UNIT_KM / 1e6:.4f} Mkm; star {m['star']:.3f} s")
    if args.stage < 3: return

    # Stage 3: the cameras
    stage_cameras(w, P, m, misses, args.formation)

if __name__ == "__main__":
    main()
