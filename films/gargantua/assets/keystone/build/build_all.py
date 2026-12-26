# build_all.py: rebuild the Keystone asset from source.
# Run in Blender:  exec(open("<repo>/films/gargantua/assets/keystone/build/build_all.py").read())
#   (set KEYSTONE_ROOT if neither __file__ nor the open .blend points at the asset folder)
import sys, os, importlib, time
def _ks_root():
    if os.environ.get("KEYSTONE_ROOT"):
        return os.environ["KEYSTONE_ROOT"]
    try:
        return os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    except NameError:
        import bpy
        return os.path.dirname(bpy.data.filepath)
BUILD = os.path.join(_ks_root(), "build")
os.environ.setdefault("KEYSTONE_ROOT", os.path.dirname(BUILD))
if BUILD not in sys.path:
    sys.path.insert(0, BUILD)
import bpy
import ks_lib, ks_materials, ks_model
for m in (ks_lib, ks_materials, ks_model):
    importlib.reload(m)

STAGES = globals().get("KS_STAGES", ("reset", "materials", "model", "rig", "actions", "scene"))
t0 = time.time()
log = {}


def reset():
    for o in list(bpy.data.objects):
        bpy.data.objects.remove(o, do_unlink=True)
    for coll in (bpy.data.meshes, bpy.data.materials, bpy.data.armatures, bpy.data.actions, bpy.data.lights,
                 bpy.data.cameras, bpy.data.curves, bpy.data.node_groups, bpy.data.images, bpy.data.worlds):
        for d in list(coll):
            try:
                coll.remove(d)
            except Exception:
                pass
    for c in list(bpy.data.collections):
        bpy.data.collections.remove(c)
    sc = bpy.context.scene
    sc.unit_settings.system = 'METRIC'
    sc.unit_settings.scale_length = 1.0
    sc.render.fps = 24
    sc.render.engine = 'CYCLES'
    sc.cycles.device = 'CPU'
    bpy.context.preferences.addons['cycles'].preferences.compute_device_type = 'NONE'


if "reset" in STAGES:
    reset()
    ks_lib.get_coll("KS_Parts")
    ks_lib.get_coll("KS_FX")
if "materials" in STAGES:
    ks_materials.build_materials()
    log["materials"] = len(bpy.data.materials)
if "model" in STAGES:
    log["piston_ranges"] = {k: [round(x, 3) for r in v for x in r] for k, v in ks_model.build_all().items()}
    log["parts"] = len(ks_model.BUILT)
    log["fx"] = len(ks_model.FX)
for stage, mod in (("rig", "ks_rig"), ("actions", "ks_actions"), ("scene", "ks_scene")):
    if stage in STAGES:
        mm = importlib.import_module(mod)
        importlib.reload(mm)
        log[stage] = mm.run(ks_model)
log["seconds"] = round(time.time() - t0, 1)
result = log
