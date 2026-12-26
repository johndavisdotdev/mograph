# render_still.py: headless Cycles CPU render of one frame of one action.
# blender -b keystone.blend -P build/render_still.py -- '{"action":..,"frame":..,"camera":..,"out":..}'
import bpy, sys, json, time, os
args = json.loads(sys.argv[sys.argv.index("--") + 1])
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import ks_scene

sc = bpy.context.scene
ks_scene.render_settings(sc)
prefs = bpy.context.preferences.addons['cycles'].preferences
# KS_DEVICE: CPU (default) or a Cycles backend: METAL, CUDA, OPTIX, HIP, ONEAPI.
_dev = os.environ.get("KS_DEVICE", "CPU").upper()
if _dev == "CPU":
    prefs.compute_device_type = 'NONE'
    sc.cycles.device = 'CPU'
else:
    prefs.compute_device_type = _dev
    prefs.get_devices()
    _gpus = [d for d in prefs.devices if d.type == _dev]
    for d in prefs.devices:
        d.use = d.type == _dev
    if not _gpus:
        raise SystemExit(f"KS_DEVICE={_dev}: no such Cycles device on this machine")
    sc.cycles.device = 'GPU'
    print("KS_DEVICE", _dev, [d.name for d in _gpus])
rig = bpy.data.objects["KS_Rig"]
static = "pose" in args or "props" in args
rig.animation_data.action = bpy.data.actions[args["action"]]
if rig.animation_data.action_slot is None and rig.animation_data.action.slots:
    rig.animation_data.action_slot = rig.animation_data.action.slots[0]
sc.camera = bpy.data.objects[args["camera"]]
for k in ("samples", "adaptive_threshold"):
    if k in args:
        setattr(sc.cycles, k, args[k])
if "res" in args:
    sc.render.resolution_x, sc.render.resolution_y = args["res"]
if "pct" in args:
    sc.render.resolution_percentage = args["pct"]
if "exposure" in args:
    sc.view_settings.exposure = args["exposure"]
if "look" in args:
    sc.view_settings.look = args["look"]
if "motion_blur" in args:
    sc.render.use_motion_blur = args["motion_blur"]
    sc.render.motion_blur_shutter = 0.5
for nm, val in args.get("set", {}).items():      # e.g. {"bpy.data.lights['Key_RedDwarf'].energy": 3}
    exec(f"{nm} = {val!r}")
if "anim" in args:                                 # frame range -> PNG sequence
    sc.frame_start, sc.frame_end = args["anim"]
    sc.render.filepath = args["out"]
    t0 = time.time()
    bpy.ops.render.render(animation=True)
    print("KS_RENDER_SECONDS", round(time.time() - t0, 1))
else:
    if static:
        import ks_pose
        ks_pose.apply_state(args["action"], args["frame"], args.get("pose"), args.get("props"))
    else:
        sc.frame_set(int(args["frame"]), subframe=float(args["frame"]) % 1.0)
    sc.render.filepath = args["out"]
    t0 = time.time()
    bpy.ops.render.render(write_still=True)
    print("KS_RENDER_SECONDS", round(time.time() - t0, 1))
