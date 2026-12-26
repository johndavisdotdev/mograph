# ks_export.py: export keystone.glb + keystone_channels.json, then re-import the glb into an
# empty file and verify joints, clips and skinning.
#   blender -b keystone.blend -P build/ks_export.py
# Runs on a throwaway copy of the scene in a background process (nothing is saved back).
import bpy, json, sys, os, math
from bpy_extras import anim_utils

ROOT = os.environ.get("KEYSTONE_ROOT") or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BUILD = ROOT + "/build"
sys.path.insert(0, BUILD)
import ks_actions

GLB = ROOT + "/keystone.glb"
CHAN = ROOT + "/keystone_channels.json"
PROPS = ("charge", "burn", "pulse", "rcs", "heat", "shell")
ACTIONS = ("KS_idle", "KS_brace_charge_pulse", "KS_escape_burn", "KS_flameout")
FPS_SRC, FPS_OUT = 24.0, 30.0

rig = bpy.data.objects["KS_Rig"]
sc = bpy.context.scene
report = {}

# ------------------------------------------------------------ channels JSON (sampled from the F-curves)
chan = {"fps": FPS_OUT, "source_fps": FPS_SRC, "properties": list(PROPS),
        "note": "Rig custom properties (0..1) that drive materials/FX in Blender. glTF carries only joint "
                "TRS, so these travel here. Times in seconds from clip start.",
        "clips": {}}
for an in ACTIONS:
    act = bpy.data.actions[an]
    slot = act.slots[0]
    cb = anim_utils.action_get_channelbag_for_slot(act, slot)
    f0, f1 = act.frame_range
    dur = (f1 - f0) / FPS_SRC
    n = int(round(dur * FPS_OUT)) + 1
    times = [round(i / FPS_OUT, 5) for i in range(n)]
    clip = {"duration": round(dur, 4), "loop": bool(act.use_cyclic), "times": times,
            "events": ks_actions.EVENTS.get(an, {}), "channels": {}}
    for p in PROPS:
        fc = cb.fcurves.find(f'["{p}"]')
        clip["channels"][p] = [round(max(0.0, min(1.0, fc.evaluate(f0 + t * FPS_SRC))), 5) if fc else 0.0
                               for t in times]
    chan["clips"][an] = clip
with open(CHAN, "w") as fh:
    json.dump(chan, fh, indent=1)
report["channels_json"] = {an: len(c["times"]) for an, c in chan["clips"].items()}

# ------------------------------------------------------------ simple glTF materials from the ks_gltf dicts
def simple_mat(src):
    g = dict(src.get("ks_gltf", {}))
    m = bpy.data.materials.new(src.name)
    m.use_nodes = True
    p = m.node_tree.nodes.get("Principled BSDF")
    base = list(g.get("base", (0.6, 0.6, 0.6)))[:3]
    p.inputs["Base Color"].default_value = (*base, 1.0)
    p.inputs["Metallic"].default_value = float(g.get("metal", 0.0))
    p.inputs["Roughness"].default_value = float(g.get("rough", 0.5))
    e = g.get("emit")
    if e:
        p.inputs["Emission Color"].default_value = (*list(e)[:3], 1.0)
        p.inputs["Emission Strength"].default_value = 1.0
    return m

swap = {}
meshes = [o for o in bpy.data.collections["KS_Model"].all_objects if o.type == 'MESH']
for o in meshes:
    for s in o.material_slots:
        if s.material and s.material.name not in swap:
            orig = s.material
            orig.name = orig.name + "__proc"
            swap[orig.name] = simple_mat(orig)
            swap[orig.name].name = orig.name[:-6]
        if s.material:
            s.link = 'DATA'
            s.material = swap[s.material.name] if s.material.name in swap else s.material

# ------------------------------------------------------------ export
for o in bpy.context.view_layer.objects:
    o.select_set(False)
rig.select_set(True)
for o in meshes:
    o.select_set(True)
bpy.context.view_layer.objects.active = rig
rig.animation_data.action = bpy.data.actions["KS_idle"]
sc.frame_set(0)
for an in ACTIONS:
    bpy.data.actions[an].use_fake_user = True

want = dict(filepath=GLB, export_format='GLB', use_selection=True, export_yup=True, export_apply=False,
            export_skins=True, export_def_bones=False, export_animations=True,
            export_animation_mode='ACTIONS', export_force_sampling=True, export_frame_step=1,
            export_anim_slide_to_zero=True, export_optimize_animation_size=False,
            export_anim_single_armature=True, export_reset_pose_bones=True,
            export_extras=True, export_cameras=False, export_lights=False, export_morph=False,
            export_materials='EXPORT', export_image_format='NONE')
ok = {p.identifier for p in bpy.ops.export_scene.gltf.get_rna_type().properties}
kw = {k: v for k, v in want.items() if k in ok}
report["export_dropped_options"] = sorted(set(want) - set(kw))
bpy.ops.export_scene.gltf(**kw)
report["glb_bytes"] = os.path.getsize(GLB)

# ------------------------------------------------------------ verify: fresh empty file, import, inspect
bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.gltf(filepath=GLB)
arms = [o for o in bpy.data.objects if o.type == 'ARMATURE']
mesh_objs = [o for o in bpy.data.objects if o.type == 'MESH' and o.name != 'Icosphere']  # importer's bone-shape helper
skinned = [o for o in mesh_objs if any(m.type == 'ARMATURE' and m.object for m in o.modifiers)]
unskinned = [o.name for o in mesh_objs if o not in skinned]
bad_weights = []
for o in skinned:
    # rigid skinning: every vertex weighted 1.0 to exactly one joint (the importer adds empty groups
    # for all joints, so count only groups that carry weight)
    used = {}
    for vx in o.data.vertices:
        for g in vx.groups:
            if g.weight > 1e-4:
                used.setdefault(g.group, []).append(g.weight)
    if len(used) != 1 or min(min(w) for w in used.values()) < 0.9999:
        bad_weights.append(o.name)
v = {"armatures": [a.name for a in arms], "joints": len(arms[0].data.bones) if arms else 0,
     "meshes": len(mesh_objs), "skinned_meshes": len(skinned), "unskinned": unskinned,
     "meshes_not_rigid_single_joint": bad_weights,
     "parented_to_bone": [o.name for o in mesh_objs if o.parent_type == 'BONE']}
clips = {}
arm = arms[0] if arms else None
for act in bpy.data.actions:
    info = {"frame_range": [round(x, 2) for x in act.frame_range]}
    try:
        cbs = [cb for l in act.layers for s in l.strips for cb in s.channelbags]
        fcs = [fc for cb in cbs for fc in cb.fcurves]
    except Exception:
        fcs = []
    info["fcurves"] = len(fcs)
    bones_anim = set()
    for fc in fcs:
        if fc.data_path.startswith('pose.bones["'):
            vals = [fc.evaluate(f) for f in range(int(act.frame_range[0]), int(act.frame_range[1]) + 1, 2)]
            if max(vals) - min(vals) > 1e-4:
                bones_anim.add(fc.data_path.split('"')[1])
    info["bones_moving"] = len(bones_anim)
    info["pistons_moving"] = sorted(b for b in bones_anim if b.startswith(("sh_", "el_")))[:4]
    clips[act.name] = info
v["clips"] = clips
report["reimport"] = v
print("KS_EXPORT_REPORT " + json.dumps(report))
