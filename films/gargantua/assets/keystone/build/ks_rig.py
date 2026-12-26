# ks_rig.py: KS_Rig armature, rigid skinning, custom properties, drivers, craft lights.
# Skinning rule: every mesh gets one vertex group (its bone, weight 1.0) and an Armature modifier;
# meshes are parented to the rig OBJECT (never to a bone). Render-only lights follow bones
# with Child Of constraints (lights are not exported).
import bpy, math
from mathutils import Vector, Matrix
from collections import defaultdict
from ks_lib import *

PROP_DESC = {
    "charge": "Emitter charge state: coil current and Casimir-plate field energy (0 idle, 1 ready to fire)",
    "burn": "Thruster throttle: main magnetic-nozzle drive and the four arm pods (0 off, 1 full)",
    "pulse": "Phantom-pulse flash envelope (1 at the instant of discharge)",
    "rcs": "Attitude thruster activity (station keeping against frame dragging)",
    "heat": "Thermal state: radiator loop near 800 K at 1; bells and petals stay warm after a burn",
    "shell": "Helper: expansion progress of the pulse wavefront shell (0 hidden, 1 fully expanded)",
}

LIMITS = {   # bone kind -> (x, y, z) limits in degrees, None = locked
    "shoulder": ((-60, 80), None, (-35, 35)),
    "upper": (None, (-90, 90), None),
    "forearm": ((-10, 135), None, None),
    "wrist": ((-100, 100), None, (-45, 45)),
    "petal": ((0, 115), None, None),
    "rad": (None, (-30, 30), (-30, 60)),
    "engine_gimbal": ((-8, 8), None, (-8, 8)),
    "collar": (None, (-180, 180), None),
}


def bone_specs(ks_model):
    S = []   # (name, head, tail, zaxis, parent)
    up = Vector((0, 0, 1))
    S.append(("root", Vector((0, 0, 0)), Vector((0, 1.5, 0)), up, None))
    S.append(("body", Vector((0, 0, 0)), Vector((0, 1.2, 0)), up, "root"))
    S.append(("collar", Vector((0, Y_COLLAR, 0)), Vector((0, Y_COLLAR + 0.6, 0)), up, "body"))
    for i, az in enumerate(ARM_AZ, start=1):
        X, Y, Z = arm_axes(az)
        Sp = Vector((0, Y_COLLAR, 0)) + R_SHOULDER * Y
        v = [0, L_SH, L_SH + L_UP, L_SH + L_UP + L_FA, L_SH + L_UP + L_FA + 0.45]
        names = [f"shoulder_{i}", f"upper_{i}", f"forearm_{i}", f"wrist_{i}"]
        par = "collar"
        for k, nm in enumerate(names):
            S.append((nm, Sp + Y * v[k], Sp + Y * v[k + 1], Z, par))
            par = nm
    for k, az in enumerate(PETAL_AZ, start=1):
        a = math.radians(az)
        rr = Vector((math.cos(a), 0, math.sin(a)))
        H = rr * R_PETAL_HINGE + Vector((0, Y_PETAL_HINGE, 0))
        tip = Vector((0, Y_APEX, 0))
        d = (tip - H).normalized()
        S.append((f"petal_{k}", H, H + d * 0.9, rr, "body"))
    S.append(("rad_R", Vector((0.79, Y_RAD, 0)), Vector((2.4, Y_RAD, 0)), Vector((0, 0, 1)), "body"))
    S.append(("rad_L", Vector((-0.79, Y_RAD, 0)), Vector((-2.4, Y_RAD, 0)), Vector((0, 0, -1)), "body"))
    S.append(("engine_gimbal", Vector((0, Y_GIMBAL, 0)), Vector((0, Y_GIMBAL - 1.0, 0)), up, "body"))
    for (cb, rb, A, B, pc, pr) in ks_model.PISTONS:
        d = (B - A).normalized()
        i = int(cb.split('_')[-1])
        X, _, _ = arm_axes(ARM_AZ[i - 1])
        zax = d.cross(X).normalized()
        S.append((cb, A, A + d * 0.25, zax, pc))
        S.append((rb, B, B - d * 0.25, zax, pr))
    return S


def build_armature(ks_model):
    old = bpy.data.objects.get("KS_Rig")
    if old:
        bpy.data.objects.remove(old, do_unlink=True)
    arm = bpy.data.armatures.new("KS_Rig")
    rig = bpy.data.objects.new("KS_Rig", arm)
    get_coll("KS_Rig").objects.link(rig)
    arm.display_type = 'OCTAHEDRAL'
    rig.show_in_front = True
    vl = bpy.context.view_layer
    for o in bpy.context.selected_objects:
        o.select_set(False)
    vl.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode='EDIT')
    specs = bone_specs(ks_model)
    eb = arm.edit_bones
    for (nm, h, t, z, par) in specs:
        b = eb.new(nm)
        b.head, b.tail = h, t
        b.align_roll(z)
        b.use_deform = True
        b.use_connect = False
    for (nm, h, t, z, par) in specs:
        if par:
            eb[nm].parent = eb[par]
    bpy.ops.object.mode_set(mode='OBJECT')
    # bone collections for the UI
    cols = {}
    for cn in ("Core", "Arms", "Petals", "Radiators", "Engine", "Pistons"):
        cols[cn] = arm.collections.new(cn)
    for b in arm.bones:
        n = b.name
        cn = ("Pistons" if n.startswith(("sh_", "el_")) else "Arms" if n.split('_')[0] in ("shoulder", "upper", "forearm", "wrist")
              else "Petals" if n.startswith("petal") else "Radiators" if n.startswith("rad") else "Engine" if n.startswith("engine") else "Core")
        cols[cn].assign(b)
    cols["Pistons"].is_visible = True
    # pose settings, limits and piston tracking
    for pb in rig.pose.bones:
        pb.rotation_mode = 'XYZ'
        kind = pb.name.split('_')[0] if not pb.name.startswith("engine") else "engine_gimbal"
        if kind in ("rad",):
            kind = "rad"
        if kind in LIMITS:
            lim = LIMITS[kind]
            c = pb.constraints.new('LIMIT_ROTATION')
            c.name = "KS_limits"
            c.owner_space = 'LOCAL'
            for ax, rng in zip("xyz", lim):
                setattr(c, f"use_limit_{ax}", True)
                lo, hi = rng if rng else (0, 0)
                setattr(c, f"min_{ax}", math.radians(lo))
                setattr(c, f"max_{ax}", math.radians(hi))
            pb.lock_rotation = tuple(r is None for r in lim)
            pb.lock_location = (True, True, True)
            pb.lock_scale = (True, True, True)
        if pb.name.startswith(("sh_", "el_")):
            other = pb.name.replace("_cyl_", "_X_").replace("_rod_", "_cyl_").replace("_X_", "_rod_")
            c = pb.constraints.new('DAMPED_TRACK')
            c.target = rig
            c.subtarget = other
            c.track_axis = 'TRACK_Y'
            pb.lock_rotation = (True, True, True)
            pb.lock_location = (True, True, True)
    for nm, desc in PROP_DESC.items():
        rig[nm] = 0.0
        ui = rig.id_properties_ui(nm)
        ui.update(min=0.0, max=1.0, soft_min=0.0, soft_max=1.0, description=desc)
        rig.property_overridable_library_set(f'["{nm}"]', True)
    return rig


def skin(obj, rig, bone):
    obj.vertex_groups.clear()
    vg = obj.vertex_groups.new(name=bone)
    vg.add(list(range(len(obj.data.vertices))), 1.0, 'REPLACE')
    for m in list(obj.modifiers):
        if m.type == 'ARMATURE':
            obj.modifiers.remove(m)
    mod = obj.modifiers.new("KS_Rig", 'ARMATURE')
    mod.object = rig
    mod.use_vertex_groups = True
    mod.use_bone_envelopes = False
    mw = obj.matrix_world.copy()
    obj.parent = rig
    obj.parent_type = 'OBJECT'
    obj.matrix_parent_inverse = rig.matrix_world.inverted()
    obj.matrix_world = mw


def join_and_skin(ks_model, rig):
    groups = defaultdict(list)
    for o in ks_model.BUILT:
        groups[o["ks_bone"]].append(o)
    model = get_coll("KS_Model")
    out = []
    for bone, objs in groups.items():
        j = join_objects(objs, "KS_" + bone)
        for c in list(j.users_collection):
            c.objects.unlink(j)
        model.objects.link(j)
        j["ks_bone"] = bone
        set_rest_attr(j)
        skin(j, rig, bone)
        out.append(j)
    for o in ks_model.FX:
        set_rest_attr(o)
        skin(o, rig, o["ks_bone"])
    parts = bpy.data.collections.get("KS_Parts")
    if parts and not parts.objects:
        bpy.data.collections.remove(parts)
    return out


# ---------------------------------------------------------------- drivers
def drive_prop(sock_owner, path, rig, prop, index=-1, expr=None):
    fc = sock_owner.driver_add(path, index) if index >= 0 else sock_owner.driver_add(path)
    d = fc.driver
    for v in list(d.variables):
        d.variables.remove(v)
    v = d.variables.new()
    v.name = "p"
    v.type = 'SINGLE_PROP'
    v.targets[0].id_type = 'OBJECT'
    v.targets[0].id = rig
    v.targets[0].data_path = f'["{prop}"]'
    if expr:
        d.type = 'SCRIPTED'
        d.expression = expr
    else:
        d.type = 'AVERAGE'
    return fc


def drive_bonemap(node, rig, bone):
    for idx, (sock, kinds) in enumerate(((node.inputs['Location'], ('LOC_X', 'LOC_Y', 'LOC_Z')),
                                         (node.inputs['Rotation'], ('ROT_X', 'ROT_Y', 'ROT_Z')))):
        for ax, kind in enumerate(kinds):
            fc = sock.driver_add("default_value", ax)
            d = fc.driver
            d.type = 'AVERAGE'
            for v in list(d.variables):
                d.variables.remove(v)
            v = d.variables.new()
            v.name = "t"
            v.type = 'TRANSFORMS'
            t = v.targets[0]
            t.id = rig
            t.bone_target = bone
            t.transform_type = kind
            t.transform_space = 'WORLD_SPACE'
            t.rotation_mode = 'XYZ'


def wire_drivers(rig):
    n = 0
    for m in bpy.data.materials:
        if not m.node_tree:
            continue
        for nd in m.node_tree.nodes:
            if nd.type == 'VALUE' and nd.name.startswith("drv_"):
                drive_prop(nd.outputs[0], "default_value", rig, nd.name[4:])
                n += 1
            elif nd.type == 'MAPPING' and nd.name.startswith("bonemap_"):
                drive_bonemap(nd, rig, nd.name[len("bonemap_"):])
                n += 6
    sh = bpy.data.objects.get("FX_shell")
    if sh:
        for ax in range(3):
            drive_prop(sh, "scale", rig, "shell", ax, expr="0.002 + p*46.0")
            n += 1
    return n


# ---------------------------------------------------------------- craft lights (render only)
def craft_light(name, rig, bone, pos, color, radius, prop, expr):
    ld = bpy.data.lights.new(name, 'POINT')
    ld.color = color
    ld.shadow_soft_size = radius
    ld.energy = 0.0
    ob = bpy.data.objects.new(name, ld)
    get_coll("KS_FX").objects.link(ob)
    ob.location = pos
    ob.visible_camera = False
    c = ob.constraints.new('CHILD_OF')
    c.target = rig
    c.subtarget = bone
    c.inverse_matrix = (rig.matrix_world @ rig.data.bones[bone].matrix_local).inverted()
    drive_prop(ld, "energy", rig, prop, expr=expr)
    return ob


def build_lights(rig):
    L = []
    pink = (1.0, 0.62, 0.86)
    for k, (d, e, r) in enumerate(((0.6, 2600, 0.25), (3.0, 2200, 0.9), (8.0, 2600, 2.0))):
        L.append(craft_light(f"L_plume_{k + 1}", rig, "engine_gimbal", (0, Y_THROAT - d, 0), pink, r, "burn", f"p**1.5*{e}"))
    for i, az in enumerate(ARM_AZ, start=1):
        Sp = Vector((0, Y_COLLAR, 0)) + R_SHOULDER * rhat(az)
        Wv = L_SH + L_UP + L_FA
        pos = Sp + rhat(az) * (Wv + L_POD + 0.5)
        L.append(craft_light(f"L_pod_{i}", rig, f"wrist_{i}", pos, (1.0, 0.66, 0.8), 0.3, "burn", "p**1.5*260"))
    L.append(craft_light("L_emitter", rig, "body", (0, 4.05, 0), (0.55, 0.5, 1.0), 0.35, "charge", "p**2*120"))
    L.append(craft_light("L_flash", rig, "body", (0, 4.9, 0), (0.8, 0.76, 1.0), 0.6, "pulse", "p*60000"))
    return [o.name for o in L]


def run(ks_model):
    rig = build_armature(ks_model)
    objs = join_and_skin(ks_model, rig)
    n = wire_drivers(rig)
    lights = build_lights(rig)
    return {"bones": len(rig.data.bones), "meshes": len(objs), "fx": [o.name for o in ks_model.FX], "drivers": n, "lights": lights}
