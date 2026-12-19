# Boosted trumpet starting data (Trumpet.jl): the R0 = M trumpet slice of Schwarzschild (Dennison & Baumgarte 2014),
# Lorentz-boosted. An exact slice of a vacuum spacetime: both constraints vanish, at rest and moving.

"Index of (i, j) in the six components xx xy xz yy yz zz."
six(i, j) = (i > j && ((i, j) = (j, i)); i == 1 ? j : i == 2 ? 2 + j : 6)
inv3(g) = (d = g[1] * (g[4] * g[6] - g[5]^2) - g[2] * (g[2] * g[6] - g[3] * g[5]) + g[3] * (g[2] * g[5] - g[3] * g[4]);
           ((g[4] * g[6] - g[5]^2) / d, (g[3] * g[5] - g[2] * g[6]) / d, (g[2] * g[5] - g[3] * g[4]) / d,
            (g[1] * g[6] - g[3]^2) / d, (g[2] * g[3] - g[1] * g[5]) / d, (g[1] * g[4] - g[2]^2) / d))
"∂_a of f (a tuple-valued function of a point), fourth-order central differences."
function dfd(f, x, a, h)
    e(s) = ntuple(i -> i == a ? x[i] + s * h : x[i], 3)
    (f(e(-2)) .- 8 .* f(e(-1)) .+ 8 .* f(e(1)) .- f(e(2))) ./ (12h)
end
"Christoffel symbols Γ^k_ij of γ (from γ(x)) at x, as G[k][six(i, j)]."
function christoffel(gam, x, h)
    g = gam(x); gu = inv3(g); dg = ntuple(a -> dfd(gam, x, a, h), 3)
    ntuple(k -> ntuple(q -> begin
        i, j = q == 1 ? (1, 1) : q == 2 ? (1, 2) : q == 3 ? (1, 3) : q == 4 ? (2, 2) : q == 5 ? (2, 3) : (3, 3)
        sum(gu[six(k, l)] * (dg[i][six(j, l)] + dg[j][six(i, l)] - dg[l][six(i, j)]) for l in 1:3) / 2
    end, 6), 3)
end
"The Hamiltonian and momentum constraints of (γ, K) (functions of a point) at x, by finite differences."
function constraints(gam, kk, x; h = 1e-3)
    G = christoffel(gam, x, h)
    dG = ntuple(a -> begin
        e(s) = ntuple(i -> i == a ? x[i] + s * h : x[i], 3)
        f(y) = collect(Iterators.flatten(christoffel(gam, y, h)))
        (f(e(-2)) .- 8 .* f(e(-1)) .+ 8 .* f(e(1)) .- f(e(2))) ./ (12h)
    end, 3)
    dGk(a, k, q) = dG[a][(k-1)*6+q]
    Ric(i, j) = sum(dGk(k, k, six(i, j)) - dGk(j, k, six(i, k)) for k in 1:3) +
                sum(G[k][six(k, l)] * G[l][six(i, j)] - G[k][six(j, l)] * G[l][six(i, k)] for k in 1:3, l in 1:3)
    g = gam(x); gu = inv3(g); K = kk(x)
    R = sum(gu[six(i, j)] * Ric(i, j) for i in 1:3, j in 1:3)
    trK = sum(gu[six(i, j)] * K[six(i, j)] for i in 1:3, j in 1:3)
    KK = sum(gu[six(i, k)] * gu[six(j, l)] * K[six(i, j)] * K[six(k, l)] for i in 1:3, j in 1:3, k in 1:3, l in 1:3)
    H = R + trK^2 - KK
    # D_j(K^j_i − δ^j_i K) = ∂_j P^j_i + Γ^j_jk P^k_i − Γ^k_ji P^j_k, P^j_i = γ^jl K_li − δ^j_i K
    P(y) = (gy = inv3(gam(y)); Ky = kk(y); ty = sum(gy[six(i, j)] * Ky[six(i, j)] for i in 1:3, j in 1:3);
            ntuple(q -> (j = (q - 1) ÷ 3 + 1; i = (q - 1) % 3 + 1; sum(gy[six(j, l)] * Ky[six(l, i)] for l in 1:3) - (i == j ? ty : 0.0)), 9))
    Pm = P(x); dP = ntuple(a -> dfd(P, x, a, h), 3)
    Pji(j, i) = Pm[(j-1)*3+i]
    Mi = ntuple(i -> sum(dP[j][(j-1)*3+i] for j in 1:3) + sum(G[j][six(j, k)] * Pji(k, i) for j in 1:3, k in 1:3) -
                     sum(G[k][six(j, i)] * Pji(j, k) for j in 1:3, k in 1:3), 3)
    H, Mi, KK
end

"A torus's rest mass on its hole's trumpet, ∫√γ ρ W over the lab's slice (a box ±20 × ±20 × ±8 about the hole, spacing h)."
function trumpetrestmass(t, h)
    m = 0.0
    for x in -20:h:20, y in -20:h:20, z in -8:h:8
        fl = MS.torusontrumpet(t, (x, y, z)); fl === nothing && continue
        m += sqrt(MS.det3(MS.trumpetgamma(t.M, t.v, (x, y, z)))) * fl[1] * fl[3]
    end
    m * h^3
end

@testset "boosted trumpet starting data" begin
    M = 1.0
    @testset "at rest it is the R0 = M trumpet" begin
        for x in ((3.0, 1.0, 0.5), (0.4, -0.2, 0.3), (10.0, 0.0, 0.0))
            r = MS.norm3(x); f = MS.trumpetfields(M, (0.0, 0.0, 0.0), x)
            @test f.alpha ≈ r / (r + M) rtol = 1e-12
            @test all(f.beta .≈ x .* (M / (r + M)^2)) # β^r = rM/(r+M)², radial
            @test all(f.gamma .≈ (1 + M / r)^2 .* (1, 0, 0, 1, 0, 1))
            gu = inv3(f.gamma)
            @test sum(gu[six(i, j)] * f.K[six(i, j)] for i in 1:3, j in 1:3) ≈ M / (r + M)^2 rtol = 1e-6
        end
        @test MS.trumpetareal(M, 3.0) == 4.0                      # R = r + M
    end
    @testset "both constraints vanish, at rest and at $v c" for v in (0.0, 0.7)
        vv = (v, 0.0, 0.0)
        gam(y) = MS.trumpetfields(M, vv, y).gamma; kk(y) = MS.trumpetfields(M, vv, y).K
        for x in ((3.0, 1.0, 0.5), (-4.0, 2.0, 1.0), (8.0, 0.0, 3.0), (0.6, 0.3, -0.4), (1.5, -1.0, 0.7))
            H, Mi, KK = constraints(gam, kk, x)
            scale = KK + M / MS.norm3(x)^3                       # the size of the terms that cancel
            @test abs(H) < 1e-6 * scale
            @test maximum(abs, Mi) < 1e-6 * scale
        end
    end
    @testset "moving: the lapse is positive and the shift carries the puncture at v" begin
        f = MS.trumpetfields(M, (0.7, 0.0, 0.0), (1e-4, 1e-4, 0.0))
        @test f.beta[1] ≈ -0.7 atol = 1e-2
        @test abs(f.beta[2]) < 1e-2 && abs(f.beta[3]) < 1e-2
        for x in ((0.2, 0.1, 0.0), (2.0, -3.0, 1.0), (30.0, 5.0, -2.0))
            @test MS.trumpetfields(M, (0.7, 0.0, 0.0), x).alpha > 0
        end
        # far away: flat, at rest in the lab
        f = MS.trumpetfields(M, (0.7, 0.0, 0.0), (1e4, 3e3, 0.0))
        @test f.alpha ≈ 1 atol = 1e-3
        @test maximum(abs, f.beta) < 1e-3
    end
    @testset "the BSSN variables" begin
        x = (2.0, -1.0, 0.5); b = MS.trumpetbssn(M, (0.7, 0.0, 0.0), x); f = MS.trumpetfields(M, (0.7, 0.0, 0.0), x)
        d = f.gamma[1] * (f.gamma[4] * f.gamma[6] - f.gamma[5]^2) - f.gamma[2] * (f.gamma[2] * f.gamma[6] - f.gamma[3] * f.gamma[5]) + f.gamma[3] * (f.gamma[2] * f.gamma[5] - f.gamma[3] * f.gamma[4])
        @test b.chi ≈ d^(-1 / 3) rtol = 1e-12
        @test all(b.gt .≈ b.chi .* f.gamma)
        gu = inv3(f.gamma); trK = sum(gu[six(i, j)] * f.K[six(i, j)] for i in 1:3, j in 1:3)
        @test b.trK ≈ trK rtol = 1e-12
        @test all(isapprox.(b.At, b.chi .* (f.K .- f.gamma .* (trK / 3)); atol = 1e-12))
        # Γ̃^i = −∂_j γ̃^ij
        gtu(y) = inv3(MS.trumpetbssn(M, (0.7, 0.0, 0.0), y).gt)
        Gt = ntuple(i -> -sum(dfd(gtu, x, j, 1e-3)[six(i, j)] for j in 1:3), 3)
        @test all(isapprox.(b.Gt, Gt; atol = 1e-7))
        @test b.alpha == f.alpha && b.beta == f.beta
    end
end

@testset "a disk laid on the boosted trumpet" begin
    hole(v) = MS.Body("hole", 1.0, 0.0, 0.0, (0, 0, 1), (0.0, 0.0, 0.0), v)
    t0 = MS.fmtorus(hole((0.0, 0.0, 0.0)), MS.TorusSpec(8.0, 12.0, 1e-6))
    t7 = MS.fmtorus(hole((0.7, 0.0, 0.0)), MS.TorusSpec(8.0, 12.0, 1e-6))
    # at its pressure maximum (areal R = 12, so isotropic r = 11), on the equator: the largest density
    f = MS.torusontrumpet(t0, (11.0, 0.0, 0.0))
    @test f !== nothing
    @test f[1] ≈ 1e-6 rtol = 1e-9
    @test MS.torusontrumpet(t0, (3.0, 0.0, 0.0)) === nothing        # inside its inner edge
    @test MS.torusontrumpet(t0, (11.0, 0.0, 9.0)) === nothing       # far above it
    for (t, x) in ((t0, (10.0, 2.0, 0.5)), (t7, (6.0, 3.0, -0.4)), (t7, (-7.5, -6.0, 1.0)))
        fl = MS.torusontrumpet(t, x); @test fl !== nothing
        rh, p, W, ul = fl
        g = MS.trumpetgamma(1.0, t.v, x); gu = MS.inv3(g)
        uu = sum(gu[six(i, j)] * ul[i] * ul[j] for i in 1:3, j in 1:3)
        @test W^2 ≈ 1 + uu rtol = 1e-10                               # a unit timelike 4-velocity
    end
    # at rest it goes round the axis: u_i less the shift's part u^t β_i (the trumpet's shift is radial) has no radial or
    # vertical part
    x = (10.0, 2.0, 0.5); rh, p, W, ul = MS.torusontrumpet(t0, x); f = MS.trumpetfields(1.0, (0.0, 0.0, 0.0), x)
    ua = ul .- (W / f.alpha) .* f.gamma[1] .* f.beta
    @test abs(ua[1] * 10.0 + ua[2] * 2.0) < 1e-12
    @test abs(ua[3]) < 1e-12
    # its rest mass, ∫√γ ρ W on the slice: the same on the moving hole's slice as at rest (a stationary, conserved flow)
    m0 = trumpetrestmass(t0, 0.25); m7 = trumpetrestmass(t7, 0.25)
    @info "the disk's rest mass on the trumpet" m0 m7
    @test m7 ≈ m0 rtol = 0.01
end

@testset "held to its own gauge, the boosted trumpet moves rigidly at its speed" begin
    # the evolution of the starting data, through the solver's own right-hand side: with the hole's gauge templates
    # (the trumpet's stationary lapse and shift, moving with it) every field changes as f(x − vt) does, ∂_t = −v·∇
    M = 1.0; v = (0.7, 0.0, 0.0)
    Lt = MS.GridMap(48, 0.5, 12.0, 40.0, (0.0, 0.0, 0.0))
    c = [MS.Centre((0.0, 0.0, 0.0), 0.125, 3.0)]
    boxes = MS.layout(Lt, c, 24, 2, 1 << 40, String[]); @test length(boxes) == 3        # refined to M/8 about the hole
    gs = MS.GridSet(BE, FT, Lt, boxes, MS.Params{FT}(dt = 0.03, eta = 0.5); centres = c)
    field(x) = MS.trumpetbssn(M, v, MS.norm3(x) < 1e-6 ? (1e-6, 0.0, 0.0) : x)
    val(b, q) = q == 0 ? b.chi : q <= 6 ? b.gt[q] : q == 7 ? b.trK : q <= 13 ? b.At[q-7] : q <= 16 ? b.Gt[q-13] : q == 17 ? b.alpha : q <= 20 ? b.beta[q-17] : 0.0
    for g in gs.grids
        n = g.n; u = zeros(FT, gs.nv * g.N)
        Threads.@threads for k in 0:n-1
            for j in 0:n-1, i in 0:n-1
                b = field(MS.node(g, i, j, k))
                for q in 0:gs.nv-1; u[q*g.N+(k*n+j)*n+i+1] = val(b, q); end
            end
        end
        copyto!(g.u, u)
    end
    MS.setramps!(gs, [], Lt.center; templates = MS.trumpettemplates(M, v, 10.0), hole = ((0.0, 0.0, 0.0), M))
    foreach(g -> MS.rhsall!(gs, g, g.u), gs.grids); MS.wait!(gs)
    # −v·∇ of each field, fourth-order differences of the closed form
    function dfdt(x, q)
        h = 1e-3 * MS.norm3(x); e(s) = (x[1] + s * h, x[2], x[3])
        -v[1] * (val(field(e(-2)), q) - 8val(field(e(-1)), q) + 8val(field(e(1)), q) - val(field(e(2)), q)) / (12h)
    end
    for (q, name) in ((17, "lapse"), (18, "shift x"), (19, "shift y"), (7, "K"), (0, "χ"), (14, "Γ̃ x"))
        got = Float64[]; want = Float64[]
        for g in gs.grids
            k = host(g.k); n = g.n
            for kk in 4:3:n-5, jj in 4:3:n-5, ii in 4:3:n-5
                x = MS.node(g, ii, jj, kk); r = MS.norm3(x)
                (0.75 < r < 6 && MS.finest(gs, x) === g) || continue
                push!(got, k[q*g.N+(kk*n+jj)*n+ii+1]); push!(want, dfdt(x, q))
            end
        end
        scale = maximum(abs, want); err = maximum(abs, got .- want)
        @info "∂_t $name against −v·∇" err scale nodes = length(got)
        @test err < 0.01 * scale
    end
end

if BACKEND_NAME == "metal"
    @testset "a hole started on a boosted trumpet moves at its speed from the start" begin
        # at 15 points across its mass, as a hole with a disk is solved (at 7.5 it drifts back 0.46 M in 21 M), on a
        # grid that keeps it in its fine boxes for 20 M
        q = MS.SolveOptions(; n = 128, holepoints = 15, starpoints = 7, levels = 2, boxn = 32, trumpet = true)
        s = MS.solve(BE, FT, [MS.Body("hole", 1.0, 0.0, 0.5, (0, 0, 1), (0.0, 0.0, 0.0), (0.7, 0.0, 0.0))], 1.0, 20.0, q)
        @test !s.crashed
        # it keeps to where a hole at 0.7c is (on Bowen–York data it fell behind by a quarter of the time, 0.45c by 5 M)
        lag = maximum(abs(s.s[k][1].x[1] - 0.7 * s.t[k]) for k in eachindex(s.t))
        @info "the trumpet hole" lag notes = s.notes
        @test lag < 0.15
        @test s.s[end][1].x[1] ≈ 0.7 * s.t[end] rtol = 0.03
        hm = [n for n in s.notes if occursin("horizon mass", n)]
        @test !isempty(hm) && (m = parse(Float64, match(r"horizon mass ([0-9.]+)", hm[1])[1]); abs(m - 1) < 0.02)
        @test any(n -> occursin("boosted trumpet", n), s.notes)
    end
    @testset "a disk round a hole at 0.7c starts on its trumpet, its rest mass whole" begin
        hole = MS.Body("hole", 1.0, 0.0, 0.0, (0, 0, 1), (0.0, 0.0, 0.0), (0.7, 0.0, 0.0); torus = (8.0, 12.0, 1e-6))
        exact = trumpetrestmass(MS.fmtorus(hole, hole.torus), 0.25)
        q = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32)
        s = MS.solve(BE, FT, [hole], 1.0, 2.0, q)
        @test any(n -> occursin("boosted trumpet", n), s.notes)              # by default: it carries a disk
        @info "the disk's starting rest mass" grids = s.torusstats[1][1].mass exact
        @test s.torusstats[1][1].mass ≈ exact rtol = 0.02                    # (laid on Bowen–York data: 15% high)
    end
end
