#!/usr/bin/env python3
# ruff: noqa: E401, I001, E701, E702, SIM115, B905
"""Check a take's frames (standard library only): python3 -I films/gargantua/check_frames.py TAKE_DIR CAMERA [--skip t0:t1 ...]

For every TAKE_DIR/CAMERA/frames/NNNNNN.png: no NaN pixels (the kernel's NaN guard paints them magenta, 255/0/255), no
wholly black frame (every channel < 3), and no pop: a frame-to-frame jump in mean luminance more than 4× the median jump,
outside the given film-time spans (the escape key ±0.2 s, the slow-motion ramps). Film time per frame comes from
TAKE_DIR/CAMERA.timemap.json when there is one, else n/fps from takes.json. Prints exceptions with frame numbers and a
one-line verdict; exit code 1 if any check fails.
"""
import json, os, struct, sys, zlib


def read_png(path):
    """(width, height, channels, rows) of an 8-bit RGB/RGBA PNG; rows are bytes per row, unfiltered."""
    try:
        with open(path, "rb") as fh: data = fh.read()
    except OSError as e:
        raise OSError(f"{path}: {e}") from e
    if data[:8] != b"\x89PNG\r\n\x1a\n": raise ValueError(f"{path}: not a PNG")
    pos, idat, w, h, ch = 8, [], 0, 0, 3
    while pos < len(data):
        n, kind = struct.unpack(">I4s", data[pos:pos + 8]); body = data[pos + 8:pos + 8 + n]; pos += 12 + n
        if kind == b"IHDR":
            w, h, depth, ctype = struct.unpack(">IIBB", body[:10])
            if depth != 8 or ctype not in (2, 6): raise ValueError(f"{path}: {depth}-bit colour type {ctype} is not read here")
            ch = 3 if ctype == 2 else 4
        elif kind == b"IDAT": idat.append(body)
        elif kind == b"IEND": break
    raw = zlib.decompress(b"".join(idat)); stride = w * ch; rows = []; prev = bytearray(stride); i = 0
    for _ in range(h):
        f = raw[i]; line = bytearray(raw[i + 1:i + 1 + stride]); i += 1 + stride
        for x in range(stride):
            a = line[x - ch] if x >= ch else 0; b = prev[x]; c = prev[x - ch] if x >= ch else 0
            if f == 1: line[x] = (line[x] + a) & 255
            elif f == 2: line[x] = (line[x] + b) & 255
            elif f == 3: line[x] = (line[x] + (a + b) // 2) & 255
            elif f == 4:
                p = a + b - c; pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(bytes(line)); prev = line
    return w, h, ch, rows


def frame_stats(path):
    w, h, ch, rows = read_png(path)
    lum = 0.0; magenta = 0; mx = 0
    for r in rows:
        for x in range(0, w * ch, ch):
            R, G, B = r[x], r[x + 1], r[x + 2]
            lum += .2126 * R + .7152 * G + .0722 * B
            if R == 255 and G == 0 and B == 255: magenta += 1
            m = max(R, G, B)
            if m > mx: mx = m
    return lum / (w * h), magenta, mx


def main(argv):
    if len(argv) < 2: raise SystemExit(__doc__)
    take, cam = argv[0], argv[1]
    try:
        skips = [tuple(float(v) for v in s.split(":")) for s in argv[3::2]] if len(argv) > 2 and argv[2] == "--skip" else []
        with open(os.path.join(take, "takes.json")) as fh: fps = json.load(fh)["fps"]
        tmp = os.path.join(take, f"{cam}.timemap.json")
        if os.path.exists(tmp):
            with open(tmp) as fh: film = {round(t * fps): f for t, f in json.load(fh)["frames"]}
        else:
            film = None
        fdir = os.path.join(take, cam, "frames")
        names = sorted(n for n in os.listdir(fdir) if n.endswith(".png"))
    except (OSError, ValueError, KeyError) as e:
        raise SystemExit(f"{take} {cam}: {e}") from e
    rows, bad = [], []
    for name in names:
        n = int(name[:6]); lum, mag, mx = frame_stats(os.path.join(fdir, name))
        t = film[n] if film else n / fps
        rows.append((n, t, lum))
        if mag: bad.append(f"frame {n} (film {t:.3f} s): {mag} NaN (magenta) pixels")
        if mx < 3: bad.append(f"frame {n} (film {t:.3f} s): black")
    jumps = [abs(b[2] - a[2]) for a, b in zip(rows, rows[1:])]
    med = sorted(jumps)[len(jumps) // 2] if jumps else 0
    pops = 0
    for (a, b), j in zip(zip(rows, rows[1:]), jumps):
        if med > 0 and j > 4 * med and j > 1.0 and not any(s0 <= b[1] <= s1 or s0 <= a[1] <= s1 for s0, s1 in skips):
            bad.append(f"frame {b[0]} (film {b[1]:.3f} s): luminance jump {j:.2f} ({j / med:.1f}× the median {med:.3f})"); pops += 1
    for line in bad: print(line)
    print(f"{cam}: {len(rows)} frames checked; {sum('NaN' in b for b in bad)} with NaN pixels, {sum('black' in b for b in bad)} black, "
          f"{pops} pops (median jump {med:.3f}); mean luminance {min(r[2] for r in rows):.1f}–{max(r[2] for r in rows):.1f}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
