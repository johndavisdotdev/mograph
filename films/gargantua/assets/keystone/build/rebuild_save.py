# rebuild_save.py: full rebuild from source, park the rig on KS_idle frame 0, save keystone.blend
KS_STAGES = ("reset", "materials", "model", "rig", "actions", "scene")
import os
KS_ROOT = os.environ.get("KEYSTONE_ROOT") or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
os.environ["KEYSTONE_ROOT"] = KS_ROOT
exec(open(os.path.join(KS_ROOT, "build", "build_all.py")).read())
_log = result
bpy.data.collections['KS_FX'].hide_viewport = True
bpy.ops.wm.save_as_mainfile(filepath=os.path.join(KS_ROOT, "keystone.blend"))
result = _log
