#!/usr/bin/env python3
"""Tests for meter_ae.py (standard library only). Run: python3 -I films/gargantua/test_meter_ae.py

-I leaves this folder off sys.path, so meter_ae.py is loaded by its absolute path."""
import copy, importlib.util, math, os, unittest
from array import array

HERE = os.path.dirname(os.path.abspath(__file__))
_spec = importlib.util.spec_from_file_location("meter_ae", os.path.join(HERE, "meter_ae.py"))
m = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(m)


def display(lin, e):
    """What the renderer writes for scene radiance lin at exposure e, as a 16-bit code."""
    y = m.aces(lin * 0.9 * 2.0 ** e)
    return round(min(max(y, 0.0), 1.0) ** (1 / 2.2) * 65535)


def evaluate(keys, t):
    """A linear curve's value at t, held flat outside its keys (as AnimationCurve does)."""
    if t <= keys[0]["t"]: return keys[0]["v"]
    for a, b in zip(keys, keys[1:]):
        if t <= b["t"]:
            return a["v"] + (b["v"] - a["v"]) * (t - a["t"]) / (b["t"] - a["t"])
    return keys[-1]["v"]


class MeterTests(unittest.TestCase):
    def test_constants_are_the_old_meters(self):
        self.assertEqual(m.PROBES, (14, 1, -12))
        self.assertAlmostEqual(m.EXPO_MIN, 17.27 - 30)
        self.assertAlmostEqual(m.EXPO_MAX, 17.27 + 7)
        self.assertEqual((m.TAU_OPEN, m.TAU_CLOSE), (1.0, 0.33))
        self.assertEqual((m.KEY, m.HL_FRAC, m.HL_LEVEL, m.CAP), (0.18, 0.005, 4, 6.5))

    def test_aces_inverse_round_trips(self):
        for k in range(0, 601):
            x = 10 ** (-4 + 6 * k / 600)                      # 1e-4 … 100
            self.assertLessEqual(abs(m.aces_inv(m.aces(x)) - x), 1e-6 * max(1.0, x), x)

    def test_merge_takes_the_most_exposed_unclipped_probe(self):
        # pixel 0: dim, unclipped in every probe → +14's reading; pixel 1: clips at +14 and +1 → −12's;
        # pixel 2: clips at +14 only → +1's; pixel 3: clipped everywhere → the least exposed probe's (−12) value
        scene = [1e-5, 50.0, 1e-2, 1e9]
        probes = {}
        for e in m.PROBES:
            a = array("H")
            for lin in scene: a.extend([display(lin, e)] * 3)
            probes[e] = a
        lum = m.merge(probes)
        self.assertEqual(len(lum), 4)
        for i in range(3):
            self.assertAlmostEqual(lum[i] / scene[i], 1.0, delta=0.02, msg=i)
        # each pixel's value is exactly what its chosen probe says
        def says(e, i): return m.aces_inv((probes[e][3 * i] / 65535) ** 2.2) / (0.9 * 2.0 ** e)
        for i, e in ((0, 14), (1, -12), (2, 1), (3, -12)):
            self.assertAlmostEqual(lum[i] / says(e, i), 1.0, places=12, msg=(i, e))

    def test_hole_has_an_nd_probe_and_floor_the_others_do_not(self):
        # Ruling EC: the hole camera carries 12 stops of ND: a −24 probe and a floor of 17.27 − 42
        self.assertEqual(m.probes_for("hole"), (14, 1, -12, -24))
        for cid in ("orbit", "surface", "trip", "wide", "swarm"):
            self.assertEqual(m.probes_for(cid), (14, 1, -12), cid)
            self.assertAlmostEqual(m.expo_min(cid), 17.27 - 30)
        self.assertAlmostEqual(m.expo_min("hole"), 17.27 - 42)
        self.assertEqual(m.ALL_PROBES, (14, 1, -12, -24))
        self.assertEqual(m.target([1e12] * 100, "hole"), 17.27 - 42)   # clamped to the ND floor
        self.assertEqual(m.target([1e12] * 100, "wide"), m.EXPO_MIN)

    def test_hole_merge_uses_minus_24_when_minus_12_clips(self):
        scene = [1e5, 1e-2]                        # the disk clips at −12 but not at −24; a dim pixel stays at +1
        def frame(cid):
            out = {}
            for e in m.probes_for(cid):
                a = array("H")
                for lin in scene: a.extend([display(lin, e)] * 3)
                out[e] = a
            return out
        hole = m.merge(frame("hole"))
        self.assertAlmostEqual(hole[0] / scene[0], 1.0, delta=0.02)
        self.assertAlmostEqual(hole[1] / scene[1], 1.0, delta=0.02)
        wide = frame("wide")
        self.assertNotIn(-24, wide)                 # a non-hole merge never sees −24
        self.assertLess(m.merge(wide)[0], scene[0] / 2)   # …and so reads the clipped disk as a lower bound

    def test_target_protects_highlights_and_caps(self):
        dark = [1e-6] * 1000
        self.assertEqual(m.target(dark), m.CAP)                     # nothing bright: held at the cap
        bright = [1e-6] * 990 + [1000.0] * 10                       # 1 % of the frame at 1000
        want = math.log2(m.HL_LEVEL / (0.9 * 1000.0))
        self.assertAlmostEqual(m.target(bright), want, places=6)
        self.assertEqual(m.target([1e12] * 100), m.EXPO_MIN)        # clamped to what the camera can do

    def test_lag_opens_in_one_second_and_closes_in_a_third(self):
        up = m.lag([0.0, 10.0], [4.0, 4.0], 0.0, 15)
        keys = [{"t": t, "v": v} for t, v in up]
        self.assertAlmostEqual(keys[1]["t"] - keys[0]["t"], 1 / 15, places=9)
        self.assertAlmostEqual(evaluate(keys, 1.0) / 4.0, 1 - math.exp(-1), delta=0.02)
        down = m.lag([0.0, 10.0], [-4.0, -4.0], 0.0, 15)
        keys = [{"t": t, "v": v} for t, v in down]
        self.assertAlmostEqual(evaluate(keys, 0.33) / -4.0, 1 - math.exp(-1), delta=0.02)
        self.assertEqual(up[0], (0.0, 0.0))                          # starts where it was

    def test_surface_and_trip_keys_agree_until_the_split(self):
        split = 45.573707
        self.assertEqual(m.meter_from("surface", split), split)
        self.assertEqual(m.meter_from("trip", split), split)
        for cid in ("orbit", "hole", "wide", "swarm"): self.assertEqual(m.meter_from(cid, split), 0.0)
        ts = [split + k / 3 for k in range(1, 30)]
        ks = m.camera_keys("surface", ts, [-3.0] * len(ts), split, 60.0)
        kt = m.camera_keys("trip", ts, [5.0] * len(ts), split, 60.0)
        for k in range(0, int(split * 240) + 1):
            t = k / 240
            self.assertEqual(evaluate(ks, t), m.CAP, t)
            self.assertEqual(evaluate(kt, t), m.CAP, t)
        self.assertEqual([k for k in ks if k["t"] <= split], [k for k in kt if k["t"] <= split])
        self.assertLess(evaluate(ks, 59.0), -2.5)                    # and after it they part
        self.assertAlmostEqual(evaluate(kt, 59.0), 5.0, delta=0.1)
        self.assertAlmostEqual(ks[-1]["t"], 60.0, places=6)
        for k in ks: self.assertEqual(k["interp"], "linear")

    def test_a_camera_metered_from_zero_starts_on_its_target(self):
        ts = [k / 3 for k in range(0, 31)]
        keys = m.camera_keys("wide", ts, [-2.0] * len(ts), 45.573707, 10.0)
        self.assertEqual(keys[0]["t"], 0.0)
        self.assertEqual(keys[0]["v"], -2.0)

    def test_probe_projects_hold_one_exposure(self):
        proj = {"scene": {"exposure": 6.5}, "animation": {"curves": [
            {"id": "exposure", "keys": [{"t": 0, "v": 1, "interp": "linear"}, {"t": 5, "v": 2, "interp": "linear"}]},
            {"id": "exposure.wide", "keys": [{"t": 0, "v": -6, "interp": "linear"}]},
            {"id": "exposure.trip", "keys": [{"t": 0, "v": 6.5, "interp": "linear"}, {"t": 9, "v": -12.5, "interp": "linear"}]},
            {"id": "cam.wide.x", "keys": [{"t": 0, "v": 3, "interp": "linear"}]},
            {"id": "layer.star.brightness", "keys": [{"t": 0, "v": 400, "interp": "linear"}]}]}}
        before = copy.deepcopy(proj)
        for e in m.PROBES:
            p = m.probe_project(proj, e)
            self.assertEqual(p["scene"]["exposure"], e)
            for c in p["animation"]["curves"]:
                if c["id"] == "exposure" or c["id"].startswith("exposure."):
                    self.assertEqual(c["keys"], [{"t": 0.0, "v": float(e), "interp": "linear"}], c["id"])
            self.assertEqual([c for c in p["animation"]["curves"] if not c["id"].startswith("exposure")],
                             [c for c in before["animation"]["curves"] if not c["id"].startswith("exposure")])
        self.assertEqual(proj, before)                                    # the project itself is untouched


    def test_keep_copies_the_metered_exposure_of_every_camera_but_those_named(self):
        old = {"cameras": {"orbit": {}, "surface": {}}, "animation": {"curves": [
            {"id": "exposure.orbit", "keys": [{"t": 0.0, "v": 1.0, "interp": "linear"}, {"t": 1.0, "v": 2.0, "interp": "linear"}]},
            {"id": "exposure.surface", "keys": [{"t": 0.0, "v": 3.0, "interp": "linear"}, {"t": 1.0, "v": 4.0, "interp": "linear"}]}]}}
        new = copy.deepcopy(old)
        for c in new["animation"]["curves"]:
            c["keys"] = [{"t": 0.0, "v": 6.5, "interp": "linear"}]
        kept = m.keep_exposure(new, old, ("orbit",))
        self.assertEqual(kept, ["surface"])
        by = {c["id"]: c["keys"] for c in new["animation"]["curves"]}
        self.assertEqual([k["v"] for k in by["exposure.surface"]], [3.0, 4.0])
        self.assertEqual([k["v"] for k in by["exposure.orbit"]], [6.5])

    def test_the_orbit_opens_past_the_cap_on_an_empty_starfield(self):
        # Ruling O10: a starfield-only frame (p99.5 tiny) meters far past +6.5 for the orbit, and to CAP for the others
        lums = [1e-9] * 4800
        self.assertGreater(m.target(lums, "orbit"), 15)
        self.assertAlmostEqual(m.target(lums, "surface"), m.CAP)
        tl = {"star": 274.0}
        self.assertAlmostEqual(m.stats(lums, "orbit", 274.0, tl)["target"], m.CAP)   # after the star's fade: CAP again
        self.assertGreater(m.stats(lums, "orbit", 273.9, tl)["target"], 15)
        lit = [1e-9] * 4700 + [2e-3] * 100                                          # a sunlit planet in the frame: CAP
        self.assertAlmostEqual(m.stats(lit, "orbit", 7.0, tl)["target"], m.CAP)

    def test_keys_of_a_time_mapped_take_land_on_film_time(self):
        # take seconds 0..4 over film -100..-60 (x10) then 1:1 from take 4 = film 4 (a jump the map does not have, but
        # the interpolation only reads the frames it is given)
        frames = [[k / 3, -100 + 10 * k / 3] for k in range(13)] + [[4 + k / 3, 4 + k / 3] for k in range(1, 7)]
        keys = [{"t": 0.0, "v": 1.0, "interp": "linear"}, {"t": 1.5, "v": 2.0, "interp": "linear"}, {"t": 5.0, "v": 3.0, "interp": "linear"}]
        out = m.film_keys(keys, frames)
        self.assertEqual([k["t"] for k in out], [-100.0, -85.0, 5.0])
        self.assertEqual([k["v"] for k in out], [1.0, 2.0, 3.0])
        self.assertEqual(m.film_keys([{"t": 7.5, "v": 1.0}], frames)[0]["t"], 7.5)      # past the last frame: film speed

if __name__ == "__main__":
    unittest.main(verbosity=1)
