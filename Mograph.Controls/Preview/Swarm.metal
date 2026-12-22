// ── The Keystone swarm (G15, RHI-2147) ─────────────────────────────────────────────────────────────────────
// Spliced into Kerr.metal at // @@SWARM@@ (MetalKerrRenderer.KernelSource). Buffers 25–30, packed by SwarmPack.cs; every
// struct here must match its twin there byte for byte.
//
// Near craft are meshes: each craft is 43 rigid parts sharing one tree per part (two levels: the craft's box in the
// world, then each part's box in craft metres, then the part's own tree in its bind pose). Far craft are point sprites:
// a Gaussian in angle (σ in radians) whose integral is the craft's flux J/D², seen where its track had it when the light
// left (the ray's own retarded time at the foot of the sprite on the step), and shifted by g = E_camera/E_craft from its
// track velocity (Ruling 9). Plumes and the pulse shell are emission integrated along each step piece in craft space.

struct SwarmMat { float4 base; float4 emit; int4 drive; };   // base.w metallic; emit.w roughness; drive.x: EmitDrive
struct SwarmScene {
    int n, nMesh, nSprite, nMat;
    float sigma, plumeJ0, paintL, c;          // sprite σ (rad); plume emissivity (radiance per metre at full burn); sunlit
                                              // white paint's radiance; light speed (units/s)
    float4 plumeCol;                          // xenon (rgb); w: plume radius (m)
    float4 shellCol;                          // rgb; w: shell brightness per unit pulse (× paintL)
    float4 lo, hi;                            // the mesh craft's world box (rebased), for a quick reject
    int spriteRoot, nPart, partsPerCraft, nNozzles;
    float time, shift, pad2, pad3;
    SwarmMat mats[64];
};
struct SwarmCraft {
    float4x4 w2c, c2w;                        // rebased world ↔ craft metres (z: nose)
    float4 lo, hi;                            // world box (rebased); lo.w: first part (int bits); hi.w: metres per unit
    float4 vel;                               // coordinate velocity over c; w: plume length per unit drive (m)
    float4 ch0, ch1;                          // (charge, burn, pulse, rcs), (heat, shell m, 0, 0)
    float4 ch2;                               // the asset's own extra channels (up to four)
    float4 aux0;                              // the pulse shell's centre, craft metres (posed)
    float4 kick[16];                          // per nozzle: the kickback trim's share (1 = the nominal share), 64 in all
    float4 noz[64], axis[64];                   // nozzles (craft metres, posed; w: radius m) and their exhaust directions (w: drive)
};
struct SwarmPart { float4x4 l2c, c2l; float4 lo, hi; int node, tri, nTri, pad; };   // box in craft metres (posed)
struct SwarmTri { float4 v0, e1, e2, n0, n1, n2; };                                   // bind-pose metres; v0.w: material
struct SwarmSprite { float4 info; float4 J; };   // buffer 30's first nSprite pairs; info: first sample (pair index in buffer 30),
                                                 // count, t0 (s from the film time), 1/dt; J: rgb radiance·m², w: ψ·m/unit

struct SwarmRefs {
    constant SwarmScene* s; device const SwarmCraft* craft; device const SwarmPart* part;
    device const Node* node; device const SwarmTri* tri; device const float4* track; device const SwarmSprite* sprite;
};

// ray–box in a frame where the segment is o + t d, t in [t0, t1]
static bool swSlab(float3 o, float3 inv, float3 lo, float3 hi, float t0, float t1, thread float& tn, thread float& tf) {
    float3 a = (lo - o) * inv, b = (hi - o) * inv;
    float3 mn = min(a, b), mx = max(a, b);
    tn = max(max(mn.x, mn.y), max(mn.z, t0)); tf = min(min(mx.x, mx.y), min(mx.z, t1));
    return tn <= tf;
}

/// The nearest triangle of a part on o + t d, t in (t0, h.t).
static bool swPartHit(SwarmPart P, float3 o, float3 d, float t0, thread float& tbest, thread int& tbi, thread float2& uv, SwarmRefs S) {
    float3 inv = 1.f / d; bool found = false;
    int stack[40]; int sp = 0; int ni = 0;
    for (int guard = 0; guard < 2048; guard++) {
        Node n = S.node[P.node + ni];
        int cnt = as_type<int>(n.hi.w), first = as_type<int>(n.lo.w);
        if (cnt > 0) {
            for (int k = 0; k < cnt; k++) {
                int ti = P.tri + first + k; SwarmTri T = S.tri[ti];
                float3 pv = cross(d, T.e2.xyz); float det = dot(T.e1.xyz, pv);
                if (fabs(det) < 1e-20f) continue;
                float id = 1.f / det; float3 tv = o - T.v0.xyz;
                float u = dot(tv, pv) * id; if (u < 0.f || u > 1.f) continue;
                float3 qv = cross(tv, T.e1.xyz); float v = dot(d, qv) * id; if (v < 0.f || u + v > 1.f) continue;
                float t = dot(T.e2.xyz, qv) * id;
                if (t > t0 && t < tbest) { tbest = t; tbi = ti; uv = float2(u, v); found = true; }
            }
        } else {
            float an, af, cn, cf;
            bool ha = swSlab(o, inv, S.node[P.node + first].lo.xyz, S.node[P.node + first].hi.xyz, t0, tbest, an, af);
            bool hc = swSlab(o, inv, S.node[P.node + first + 1].lo.xyz, S.node[P.node + first + 1].hi.xyz, t0, tbest, cn, cf);
            if (ha && hc) { int nearer = an <= cn ? first : first + 1; if (sp < 40) stack[sp++] = an <= cn ? first + 1 : first; ni = nearer; continue; }
            if (ha) { ni = first; continue; }
            if (hc) { ni = first + 1; continue; }
        }
        if (sp == 0) break;
        ni = stack[--sp];
    }
    return found;
}

/// A material's own glow (Ruling 14), in units of the sunlit white paint's radiance.
static float swKick(SwarmCraft C, int i) { return C.kick[i >> 2][i & 3]; }

static float swExtra(SwarmCraft C, int i) { return i == 6 ? C.ch2.x : i == 7 ? C.ch2.y : i == 8 ? C.ch2.z : i == 9 ? C.ch2.w : 0.f; }
/// A socket's drive: the channel its axis names (2 burn, 10 rcs, 1 charge, 3 heat, 5 pulse, 6–9 the extras).
static float swDrive(SwarmCraft C, int d) {
    if (d == 2) return C.ch0.y; if (d == 10) return C.ch0.w; if (d == 1) return C.ch0.x; if (d == 3) return C.ch1.x;
    if (d == 5) return C.ch0.z; if (d >= 6 && d <= 9) return 2.f * swExtra(C, d); return 0.f;   // kick channels: 0.5 is the nominal share
}

static float3 swEmit(SwarmMat m, SwarmCraft C) {
    float charge = C.ch0.x, burn = C.ch0.y, pulse = C.ch0.z, heat = C.ch1.x;
    float k = 0.f;
    switch (m.drive.x) {
    case 1: k = 3.f * charge; break;                              // coil glow
    case 2: k = 30.f * burn + 2.f * heat; break;                  // hot throat
    case 3: k = .6f * heat * heat; break;                         // radiators, petal insides: a dull red at full heat
    case 4: k = 8.f * burn + 1.5f * heat * heat; break;           // niobium bells
    case 5: k = 3.f * charge + 60.f * pulse; break;               // plate rims: charge, and the pulse's flash
    case 6: case 7: case 8: case 9: k = 30.f * swExtra(C, m.drive.x); break;   // the asset's own channels (Keystone v2)
    case 10: k = 30.f * C.ch0.w; break;                               // RCS puffs
    default: break;
    }
    return m.emit.rgb * k;
}

/// The plumes' emission along craft-space segment o + t d (t in [t0, t1]) (Rulings 14, 36): each nozzle's exhaust is an
/// expanding cone, radius r(z) = R (0.5 + z/L) over L = 30·burn m, its emissivity j0·burn·e^{−3z/L}·e^{−2ρ²/r(z)²} (ρ off
/// the axis), integrated with 32 samples over the part of the segment inside its bounding cylinder (2 r(L)); optically
/// thin, so the craft and the other plumes are seen through it.
static float swPlumes(SwarmCraft C, float3 o, float3 d, float t0, float t1, constant SwarmScene& s) {
    float burn = C.ch0.y; if (burn < 1e-3f) return 0.f;
    float R0 = s.plumeCol.w, acc = 0.f, dl = length(d);
    for (int k = 0; k < s.nNozzles; k++) {
        float drive = swDrive(C, int(C.axis[k].w)) * swKick(C, k);
        if (drive < 1e-3f) continue;
        float R = C.noz[k].w, L = C.vel.w * drive * (R / R0);      // a socket's radius scales its plume (Ruling 14)
        float rb = 3.f * R;
        float3 a = C.axis[k].xyz, p0 = C.noz[k].xyz;
        // the bounding cylinder about the axis: |(o + t d − p0) × a|² = rb²
        float3 w = o - p0; float3 dp = d - a * dot(d, a), wp = w - a * dot(w, a);
        float A = dot(dp, dp), B = 2.f * dot(dp, wp), Cc = dot(wp, wp) - rb * rb;
        if (A < 1e-20f) continue;
        float disc = B * B - 4.f * A * Cc; if (disc <= 0.f) continue;
        float sq = sqrt(disc), ta = (-B - sq) / (2.f * A), tb = (-B + sq) / (2.f * A);
        // and between z = 0 and z = L
        float da = dot(d, a), wa = dot(w, a);
        if (fabs(da) > 1e-20f) { float z0 = -wa / da, z1 = (L - wa) / da; ta = max(ta, min(z0, z1)); tb = min(tb, max(z0, z1)); }
        else if (wa < 0.f || wa > L) continue;
        ta = max(ta, t0); tb = min(tb, t1); if (tb <= ta) continue;
        float sum = 0.f;
        for (int q = 0; q < 32; q++) {
            float t = ta + (tb - ta) * (q + .5f) / 32.f;
            float3 p = w + d * t; float z = dot(p, a); float3 rr = p - a * z;
            float r = R * (.5f + z / max(L, 1e-3f));
            sum += exp(-3.f * z / max(L, 1e-3f) - 2.f * dot(rr, rr) / (r * r));
        }
        acc += sum / 32.f * (tb - ta) * dl;
    }
    return acc * s.plumeJ0;
}

/// The pulse shell (Ruling 23): a thin emissive sphere of radius `shell` m about the emitter (craft aux0), a
/// faint rim that fades as it grows, (1 − r/46 m)², brighter towards its limb (1/|cos|, capped), at each crossing in [t0, t1).
static float swShell(SwarmCraft C, float3 o, float3 d, float t0, float t1) {
    float rs = C.ch1.y, rmax = C.ch1.z > 0.f ? C.ch1.z : 46.f; if (rs < .05f || rs >= rmax) return 0.f;
    float fade = (1.f - rs / rmax) * (1.f - rs / rmax);
    float3 w = o - C.aux0.xyz; float A = dot(d, d), B = dot(w, d), Cc = dot(w, w) - rs * rs;
    float disc = B * B - A * Cc; if (disc <= 0.f) return 0.f;
    float sq = sqrt(disc), acc = 0.f;
    for (int k = 0; k < 2; k++) {
        float t = (-B + (k == 0 ? -sq : sq)) / A; if (t < t0 || t >= t1) continue;
        float3 n = normalize(w + d * t); float mu = fabs(dot(n, normalize(d)));
        acc += min(1.f / max(mu, 1e-3f), 12.f);
    }
    return acc * fade;
}

/// The redshift of light from something at x moving at coordinate velocity v (over c): g = E / (−p·u).
static float swShift(float3 x, float3 v, thread const Ray& ray, thread const Grav& G) {
    if (!G.relativistic) return 1.f;
    float4 Uv = float4(1.f, v); float nn = -dot(lowerG(Uv, x, ray.sheet, G), Uv);
    float4 us = nn > 1e-6f ? Uv * rsqrt(nn) : observerG(x, ray.sheet, G);
    float Ee = -(-us.x + dot(ray.p, us.yzw));
    return ray.E / max(Ee, 1e-6f);
}

/// The swarm on the step piece a→b, parameters [lo, hi): Tp, Tq the ray's coordinate time at a and b; dist the path
/// length from the camera to a.
static void swarmPiece(float3 a, float3 b, float lo, float hi, float Tp, float Tq, float dist, thread float3& col, thread float& Tr, thread float3& Tc,
                       Refs R, thread const Ray& ray, thread const Grav& G, float sheet, SwarmRefs S, uint2 gid) {
    constant SwarmScene& s = *S.s;
    if (sheet <= 0.f) return;
    float3 d = b - a; float seg = length(d);
    // ── meshes, nearest first ──
    if (s.nMesh > 0) {
        float3 inv = 1.f / d; float tn, tf;
        float tlo = lo;
        for (int pass = 0; pass < 4 && Tr > .02f; pass++) {
            if (!swSlab(a, inv, s.lo.xyz, s.hi.xyz, tlo, hi, tn, tf)) break;
            // the nearest surface over every mesh craft past tlo, and the emission in front of it
            float tbest = hi; int bc = -1, bp = -1, bt = -1; float2 buv = 0;
            for (int ci = 0; ci < s.nMesh; ci++) {
                SwarmCraft C = S.craft[ci];
                if (!swSlab(a, inv, C.lo.xyz, C.hi.xyz, tlo, tbest, tn, tf)) continue;
                float3 o = (C.w2c * float4(a, 1.f)).xyz, dc = (C.w2c * float4(d, 0.f)).xyz;
                int p0 = as_type<int>(C.lo.w);
                float3 ic = 1.f / dc;
                for (int pi = 0; pi < s.partsPerCraft; pi++) {
                    SwarmPart P = S.part[p0 + pi];
                    if (!swSlab(o, ic, P.lo.xyz, P.hi.xyz, tlo, tbest, tn, tf)) continue;
                    float3 ol = (P.c2l * float4(o, 1.f)).xyz, dl = (P.c2l * float4(dc, 0.f)).xyz;
                    int ti; float2 uv;
                    if (swPartHit(P, ol, dl, tlo, tbest, ti, uv, S)) { bc = ci; bp = p0 + pi; bt = ti; buv = uv; }
                }
            }
            // emission (plumes, shell) of every mesh craft between tlo and the surface
            for (int ci = 0; ci < s.nMesh; ci++) {
                SwarmCraft C = S.craft[ci];
                float3 o = (C.w2c * float4(a, 1.f)).xyz, dc = (C.w2c * float4(d, 0.f)).xyz;
                float pl = swPlumes(C, o, dc, tlo, tbest, s), sh = swShell(C, o, dc, tlo, tbest);
                if (pl + sh <= 0.f) continue;
                float3 e = s.plumeCol.rgb * pl + s.shellCol.rgb * (sh * s.shellCol.w * s.paintL);
                float g = swShift((C.c2w * float4(0.f, 0.f, 0.f, 1.f)).xyz, C.vel.xyz, ray, G);
                col += Tr * Tc * shiftColor(e, g);
            }
            if (bc < 0) break;
            SwarmCraft C = S.craft[bc]; SwarmPart P = S.part[bp]; SwarmTri T = S.tri[bt];
            SwarmMat m = s.mats[clamp(int(T.v0.w), 0, max(s.nMat - 1, 0))];
            float3 nl = T.n0.xyz * (1.f - buv.x - buv.y) + T.n1.xyz * buv.x + T.n2.xyz * buv.y;
            float3x3 lc = float3x3(P.l2c[0].xyz, P.l2c[1].xyz, P.l2c[2].xyz), cw = float3x3(C.c2w[0].xyz, C.c2w[1].xyz, C.c2w[2].xyz);
            float3 N = cw * (lc * nl); if (!(dot(N, N) > 1e-30f)) N = cw * (lc * cross(T.e1.xyz, T.e2.xyz));
            N = normalize(N);
            float3 P3 = a + d * tbest, V = normalize(a - b);
            if (dot(N, V) < 0.f) N = -N;
            Surf sf; sf.base = m.base.rgb; sf.alpha = 1.f; sf.rough = clamp(m.emit.w, .04f, 1.f); sf.metal = m.base.w;
            sf.emit = swEmit(m, C) * s.paintL;
            float3 c = shadeSurface(P3, N, V, sf, ray.camera, R, gid);
            c = shiftColor(c, swShift(P3, C.vel.xyz, ray, G));
            col += Tr * Tc * c; Tr = 0.f;
            break;
        }
        if (Tr < .02f) return;
    }
    // ── sprites ──
    if (s.nSprite > 0 && s.spriteRoot >= 0) {
        float dd = dot(d, d); if (dd <= 0.f) return;
        float3 inv = 1.f / d; float tn, tf;
        int stack[40]; int sp = 0; int ni = s.spriteRoot;
        float3 acc = 0.f;
        for (int guard = 0; guard < 4096; guard++) {
            Node n = S.node[ni];
            int cnt = as_type<int>(n.hi.w), first = as_type<int>(n.lo.w);
            bool hit = swSlab(a, inv, n.lo.xyz, n.hi.xyz, 0.f, 1.f, tn, tf);
            if (hit && cnt > 0) {
                for (int k = 0; k < cnt; k++) {
                    SwarmSprite Sp = S.sprite[first + k];
                    int f0 = int(Sp.info.x), nS = int(Sp.info.y);
                    // where the craft was when this light left it: the ray's time at the foot (two passes)
                    float sft = .5f, tE = 0.f; float3 x = 0, v = 0; bool ok = false;
                    for (int it = 0; it < 2; it++) {
                        tE = s.time + (Tp + (Tq - Tp) * sft) / max(s.c, 1e-6f) + s.shift;
                        float fr = (tE - Sp.info.z) * Sp.info.w;
                        if (nS == 1) { x = S.track[f0 * 2].xyz; v = S.track[f0 * 2 + 1].xyz; ok = true; }
                        else {
                            if (fr < 0.f) fr = 0.f;
                            if (fr > float(nS - 1)) { ok = false; break; }     // after its last sample: gone
                            int kk = min(int(fr), nS - 2); float u = fr - kk, h = 1.f / Sp.info.w;
                            float4 p0 = S.track[(f0 + kk) * 2], v0 = S.track[(f0 + kk) * 2 + 1], p1 = S.track[(f0 + kk + 1) * 2], v1 = S.track[(f0 + kk + 1) * 2 + 1];
                            float u2 = u * u, u3 = u2 * u;
                            // velocities are over c: dx/dt = v·c
                            x = p0.xyz * (2.f * u3 - 3.f * u2 + 1.f) + v0.xyz * (s.c * h * (u3 - 2.f * u2 + u)) + p1.xyz * (-2.f * u3 + 3.f * u2) + v1.xyz * (s.c * h * (u3 - u2));
                            v = mix(v0.xyz, v1.xyz, u); ok = true;
                        }
                        sft = dot(x - a, d) / dd;
                    }
                    // the foot on this step: each sprite is counted on exactly one piece, the half-open [lo, hi) holding it
                    if (!ok || !(sft >= lo && sft < hi)) continue;
                    float3 foot = a + d * sft; float D = dist + sft * seg;   // path length from the camera (units)
                    float th = length(x - foot) / max(D, 1e-12f), sg = s.sigma;
                    if (th > 5.f * sg) continue;
                    float Dm = D * Sp.J.w;                                  // proper metres (ψ at the craft)
                    float3 F = Sp.J.rgb / max(Dm * Dm, 1e-6f);
                    float gauss = exp(-th * th / (2.f * sg * sg)) / (2.f * M_PI_F * sg * sg);
                    acc += shiftColor(F * gauss, swShift(x, v, ray, G));
                }
            }
            if (hit && cnt == 0) { if (sp < 40) stack[sp++] = first + 1; ni = first; continue; }
            if (sp == 0) break;
            ni = stack[--sp];
        }
        col += Tr * Tc * acc;
    }
}
