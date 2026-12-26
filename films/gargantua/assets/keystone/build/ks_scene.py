# ks_scene.py: deep-space look: black sky with sparse small stars, one hard 3200 K key light
# (the red dwarf), no fill. Cycles on the CPU, OpenImageDenoise on the CPU, AgX.
import bpy, math
from mathutils import Vector
from ks_lib import look, get_coll
from ks_materials import NB

KEY_DIR = Vector((-0.30, 0.50, 0.81)).normalized()     # direction *towards* the star


def build_world():
    w = bpy.data.worlds.get("KS_Space") or bpy.data.worlds.new("KS_Space")
    try:
        w.use_nodes = True
    except Exception:
        pass
    nt = w.node_tree
    nt.nodes.clear()
    b = NB(nt)
    out = b.n('ShaderNodeOutputWorld')
    tc = b.n('ShaderNodeTexCoord')
    d = tc.outputs['Generated']

    def layer(scale, thresh, peak, power, seed):
        vo = b.voronoi(b.vmath('ADD', d, (seed, seed * 2.0, seed * 3.0)), scale)
        sep = b.n('ShaderNodeSeparateColor')
        b.link(vo.outputs['Color'], sep.inputs[0])
        sel = b.math('GREATER_THAN', sep.outputs[0], thresh)
        core = b.maprange(vo.outputs['Distance'], 0.0, 0.10, 1.0, 0.0)
        core = b.math('POWER', core, 2.0)
        bright = b.math('ADD', 0.03, b.math('MULTIPLY', b.math('POWER', sep.outputs[1], power), peak))
        col = b.mix('RGBA', sep.outputs[2], (1.0, 0.78, 0.6), (0.72, 0.82, 1.0))
        s = b.math('MULTIPLY', b.math('MULTIPLY', sel, core), bright)
        return b.mix('RGBA', s, (0, 0, 0), col, blend='MULTIPLY') if False else (s, col)
    s1, c1 = layer(900.0, 0.9965, 40.0, 8.0, 0.0)
    s2, c2 = layer(300.0, 0.9985, 120.0, 10.0, 7.3)
    e1 = b.n('ShaderNodeEmission'); b.link(c1, e1.inputs['Color']); b.link(s1, e1.inputs['Strength'])
    e2 = b.n('ShaderNodeEmission'); b.link(c2, e2.inputs['Color']); b.link(s2, e2.inputs['Strength'])
    add = b.n('ShaderNodeAddShader'); b.link(e1.outputs[0], add.inputs[0]); b.link(e2.outputs[0], add.inputs[1])
    # stars only for camera and glossy rays; they do not light the craft
    lp = b.n('ShaderNodeLightPath')
    vis = b.math('MAXIMUM', lp.outputs['Is Camera Ray'], lp.outputs['Is Glossy Ray'])
    blk = b.n('ShaderNodeBackground'); blk.inputs['Strength'].default_value = 0.0
    mix = b.n('ShaderNodeMixShader')
    b.link(vis, mix.inputs[0]); b.link(blk.outputs[0], mix.inputs[1]); b.link(add.outputs[0], mix.inputs[2])
    b.link(mix.outputs[0], out.inputs['Surface'])
    bpy.context.scene.world = w
    return w


def build_key():
    ld = bpy.data.lights.get("Key_RedDwarf") or bpy.data.lights.new("Key_RedDwarf", 'SUN')
    ld.use_temperature = True
    ld.temperature = 3200.0
    ld.energy = 4.0
    ld.angle = math.radians(0.6)
    ob = bpy.data.objects.get("Key_RedDwarf") or bpy.data.objects.new("Key_RedDwarf", ld)
    if not ob.users_collection:
        get_coll("KS_Stage").objects.link(ob)
    ob.matrix_world = look(KEY_DIR * 50.0, KEY_DIR)
    return ob


CAMS = {
    # name: (location, target, lens mm, f-stop, focus distance or None)
    "CAM_hero": ((-12.0, 15.5, 6.2), (0.0, -0.4, 0.0), 35.0, 8.0),
    "CAM_brace": ((-12.0, 9.5, -4.6), (0.0, -1.6, 0.4), 32.0, 8.0),
    "CAM_pulse": ((-14.0, 15.0, 5.0), (0.0, 2.0, 0.0), 30.0, 8.0),
    "CAM_escape": ((-15.0, -3.0, 6.5), (0.0, -8.5, -0.5), 28.0, 8.0),
    "CAM_detail": ((-1.85, 5.9, 1.25), (0.95, 3.2, 1.0), 22.0, 11.0),
    "CAM_mp4": ((-13.0, 10.5, 6.0), (0.0, -1.0, -0.3), 30.0, 8.0),
}


def build_cameras():
    out = []
    for nm, (loc, tgt, lens, fstop) in CAMS.items():
        cd = bpy.data.cameras.get(nm) or bpy.data.cameras.new(nm)
        cd.lens = lens
        cd.sensor_width = 36.0
        cd.sensor_fit = 'HORIZONTAL'
        cd.clip_start = 0.05
        cd.clip_end = 500.0
        cd.dof.use_dof = True
        cd.dof.aperture_fstop = fstop
        cd.dof.focus_distance = (Vector(loc) - Vector(tgt)).length
        ob = bpy.data.objects.get(nm) or bpy.data.objects.new(nm, cd)
        if not ob.users_collection:
            get_coll("KS_Stage").objects.link(ob)
        d = (Vector(tgt) - Vector(loc)).normalized()
        # camera looks down its local -Z with +Y up
        ob.matrix_world = look(Vector(loc), -d)
        out.append(nm)
    bpy.context.scene.camera = bpy.data.objects["CAM_hero"]
    return out


def render_settings(sc=None):
    sc = sc or bpy.context.scene
    sc.render.engine = 'CYCLES'
    cy = sc.cycles
    cy.device = 'CPU'
    try:
        bpy.context.preferences.addons['cycles'].preferences.compute_device_type = 'NONE'
    except Exception:
        pass
    cy.samples = 384
    cy.use_adaptive_sampling = True
    cy.adaptive_threshold = 0.012
    cy.adaptive_min_samples = 32
    cy.use_denoising = True
    cy.denoiser = 'OPENIMAGEDENOISE'
    cy.denoising_use_gpu = False
    cy.denoising_input_passes = 'RGB_ALBEDO_NORMAL'
    cy.denoising_prefilter = 'ACCURATE'
    cy.use_preview_denoising = False
    cy.preview_denoising_use_gpu = False
    cy.max_bounces = 8
    cy.diffuse_bounces = 3
    cy.glossy_bounces = 4
    cy.transmission_bounces = 8
    cy.volume_bounces = 0
    cy.transparent_max_bounces = 16
    cy.sample_clamp_direct = 0.0
    cy.sample_clamp_indirect = 8.0
    cy.blur_glossy = 0.5
    cy.caustics_reflective = False
    cy.caustics_refractive = False
    cy.use_light_tree = True
    cy.volume_step_rate = 1.0
    cy.volume_max_steps = 256
    cy.pixel_filter_type = 'BLACKMAN_HARRIS'
    cy.filter_width = 1.5
    sc.render.resolution_x, sc.render.resolution_y = 1920, 1080
    sc.render.resolution_percentage = 100
    sc.render.film_transparent = False
    sc.render.use_motion_blur = False
    sc.render.threads_mode = 'AUTO'
    sc.view_settings.view_transform = 'AgX'
    sc.view_settings.look = 'None'
    sc.view_settings.exposure = 0.0
    sc.view_settings.gamma = 1.0
    sc.render.image_settings.file_format = 'PNG'
    sc.render.image_settings.color_depth = '8'
    sc.render.fps = 24


def build_compositor(sc=None):
    sc = sc or bpy.context.scene
    ng = bpy.data.node_groups.get("KS_Comp")
    if ng is None:
        ng = bpy.data.node_groups.new("KS_Comp", 'CompositorNodeTree')
        ng.interface.new_socket(name="Image", in_out='OUTPUT', socket_type='NodeSocketColor')
    ng.nodes.clear()
    rl = ng.nodes.new('CompositorNodeRLayers')
    rl.scene = sc
    gl = ng.nodes.new('CompositorNodeGlare')
    for t in ('Bloom', 'BLOOM', 'Fog Glow', 'FOG_GLOW'):
        try:
            gl.inputs['Type'].default_value = t
            break
        except Exception:
            pass
    gl.inputs['Threshold'].default_value = 3.0
    gl.inputs['Strength'].default_value = 0.22
    gl.inputs['Size'].default_value = 0.45
    gl.inputs['Saturation'].default_value = 1.0
    out = ng.nodes.new('NodeGroupOutput')
    ng.links.new(rl.outputs['Image'], gl.inputs['Image'])
    ng.links.new(gl.outputs['Image'], out.inputs['Image'])
    sc.compositing_node_group = ng
    sc.render.use_compositing = True
    return gl.inputs['Type'].default_value


def run(ks_model=None):
    build_world()
    k = build_key()
    cams = build_cameras()
    render_settings()
    glare = build_compositor()
    # FX volumes/shell are light sources or lenses, not occluders: keep them out of shadow rays
    # (an emission-only volume still blocked sun shadow rays and blacked out the emitter end)
    for o in bpy.data.collections["KS_FX"].all_objects:
        if o.type == 'MESH':
            o.visible_shadow = False
    # bone colours per collection (viewport readability only)
    rig = bpy.data.objects.get("KS_Rig")
    if rig:
        pal = {"Core": 'THEME06', "Arms": 'THEME01', "Petals": 'THEME03', "Radiators": 'THEME04',
               "Engine": 'THEME09', "Pistons": 'THEME10'}
        for bc in rig.data.collections_all:
            for bn in bc.bones:
                bn.color.palette = pal.get(bc.name, 'THEME06')
        rig.data.show_bone_colors = True
        rig.show_in_front = True
    # viewport: never rendered shading
    for scr in bpy.data.screens:
        for a in scr.areas:
            if a.type == 'VIEW_3D':
                if a.spaces.active.shading.type == 'RENDERED':
                    a.spaces.active.shading.type = 'SOLID'
    return {"key": k.name, "cams": cams, "glare": glare}
