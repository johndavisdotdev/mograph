// Numerical relativity on the GPU: Einstein's equations in the BSSN form with moving-puncture gauge, coupled to a
// perfect fluid in the Valencia form. Geometric units (G = c = 1).
//
// A grid is Cartesian, n³ nodes. The outermost has the same smooth stretch on every axis: uniform spacing h in the
// core, growing outward, x = x(ξ) with ξ the node index; refinement boxes are uniform. The map buffer holds one table
// per axis (node offset, 1/J, the second-derivative term, J). Tensors keep Cartesian components; only the derivatives
// see the stretch:
//   ∂_x = ξ' ∂_ξ (ξ' = 1/J),  ∂_x² = ξ'² ∂_ξ² − (J'/J³) ∂_ξ.
// Fourth-order centred differences, fourth-order lopsided differences for the advection terms β^k ∂_k, sixth-order
// Kreiss–Oliger dissipation, and radiative (Sommerfeld) outer boundaries.
//
// State: 21 BSSN variables, then 9 fluid variables (conserved, densitized by √γ):
//   χ, γ̃_ij (6), K, Ã_ij (6), Γ̃^i (3), α, β^i (3),   D, S_i (3), τ, D·X_s (4: which star the matter came from),
//   and with wormholes φ, Π (the phantom field).
// Gauge: 1+log slicing ∂_t α = β^k∂_kα − 2αK, Gamma-driver ∂_t β^i = β^k∂_kβ^i + ¾Γ̃^i − ηβ^i.
#include <metal_stdlib>
using namespace metal;

struct NRU {
    int n, N, hydro, flags;             // flags & 1: also write the Hamiltonian constraint
    float sigma, eta, gamma, rhoAtm;    // dissipation, shift damping, the fluid's adiabatic index, atmosphere density
    float dt, a, b, alphaExc;           // RK weights; matter is removed where α < alphaExc (deep inside horizons)
    float wMax, chiFloor, stride, pad;  // Lorentz-factor cap; snapshot stride
};

#define NBV 21
#define NV 30
#define CHI 0
#define GT 1
#define KK 7
#define AT 8
#define GAM 14
#define ALP 17
#define BET 18
#define HD 21
#define HS 22
#define HT 25
#define HX 26
// The phantom scalar field that holds wormholes open (flags & 32): φ and Π = −n^μ∂_μφ; its stress–energy is that of
// a massless scalar with the opposite sign (flags & 64, for tests: the ordinary sign).
#define PH 30
#define PP 31
#define PI_F 3.14159265f

constant int SYM[3][3] = { {0, 1, 2}, {1, 3, 4}, {2, 4, 5} };
constant int PA[6] = { 0, 0, 0, 1, 1, 2 };
constant int PB[6] = { 0, 1, 2, 1, 2, 2 };

struct Gd { int p; int st[3]; float iJ[3]; float c2[3]; float J[3]; };

static float D1x(device const float* f, int p, int s) { return (f[p - 2 * s] - 8.f * f[p - s] + 8.f * f[p + s] - f[p + 2 * s]) * (1.f / 12.f); }
static float D2x(device const float* f, int p, int s) { return (-f[p - 2 * s] + 16.f * f[p - s] - 30.f * f[p] + 16.f * f[p + s] - f[p + 2 * s]) * (1.f / 12.f); }
static float DXY(device const float* f, int p, int s, int t) {
    const float w[5] = { 1.f / 12.f, -8.f / 12.f, 0.f, 8.f / 12.f, -1.f / 12.f };
    float acc = 0.f;
    for (int a = -2; a <= 2; a++) { if (a == 0) continue;
        float in = 0.f;
        for (int b = -2; b <= 2; b++) { if (b == 0) continue; in += w[b + 2] * f[p + a * s + b * t]; }
        acc += w[a + 2] * in; }
    return acc;
}
static float ADV(device const float* f, int p, int s, float b) {
    return b >= 0.f ? (-3.f * f[p - s] - 10.f * f[p] + 18.f * f[p + s] - 6.f * f[p + 2 * s] + f[p + 3 * s]) * (1.f / 12.f)
                    : (3.f * f[p + s] + 10.f * f[p] - 18.f * f[p - s] + 6.f * f[p - 2 * s] - f[p - 3 * s]) * (1.f / 12.f);
}
static float KO(device const float* f, int p, int s) {
    return f[p - 3 * s] - 6.f * f[p - 2 * s] + 15.f * f[p - s] - 20.f * f[p] + 15.f * f[p + s] - 6.f * f[p + 2 * s] + f[p + 3 * s];
}
static float d1(device const float* f, thread const Gd& G, int a) { return D1x(f, G.p, G.st[a]) * G.iJ[a]; }
static float d2(device const float* f, thread const Gd& G, int a, int b) {
    if (a == b) { int s = G.st[a]; return D2x(f, G.p, s) * G.iJ[a] * G.iJ[a] + D1x(f, G.p, s) * G.c2[a]; }
    return DXY(f, G.p, G.st[a], G.st[b]) * G.iJ[a] * G.iJ[b];
}
static float adv(device const float* f, thread const Gd& G, thread const float* beta) {
    float s = 0.f; for (int a = 0; a < 3; a++) s += beta[a] * ADV(f, G.p, G.st[a], beta[a]) * G.iJ[a]; return s;
}
static float diss(device const float* f, thread const Gd& G, float sigma) {
    float s = 0.f; for (int a = 0; a < 3; a++) s += KO(f, G.p, G.st[a]) * G.iJ[a]; return sigma * (1.f / 64.f) * s;
}
static void inv3(thread const float* g, thread float* u) {      // symmetric 3×3 in (xx xy xz yy yz zz)
    float c0 = g[3] * g[5] - g[4] * g[4], c1 = g[2] * g[4] - g[1] * g[5], c2 = g[1] * g[4] - g[2] * g[3];
    float det = g[0] * c0 + g[1] * c1 + g[2] * c2, id = 1.f / det;
    u[0] = c0 * id; u[1] = c1 * id; u[2] = c2 * id;
    u[3] = (g[0] * g[5] - g[2] * g[2]) * id; u[4] = (g[1] * g[2] - g[0] * g[4]) * id; u[5] = (g[0] * g[3] - g[1] * g[1]) * id;
}
static float det3(thread const float* g) { return g[0] * (g[3] * g[5] - g[4] * g[4]) - g[1] * (g[1] * g[5] - g[2] * g[4]) + g[2] * (g[1] * g[4] - g[2] * g[3]); }

static float farValue(int v) { return v == CHI || v == GT || v == GT + 3 || v == GT + 5 || v == ALP ? 1.f : 0.f; }

kernel void bssn_rhs(constant NRU& U [[buffer(0)]], device const float* u [[buffer(1)]], device float* r [[buffer(2)]],
                     device const float4* map [[buffer(3)]], device const float* mat [[buffer(4)]], device float* ham [[buffer(5)]],
                     device const float* mouths [[buffer(6)]], uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N; if (int(gid) >= N) return;
    const int p = int(gid), ix = p % n, iy = (p / n) % n, iz = p / (n * n);
    const int I[3] = { ix, iy, iz };
    Gd G; G.p = p; G.st[0] = 1; G.st[1] = n; G.st[2] = n * n;
    float X[3];
    for (int a = 0; a < 3; a++) { float4 m = map[a * n + I[a]]; X[a] = m.x; G.iJ[a] = m.y; G.c2[a] = m.z; G.J[a] = m.w; }
    #define F(v) (u + (v) * N)
    if (ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3) {
        if (U.flags & 8) {                                 // a refinement box: its edge nodes are filled from the parent grid
            for (int v = 0; v < NBV; v++) r[v * N + p] = 0.f;
            if (U.flags & 32) { r[PH * N + p] = 0.f; r[PP * N + p] = 0.f; }
            if (U.flags & 1) ham[p] = 0.f;
            return;
        }
        // radiative boundary: every field is an outgoing wave f = f∞ + w(r − t)/r
        float rr = max(sqrt(X[0] * X[0] + X[1] * X[1] + X[2] * X[2]), 1e-6f);
        for (int vv = 0; vv < NBV + ((U.flags & 32) ? 2 : 0); vv++) {
            const int v = vv < NBV ? vv : PH + vv - NBV;
            device const float* f = F(v); float f0 = f[p], dr = 0.f;
            for (int a = 0; a < 3; a++) {
                int s = G.st[a], i = I[a]; float d;
                if (i < 1) d = (-3.f * f[p] + 4.f * f[p + s] - f[p + 2 * s]) * .5f;
                else if (i > n - 2) d = (3.f * f[p] - 4.f * f[p - s] + f[p - 2 * s]) * .5f;
                else d = (f[p + s] - f[p - s]) * .5f;
                dr += X[a] / rr * d * G.iJ[a];
            }
            r[v * N + p] = -dr - (f0 - (v < NBV ? farValue(v) : 0.f)) / rr;
        }
        if (U.flags & 1) ham[p] = 0.f;
        return;
    }
    float chi = max(F(CHI)[p], U.chiFloor), K = F(KK)[p], alpha = F(ALP)[p];
    float gt[6], At[6], Gt[3], beta[3];
    for (int q = 0; q < 6; q++) { gt[q] = F(GT + q)[p]; At[q] = F(AT + q)[p]; }
    for (int i = 0; i < 3; i++) { Gt[i] = F(GAM + i)[p]; beta[i] = F(BET + i)[p]; }
    float gtu[6]; inv3(gt, gtu);
    // near a wormhole mouth (refinement boxes only; mouths: count, then centre, a, δ = ln(a/a_in) each): the weight of
    // the other chart's shift driver, s = ∇ln ρ², and Ω⁻² = (ρ/a)⁴
    float gw = 0.f, gOm = 1.f, gsv[3] = { 0.f, 0.f, 0.f };
    if (U.flags & 8) {
        const int nm = int(mouths[0]);
        for (int k = 0; k < nm; k++) {
            device const float* m = mouths + 1 + 5 * k;
            float dx = X[0] - m[0], dy = X[1] - m[1], dz = X[2] - m[2], r2 = max(dx * dx + dy * dy + dz * dz, 1e-12f);
            float lu = .5f * log(r2 / (m[3] * m[3]));
            if (lu >= m[4]) continue;
            float t = clamp((m[4] - lu) / (2.f * m[4]), 0.f, 1.f);
            gw = t * t * t * (10.f - 15.f * t + 6.f * t * t);
            gsv[0] = 2.f * dx / r2; gsv[1] = 2.f * dy / r2; gsv[2] = 2.f * dz / r2;
            gOm = r2 / (m[3] * m[3]); gOm *= gOm;
            break;
        }
    }
    // first and second derivatives
    float dchi[3], ddchi[6], dK[3], da[3], dda[6], dgt[3][6], dGt[3][3], db[3][3], ddgt[6][6], ddb[6][3];
    for (int a = 0; a < 3; a++) {
        dchi[a] = d1(F(CHI), G, a); dK[a] = d1(F(KK), G, a); da[a] = d1(F(ALP), G, a);
        for (int q = 0; q < 6; q++) dgt[a][q] = d1(F(GT + q), G, a);
        for (int i = 0; i < 3; i++) { dGt[a][i] = d1(F(GAM + i), G, a); db[a][i] = d1(F(BET + i), G, a); }
    }
    for (int pq = 0; pq < 6; pq++) {
        int a = PA[pq], b = PB[pq];
        ddchi[pq] = d2(F(CHI), G, a, b); dda[pq] = d2(F(ALP), G, a, b);
        for (int q = 0; q < 6; q++) ddgt[pq][q] = d2(F(GT + q), G, a, b);
        for (int i = 0; i < 3; i++) ddb[pq][i] = d2(F(BET + i), G, a, b);
    }
    // Christoffel symbols of γ̃: lowered Γ̃_ijk and raised Γ̃^i_jk, and Γ̃^i computed from them
    float Gl[3][6], Gu[3][6], GD[3];
    for (int i = 0; i < 3; i++) for (int jk = 0; jk < 6; jk++) {
        int j = PA[jk], k = PB[jk];
        Gl[i][jk] = .5f * (dgt[k][SYM[i][j]] + dgt[j][SYM[i][k]] - dgt[i][jk]);
    }
    for (int i = 0; i < 3; i++) for (int jk = 0; jk < 6; jk++) {
        float s = 0.f; for (int l = 0; l < 3; l++) s += gtu[SYM[i][l]] * Gl[l][jk]; Gu[i][jk] = s;
    }
    for (int i = 0; i < 3; i++) { float s = 0.f; for (int jk = 0; jk < 6; jk++) s += (PA[jk] == PB[jk] ? 1.f : 2.f) * gtu[jk] * Gu[i][jk]; GD[i] = s; }
    // Ricci tensor: conformal part plus the χ part
    float Rij[6], DDchi[6], DDa[6];
    float trDDchi = 0.f, dchi2 = 0.f;
    for (int q = 0; q < 6; q++) {
        float s = ddchi[q]; for (int k = 0; k < 3; k++) s -= Gu[k][q] * dchi[k]; DDchi[q] = s;
    }
    for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) { trDDchi += gtu[SYM[l][m]] * DDchi[SYM[l][m]]; dchi2 += gtu[SYM[l][m]] * dchi[l] * dchi[m]; }
    for (int q = 0; q < 6; q++) {
        int i = PA[q], j = PB[q];
        float t1 = 0.f, t2 = 0.f, t3 = 0.f, t4 = 0.f;
        for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) t1 += gtu[SYM[l][m]] * ddgt[SYM[l][m]][q];
        for (int k = 0; k < 3; k++) {
            t2 += gt[SYM[k][i]] * dGt[j][k] + gt[SYM[k][j]] * dGt[i][k];
            t3 += GD[k] * (Gl[i][SYM[j][k]] + Gl[j][SYM[i][k]]);
        }
        for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) {
            float gl = gtu[SYM[l][m]], s = 0.f;
            for (int k = 0; k < 3; k++)
                s += Gu[k][SYM[l][i]] * Gl[j][SYM[k][m]] + Gu[k][SYM[l][j]] * Gl[i][SYM[k][m]] + Gu[k][SYM[i][m]] * Gl[k][SYM[l][j]];
            t4 += gl * s;
        }
        float Rt = -.5f * t1 + .5f * t2 + .5f * t3 + t4;
        float Rc = (DDchi[q] + gt[q] * trDDchi) / (2.f * chi) - (dchi[i] * dchi[j] + 3.f * gt[q] * dchi2) / (4.f * chi * chi);
        Rij[q] = Rt + Rc;
        // D_i D_j α with the physical connection Γ^k_ij = Γ̃^k_ij − (δ^k_i ∂_jχ + δ^k_j ∂_iχ − γ̃_ij γ̃^kl ∂_lχ) / 2χ
        float s = dda[q];
        for (int k = 0; k < 3; k++) {
            float gul = 0.f; for (int l = 0; l < 3; l++) gul += gtu[SYM[k][l]] * dchi[l];
            float Gk = Gu[k][q] - ((k == i ? dchi[j] : 0.f) + (k == j ? dchi[i] : 0.f) - gt[q] * gul) / (2.f * chi);
            s -= Gk * da[k];
        }
        DDa[q] = s;
    }
    float trDDa = 0.f, trR = 0.f;
    for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) { trDDa += gtu[SYM[l][m]] * DDa[SYM[l][m]]; trR += gtu[SYM[l][m]] * Rij[SYM[l][m]]; }
    trDDa *= chi; trR *= chi;
    // matter (ADM energy, momentum and stress, lower indices)
    float E = 0.f, Sj[3] = { 0.f, 0.f, 0.f }, Sij[6] = { 0.f, 0.f, 0.f, 0.f, 0.f, 0.f }, trS = 0.f;
    if (U.hydro) {
        E = mat[p]; for (int i = 0; i < 3; i++) Sj[i] = mat[(1 + i) * N + p];
        for (int q = 0; q < 6; q++) Sij[q] = mat[(4 + q) * N + p];
    }
    // the phantom field: its own equations, and its (negative) energy, momentum and stress
    if (U.flags & 32) {
        float Pi = F(PP)[p], dph[3], dd = 0.f, lapf = 0.f, dadp = 0.f, dcdp = 0.f, gdp = 0.f;
        for (int a = 0; a < 3; a++) dph[a] = d1(F(PH), G, a);
        for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) {
            float gu = gtu[SYM[l][m]];
            dd += gu * dph[l] * dph[m]; dadp += gu * da[l] * dph[m]; dcdp += gu * dchi[l] * dph[m];
            lapf += gu * d2(F(PH), G, l, m);
        }
        for (int k = 0; k < 3; k++) gdp += Gt[k] * dph[k];
        dd *= chi;                                                       // D_iφ D^iφ
        float D2 = chi * (lapf - gdp) - .5f * dcdp;                      // D²φ for γ_ij = γ̃_ij/χ
        r[PH * N + p] = adv(F(PH), G, beta) - alpha * Pi + diss(F(PH), G, U.sigma);
        r[PP * N + p] = adv(F(PP), G, beta) - alpha * D2 - chi * dadp + alpha * K * Pi + diss(F(PP), G, U.sigma);
        float sg = (U.flags & 64) ? 1.f : -1.f;
        E += sg * .5f * (Pi * Pi + dd);
        for (int i = 0; i < 3; i++) Sj[i] += sg * Pi * dph[i];
        for (int q = 0; q < 6; q++) Sij[q] += sg * (dph[PA[q]] * dph[PB[q]] + .5f * gt[q] / chi * (Pi * Pi - dd));
    }
    for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) trS += gtu[SYM[l][m]] * Sij[SYM[l][m]];
    trS *= chi;
    // Ã with raised indices
    float Atu[6], Amix[3][3], AA = 0.f;
    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { float s = 0.f; for (int k = 0; k < 3; k++) s += gtu[SYM[i][k]] * At[SYM[k][j]]; Amix[i][j] = s; }
    for (int q = 0; q < 6; q++) { int i = PA[q], j = PB[q]; float s = 0.f; for (int l = 0; l < 3; l++) s += Amix[i][l] * gtu[SYM[l][j]]; Atu[q] = s; }
    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) AA += At[SYM[i][j]] * Atu[SYM[i][j]];
    float divb = db[0][0] + db[1][1] + db[2][2];
    // right-hand sides
    r[CHI * N + p] = adv(F(CHI), G, beta) + (2.f / 3.f) * chi * (alpha * K - divb) + diss(F(CHI), G, U.sigma);
    float Xtf[6], trX = 0.f;
    for (int q = 0; q < 6; q++) Xtf[q] = -DDa[q] + alpha * (Rij[q] - 8.f * PI_F * Sij[q]);
    for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) trX += gtu[SYM[l][m]] * Xtf[SYM[l][m]];
    for (int q = 0; q < 6; q++) {
        int i = PA[q], j = PB[q];
        float lie = 0.f, lieA = 0.f;
        for (int k = 0; k < 3; k++) { lie += gt[SYM[i][k]] * db[j][k] + gt[SYM[j][k]] * db[i][k]; lieA += At[SYM[i][k]] * db[j][k] + At[SYM[j][k]] * db[i][k]; }
        r[(GT + q) * N + p] = adv(F(GT + q), G, beta) + lie - (2.f / 3.f) * gt[q] * divb - 2.f * alpha * At[q] + diss(F(GT + q), G, U.sigma);
        float AAij = 0.f; for (int k = 0; k < 3; k++) AAij += At[SYM[i][k]] * Amix[k][j];
        r[(AT + q) * N + p] = adv(F(AT + q), G, beta) + lieA - (2.f / 3.f) * At[q] * divb + chi * (Xtf[q] - gt[q] * trX / 3.f)
                            + alpha * (K * At[q] - 2.f * AAij) + diss(F(AT + q), G, U.sigma);
    }
    r[KK * N + p] = adv(F(KK), G, beta) - trDDa + alpha * (AA + K * K / 3.f) + 4.f * PI_F * alpha * (E + trS) + diss(F(KK), G, U.sigma);
    for (int i = 0; i < 3; i++) {
        float s = adv(F(GAM + i), G, beta) + (2.f / 3.f) * Gt[i] * divb;
        for (int k = 0; k < 3; k++) s -= Gt[k] * db[k][i];
        for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) s += gtu[SYM[j][k]] * ddb[SYM[j][k]][i] + gtu[SYM[i][j]] * ddb[SYM[j][k]][k] / 3.f;
        float t = 0.f;
        for (int jk = 0; jk < 6; jk++) t += (PA[jk] == PB[jk] ? 1.f : 2.f) * Gu[i][jk] * Atu[jk];
        for (int j = 0; j < 3; j++) {
            s -= 2.f * Atu[SYM[i][j]] * da[j];
            t -= 1.5f * Atu[SYM[i][j]] * dchi[j] / chi + (2.f / 3.f) * gtu[SYM[i][j]] * dK[j];
            s -= 16.f * PI_F * alpha * gtu[SYM[i][j]] * Sj[j];
        }
        r[(GAM + i) * N + p] = s + 2.f * alpha * t + diss(F(GAM + i), G, U.sigma);
        // The shift's driver. Γ̃ is not a vector, so "∂_tβ = ¾Γ̃ − ηβ + β·∂β" means one thing in this chart and another
        // in the chart beyond a wormhole mouth, and around a mouth both charts hold the same region (MouthCut). Were
        // each to use its own, their coordinates there would drift apart and the fill between them would tear (measured:
        // constraint violation of order 10 in the overlap within 8 time units of a hole coming near). So inside the
        // join sphere the driver is the other chart's, written in this one's coordinates (the map between them is an
        // inversion, factor Ω = a²/ρ², s = ∇ln ρ²):
        //   ¾ Ω⁻² (Γ̃^i + 3 γ̃^ij s_j − γ̃^kk s_i) − (2 β^i s·β − β·β s_i),
        // and across the overlap the two are blended by a weight that both charts compute alike (w(ρ) + w(a²/ρ) = 1).
        float drive = .75f * Gt[i];
        if (gw > 0.f) {
            float sb = 0.f, bb = 0.f, gts = 0.f;
            for (int j = 0; j < 3; j++) { sb += gsv[j] * beta[j]; bb += beta[j] * beta[j]; gts += gtu[SYM[i][j]] * gsv[j]; }
            drive = .75f * ((1.f - gw) * Gt[i] + gw * gOm * (Gt[i] + 3.f * gts - (gtu[0] + gtu[3] + gtu[5]) * gsv[i])) - gw * (2.f * beta[i] * sb - bb * gsv[i]);
        }
        r[(BET + i) * N + p] = (U.flags & 2) ? 0.f : adv(F(BET + i), G, beta) + drive - U.eta * beta[i] + diss(F(BET + i), G, U.sigma);
    }
    r[ALP * N + p] = adv(F(ALP), G, beta) - 2.f * alpha * K + ((U.flags & 4) ? 0.f : diss(F(ALP), G, U.sigma));
    if (U.flags & 1) ham[p] = trR + (2.f / 3.f) * K * K - AA - 16.f * PI_F * E;
    #undef F
}

/// One Runge–Kutta stage: acc += b·dt·k, tmp = u0 + a·dt·k.
kernel void rk_update(constant NRU& U [[buffer(0)]], device const float* k [[buffer(1)]], device const float* u0 [[buffer(2)]],
                      device float* tmp [[buffer(3)]], device float* acc [[buffer(4)]], uint gid [[thread_position_in_grid]]) {
    float kv = k[gid] * U.dt;
    acc[gid] += U.b * kv; tmp[gid] = u0[gid] + U.a * kv;
}
kernel void copy_buf(device const float* a [[buffer(1)]], device float* b [[buffer(2)]], uint gid [[thread_position_in_grid]]) { b[gid] = a[gid]; }

// ── Between grids ────────────────────────────────────────────────────────────────────────────
// A refinement box's edge nodes are filled from its parent, a parent's covered nodes from its child, a new box from an
// old one: all by this kernel, from a table made on the CPU (TransferTable): per axis and destination index, 8 floats:
// the first source index of a six-node stencil (−1: leave this node alone) and six weights.
struct TRU { int nd, Nd, ns, Ns, nv, edges, pad0, pad1; };
kernel void transfer(constant TRU& U [[buffer(0)]], device float* dst [[buffer(1)]], device const float* src [[buffer(2)]],
                     device const float* tab [[buffer(3)]], uint gid [[thread_position_in_grid]]) {
    const int nd = U.nd, ns = U.ns, p = int(gid); if (p >= U.Nd) return;
    const int ix = p % nd, iy = (p / nd) % nd, iz = p / (nd * nd);
    if (U.edges != 0 && !(ix < 3 || iy < 3 || iz < 3 || ix >= nd - 3 || iy >= nd - 3 || iz >= nd - 3)) return;
    device const float* ta = tab + ix * 8; device const float* tb = tab + (nd + iy) * 8; device const float* tc = tab + (2 * nd + iz) * 8;
    if (ta[0] < 0.f || tb[0] < 0.f || tc[0] < 0.f) return;
    const int a0 = int(ta[0]), b0 = int(tb[0]), c0 = int(tc[0]);
    for (int v = 0; v < U.nv; v++) {
        device const float* f = src + long(v) * U.Ns;
        float acc = 0.f;
        for (int c = 0; c < 6; c++) {
            float wc = tc[1 + c]; if (wc == 0.f) continue;
            for (int b = 0; b < 6; b++) {
                float wb = tb[1 + b] * wc; if (wb == 0.f) continue;
                int row = ((c0 + c) * ns + b0 + b) * ns + a0;
                for (int a = 0; a < 6; a++) { float w = ta[1 + a]; if (w != 0.f) acc += w * wb * f[row + a]; }
            }
        }
        dst[long(v) * U.Nd + p] = acc;
    }
}

// ── Starting data on the grids ───────────────────────────────────────────────────────────────
// The Hamiltonian constraint for the regular part u of the conformal factor ψ = ψ_p + u (ψ_p: the punctures' part),
//   ∇²u + ⅛ Ā_ijĀ^ij ψ⁻⁷ + 2π ρ̃ ψ⁻³ = 0,
// relaxed as a damped wave in a made-up time whose step is each node's own (so every grid, and the stretched part of
// level 0, settles at its own pace): the step v keeps a fraction mu of itself and gains omega × residual / diagonal
// (relax_res), then u takes the step (relax_add). mu = 0 is damped Jacobi. w holds u, the step and the residual; s holds ψ_p, Ā_ijĀ^ij and ρ̃. Edge nodes are not touched: level 0's keep the
// first guess, a box's are filled from its parent.
struct RLU { int n, N, pad0, pad1; float omega, mu, pad3, pad4; };
// For the kernels that fill nodes inside wormhole mouths (see the joins below).
struct JNU { int count, nv, Nd, Ns, ns, hydro, phantom, pad; };
kernel void relax_res(constant RLU& U [[buffer(0)]], device float* w [[buffer(1)]], device const float* s [[buffer(2)]],
                      device const float4* map [[buffer(3)]], uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N; if (int(gid) >= N) return;
    const int p = int(gid), ix = p % n, iy = (p / n) % n, iz = p / (n * n);
    if (ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3) { w[N + p] = 0.f; w[2 * N + p] = 0.f; return; }
    const int I[3] = { ix, iy, iz };
    Gd G; G.p = p; G.st[0] = 1; G.st[1] = n; G.st[2] = n * n;
    for (int a = 0; a < 3; a++) { float4 m = map[a * n + I[a]]; G.iJ[a] = m.y; G.c2[a] = m.z; G.J[a] = m.w; }
    device const float* u = w;
    float lap = d2(u, G, 0, 0) + d2(u, G, 1, 1) + d2(u, G, 2, 2);
    float psi = max(s[p] + u[p], 1e-6f), src = 0.f, dsrc = 0.f;
    if (psi < 1e5f) {
        float i3 = 1.f / (psi * psi * psi), a7 = .125f * s[N + p] * i3 * i3 / psi, r3 = 2.f * PI_F * s[2 * N + p] * i3;
        src = a7 + r3; dsrc = (7.f * a7 + 3.f * r3) / psi;      // −d(src)/du
    }
    float R = lap + src;
    float diag = 2.5f * (G.iJ[0] * G.iJ[0] + G.iJ[1] * G.iJ[1] + G.iJ[2] * G.iJ[2]) + dsrc;
    w[2 * N + p] = R;
    w[N + p] = U.mu * w[N + p] + U.omega * R / diag;
}
kernel void relax_add(constant RLU& U [[buffer(0)]], device float* w [[buffer(1)]], uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= U.N) return;
    w[gid] += w[U.N + int(gid)];
}

// Starting data with wormholes: the conformal factor ψ = ψ_p + u and the phantom field φ together (K_ij from the holes
// only, Π = 0):   ∇²u = π|∂φ|²ψ − ⅛ Ā² ψ⁻⁷ − 2π ρ̃ ψ⁻³,   ∇·(ψ²∇φ) = 0  (∇²φ = −2 ∂ψ·∂φ/ψ),
// relaxed as above. w holds u, φ, their steps, their residuals; s holds ψ_p, Ā_ijĀ^ij, ρ̃, ∂_iψ_p.
kernel void wh_res(constant RLU& U [[buffer(0)]], device float* w [[buffer(1)]], device const float* s [[buffer(2)]],
                   device const float4* map [[buffer(3)]], uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N; if (int(gid) >= N) return;
    const int p = int(gid), ix = p % n, iy = (p / n) % n, iz = p / (n * n);
    if (ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3) { for (int v = 2; v < 6; v++) w[v * N + p] = 0.f; return; }
    const int I[3] = { ix, iy, iz };
    Gd G; G.p = p; G.st[0] = 1; G.st[1] = n; G.st[2] = n * n;
    for (int a = 0; a < 3; a++) { float4 m = map[a * n + I[a]]; G.iJ[a] = m.y; G.c2[a] = m.z; G.J[a] = m.w; }
    device const float* u = w; device const float* f = w + N;
    float lapU = d2(u, G, 0, 0) + d2(u, G, 1, 1) + d2(u, G, 2, 2), lapF = d2(f, G, 0, 0) + d2(f, G, 1, 1) + d2(f, G, 2, 2);
    float psi = max(s[p] + u[p], 1e-6f), g2 = 0.f, gpf = 0.f;
    for (int a = 0; a < 3; a++) { float df = d1(f, G, a), dp = s[(3 + a) * N + p] + d1(u, G, a); g2 += df * df; gpf += dp * df; }
    float src = -PI_F * g2 * psi, dsrc = PI_F * g2;
    if (psi < 1e5f) {
        float i3 = 1.f / (psi * psi * psi), a7 = .125f * s[N + p] * i3 * i3 / psi, r3 = 2.f * PI_F * s[2 * N + p] * i3;
        src += a7 + r3; dsrc += (7.f * a7 + 3.f * r3) / psi;
    }
    float d0 = 2.5f * (G.iJ[0] * G.iJ[0] + G.iJ[1] * G.iJ[1] + G.iJ[2] * G.iJ[2]);
    float Ru = lapU + src, Rf = psi < 1e5f ? lapF + 2.f * gpf / psi : 0.f;
    w[4 * N + p] = Ru; w[5 * N + p] = Rf;
    w[2 * N + p] = U.mu * w[2 * N + p] + U.omega * Ru / (d0 + dsrc);
    w[3 * N + p] = U.mu * w[3 * N + p] + U.omega * Rf / d0;
}
kernel void wh_add(constant RLU& U [[buffer(0)]], device float* w [[buffer(1)]], uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= 2 * U.N) return;
    w[gid] += w[2 * U.N + int(gid)];
}
/// The joins for the starting data: ψ(x) = √Ω ψ(T x) (a conformal factor's weight), φ gains its period.
kernel void wh_join(constant JNU& U [[buffer(0)]], device float* dst [[buffer(1)]], device const float* src [[buffer(2)]],
                    device const float* sdst [[buffer(3)]], device const float* ssrc [[buffer(4)]], device const float* tab [[buffer(5)]],
                    uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= U.count) return;
    device const float* e = tab + long(gid) * 64;
    const int p = as_type<int>(e[0]), a0 = as_type<int>(e[1]), b0 = as_type<int>(e[2]), c0 = as_type<int>(e[3]), ns = U.ns;
    float v[5];                                            // u, φ, their steps, ψ_p there
    for (int k = 0; k < 5; k++) {
        device const float* f = k < 4 ? src + long(k) * U.Ns : ssrc;
        float acc = 0.f;
        for (int c = 0; c < 6; c++) for (int b = 0; b < 6; b++) {
            float wb = e[10 + b] * e[16 + c];
            int row = ((c0 + c) * ns + b0 + b) * ns + a0;
            for (int a = 0; a < 6; a++) acc += e[4 + a] * wb * f[row + a];
        }
        v[k] = acc;
    }
    float sq = sqrt(e[56]);
    dst[p] = sq * (v[0] + v[4]) - sdst[p];
    dst[long(U.Nd) + p] = v[1] + e[34];
    dst[2L * U.Nd + p] = sq * v[2];
    dst[3L * U.Nd + p] = v[3];
}

/// Nodes inside wormhole mouths take no right-hand side (or relaxation step): between joins they keep their values,
/// which the other mouth's joins read. Zeroes U.nv variables from variable U.pad on at the listed nodes.
kernel void zero_nodes(constant JNU& U [[buffer(0)]], device float* k [[buffer(1)]], device const int* list [[buffer(2)]],
                       uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= U.count) return;
    const int p = list[gid];
    for (int v = U.pad; v < U.pad + U.nv; v++) k[long(v) * U.Nd + p] = 0.f;
}

/// The algebraic constraints of the BSSN variables: det γ̃ = 1, Ã traceless; floors on χ and α.
kernel void enforce(constant NRU& U [[buffer(0)]], device float* u [[buffer(1)]], uint gid [[thread_position_in_grid]]) {
    const int N = U.N, p = int(gid); if (p >= N) return;
    float gt[6], At[6];
    for (int q = 0; q < 6; q++) { gt[q] = u[(GT + q) * N + p]; At[q] = u[(AT + q) * N + p]; }
    float det = max(det3(gt), 1e-6f), s = pow(det, -1.f / 3.f);
    for (int q = 0; q < 6; q++) gt[q] *= s;
    float gtu[6]; inv3(gt, gtu);
    float tr = 0.f; for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) tr += gtu[SYM[l][m]] * At[SYM[l][m]];
    for (int q = 0; q < 6; q++) { u[(GT + q) * N + p] = gt[q]; u[(AT + q) * N + p] = At[q] - gt[q] * tr / 3.f; }
    u[CHI * N + p] = max(u[CHI * N + p], U.chiFloor);
    u[ALP * N + p] = clamp(u[ALP * N + p], 1e-6f, 2.f);
}

// ── Wormholes: the joins ─────────────────────────────────────────────────────────────────────
// A node just inside a mouth's ball is the point x′ = T(x) near the other mouth (Atlas). Its fields are read there and
// brought over by the rules of what each is (table: JoinTable, 64 floats per node):
//   scalars α, K, Π as read; φ gains its period; physical γ_ij and K_ij as tensors (JᵀγJ), then split again;
//   β = J⁻¹(β′ + ∂_t T); Γ̃^i = J⁻¹(Ω² Γ̃′ + γ̃^jk ∂_j∂_k T) − γ̃^il ∂_l ln ρ²  (γ̃ is the pulled-back γ̃′ over Ω²);
//   the fluid's densities scale by det J, its momentum is a covector.
kernel void join(constant JNU& U [[buffer(0)]], device float* dst [[buffer(1)]], device const float* src [[buffer(2)]],
                 device const float* tab [[buffer(3)]], device const float* soft [[buffer(4)]], uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= U.count) return;
    device const float* e = tab + long(gid) * 64;
    const int p = as_type<int>(e[0]), a0 = as_type<int>(e[1]), b0 = as_type<int>(e[2]), c0 = as_type<int>(e[3]), ns = U.ns;
    float wx[6], wy[6], wz[6];
    for (int a = 0; a < 6; a++) { wx[a] = e[4 + a]; wy[a] = e[10 + a]; wz[a] = e[16 + a]; }
    // Where the donor is beside a black hole's centre (or the centre's image through the mouth) the fill is linear
    // between the two nearest nodes each way. Six points across a puncture overshoot (χ below zero, Γ̃ swinging), and
    // what is filled there is inside the horizon, where only staying bounded matters. soft: count, then x y z radius.
    bool lin = false; const float3 y = float3(e[60], e[61], e[62]); const int nsoft = int(soft[0]);
    for (int s = 0; s < nsoft; s++) { float3 d = y - float3(soft[1 + 4 * s], soft[2 + 4 * s], soft[3 + 4 * s]); lin = lin || dot(d, d) < soft[4 + 4 * s] * soft[4 + 4 * s]; }
    if (lin) for (int ax = 0; ax < 3; ax++) {
        float fr = clamp(e[57 + ax], 0.f, 4.999f); int i0 = int(floor(fr)); float t = fr - float(i0);
        for (int a = 0; a < 6; a++) { float w = a == i0 ? 1.f - t : a == i0 + 1 ? t : 0.f; if (ax == 0) wx[a] = w; else if (ax == 1) wy[a] = w; else wz[a] = w; }
    }
    float v[32];
    for (int k = 0; k < U.nv; k++) {
        device const float* f = src + long(k) * U.Ns;
        float acc = 0.f;
        for (int c = 0; c < 6; c++) for (int b = 0; b < 6; b++) {
            float wb = wy[b] * wz[c];
            int row = ((c0 + c) * ns + b0 + b) * ns + a0;
            for (int a = 0; a < 6; a++) acc += wx[a] * wb * f[row + a];
        }
        v[k] = acc;
    }
    float J[3][3]; for (int i = 0; i < 3; i++) for (int k = 0; k < 3; k++) J[i][k] = e[22 + 3 * i + k];
    float dJ = J[0][0] * (J[1][1] * J[2][2] - J[1][2] * J[2][1]) - J[0][1] * (J[1][0] * J[2][2] - J[1][2] * J[2][0]) + J[0][2] * (J[1][0] * J[2][1] - J[1][1] * J[2][0]);
    float Ji[3][3];
    Ji[0][0] = (J[1][1] * J[2][2] - J[1][2] * J[2][1]) / dJ; Ji[0][1] = (J[0][2] * J[2][1] - J[0][1] * J[2][2]) / dJ; Ji[0][2] = (J[0][1] * J[1][2] - J[0][2] * J[1][1]) / dJ;
    Ji[1][0] = (J[1][2] * J[2][0] - J[1][0] * J[2][2]) / dJ; Ji[1][1] = (J[0][0] * J[2][2] - J[0][2] * J[2][0]) / dJ; Ji[1][2] = (J[0][2] * J[1][0] - J[0][0] * J[1][2]) / dJ;
    Ji[2][0] = (J[1][0] * J[2][1] - J[1][1] * J[2][0]) / dJ; Ji[2][1] = (J[0][1] * J[2][0] - J[0][0] * J[2][1]) / dJ; Ji[2][2] = (J[0][0] * J[1][1] - J[0][1] * J[1][0]) / dJ;
    // the physical metric and extrinsic curvature there, pulled back
    float chiS = max(v[CHI], 1e-6f), g[3][3], Kd[3][3];
    for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { int q = SYM[i][j]; g[i][j] = v[GT + q] / chiS; Kd[i][j] = (v[AT + q] + v[GT + q] * v[KK] / 3.f) / chiS; }
    float G[6], Kp[6];
    for (int i = 0; i < 3; i++) for (int j = i; j < 3; j++) {
        float sg = 0.f, sk = 0.f;
        for (int k = 0; k < 3; k++) for (int l = 0; l < 3; l++) { float w = J[k][i] * J[l][j]; sg += w * g[k][l]; sk += w * Kd[k][l]; }
        G[SYM[i][j]] = sg; Kp[SYM[i][j]] = sk;
    }
    float chi = pow(max(det3(G), 1e-30f), -1.f / 3.f), gt[6], gtu[6];
    for (int q = 0; q < 6; q++) gt[q] = chi * G[q];
    inv3(gt, gtu);
    float trK = 0.f; for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) trK += gtu[SYM[l][m]] * Kp[SYM[l][m]];
    trK *= chi;
    #define W(var, val) dst[long(var) * U.Nd + p] = (val)
    W(CHI, chi); W(KK, trK); W(ALP, v[ALP]);
    for (int q = 0; q < 6; q++) { W(GT + q, gt[q]); W(AT + q, chi * Kp[q] - gt[q] * trK / 3.f); }
    float om2 = e[56] * e[56];
    for (int i = 0; i < 3; i++) {
        float b = 0.f, gm = 0.f;
        for (int m = 0; m < 3; m++) {
            b += Ji[i][m] * (v[BET + m] + e[31 + m]);
            float lap = 0.f;
            for (int q = 0; q < 6; q++) lap += (q == 1 || q == 2 || q == 4 ? 2.f : 1.f) * gtu[q] * e[35 + 6 * m + q];
            gm += Ji[i][m] * (om2 * v[GAM + m] + lap);
        }
        for (int l = 0; l < 3; l++) gm -= gtu[SYM[i][l]] * e[53 + l];
        W(BET + i, b); W(GAM + i, gm);
    }
    if (U.hydro != 0) {
        W(HD, dJ * v[HD]); W(HT, dJ * v[HT]);
        for (int s = 0; s < 4; s++) W(HX + s, dJ * v[HX + s]);
        for (int i = 0; i < 3; i++) { float sm = 0.f; for (int k = 0; k < 3; k++) sm += J[k][i] * v[HS + k]; W(HS + i, dJ * sm); }
    }
    if (U.phantom != 0) { W(30, v[30] + e[34]); W(31, v[31]); }
    #undef W
}
/// Nodes deep inside a mouth's ball: nothing reads them; they are held at flat values so that nothing grows there.
kernel void hold(constant JNU& U [[buffer(0)]], device float* dst [[buffer(1)]], device const int* list [[buffer(2)]], uint gid [[thread_position_in_grid]]) {
    if (int(gid) >= U.count) return;
    const int p = list[gid];
    for (int v = 0; v < U.nv; v++) dst[long(v) * U.Nd + p] = v < NBV ? farValue(v) : 0.f;
}

// ── Perfect fluid ────────────────────────────────────────────────────────────────────────────
// p = (Γ − 1) ρ ε. Valencia conserved variables (densitized): D = √γ ρW, S_i = √γ ρhW² v_i, τ = √γ (ρhW² − p) − D.
// Primitives (buffer prim): ρ, v^i (the velocity the normal observers measure), p, X_s.  Matter terms (buffer mat):
// E = ρhW² − p, S_i = ρhW² v_i, S_ij = ρhW² v_i v_j + p γ_ij.

#define NP 9
static void atmosphere(constant NRU& U, device float* u, device float* prim, device float* mat, int p, int N, float sg) {
    float rho = U.rhoAtm, pr = 1e-3f * rho * rho;     // a cold, thin atmosphere
    u[HD * N + p] = sg * rho; for (int i = 0; i < 3; i++) u[(HS + i) * N + p] = 0.f;
    u[HT * N + p] = sg * pr / (U.gamma - 1.f); for (int s = 0; s < 4; s++) u[(HX + s) * N + p] = 0.f;
    prim[p] = rho; for (int i = 0; i < 3; i++) prim[(1 + i) * N + p] = 0.f; prim[4 * N + p] = pr;
    for (int s = 0; s < 4; s++) prim[(5 + s) * N + p] = 0.f;
    float E = rho + pr / (U.gamma - 1.f); mat[p] = E;
    float chi = u[CHI * N + p];
    for (int i = 0; i < 3; i++) mat[(1 + i) * N + p] = 0.f;
    for (int q = 0; q < 6; q++) mat[(4 + q) * N + p] = pr * u[(GT + q) * N + p] / chi;
}

/// Conserved → primitive (Newton–Raphson on the pressure), with the atmosphere where there is (almost) no matter,
/// inside horizons and at the outer boundary. Also writes the matter terms the BSSN equations need.
kernel void hydro_c2p(constant NRU& U [[buffer(0)]], device float* u [[buffer(1)]], device float* prim [[buffer(2)]],
                      device float* mat [[buffer(3)]], uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N, p = int(gid); if (p >= N) return;
    const int ix = p % n, iy = (p / n) % n, iz = p / (n * n);
    float chi = max(u[CHI * N + p], U.chiFloor), alpha = u[ALP * N + p], sg = pow(chi, -1.5f);
    bool edge = ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3;
    // the outermost grid's edge is atmosphere; a refinement box's edge holds what its parent has there
    if (edge && !(U.flags & 8) || alpha < U.alphaExc) { atmosphere(U, u, prim, mat, p, N, sg); return; }
    float Dh = u[HD * N + p] / sg, th = u[HT * N + p] / sg, Sh[3];
    for (int i = 0; i < 3; i++) Sh[i] = u[(HS + i) * N + p] / sg;
    if (!(Dh > 2.f * U.rhoAtm) || !isfinite(Dh + th + Sh[0] + Sh[1] + Sh[2])) { atmosphere(U, u, prim, mat, p, N, sg); return; }
    float gt[6], gtu[6];
    for (int q = 0; q < 6; q++) gt[q] = u[(GT + q) * N + p];
    inv3(gt, gtu);
    float S2 = 0.f; for (int l = 0; l < 3; l++) for (int m = 0; m < 3; m++) S2 += chi * gtu[SYM[l][m]] * Sh[l] * Sh[m];
    float Gm = U.gamma;
    th = max(th, 1e-12f * Dh);
    float pr = max((Gm - 1.f) * th, sqrt(S2) - th - Dh + 1e-7f * Dh);
    pr = max(pr, 0.f);
    float W = 1.f, rho = Dh, eps = 0.f, Q = 0.f, v2 = 0.f;
    bool ok = false;
    for (int it = 0; it < 40; it++) {
        Q = th + Dh + pr; v2 = min(S2 / (Q * Q), 1.f - 1e-6f);
        W = rsqrt(1.f - v2); rho = Dh / W; eps = (Q - pr * W * W) / (Dh * W) - 1.f;
        float f = (Gm - 1.f) * rho * eps - pr;
        float h = 1.f + eps + pr / rho, cs2 = clamp(Gm * pr / (rho * h), 0.f, 1.f);
        float df = v2 * cs2 - 1.f;
        float np = max(pr - f / df, 0.f);
        if (fabs(np - pr) <= 1e-6f * max(np, 1e-12f)) { pr = np; ok = true; break; }
        pr = np;
    }
    Q = th + Dh + pr; v2 = min(S2 / (Q * Q), 1.f - 1e-6f); W = rsqrt(1.f - v2); rho = Dh / W;
    eps = (Q - pr * W * W) / (Dh * W) - 1.f;
    if (!ok || !(eps > 0.f)) { eps = max(eps, 1e-6f); pr = (Gm - 1.f) * rho * eps; }
    // the velocity normal observers see, and a cap on the Lorentz factor
    float vu[3], vl[3];
    for (int i = 0; i < 3; i++) { vl[i] = Sh[i] / Q; }
    for (int i = 0; i < 3; i++) { float s = 0.f; for (int j = 0; j < 3; j++) s += chi * gtu[SYM[i][j]] * vl[j]; vu[i] = s; }
    if (W > U.wMax) {
        float sc = sqrt((1.f - 1.f / (U.wMax * U.wMax)) / v2);
        for (int i = 0; i < 3; i++) { vu[i] *= sc; vl[i] *= sc; }
        v2 = 1.f - 1.f / (U.wMax * U.wMax); W = U.wMax;
        rho = Dh / W;
        float hW2 = (rho + Gm / (Gm - 1.f) * pr) * W * W;
        for (int i = 0; i < 3; i++) u[(HS + i) * N + p] = sg * hW2 * vl[i];
        u[HT * N + p] = sg * (hW2 - pr) - u[HD * N + p];
    }
    float rhW2 = (rho * (1.f + eps) + pr) * W * W;
    prim[p] = rho; for (int i = 0; i < 3; i++) prim[(1 + i) * N + p] = vu[i]; prim[4 * N + p] = pr;
    for (int s = 0; s < 4; s++) prim[(5 + s) * N + p] = clamp(u[(HX + s) * N + p] / u[HD * N + p], 0.f, 1.f);
    mat[p] = rhW2 - pr;
    for (int i = 0; i < 3; i++) mat[(1 + i) * N + p] = rhW2 * vl[i];
    for (int q = 0; q < 6; q++) mat[(4 + q) * N + p] = rhW2 * vl[PA[q]] * vl[PB[q]] + pr * gt[q] / chi;
}

static float minmod(float a, float b) { return a * b <= 0.f ? 0.f : (fabs(a) < fabs(b) ? a : b); }

/// HLLE flux through the face between cells pl and pr = pl + s along axis a (piecewise-linear, minmod).
static void faceFlux(constant NRU& U, device const float* u, device const float* prim, int pl, int s, int a, thread float* Fo) {
    const int N = U.N; int pr = pl + s;
    float qL[NP], qR[NP];
    for (int v = 0; v < NP; v++) {
        device const float* q = prim + v * N;
        float a0 = q[pl - s], a1 = q[pl], a2 = q[pr], a3 = q[pr + s];
        qL[v] = a1 + .5f * minmod(a1 - a0, a2 - a1);
        qR[v] = a2 - .5f * minmod(a2 - a1, a3 - a2);
    }
    qL[0] = max(qL[0], U.rhoAtm); qR[0] = max(qR[0], U.rhoAtm); qL[4] = max(qL[4], 0.f); qR[4] = max(qR[4], 0.f);
    // the metric at the face
    float chi = .5f * (u[CHI * N + pl] + u[CHI * N + pr]); chi = max(chi, U.chiFloor);
    float alpha = .5f * (u[ALP * N + pl] + u[ALP * N + pr]), ba = .5f * (u[(BET + a) * N + pl] + u[(BET + a) * N + pr]);
    float gt[6], gtu[6], gl[6];
    for (int q = 0; q < 6; q++) { gt[q] = .5f * (u[(GT + q) * N + pl] + u[(GT + q) * N + pr]); gl[q] = gt[q] / chi; }
    inv3(gt, gtu);
    float sg = pow(chi, -1.5f), gaa = chi * gtu[SYM[a][a]], Gm = U.gamma;
    float FL[NP], FR[NP], UL[NP], UR[NP], lp[2], lm[2];
    for (int side = 0; side < 2; side++) {
        thread float* q = side == 0 ? qL : qR; thread float* Fs = side == 0 ? FL : FR; thread float* Us = side == 0 ? UL : UR;
        float rho = q[0], pr = q[4], vu[3] = { q[1], q[2], q[3] }, vl[3];
        for (int i = 0; i < 3; i++) { float t = 0.f; for (int j = 0; j < 3; j++) t += gl[SYM[i][j]] * vu[j]; vl[i] = t; }
        float v2 = min(vu[0] * vl[0] + vu[1] * vl[1] + vu[2] * vl[2], 1.f - 1e-6f), W = rsqrt(1.f - v2);
        float eps = pr / ((Gm - 1.f) * rho), h = 1.f + eps + pr / rho, cs2 = clamp(Gm * pr / (rho * h), 0.f, 1.f);
        float D = sg * rho * W, hW2 = rho * h * W * W;
        Us[0] = D; for (int i = 0; i < 3; i++) Us[1 + i] = sg * hW2 * vl[i]; Us[4] = sg * (hW2 - pr) - D;
        for (int k = 0; k < 4; k++) Us[5 + k] = D * q[5 + k];
        float vt = alpha * vu[a] - ba;
        for (int v = 0; v < NP; v++) Fs[v] = vt * Us[v];
        Fs[1 + a] += sg * alpha * pr; Fs[4] += sg * alpha * pr * vu[a];
        float disc = sqrt(max(cs2 * (1.f - v2) * (gaa * (1.f - v2 * cs2) - vu[a] * vu[a] * (1.f - cs2)), 0.f));
        float den = 1.f - v2 * cs2;
        lp[side] = alpha / den * (vu[a] * (1.f - cs2) + disc) - ba;
        lm[side] = alpha / den * (vu[a] * (1.f - cs2) - disc) - ba;
    }
    float ap = max(0.f, max(lp[0], lp[1])), am = min(0.f, min(lm[0], lm[1]));
    float id = 1.f / max(ap - am, 1e-12f);
    for (int v = 0; v < NP; v++) Fo[v] = (ap * FL[v] - am * FR[v] + ap * am * (UR[v] - UL[v])) * id;
}

/// The fluid's right-hand side: −∂_i F^i plus the gravitational sources, into rhs[21…29].
kernel void hydro_rhs(constant NRU& U [[buffer(0)]], device const float* u [[buffer(1)]], device const float* prim [[buffer(2)]],
                      device const float* mat [[buffer(3)]], device float* r [[buffer(4)]], device const float4* map [[buffer(5)]],
                      uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N, p = int(gid); if (p >= N) return;
    const int ix = p % n, iy = (p / n) % n, iz = p / (n * n);
    const int I[3] = { ix, iy, iz }, st[3] = { 1, n, n * n };
    if (ix < 3 || iy < 3 || iz < 3 || ix >= n - 3 || iy >= n - 3 || iz >= n - 3 || u[ALP * N + p] < U.alphaExc || prim[p] <= 2.f * U.rhoAtm
        && prim[p + 1] <= 2.f * U.rhoAtm && prim[p - 1] <= 2.f * U.rhoAtm && prim[p + n] <= 2.f * U.rhoAtm && prim[p - n] <= 2.f * U.rhoAtm
        && prim[p + n * n] <= 2.f * U.rhoAtm && prim[p - n * n] <= 2.f * U.rhoAtm) {
        for (int v = 0; v < NP; v++) r[(HD + v) * N + p] = 0.f;
        return;
    }
    float acc[NP]; for (int v = 0; v < NP; v++) acc[v] = 0.f;
    float iJ[3];
    for (int a = 0; a < 3; a++) {
        iJ[a] = map[a * n + I[a]].y;
        float Fp[NP], Fm[NP];
        faceFlux(U, u, prim, p, st[a], a, Fp);
        faceFlux(U, u, prim, p - st[a], st[a], a, Fm);
        for (int v = 0; v < NP; v++) acc[v] -= (Fp[v] - Fm[v]) * iJ[a];
    }
    // sources: √γ (−E ∂_jα + S_k ∂_jβ^k + ½ α S^ik ∂_jγ_ik)  and  √γ (α S^ij K_ij − S^j ∂_jα)
    float chi = max(u[CHI * N + p], U.chiFloor), alpha = u[ALP * N + p], K = u[KK * N + p], sg = pow(chi, -1.5f);
    float gt[6], gtu[6], At[6];
    for (int q = 0; q < 6; q++) { gt[q] = u[(GT + q) * N + p]; At[q] = u[(AT + q) * N + p]; }
    inv3(gt, gtu);
    float E = mat[p], Sl[3], Sll[6];
    for (int i = 0; i < 3; i++) Sl[i] = mat[(1 + i) * N + p];
    for (int q = 0; q < 6; q++) Sll[q] = mat[(4 + q) * N + p];
    float gu[6]; for (int q = 0; q < 6; q++) gu[q] = chi * gtu[q];
    float Su[3], Suu[6];
    for (int i = 0; i < 3; i++) { float s = 0.f; for (int j = 0; j < 3; j++) s += gu[SYM[i][j]] * Sl[j]; Su[i] = s; }
    for (int q = 0; q < 6; q++) {
        int i = PA[q], j = PB[q]; float s = 0.f;
        for (int k = 0; k < 3; k++) for (int l = 0; l < 3; l++) s += gu[SYM[i][k]] * gu[SYM[j][l]] * Sll[SYM[k][l]];
        Suu[q] = s;
    }
    Gd G; G.p = p; for (int a = 0; a < 3; a++) { G.st[a] = st[a]; G.iJ[a] = iJ[a]; G.c2[a] = 0.f; G.J[a] = 0.f; }
    float da[3], dchi[3];
    for (int j = 0; j < 3; j++) { da[j] = d1(u + ALP * N, G, j); dchi[j] = d1(u + CHI * N, G, j); }
    for (int j = 0; j < 3; j++) {
        float s = -E * da[j];
        for (int k = 0; k < 3; k++) s += Sl[k] * d1(u + (BET + k) * N, G, j);
        float t = 0.f;
        for (int q = 0; q < 6; q++) {
            float dg = (d1(u + (GT + q) * N, G, j) - gt[q] * dchi[j] / chi) / chi;   // ∂_j γ_ik
            t += (PA[q] == PB[q] ? 1.f : 2.f) * Suu[q] * dg;
        }
        acc[1 + j] += sg * (s + .5f * alpha * t);
    }
    float SK = 0.f, Sda = 0.f;
    for (int q = 0; q < 6; q++) SK += (PA[q] == PB[q] ? 1.f : 2.f) * Suu[q] * (At[q] + gt[q] * K / 3.f) / chi;
    for (int j = 0; j < 3; j++) Sda += Su[j] * da[j];
    acc[4] += sg * (alpha * SK - Sda);
    for (int v = 0; v < NP; v++) r[(HD + v) * N + p] = acc[v];
}

/// Downsampled lapse, shift and physical spatial metric for storage: 10 values per node, every `stride` nodes.
kernel void snapshot(constant NRU& U [[buffer(0)]], device const float* u [[buffer(1)]], device half* out [[buffer(2)]],
                     constant int& ns [[buffer(3)]], uint gid [[thread_position_in_grid]]) {
    const int n = U.n, N = U.N, s = int(U.stride); if (int(gid) >= ns * ns * ns) return;
    int a = int(gid) % ns, b = (int(gid) / ns) % ns, c = int(gid) / (ns * ns);
    int p = ((c * s) * n + b * s) * n + a * s;
    float chi = max(u[CHI * N + p], 1e-4f);
    device half* o = out + gid * 10;
    o[0] = half(u[ALP * N + p]);
    for (int i = 0; i < 3; i++) o[1 + i] = half(u[(BET + i) * N + p]);
    for (int q = 0; q < 6; q++) o[4 + q] = half(clamp(u[(GT + q) * N + p] / chi, -60000.f, 60000.f));
}
