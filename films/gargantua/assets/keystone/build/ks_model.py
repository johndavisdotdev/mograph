# ks_model.py: Keystone geometry, built in rest pose (arms radial, petals closed, radiators deployed).
# Every part is tagged with the bone it will be skinned to (100 % rigid weight).
import bpy, bmesh, math, random
from mathutils import Vector, Matrix, noise
from ks_lib import *

random.seed(417)
BUILT = []          # model objects (exported)
FX = []             # effect objects (Blender render only)
PISTONS = []        # (cyl_bone, rod_bone, A, B, parent_cyl, parent_rod)

ZtoX = R(90, 'Y')


def P(name, bone, **kw):
    return Part(name, bone, **kw)


def done(p, fx=False):
    o = p.build()
    (FX if fx else BUILT).append(o)
    return o


def hexloop(ap, y, ang0=30):
    return [hex_pt(ap, y, k, ang0) for k in range(6)]


def hex_ring(p, y0, y1, ap_out, ap_in, m):
    faces, _ = p.loops_bridge([hexloop(ap_out, y0), hexloop(ap_out, y1), hexloop(ap_in, y1), hexloop(ap_in, y0)],
                              m, closed_profile=True)
    p.recalc(faces)


def hex_solid(p, y0, y1, ap, m):
    faces, bl = p.loops_bridge([hexloop(ap, y0), hexloop(ap, y1)], m)
    f0 = p.cap_loop(bl[0], m)
    f1 = p.cap_loop(bl[1], m)
    p.recalc(faces + [f0, f1])


def nrm(M):
    return (M.to_3x3() @ Vector((0, 0, 1))).normalized()


# ---------------------------------------------------------------- text / glyph decals
def text_mesh(body, size):
    cu = bpy.data.curves.new("tmp_txt", 'FONT')
    cu.body = body
    cu.size = size
    cu.align_x = 'CENTER'
    cu.align_y = 'CENTER'
    cu.space_character = 1.08
    ob = bpy.data.objects.new("tmp_txt", cu)
    bpy.context.scene.collection.objects.link(ob)
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    me = bpy.data.meshes.new_from_object(ob.evaluated_get(dg), depsgraph=dg)
    bpy.data.objects.remove(ob)
    bpy.data.curves.remove(cu)
    return me


def add_mesh(p, me, M, m):
    n0 = len(p.bm.verts)
    nf0 = len(p.bm.faces)
    p.bm.from_mesh(me)
    p.bm.verts.ensure_lookup_table()
    p.bm.faces.ensure_lookup_table()
    for v in p.bm.verts[n0:]:
        v.co = M @ v.co
    idx = p.mi(m)
    for f in p.bm.faces[nf0:]:
        f.material_index = idx


def stencil(p, body, size, M, m="ks_stencil"):
    me = text_mesh(body, size)
    add_mesh(p, me, M, m)
    bpy.data.meshes.remove(me)


def strokes(p, polylines, w, M, m="ks_stencil"):
    for pl in polylines:
        for a, b in zip(pl[:-1], pl[1:]):
            a, b = Vector((a[0], a[1], 0)), Vector((b[0], b[1], 0))
            d = (b - a)
            if d.length < 1e-6:
                continue
            nn = Vector((-d.y, d.x, 0)).normalized() * (w / 2)
            ext = d.normalized() * (w / 2)
            q = [a - ext - nn, b + ext - nn, b + ext + nn, a - ext + nn]
            vs = [p.bm.verts.new(M @ c) for c in q]
            f = p.bm.faces.new(vs)
            f.material_index = p.mi(m)


def glyph(p, M, s=0.12, m="ks_stencil"):
    """Invented Keystone glyph: a keystone voussoir with an arch beneath and the key dot."""
    top, bot, h = 0.5 * s, 0.32 * s, 0.62 * s
    out = [(-top, h / 2), (top, h / 2), (bot, -h / 2), (-bot, -h / 2), (-top, h / 2)]
    arc = [(0.42 * s * math.cos(a), -h / 2 - 0.05 * s + 0.42 * s * math.sin(a))
           for a in [math.pi * (1 - k / 16) for k in range(17)]]
    arc = [(x, y) for (x, y) in arc]
    tick = [(0, h / 2 - 0.12 * s), (0, -h / 2 + 0.1 * s)]
    strokes(p, [out, arc, tick], 0.075 * s, M, m)
    p.cyl(0.05 * s, 0.05 * s, 0.0008, M @ T(0, h / 2 + 0.14 * s, 0), m, 16)


def text_frame_on_face(ang, y, off, flip=False):
    """Text on a spine face: reads along +Y with up = world-ish up (no mirror)."""
    F = face_frame(ang, y, off)
    if not flip:
        L = Matrix(((0, -1, 0, 0), (1, 0, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1)))
    else:
        L = Matrix(((0, 1, 0, 0), (-1, 0, 0, 0), (0, 0, 1, 0), (0, 0, 0, 1)))
    return F @ L


# ---------------------------------------------------------------- spine
def build_spine():
    core = P("spine_core", "body", bevel=0.0)
    hex_solid(core, Y_AFT + 0.02, -0.53, 0.655, "ks_anod_grey")
    hex_solid(core, 0.73, Y_FWD - 0.02, 0.655, "ks_anod_grey")
    done(core)

    fr = P("spine_frames", "body", bevel=0.004)
    for y in [b[0] for b in BAYS] + [Y_FWD]:
        hex_ring(fr, y - 0.024, y + 0.024, AP + 0.024, 0.60, "ks_anod_grey")
    done(fr)
    lg = P("spine_longerons", "body", bevel=0.0)
    for k in range(6):
        a = math.radians(30 + 60 * k)
        c, s = math.cos(a), math.sin(a)
        lg.rod((0.783 * c, Y_AFT, 0.783 * s), (0.783 * c, Y_FWD, 0.783 * s), 0.021, "ks_titanium", segs=10)
    done(lg)

    for (y0, y1, skin) in BAYS:
        if skin == 'paint':
            paint_bay(y0, y1)
        elif skin == 'mli':
            mli_bay(y0, y1)
        else:
            truss_bay(y0, y1)


def paint_bay(y0, y1):
    p = P(f"bay_paint_{y0:+.1f}", "body", bevel=0.005)
    bo = P(f"bay_bolts_{y0:+.1f}", "body", bevel=0.0)
    L = y1 - y0 - 0.07
    W = R_HEX - 0.075
    yc = (y0 + y1) / 2
    for j, ang in enumerate(HEX_FACE_ANG):
        M = face_frame(ang, yc, 0.009)
        mm = "ks_paint_grey" if (j + int(y0 * 2)) % 5 == 0 else "ks_paint_white"
        p.box((W, L, 0.018), M, mm)
        n = nrm(M)
        pts = []
        nx, ny = int(W / 0.085), int(L / 0.085)
        for i in range(nx + 1):
            for sy in (-1, 1):
                pts.append((M @ Vector((-W / 2 + 0.02 + (W - 0.04) * i / nx, sy * (L / 2 - 0.02), 0.009)), n))
        for i in range(1, ny):
            for sx in (-1, 1):
                pts.append((M @ Vector((sx * (W / 2 - 0.02), -L / 2 + 0.02 + (L - 0.04) * i / ny, 0.009)), n))
        bo.bolts(pts, 0.0055, 0.004, "ks_titanium", segs=6)
        # access hatch on some faces
        if (j + int(y0 * 3)) % 3 == 0:
            hy = random.uniform(-0.15, 0.15)
            p.box((0.30, 0.34, 0.004), M @ T(random.uniform(-0.12, 0.12), hy, 0.011), "ks_paint_white")
            hp = [(M @ Vector((sx * 0.13, hy + sy * 0.15, 0.013)), n) for sx in (-1, 1) for sy in (-1, 1)]
            bo.bolts(hp, 0.007, 0.004, "ks_titanium", segs=6)
    done(p)
    done(bo)


def mli_bay(y0, y1):
    p = P(f"bay_mli_{y0:+.1f}", "body", bevel=0.0, smooth=60)
    tp = P(f"bay_mli_tape_{y0:+.1f}", "body", bevel=0.0)
    L = y1 - y0 - 0.05
    W = R_HEX - 0.035
    yc = (y0 + y1) / 2
    for j, ang in enumerate(HEX_FACE_ANG):
        M = face_frame(ang, yc, 0.0)
        off = Vector((j * 3.1 + y0 * 5.3, y0 * 1.7, 0.37 * j))

        def zf(u, v, off=off):
            edge = min(0.5 - abs(u), 0.5 - abs(v))
            taper = min(1.0, edge / 0.07)
            pillow = math.sin(math.pi * (u + 0.5)) * math.sin(math.pi * (v + 0.5))
            q = Vector((u * W, v * L, 0)) + off
            crinkle = noise.noise(q * 6.0) * 0.007 + noise.noise(q * 13.0) * 0.003
            return 0.005 + taper * (0.014 * pillow + crinkle + 0.006)
        mm = "ks_mli_silver" if (j == 4 and y0 < 0) else "ks_mli_gold"
        p.grid(W, L, 24, max(8, int(24 * L / W)), M, mm, zf)
        # tape seams along the long edges and quilting tie-points
        for sx in (-1, 1):
            tp.box((0.022, L, 0.0012), M @ T(sx * (W / 2 - 0.012), 0, 0.0065), "ks_mli_silver" if mm == "ks_mli_gold" else "ks_kapton")
        for (u, v) in [(-0.25, -0.3), (0.25, -0.3), (-0.25, 0.3), (0.25, 0.3), (0, 0)]:
            z = zf(u, v)
            tp.cyl(0.011, 0.011, 0.004, M @ T(u * W, v * L, z + 0.001), "ks_paint_white", 10)
    done(p)
    done(tp)


def truss_bay(y0, y1):
    t = P("truss_bay", "body", bevel=0.0)
    hw = P("truss_hw", "body", bevel=0.004)
    yc = (y0 + y1) / 2
    ya, yb = y0 + 0.03, y1 - 0.03
    for y in (ya, yb):
        hex_solid(hw, y - 0.012, y + 0.012, 0.64, "ks_anod_grey")
    corner = lambda k, y: hex_pt(0.775 / math.cos(math.radians(30)) * math.cos(math.radians(30)), y, k)
    for k in range(6):
        p00, p11 = hex_pt(0.668, ya, k), hex_pt(0.668, yb, (k + 1) % 6)
        p10, p01 = hex_pt(0.668, ya, (k + 1) % 6), hex_pt(0.668, yb, k)
        for a, b in ((p00, p11), (p10, p01)):
            t.rod(a, b, 0.016, "ks_carbon", segs=10)
            d = (b - a).normalized()
            hw.rod(a, a + d * 0.08, 0.025, "ks_titanium", segs=10)
            hw.rod(b, b - d * 0.08, 0.025, "ks_titanium", segs=10)
        mid = (p00 + p11) / 2
        hw.sphere(0.03, T(*mid), "ks_titanium", 12, 6)
    # deuterium tank (carbon overwrapped) with girth ring and struts
    t.sphere(0.46, T(0, yc, 0), "ks_tank", 48, 24)
    hw.torus(0.465, 0.02, T(0, yc, 0) @ ZtoY, "ks_titanium", 64, 8)
    for k in range(6):
        a = math.radians(60 * k)
        rp = Vector((0.465 * math.cos(a), yc, 0.465 * math.sin(a)))
        for y in (ya, yb):
            hp = hex_pt(0.60, y, k, 0)
            t.rod(rp, hp, 0.012, "ks_titanium", segs=8)
    for dx, dz in ((0.0, 1.0), (0.7, -0.7)):
        top = Vector((dx * 0.46, yc, dz * 0.46)) * 1.0
        top.y = yc
        t.rod(top, top + Vector((dx * 0.08, -0.18, dz * 0.08)), 0.018, "ks_steel", segs=10)
        t.rod(top + Vector((dx * 0.08, -0.18, dz * 0.08)), Vector((dx * 0.56, ya + 0.02, dz * 0.56)), 0.018, "ks_steel", segs=10)
    # cable harnesses along two corners
    for k in (1, 4):
        a = math.radians(30 + 60 * k)
        for q, mm in ((0.0, "ks_cable"), (0.025, "ks_kapton"), (-0.025, "ks_cable")):
            base = Vector((0.72 * math.cos(a), 0, 0.72 * math.sin(a)))
            tng = Vector((-math.sin(a), 0, math.cos(a)))
            t.rod(base + tng * q + Vector((0, ya, 0)), base + tng * q + Vector((0, yb, 0)), 0.011, mm, segs=8)
        for y in (yc - 0.3, yc, yc + 0.3):
            hw.box((0.09, 0.03, 0.05), look(Vector((0.72 * math.cos(a), y, 0.72 * math.sin(a))), (math.cos(a), 0, math.sin(a))), "ks_anod_black")
    # radiator coolant pump packages and hinge mounts on +/-X
    for sgn in (-1, 1):
        hw.box((0.2, 0.32, 0.2), T(sgn * 0.42, yc - 0.25, -0.18), "ks_anod_grey")
        hw.cyl(0.07, 0.07, 0.24, T(sgn * 0.42, yc - 0.25, 0.04) @ ZtoY, "ks_titanium")
        hw.box((0.07, 1.06, 0.26), T(sgn * 0.70, yc, 0), "ks_anod_grey")
        for zs in (-1, 1):
            hw.box((0.16, 0.16, 0.03), T(sgn * 0.79, Y_RAD, zs * 0.13), "ks_titanium")
        hw.rod((sgn * 0.79, Y_RAD, -0.15), (sgn * 0.79, Y_RAD, 0.15), 0.022, "ks_steel", segs=12)
        for dy in (-0.05, 0.05):
            t.rod((sgn * 0.42, yc - 0.1, -0.1), (sgn * 0.64, Y_RAD + dy, -0.04), 0.014, "ks_steel", segs=8)
    done(t)
    done(hw)


# ---------------------------------------------------------------- spine details
def rcs_quad(p, fx, ang, y, mount=True):
    F = face_frame(ang, y, 0.018 if mount else 0.02)
    n = nrm(F)
    if mount:
        p.box((0.20, 0.20, 0.02), F @ T(0, 0, 0.0), "ks_anod_grey")
    p.box((0.13, 0.13, 0.07), F @ T(0, 0, 0.045), "ks_anod_grey")
    p.cyl(0.03, 0.03, 0.03, F @ T(0, 0, 0.095), "ks_titanium", 12)
    dirs = [Vector((1, 0, 0)), Vector((-1, 0, 0)), Vector((0, 1, 0)), Vector((0, -1, 0))]
    for k, d in enumerate(dirs):
        dw = (F.to_3x3() @ d).normalized()
        c = F @ Vector((0, 0, 0.055)) + dw * 0.065
        p.cyl(0.016, 0.016, 0.03, look(c + dw * 0.015, dw), "ks_titanium", 10)
        # small bell, throat 6 mm, exit 22 mm
        prof = [(0.008, 0.0), (0.012, 0.012), (0.019, 0.03), (0.022, 0.045), (0.019, 0.045), (0.016, 0.03), (0.009, 0.012), (0.005, 0.0)]
        p.lathe(prof, look(c + dw * 0.028, dw), "ks_steel", 16, closed=True)
        if k == 0:   # tangential nozzle of the frame-dragging sense: station-keeping puff
            ex = c + dw * 0.073
            fx_cone(fx, ex, dw, 0.55, 0.015, 0.20, gate=1.0)


def fx_cone(fx, origin, d, length, r0, r1, gate=1.0, segs=16):
    d = Vector(d).normalized()
    M = look(origin, d)
    prof = [(r0, 0.0), (r1 * 0.55, length * 0.4), (r1, length)]
    fx.lathe(prof, M, "fx_rcs", segs, cap1=True)
    o = Vector(origin)
    old = fx.vfuncs.get('fx_t')
    fx.cones = getattr(fx, 'cones', []) + [(o, d, length, gate)]


def cone_attr(fx):
    def ft(co):
        best = 1.0
        for (o, d, L, g) in fx.cones:
            t = (co - o).dot(d) / L
            rr = ((co - o) - d * (co - o).dot(d)).length
            if -0.01 <= t <= 1.01 and rr < 0.4:
                best = min(best, max(0.0, t))
        return best

    def gt(co):
        for (o, d, L, g) in fx.cones:
            t = (co - o).dot(d) / L
            rr = ((co - o) - d * (co - o).dot(d)).length
            if -0.01 <= t <= 1.01 and rr < 0.4:
                return g
        return 0.0
    fx.vfuncs['fx_t'] = ft
    fx.vfuncs['glow'] = gt


def star_tracker(p, ang, y, tilt=25):
    F = face_frame(ang, y, 0.018)
    p.box((0.16, 0.20, 0.07), F @ T(0, 0, 0.035), "ks_anod_black")
    d = (F.to_3x3() @ Vector((0, math.sin(math.radians(tilt)), math.cos(math.radians(tilt))))).normalized()
    base = F @ Vector((0, 0.01, 0.07))
    # baffle: stepped black tube, open end; lens at the bottom
    prof = [(0.05, 0.0), (0.06, 0.02), (0.062, 0.22), (0.058, 0.22), (0.052, 0.03), (0.04, 0.0)]
    p.lathe(prof, look(base, d), "ks_anod_black", 32, closed=True)
    for k in range(4):
        p.tube(0.058, 0.045, 0.004, look(base + d * (0.06 + 0.045 * k), d), "ks_baffle_black", 32)
    p.cyl(0.04, 0.04, 0.006, look(base + d * 0.01, d), "ks_lens", 32)
    p.cyl(0.064, 0.064, 0.01, look(base + d * 0.215, d), "ks_titanium", 32)


def antenna_array(p, ang, y, w=0.6, h=0.72, nx=8, ny=9):
    F = face_frame(ang, y, 0.018)
    p.box((w + 0.04, h + 0.04, 0.02), F @ T(0, 0, 0.01), "ks_anod_grey")
    tw, th = (w - 0.02) / nx, (h - 0.02) / ny
    for i in range(nx):
        for j in range(ny):
            p.box((tw * 0.86, th * 0.86, 0.008), F @ T(-w / 2 + 0.01 + tw * (i + 0.5), -h / 2 + 0.01 + th * (j + 0.5), 0.024), "ks_antenna")
            if (i + j) % 2 == 0:
                p.box((tw * 0.3, th * 0.3, 0.002), F @ T(-w / 2 + 0.01 + tw * (i + 0.5), -h / 2 + 0.01 + th * (j + 0.5), 0.029), "ks_anod_gold")


def grapple(p, ang, y):
    F = face_frame(ang, y, 0.018)
    p.box((0.34, 0.34, 0.02), F @ T(0, 0, 0.01), "ks_anod_grey")
    p.cyl(0.13, 0.15, 0.04, F @ T(0, 0, 0.04), "ks_titanium", 32)
    p.cyl(0.03, 0.03, 0.16, F @ T(0, 0, 0.13), "ks_steel", 16)
    p.cyl(0.045, 0.045, 0.02, F @ T(0, 0, 0.215), "ks_titanium", 16)
    for k in range(3):
        a = math.radians(90 + 120 * k)
        p.box((0.05, 0.03, 0.06), F @ T(0.1 * math.cos(a), 0.1 * math.sin(a), 0.08) @ R(math.degrees(a), 'Z'), "ks_paint_orange")


def build_details():
    d = P("spine_details", "body", bevel=0.003)
    fx = P("FX_rcs", "body", coll="KS_FX", bevel=0.0)
    # forward and aft RCS quads
    for ang in (60, 120, 240, 300):
        rcs_quad(d, fx, ang, 3.12, mount=True)
        rcs_quad(d, fx, ang, -3.05, mount=False)
    star_tracker(d, 60, 2.25, 25)
    star_tracker(d, 120, 2.05, 30)
    antenna_array(d, 240, 2.2)
    antenna_array(d, 300, 2.2)
    antenna_array(d, 180, -1.0, 0.55, 0.62, 7, 8)   # on the silver MLI bay? keep on mount
    grapple(d, 0, -3.0)
    # beacon lens
    F = face_frame(180, 2.45, 0.018)
    d.cyl(0.05, 0.05, 0.03, F @ T(0, 0, 0.015), "ks_anod_grey", 24)
    d.sphere(0.035, F @ T(0, 0, 0.035), "ks_lens", 24, 12)
    # sun sensors
    for ang, y in ((0, 1.95), (300, -3.3), (120, 2.55)):
        F = face_frame(ang, y, 0.018)
        d.box((0.06, 0.06, 0.03), F @ T(0, 0, 0.015), "ks_anod_black")
        d.box((0.035, 0.035, 0.004), F @ T(0, 0, 0.032), "ks_lens")
    # collar stator bearing races (body side)
    for y in (Y_COLLAR - 0.275, Y_COLLAR + 0.275):
        d.tube(0.88, 0.79, 0.04, T(0, y, 0) @ ZtoY, "ks_steel", 96)
    # slip-ring / drive housing forward of the collar
    d.box((0.30, 0.18, 0.16), T(0, Y_COLLAR + 0.42, 0.74), "ks_anod_grey")
    d.cyl(0.06, 0.06, 0.2, T(0.0, Y_COLLAR + 0.42, 0.84) @ ZtoX, "ks_titanium", 16)
    done(d)
    cone_attr(fx)
    done(fx, fx=True)

    # markings
    mk = P("markings", "body", bevel=0.0)
    stencil(mk, "KS-0417", 0.105, text_frame_on_face(0, 2.25, 0.0185 + 0.0006))
    glyph(mk, text_frame_on_face(0, 1.88, 0.0185 + 0.0006), 0.16)
    stencil(mk, "KS-0417", 0.105, text_frame_on_face(180, -3.0, 0.0185 + 0.0006, flip=True))
    glyph(mk, text_frame_on_face(180, -2.66, 0.0185 + 0.0006, flip=True), 0.14)
    stencil(mk, "SWARM LOT 3 · UNIT 0417 · DO NOT GRAPPLE HERE", 0.018, text_frame_on_face(0, -2.75, 0.0185 + 0.0006))
    stencil(mk, "RCS-F3", 0.03, text_frame_on_face(60, 2.92, 0.0185 + 0.0006))
    stencil(mk, "RCS-A1", 0.03, text_frame_on_face(120, -2.8, 0.0185 + 0.0006))
    stencil(mk, "STR-2", 0.025, text_frame_on_face(60, 2.48, 0.0185 + 0.0006))
    # grapple target ring
    F = face_frame(0, -3.0, 0.0185 + 0.02 + 0.0006)
    done(mk)


# ---------------------------------------------------------------- emitter
def build_emitter():
    e = P("emitter_base", "body", bevel=0.005)
    prof = [(0.30, Y_EM0 - 0.02), (0.84, Y_EM0 - 0.02), (0.90, Y_EM0 + 0.04), (0.90, 3.665), (0.30, 3.665)]
    e.lathe(prof, ZtoY, "ks_anod_grey", 96, closed=True)
    e.tube(1.045, 0.86, 0.07, T(0, Y_PETAL_HINGE, 0) @ ZtoY, "ks_titanium", 96)
    e.cyl(0.67, 0.67, 0.03, T(0, 3.685, 0) @ ZtoY, "ks_anod_black", 96)
    for k, az in enumerate(PETAL_AZ):
        a = math.radians(az)
        rr = Vector((math.cos(a), 0, math.sin(a)))
        tg = Vector((-math.sin(a), 0, math.cos(a)))
        H = rr * R_PETAL_HINGE + Vector((0, Y_PETAL_HINGE, 0))
        Mh = frame(H, tg, rr, tg.cross(rr))     # X=tangent, Y=radial, Z=...
        for s in (-1, 1):
            e.box((0.03, 0.12, 0.10), frame(H + tg * s * 0.16 + rr * 0.02, tg, rr, tg.cross(rr)), "ks_titanium")
        e.rod(H - tg * 0.2, H + tg * 0.2, 0.016, "ks_steel", segs=12)
        e.cyl(0.05, 0.05, 0.10, look(H + tg * 0.27 - rr * 0.02, tg), "ks_anod_black", 20)
        e.cyl(0.03, 0.03, 0.05, look(H + tg * 0.345 - rr * 0.02, tg), "ks_titanium", 16)
        # coil support posts (low-conductivity composite)
        sp = rr * 0.80 + Vector((0, 3.67, 0))
        e.rod(sp, rr * 0.78 + Vector((0, Y_COIL - r_COIL + 0.01, 0)), 0.018, "ks_paint_grey", segs=10)
    # cryocooler on the top of the base
    e.box((0.22, 0.14, 0.12), T(0.0, 3.58, 0.92), "ks_anod_grey")
    e.cyl(0.04, 0.04, 0.16, T(0.0, 3.58, 1.04), "ks_titanium", 16)
    done(e)

    # superconducting torus coil, jacket gap shows the REBCO/copper windings
    c = P("coil", "body", bevel=0.0)
    g0 = 122.0
    hw = 17.0
    Mc = T(0, Y_COIL, 0) @ ZtoY
    c.torus(R_COIL, r_COIL, Mc, "ks_coil_jacket", 128, 20, a0=math.radians(-(g0 + 360 - hw)), a1=math.radians(-(g0 + hw)))
    c.torus(R_COIL, r_COIL * 0.84, Mc, "ks_copper", 24, 20, a0=math.radians(-(g0 + hw)), a1=math.radians(-(g0 - hw)))
    for phi in (g0 - hw, g0 + hw):
        a = math.radians(phi)
        P0 = Vector((R_COIL * math.cos(a), Y_COIL, R_COIL * math.sin(a)))
        tg = Vector((-math.sin(a), 0, math.cos(a)))
        c.cyl(r_COIL + 0.014, r_COIL + 0.014, 0.018, look(P0, tg), "ks_titanium", 32)
    for k in range(12):
        phi = g0 + hw + 8 + k * (360 - 2 * hw - 16) / 11.0
        a = math.radians(phi)
        P0 = Vector((R_COIL * math.cos(a), Y_COIL, R_COIL * math.sin(a)))
        tg = Vector((-math.sin(a), 0, math.cos(a)))
        c.cyl(r_COIL + 0.007, r_COIL + 0.007, 0.025, look(P0, tg), "ks_anod_grey", 32)
    c.tube(R_COIL - r_COIL - 0.002, R_COIL - r_COIL - 0.009, 0.07, T(0, Y_COIL, 0) @ ZtoY, "ks_coil_glow", 96)
    done(c)

    # Casimir plate stack: 12 optically flat plates, nested, 4.3 cm pitch
    p = P("plates", "body", bevel=0.0, smooth=30)
    for k in range(N_PLATES):
        y = Y_PLATE0 + k * PLATE_PITCH
        r = PLATE_R0 + (PLATE_R1 - PLATE_R0) * k / (N_PLATES - 1)
        faces = p.cyl(r, r, PLATE_T, T(0, y, 0) @ ZtoY, "ks_plate", 128)
        rim = p.mi("ks_plate_rim")
        for f in faces:
            f.normal_update()
            if abs(f.normal.y) < 0.5:
                f.material_index = rim
    for k in range(6):
        a = math.radians(60 * k + 30)
        q = Vector((0.43 * math.cos(a), 0, 0.43 * math.sin(a)))
        p.rod(q + Vector((0, 3.70, 0)), q + Vector((0, Y_PLATE0 + 11 * PLATE_PITCH + 0.02, 0)), 0.008, "ks_ceramic", segs=10)
    done(p)


def ogive(s):
    y = Y_PETAL_HINGE + (Y_APEX - Y_PETAL_HINGE) * math.sin(s * math.pi / 2)
    r = R_PETAL_HINGE * (max(0.0, math.cos(s * math.pi / 2)) ** 0.72)
    return r, y


def build_petals():
    NS, NF = 30, 14
    half = math.radians(30 - 0.75)
    O = Vector((0, 3.95, 0))
    for k, az in enumerate(PETAL_AZ):
        p = P(f"petal_{k + 1}", f"petal_{k + 1}", bevel=0.0, smooth=50)
        bm = p.bm
        al = math.radians(az)
        V = []
        for j in range(NS + 1):
            s = 0.997 * j / NS
            r, y = ogive(s)
            row = []
            for i in range(NF + 1):
                ph = al - half + 2 * half * i / NF
                row.append(bm.verts.new((r * math.cos(ph), y, r * math.sin(ph))))
            V.append(row)
        faces = []
        for j in range(NS):
            for i in range(NF):
                faces.append(bm.faces.new((V[j][i], V[j + 1][i], V[j + 1][i + 1], V[j][i + 1])))
        bm.normal_update()
        # make the outer surface face outward
        f0 = faces[len(faces) // 2]
        c0 = f0.calc_center_median()
        if f0.normal.dot(c0 - O) < 0:
            for f in faces:
                f.normal_flip()
        res = bmesh.ops.solidify(bm, geom=faces, thickness=0.024)
        bm.normal_update()
        mo, mi_, mr = p.mi("ks_ceramic_tile"), p.mi("ks_petal_inner"), p.mi("ks_anod_grey")
        uv = bm.loops.layers.uv.verify()
        for f in bm.faces:
            c = f.calc_center_median()
            dd = (c - O)
            q = f.normal.dot(dd.normalized())
            f.material_index = mo if q > 0.35 else (mi_ if q < -0.35 else mr)
            for lp in f.loops:
                co = lp.vert.co
                ph = math.atan2(co.z, co.x) - al
                ph = (ph + math.pi) % (2 * math.pi) - math.pi
                rr = math.hypot(co.x, co.z)
                lp[uv].uv = (ph * max(rr, 0.08), co.y)
        # hinge lug at the base of the petal
        rr = Vector((math.cos(al), 0, math.sin(al)))
        tg = Vector((-math.sin(al), 0, math.cos(al)))
        H = rr * R_PETAL_HINGE + Vector((0, Y_PETAL_HINGE, 0))
        p.cyl(0.032, 0.032, 0.26, look(H, tg), "ks_titanium", 16)
        p.box((0.24, 0.05, 0.12), frame(H + rr * 0.0 + Vector((0, 0.06, 0)), tg, rr, tg.cross(rr)), "ks_titanium")
        # outer stiffening ribs
        for side in (0.0,):
            pts = []
            for j in range(0, NS + 1, 3):
                s = 0.9 * j / NS
                r, y = ogive(s)
                ph = al + side * half
                pts.append(Vector(((r + 0.024) * math.cos(ph), y, (r + 0.024) * math.sin(ph))))
            for a, b in zip(pts[:-1], pts[1:]):
                p.rod(a, b, 0.009, "ks_ceramic", segs=8)
        done(p)


# ---------------------------------------------------------------- radiators
def build_radiator(sgn, bone):
    pan = P(f"rad_panel_{bone}", bone, bevel=0.004)
    pan.vfuncs['glow'] = lambda co: 0.55
    rib = P(f"rad_ribs_{bone}", bone, bevel=0.0)
    rib.vfuncs['glow'] = lambda co: 1.0
    hw = P(f"rad_hw_{bone}", bone, bevel=0.004)
    yc, ch = Y_RAD, RAD_CHORD
    xr, xt = 1.30, RAD_HINGE_X + RAD_LEN
    hw.cyl(0.05, 0.05, 0.23, T(sgn * 0.79, yc, 0), "ks_titanium", 24)
    hw.box((0.44, 0.16, 0.08), T(sgn * (0.79 + 0.26), yc, 0), "ks_anod_grey")
    hw.box((0.1, ch * 0.9, 0.05), T(sgn * (xr - 0.05), yc, 0), "ks_anod_grey")
    for dy in (-0.05, 0.05):
        hw.rod((sgn * 0.84, yc + dy, 0.055), (sgn * (xr - 0.04), yc + dy, 0.055), 0.015, "ks_steel", segs=10)
    seg = 3
    gap = 0.05
    Lp = xt - xr
    for s in range(seg):
        xa = xr + s * (Lp / seg) + gap / 2
        xb = xr + (s + 1) * (Lp / seg) - gap / 2
        pan.box((xb - xa, ch, 0.022), T(sgn * (xa + xb) / 2, yc, 0), "ks_radiator")
        nrib = 18
        for r_ in range(nrib):
            yy = yc - ch / 2 + 0.06 + (ch - 0.12) * r_ / (nrib - 1)
            for zs in (-1, 1):
                rib.rod((sgn * (xa + 0.03), yy, zs * 0.0125), (sgn * (xb - 0.03), yy, zs * 0.0125), 0.0075, "ks_radiator", segs=8)
        for xx in (xa + 0.02, xb - 0.02):
            rib.rod((sgn * xx, yc - ch / 2 + 0.03, 0), (sgn * xx, yc + ch / 2 - 0.03, 0), 0.016, "ks_radiator", segs=10)
        for yy in (yc - ch / 2, yc + ch / 2):
            hw.rod((sgn * xa, yy, 0), (sgn * xb, yy, 0), 0.013, "ks_anod_grey", segs=8)
        if s < seg - 1:
            for yy in (yc - ch * 0.3, yc + ch * 0.3):
                hw.cyl(0.018, 0.018, 0.12, T(sgn * (xb + gap / 2), yy, 0) @ ZtoY, "ks_titanium", 12)
    # tip lanyard / stencil plate
    hw.box((0.06, ch * 0.6, 0.03), T(sgn * (xt + 0.03), yc, 0), "ks_anod_grey")
    done(pan)
    done(rib)
    done(hw)


# ---------------------------------------------------------------- collar and arms
def piston_geom(cyl_bone, rod_bone, A, B, Lb, Lr, pin_axis, rb=0.036, rr=0.019):
    d = (B - A).normalized()
    pc = P(cyl_bone, cyl_bone, bevel=0.003)
    pc.cyl(rb, rb, Lb, look(A + d * (Lb / 2), d), "ks_anod_black", 20)
    pc.cyl(rb * 1.2, rb * 1.2, 0.045, look(A + d * (Lb - 0.022), d), "ks_titanium", 20)
    pc.cyl(rb * 1.15, rb * 1.15, 0.05, look(A + d * 0.04, d), "ks_titanium", 20)
    pc.rod(A - pin_axis * 0.035, A + pin_axis * 0.035, 0.028, "ks_titanium", segs=16)
    pc.rod(A + d * 0.07 + pin_axis * 0.0, A + d * 0.07 + pin_axis * 0.0 + (pin_axis.cross(d)).normalized() * 0.06, 0.008, "ks_cable", segs=6)
    done(pc)
    pr = P(rod_bone, rod_bone, bevel=0.002)
    pr.cyl(rr, rr, Lr, look(B - d * (Lr / 2), d), "ks_chrome", 16)
    pr.cyl(rr * 1.7, rr * 1.7, 0.07, look(B - d * 0.045, d), "ks_titanium", 16)
    pr.rod(B - pin_axis * 0.03, B + pin_axis * 0.03, 0.024, "ks_titanium", segs=16)
    done(pr)


def lug(p, M_local_pt, M, n_dir, depth, m="ks_titanium"):
    """Two cheeks holding a piston eye. n_dir: direction from strut surface to eye (arm frame)."""
    pass


def build_collar():
    c = P("collar", "collar", bevel=0.005)
    prof = [(0.84, -0.25), (1.02, -0.25), (1.06, -0.21), (1.06, -0.07), (1.045, -0.06), (1.045, 0.06), (1.06, 0.07),
            (1.06, 0.21), (1.02, 0.25), (0.84, 0.25)]
    c.lathe([(r, Y_COLLAR + z) for r, z in prof], ZtoY, "ks_paint_white", 128, closed=True)
    c.tube(1.047, 1.0, 0.11, T(0, Y_COLLAR, 0) @ ZtoY, "ks_anod_grey", 128)
    for az in ARM_AZ:
        M = arm_frame(az)
        X, Y, Z = arm_axes(az)
        c.box((0.30, 0.42, 0.34), M @ T(0, -0.36, 0), "ks_anod_grey")
        c.box((0.32, 0.06, 0.36), M @ T(0, -0.52, 0), "ks_titanium")
        c.tube(0.235, 0.18, 0.10, M @ T(0, -0.11, 0) @ ZtoY, "ks_titanium", 48)
        for su in (-1, 1):
            c.cyl(0.075, 0.075, 0.09, M @ T(su * 0.195, -0.33, 0.04) @ ZtoX, "ks_anod_black", 24)
            c.cyl(0.045, 0.045, 0.03, M @ T(su * 0.255, -0.33, 0.04) @ ZtoX, "ks_titanium", 16)
        # shoulder piston anchor (forward face of the pylon)
        A = SH_A
        for su in (-1, 1):
            c.box((0.015, 0.09, 0.11), M @ T(su * 0.04, A.y, A.z + 0.05), "ks_titanium")
        # pylon stencils
    done(c)


SH_A = Vector((0.0, -0.30, -0.25))     # arm-frame anchor on the collar pylon (u, v, w)
SH_B = Vector((0.0, 1.05, -0.155))     # on the upper strut
EL_A = Vector((0.0, L_SH + L_UP - 0.90, -0.20))
EL_B = Vector((0.0, L_SH + L_UP + 0.50, -0.20))


def piston_lengths(A, B, pivot, rng, axis='X', extra=None):
    """Distance range of anchor B rotated about pivot (arm frame) over angle range."""
    ds = []
    for a in rng:
        Rm = Matrix.Rotation(math.radians(a), 3, axis)
        Bp = pivot + Rm @ (B - pivot)
        ds.append((Bp - A).length)
        if extra:
            for e in extra:
                Re = Matrix.Rotation(math.radians(e), 3, 'Z')
                ds.append((pivot + (Re @ Rm) @ (B - pivot) - A).length)
    return min(ds), max(ds)


def build_arm(i, az):
    M = arm_frame(az)
    X, Y, Z = arm_axes(az)
    W = lambda u, v, w: M @ Vector((u, v, w))
    # shoulder gimbal
    sh = P(f"shoulder_{i}", f"shoulder_{i}", bevel=0.004)
    sh.sphere(0.165, M, "ks_anod_grey", 32, 16)
    for su in (-1, 1):
        sh.cyl(0.085, 0.085, 0.10, M @ T(su * 0.17, 0.03, 0) @ ZtoX, "ks_titanium", 24)
        sh.cyl(0.05, 0.05, 0.03, M @ T(su * 0.235, 0.03, 0) @ ZtoX, "ks_anod_black", 16)
    sh.cyl(0.11, 0.135, 0.12, M @ T(0, 0.15, 0) @ ZtoY, "ks_anod_grey", 32)
    sh.cyl(0.145, 0.145, 0.05, M @ T(0, 0.245, 0) @ ZtoY, "ks_titanium", 32)
    done(sh)

    v0, v1 = L_SH, L_SH + L_UP
    up = P(f"upper_{i}", f"upper_{i}", bevel=0.004)
    up.cyl(0.135, 0.135, 0.06, M @ T(0, v0 + 0.03, 0) @ ZtoY, "ks_titanium", 32)
    bo = [(W(0.115 * math.cos(a), v0 + 0.062, 0.115 * math.sin(a)), Y) for a in [k * math.pi / 4 for k in range(8)]]
    up.bolts(bo, 0.008, 0.008, "ks_steel", 6)
    up.cyl(0.10, 0.088, 0.16, M @ T(0, v0 + 0.14, 0) @ ZtoY, "ks_titanium", 32)
    Lt = (v1 - 0.30) - (v0 + 0.22)
    up.cyl(0.085, 0.085, Lt, M @ T(0, v0 + 0.22 + Lt / 2, 0) @ ZtoY @ R(22.5, 'Z'), "ks_carbon", 8)
    up.cyl(0.091, 0.091, 0.55, M @ T(0, v0 + 1.55, 0) @ ZtoY, "ks_mli_silver", 24)
    up.cyl(0.09, 0.112, 0.12, M @ T(0, v1 - 0.27, 0) @ ZtoY, "ks_titanium", 32)
    for su in (-1, 1):
        up.box((0.03, 0.30, 0.22), M @ T(su * 0.095, v1 - 0.10, 0), "ks_titanium")
    up.cyl(0.042, 0.042, 0.27, M @ T(0, v1, 0) @ ZtoX, "ks_steel", 20)
    for su in (-1, 1):
        up.cyl(0.055, 0.055, 0.015, M @ T(su * 0.14, v1, 0) @ ZtoX, "ks_titanium", 20)
    # cable bundle on the +u flank (close to the elbow hinge line, so it barely flexes)
    for k, (du, dw, mm) in enumerate([(0.105, 0.0, "ks_kapton"), (0.11, 0.024, "ks_cable"), (0.11, -0.024, "ks_cable")]):
        up.rod(W(du, v0 + 0.26, dw), W(du, v1 - 0.36, dw), 0.011, mm, segs=8)
    for t in range(6):
        v = v0 + 0.4 + t * 0.36
        up.box((0.05, 0.03, 0.085), M @ T(0.11, v, 0), "ks_anod_black")
    # service loop at the elbow (stays with the upper strut)
    for k in range(10):
        a0, a1 = 2 * math.pi * k / 10, 2 * math.pi * (k + 1) / 10
        p0 = W(0.12 + 0.01 * k / 10, v1 - 0.34 + 0.05 * math.cos(a0), 0.06 * math.sin(a0))
        p1 = W(0.12 + 0.01 * (k + 1) / 10, v1 - 0.34 + 0.05 * math.cos(a1), 0.06 * math.sin(a1))
        up.rod(p0, p1, 0.011, "ks_cable", segs=6)
    # piston lugs on the upper strut (shoulder rod end B, elbow barrel A)
    for Pt in (SH_B, EL_A):
        for su in (-1, 1):
            up.box((0.014, 0.10, 0.15), M @ T(su * 0.038, Pt.y, Pt.z + 0.07), "ks_titanium")
    # data plate on the elbow cheek
    up.box((0.003, 0.16, 0.12), M @ T(0.1115, v1 - 0.12, 0), "ks_paint_white")
    done(up)
    mk = P(f"upper_marks_{i}", f"upper_{i}", bevel=0.0)
    Mt = M @ T(0.113, v1 - 0.12, 0) @ Matrix(((0, 0, 1, 0), (1, 0, 0, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
    stencil(mk, f"A{i}", 0.07, Mt)
    done(mk)

    # forearm
    E = v1
    fa = P(f"forearm_{i}", f"forearm_{i}", bevel=0.004)
    fa.cyl(0.085, 0.085, 0.15, M @ T(0, E, 0) @ ZtoX, "ks_titanium", 32)
    fa.box((0.13, 0.22, 0.15), M @ T(0, E + 0.12, 0), "ks_titanium")
    fa.cyl(0.075, 0.088, 0.12, M @ T(0, E + 0.28, 0) @ ZtoY, "ks_titanium", 32)
    Lf = L_FA - 0.62
    fa.cyl(0.07, 0.07, Lf, M @ T(0, E + 0.34 + Lf / 2, 0) @ ZtoY @ R(22.5, 'Z'), "ks_carbon", 8)
    Wv = E + L_FA
    fa.cyl(0.078, 0.10, 0.12, M @ T(0, Wv - 0.20, 0) @ ZtoY, "ks_titanium", 32)
    fa.tube(0.15, 0.112, 0.08, M @ T(0, Wv - 0.095, 0) @ ZtoY, "ks_anod_grey", 40)
    for su in (-1, 1):
        fa.cyl(0.04, 0.04, 0.07, M @ T(su * 0.135, Wv - 0.2, 0.0) @ ZtoX, "ks_anod_black", 16)
    for k, (du, dw, mm) in enumerate([(0.09, 0.0, "ks_kapton"), (0.095, 0.022, "ks_cable"), (0.095, -0.022, "ks_cable")]):
        fa.rod(W(du, E + 0.35, dw), W(du, Wv - 0.26, dw), 0.01, mm, segs=8)
    for t in range(4):
        fa.box((0.045, 0.03, 0.08), M @ T(0.095, E + 0.5 + t * 0.32, 0), "ks_anod_black")
    for su in (-1, 1):
        fa.box((0.014, 0.10, 0.15), M @ T(su * 0.034, EL_B.y, EL_B.z + 0.07), "ks_titanium")
    done(fa)

    # wrist gimbal + thruster pod
    Wm = M @ T(0, Wv, 0)
    wr = P(f"wrist_{i}", f"wrist_{i}", bevel=0.003)
    wr.sphere(0.105, Wm, "ks_anod_grey", 24, 12)
    wr.torus(0.112, 0.012, Wm @ ZtoX, "ks_titanium", 32, 8)
    wr.cyl(0.07, 0.09, 0.10, Wm @ T(0, 0.10, 0) @ ZtoY, "ks_titanium", 24)
    # pod housing (power processing unit + propellant feed)
    wr.lathe([(0.10, 0.14), (0.145, 0.18), (0.155, 0.22), (0.155, 0.60), (0.135, 0.655)], Wm @ ZtoY, "ks_paint_white", 40, cap0=True, cap1=True)
    wr.tube(0.162, 0.150, 0.05, Wm @ T(0, 0.30, 0) @ ZtoY, "ks_anod_grey", 40)
    wr.tube(0.162, 0.150, 0.03, Wm @ T(0, 0.53, 0) @ ZtoY, "ks_anod_grey", 40)
    # PPU fins
    for a in (45, 135, 225, 315):
        ar = math.radians(a)
        q = Vector((math.cos(ar), 0, math.sin(ar)))
        wr.box((0.004, 0.30, 0.075), Wm @ T(*(q * 0.19 + Vector((0, 0.41, 0)))) @ R(-a, 'Y') @ T(0, 0, 0) @ Matrix.Rotation(math.radians(90), 4, 'Y'), "ks_radiator")
    wr.rod(Wm @ Vector((0.0, 0.12, -0.12)), Wm @ Vector((0.0, 0.64, -0.12)), 0.012, "ks_steel", segs=8)
    wr.cyl(0.02, 0.02, 0.04, Wm @ T(0, 0.64, -0.12), "ks_paint_orange", 10)
    done(wr)
    hot = P(f"wrist_hot_{i}", f"wrist_{i}", bevel=0.002)
    hot.tube(0.135, 0.06, 0.04, Wm @ T(0, 0.675, 0) @ ZtoY, "ks_titanium", 40)
    for a in range(6):
        ar = math.radians(60 * a)
        q = Vector((0.1 * math.cos(ar), 0, 0.1 * math.sin(ar)))
        hot.rod(Wm @ (q + Vector((0, 0.69, 0))), Wm @ (q * 0.55 + Vector((0, 0.76, 0))), 0.008, "ks_titanium", segs=6)
    # radiatively cooled niobium bell
    zs = [0.70 + 0.32 * (k / 16) for k in range(17)]
    rad = [0.036 + 0.114 * (((z - 0.70) / 0.32) ** 0.62) for z in zs]
    prof = [(r + 0.004, z) for r, z in zip(rad, zs)] + [(r, z) for r, z in reversed(list(zip(rad, zs)))]
    hot.lathe(prof, Wm @ ZtoY, "ks_niobium", 48, closed=True)
    hot.cyl(0.037, 0.037, 0.004, Wm @ T(0, 0.70, 0) @ ZtoY, "ks_hot_throat", 24)
    hot.tint(Wm @ Vector((0, 0.70, 0)), 0.40, 1.0)
    done(hot)

    # pod plume volume (FX)
    pp = P(f"FX_pod_plume_{i}", f"wrist_{i}", coll="KS_FX", bevel=0.0)
    prof = [(0.17, L_POD + 0.06), (0.5, L_POD + 1.2), (1.25, L_POD + 4.4)]
    pp.lathe(prof, Wm @ ZtoY, f"fx_pod_plume_{i}", 24, cap0=True, cap1=True)
    done(pp, fx=True)

    # pistons: shoulder (collar pylon -> upper strut) and elbow (upper -> forearm)
    PISTONS.append((f"sh_cyl_{i}", f"sh_rod_{i}", W(*SH_A), W(*SH_B), "collar", f"upper_{i}"))
    PISTONS.append((f"el_cyl_{i}", f"el_rod_{i}", W(*EL_A), W(*EL_B), f"upper_{i}", f"forearm_{i}"))
    sh_rng = piston_lengths(SH_A, SH_B, Vector((0, 0, 0)), range(-60, 81, 5), 'X', extra=(-30, 30))
    el_rng = piston_lengths(EL_A, EL_B, Vector((0, E, 0)), range(-10, 136, 5), 'X')
    for (cb, rb, A, B, pc, pr), rng in zip(PISTONS[-2:], (sh_rng, el_rng)):
        dmin, dmax = rng
        Lb = min(dmin - 0.08, 0.62 * dmax)
        Lr = dmax - Lb + 0.06
        Lr = min(Lr, dmin - 0.05)
        piston_geom(cb, rb, A, B, Lb, Lr, X)
    return sh_rng, el_rng


# ---------------------------------------------------------------- engine
def build_engine():
    s = P("shield", "body", bevel=0.006)
    prof = [(0.30, -Y_SHIELD1), (1.02, -Y_SHIELD1 - 0.02), (1.02, -Y_SHIELD0 + 0.14), (0.86, -Y_SHIELD0 + 0.02), (0.30, -Y_SHIELD0 + 0.02)]
    # profile in (r, z) with z = -y (ZtoNY), counter-clockwise
    prof = [(0.30, 3.52), (0.86, 3.52), (1.02, 3.64), (1.02, 3.78), (0.30, 3.80)]
    s.lathe(list(reversed([(r, z) for r, z in prof])), ZtoNY, "ks_tungsten", 96, closed=True)
    s.tube(1.03, 0.96, 0.05, T(0, -3.70, 0) @ ZtoY, "ks_paint_white", 96)
    s.tint(Vector((0, -3.85, 0)), 1.3, 0.35)
    # gimbal actuator barrels (body side)
    for k in range(4):
        a = math.radians(90 * k + 45)
        q = Vector((0.44 * math.cos(a), 0, 0.44 * math.sin(a)))
        s.cyl(0.032, 0.032, 0.12, T(*(q + Vector((0, -3.86, 0)))) @ ZtoY, "ks_anod_black", 16)
    done(s)

    e = P("engine", "engine_gimbal", bevel=0.005)
    prof = [(0.12, 3.95), (0.34, 3.99), (0.46, 4.06), (0.50, 4.16), (0.50, 5.30), (0.44, 5.45), (0.30, 5.56), (0.24, 5.60)]
    e.lathe(prof, ZtoNY, "ks_steel", 72, cap0=True)
    e.tint(Vector((0, Y_THROAT, 0)), 1.6, 0.9)
    e.torus(0.36, 0.045, T(0, Y_GIMBAL, 0) @ ZtoY, "ks_titanium", 48, 10)
    e.tube(0.48, 0.40, 0.04, T(0, -4.06, 0) @ ZtoY, "ks_titanium", 64)
    for k in range(4):
        a = math.radians(90 * k + 45)
        q = Vector((0.44 * math.cos(a), 0, 0.44 * math.sin(a)))
        e.cyl(0.017, 0.017, 0.14, T(*(q + Vector((0, -3.96, 0)))) @ ZtoY, "ks_chrome", 12)
    for y in (-4.22, -4.50, -4.78, -5.06, -5.32):
        e.tube(0.62, 0.50, 0.10, T(0, y, 0) @ ZtoY, "ks_coil_jacket", 72)
        e.tube(0.625, 0.60, 0.02, T(0, y, 0) @ ZtoY, "ks_titanium", 72)
    for k in range(6):
        a = math.radians(60 * k + 15)
        q = Vector((0.57 * math.cos(a), 0, 0.57 * math.sin(a)))
        e.rod(q + Vector((0, -4.12, 0)), q + Vector((0, -5.40, 0)), 0.014, "ks_steel", segs=8)
    for (a, y) in ((30, -4.64), (210, -4.92)):
        ar = math.radians(a)
        q = Vector((math.cos(ar), 0, math.sin(ar)))
        e.box((0.16, 0.2, 0.12), look(q * 0.55 + Vector((0, y, 0)), q), "ks_anod_grey")
        e.rod(q * 0.6 + Vector((0, y, 0)), q * 0.6 + Vector((0, Y_GIMBAL - 0.05, 0)), 0.02, "ks_steel", segs=10)
    # feed lines into the chamber head
    for k in range(3):
        a = math.radians(120 * k)
        q = Vector((math.cos(a), 0, math.sin(a)))
        e.rod(q * 0.2 + Vector((0, -3.93, 0)), q * 0.28 + Vector((0, -4.0, 0)), 0.018, "ks_steel", segs=10)
    # magnetic nozzle rings and their tension struts
    for (y, Rr) in NOZ_RINGS:
        e.torus(Rr, 0.085, T(0, y, 0) @ ZtoY, "ks_coil_jacket", 128, 16)
        e.tube(Rr + 0.09, Rr + 0.07, 0.05, T(0, y, 0) @ ZtoY, "ks_titanium", 128)
    for k in range(4):
        a = math.radians(90 * k + 45)
        q = Vector((math.cos(a), 0, math.sin(a)))
        pts = [q * 0.47 + Vector((0, -5.36, 0))] + [q * (Rr + 0.10) + Vector((0, y, 0)) for (y, Rr) in NOZ_RINGS]
        for a_, b_ in zip(pts[:-1], pts[1:]):
            e.rod(a_, b_, 0.026, "ks_titanium", segs=10)
        for p_ in pts[1:]:
            e.sphere(0.04, T(*p_), "ks_titanium", 12, 6)
    e.tint(Vector((0, -6.1, 0)), 1.6, 0.7)
    done(e)
    th = P("engine_throat", "engine_gimbal", bevel=0.0)
    th.cyl(0.235, 0.235, 0.01, T(0, Y_THROAT + 0.0, 0) @ ZtoY, "ks_hot_throat", 48)
    th.tube(0.26, 0.21, 0.04, T(0, Y_THROAT, 0) @ ZtoY, "ks_tungsten", 48)
    th.tint(Vector((0, Y_THROAT, 0)), 0.5, 1.0)
    done(th)

    # main plume volume (FX)
    pl = P("FX_plume", "engine_gimbal", coll="KS_FX", bevel=0.0)
    prof = [(0.32, -Y_THROAT + 0.02), (1.2, -Y_THROAT + 3.0), (3.0, -Y_THROAT + 11.0), (6.8, -Y_THROAT + 27.0)]
    pl.lathe(prof, ZtoNY, "fx_plume", 48, cap0=True, cap1=True)
    done(pl, fx=True)


def build_fx_misc():
    f = P("FX_flash", "body", coll="KS_FX", bevel=0.0)
    f.sphere(2.6, T(0, 4.55, 0), "fx_flash", 32, 16)
    done(f, fx=True)
    s = P("FX_shell", "body", coll="KS_FX", bevel=0.0)
    s.sphere(1.0, Matrix.Identity(4), "fx_shell", 96, 48)
    o = done(s, fx=True)
    o.location = (0, 4.4, 0)


def build_all():
    build_spine()
    build_details()
    build_emitter()
    build_petals()
    build_radiator(1, "rad_R")
    build_radiator(-1, "rad_L")
    build_collar()
    ranges = {}
    for i, az in enumerate(ARM_AZ, start=1):
        ranges[i] = build_arm(i, az)
    build_engine()
    build_fx_misc()
    return ranges
