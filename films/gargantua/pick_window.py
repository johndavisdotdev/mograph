#!/usr/bin/env python3
"""Pick the 3 s window with the most visible, bursting craft: python3 -I films/gargantua/pick_window.py VISIBLE.json [--out W.json]

VISIBLE.json comes from `mograph swarm --visible` (columns frame, take, film, inFrame, read, bursting). Only windows in
the calm (film ≤ --before, default enterA = 95 s) count: the lore's bursts hold the wormhole open. Score: the number of
craft frames that read and are bursting (burn or pulse > 5 %); ties go to the most that read. Prints the winner and
writes it to --out.
"""
import argparse
import json


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("visible")
    ap.add_argument("--before", type=float, default=95.0)
    ap.add_argument("--seconds", type=float, default=3.0)
    ap.add_argument("--out")
    a = ap.parse_args()
    try:
        with open(a.visible) as fh:
            v = json.load(fh)
    except (OSError, ValueError) as e:
        raise SystemExit(f"{a.visible}: {e}") from e
    fps = v["fps"]
    rows = [r for r in v["frames"] if r[2] <= a.before]
    n = int(round(a.seconds * fps))
    best = None
    for i in range(len(rows) - n + 1):
        w = rows[i:i + n]
        score = (sum(r[5] for r in w), sum(r[4] for r in w))
        if best is None or score > best[0]:
            best = (score, w)
    if best is None:
        raise SystemExit("no window in the calm")
    (score, w) = best
    out = {"inFilm": w[0][2], "outFilm": w[-1][2] + 1 / fps, "inTake": w[0][1], "outTake": w[-1][1] + 1 / fps,
           "frames": len(w), "fps": fps, "burstingMean": score[0] / len(w), "readMean": score[1] / len(w),
           "burstingMax": max(r[5] for r in w), "readMax": max(r[4] for r in w),
           "perFrame": [{"film": r[2], "read": r[4], "bursting": r[5], "inFrame": r[3]} for r in w]}
    if a.out:
        try:
            with open(a.out, "w") as fh:
                json.dump(out, fh, indent=1)
        except OSError as e:
            raise SystemExit(f"{a.out}: {e}") from e
    print(f"window {out['inFilm']:.3f}–{out['outFilm']:.3f} s film ({out['inTake']:.3f}–{out['outTake']:.3f} s take): "
          f"{len(w)} frames at {fps} fps; {out['burstingMean']:.0f} bursting (max {out['burstingMax']}), "
          f"{out['readMean']:.0f} reading (max {out['readMax']}), of {w[0][3]} in frame")


if __name__ == "__main__":
    main()
