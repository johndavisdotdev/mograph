# Initial data that satisfies Einstein's constraint equations, in the conformal transverse-traceless (York) approach
# on a conformally flat slice: γ_ij = ψ⁴ δ_ij, K = 0, A^ij = ψ⁻¹⁰ Ā^ij.
#
#   momentum constraint  ∂_j Ā^ij = 8π S̃^i              (S̃^i = ψ¹⁰ S^i)
#   Hamiltonian          ∇²ψ + ⅛ ψ⁻⁷ Ā_ij Ā^ij + 2π ψ⁻³ ρ̃ = 0    (ρ̃ = ψ⁸ E: this scaling makes the solution unique)
#
# Black holes are punctures (Brandt–Brügmann): ψ = 1 + Σ m/2r + u with u regular, and Bowen–York extrinsic curvature
# for each hole's momentum P and spin S, which solves the momentum constraint in closed form. Moving stars get theirs
# from the vector Laplacian, Ā^ij = (LW)^ij, with W = V − ¼∇U, ∇²V = 8πS̃, ∇²U = ∂_iV^i. The equations are solved by
# multigrid on a uniform box around the bodies (on the CPU, in double precision); beyond it the fields take their
# asymptotic forms.

dot3(a, b) = a[1] * b[1] + a[2] * b[2] + a[3] * b[3]
norm3(a) = sqrt(dot3(a, a))
cross3(a, b) = (a[2] * b[3] - a[3] * b[2], a[3] * b[1] - a[1] * b[3], a[1] * b[2] - a[2] * b[1])
unit3(a) = (n = norm3(a); n > 0 ? a ./ n : a)
const ZERO3 = (0.0, 0.0, 0.0)
const SIX = ((1, 1), (1, 2), (1, 3), (2, 2), (2, 3), (3, 3))          # xx xy xz yy yz zz

struct Puncture
    x::V3; mass::Float64; p::V3; s::V3
end
struct StarData
    x::V3; radius::Float64; mass::Float64; v::V3; tag::Int; gamma::Float64
end

"Cancellation: a function that throws if the solve was cancelled (`nothing`: never)."
checkpoint(ct) = ct === nothing ? nothing : ct()

mutable struct InitialData
    u::Vector{Float64}                  # ψ − ψ_punctures on the box
    abar::Vector{Vector{Float64}}       # stars' Ā^ij (6) on the box, or empty
    nb::Int; hb::Float64; lo::V3; center::V3
    monopole::Float64                   # u ≈ C / r outside the box
    starp::V3                           # the stars' total conformal momentum
    holes::Vector{Puncture}; stars::Vector{StarData}
    m::Vector{Float64}                  # the punctures' mass parameters (bare masses)
end

idx(id::InitialData, i, j, k) = (k * id.nb + j) * id.nb + i + 1          # i, j, k 0-based
boxnode(id::InitialData, i, j, k) = id.lo .+ (i, j, k) .* id.hb

function psi0(id::InitialData, x)
    s = 1.0
    for (h, m) in zip(id.holes, id.m)
        s += m / (2 * max(norm3(x .- h.x), 1e-9))
    end
    s
end
"∇ of `psi0` (analytic: it is singular at the punctures)."
function gradpsi0(id::InitialData, x)
    s = ZERO3
    for (h, m) in zip(id.holes, id.m)
        d = x .- h.x; r = max(norm3(d), 1e-9); s = s .- d .* (m / (2 * r^3))
    end
    s
end

"Add the Bowen–York Ā^ij of momentum P and spin S at offset d to A (a 6-tuple: xx xy xz yy yz zz)."
function addby(A::NTuple{6,Float64}, d, P, S)
    r = max(norm3(d), 1e-9); nv = d ./ r; pn = dot3(P, nv)
    c1 = 1.5 / (r * r); c2 = 3 / (r * r * r); nxs = cross3(S, nv)        # ε^ikl S_k n_l
    ntuple(6) do q
        i, j = SIX[q]
        A[q] + c1 * (P[i] * nv[j] + P[j] * nv[i] - ((i == j) - nv[i] * nv[j]) * pn) + c2 * (nxs[i] * nv[j] + nxs[j] * nv[i])
    end
end
const ZERO6 = (0.0, 0.0, 0.0, 0.0, 0.0, 0.0)
"Bowen–York Ā^ij of every hole at x."
holeabar(id::InitialData, x) = foldl((A, h) -> addby(A, x .- h.x, h.p, h.s), id.holes; init = ZERO6)
square6(A) = A[1]^2 + A[4]^2 + A[6]^2 + 2 * (A[2]^2 + A[3]^2 + A[5]^2)

"A uniform ball with its edge smoothed over about a grid cell."
starprofile(r, R, h) = 0.5 * (1 - tanh((r - R) / max(0.75 * h, 1e-9)))

"ρ̃ (conformal energy density) and S̃^i of the stars at x, given a guess of ψ there."
function starrho(id::InitialData, x, psiguess)
    rho = 0.0; st = ZERO3
    for s in id.stars
        w = starprofile(norm3(x .- s.x), s.radius, id.hb)
        w <= 0 && continue
        e0 = 3 * s.mass / (4π * s.radius^3)
        r = w * e0; rho += r
        w2 = 1 / max(1 - dot3(s.v, s.v), 1e-6)
        st = st .+ s.v .* (psiguess^-2 * r * w2)
    end
    rho, st
end
function psiguess(id::InitialData, x)
    p = psi0(id, x)
    for s in id.stars
        p += s.mass / (2 * max(norm3(x .- s.x), s.radius))
    end
    p
end
starcentre(id::InitialData) = foldl((a, s) -> a .+ s.x .* s.mass, id.stars; init = ZERO3) ./ max(sum(s -> s.mass, id.stars; init = 0.0), 1e-12)

function setboundary!(id::InitialData, f, value)
    n = id.nb
    for k in 0:n-1, j in 0:n-1, i in 0:n-1
        (i == 0 || j == 0 || k == 0 || i == n - 1 || j == n - 1 || k == n - 1) && (f[idx(id, i, j, k)] = value(boxnode(id, i, j, k)))
    end
end

function solvemomentum!(id::InitialData, ct)
    all(s -> norm3(s.v) < 1e-9, id.stars) && return
    n = id.nb; N = n^3; hb = id.hb
    sx = [zeros(N) for _ in 1:3]
    Threads.@threads for k in 0:n-1
        for j in 0:n-1, i in 0:n-1
            x = boxnode(id, i, j, k); _, st = starrho(id, x, psiguess(id, x)); p = idx(id, i, j, k)
            sx[1][p] = st[1]; sx[2][p] = st[2]; sx[3][p] = st[3]
        end
    end
    dv = hb^3
    id.starp = (foldl(+, sx[1]) * dv, foldl(+, sx[2]) * dv, foldl(+, sx[3]) * dv)
    cm = starcentre(id)
    V = [zeros(N) for _ in 1:3]
    for a in 1:3
        f = 8π .* sx[a]
        setboundary!(id, V[a], x -> -2 * id.starp[a] / max(norm3(x .- cm), 1e-9))
        multigrid!(V[a], f, nothing, n, hb, 1e-9, ct)
    end
    div = zeros(N); nn = n * n
    Threads.@threads for k in 1:n-2
        for j in 1:n-2, i in 1:n-2
            p = idx(id, i, j, k)
            div[p] = (V[1][p+1] - V[1][p-1] + V[2][p+n] - V[2][p-n] + V[3][p+nn] - V[3][p-nn]) / (2hb)
        end
    end
    uf = zeros(N)
    setboundary!(id, uf, x -> -dot3(id.starp, unit3(x .- cm)))
    multigrid!(uf, div, nothing, n, hb, 1e-9, ct)
    # W = V − ¼∇U, Ā^ij = ∂_iW_j + ∂_jW_i − ⅔ δ_ij ∂_kW^k
    strides = (1, n, nn)
    W = [zeros(N) for _ in 1:3]
    for a in 1:3
        st = strides[a]
        Threads.@threads for k in 1:n-2
            for j in 1:n-2, i in 1:n-2
                p = idx(id, i, j, k); W[a][p] = V[a][p] - 0.25 * (uf[p+st] - uf[p-st]) / (2hb)
            end
        end
    end
    id.abar = [zeros(N) for _ in 1:6]
    Threads.@threads for k in 2:n-3
        for j in 2:n-3, i in 2:n-3
            p = idx(id, i, j, k)
            D(comp, axis) = (W[comp][p+strides[axis]] - W[comp][p-strides[axis]]) / (2hb)
            dv2 = D(1, 1) + D(2, 2) + D(3, 3)
            for q in 1:6
                a, b = SIX[q]; id.abar[q][p] = D(b, a) + D(a, b) - (a == b ? 2.0 / 3 * dv2 : 0.0)
            end
        end
    end
end

function solvehamiltonian!(id::InitialData, ct, iterations)
    n = id.nb; N = n^3; hb = id.hb; nn = n * n; U = id.u
    aa = zeros(N); rt = zeros(N); p0 = zeros(N)
    Threads.@threads for k in 0:n-1
        for j in 0:n-1, i in 0:n-1
            p = idx(id, i, j, k); x = boxnode(id, i, j, k)
            A = holeabar(id, x)
            length(id.abar) == 6 && (A = ntuple(q -> A[q] + id.abar[q][p], 6))
            aa[p] = square6(A); p0[p] = psi0(id, x); rt[p] = starrho(id, x, 1.0)[1]
        end
    end
    res = zeros(N); c = zeros(N); du = zeros(N); dv = hb^3
    for _ in 1:iterations
        checkpoint(ct)
        # monopole: u ≈ C/r with 4πC = ∫ (2π ψ⁻³ ρ̃ + ⅛ ψ⁻⁷ ĀĀ)
        src = 0.0
        for p in 1:N
            ps = p0[p] + U[p]; src += 2π * ps^-3 * rt[p] + 0.125 * ps^-7 * aa[p]
        end
        id.monopole = src * dv / (4π); C = id.monopole
        setboundary!(id, U, x -> C / max(norm3(x .- id.center), 1e-9))
        Threads.@threads for k in 1:n-2
            for j in 1:n-2, i in 1:n-2
                p = idx(id, i, j, k); ps = max(p0[p] + U[p], 1e-6)
                lap = (U[p+1] + U[p-1] + U[p+n] + U[p-n] + U[p+nn] + U[p-nn] - 6 * U[p]) / (hb * hb)
                res[p] = -(lap + 2π * ps^-3 * rt[p] + 0.125 * ps^-7 * aa[p])
                c[p] = 6π * ps^-4 * rt[p] + 0.875 * ps^-8 * aa[p]
            end
        end
        fill!(du, 0.0)
        multigrid!(du, res, c, n, hb, 1e-10, ct; maxcycles = 6)
        change = 0.0
        for p in 1:N
            U[p] += du[p]; change = max(change, abs(du[p]))
        end
        change < 1e-8 && break
    end
end

"""
Solve the constraints for these punctures and stars on a box of half-width `halfwidth` about `center`, with spacing no
more than 1.25 × `htarget` (to a limit of 257 nodes a side).
"""
function solveinitialdata(holes, stars, center, halfwidth, htarget; ct = nothing)
    nb = 65
    while nb < 257 && 2 * halfwidth / (nb - 1) > 1.25 * htarget
        nb = 2nb - 1
    end
    hb = 2 * halfwidth / (nb - 1)
    lo = center .- halfwidth .+ (0.31, 0.17, 0.23) .* hb          # keep nodes off the punctures
    id = InitialData(Float64[], Vector{Float64}[], nb, hb, lo, Float64.(Tuple(center)), 0.0, ZERO3, collect(Puncture, holes), collect(StarData, stars), [h.mass for h in holes])
    solvemomentum!(id, ct)
    id.u = zeros(nb^3)
    for pass in 0:2
        solvehamiltonian!(id, ct, pass == 0 ? 10 : 5)
        isempty(id.holes) && break
        # tune the bare masses so each hole's ADM mass is the one asked for: M_i = m_i (1 + u_i + Σ_j m_j / 2d_ij)
        mnew = map(eachindex(id.holes)) do i
            s = 1 + sampleu(id, id.holes[i].x)
            for j in eachindex(id.holes)
                j != i && (s += id.m[j] / (2 * norm3(id.holes[i].x .- id.holes[j].x)))
            end
            id.holes[i].mass / s
        end
        id.m = mnew
    end
    id
end

"Trilinear value of a box field at x, and whether x is inside the box."
function sample(id::InitialData, f, x)
    q = (x .- id.lo) .* (1 / id.hb); nb = id.nb          # times 1/h, as the C# solver has it (the last bit decides at a cell's face)
    inside = all(q .>= 0) && all(q .<= nb - 1)
    (!inside || isempty(f)) && return 0.0, inside
    i = min(trunc(Int, q[1]), nb - 2); j = min(trunc(Int, q[2]), nb - 2); k = min(trunc(Int, q[3]), nb - 2)
    tx = q[1] - i; ty = q[2] - j; tz = q[3] - k
    L(a, b, c) = f[idx(id, i + a, j + b, k + c)]
    c00 = L(0, 0, 0) * (1 - tx) + L(1, 0, 0) * tx; c10 = L(0, 1, 0) * (1 - tx) + L(1, 1, 0) * tx
    c01 = L(0, 0, 1) * (1 - tx) + L(1, 0, 1) * tx; c11 = L(0, 1, 1) * (1 - tx) + L(1, 1, 1) * tx
    (c00 * (1 - ty) + c10 * ty) * (1 - tz) + (c01 * (1 - ty) + c11 * ty) * tz, true
end
"u (the regular part of ψ) at x: trilinear on the box, C/r outside it."
function sampleu(id::InitialData, x)
    v, inside = sample(id, id.u, x)
    inside ? v : id.monopole / max(norm3(x .- id.center), 1e-9)
end
"""
Total Ā^ij at x: the holes' Bowen–York terms and the stars' solved part (Bowen–York of their total momentum outside the
box).
"""
function totalabar(id::InitialData, x)
    A = holeabar(id, x)
    length(id.abar) == 6 || return A
    _, inside = sample(id, id.abar[1], x)
    inside ? ntuple(q -> A[q] + sample(id, id.abar[q], x)[1], 6) : addby(A, x .- starcentre(id), id.starp, ZERO3)
end
"Ā_ij Ā^ij (flat metric) of holes and stars together at x."
abarsquared(id::InitialData, x) = square6(totalabar(id, x))

"""
The star pressure needed for hydrostatic balance: Schwarzschild's interior solution for a ball of uniform energy
density E0, mass M, radius R (compactness 2M/R < 8/9; beyond that no pressure can hold it up). Returns the pressure and
whether the star collapses.
"""
function tovpressure(r, R, M, E0)
    C = 2M / R; collapses = C >= 8 / 9
    C = min(C, 0.87); x = min(r / R, 1.0)
    a = sqrt(1 - C * x * x); b = sqrt(1 - C)
    max(E0 * (a - b) / (3b - a), 0.0), collapses
end

# ── multigrid V-cycles for ∇²u − c u = f on a uniform cube with fixed (Dirichlet) boundary values ──────────────────────
function mgresidual!(r, u, f, c, n, h)
    ih2 = 1 / (h * h); nn = n * n
    Threads.@threads for k in 1:n-2
        for j in 1:n-2
            p = (k * n + j) * n + 2
            for _ in 1:n-2
                r[p] = f[p] - ((u[p+1] + u[p-1] + u[p+n] + u[p-n] + u[p+nn] + u[p-nn] - 6 * u[p]) * ih2 - c[p] * u[p]); p += 1
            end
        end
    end
    r
end
mgresidualnorm(u, f, c, n, h) = maximum(abs, mgresidual!(zeros(length(u)), u, f, c, n, h))
"Red–black Gauss–Seidel sweeps (each colour reads only the other: the result does not depend on the threads)."
function mgsmooth!(u, f, c, n, h, sweeps)
    h2 = h * h; nn = n * n
    for _ in 1:sweeps, col in 0:1
        Threads.@threads for k in 1:n-2
            for j in 1:n-2
                i0 = 1 + ((j + k + col + 1) & 1); p = (k * n + j) * n + i0 + 1
                for _ in i0:2:n-2
                    u[p] = (u[p+1] + u[p-1] + u[p+n] + u[p-n] + u[p+nn] + u[p-nn] - h2 * f[p]) / (6 + h2 * c[p]); p += 2
                end
            end
        end
    end
end
function vcycle!(u, f, c, n, h)
    n <= 5 && return mgsmooth!(u, f, c, n, h, 40)
    mgsmooth!(u, f, c, n, h, 3)
    r = mgresidual!(zeros(length(u)), u, f, c, n, h)
    nc = (n - 1) ÷ 2 + 1; ncc = nc * nc; nn = n * n
    rc = zeros(nc * ncc); cc = zeros(nc * ncc); ec = zeros(nc * ncc)
    Threads.@threads for K in 1:nc-2
        for J in 1:nc-2, I in 1:nc-2
            p = (2K * n + 2J) * n + 2I + 1; s = 0.0; w = 0.0
            for dz in -1:1, dy in -1:1, dx in -1:1
                wt = (dx == 0 ? 2 : 1) * (dy == 0 ? 2 : 1) * (dz == 0 ? 2 : 1)
                s += wt * r[p+dx+dy*n+dz*nn]; w += wt
            end
            q = (K * nc + J) * nc + I + 1
            rc[q] = s / w; cc[q] = c[p]
        end
    end
    vcycle!(ec, rc, cc, nc, 2h)
    Threads.@threads for k in 1:n-2
        for j in 1:n-2, i in 1:n-2
            I = i ÷ 2; J = j ÷ 2; K = k ÷ 2
            fx = (i & 1) * 0.5; fy = (j & 1) * 0.5; fz = (k & 1) * 0.5
            I1 = min(I + 1, nc - 1); J1 = min(J + 1, nc - 1); K1 = min(K + 1, nc - 1)
            E(a, b, d) = ec[(d*nc+b)*nc+a+1]
            v = ((E(I, J, K) * (1 - fx) + E(I1, J, K) * fx) * (1 - fy) + (E(I, J1, K) * (1 - fx) + E(I1, J1, K) * fx) * fy) * (1 - fz) +
                ((E(I, J, K1) * (1 - fx) + E(I1, J, K1) * fx) * (1 - fy) + (E(I, J1, K1) * (1 - fx) + E(I1, J1, K1) * fx) * fy) * fz
            u[(k*n+j)*n+i+1] += v
        end
    end
    mgsmooth!(u, f, c, n, h, 3)
end
function multigrid!(u, f, c, n, h, tol, ct; maxcycles = 30)
    cc = c === nothing ? zeros(length(u)) : c
    r0 = mgresidualnorm(u, f, cc, n, h)
    for _ in 1:maxcycles
        checkpoint(ct)
        vcycle!(u, f, cc, n, h)
        r = mgresidualnorm(u, f, cc, n, h)
        (r < tol || r < 1e-7 * r0) && break
    end
    u
end
