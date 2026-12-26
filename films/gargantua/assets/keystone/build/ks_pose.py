# ks_pose.py: freeze one frame of an action into a static pose, then apply overrides
# (used for the close-up detail still; the actions themselves are untouched).
import bpy, math


def apply_state(action, frame, pose=None, props=None):
    sc = bpy.context.scene
    rig = bpy.data.objects["KS_Rig"]
    rig.animation_data.action = bpy.data.actions[action]
    if rig.animation_data.action_slot is None:
        rig.animation_data.action_slot = rig.animation_data.action.slots[0]
    sc.frame_set(int(frame))
    rots = {pb.name: tuple(pb.rotation_euler) for pb in rig.pose.bones}
    locs = {pb.name: tuple(pb.location) for pb in rig.pose.bones}
    vals = {k: float(rig[k]) for k in ("charge", "burn", "pulse", "rcs", "heat", "shell")}
    rig.animation_data.action = None
    for n, r in rots.items():
        rig.pose.bones[n].rotation_euler = r
        rig.pose.bones[n].location = locs[n]
    for n, r in (pose or {}).items():
        rig.pose.bones[n].rotation_euler = tuple(math.radians(x) for x in r)
    vals.update(props or {})
    for k, v in vals.items():
        rig[k] = v
    rig.update_tag()
    bpy.context.view_layer.update()
    return vals
