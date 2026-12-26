# ks_lib.py: shared layout constants and mesh helpers for the Keystone build.
# 1 Blender unit = 1 m. Craft axis: +Y forward (emitter), -Y aft (engine), +Z up, +X right.
import os
import bpy, bmesh, math, random
from mathutils import Vector, Matrix, noise

ROOT = os.environ.get("KEYSTONE_ROOT") or os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
BUILD = ROOT + "/build"
FPS = 24

# ---------------------------------------------------------------- layout
R_HEX = 0.80                      # spine hexagon circumradius (1.6 m across corners)
AP = R_HEX * math.cos(math.radians(30))   # apothem 0.693
Y_AFT, Y_FWD = -3.5, 3.5          # 7 m spine
# bay: (y0, y1, skin)
BAYS = [(-3.5, -2.5, 'paint'), (-2.5, -1.5, 'paint'), (-1.5, -0.5, 'mli'),
        (-0.5, 0.7, 'truss'), (0.7, 1.7, 'mli'), (1.7, 2.7, 'paint'), (2.7, 3.5, 'mli')]
HEX_FACE_ANG = [0, 60, 120, 180, 240, 300]          # face-normal angles in the XZ plane (deg from +X toward +Z)
HEX_VERT_ANG = [30, 90, 150, 210, 270, 330]         # vertex angles

Y_COLLAR = -2.0
COLLAR_RI, COLLAR_RO, COLLAR_LEN = 0.84, 1.06, 0.50
ARM_AZ = [45, 135, 225, 315]
R_SHOULDER = 1.55
L_SH, L_UP, L_FA, L_WR, L_POD = 0.30, 2.50, 2.00, 0.28, 0.95

Y_RAD, RAD_HINGE_X, RAD_LEN, RAD_CHORD = 0.10, 0.80, 6.70, 1.30

Y_EM0 = 3.50                       # emitter bulkhead
Y_COIL, R_COIL, r_COIL = 3.93, 0.78, 0.11
N_PLATES, Y_PLATE0, PLATE_PITCH = 12, 3.76, 0.043
PLATE_R0, PLATE_R1, PLATE_T = 0.60, 0.46, 0.007
R_PETAL_HINGE, Y_PETAL_HINGE, Y_APEX = 1.00, 3.70, 5.45
PETAL_AZ = [30 + 60 * k for k in range(6)]

Y_SHIELD0, Y_SHIELD1 = -3.50, -3.80
Y_GIMBAL = -3.86
Y_CH0, Y_CH1, R_CH = -3.98, -5.55, 0.50
NOZ_RINGS = [(-5.82, 0.70), (-6.12, 0.84), (-6.42, 0.99)]   # (y, major radius)
Y_THROAT = -5.62


def rhat(az_deg):
    a = math.radians(az_deg)
    return Vector((math.cos(a), 0.0, math.sin(a)))


def arm_axes(az_deg):
    """Bone frame for arm i: Y=radial, Z=aft(-Y world), X=Y_world x radial."""
    r = rhat(az_deg)
    X = Vector((r.z, 0.0, -r.x))
    Z = Vector((0.0, -1.0, 0.0))
    return X, r.copy(), Z


def frame(origin, X, Y, Z):
    m = Matrix((X, Y, Z)).transposed().to_4x4()
    m.translation = Vector(origin)
    return m


def arm_frame(az_deg):
    X, Y, Z = arm_axes(az_deg)
    S = Vector((0, Y_COLLAR, 0)) + R_SHOULDER * rhat(az_deg)
    return frame(S, X, Y, Z)


def look(origin, direction, up=(0, 0, 1)):
    """4x4 that maps local +Z onto *direction* and sits at *origin*."""
    d = Vector(direction).normalized()
    u = Vector(up).normalized()
    if abs(d.dot(u)) > 0.999:
        u = Vector((1, 0, 0)) if abs(d.x) < 0.9 else Vector((0, 1, 0))
    x = u.cross(d).normalized()
    y = d.cross(x)
    return frame(origin, x, y, d)


def T(x=0, y=0, z=0):
    return Matrix.Translation((x, y, z))


def R(angle_deg, axis):
    return Matrix.Rotation(math.radians(angle_deg), 4, axis)


ZtoY = Matrix.Rotation(-math.pi / 2, 4, 'X')    # maps local +Z to world +Y
ZtoNY = Matrix.Rotation(math.pi / 2, 4, 'X')    # maps local +Z to world -Y


def face_frame(face_ang_deg, y, off=0.0):
    """Frame on a spine hex face: X along face width, Y along the spine, Z = outward normal."""
    p = math.radians(face_ang_deg)
    n = Vector((math.cos(p), 0, math.sin(p)))
    X = Vector((math.sin(p), 0, -math.cos(p)))
    return frame(n * (AP + off) + Vector((0, y, 0)), X, Vector((0, 1, 0)), n)


def hex_pt(ap, y, k, ang0=30):
    a = math.radians(ang0 + 60 * k)
    rc = ap / math.cos(math.radians(30))
    return Vector((rc * math.cos(a), y, rc * math.sin(a)))


# ---------------------------------------------------------------- collections
def get_coll(name, parent=None):
    c = bpy.data.collections.get(name)
    if c is None:
        c = bpy.data.collections.new(name)
        (parent or bpy.context.scene.collection).children.link(c)
    return c


def mat(name):
    m = bpy.data.materials.get(name)
    if m is None:
        raise KeyError("material missing: " + name)
    return m


# ---------------------------------------------------------------- Part builder
class Part:
    """Accumulates geometry for one rigid part (later skinned 100% to one bone)."""

    def __init__(self, name, bone, coll="KS_Parts", bevel=0.006, smooth=35):
        self.name, self.bone, self.coll = name, bone, coll
        self.bm = bmesh.new()
        self.mats = []
        self.bevel = bevel
        self.smooth = smooth
        self.tint_pts = []      # (point, radius, strength) for heat-tint attribute
        self.vfuncs = {}        # name -> f(co) per-vertex float attributes (glow, fx_t, ...)

    # material slot for this part
    def mi(self, m):
        if m not in self.mats:
            self.mats.append(m)
        return self.mats.index(m)

    def _assign(self, verts, m):
        idx = self.mi(m)
        faces = set()
        for v in verts:
            faces.update(v.link_faces)
        for f in faces:
            f.material_index = idx
        return faces

    # ---- primitives (all along local Z unless stated) ----
    def box(self, size, M, m):
        S = Matrix.Diagonal((size[0], size[1], size[2], 1.0))
        r = bmesh.ops.create_cube(self.bm, size=1.0, matrix=M @ S)
        return self._assign(r['verts'], m)

    def cyl(self, r1, r2, depth, M, m, segs=32, cap=True):
        r = bmesh.ops.create_cone(self.bm, cap_ends=cap, cap_tris=False, segments=segs,
                                  radius1=r1, radius2=r2, depth=depth, matrix=M)
        return self._assign(r['verts'], m)

    def sphere(self, rad, M, m, u=32, v=16):
        r = bmesh.ops.create_uvsphere(self.bm, u_segments=u, v_segments=v, radius=rad, matrix=M)
        return self._assign(r['verts'], m)

    def rod(self, p0, p1, rad, m, segs=12, cap=True, up=(0, 0, 1)):
        p0, p1 = Vector(p0), Vector(p1)
        d = p1 - p0
        return self.cyl(rad, rad, d.length, look((p0 + p1) / 2, d, up), m, segs, cap)

    def lathe(self, prof, M, m, segs=48, closed=False, a0=0.0, a1=2 * math.pi, cap0=False, cap1=False):
        """Revolve a (r, z) profile about local Z. Order the profile counter-clockwise in (r,z)
        for outward normals. closed=True joins the last profile point back to the first."""
        full = abs((a1 - a0) - 2 * math.pi) < 1e-6
        n = segs if full else segs + 1
        rings = []
        for (rr, z) in prof:
            ring = []
            for i in range(n):
                a = a0 + (a1 - a0) * i / segs
                ring.append(self.bm.verts.new(M @ Vector((rr * math.cos(a), rr * math.sin(a), z))))
            rings.append(ring)
        if closed:
            rings.append(rings[0])
        faces = []
        for j in range(len(rings) - 1):
            A, B = rings[j], rings[j + 1]
            for i in range(segs):
                i2 = (i + 1) % n if full else i + 1
                try:
                    faces.append(self.bm.faces.new((A[i], A[i2], B[i2], B[i])))
                except ValueError:
                    pass
        if cap0 and full:
            faces.append(self.bm.faces.new(list(reversed(rings[0][:n]))))
        if cap1 and full:
            faces.append(self.bm.faces.new(rings[-1][:n]))
        idx = self.mi(m)
        for f in faces:
            f.material_index = idx
        return faces

    def torus(self, Rmaj, rmin, M, m, seg_major=64, seg_minor=16, a0=0.0, a1=2 * math.pi, cap=False):
        prof = [(Rmaj + rmin * math.cos(2 * math.pi * k / seg_minor), rmin * math.sin(2 * math.pi * k / seg_minor))
                for k in range(seg_minor)]
        faces = self.lathe(prof, M, m, seg_major, closed=True, a0=a0, a1=a1)
        return faces

    def tube(self, r_out, r_in, depth, M, m, segs=48):
        h = depth / 2
        prof = [(r_out, -h), (r_out, h), (r_in, h), (r_in, -h)]
        return self.lathe(prof, M, m, segs, closed=True)

    def loops_bridge(self, loops, m, closed_profile=False, cyclic=True):
        """loops: list of lists of Vectors (same length). Builds quads between successive loops."""
        bl = [[self.bm.verts.new(p) for p in L] for L in loops]
        if closed_profile:
            bl.append(bl[0])
        n = len(bl[0])
        faces = []
        for j in range(len(bl) - 1):
            A, B = bl[j], bl[j + 1]
            rng = range(n) if cyclic else range(n - 1)
            for i in rng:
                i2 = (i + 1) % n
                faces.append(self.bm.faces.new((A[i], A[i2], B[i2], B[i])))
        idx = self.mi(m)
        for f in faces:
            f.material_index = idx
        return faces, bl

    def cap_loop(self, verts, m, flip=False):
        f = self.bm.faces.new(list(reversed(verts)) if flip else verts)
        f.material_index = self.mi(m)
        return f

    def grid(self, w, h, nu, nv, M, m, zfunc=None):
        """Single-sided grid in local XY, centred; zfunc(u,v)->z offset (u,v in [-.5,.5])."""
        V = []
        for j in range(nv + 1):
            row = []
            for i in range(nu + 1):
                u, v = i / nu - 0.5, j / nv - 0.5
                z = zfunc(u, v) if zfunc else 0.0
                row.append(self.bm.verts.new(M @ Vector((u * w, v * h, z))))
            V.append(row)
        faces = []
        for j in range(nv):
            for i in range(nu):
                faces.append(self.bm.faces.new((V[j][i], V[j][i + 1], V[j + 1][i + 1], V[j + 1][i])))
        idx = self.mi(m)
        for f in faces:
            f.material_index = idx
        return faces

    def bolts(self, pts_normals, rad, h, m, segs=8):
        for p, nrm in pts_normals:
            p, nrm = Vector(p), Vector(nrm).normalized()
            self.cyl(rad, rad * 0.8, h, look(p + nrm * (h / 2), nrm), m, segs)

    def tint(self, p, radius, strength=1.0):
        self.tint_pts.append((Vector(p), radius, strength))

    def recalc(self, faces=None):
        bmesh.ops.recalc_face_normals(self.bm, faces=list(faces) if faces else self.bm.faces[:])

    # ---- finish ----
    def build(self, recalc=False):
        if recalc:
            self.recalc()
        me = bpy.data.meshes.new(self.name)
        self.bm.normal_update()
        self.bm.to_mesh(me)
        self.bm.free()
        obj = bpy.data.objects.new(self.name, me)
        get_coll(self.coll).objects.link(obj)
        for mn in self.mats:
            me.materials.append(mat(mn))
        me.shade_smooth()
        if self.bevel > 0:
            mod = obj.modifiers.new("bev", 'BEVEL')
            mod.width = self.bevel
            mod.segments = 2
            mod.limit_method = 'ANGLE'
            mod.angle_limit = math.radians(40)
            mod.harden_normals = True
            mod.use_clamp_overlap = True
            mod.miter_outer = 'MITER_ARC'
            apply_modifiers(obj)
        else:
            me.set_sharp_from_angle(angle=math.radians(self.smooth))
        me = obj.data
        # heat-tint attribute (oxide thickness driver for thin-film tint)
        if self.tint_pts:
            vals = []
            for v in me.vertices:
                t = 0.0
                for p, rad, s in self.tint_pts:
                    t = max(t, s * max(0.0, 1.0 - (v.co - p).length / rad))
                vals.append(t)
            a = me.attributes.new("tint", 'FLOAT', 'POINT')
            a.data.foreach_set('value', vals)
        for an, fn in self.vfuncs.items():
            a = me.attributes.new(an, 'FLOAT', 'POINT')
            a.data.foreach_set('value', [float(fn(v.co)) for v in me.vertices])
        a = me.attributes.new("prand", 'FLOAT', 'POINT')
        a.data.foreach_set('value', [random.random()] * len(me.vertices))
        obj["ks_bone"] = self.bone
        return obj


def apply_modifiers(obj):
    bpy.context.view_layer.update()
    dg = bpy.context.evaluated_depsgraph_get()
    ev = obj.evaluated_get(dg)
    newme = bpy.data.meshes.new_from_object(ev, preserve_all_data_layers=True, depsgraph=dg)
    old = obj.data
    nm = old.name
    obj.modifiers.clear()
    obj.data = newme
    bpy.data.meshes.remove(old)
    newme.name = nm
    return obj


def set_rest_attr(obj):
    me = obj.data
    if "rest" in me.attributes:
        me.attributes.remove(me.attributes["rest"])
    a = me.attributes.new("rest", 'FLOAT_VECTOR', 'POINT')
    co = [0.0] * (len(me.vertices) * 3)
    me.vertices.foreach_get('co', co)
    mw = obj.matrix_world
    if mw != Matrix.Identity(4):
        pts = [mw @ Vector(co[i:i + 3]) for i in range(0, len(co), 3)]
        co = [c for p in pts for c in p]
    a.data.foreach_set('vector', co)


def join_objects(objs, name):
    objs = [o for o in objs if o.type == 'MESH']
    if not objs:
        return None
    if len(objs) == 1:
        objs[0].name = name
        objs[0].data.name = name
        return objs[0]
    target = objs[0]
    with bpy.context.temp_override(active_object=target, object=target,
                                   selected_objects=objs, selected_editable_objects=objs):
        bpy.ops.object.join()
    target.name = name
    target.data.name = name
    return target
