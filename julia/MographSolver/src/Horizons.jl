# Apparent horizons: closed surfaces r = h(θ, ϕ) about a centre on which outgoing light neither spreads nor converges,
# Θ = D_i s^i + K_ij s^i s^j − K = 0 (s: the outward unit normal). h is a sum of real spherical harmonics to l = 6; the
# search is Gundlach's flow in harmonic space, h_lm ← h_lm − A (ρΘ)_lm / (1 + B l(l+1)). The slice is given by a
# sampler returning γ_ij (xx xy xz yy yz zz) and K_ij at a point (12 numbers), or nothing where it has no data.

"""
An apparent horizon: where it is, its area, the mass and spin of the Kerr hole with that area and that shape (polar
over equatorial circumference), and its harmonic coefficients (to start the next search from).
"""
struct Horizon
    centre::V3; area::Float64; mass::Float64; spin::Float64; meanradius::Float64; polartoequator::Float64
    shape::Vector{Float64}
end

const HZ_LMAX = 6
const HZ_NCOEF = (HZ_LMAX + 1)^2
const HZ_NTHETA = 14
const HZ_NPHI = 28
const SYM3 = ((1, 2, 3), (2, 4, 5), (3, 5, 6))          # where (a, b) is among xx xy xz yy yz zz

"Gauss–Legendre nodes and weights in cos θ."
function gausslegendre(n)
    mu = zeros(n); wt = zeros(n)
    for i in 0:n-1
        x = cos(pi * (i + 0.75) / (n + 0.5)); dp = 1.0
        for _ in 1:50
            p0 = 1.0; p1 = x
            for l in 2:n
                p2 = ((2l - 1) * x * p1 - (l - 1) * p0) / l; p0 = p1; p1 = p2
            end
            dp = n * (x * p1 - p0) / (x * x - 1)
            dx = p1 / dp; x -= dx
            abs(dx) < 1e-15 && break
        end
        mu[i+1] = x; wt[i+1] = 2 / ((1 - x * x) * dp * dp)
    end
    mu, wt
end
const HZ_MU, HZ_WT = gausslegendre(HZ_NTHETA)

"The real orthonormal spherical harmonics at unit vector n, into y (index l² + l + m, from 0)."
function harmonics!(y, nx, ny, nz)
    rho = sqrt(nx * nx + ny * ny); c1 = rho > 1e-14 ? nx / rho : 1.0; s1 = rho > 1e-14 ? ny / rho : 0.0
    z = clamp(nz, -1.0, 1.0); st = sqrt(max(0.0, 1 - z * z))
    cm = 1.0; sm = 0.0; pmm = 1.0
    for m in 0:HZ_LMAX
        if m > 0
            cm, sm = cm * c1 - sm * s1, sm * c1 + cm * s1
            pmm *= -(2m - 1) * st
        end
        pa = pmm; pb = 0.0
        for l in m:HZ_LMAX
            p = l == m ? pmm : l == m + 1 ? z * (2m + 1) * pmm : ((2l - 1) * z * pa - (l + m - 1) * pb) / (l - m)
            pb = pa; pa = p
            f = (2l + 1) / (4pi)
            for k in l-m+1:l+m
                f /= k
            end
            nrm = sqrt(f)
            if m == 0
                y[l*l+l+1] = nrm * p
            else
                y[l*l+l+m+1] = sqrt(2) * nrm * p * cm; y[l*l+l-m+1] = sqrt(2) * nrm * p * sm
            end
        end
    end
    y
end

function hzradius(c, nx, ny, nz)
    y = harmonics!(MVector49(), nx, ny, nz)
    h = 0.0
    for k in 1:HZ_NCOEF
        h += c[k] * y[k]
    end
    h
end
# a small fixed buffer without a dependency: a mutable struct of a tuple would cost more than this array does
MVector49() = Vector{Float64}(undef, HZ_NCOEF)

"The slice's 12 numbers at x, turned into the frame (ex, ey, ez); nothing where there are none or they are not finite."
function hzlocal(sample, x, ex, ey, ez)
    w = sample(x)
    w === nothing && return nothing
    all(isfinite, w) || return nothing
    ex[1] == 1 && ey[2] == 1 && ez[3] == 1 && return w
    e = (ex, ey, ez)
    ntuple(12) do q
        part = (q - 1) ÷ 6; s = (q - 1) % 6 + 1
        a, b = s == 1 ? (1, 1) : s == 2 ? (1, 2) : s == 3 ? (1, 3) : s == 4 ? (2, 2) : s == 5 ? (2, 3) : (3, 3)
        v = 0.0
        for i in 1:3, j in 1:3
            v += e[a][i] * e[b][j] * w[part*6+SYM3[i][j]]
        end
        v
    end
end

function inverse6(g)
    c0 = g[4] * g[6] - g[5] * g[5]; c1 = g[3] * g[5] - g[2] * g[6]; c2 = g[2] * g[5] - g[3] * g[4]
    id = 1 / (g[1] * c0 + g[2] * c1 + g[3] * c2)
    (c0 * id, c1 * id, c2 * id, (g[1] * g[6] - g[3] * g[3]) * id, (g[2] * g[3] - g[1] * g[5]) * id, (g[1] * g[4] - g[2] * g[2]) * id)
end

axis3(a) = a == 1 ? (1.0, 0.0, 0.0) : a == 2 ? (0.0, 1.0, 0.0) : (0.0, 0.0, 1.0)

"""
    findhorizon(sample, centre, guessradius, axis, spacing; tolerance, start, maxiterations, prepare)

`centre`: a point inside the surface. `guessradius`: a coordinate radius to start from (outside the horizon is safest:
the flow shrinks onto the outermost surface). `axis`: the spin axis (for the polar and equatorial circumferences).
`spacing`: the step for the metric's derivatives (the grid spacing, for grid data). `start`: a previous surface to
start from instead of a sphere. `prepare`: called on the caller's task, before each threaded pass, with every point
that pass will sample (so a sampler that reads the device on first use can read it there, not on the pass's threads).

The equator and the poles are taken about the centre, so a surface found about an off-centre point is found again about
its own middle before it is measured.
"""
function findhorizon(sample, centre, guessradius, axis, spacing; tolerance = 1e-7, start = nothing, maxiterations = 400, prepare = nothing)
    h = hzsearch(sample, centre, guessradius, axis, spacing, tolerance, start, maxiterations, prepare)
    pass = 0
    while pass < 3 && h !== nothing && norm3(h.centre .- centre) > 1e-3 * h.meanradius
        centre = h.centre
        h = hzsearch(sample, centre, h.meanradius * 1.05, axis, spacing, tolerance, nothing, maxiterations, prepare)
        pass += 1
    end
    h
end

"The surface's height along quadrature direction p."
function hzheight(cf, yq, p)
    h = 0.0
    for k in 1:HZ_NCOEF
        h += cf[k] * yq[k, p]
    end
    h
end

function hzsearch(sample, centre, guessradius, axis, spacing, tolerance, start, maxiterations, prepare = nothing)
    ez = norm3(axis) > 0 ? unit3(axis) : (0.0, 0.0, 1.0)
    ex = unit3(abs(ez[3]) < 0.9 ? cross3((0.0, 0.0, 1.0), ez) : cross3((1.0, 0.0, 0.0), ez)); ey = cross3(ez, ex)
    world(d) = ex .* d[1] .+ ey .* d[2] .+ ez .* d[3]
    c = zeros(HZ_NCOEF)
    if start !== nothing && length(start.shape) == HZ_NCOEF
        c .= start.shape
    else
        c[1] = guessradius * sqrt(4pi)
    end
    np = HZ_NTHETA * HZ_NPHI
    dir = Vector{V3}(undef, np); wq = zeros(np); yq = Matrix{Float64}(undef, HZ_NCOEF, np)
    for i in 0:HZ_NTHETA-1, j in 0:HZ_NPHI-1
        p = i * HZ_NPHI + j + 1; mu = HZ_MU[i+1]; st = sqrt(1 - mu * mu); ph = 2pi * (j + 0.5) / HZ_NPHI
        dir[p] = (st * cos(ph), st * sin(ph), mu); wq[p] = HZ_WT[i+1] * 2pi / HZ_NPHI
        harmonics!(view(yq, :, p), dir[p]...)
    end
    # r − h, at offset d from the centre (in the surface's frame)
    F(cf, d) = (r = norm3(d); r - hzradius(cf, d[1] / r, d[2] / r, d[3] / r))
    rt = zeros(np); ok = Threads.Atomic{Bool}(true); done = false
    A = 1.0 / (HZ_LMAX * (HZ_LMAX + 1)) + 0.5; B = 0.5
    it = 0
    while it < maxiterations && !done
        cf = c
        if prepare !== nothing
            # every point this pass samples, handed over first, on this task: `sample` may fetch from the device on
            # first use, which is not safe on the threads below
            pts = V3[]
            for p in 1:np
                h = hzheight(cf, yq, p)
                h > 0 || continue
                x = centre .+ world(dir[p] .* h)
                push!(pts, x)
                for k in 1:3
                    o = world(axis3(k)) .* spacing
                    push!(pts, x .+ o, x .- o)
                end
            end
            prepare(pts)
        end
        Threads.@threads for p in 1:np
            n = dir[p]
            h = hzheight(cf, yq, p)
            if !(h > 0)
                ok[] = false; continue
            end
            d = n .* h                                      # in the surface's frame
            # F's first and second derivatives in the frame's Cartesian axes
            e = 1e-3 * h
            f0 = F(cf, d)
            fp = ntuple(a -> F(cf, d .+ axis3(a) .* e), 3); fm = ntuple(a -> F(cf, d .- axis3(a) .* e), 3)
            m = ntuple(a -> (fp[a] - fm[a]) / (2e), 3)
            cross(a, b) = (F(cf, d .+ axis3(a) .* e .+ axis3(b) .* e) - F(cf, d .+ axis3(a) .* e .- axis3(b) .* e) - F(cf, d .- axis3(a) .* e .+ axis3(b) .* e) + F(cf, d .- axis3(a) .* e .- axis3(b) .* e)) / (4 * e * e)
            diag(a) = (fp[a] - 2 * f0 + fm[a]) / (e * e)
            Fij = (diag(1), cross(1, 2), cross(1, 3), diag(2), cross(2, 3), diag(3))
            # the slice there, in the frame's axes
            x = centre .+ world(d)
            g = hzlocal(sample, x, ex, ey, ez)
            if g === nothing
                ok[] = false; continue
            end
            dg = zeros(18); bad = false
            for k in 1:3
                o = world(axis3(k)) .* spacing
                gp = hzlocal(sample, x .+ o, ex, ey, ez); gm = hzlocal(sample, x .- o, ex, ey, ez)
                if gp === nothing || gm === nothing
                    bad = true; break
                end
                for q in 1:6
                    dg[(k-1)*6+q] = (gp[q] - gm[q]) / (2 * spacing)
                end
            end
            if bad
                ok[] = false; continue
            end
            gu = inverse6(g)
            u2 = 0.0
            for a in 1:3, b in 1:3
                u2 += gu[SYM3[a][b]] * m[a] * m[b]
            end
            if !(u2 > 0)                                    # the metric is not positive definite here: broken data
                ok[] = false; continue
            end
            u = sqrt(u2)
            s = ntuple(a -> (gu[SYM3[a][1]] * m[1] + gu[SYM3[a][2]] * m[2] + gu[SYM3[a][3]] * m[3]) / u, 3)
            theta = 0.0; flat = 0.0; trK = 0.0; Kss = 0.0
            for a in 1:3, b in 1:3
                conn = 0.0                                  # Γ^k_ab ∂_k F
                for k in 1:3
                    gam = 0.0
                    for l in 1:3
                        gam += 0.5 * gu[SYM3[k][l]] * (dg[(a-1)*6+SYM3[l][b]] + dg[(b-1)*6+SYM3[l][a]] - dg[(l-1)*6+SYM3[a][b]])
                    end
                    conn += gam * m[k]
                end
                proj = gu[SYM3[a][b]] - s[a] * s[b]
                theta += proj * (Fij[SYM3[a][b]] - conn) / u
                flat += proj * ((a == b ? 1 : 0) - n[a] * n[b])
                trK += gu[SYM3[a][b]] * g[6+SYM3[a][b]]; Kss += g[6+SYM3[a][b]] * s[a] * s[b]
            end
            theta += Kss - trK
            rt[p] = 2 * h * h * u / flat * theta
        end
        ok[] || return nothing
        change = 0.0
        cn = copy(c)
        for k in 1:HZ_NCOEF
            proj = 0.0
            for p in 1:np
                proj += wq[p] * yq[k, p] * rt[p]
            end
            l = isqrt(k - 1)
            dc = A / (1 + B * l * (l + 1)) * proj
            cn[k] -= dc; change += dc * dc
        end
        c = cn
        mean = c[1] / sqrt(4pi)
        (!isfinite(mean) || mean < 0.05 * guessradius || mean > 6 * guessradius) && return nothing
        done = sqrt(change) < tolerance * abs(c[1])
        it += 1
    end
    done || return nothing
    hzmeasure(sample, centre, c, ex, ey, ez)
end

function hzmeasure(sample, centre, c, ex, ey, ez)
    function at(th, ph)
        st = sin(th); n = (st * cos(ph), st * sin(ph), cos(th))
        n .* hzradius(c, n...)
    end
    dot6(g, a, b) = g[1] * a[1] * b[1] + g[4] * a[2] * b[2] + g[6] * a[3] * b[3] + g[2] * (a[1] * b[2] + a[2] * b[1]) + g[3] * (a[1] * b[3] + a[3] * b[1]) + g[5] * (a[2] * b[3] + a[3] * b[2])
    G(d) = hzlocal(sample, centre .+ ex .* d[1] .+ ey .* d[2] .+ ez .* d[3], ex, ey, ez)
    e = 1e-4
    # area, and the centroid of the surface (by area)
    area = 0.0; cen = ZERO3
    for i in 0:HZ_NTHETA-1, j in 0:HZ_NPHI-1
        th = acos(HZ_MU[i+1]); ph = 2pi * (j + 0.5) / HZ_NPHI
        d = at(th, ph); g = G(d)
        g === nothing && return nothing
        et = (at(th + e, ph) .- at(th - e, ph)) .* (1 / (2e)); ep = (at(th, ph + e) .- at(th, ph - e)) .* (1 / (2e))
        qtt = dot6(g, et, et); qpp = dot6(g, ep, ep); qtp = dot6(g, et, ep)
        dA = sqrt(max(qtt * qpp - qtp * qtp, 0.0)) / sin(th) * HZ_WT[i+1] * 2pi / HZ_NPHI
        area += dA; cen = cen .+ d .* dA
    end
    cen = cen .* (1 / area)
    # circumferences: the equator, and the two great circles through the poles
    nc = 256; ce = 0.0; cp = 0.0
    for j in 0:nc-1
        ph = 2pi * (j + 0.5) / nc
        d = at(pi / 2, ph); g = G(d)
        g === nothing && return nothing
        ep = (at(pi / 2, ph + e) .- at(pi / 2, ph - e)) .* (1 / (2e))
        ce += sqrt(dot6(g, ep, ep)) * 2pi / nc
        for mer in 0:3
            th = pi * (j + 0.5) / nc; pm = mer * pi / 2
            dm = at(th, pm); gm = G(dm)
            gm === nothing && return nothing
            et = (at(th + e, pm) .- at(th - e, pm)) .* (1 / (2e))
            cp += sqrt(dot6(gm, et, et)) * pi / nc / 2          # four half circles = two great circles; their mean
        end
    end
    ratio = cp / ce
    chi = spinfromshape(ratio)
    mass = sqrt(area / (8pi * (1 + sqrt(1 - chi * chi))))
    Horizon(centre .+ ex .* cen[1] .+ ey .* cen[2] .+ ez .* cen[3], area, mass, chi, c[1] / sqrt(4pi), ratio, c)
end

"Kerr's polar over equatorial horizon circumference at spin χ = a/M."
function shapeofspin(chi)
    rp = 1 + sqrt(1 - chi * chi); mm = chi * chi / (2 * rp)
    n = 400; E = 0.0                                       # the complete elliptic integral of the second kind
    for i in 0:n-1
        t = pi / 2 * (i + 0.5) / n; E += sqrt(1 - mm * sin(t)^2) * pi / 2 / n
    end
    4 * sqrt(2 * rp) * E / (4pi)
end

function spinfromshape(ratio)
    ratio >= 1 && return 0.0
    ratio <= shapeofspin(1.0) && return 1.0
    lo = 0.0; hi = 1.0
    for _ in 1:60
        mid = 0.5 * (lo + hi)
        shapeofspin(mid) > ratio ? (lo = mid) : (hi = mid)
    end
    0.5 * (lo + hi)
end
