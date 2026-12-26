# ks_materials.py: procedural PBR materials for Keystone (Cycles).
# Every procedural lookup uses the "rest" mesh attribute (rest-pose position in metres),
# so textures stay glued to skinned parts when the rig moves.
# Value nodes named drv_<prop> and Mapping nodes named bonemap_<bone> are wired to the
# rig by ks_drivers.py.
import bpy, math

PROPS = ("charge", "burn", "pulse", "rcs", "heat", "shell")


# ---------------------------------------------------------------- node helpers
class NB:
    def __init__(self, nt):
        self.nt = nt
        self.x = 0

    def n(self, typ, loc=None, **props):
        nd = self.nt.nodes.new(typ)
        if loc:
            nd.location = loc
        for k, v in props.items():
            setattr(nd, k, v)
        return nd

    def link(self, a, b):
        self.nt.links.new(a, b)

    def val(self, v, label=None):
        nd = self.n('ShaderNodeValue')
        nd.outputs[0].default_value = v
        if label:
            nd.name = nd.label = label
        return nd.outputs[0]

    def drv(self, prop):
        nd = self.nt.nodes.get('drv_' + prop)
        if nd is None:
            nd = self.n('ShaderNodeValue')
            nd.name = nd.label = 'drv_' + prop
            nd.outputs[0].default_value = 0.0
        return nd.outputs[0]

    def math(self, op, a, b=None, c=None, clamp=False):
        nd = self.n('ShaderNodeMath', operation=op, use_clamp=clamp)
        for i, x in enumerate((a, b, c)):
            if x is None:
                continue
            if isinstance(x, (int, float)):
                nd.inputs[i].default_value = x
            else:
                self.link(x, nd.inputs[i])
        return nd.outputs[0]

    def vmath(self, op, a, b=None, scale=None):
        nd = self.n('ShaderNodeVectorMath', operation=op)
        for i, x in enumerate((a, b)):
            if x is None:
                continue
            if isinstance(x, (tuple, list)):
                nd.inputs[i].default_value = x
            else:
                self.link(x, nd.inputs[i])
        if scale is not None:
            if isinstance(scale, (int, float)):
                nd.inputs[3].default_value = scale
            else:
                self.link(scale, nd.inputs[3])
        return nd.outputs['Value'] if op in ('LENGTH', 'DOT_PRODUCT', 'DISTANCE') else nd.outputs['Vector']

    def maprange(self, v, fmin, fmax, tmin=0.0, tmax=1.0, clamp=True, interp='LINEAR'):
        nd = self.n('ShaderNodeMapRange', data_type='FLOAT', interpolation_type=interp, clamp=clamp)
        if isinstance(v, (int, float)):
            nd.inputs[0].default_value = v
        else:
            self.link(v, nd.inputs[0])
        for i, x in zip((1, 2, 3, 4), (fmin, fmax, tmin, tmax)):
            if isinstance(x, (int, float)):
                nd.inputs[i].default_value = x
            else:
                self.link(x, nd.inputs[i])
        return nd.outputs[0]

    def mix(self, dtype, fac, a, b, blend='MIX', clamp=False):
        nd = self.n('ShaderNodeMix', data_type=dtype, blend_type=blend, clamp_result=clamp)
        st = {'RGBA': 'RGBA', 'FLOAT': 'VALUE', 'VECTOR': 'VECTOR'}[dtype]
        ins_a = [s for s in nd.inputs if s.name == 'A' and s.type == st][0]
        ins_b = [s for s in nd.inputs if s.name == 'B' and s.type == st][0]
        out = [s for s in nd.outputs if s.type == st][0]
        for sock, x in ((nd.inputs[0], fac), (ins_a, a), (ins_b, b)):
            if isinstance(x, (int, float)):
                sock.default_value = x
            elif isinstance(x, (tuple, list)):
                sock.default_value = x if len(x) == len(sock.default_value) else tuple(x) + (1.0,)
            else:
                self.link(x, sock)
        return out

    def setin(self, nd, name, x):
        sock = nd.inputs[name]
        if isinstance(x, (int, float)):
            sock.default_value = x
        elif isinstance(x, (tuple, list)):
            sock.default_value = tuple(x) + ((1.0,) if len(sock.default_value) == 4 and len(x) == 3 else ())
        else:
            self.link(x, sock)

    def attr(self, name, out='Vector'):
        nd = self.n('ShaderNodeAttribute', attribute_name=name, attribute_type='GEOMETRY')
        return nd.outputs[out]

    def group(self, name, **ins):
        nd = self.n('ShaderNodeGroup')
        nd.node_tree = bpy.data.node_groups[name]
        for k, v in ins.items():
            self.setin(nd, k, v)
        return nd

    def noise(self, vec, scale, detail=4.0, rough=0.5, distortion=0.0, dims='3D'):
        nd = self.n('ShaderNodeTexNoise', noise_dimensions=dims)
        if vec is not None:
            self.link(vec, nd.inputs['Vector'])
        nd.inputs['Scale'].default_value = scale
        nd.inputs['Detail'].default_value = detail
        nd.inputs['Roughness'].default_value = rough
        nd.inputs['Distortion'].default_value = distortion
        return nd

    def voronoi(self, vec, scale, feature='F1', rand=1.0):
        nd = self.n('ShaderNodeTexVoronoi', feature=feature)
        if vec is not None:
            self.link(vec, nd.inputs['Vector'])
        nd.inputs['Scale'].default_value = scale
        nd.inputs['Randomness'].default_value = rand
        return nd

    def bsdf(self, base=(0.8, 0.8, 0.8), metal=0.0, rough=0.5, **kw):
        nd = self.n('ShaderNodeBsdfPrincipled')
        self.setin(nd, 'Base Color', base)
        self.setin(nd, 'Metallic', metal)
        self.setin(nd, 'Roughness', rough)
        for k, v in kw.items():
            self.setin(nd, k.replace('_', ' '), v)
        return nd


def new_mat(name, gltf=None):
    m = bpy.data.materials.get(name)
    if m is not None:
        bpy.data.materials.remove(m)
    m = bpy.data.materials.new(name)
    try:
        m.use_nodes = True
    except Exception:
        pass
    nt = m.node_tree
    nt.nodes.clear()
    b = NB(nt)
    out = b.n('ShaderNodeOutputMaterial', loc=(900, 0))
    # representative flat values for the glTF export (procedural nodes do not export)
    if gltf:
        m["ks_gltf"] = gltf
    return m, b, out


def new_group(name):
    g = bpy.data.node_groups.get(name)
    if g is not None:
        bpy.data.node_groups.remove(g)
    g = bpy.data.node_groups.new(name, 'ShaderNodeTree')
    return g


def gsock(g, name, io, typ, default=None):
    s = g.interface.new_socket(name=name, in_out=io, socket_type=typ)
    if default is not None and hasattr(s, 'default_value'):
        s.default_value = default
    return s


# ---------------------------------------------------------------- node groups
def build_groups():
    # KS_Wear: grime, scuffs and micrometeoroid pits from rest-space coordinates
    g = new_group("KS_Wear")
    gsock(g, "Vector", 'INPUT', 'NodeSocketVector')
    gsock(g, "Grime", 'INPUT', 'NodeSocketFloat', 0.5)
    gsock(g, "Scuffs", 'INPUT', 'NodeSocketFloat', 0.5)
    gsock(g, "Pits", 'INPUT', 'NodeSocketFloat', 0.5)
    gsock(g, "Seed", 'INPUT', 'NodeSocketFloat', 0.0)
    gsock(g, "Dirt", 'OUTPUT', 'NodeSocketFloat')
    gsock(g, "Rough", 'OUTPUT', 'NodeSocketFloat')
    gsock(g, "Height", 'OUTPUT', 'NodeSocketFloat')
    b = NB(g)
    gi = b.n('NodeGroupInput')
    go = b.n('NodeGroupOutput')
    v = b.vmath('ADD', gi.outputs['Vector'], None)
    sv = b.n('ShaderNodeCombineXYZ')
    b.link(gi.outputs['Seed'], sv.inputs[0]); b.link(gi.outputs['Seed'], sv.inputs[1]); b.link(gi.outputs['Seed'], sv.inputs[2])
    v = b.vmath('ADD', gi.outputs['Vector'], sv.outputs[0])
    # grime: broad blotches
    gr = b.noise(v, 0.9, 8, 0.62).outputs['Fac']
    gr = b.maprange(gr, 0.48, 0.78)
    gr = b.math('MULTIPLY', gr, gi.outputs['Grime'])
    # scuffs: thin wandering contour lines, patchy
    sn = b.noise(v, 7.0, 3, 0.5, distortion=0.6).outputs['Fac']
    sl = b.math('ABSOLUTE', b.math('SUBTRACT', sn, 0.5))
    sl = b.maprange(sl, 0.0, 0.006, 1.0, 0.0)
    patch = b.maprange(b.noise(v, 1.7, 2).outputs['Fac'], 0.5, 0.65)
    sc = b.math('MULTIPLY', b.math('MULTIPLY', sl, patch), gi.outputs['Scuffs'])
    # micrometeoroid pits: sparse tiny craters
    vo = b.voronoi(v, 140.0)
    pit = b.maprange(vo.outputs['Distance'], 0.0, 0.16, 1.0, 0.0)
    sep = b.n('ShaderNodeSeparateColor')
    b.link(vo.outputs['Color'], sep.inputs[0])
    sel = b.math('GREATER_THAN', sep.outputs[0], 0.90)
    pit = b.math('MULTIPLY', b.math('MULTIPLY', pit, sel), gi.outputs['Pits'])
    vo2 = b.voronoi(v, 37.0)
    pit2 = b.maprange(vo2.outputs['Distance'], 0.0, 0.10, 1.0, 0.0)
    sep2 = b.n('ShaderNodeSeparateColor')
    b.link(vo2.outputs['Color'], sep2.inputs[0])
    pit2 = b.math('MULTIPLY', b.math('MULTIPLY', pit2, b.math('GREATER_THAN', sep2.outputs[1], 0.97)), gi.outputs['Pits'])
    pits = b.math('MAXIMUM', pit, pit2)
    dirt = b.math('ADD', gr, b.math('MULTIPLY', pits, 0.6), clamp=True)
    b.link(dirt, go.inputs['Dirt'])
    b.link(b.math('SUBTRACT', b.math('MULTIPLY', sc, 0.22), b.math('MULTIPLY', gr, 0.06)), go.inputs['Rough'])
    h = b.math('SUBTRACT', b.math('MULTIPLY', pits, -1.0), b.math('MULTIPLY', sc, 0.15))
    b.link(h, go.inputs['Height'])

    # KS_Hex: hexagonal cell walls in a 2D coordinate (metres); Edge = 0 on walls
    g = new_group("KS_Hex")
    gsock(g, "Vector", 'INPUT', 'NodeSocketVector')
    gsock(g, "Scale", 'INPUT', 'NodeSocketFloat', 40.0)
    gsock(g, "Edge", 'OUTPUT', 'NodeSocketFloat')
    gsock(g, "Cell", 'OUTPUT', 'NodeSocketVector')
    b = NB(g)
    gi = b.n('NodeGroupInput'); go = b.n('NodeGroupOutput')
    p = b.vmath('SCALE', gi.outputs['Vector'], None, scale=gi.outputs['Scale'])
    s = (1.0, 1.7320508, 1.0)
    hs = (0.5, 0.8660254, 0.5)

    def fmod(vec):
        q = b.vmath('DIVIDE', vec, s)
        q = b.vmath('FLOOR', q)
        q = b.vmath('MULTIPLY', q, s)
        return b.vmath('SUBTRACT', vec, q)
    a = b.vmath('SUBTRACT', fmod(p), hs)
    bb = b.vmath('SUBTRACT', fmod(b.vmath('SUBTRACT', p, hs)), hs)
    la = b.vmath('LENGTH', a)
    lb = b.vmath('LENGTH', bb)
    pick = b.math('LESS_THAN', la, lb)
    gv = b.mix('VECTOR', pick, bb, a)
    sx = b.n('ShaderNodeSeparateXYZ')
    b.link(gv, sx.inputs[0])
    ax = b.math('ABSOLUTE', sx.outputs['X'])
    ay = b.math('ABSOLUTE', sx.outputs['Y'])
    hexd = b.math('MAXIMUM', b.math('ADD', b.math('MULTIPLY', ax, 0.5), b.math('MULTIPLY', ay, 0.8660254)), ax)
    b.link(b.math('SUBTRACT', 0.5, hexd), go.inputs['Edge'])
    b.link(b.vmath('SUBTRACT', p, gv), go.inputs['Cell'])


# ---------------------------------------------------------------- shared material chains
def wear_chain(b, base_rgb, dirt_rgb, grime=0.5, scuffs=0.5, pits=0.5, bump=0.25, seed_attr=True):
    """Returns (color_socket, rough_add_socket, normal_socket)."""
    rest = b.attr('rest')
    seed = b.math('MULTIPLY', b.attr('prand', 'Fac'), 37.0) if seed_attr else 0.0
    w = b.group('KS_Wear', Vector=rest, Grime=grime, Scuffs=scuffs, Pits=pits, Seed=seed)
    col = b.mix('RGBA', w.outputs['Dirt'], base_rgb, dirt_rgb)
    bn = b.n('ShaderNodeBump')
    bn.inputs['Strength'].default_value = bump
    bn.inputs['Distance'].default_value = 0.0015
    b.link(w.outputs['Height'], bn.inputs['Height'])
    return col, w.outputs['Rough'], bn.outputs['Normal'], rest, bn


def painted(name, base, rough, dirt, gltf, grime=0.5, scuffs=0.6, pits=0.6, metal=0.0, coat=0.0, spec_tint=None):
    m, b, out = new_mat(name, gltf)
    col, radd, nrm, rest, bn = wear_chain(b, base, dirt, grime, scuffs, pits)
    # per-part tint variation
    pr = b.attr('prand', 'Fac')
    col = b.mix('RGBA', b.math('MULTIPLY', pr, 0.12), col, (base[0] * 0.92, base[1] * 0.92, base[2] * 0.9), blend='MIX')
    r = b.math('ADD', b.math('ADD', rough, radd), b.math('MULTIPLY', pr, 0.08))
    p = b.bsdf(col, metal, r, Normal=nrm)
    if coat:
        b.setin(p, 'Coat Weight', coat)
        b.setin(p, 'Coat Roughness', 0.2)
    b.link(p.outputs[0], out.inputs['Surface'])
    return m, b, p, rest


def metal_tinted(name, base, rough, gltf, tint_nm=150.0, pits=0.5, scuffs=0.8, aniso=0.0):
    """Metal with heat tint: the 'tint' attribute sets oxide thickness (thin-film interference:
    straw -> bronze -> purple -> blue as the oxide grows)."""
    m, b, out = new_mat(name, gltf)
    col, radd, nrm, rest, bn = wear_chain(b, base, (base[0] * 0.55, base[1] * 0.52, base[2] * 0.5), 0.35, scuffs, pits, 0.3)
    tint = b.attr('tint', 'Fac')
    th = b.math('MULTIPLY', b.math('POWER', tint, 0.8), tint_nm)
    col = b.mix('RGBA', b.math('MULTIPLY', tint, 0.35), col, (base[0] * 0.6, base[1] * 0.55, base[2] * 0.5))
    p = b.bsdf(col, 1.0, b.math('ADD', rough, radd), Normal=nrm)
    b.setin(p, 'Thin Film Thickness', th)
    b.setin(p, 'Thin Film IOR', 2.4)
    if aniso:
        b.setin(p, 'Anisotropic', aniso)
    b.link(p.outputs[0], out.inputs['Surface'])
    return m, b, p


def blackbody_glow(b, temp_sock, strength_sock):
    bb = b.n('ShaderNodeBlackbody')
    b.link(temp_sock, bb.inputs['Temperature'])
    return bb.outputs['Color'], strength_sock


# ---------------------------------------------------------------- materials
def build_materials():
    build_groups()

    # off-white thermal-control paint (ceramic-silicate white, slightly yellowed by UV)
    painted("ks_paint_white", (0.70, 0.69, 0.64), 0.55, (0.36, 0.33, 0.28),
            {"base": (0.70, 0.69, 0.64), "metal": 0.0, "rough": 0.55}, grime=0.55, scuffs=0.7, pits=0.7)
    # light grey paint variant for panels
    painted("ks_paint_grey", (0.42, 0.42, 0.41), 0.5, (0.2, 0.19, 0.17),
            {"base": (0.42, 0.42, 0.41), "metal": 0.0, "rough": 0.5})
    # black stencil paint
    painted("ks_stencil", (0.018, 0.018, 0.02), 0.6, (0.05, 0.05, 0.05),
            {"base": (0.02, 0.02, 0.02), "metal": 0.0, "rough": 0.6}, grime=0.2, scuffs=0.9, pits=0.8)
    # orange accent paint (connector caps, tie-downs)
    painted("ks_paint_orange", (0.62, 0.17, 0.03), 0.45, (0.3, 0.1, 0.03),
            {"base": (0.62, 0.17, 0.03), "metal": 0.0, "rough": 0.45})

    # gold MLI: aluminised polyimide, crinkled, quilted
    m, b, out = new_mat("ks_mli_gold", {"base": (0.85, 0.48, 0.12), "metal": 1.0, "rough": 0.25})
    rest = b.attr('rest')
    pr = b.attr('prand', 'Fac')
    warp = b.vmath('ADD', rest, b.vmath('SCALE', b.noise(rest, 2.5, 2).outputs['Color'], None, scale=0.35))
    vo = b.voronoi(warp, 5.5, 'F2')
    vo1 = b.voronoi(warp, 5.5, 'F1')
    ridge = b.maprange(b.math('SUBTRACT', vo.outputs['Distance'], vo1.outputs['Distance']), 0.0, 0.3, 0.0, 1.0)
    ridge = b.math('POWER', ridge, 0.5)
    mid = b.noise(rest, 11.0, 4, 0.55, distortion=0.3).outputs['Fac']
    fine = b.noise(rest, 45.0, 2, 0.5).outputs['Fac']
    h = b.math('ADD', b.math('MULTIPLY', ridge, 0.6), b.math('MULTIPLY', mid, 0.35))
    h = b.math('ADD', h, b.math('MULTIPLY', fine, 0.05))
    bn = b.n('ShaderNodeBump')
    bn.inputs['Strength'].default_value = 0.6
    bn.inputs['Distance'].default_value = 0.012
    b.link(h, bn.inputs['Height'])
    sep = b.n('ShaderNodeSeparateColor'); b.link(vo1.outputs['Color'], sep.inputs[0])
    var = b.math('ADD', b.math('MULTIPLY', sep.outputs[0], 0.3), b.math('MULTIPLY', pr, 0.3))
    col = b.mix('RGBA', var, (0.98, 0.66, 0.24), (0.82, 0.45, 0.11))
    w = b.group('KS_Wear', Vector=rest, Grime=0.35, Scuffs=0.3, Pits=0.6, Seed=b.math('MULTIPLY', pr, 37.0))
    col = b.mix('RGBA', b.math('MULTIPLY', w.outputs['Dirt'], 0.8), col, (0.35, 0.18, 0.06))
    rough = b.math('ADD', b.maprange(mid, 0.3, 0.7, 0.16, 0.38), w.outputs['Rough'])
    p = b.bsdf(col, 1.0, rough, Normal=bn.outputs['Normal'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # silver MLI / beta cloth (used on a few blankets and the arm joint boots)
    m, b, out = new_mat("ks_mli_silver", {"base": (0.75, 0.75, 0.74), "metal": 1.0, "rough": 0.3})
    rest = b.attr('rest')
    vo = b.voronoi(rest, 11.0, 'F2'); vo1 = b.voronoi(rest, 11.0, 'F1')
    ridge = b.maprange(b.math('SUBTRACT', vo.outputs['Distance'], vo1.outputs['Distance']), 0.0, 0.25)
    fine = b.noise(rest, 30.0, 5, 0.6).outputs['Fac']
    bn = b.n('ShaderNodeBump'); bn.inputs['Strength'].default_value = 0.45; bn.inputs['Distance'].default_value = 0.004
    b.link(b.math('ADD', b.math('MULTIPLY', ridge, 0.6), b.math('MULTIPLY', fine, 0.4)), bn.inputs['Height'])
    p = b.bsdf((0.78, 0.78, 0.77), 1.0, b.maprange(fine, 0.3, 0.7, 0.18, 0.4), Normal=bn.outputs['Normal'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # carbon-fibre composite (twill weave sheen under a thin resin coat)
    m, b, out = new_mat("ks_carbon", {"base": (0.03, 0.03, 0.032), "metal": 0.0, "rough": 0.32})
    col, radd, nrm, rest, bn = wear_chain(b, (0.028, 0.028, 0.03), (0.06, 0.055, 0.05), 0.3, 0.8, 0.5, 0.2)
    ck = b.n('ShaderNodeTexChecker'); b.link(rest, ck.inputs['Vector']); ck.inputs['Scale'].default_value = 260.0
    ckf = b.n('ShaderNodeRGBToBW'); b.link(ck.outputs['Color'], ckf.inputs[0])
    r = b.math('ADD', b.maprange(ckf.outputs[0], 0.0, 1.0, 0.22, 0.42), radd)
    p = b.bsdf(col, 0.0, r, Normal=nrm, Coat_Weight=0.35, Coat_Roughness=0.12, Anisotropic=0.4)
    b.link(p.outputs[0], out.inputs['Surface'])

    # carbon overwrapped tank (helical winding)
    m, b, out = new_mat("ks_tank", {"base": (0.05, 0.05, 0.055), "metal": 0.0, "rough": 0.3})
    col, radd, nrm, rest, bn = wear_chain(b, (0.045, 0.045, 0.05), (0.08, 0.07, 0.06), 0.3, 0.5, 0.4, 0.2)
    wv = b.n('ShaderNodeTexWave', wave_type='BANDS', bands_direction='DIAGONAL')
    b.link(rest, wv.inputs['Vector']); wv.inputs['Scale'].default_value = 60.0
    r = b.math('ADD', b.maprange(wv.outputs['Fac'], 0.0, 1.0, 0.2, 0.38), radd)
    p = b.bsdf(col, 0.0, r, Normal=nrm, Coat_Weight=0.5, Coat_Roughness=0.1)
    b.link(p.outputs[0], out.inputs['Surface'])

    # metals
    metal_tinted("ks_titanium", (0.52, 0.50, 0.47), 0.33, {"base": (0.52, 0.5, 0.47), "metal": 1.0, "rough": 0.33}, 160.0, aniso=0.3)
    metal_tinted("ks_steel", (0.62, 0.62, 0.62), 0.22, {"base": (0.62, 0.62, 0.62), "metal": 1.0, "rough": 0.22}, 140.0)
    painted("ks_anod_grey", (0.11, 0.11, 0.12), 0.38, (0.05, 0.05, 0.05),
            {"base": (0.11, 0.11, 0.12), "metal": 0.8, "rough": 0.38}, grime=0.3, scuffs=0.9, pits=0.5, metal=0.8)
    painted("ks_anod_black", (0.018, 0.018, 0.02), 0.42, (0.04, 0.04, 0.04),
            {"base": (0.02, 0.02, 0.02), "metal": 0.6, "rough": 0.42}, grime=0.2, scuffs=0.9, pits=0.5, metal=0.6)
    painted("ks_anod_gold", (0.55, 0.38, 0.12), 0.3, (0.2, 0.14, 0.06),
            {"base": (0.55, 0.38, 0.12), "metal": 1.0, "rough": 0.3}, grime=0.2, scuffs=0.6, pits=0.4, metal=1.0)
    m, b, out = new_mat("ks_chrome", {"base": (0.9, 0.9, 0.9), "metal": 1.0, "rough": 0.07})
    col, radd, nrm, rest, bn = wear_chain(b, (0.9, 0.9, 0.9), (0.6, 0.6, 0.6), 0.1, 0.9, 0.2, 0.1)
    p = b.bsdf(col, 1.0, b.math('ADD', 0.07, b.math('MULTIPLY', radd, 0.5)), Normal=nrm)
    b.link(p.outputs[0], out.inputs['Surface'])

    # REBCO tape windings: copper stabiliser layer shows in the jacket gap; faint field glow with charge
    m, b, out = new_mat("ks_copper", {"base": (0.9, 0.42, 0.28), "metal": 1.0, "rough": 0.3})
    rest = b.attr('rest')
    sx = b.n('ShaderNodeSeparateXYZ'); b.link(rest, sx.inputs[0])
    ang = b.math('ARCTAN2', sx.outputs['Z'], sx.outputs['X'])
    stripes = b.math('SINE', b.math('MULTIPLY', ang, 700.0))
    bn = b.n('ShaderNodeBump'); bn.inputs['Strength'].default_value = 0.35; bn.inputs['Distance'].default_value = 0.001
    b.link(stripes, bn.inputs['Height'])
    col = b.mix('RGBA', b.maprange(stripes, -1, 1, 0, 0.3), (0.92, 0.45, 0.30), (0.55, 0.22, 0.12))
    p = b.bsdf(col, 1.0, 0.28, Normal=bn.outputs['Normal'])
    ch = b.drv('charge')
    b.setin(p, 'Emission Color', (0.35, 0.5, 1.0))
    b.setin(p, 'Emission Strength', b.math('MULTIPLY', b.math('POWER', ch, 2.0), 3.0))
    b.link(p.outputs[0], out.inputs['Surface'])

    # cryostat jacket of the superconducting coils: dark blue-grey
    m, b, out = new_mat("ks_coil_jacket", {"base": (0.05, 0.065, 0.09), "metal": 0.75, "rough": 0.32})
    col, radd, nrm, rest, bn = wear_chain(b, (0.045, 0.06, 0.085), (0.03, 0.03, 0.035), 0.25, 0.8, 0.5, 0.25)
    tint = b.attr('tint', 'Fac')
    p = b.bsdf(col, 0.75, b.math('ADD', 0.32, radd), Normal=nrm, Coat_Weight=0.25, Coat_Roughness=0.25)
    b.setin(p, 'Thin Film Thickness', b.math('MULTIPLY', tint, 160.0))
    b.setin(p, 'Thin Film IOR', 2.3)
    b.link(p.outputs[0], out.inputs['Surface'])

    # coil bore glow ring (field-ionised residual gas inside the coil bore)
    m, b, out = new_mat("ks_coil_glow", {"base": (0.05, 0.07, 0.1), "metal": 0.0, "rough": 0.4, "emit": (0.3, 0.45, 1.0)})
    ch = b.drv('charge')
    em = b.n('ShaderNodeEmission')
    b.setin(em, 'Color', (0.32, 0.45, 1.0))
    b.link(b.math('MULTIPLY', b.math('POWER', ch, 1.6), 14.0), em.inputs['Strength'])
    base = b.bsdf((0.04, 0.05, 0.07), 0.6, 0.35)
    add = b.n('ShaderNodeAddShader')
    b.link(base.outputs[0], add.inputs[0]); b.link(em.outputs[0], add.inputs[1])
    b.link(add.outputs[0], out.inputs['Surface'])

    # Casimir plates: optically flat mirror with thin-film interference coating
    m, b, out = new_mat("ks_plate", {"base": (0.9, 0.9, 0.92), "metal": 1.0, "rough": 0.03})
    rest = b.attr('rest')
    pr = b.attr('prand', 'Fac')
    sx = b.n('ShaderNodeSeparateXYZ'); b.link(rest, sx.inputs[0])
    rad = b.math('SQRT', b.math('ADD', b.math('MULTIPLY', sx.outputs['X'], sx.outputs['X']),
                                b.math('MULTIPLY', sx.outputs['Z'], sx.outputs['Z'])))
    thick = b.math('ADD', 330.0, b.math('MULTIPLY', b.math('SINE', b.math('ADD', b.math('MULTIPLY', rad, 9.0), b.math('MULTIPLY', pr, 6.28))), 170.0))
    thick = b.math('ADD', thick, b.math('MULTIPLY', b.noise(rest, 3.0, 2).outputs['Fac'], 120.0))
    ch = b.drv('charge')
    p = b.bsdf((0.93, 0.93, 0.95), 1.0, 0.035)
    b.setin(p, 'Thin Film Thickness', thick)
    b.setin(p, 'Thin Film IOR', 1.7)
    # charged cavity: field-lit plates glow in interference colours (hue walks with radius and view angle)
    lw = b.n('ShaderNodeLayerWeight'); lw.inputs['Blend'].default_value = 0.5
    hue = b.math('FRACT', b.math('ADD', b.math('ADD', b.math('MULTIPLY', rad, 2.6), b.math('MULTIPLY', lw.outputs['Facing'], 0.8)), b.math('MULTIPLY', pr, 0.35)))
    cc = b.n('ShaderNodeCombineColor', mode='HSV')
    b.link(hue, cc.inputs[0]); cc.inputs[1].default_value = 0.62; cc.inputs[2].default_value = 1.0
    b.link(cc.outputs[0], p.inputs['Emission Color'])
    b.link(b.math('MULTIPLY', b.math('POWER', ch, 2.5), 0.55), p.inputs['Emission Strength'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # plate rims: hot edges of the cavity glow violet-white with charge
    m, b, out = new_mat("ks_plate_rim", {"base": (0.6, 0.6, 0.65), "metal": 1.0, "rough": 0.2, "emit": (0.6, 0.5, 1.0)})
    ch = b.drv('charge'); pu = b.drv('pulse')
    p = b.bsdf((0.6, 0.6, 0.66), 1.0, 0.18)
    b.setin(p, 'Thin Film Thickness', 420.0); b.setin(p, 'Thin Film IOR', 1.6)
    b.setin(p, 'Emission Color', (0.5, 0.42, 1.0))
    b.setin(p, 'Emission Strength', b.math('ADD', b.math('MULTIPLY', b.math('POWER', ch, 1.8), 8.0), b.math('MULTIPLY', pu, 300.0)))
    b.link(p.outputs[0], out.inputs['Surface'])

    # petal outer: white ceramic tiles (glossier than paint)
    painted("ks_ceramic", (0.80, 0.79, 0.75), 0.32, (0.42, 0.38, 0.32),
            {"base": (0.8, 0.79, 0.75), "metal": 0.0, "rough": 0.32}, grime=0.4, scuffs=0.5, pits=0.8, coat=0.15)

    # petal outer: individually fitted ceramic tiles with dark gap filler (UV = metres on the petal)
    m, b, out = new_mat("ks_ceramic_tile", {"base": (0.78, 0.77, 0.73), "metal": 0.0, "rough": 0.38})
    uv = b.n('ShaderNodeUVMap').outputs[0]
    sc_ = b.vmath('DIVIDE', uv, (0.155, 0.155, 1.0))
    fl = b.vmath('FLOOR', sc_)
    fr = b.vmath('SUBTRACT', sc_, fl)
    sx = b.n('ShaderNodeSeparateXYZ'); b.link(fr, sx.inputs[0])
    ex = b.math('MINIMUM', sx.outputs['X'], b.math('SUBTRACT', 1.0, sx.outputs['X']))
    ey = b.math('MINIMUM', sx.outputs['Y'], b.math('SUBTRACT', 1.0, sx.outputs['Y']))
    seam = b.maprange(b.math('MINIMUM', ex, ey), 0.0, 0.022, 1.0, 0.0)
    wn = b.n('ShaderNodeTexWhiteNoise', noise_dimensions='3D'); b.link(fl, wn.inputs['Vector'])
    base = b.mix('RGBA', b.math('MULTIPLY', wn.outputs['Value'], 0.7), (0.80, 0.79, 0.75), (0.66, 0.65, 0.61))
    rest = b.attr('rest')
    w = b.group('KS_Wear', Vector=rest, Grime=0.5, Scuffs=0.5, Pits=0.8, Seed=0.0)
    col = b.mix('RGBA', w.outputs['Dirt'], base, (0.40, 0.36, 0.30))
    col = b.mix('RGBA', b.math('MULTIPLY', seam, 0.75), col, (0.16, 0.15, 0.14))
    bn = b.n('ShaderNodeBump'); bn.inputs['Strength'].default_value = 0.5; bn.inputs['Distance'].default_value = 0.003
    b.link(b.math('ADD', b.math('MULTIPLY', seam, -1.0), w.outputs['Height']), bn.inputs['Height'])
    rr = b.math('ADD', b.math('ADD', 0.36, b.math('MULTIPLY', seam, 0.35)), b.math('ADD', w.outputs['Rough'], b.math('MULTIPLY', wn.outputs['Value'], 0.08)))
    p = b.bsdf(col, 0.0, rr, Normal=bn.outputs['Normal'], Coat_Weight=0.12, Coat_Roughness=0.25)
    b.link(p.outputs[0], out.inputs['Surface'])

    # petal inner: black high-emissivity hex-cell surface; glows dull red when hot
    m, b, out = new_mat("ks_petal_inner", {"base": (0.02, 0.02, 0.022), "metal": 0.0, "rough": 0.7})
    uv = b.n('ShaderNodeUVMap').outputs[0]
    hx = b.group('KS_Hex', Vector=uv, Scale=28.0)
    walls = b.maprange(hx.outputs['Edge'], 0.0, 0.07, 1.0, 0.0)
    rest = b.attr('rest')
    w = b.group('KS_Wear', Vector=rest, Grime=0.2, Scuffs=0.4, Pits=0.6, Seed=0.0)
    col = b.mix('RGBA', walls, (0.012, 0.012, 0.014), (0.05, 0.05, 0.055))
    bn = b.n('ShaderNodeBump'); bn.inputs['Strength'].default_value = 0.6; bn.inputs['Distance'].default_value = 0.003
    b.link(b.math('ADD', walls, w.outputs['Height']), bn.inputs['Height'])
    p = b.bsdf(col, 0.0, b.maprange(walls, 0, 1, 0.78, 0.45), Normal=bn.outputs['Normal'])
    heat = b.drv('heat')
    temp = b.math('ADD', 300.0, b.math('MULTIPLY', heat, 420.0))
    bb = b.n('ShaderNodeBlackbody'); b.link(temp, bb.inputs['Temperature'])
    b.link(bb.outputs['Color'], p.inputs['Emission Color'])
    k = b.math('POWER', b.math('DIVIDE', temp, 720.0), 6.0)
    b.link(b.math('MULTIPLY', b.math('MULTIPLY', k, b.maprange(heat, 0.25, 1.0)), 0.004), p.inputs['Emission Strength'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # radiator panels: white emitter coating; at full heat the coolant loop runs near 800 K -> dull red
    m, b, out = new_mat("ks_radiator", {"base": (0.74, 0.74, 0.72), "metal": 0.0, "rough": 0.4, "emit": (0.8, 0.1, 0.0)})
    col, radd, nrm, rest, bn = wear_chain(b, (0.60, 0.60, 0.58), (0.33, 0.31, 0.27), 0.55, 0.5, 0.7, 0.25)
    heat = b.drv('heat')
    glowmask = b.attr('glow', 'Fac')           # 1 on coolant pipes, 0.55 on the fin between pipes
    temp = b.math('ADD', 300.0, b.math('MULTIPLY', heat, b.math('ADD', 400.0, b.math('MULTIPLY', glowmask, 100.0))))
    bb = b.n('ShaderNodeBlackbody'); b.link(temp, bb.inputs['Temperature'])
    k = b.math('POWER', b.math('DIVIDE', temp, 800.0), 8.0)
    stren = b.math('MULTIPLY', b.math('MULTIPLY', k, b.maprange(heat, 0.3, 1.0)), 0.035)
    # hot coating darkens slightly (emissivity coating, sooting)
    pipe = b.math('GREATER_THAN', glowmask, 0.9)
    col = b.mix('RGBA', b.math('MULTIPLY', pipe, 0.85), col, (0.42, 0.42, 0.42))
    p = b.bsdf(col, b.math('MULTIPLY', pipe, 0.7), b.math('ADD', b.math('SUBTRACT', 0.42, b.math('MULTIPLY', pipe, 0.15)), radd), Normal=nrm)
    b.link(bb.outputs['Color'], p.inputs['Emission Color'])
    b.link(stren, p.inputs['Emission Strength'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # niobium C-103 bell, silicide coated: radiatively cooled, glows orange when firing
    m, b, out = new_mat("ks_niobium", {"base": (0.3, 0.29, 0.28), "metal": 0.7, "rough": 0.5, "emit": (1.0, 0.4, 0.1)})
    col, radd, nrm, rest, bn = wear_chain(b, (0.30, 0.29, 0.28), (0.16, 0.15, 0.14), 0.3, 0.6, 0.4, 0.25)
    tint = b.attr('tint', 'Fac')        # ~1 at the throat, 0 at the lip
    burn = b.drv('burn'); heat = b.drv('heat')
    x = b.math('MAXIMUM', burn, b.math('MULTIPLY', heat, 0.55))
    temp = b.math('ADD', 420.0, b.math('MULTIPLY', b.math('MULTIPLY', x, b.math('ADD', 0.55, b.math('MULTIPLY', tint, 0.45))), 1250.0))
    bb = b.n('ShaderNodeBlackbody'); b.link(temp, bb.inputs['Temperature'])
    k = b.math('POWER', b.math('DIVIDE', temp, 1600.0), 4.0)
    p = b.bsdf(col, 0.7, b.math('ADD', 0.5, radd), Normal=nrm)
    b.setin(p, 'Thin Film Thickness', b.math('MULTIPLY', tint, 90.0)); b.setin(p, 'Thin Film IOR', 2.2)
    b.link(bb.outputs['Color'], p.inputs['Emission Color'])
    b.link(b.math('MULTIPLY', b.math('MULTIPLY', k, b.maprange(temp, 650.0, 900.0)), 9.0), p.inputs['Emission Strength'])
    b.link(p.outputs[0], out.inputs['Surface'])

    # inner throats (reaction chamber exit, pod discharge channel): plasma-lit white-violet
    m, b, out = new_mat("ks_hot_throat", {"base": (0.1, 0.1, 0.1), "metal": 0.0, "rough": 0.5, "emit": (1.0, 0.8, 1.0)})
    burn = b.drv('burn')
    em = b.n('ShaderNodeEmission'); b.setin(em, 'Color', (1.0, 0.78, 0.95))
    b.link(b.math('MULTIPLY', b.math('POWER', burn, 1.5), 60.0), em.inputs['Strength'])
    base = b.bsdf((0.05, 0.05, 0.05), 0.5, 0.5)
    add = b.n('ShaderNodeAddShader'); b.link(base.outputs[0], add.inputs[0]); b.link(em.outputs[0], add.inputs[1])
    b.link(add.outputs[0], out.inputs['Surface'])

    # phased-array tiles
    m, b, out = new_mat("ks_antenna", {"base": (0.06, 0.07, 0.08), "metal": 0.4, "rough": 0.35})
    col, radd, nrm, rest, bn = wear_chain(b, (0.05, 0.06, 0.07), (0.03, 0.03, 0.03), 0.2, 0.5, 0.5, 0.2)
    p = b.bsdf(col, 0.45, b.math('ADD', 0.3, radd), Normal=nrm, Coat_Weight=0.3, Coat_Roughness=0.1)
    b.link(p.outputs[0], out.inputs['Surface'])

    m, b, out = new_mat("ks_baffle_black", {"base": (0.004, 0.004, 0.004), "metal": 0.0, "rough": 0.95})
    p = b.bsdf((0.004, 0.004, 0.005), 0.0, 0.95)
    b.link(p.outputs[0], out.inputs['Surface'])

    m, b, out = new_mat("ks_lens", {"base": (0.01, 0.012, 0.02), "metal": 0.0, "rough": 0.02})
    p = b.bsdf((0.008, 0.01, 0.02), 0.0, 0.02, Coat_Weight=1.0, Coat_Roughness=0.0, Thin_Film_Thickness=280.0, Thin_Film_IOR=1.38)
    b.link(p.outputs[0], out.inputs['Surface'])

    painted("ks_cable", (0.035, 0.035, 0.035), 0.55, (0.06, 0.06, 0.06),
            {"base": (0.035, 0.035, 0.035), "metal": 0.0, "rough": 0.55}, grime=0.2, scuffs=0.5, pits=0.2)
    painted("ks_kapton", (0.55, 0.25, 0.05), 0.3, (0.3, 0.12, 0.03),
            {"base": (0.55, 0.25, 0.05), "metal": 0.0, "rough": 0.3}, grime=0.2, scuffs=0.5, pits=0.2, coat=0.4)
    metal_tinted("ks_tungsten", (0.27, 0.27, 0.28), 0.42, {"base": (0.27, 0.27, 0.28), "metal": 1.0, "rough": 0.42}, 170.0, pits=0.8)
    painted("ks_rubber", (0.02, 0.02, 0.02), 0.8, (0.04, 0.04, 0.04),
            {"base": (0.02, 0.02, 0.02), "metal": 0.0, "rough": 0.8}, grime=0.1, scuffs=0.3, pits=0.1)

    build_fx_materials()


def bone_mapped_coords(b, bone):
    """World position -> bone-local coordinates. The Mapping node (TEXTURE = inverse transform)
    is driven by the bone's world location/rotation (wired in ks_drivers.py), so volume shading
    follows the skinned FX mesh."""
    tc = b.n('ShaderNodeTexCoord')
    mp = b.n('ShaderNodeMapping', vector_type='TEXTURE')
    mp.name = mp.label = 'bonemap_' + bone
    b.link(tc.outputs['Object'], mp.inputs['Vector'])
    return mp.outputs[0]


def plume_volume(name, bone, axial0, L_min, L_max, r0, div, gain, core_gain, prop='burn', d_end=30.0):
    """Emission-only volume: white-hot core fading to a pink-violet Balmer glow.
    bone-local +Y is the exhaust direction; axial0 is the throat distance along the bone."""
    m, b, out = new_mat(name)
    p = bone_mapped_coords(b, bone)
    sx = b.n('ShaderNodeSeparateXYZ'); b.link(p, sx.inputs[0])
    d = b.math('MAXIMUM', b.math('SUBTRACT', sx.outputs['Y'], axial0), 0.0)
    before = b.math('LESS_THAN', b.math('SUBTRACT', sx.outputs['Y'], axial0), -0.02)
    rr = b.math('SQRT', b.math('ADD', b.math('MULTIPLY', sx.outputs['X'], sx.outputs['X']),
                               b.math('MULTIPLY', sx.outputs['Z'], sx.outputs['Z'])))
    burn = b.drv(prop)
    L = b.math('ADD', L_min, b.math('MULTIPLY', b.math('POWER', burn, 1.5), L_max - L_min))
    w = b.math('ADD', r0, b.math('MULTIPLY', d, div))            # plume radius grows with distance
    q = b.math('DIVIDE', rr, w)
    radial = b.math('EXPONENT', b.math('MULTIPLY', b.math('MULTIPLY', q, q), -2.2))
    axial = b.math('EXPONENT', b.math('DIVIDE', b.math('MULTIPLY', d, -1.0), L))
    # expansion dims the plume (density falls ~ 1/area); keep a little so it reads at range
    area = b.math('DIVIDE', r0 * r0, b.math('MULTIPLY', w, w))
    halo = b.math('MULTIPLY', b.math('MULTIPLY', radial, axial), b.math('ADD', 0.25, b.math('MULTIPLY', area, 0.75)))
    wc = b.math('ADD', r0 * 0.35, b.math('MULTIPLY', d, div * 0.25))
    qc = b.math('DIVIDE', rr, wc)
    core = b.math('MULTIPLY', b.math('EXPONENT', b.math('MULTIPLY', b.math('MULTIPLY', qc, qc), -2.0)),
                  b.math('EXPONENT', b.math('DIVIDE', b.math('MULTIPLY', d, -1.0), b.math('MULTIPLY', L, 0.22))))
    # colour: Balmer pink-violet halo (H-alpha 656 nm + H-beta/gamma), near-white core
    c_halo = b.mix('RGBA', b.maprange(d, 0.0, L_max * 0.5), (0.95, 0.42, 0.85), (0.62, 0.22, 0.95))
    col = b.mix('RGBA', b.math('MINIMUM', b.math('MULTIPLY', core, 3.0), 1.0), c_halo, (1.0, 0.92, 0.96))
    on = b.math('MULTIPLY', b.math('POWER', burn, 1.2), b.math('SUBTRACT', 1.0, before))
    on = b.math('MULTIPLY', on, b.maprange(d, d_end * 0.55, d_end, 1.0, 0.0, interp='SMOOTHSTEP'))
    stren = b.math('MULTIPLY', b.math('ADD', b.math('MULTIPLY', halo, gain), b.math('MULTIPLY', core, core_gain)), on)
    em = b.n('ShaderNodeEmission')
    b.link(col, em.inputs['Color']); b.link(stren, em.inputs['Strength'])
    b.link(em.outputs[0], out.inputs['Volume'])
    m["ks_fx"] = True
    return m


def build_fx_materials():
    from ks_lib import Y_GIMBAL, Y_THROAT, L_WR, L_POD
    # main magnetic-nozzle plume: engine_gimbal bone-local +Y points aft
    plume_volume("fx_plume", "engine_gimbal", axial0=(Y_GIMBAL - Y_THROAT), L_min=1.5, L_max=26.0,
                 r0=0.26, div=0.11, gain=8.0, core_gain=80.0, d_end=26.5)
    # wrist pods: bone-local +Y is radially outward at rest = exhaust direction
    for i in range(1, 5):
        plume_volume(f"fx_pod_plume_{i}", f"wrist_{i}", axial0=L_POD + 0.05, L_min=0.3, L_max=3.2,
                     r0=0.09, div=0.20, gain=14.0, core_gain=70.0, d_end=4.3)

    # RCS puffs: tiny emissive cones on surfaces; 'fx_t' runs 0 at the nozzle to 1 at the tip
    m, b, out = new_mat("fx_rcs")
    rcs = b.drv('rcs')
    t = b.attr('fx_t', 'Fac')
    gate = b.attr('glow', 'Fac')
    lw = b.n('ShaderNodeLayerWeight'); lw.inputs['Blend'].default_value = 0.5
    face = b.math('POWER', b.math('SUBTRACT', 1.0, lw.outputs['Facing']), 2.0)
    fall = b.math('POWER', b.math('SUBTRACT', 1.0, t), 2.5)
    s = b.math('MULTIPLY', b.math('MULTIPLY', b.math('MULTIPLY', face, fall), gate), b.math('MULTIPLY', rcs, 6.0))
    em = b.n('ShaderNodeEmission'); b.setin(em, 'Color', (0.55, 0.62, 1.0)); b.link(s, em.inputs['Strength'])
    tr = b.n('ShaderNodeBsdfTransparent')
    add = b.n('ShaderNodeAddShader'); b.link(tr.outputs[0], add.inputs[0]); b.link(em.outputs[0], add.inputs[1])
    b.link(add.outputs[0], out.inputs['Surface'])
    m["ks_fx"] = True

    # pulse flash: a volume of light at the emitter mouth (tight core + soft halo)
    m, b, out = new_mat("fx_flash")
    pu = b.drv('pulse')
    tc = b.n('ShaderNodeTexCoord')
    d = b.vmath('LENGTH', b.vmath('SUBTRACT', tc.outputs['Object'], (0.0, 4.55, 0.0)))
    core = b.math('EXPONENT', b.math('MULTIPLY', b.math('POWER', b.math('DIVIDE', d, 0.45), 2.0), -1.0))
    halo = b.math('EXPONENT', b.math('DIVIDE', d, -0.9))
    s_ = b.math('MULTIPLY', pu, b.math('ADD', b.math('MULTIPLY', b.math('MULTIPLY', core, b.maprange(d, 1.2, 2.5, 1.0, 0.0)), 260.0), b.math('MULTIPLY', b.math('MULTIPLY', halo, b.maprange(d, 1.2, 2.5, 1.0, 0.0)), 2.2)))
    em = b.n('ShaderNodeEmission'); b.setin(em, 'Color', (0.8, 0.76, 1.0)); b.link(s_, em.inputs['Strength'])
    b.link(em.outputs[0], out.inputs['Volume'])
    m["ks_fx"] = True

    # expanding pulse shell: thin refracting wavefront (spacetime-strain lensing), faint violet rim
    m, b, out = new_mat("fx_shell")
    sh = b.drv('shell')
    gl = b.n('ShaderNodeBsdfRefraction'); gl.inputs['Roughness'].default_value = 0.0
    # thin lensing wavefront, not a solid ball: invert the IOR on back faces so the exit ray bends
    # back out instead of hitting total internal reflection (which rendered a dark opaque rim band)
    geo = b.n('ShaderNodeNewGeometry')
    b.link(b.math('SUBTRACT', 1.035, b.math('MULTIPLY', geo.outputs['Backfacing'], 1.035 - 1.0 / 1.035)), gl.inputs['IOR'])
    gl.inputs['Color'].default_value = (1, 1, 1, 1)
    lw = b.n('ShaderNodeLayerWeight'); lw.inputs['Blend'].default_value = 0.15
    rim = b.math('POWER', lw.outputs['Facing'], 8.0)
    fade = b.math('MULTIPLY', b.math('POWER', b.math('SUBTRACT', 1.0, sh), 1.5), b.math('GREATER_THAN', sh, 0.001))
    em = b.n('ShaderNodeEmission'); b.setin(em, 'Color', (0.6, 0.5, 1.0))
    b.link(b.math('MULTIPLY', b.math('MULTIPLY', rim, fade), 1.2), em.inputs['Strength'])
    tr = b.n('ShaderNodeBsdfTransparent')
    mix = b.n('ShaderNodeMixShader')
    b.link(b.math('MULTIPLY', fade, 0.9), mix.inputs[0])
    b.link(tr.outputs[0], mix.inputs[1]); b.link(gl.outputs[0], mix.inputs[2])
    add = b.n('ShaderNodeAddShader'); b.link(mix.outputs[0], add.inputs[0]); b.link(em.outputs[0], add.inputs[1])
    b.link(add.outputs[0], out.inputs['Surface'])
    m["ks_fx"] = True
