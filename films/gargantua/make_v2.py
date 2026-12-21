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
  orbit (RHI-2166, John 2026-12-21; plan 2026-12-21-orbit-opening, Rulings O1–O9): a time-lapse from above the orbital
  plane (n̂ = ŝ × v̂), looking straight down, 50° fov, 32 714 km from the planet (its disc 1/6 of the frame), riding with
  the star; the planet creeps in from the right at take 2 s and is centred at 7 s (×N, N found by the ray test against
  the past run, paths-past.json); then a quintic push-in (film time, C²) to a low pass 60 km up at 1.5 km/s, 60° round
  from the pole towards the star's side; the time-lapse eases (log-speed, take 15–17 s) to ×1, and film = take from
  17 s. The take starts at a negative film time (timeline orbitStart), written as the camera's "timescale".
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

TUNED (each value as used): PASS_MKM = 0.5 (measured p = 0.4783 Mkm, inside 0.45–0.55: unchanged); altitude() unchanged
(the surface camera's lowest clearance is 3.26 km, at 33.8 s); the orbit: ×59.17, take 0 at film −909.74 s, the push-in peaks at 119.6 km/s and 93.5 g (kinematic). The aim converges on its first run (miss 0.36 units).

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
# the orbit camera (RHI-2166, John 2026-12-21; plan 2026-12-21-orbit-opening, Rulings O3–O7): a time-lapse from above the
# orbital plane, the planet creeping in from the right, then a push-in to a low pass. Take seconds unless said otherwise.
ORBIT_FOVY = 50.0                        # vertical fov (4:3: 63.7° across)
ORBIT_ASPECT = 640 / 480
ORBIT_PLANET_FRAC = 1 / 6                # the planet's disc against the frame's width, at the start distance
ORBIT_ENTER, ORBIT_CENTRE = 2.0, 7.0     # the leading limb at the right edge; the centre at the frame's centre
ORBIT_EASE_FROM, ORBIT_LOW = 15.0, 17.0  # ×N to here, then ln(speed) eases to 0 (×1); film = take from ORBIT_LOW on
ORBIT_TRACK = (7.0, 8.5)                 # the look eases from straight down onto the planet's centre
ORBIT_LOOK_LOW = (12.5, 16.0)            # and from there onto the low pass's look
ORBIT_ALT_KM = 60.0                      # the low pass: height above the datum
ORBIT_GROUND_KMS = 1.5                   # and speed along its great circle
ORBIT_SWING, ORBIT_SWING_PSI = 60.0, 30.0   # its point at ORBIT_LOW: this far from the pole n̂, towards cos ψ (−v̂) + sin ψ ŝ
ORBIT_HORIZON_Y = 0.5                    # the horizon this far up the half-height
ORBIT_TAKE_RATE = 60                     # keys per take second until ORBIT_LOW (then KEY_RATE per film second)
ORBIT_MARGIN_KM = 25.0                   # take 0 clears the sphere R + 25 km (the test's)
PATHS_PAST = os.path.join(HERE, "paths-past.json")
PAST_FPS = 10
PAST_FROM = -2400.0                      # the backwards run (Ruling O1) covers the take's start with room
ORBIT_DLL = [None]                       # the mograph dll, for the past run (set by main)
HOVER_EASE = 20.0
SURFACE_FOV1 = 70.0
TRIP_LOOK_EASE = 3.0

STAR_BRIGHTNESS = 400.0
L_RATIO_5600 = 40.71
DISK_LUM_PER_BRIGHTNESS = 1.74
DISK_BRIGHTNESS = STAR_BRIGHTNESS * L_RATIO_5600 / DISK_LUM_PER_BRIGHTNESS
STARS_BRIGHTNESS = 3.5e-7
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
            {"id": "stars", "name": "Stars", "visible": True, "kind": "stars", "params": {"brightness": STARS_BRIGHTNESS}},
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
    with open(tmp, "w") as fh: json.dump(obj, fh, indent=1)
    os.replace(tmp, path)

# ═══════════════════════════════ paths ═══════════════════════════════
def run_paths(dll):
    cmd = ["dotnet", dll, "paths", PROJECT, "--layers", "planetbody,starbody,bh", "--fps", "30", "--to", f"{AIM_TO:g}", "--out", PATHS]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0: raise SystemExit(f"mograph paths failed ({r.returncode}):\n{r.stderr}")
    for line in r.stderr.splitlines():
        if line.startswith("[motion]") and any(k in line for k in ("went through", "came out", "event horizon", "singularity", "stalled")): print("  " + line)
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

# ═══════════════════════════════ the orbit camera (RHI-2166) ═══════════════════════════════
class PastPaths:
    """paths-past.json: the bodies before film time 0, from the backwards run (Ruling O1); t from t[0] < 0 to 0."""
    def __init__(self, j):
        self.fps = j["fps"]; L = j["layers"]; self.t = L["planetbody"]["t"]; self.t0 = self.t[0]
        self.x = {k: [tuple(p) for p in v["x"]] for k, v in L.items()}
        self.v = {k: [tuple(p) for p in v["v"]] for k, v in L.items()}
    def _k(self, t):
        h = 1.0 / self.fps; k = int(math.floor((t - self.t0) * self.fps)); k = max(0, min(k, len(self.t) - 2))
        return k, h, (t - self.t[k]) / h
    def at(self, layer, t):
        k, h, s = self._k(t)
        a, b, va, vb = self.x[layer][k], self.x[layer][k + 1], self.v[layer][k], self.v[layer][k + 1]
        s2, s3 = s * s, s * s * s
        return add(add(mul(a, 2 * s3 - 3 * s2 + 1), mul(va, (s3 - 2 * s2 + s) * h)), add(mul(b, -2 * s3 + 3 * s2), mul(vb, (s3 - s2) * h)))
    def vel(self, layer, t):
        k, h, s = self._k(t); return lerp3(self.v[layer][k], self.v[layer][k + 1], s)

def past_paths(P):
    """The planet and the star before 0 (Ruling O1): paths-past.json, run again unless it covers PAST_FROM and starts from
    this world (its t = 0 sample equal to paths.json's)."""
    def fits(j):
        L = j.get("layers", {})
        return all(k in L and L[k]["t"][0] <= PAST_FROM + 1e-9 and abs(L[k]["t"][-1]) < 1e-12
                   and norm(sub(tuple(L[k]["x"][-1]), P.x[k][0])) < 1e-9 for k in ("planetbody", "starbody"))
    if os.path.exists(PATHS_PAST):
        with open(PATHS_PAST) as fh: j = json.load(fh)
        if fits(j): return PastPaths(j)
    if ORBIT_DLL[0] is None: raise SystemExit("the orbit camera needs the past run: give --mograph")
    cmd = ["dotnet", ORBIT_DLL[0], "paths", PROJECT, "--layers", "planetbody,starbody", "--fps", str(PAST_FPS),
           "--from", f"{PAST_FROM:g}", "--to", "0", "--out", PATHS_PAST]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0: raise SystemExit(f"mograph paths (the past) failed ({r.returncode}):\n{r.stderr}")
    with open(PATHS_PAST) as fh: j = json.load(fh)
    if not fits(j): raise SystemExit("paths-past.json does not join paths.json at 0")
    return PastPaths(j)

def S5(x):
    x = clamp(x, 0.0, 1.0); return x * x * x * (x * (6 * x - 15) + 10)

class OrbitTimeMap:
    """Take seconds → film seconds (Ruling O5): speed ×n to ORBIT_EASE_FROM, ln(speed) easing by a smootherstep to 0 at
    ORBIT_LOW, the identity after (film = take from ORBIT_LOW on)."""
    STEP = 1e-3
    def __init__(self, n):
        self.n = n; m = int(round(ORBIT_LOW / self.STEP))
        self.f = [0.0] * (m + 1); self.f[m] = ORBIT_LOW
        for k in range(m - 1, -1, -1):
            self.f[k] = self.f[k + 1] - 0.5 * (self.speed(k * self.STEP) + self.speed((k + 1) * self.STEP)) * self.STEP
        self.start = self.f[0]
    def speed(self, u):
        if u <= ORBIT_EASE_FROM: return self.n
        if u >= ORBIT_LOW: return 1.0
        return math.exp(math.log(self.n) * (1 - S5((u - ORBIT_EASE_FROM) / (ORBIT_LOW - ORBIT_EASE_FROM))))
    def film(self, u):
        if u >= ORBIT_LOW: return u
        x = max(u, 0.0) / self.STEP; k = min(int(x), len(self.f) - 2); s = x - k
        return self.f[k] * (1 - s) + self.f[k + 1] * s

def orbit_camera(w, P, end):
    """The orbit camera (attached to planetbody; Rulings O3–O7). Returns the key times (film), pos (planet-frame offsets),
    look, fov, and what it is (the time map, its beats, its numbers)."""
    PP = past_paths(P)
    def X(layer, t): return P.at(layer, t) if t >= 0 else PP.at(layer, t)
    def Vel(layer, t): return P.vel(layer, t) if t >= 0 else PP.vel(layer, t)
    s_hat, v_hat = w["s_hat"], w["v_hat"]
    n_hat = nrm(cross(s_hat, v_hat))                          # O3: the world-up side of the orbital plane
    F_down = mul(n_hat, -1.0)
    tanY = math.tan(math.radians(ORBIT_FOVY / 2)); tanX = tanY * ORBIT_ASPECT
    D = R_P / (ORBIT_PLANET_FRAC * tanX)                      # O4
    def q(f): return sub(X("planetbody", f), X("starbody", f))          # the planet against the star
    def rel(f, f7): return sub(sub(q(f), q(f7)), mul(n_hat, D))         # the planet from the camera (riding with the star)
    def limb_gap(n):
        tm = OrbitTimeMap(n); f2, f7 = tm.film(ORBIT_ENTER), tm.film(ORBIT_CENTRE)
        d = rel(f2, f7); dperp = sub(d, mul(n_hat, dot(d, n_hat)))
        phi = math.atan2(norm(dperp), -dot(d, n_hat))
        return phi - math.asin(R_P / norm(d)) - math.atan(tanX)
    lo, hi = 5.0, 400.0
    for _ in range(60):
        mid = (lo + hi) / 2
        if limb_gap(mid) < 0: lo = mid
        else: hi = mid
    N = (lo + hi) / 2; tm = OrbitTimeMap(N)
    f0, f2, f7 = tm.start, tm.film(ORBIT_ENTER), tm.film(ORBIT_CENTRE)
    if f0 < PAST_FROM + 5: raise SystemExit(f"the orbit take starts at {f0:.1f} s, before the past run ({PAST_FROM:g} s)")
    d2 = rel(f2, f7); right = nrm(sub(d2, mul(n_hat, dot(d2, n_hat))))  # it enters from the right
    U_open = cross(right, F_down)

    # the opening: riding with the star (O4); its state at take 7 s starts the push-in
    def o_open(f): return add(mul(sub(q(f), q(f7)), -1.0), mul(n_hat, D))
    e = 1.0
    v7 = mul(sub(Vel("planetbody", f7), Vel("starbody", f7)), -1.0)
    a7 = mul(sub(sub(Vel("planetbody", f7 + e), Vel("starbody", f7 + e)), sub(Vel("planetbody", f7 - e), Vel("starbody", f7 - e))), -1 / (2 * e))
    # the low pass (O7)
    rho = R_P + ORBIT_ALT_KM * KM; vg = ORBIT_GROUND_KMS * KM; om = vg / rho
    th, ps = math.radians(ORBIT_SWING), math.radians(ORBIT_SWING_PSI)
    side = add(mul(v_hat, -math.cos(ps)), mul(s_hat, math.sin(ps)))
    e_end = add(mul(n_hat, math.cos(th)), mul(side, math.sin(th)))
    t_end = add(mul(n_hat, -math.sin(th)), mul(side, math.cos(th)))
    def low(f):
        a = om * (f - ORBIT_LOW); r_hat = add(mul(e_end, math.cos(a)), mul(t_end, math.sin(a)))
        fwd = add(mul(e_end, -math.sin(a)), mul(t_end, math.cos(a)))
        return mul(r_hat, rho), r_hat, fwd
    p1, _, _ = low(ORBIT_LOW); v1 = mul(t_end, vg); a1 = mul(e_end, -vg * om)
    # the push-in (O6): a quintic Hermite in film time, C² at both ends
    T = ORBIT_LOW - f7; p0 = o_open(f7)
    def push(f):
        x = (f - f7) / T
        h = (1 - 10 * x ** 3 + 15 * x ** 4 - 6 * x ** 5, x - 6 * x ** 3 + 8 * x ** 4 - 3 * x ** 5, .5 * x * x - 1.5 * x ** 3 + 1.5 * x ** 4 - .5 * x ** 5,
             10 * x ** 3 - 15 * x ** 4 + 6 * x ** 5, -4 * x ** 3 + 7 * x ** 4 - 3 * x ** 5, .5 * x ** 3 - x ** 4 + .5 * x ** 5)
        out = (0.0, 0.0, 0.0)
        for k, vec in zip(h, (p0, mul(v7, T), mul(a7, T * T), p1, mul(v1, T), mul(a1, T * T))): out = add(out, mul(vec, k))
        return out
    def offset(f): return o_open(f) if f <= f7 else push(f) if f < ORBIT_LOW else low(f)[0]
    dip = math.acos(R_P / rho); beta = dip + math.atan(ORBIT_HORIZON_Y * tanY)
    def low_look(f):
        _, r_hat, fwd = low(f)
        return add(mul(fwd, math.cos(beta)), mul(r_hat, -math.sin(beta))), add(mul(fwd, math.sin(beta)), mul(r_hat, math.cos(beta)))
    def blend(L1, L2, k):
        F = nrm(slerp(L1[0], L2[0], k)); U = slerp(L1[1], L2[1], k); return F, nrm(sub(U, mul(F, dot(U, F))))
    def look_at(u, f, o):
        F = nrm(mul(o, -1.0)); L_track = (F, nrm(sub(U_open, mul(F, dot(U_open, F)))) if abs(dot(F, U_open)) < .999 else U_open)
        L = blend((F_down, U_open), L_track, S5((u - ORBIT_TRACK[0]) / (ORBIT_TRACK[1] - ORBIT_TRACK[0])))
        return blend(L, low_look(f), S5((u - ORBIT_LOOK_LOW[0]) / (ORBIT_LOOK_LOW[1] - ORBIT_LOOK_LOW[0])))
    # keys: every 1/ORBIT_TAKE_RATE s of take to ORBIT_LOW (dense where the time-lapse is fast), then KEY_RATE in film time
    us = [k / ORBIT_TAKE_RATE for k in range(int(ORBIT_LOW * ORBIT_TAKE_RATE) + 1)]
    ots = [tm.film(u) for u in us] + [t for t in key_times(end) if t > ORBIT_LOW + 1e-9]
    pos, look, fov = [], [], []
    for k, f in enumerate(ots):
        u = us[k] if k < len(us) else f
        o = offset(f)
        pos.append(o)                                         # a rest-frame offset: CameraOn contracts it as it does the planet
        look.append(look_at(u, f, o)); fov.append(ORBIT_FOVY)
    # what it is
    fs = [f7 + T * k / 20000 for k in range(20001)]; dt = T / 20000
    pts = [push(f) for f in fs]
    vmax = max((norm(sub(pts[k + 1], pts[k - 1])) / (2 * dt), fs[k]) for k in range(1, 20000))
    amax = max((norm(add(sub(pts[k + 1], mul(pts[k], 2)), pts[k - 1])) / dt ** 2, fs[k]) for k in range(1, 20000))
    altmin = min(norm(p) - R_P for p in pts) * UNIT_KM
    info = dict(n=N, start=f0, enter=f2, centre=f7, low=ORBIT_LOW, D=D, n_hat=n_hat, right=right, tm=tm,
                vmax=vmax[0] * UNIT_KM, vmax_t=vmax[1], amax=amax[0] * UNIT_KM * 1000, amax_t=amax[1], altmin=altmin,
                rel7=norm(v7) * UNIT_KM, sun_el=math.degrees(math.asin(dot(e_end, s_hat))),
                sun_az=angle(sub(s_hat, mul(e_end, dot(s_hat, e_end))), t_end), offset=offset, look=look_at, us=us)
    orbit_check(P, PP, info, ots, pos, look)
    return ots, pos, look, fov, info

def orbit_check(P, PP, info, ots, pos, look):
    """The orbit opening's ray test, as FilmV2ProjectTests makes it (flat pinhole, 640×480): no planet at take 0; the first
    hit at take ≈ ORBIT_ENTER at the right edge; the centre at the frame's centre at ORBIT_CENTRE; the frame's centre on the
    planet from ORBIT_CENTRE on; the push-in never below the low pass. Stops on a failure."""
    tm = info["tm"]
    def cam(u):
        f = tm.film(u); o = info["offset"](f); F, U = info["look"](u, f, o); return o, F, U
    def hits(u, cols, rows, r):
        o, F, U = cam(u); Rt = cross(F, U)
        for j in rows:
            for i in cols:
                if hit_sphere(o, ray(F, Rt, U, ORBIT_FOVY, i, j, 640, 480), (0.0, 0.0, 0.0), r) is not None: return (i, j)
        return None
    if hits(0.0, range(640), range(480), R_P + ORBIT_MARGIN_KM * KM): raise SystemExit("the orbit take's first frame shows the planet")
    first = None
    for k in range(0, 301):
        u = 1.0 + k / 100
        hit = hits(u, range(600, 640), range(0, 480, 4), R_P)
        if hit: first = (u, hit); break
    if first is None or abs(first[0] - ORBIT_ENTER) > 0.1 or first[1][0] < 630:
        raise SystemExit(f"the planet does not enter at the right edge at {ORBIT_ENTER} s: {first}")
    o, F, U = cam(ORBIT_CENTRE); c = mul(o, -1.0); Rt = cross(F, U); z = dot(c, F)
    tY = math.tan(math.radians(ORBIT_FOVY / 2))
    x, y = dot(c, Rt) / z / (tY * ORBIT_ASPECT), dot(c, U) / z / tY
    if abs(x) > 0.05 or abs(y) > 0.05: raise SystemExit(f"the planet is not centred at {ORBIT_CENTRE} s: ({x:.3f}, {y:.3f})")
    for k in range(int((ORBIT_LOW - ORBIT_CENTRE) * 20) + 1):
        u = ORBIT_CENTRE + k / 20; o, F, U = cam(u)
        if hit_sphere(o, F, (0.0, 0.0, 0.0), R_P) is None: raise SystemExit(f"the orbit frame's centre is off the planet at take {u:.2f} s")
    if info["altmin"] < ORBIT_ALT_KM - 0.5: raise SystemExit(f"the push-in dips to {info['altmin']:.1f} km, under the low pass")
    info["first"] = first; info["centred"] = (x, y)
    alts = ", ".join(f"{u:g}: {(norm(cam(u)[0]) - R_P) * UNIT_KM:.0f}" for u in (7, 9, 11, 12, 13, 14, 15, 16, 17))
    print(f"[orbit] ×{info['n']:.2f} time-lapse; take 0 = film {info['start']:.2f} s, enter (take {first[0]:.2f}) film {tm.film(first[0]):.2f}, "
          f"centre film {info['centre']:.2f} s ({x:+.4f}, {y:+.4f}); start {info['D'] * UNIT_KM:.0f} km from the centre")
    print(f"[orbit] the planet against the star at take 7: {info['rel7']:.2f} km/s; push-in peak {info['vmax']:.1f} km/s at film {info['vmax_t']:.0f} s, "
          f"peak {info['amax']:.0f} m/s² ({info['amax'] / 9.80665:.1f} g) at film {info['amax_t']:.0f} s; lowest {info['altmin']:.2f} km")
    print(f"[orbit] altitude (km) by take second: {alts}; the low pass's star {info['sun_el']:.1f}° up, {info['sun_az']:.1f}° off the track")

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
    pos, look, fov = [], [], []
    for t in ts:
        th = theta(t)
        pos.append(station); look.append((F(th), F(th + 90.0))); fov.append(SWARM_FOV)
    return pos, look, fov, dict(station=station, d_rho=d_rho, n_s=n_s, th=(th_calm, th_exit, th_centre, th_axis))

def stage_cameras(w, P, m, misses):
    g = w["g"]; split = g["t_dep"]
    # the trip starts where the planet has the low pass at the split (the hole's pull has moved the planet a little)
    w["trip"] = Trip(add(P.at("planetbody", split), g["dep"]), g["up_dep"], w["X_rest"])
    arrive = split + w["trip"].duration
    star = m["star"]; end = star + 60.0
    enterA = m["crossed"]
    for k, t in enumerate(P.t):
        if norm(sub(P.x["bh"][k], g["A"])) < MOUTH_R / 2: enterA = min(enterA, t); break
    ts = key_times(end, [split])
    *o, orb = orbit_camera(w, P, end); ots = o.pop(0)
    surf = surface_track(w, P, ts, split)
    reveal = star_reveal(w, P, ts, split, surf)
    tl = dict(reveal=R6(reveal), split=R6(split), arrive=R6(arrive), enterA=R6(enterA), exit=R6(m["exit"]),
              collapse=R6(w["T_enter"] + COLLAPSE_START), pinch=R6(w["T_enter"] + COLLAPSE_PINCH),
              flat=R6(w["T_enter"] + COLLAPSE_PINCH + SETTLE), **{"pass": R6(m["pass_t"])}, star=R6(star), end=R6(end))
    trip = trip_track(w, P, ts, split, surf, m["exit"])
    *hole, h_vtilt = hole_camera(w, P, ts)
    h_off = hole[0][0]
    wide = wide_camera(w, P, ts, m["pass_t"], star)
    *swarm, sw = swarm_camera(w, ts, tl)
    curves, cameras = [], {}
    for cid, (pos, look, fov), cts, attach in (("orbit", o, ots, "planetbody"), ("surface", surf, ts, "planetbody"),
                                               ("trip", trip, ts, "planetbody"), ("hole", hole, ts, "bh"),
                                               ("wide", wide, ts, "planetbody"), ("swarm", swarm, ts, None)):
        cc, rest = cam_curves(cid, cts, pos, look, fov, fixed=[split], attach=attach)
        curves += cc; cameras[cid] = rest
    curves.append(curve("exposure.orbit", [(orb["start"], EXPOSURE["orbit"]), (end, EXPOSURE["orbit"])]))
    cameras["orbit"]["timescale"] = [{"from": R6(orb["start"]), "to": ORBIT_LOW, "speed": R6(orb["n"]), "easeIn": 0.0,
                                      "easeOut": ORBIT_LOW - ORBIT_EASE_FROM, "shape": "log", "easeUnit": "take", "start": R6(orb["start"])}]
    tl.update(orbitStart=R6(orb["start"]), orbitEnter=R6(orb["enter"]), orbitCentre=R6(orb["centre"]), orbitLow=ORBIT_LOW)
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
    proj = project_json(w, end, cameras=cameras, cam_curves=curves, star_keys=star_keys, timeline=tl)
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
    print(f"[swarm] station {SWARM_LAT:.0f}° from the exit pole, Δρ = {sw['d_rho']:.6f} units = {sw['d_rho'] * UNIT_KM:.3f} km for "
          f"{SWARM_KM:.1f} km proper; looks θ = " + ", ".join(f"{x:.1f}°" for x in sw["th"]) + f" (calm, exit point, centre, axis); "
          f"largest |F·ẑ| {max(sf):.3f}")
    return tl

# ═══════════════════════════════ main ═══════════════════════════════
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--mograph", required=True, help="the mograph CLI dll")
    ap.add_argument("--stage", type=int, default=3, help="stop after this stage (1, 2 or 3)")
    ap.add_argument("--reuse-paths", action="store_true",
                    help="read the paths.json already written (from this same world) instead of running mograph paths")
    args = ap.parse_args()
    ORBIT_DLL[0] = args.mograph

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
    stage_cameras(w, P, m, misses)

if __name__ == "__main__":
    main()
