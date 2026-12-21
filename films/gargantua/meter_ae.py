#!/usr/bin/env python3
"""Per-camera auto-exposure for Gargantua v2, metered from the renderer itself (standard library only).

Ported from ~/Movies/Mograph/gargantua/full/meter_ae.py (the first film's trip and finale meter), with numpy taken
out and one meter per camera.

  python3 -I films/gargantua/meter_ae.py probes
      writes meter/probe{14,1,-12}.json: copies of gargantua-v2.json whose scene.exposure and every exposure and
      exposure.<id> curve hold one constant key (14, 1 or −12).
  python3 -I films/gargantua/meter_ae.py keep OLD.json [ID,ID]
      copies every camera's exposure.<id> keys from OLD (a metered project) into gargantua-v2.json, except the cameras
      named: after make_v2.py re-blocks only those (RHI-2166: the orbit), the others keep their meter.
  python3 -I films/gargantua/meter_ae.py meter ROOT [ID,ID]
      (with ids: only those cameras are metered, the others' keys are left as they are; a take with a time map, its
      ROOT/probe<e>/<id>.timemap.json beside the frames, is metered on its take clock: Ruling O10)
      reads ROOT/probe{e}/<id>/frames/*.png (rendered by `mograph takes … --fps 3`), merges the three probes into
      scene luminance per pixel, meters each frame, lags the result like a camera's auto-exposure and writes the
      exposure.<id> keys (linear, 15 fps) into gargantua-v2.json; every intermediate goes to meter/ae.json.

The merge: ACES and the 2.2 gamma are inverted (by a table over the 16-bit display codes), and each pixel comes from
the most exposed probe that does not clip it (display value < 0.92 in every channel). A pixel clipped in every probe
takes the least exposed probe's value, which is then a lower bound.

The meter is a camera's matrix meter with highlight protection only: the brightest 0.5 % of the frame may not go past
4 before the tone curve (about 95 % white), and the camera does not open past the low pass's +6.5 (CAP). The key
(log-average to mid-grey) is recorded but not used: a key-metered AE opens to about +13 on the dark side and every
frame is then the red dwarf's veiling glare (the first film's ruling).
  target = clamp(min(e_hl, CAP)),  e_hl = log2(HL_LEVEL / (0.9 · p99.5))
The exposure lags the target at first order: time constant 1 s opening, 0.33 s closing.

Camera range in the engine's terms (calibration: the 3100 K star's mean disc, 400 units = 3.94e7 cd/m², so 1 unit =
9.86e4 cd/m²; mid-grey at EV100 is 0.125·2^EV cd/m²): expo = 17.27 − EV100.
  Most open: EV100 −7 (1/15 s, f/1.4, high ISO), so expo ≤ 24.27.
  Most closed: EV100 +21 (1/8000 s, f/16, ISO 100) plus a variable ND of up to 9 stops, so EV100 30 and expo ≥ −12.73.
"""
import copy, json, math, os, subprocess, sys
from array import array

HERE = os.path.dirname(os.path.abspath(__file__))
PROJECT = os.path.join(HERE, "gargantua-v2.json")
METER = os.path.join(HERE, "meter")

PROBES = (14, 1, -12)
EXPO_MIN, EXPO_MAX = 17.27 - 30, 17.27 + 7
# Ruling EC: the hole camera carries up to 12 stops of ND, because its disk clips even at −12. It gets a deeper probe
# and a lower floor; every other camera keeps PROBES and EXPO_MIN.
PROBES_BY_CAMERA = {"hole": (14, 1, -12, -24)}
EXPO_MIN_BY_CAMERA = {"hole": 17.27 - 42}
# Ruling O10 (RHI-2166): the orbit take opens on empty starfield (John: "2 seconds of empty, starfield space"), so its
# camera may open past the low pass's +6.5, up to the camera's own limit; every other camera keeps CAP
CAP_BY_CAMERA = {"orbit": EXPO_MAX}
STARLIGHT = 1e-6                        # a frame whose brightest 0.5 % is below this holds only starlight (the star layer is 3.5e-7)
CAP_UNTIL = {"orbit": "star"}           # the lifted cap holds until the star's placeholder fade (a timeline beat, film = take
                                        # there); after it the frame is black, and the AE must not open on nothing
ALL_PROBES = tuple(sorted({e for ps in (PROBES, *PROBES_BY_CAMERA.values()) for e in ps}, reverse=True))
TAU_OPEN, TAU_CLOSE = 1.0, 0.33        # s: opens at about 1 s; closes about 3x faster to protect highlights
KEY, HL_FRAC, HL_LEVEL, CAP = 0.18, 0.005, 4, 6.5
CLIP = 0.92                             # display value at which a probe's pixel counts as clipped
FPS_PROBE, FPS_KEYS = 3, 15
EPS = 1e-10
# from when each camera is metered: surface and trip hold the low pass's +6.5 until the split, so their keys are the
# same up to it and `mograph takes` still shares those frames
METER_FROM = {"orbit": 0.0, "hole": 0.0, "wide": 0.0, "swarm": 0.0, "surface": "split", "trip": "split"}
REC = (0.2126, 0.7152, 0.0722)


def aces(x):
    """The renderer's ACES fit (Kerr.metal), before the clamp and gamma."""
    return x * (2.51 * x + .03) / (x * (2.43 * x + .59) + .14)


def aces_inv(y):
    """The fit's inverse on [0, 2.51/2.43): the positive root of (2.51 − 2.43y)x² + (.03 − .59y)x − .14y = 0."""
    if y <= 0: return 0.0
    a, b, c = 2.51 - 2.43 * y, .03 - .59 * y, -.14 * y
    if a <= 0: return math.inf
    d = math.sqrt(b * b - 4 * a * c)
    # (−b + d) / 2a, in the form that does not cancel when b > 0
    return (-b + d) / (2 * a) if b <= 0 else (-2 * c) / (b + d)


def _lut(e):
    """Scene radiance per channel for each 16-bit display code at exposure e: the table that inverts gamma and ACES."""
    k = 1.0 / (0.9 * 2.0 ** e)
    return [aces_inv((v / 65535) ** 2.2) * k for v in range(65536)]


_LUTS = {}
def _lut_for(e):
    if e not in _LUTS: _LUTS[e] = _lut(e)
    return _LUTS[e]


def merge(probe_pixels):
    """probe_pixels: {exposure: array('H') of rgb48 for one frame} → scene luminance per pixel (list of floats)."""
    order = sorted(probe_pixels, reverse=True)           # most exposed first
    least = order[-1]
    luts = [(_lut_for(e), probe_pixels[e]) for e in order]
    thr = CLIP * 65535
    n = len(probe_pixels[least]) // 3
    out = [0.0] * n
    for i in range(n):
        j = 3 * i
        for lut, px in luts:
            r, g, b = px[j], px[j + 1], px[j + 2]
            if r < thr and g < thr and b < thr:
                out[i] = REC[0] * lut[r] + REC[1] * lut[g] + REC[2] * lut[b]
                break
        else:
            lut, px = luts[-1]
            out[i] = REC[0] * lut[px[j]] + REC[1] * lut[px[j + 1]] + REC[2] * lut[px[j + 2]]
    return out


def quantile(sorted_vals, q):
    """numpy's default (linear) quantile of an ascending list."""
    pos = (len(sorted_vals) - 1) * q
    lo = int(math.floor(pos)); hi = min(lo + 1, len(sorted_vals) - 1)
    return sorted_vals[lo] + (sorted_vals[hi] - sorted_vals[lo]) * (pos - lo)


def probes_for(camera): return PROBES_BY_CAMERA.get(camera, PROBES)
def expo_min(camera): return EXPO_MIN_BY_CAMERA.get(camera, EXPO_MIN)
def cap(camera, t=None, timeline=None, p_hl=None):
    """The camera's most open exposure: CAP; for the orbit (Ruling O10) EXPO_MAX on a frame of starlight alone (nothing
    lit in it), before the star's placeholder fade."""
    if p_hl is not None and p_hl >= STARLIGHT: return CAP
    until = CAP_UNTIL.get(camera)
    if isinstance(until, str): until = (timeline or {}).get(until)
    if t is not None and until is not None and t >= until: return CAP
    return CAP_BY_CAMERA.get(camera, CAP)


def clamp(e, camera=None): return min(max(e, expo_min(camera)), EXPO_MAX)


def stats(lums, camera=None, t=None, timeline=None):
    """The meter's readings for one frame: log-average, p99.5, e_key, e_hl and the target."""
    s = sorted(lums)
    p_hl = quantile(s, 1 - HL_FRAC)
    logavg = math.exp(sum(math.log(v + EPS) for v in s) / len(s))
    e_key = math.log2(KEY / (0.9 * logavg))
    e_hl = math.log2(HL_LEVEL / (0.9 * max(p_hl, 1e-30)))
    return {"logavg": logavg, "p99.5": p_hl, "e_key": e_key, "e_hl": e_hl, "target": clamp(min(e_hl, cap(camera, t, timeline, p_hl)), camera)}


def target(lums, camera=None):
    """The exposure a frame asks for: highlight protection, capped at CAP, clamped to the camera's range."""
    return stats(lums, camera)["target"]


def _interp(ts, vs, t):
    if t <= ts[0]: return vs[0]
    if t >= ts[-1]: return vs[-1]
    lo, hi = 0, len(ts) - 1
    while hi - lo > 1:
        mid = (lo + hi) // 2
        if ts[mid] <= t: lo = mid
        else: hi = mid
    return vs[lo] + (vs[hi] - vs[lo]) * (t - ts[lo]) / (ts[hi] - ts[lo])


def lag(times, targets, start_ev, fps, t0=None, t1=None):
    """A first-order auto-exposure following targets (linear between times, flat outside), integrated on the film
    clock's grid k/fps from t0 to t1 (default: the first and last time). Returns [(t, ev)], starting at start_ev."""
    t0 = times[0] if t0 is None else t0
    t1 = times[-1] if t1 is None else t1
    k0, k1 = math.ceil(t0 * fps - 1e-9), math.floor(t1 * fps + 1e-9)
    a_open, a_close = 1 - math.exp(-(1 / fps) / TAU_OPEN), 1 - math.exp(-(1 / fps) / TAU_CLOSE)
    out, cur = [], float(start_ev)
    for k in range(k0, k1 + 1):
        t = k / fps
        out.append((t, cur))
        g = _interp(times, targets, t)
        cur += (g - cur) * (a_open if g > cur else a_close)
    return out


def meter_from(camera, split):
    v = METER_FROM[camera]
    return split if v == "split" else v


def camera_keys(camera, times, targets, split, end):
    """A camera's exposure keys: linear, on the 15 fps grid from its METER_FROM to end (plus end itself).
    Cameras metered from 0 start on their first target; surface and trip hold CAP until the split."""
    start = meter_from(camera, split)
    keys = []
    if start > 0:
        keys.append({"t": 0.0, "v": CAP, "interp": "linear"})
        ev0 = CAP
    else:
        ev0 = round(targets[0], 4)
    pts = lag(times, targets, ev0, FPS_KEYS, start, end)
    if pts[-1][0] < end - 1e-9:
        last_t, last_v = pts[-1]
        g = _interp(times, targets, last_t)
        a = 1 - math.exp(-(end - last_t) / (TAU_OPEN if g > last_v else TAU_CLOSE))
        pts.append((end, last_v + (g - last_v) * a))
    for t, v in pts:
        keys.append({"t": round(t, 6), "v": round(v, 4), "interp": "linear"})
    return keys


def film_keys(keys, frames):
    """Ruling O10: a time-mapped take (a time-lapse) is metered and lagged on its own take clock, frame by frame; its keys
    then go to the film times those take times show, read from the take's <camera>.timemap.json frames [take, film]
    (linear between them)."""
    ts = [f[0] for f in frames]
    fs = [f[1] for f in frames]
    def film(t):                                         # past either end of the frames, at film speed
        if t > ts[-1]: return fs[-1] + (t - ts[-1])
        if t < ts[0]: return fs[0] + (t - ts[0])
        return _interp(ts, fs, t)
    return [dict(k, t=round(film(k["t"]), 6)) for k in keys]


def probe_project(proj, e):
    """A copy of the project with scene.exposure and every exposure / exposure.<id> curve held at e."""
    p = copy.deepcopy(proj)
    p["scene"]["exposure"] = e
    for c in p["animation"]["curves"]:
        if c["id"] == "exposure" or c["id"].startswith("exposure."):
            c["keys"] = [{"t": 0.0, "v": float(e), "interp": "linear"}]
    return p


def _dump(obj, path):
    tmp = path + ".tmp"
    with open(tmp, "w") as fh: json.dump(obj, fh, indent=1)
    os.replace(tmp, path)


def write_probes():
    proj = json.load(open(PROJECT))
    os.makedirs(METER, exist_ok=True)
    for e in ALL_PROBES:
        path = os.path.join(METER, f"probe{e}.json")
        _dump(probe_project(proj, e), path)
        print(path)


IEND = bytes.fromhex("0000000049454e44ae426082")
def _complete(path):
    try:
        with open(path, "rb") as fh:
            fh.seek(-12, 2)
            return fh.read(12) == IEND
    except OSError:
        return False


def decode(frames_dir, start, count, w, h):
    """count frames from start, as rgb48 arrays (one per frame)."""
    raw = subprocess.run(["ffmpeg", "-v", "error", "-framerate", str(FPS_PROBE), "-start_number", str(start),
                          "-i", os.path.join(frames_dir, "%06d.png"), "-f", "rawvideo", "-pix_fmt", "rgb48le", "-"],
                         capture_output=True, check=True).stdout
    a = array("H"); a.frombytes(raw)
    if sys.byteorder != "little": a.byteswap()
    per = w * h * 3
    if len(a) < per * count:
        raise SystemExit(f"{frames_dir}: ffmpeg gave {len(a) // per} frames from {start}, {count} expected")
    return [a[i * per:(i + 1) * per] for i in range(count)]


def meter(root, only=None):
    proj = json.load(open(PROJECT))
    split, end = proj["timeline"]["split"], proj["timeline"]["end"]
    sizes = set()
    # the probes the metered cameras use (with ids given, only theirs need be on disk)
    used = ALL_PROBES if not only else tuple(sorted({e for c in only for e in probes_for(c)}, reverse=True))
    for e in used:
        man = json.load(open(os.path.join(root, f"probe{e}", "takes.json")))
        if man["fps"] != FPS_PROBE: raise SystemExit(f"probe{e} is at {man['fps']} fps, not {FPS_PROBE}")
        sizes.add((man["width"], man["height"]))
    if len(sizes) != 1: raise SystemExit(f"the probes differ in size: {sorted(sizes)}")
    (w, h), = sizes
    last = math.ceil(end * FPS_PROBE - 1e-9) - 1            # the last probe frame inside the film
    curves = {c["id"]: c for c in proj["animation"]["curves"]}
    ae = {"probes": list(PROBES), "size": [w, h], "fps_probe": FPS_PROBE, "fps_keys": FPS_KEYS, "split": split,
          "end": end, "probes_by_camera": {k: list(v) for k, v in PROBES_BY_CAMERA.items()},
          "expo_min_by_camera": EXPO_MIN_BY_CAMERA, "constants": {"EXPO_MIN": EXPO_MIN, "EXPO_MAX": EXPO_MAX, "TAU_OPEN": TAU_OPEN,
          "TAU_CLOSE": TAU_CLOSE, "KEY": KEY, "HL_FRAC": HL_FRAC, "HL_LEVEL": HL_LEVEL, "CAP": CAP, "CLIP": CLIP},
          "cameras": {}}
    for cid in proj["cameras"]:
        if only and cid not in only:
            continue
        first = math.ceil(meter_from(cid, split) * FPS_PROBE - 1e-9)
        probes = probes_for(cid)
        dirs = {e: os.path.join(root, f"probe{e}", cid, "frames") for e in probes}
        missing = [(e, n) for n in range(first, last + 1) for e in probes
                   if not _complete(os.path.join(dirs[e], f"{n:06d}.png"))]
        if missing: raise SystemExit(f"{cid}: probe{missing[0][0]} frame {missing[0][1]} is missing or incomplete")
        count = last - first + 1
        px = {e: decode(dirs[e], first, count, w, h) for e in probes}
        rows = {k: [] for k in ("t", "logavg", "p99.5", "e_key", "e_hl", "target", "clipped")}
        thr = CLIP * 65535
        for i in range(count):
            frame = {e: px[e][i] for e in probes}
            lums = merge(frame)
            s = stats(lums, cid, (first + i) / FPS_PROBE, proj["timeline"])
            low = frame[min(probes)]
            clipped = sum(1 for j in range(0, len(low), 3) if low[j] >= thr or low[j + 1] >= thr or low[j + 2] >= thr)
            rows["t"].append((first + i) / FPS_PROBE)
            for k in ("logavg", "p99.5", "e_key", "e_hl", "target"): rows[k].append(s[k])
            rows["clipped"].append(clipped / (w * h))
        # a time-mapped take (Ruling O10): the AE runs on take time, then the keys move to film time
        tm_path = os.path.join(root, f"probe{probes[0]}", f"{cid}.timemap.json")
        frames = None
        if os.path.exists(tm_path):
            with open(tm_path) as fh:
                frames = json.load(fh)["frames"]
        take_end = end if frames is None else end - (frames[-1][1] - frames[-1][0])
        keys = camera_keys(cid, rows["t"], rows["target"], split, take_end)
        if frames is not None:
            keys = film_keys(keys, frames)
        curves[f"exposure.{cid}"]["keys"] = keys
        rows["keys_t"] = [k["t"] for k in keys]; rows["keys_v"] = [k["v"] for k in keys]
        ae["cameras"][cid] = rows
        vs = [k["v"] for k in keys if k["t"] >= meter_from(cid, split)]
        print(f"{cid}: {count} frames from {first / FPS_PROBE:.2f} s; exposure {min(vs):+.2f} … {max(vs):+.2f}; "
              f"{len(keys)} keys; clipped in every probe up to {100 * max(rows['clipped']):.2f} % of a frame",
              file=sys.stderr)
    os.makedirs(METER, exist_ok=True)
    _dump(ae, os.path.join(METER, "ae.json"))
    _dump(proj, PROJECT)


def keep_exposure(proj, old, skip):
    """RHI-2166: the exposure.<id> curves of a camera re-blocked elsewhere are metered again; every other camera keeps the
    keys the meter wrote before (old), which make_v2.py's regeneration replaced with placeholders. Returns the kept ids."""
    before = {c["id"]: c for c in old["animation"]["curves"]}
    kept = []
    for c in proj["animation"]["curves"]:
        cid = c["id"][len("exposure."):] if c["id"].startswith("exposure.") else None
        if cid is None or cid in skip or cid not in old.get("cameras", {}) or c["id"] not in before:
            continue
        c["keys"] = copy.deepcopy(before[c["id"]]["keys"])
        kept.append(cid)
    return kept


if __name__ == "__main__":
    if sys.argv[1:] == ["probes"]: write_probes()
    elif len(sys.argv) == 3 and sys.argv[1] == "meter": meter(sys.argv[2])
    elif len(sys.argv) == 4 and sys.argv[1] == "meter": meter(sys.argv[2], tuple(sys.argv[3].split(",")))
    elif len(sys.argv) >= 3 and sys.argv[1] == "keep":
        # meter_ae.py keep OLD.json [ID,ID]: keep every camera's metered exposure from OLD but those named
        with open(PROJECT) as fh:
            proj = json.load(fh)
        with open(sys.argv[2]) as fh:
            old = json.load(fh)
        kept = keep_exposure(proj, old, tuple(sys.argv[3].split(",")) if len(sys.argv) > 3 else ())
        _dump(proj, PROJECT)
        print("kept the metered exposure of " + ", ".join(kept), file=sys.stderr)
    else: raise SystemExit("usage: meter_ae.py probes | meter ROOT [ID,ID] | keep OLD.json [ID,ID]")
