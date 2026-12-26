# ks_actions.py: the four Keystone actions (24 fps, frame 0 = t 0 s), keyed on bones and rig properties.
import bpy, math
from bpy_extras import anim_utils
from ks_lib import FPS

PROPS = ("charge", "burn", "pulse", "rcs", "heat", "shell")
LINEAR_PROPS = ("pulse", "burn", "rcs", "shell")
S = math.sin
TAU = 2 * math.pi

# event times in seconds (also written to keystone_channels.json)
EVENTS = {
    "KS_idle": {"loop": True, "rcs_bursts": [0.42, 1.67, 2.58, 3.5]},
    "KS_brace_charge_pulse": {"arms_braced": 1.0, "ignition": 1.0, "steady_burn": 1.5, "petals_open": 2.5,
                              "pulse": 4.5, "cutoff": 4.6, "petals_closed": 5.8, "arms_relaxed": 6.0},
    "KS_escape_burn": {"ignition": 0.25, "full_burn": 0.5, "arms_folded": 0.75},
    "KS_flameout": {"sputter_start": 0.0, "flameout": 0.95, "tumble_start": 0.35},
}


def all_bones(rig):
    return [pb.name for pb in rig.pose.bones if not pb.name.startswith(("sh_", "el_"))]


def zero_pose(rig):
    return {b: (0.0, 0.0, 0.0) for b in all_bones(rig)}


def idle_pose(rig, t=0.0):
    p = zero_pose(rig)
    w = TAU * t
    for i in range(1, 5):
        ph = i * 1.7
        p[f"shoulder_{i}"] = (-20 + 2.0 * S(w + ph), 0, 3.0 * S(w + ph * 1.3))
        p[f"forearm_{i}"] = (65 + 3.0 * S(w + ph * 0.7), 0, 0)
        p[f"wrist_{i}"] = (35 + 4.0 * S(w + ph * 2.1), 0, 5.0 * S(w + ph * 0.5))
    p["rad_R"] = (0, 3.0 * S(w), 0)
    p["rad_L"] = (0, 3.0 * S(w), 0)
    p["collar"] = (0, 1.5 * S(w), 0)
    p["engine_gimbal"] = (0.6 * S(w + 1.0), 0, 0.6 * S(w))
    return p


def brace_pose(rig, jitter=0.0):
    p = zero_pose(rig)
    for i in range(1, 5):
        p[f"shoulder_{i}"] = (8 + jitter * S(i * 2.3), 0, 0)
        p[f"forearm_{i}"] = (22, 0, 0)
        p[f"wrist_{i}"] = (60 - jitter * S(i * 2.3), 0, jitter * 0.5 * S(i))
    return p


def escape_pose(rig, k=0.0):
    p = zero_pose(rig)
    for i in range(1, 5):
        p[f"shoulder_{i}"] = (72 + k * S(i * 1.9), 0, 0)
        p[f"forearm_{i}"] = (14, 0, 0)
        p[f"wrist_{i}"] = (4 - k * S(i * 1.9), 0, 0)
    p["rad_R"] = (0, 0, -25)
    p["rad_L"] = (0, 0, -25)
    return p


def with_(p, **kw):
    q = dict(p)
    for k, v in kw.items():
        q[k] = v
    return q


class Keyer:
    def __init__(self, rig, name, frames):
        self.rig = rig
        act = bpy.data.actions.get(name)
        if act:
            bpy.data.actions.remove(act)
        act = bpy.data.actions.new(name)
        act.use_fake_user = True
        rig.animation_data_create()
        rig.animation_data.action = act
        self.act = act
        self.frames = frames
        self.loc = {}

    def pose(self, f, p, root_loc=None, root_rot=None, body_loc=None):
        rig = self.rig
        for b, r in p.items():
            pb = rig.pose.bones[b]
            pb.rotation_euler = tuple(math.radians(x) for x in r)
            pb.keyframe_insert("rotation_euler", frame=f, group=b)
        for b, v in (("root", root_loc), ("body", body_loc)):
            pb = rig.pose.bones[b]
            pb.location = v if v is not None else (0, 0, 0)
            pb.keyframe_insert("location", frame=f, group=b)
        if root_rot is not None:
            rig.pose.bones["root"].rotation_euler = tuple(math.radians(x) for x in root_rot)
            rig.pose.bones["root"].keyframe_insert("rotation_euler", frame=f, group="root")

    def prop(self, name, keys):
        for f, v in keys:
            self.rig[name] = float(v)
            self.rig.keyframe_insert(f'["{name}"]', frame=f, group="controls")

    def finish(self, cyclic=False):
        act = self.act
        act.use_frame_range = True
        act.frame_start, act.frame_end = self.frames
        act.use_cyclic = cyclic
        slot = self.rig.animation_data.action_slot
        cb = anim_utils.action_get_channelbag_for_slot(act, slot)
        for fc in cb.fcurves:
            lin = any(fc.data_path == f'["{p}"]' for p in LINEAR_PROPS)
            for kp in fc.keyframe_points:
                if lin:
                    kp.interpolation = 'LINEAR'
                else:
                    kp.interpolation = 'BEZIER'
                    kp.handle_left_type = kp.handle_right_type = 'AUTO_CLAMPED'
            fc.update()
        return act


def s2f(t):
    return round(t * FPS, 3)


def make_idle(rig):
    k = Keyer(rig, "KS_idle", (0, 96))
    for j in range(9):
        t = j / 8
        k.pose(s2f(4 * t), idle_pose(rig, t))
    rcs = [(0, 0)]
    for t0, dur in ((0.42, 0.25), (1.67, 0.17), (2.58, 0.33), (3.5, 0.17)):
        rcs += [(s2f(t0), 0), (s2f(t0 + 0.04), 1.0), (s2f(t0 + dur - 0.04), 0.85), (s2f(t0 + dur), 0)]
    rcs += [(96, 0)]
    k.prop("rcs", rcs)
    k.prop("charge", [(0, 0.04), (96, 0.04)])
    k.prop("heat", [(0, 0.2), (96, 0.2)])
    for p in ("burn", "pulse", "shell"):
        k.prop(p, [(0, 0), (96, 0)])
    return k.finish(cyclic=True)


def make_brace(rig):
    k = Keyer(rig, "KS_brace_charge_pulse", (0, 144))
    idle0 = idle_pose(rig, 0)
    k.pose(0, idle0)
    br = brace_pose(rig)
    k.pose(s2f(1.0), br)
    # steady burn: small station-keeping trims of the pods and engine gimbal; petals open 1.5-2.5 s
    for j, t in enumerate((1.5, 2.0, 2.5, 3.0, 3.5, 4.0, 4.45)):
        p = brace_pose(rig, jitter=1.5 * S(j * 1.3))
        op = 0.0 if t <= 1.5 else min(1.0, (t - 1.5) / 1.0)
        op = op * op * (3 - 2 * op)
        for q in range(1, 7):
            p[f"petal_{q}"] = (105 * op, 0, 0)
        p["engine_gimbal"] = (0.8 * S(j * 2.1), 0, 0.8 * S(j * 1.7))
        k.pose(s2f(t), p)
    # the pulse: recoil jolt on the body, absorbed by the braced thrust
    pp = brace_pose(rig)
    for q in range(1, 7):
        pp[f"petal_{q}"] = (105, 0, 0)
    k.pose(s2f(4.5), pp)
    k.pose(s2f(4.56), pp, body_loc=(0, -0.035, 0))
    k.pose(s2f(4.7), pp, body_loc=(0, 0.008, 0))
    k.pose(s2f(4.8), pp)
    # cut-off, petals close 4.8-5.8 s, arms relax to idle by 6 s
    for t in (5.1, 5.45, 5.8):
        a = (t - 4.8) / 1.0
        a = a * a * (3 - 2 * a)
        p = {}
        for b in idle0:
            p[b] = tuple(x0 * (1 - a) + x1 * a for x0, x1 in zip(pp[b], idle0[b]))
        for q in range(1, 7):
            p[f"petal_{q}"] = (105 * (1 - a), 0, 0)
        k.pose(s2f(t), p)
    k.pose(s2f(6.0), idle0)
    # rig properties
    k.prop("burn", [(0, 0), (s2f(1.0), 0), (s2f(1.06), 0.35), (s2f(1.12), 0.12), (s2f(1.2), 0.6), (s2f(1.27), 0.42),
                    (s2f(1.36), 0.82), (s2f(1.5), 0.9), (s2f(2.5), 0.88), (s2f(3.5), 0.91), (s2f(4.5), 0.9),
                    (s2f(4.6), 0.9), (s2f(4.72), 0.0), (144, 0.0)])
    k.prop("charge", [(0, 0.04), (s2f(1.5), 0.08), (s2f(3.0), 0.45), (s2f(4.0), 0.85), (s2f(4.42), 1.0), (s2f(4.5), 1.0),
                      (s2f(4.56), 0.12), (s2f(5.2), 0.04), (144, 0.04)])
    k.prop("pulse", [(0, 0), (s2f(4.49), 0), (s2f(4.5), 1.0), (s2f(4.54), 0.55), (s2f(4.58), 0.12), (s2f(4.6), 0.0), (144, 0)])
    k.prop("shell", [(0, 0), (s2f(4.49), 0), (s2f(4.5), 0.004), (s2f(4.75), 0.35), (s2f(5.1), 0.7), (s2f(5.5), 1.0),
                     (s2f(5.52), 0.0), (144, 0)])
    k.prop("heat", [(0, 0.2), (s2f(1.5), 0.24), (s2f(3.0), 0.6), (s2f(4.4), 0.95), (s2f(4.6), 0.97), (s2f(5.2), 0.85),
                    (144, 0.72)])
    k.prop("rcs", [(0, 0), (s2f(0.3), 0), (s2f(0.34), 0.9), (s2f(0.55), 0.8), (s2f(0.6), 0), (s2f(2.2), 0), (s2f(2.24), 0.5),
                   (s2f(2.4), 0), (s2f(4.62), 0), (s2f(4.66), 1.0), (s2f(5.0), 0.8), (s2f(5.05), 0), (144, 0)])
    return k.finish()


def make_escape(rig):
    k = Keyer(rig, "KS_escape_burn", (0, 96))
    idle0 = idle_pose(rig, 0)
    k.pose(0, idle0)
    e = escape_pose(rig)
    mid = {b: tuple(0.5 * (a + c) for a, c in zip(idle0[b], e[b])) for b in idle0}
    k.pose(s2f(0.35), mid)
    for j, t in enumerate((0.75, 1.5, 2.25, 3.0, 3.5, 4.0)):
        p = escape_pose(rig, k=1.2 * S(j * 1.9))
        p["engine_gimbal"] = (2.5 * S(j * 2.2), 0, 2.0 * S(j * 1.4 + 0.5))
        k.pose(s2f(t), p)
    k.prop("burn", [(0, 0), (s2f(0.25), 0), (s2f(0.3), 0.5), (s2f(0.36), 0.3), (s2f(0.45), 0.85), (s2f(0.5), 1.0),
                    (s2f(1.5), 0.98), (s2f(2.5), 1.0), (s2f(3.5), 0.97), (96, 1.0)])
    k.prop("heat", [(0, 0.3), (s2f(1.0), 0.55), (s2f(2.5), 0.85), (96, 1.0)])
    k.prop("rcs", [(0, 0), (s2f(0.6), 0), (s2f(0.64), 1), (s2f(0.9), 1), (s2f(0.95), 0), (s2f(2.1), 0), (s2f(2.14), 1),
                   (s2f(2.4), 0.9), (s2f(2.45), 0), (s2f(3.3), 0), (s2f(3.34), 1), (s2f(3.5), 0), (96, 0)])
    k.prop("charge", [(0, 0.04), (s2f(0.5), 0.0), (96, 0.0)])
    for p in ("pulse", "shell"):
        k.prop(p, [(0, 0), (96, 0)])
    return k.finish()


def make_flameout(rig):
    k = Keyer(rig, "KS_flameout", (0, 48))
    e = escape_pose(rig)
    k.pose(0, e)
    # arms go limp: actuators unpowered, joints swing on their own momentum and settle loosely
    limp_targets = []
    for t, a, osc in ((0.5, 0.35, 1.0), (1.0, 0.75, -0.6), (1.5, 0.95, 0.3), (2.0, 1.0, 0.0)):
        p = {}
        for b in e:
            p[b] = e[b]
        for i in range(1, 5):
            r = S(i * 2.7)
            target_sh = 40 + 12 * r
            target_fa = 48 + 18 * S(i * 1.3)
            target_wr = 28 - 20 * r
            p[f"shoulder_{i}"] = (e[f"shoulder_{i}"][0] * (1 - a) + target_sh * a + 6 * osc * r, 0, 8 * a * S(i))
            p[f"forearm_{i}"] = (e[f"forearm_{i}"][0] * (1 - a) + target_fa * a - 8 * osc, 0, 0)
            p[f"wrist_{i}"] = (e[f"wrist_{i}"][0] * (1 - a) + target_wr * a + 10 * osc, 0, 15 * a * S(i * 0.7))
        for q in range(1, 7):
            p[f"petal_{q}"] = (14 * a * (0.6 + 0.4 * S(q * 1.1) ** 2), 0, 0)
        p["engine_gimbal"] = (5 * a, 0, -3 * a)
        p["rad_R"] = (0, 6 * a, -25 + 9 * a + 4 * osc)
        p["rad_L"] = (0, -4 * a, -25 + 7 * a - 4 * osc)
        # slow tumble starts ~0.35 s: angle grows ~ t^2
        tt = max(0.0, t - 0.35)
        rot = (6.0 * tt * tt, 1.5 * tt * tt, 3.0 * tt * tt)
        k.pose(s2f(t), p, root_rot=rot, root_loc=(0, -0.08 * t * t, 0.03 * t * t))
    k.pose(0, e, root_rot=(0, 0, 0))
    k.prop("burn", [(0, 1.0), (s2f(0.12), 0.55), (s2f(0.2), 0.85), (s2f(0.33), 0.2), (s2f(0.42), 0.62), (s2f(0.54), 0.05),
                    (s2f(0.62), 0.38), (s2f(0.75), 0.0), (s2f(0.87), 0.14), (s2f(0.95), 0.0), (48, 0.0)])
    k.prop("heat", [(0, 1.0), (48, 0.9)])
    k.prop("rcs", [(0, 0), (s2f(0.25), 0), (s2f(0.29), 0.7), (s2f(0.45), 0.4), (s2f(0.5), 0), (48, 0)])
    for p in ("charge", "pulse", "shell"):
        k.prop(p, [(0, 0), (48, 0)])
    return k.finish()


def run(ks_model=None):
    rig = bpy.data.objects["KS_Rig"]
    acts = [make_idle(rig), make_brace(rig), make_escape(rig), make_flameout(rig)]
    rig.animation_data.action = bpy.data.actions["KS_idle"]
    sc = bpy.context.scene
    sc.frame_start, sc.frame_end = 0, 96
    sc.frame_set(0)
    return {a.name: [list(a.frame_range), len(a.layers[0].strips[0].channelbags[0].fcurves) if a.layers else 0] for a in acts}
