# The kernels around the BSSN right-hand side, each against something known without the solver.
@testset "Runge–Kutta update" begin
    k = FT[1, 2, 3, 4]; u0 = FT[10, 20, 30, 40]; tmp = dev(zeros(FT, 4)); acc = dev(FT[1, 1, 1, 1])
    run!(MS.rk_update!, tmp, acc, dev(k), dev(u0), FT(0.5), FT(2), FT(4); ndrange = 4)
    @test host(tmp) ≈ u0 .+ 2 .* 0.5 .* k
    @test host(acc) ≈ 1 .+ 4 .* 0.5 .* k
end

@testset "algebraic constraints" begin
    n = 4; N = n^3; u = flat(FT, n)
    u[1N+1:2N] .= 2; u[2N+1:3N] .= 0.3; u[8N+1:9N] .= 0.7; u[11N+1:12N] .= -0.2      # γ̃_xx, γ̃_xy, Ã_xx, Ã_yy off the constraint surface
    u[1:N] .= -1; u[17N+1:18N] .= 5
    g = dev(u); run!(MS.enforce!, g, Int32(N), FT(1e-6); ndrange = N); o = host(g)
    gt = ntuple(q -> o[q*N+1], 6); At = ntuple(q -> o[(7+q)*N+1], 6)
    @test MS.det3(gt) ≈ 1 rtol = tolr(1e-12, 1e-5)
    @test abs(MS.tr(MS.inv3(gt), At)) <= tolr(1e-12, 1e-5)
    @test o[1] == FT(1e-6) && o[17N+1] == 2
end

@testset "starting-data relaxation: the residual of a harmonic function vanishes, to fourth order" begin
    errs = Float64[]
    for (n, h) in ((24, 0.1), (47, 0.05))
        N = n^3; org = (1.0, 0.7, 0.4); w = zeros(FT, 3N); s = zeros(FT, 3N); s[1:N] .= 1
        for k in 1:n, j in 1:n, i in 1:n
            w[((k-1)*n+(j-1))*n+i] = 1 / sqrt((org[1] + (i - 1) * h)^2 + (org[2] + (j - 1) * h)^2 + (org[3] + (k - 1) * h)^2)
        end
        g = dev(w); run!(MS.relax_res!, g, dev(s), dev(uniformmap(FT, n, h, org)), Int32(n), FT(0.8), FT(0); ndrange = N)
        o = host(g); push!(errs, maximum(abs, o[2N.+interior(n, n == 24 ? 3 : 6)]))
        n == 24 && @test all(o[N.+interior(n)] .≈ FT(0.8) .* o[2N.+interior(n)] ./ FT(2.5 * 3 / h^2))   # the step: omega × residual / diagonal
    end
    @test errs[1] < 2e-3
    FT == Float64 && @test errs[1] / errs[2] > 12
    w = dev(FT[1, 2, 3, 10, 20, 30]); run!(MS.relax_add!, w, Int32(3); ndrange = 3)
    @test host(w) == FT[11, 22, 33, 10, 20, 30]
end

@testset "transfer with an identity table copies" begin
    n = 8; N = n^3; nv = 3; src = FT.(collect(1:nv*N)); tab = zeros(FT, 3n * 8)
    for a in 0:2, i in 0:n-1
        o = (a * n + i) * 8; a0 = clamp(i - 2, 0, n - 6); tab[o+1] = a0; tab[o+2+(i-a0)] = 1
    end
    for edges in (0, 1)
        dst = dev(zeros(FT, nv * N))
        run!(MS.transfer!, dst, dev(src), dev(tab), Int32(n), Int32(N), Int32(n), Int32(N), Int32(nv), Int32(edges); ndrange = N)
        o = host(dst); inner = [v * N + p for v in 0:nv-1 for p in interior(n)]; all_ = collect(1:nv*N)
        if edges == 0
            @test o == src
        else
            @test all(o[inner] .== 0) && o[setdiff(all_, inner)] == src[setdiff(all_, inner)]
        end
    end
    tab[1] = -1          # "leave this node alone" along x at i = 0
    dst = dev(fill(FT(-7), nv * N)); run!(MS.transfer!, dst, dev(src), dev(tab), Int32(n), Int32(N), Int32(n), Int32(N), Int32(nv), Int32(0); ndrange = N)
    @test host(dst)[1] == -7 && host(dst)[2] == src[2]
end

@testset "a join through the identity map copies a node's fields" begin
    n = 8; N = n^3; nv = 32; u = flat(FT, n, nv)
    for v in 0:nv-1, p in 1:N; u[v*N+p] += FT(0.01) * sin(0.37v + 0.11p); end
    g = dev(u); run!(MS.enforce!, g, Int32(N), FT(1e-6); ndrange = N); u = host(g)      # det γ̃ = 1, Ã traceless: what a join preserves
    ps = [((3 - 1) * n + (4 - 1)) * n + 5, ((5 - 1) * n + (2 - 1)) * n + 4]; cnt = length(ps)
    idx = zeros(Int32, 4cnt); e = zeros(FT, 64cnt)
    for (i, p) in enumerate(ps)
        ix, iy, iz = MS.node(Int32(p), Int32(n)); idx[4(i-1)+1:4i] .= (p, ix - 2, iy - 2, iz - 2); b = 64(i - 1)
        e[b+4+3] = 1; e[b+10+3] = 1; e[b+16+3] = 1                     # weight one on the node itself
        e[b+22+1] = 1; e[b+22+5] = 1; e[b+22+9] = 1; e[b+56+1] = 1     # J = 1, Ω = 1
        e[b+34+1] = 0.25                                               # φ's period
        e[b+57+1:b+57+3] .= 2
    end
    soft = zeros(FT, 41)
    dst = dev(zeros(FT, nv * N))
    run!(MS.join!, dst, dev(u), dev(idx), dev(e), dev(soft), Int32(N), Int32(N), Int32(n), Val(nv), Val(MS.F_HYDRO | MS.F_PHANTOM); ndrange = cnt)
    o = host(dst)
    for p in ps, v in 0:nv-1
        @test o[v*N+p] ≈ u[v*N+p] + (v == 30 ? 0.25 : 0) atol = tolr(1e-12, 2e-6)
    end
    @test count(!=(0), o) <= cnt * nv
    # beside a black hole's centre the fill is linear: with the donor exactly on a node it is still that node
    soft[1] = 1; soft[5] = 1e3; dst2 = dev(zeros(FT, nv * N))
    run!(MS.join!, dst2, dev(u), dev(idx), dev(e), dev(soft), Int32(N), Int32(N), Int32(n), Val(nv), Val(MS.F_HYDRO | MS.F_PHANTOM); ndrange = cnt)
    @test host(dst2) ≈ o atol = tolr(1e-12, 2e-6)
    # held and zeroed nodes
    list = dev(Int32.(ps)); h = dev(fill(FT(9), nv * N)); run!(MS.hold!, h, list, Int32(N), Int32(nv); ndrange = cnt); ho = host(h)
    @test ho[0N+ps[1]] == 1 && ho[2N+ps[1]] == 0 && ho[17N+ps[2]] == 1 && ho[30N+ps[2]] == 0 && ho[1] == 9
    z = dev(fill(FT(9), nv * N)); run!(MS.zero_nodes!, z, list, Int32(N), Int32(21), Int32(9); ndrange = cnt); zo = host(z)
    @test zo[21N+ps[1]] == 0 && zo[29N+ps[2]] == 0 && zo[20N+ps[1]] == 9 && zo[30N+ps[1]] == 9
end

@testset "a join fills the fluid as it is, where √γ varies fast (beside a puncture's image)" begin
    # a uniform fluid at rest (ρ 1e-6, p 1e-8, tracer 0.3) on γ_ij = δ_ij/χ with χ rising from 0.0025 to 1 along x, as
    # beside a black hole's centre: its densitized D = √γ ρ, τ, X vary as χ^-1.5. A node filled from a donor midway
    # between two nodes (six-point weights) must hold that fluid: ρ and p as they were, from its own √γ
    n = 8; N = n^3; nv = 32; u = flat(FT, n, nv)
    chi(ix) = (0.05 + 0.135 * ix)^2
    rho = 1e-6; pr = 1e-8; Gm = 4 / 3
    for k in 0:n-1, j in 0:n-1, i in 0:n-1
        p = (k * n + j) * n + i + 1; c = chi(i); sg = c^-1.5
        u[p] = c; u[21N+p] = sg * rho; u[25N+p] = sg * pr / (Gm - 1); u[26N+p] = sg * rho * 0.3
    end
    p = ((4 - 1) * n + (4 - 1)) * n + 4; ix, iy, iz = MS.node(Int32(p), Int32(n))
    idx = Int32[p, 1, iy - 2, iz - 2]; e = zeros(FT, 64)
    lw = (3 / 256, -25 / 256, 75 / 128, 75 / 128, -25 / 256, 3 / 256)                 # Lagrange, midway between 2 and 3
    for a in 1:6; e[4+a] = lw[a]; end
    e[10+3] = 1; e[16+3] = 1                                                      # on the node along y and z
    e[22+1] = 1; e[22+5] = 1; e[22+9] = 1; e[56+1] = 1                            # J = 1, Ω = 1
    e[57+1] = 2.5; e[57+2] = 2; e[57+3] = 2
    dst = dev(zeros(FT, nv * N))
    run!(MS.join!, dst, dev(u), dev(idx), dev(e), dev(zeros(FT, 41)), Int32(N), Int32(N), Int32(n), Val(nv), Val(MS.F_HYDRO | MS.F_PHANTOM); ndrange = 1)
    o = host(dst); sgd = Float64(o[p])^-1.5
    @test Float64(o[21N+p]) / sgd ≈ rho rtol = tolr(1e-9, 1e-4)
    @test Float64(o[25N+p]) / sgd ≈ pr / (Gm - 1) rtol = tolr(1e-9, 1e-4)
    @test Float64(o[26N+p]) / sgd ≈ 0.3rho rtol = tolr(1e-9, 1e-4)
end

@testset "fluid" begin
    n = 12; N = n^3; Gm = FT(2); rhoAtm = FT(1e-10); org = (-0.55, -0.55, -0.55); m = uniformmap(FT, n, 0.1, org)
    "Conserved variables of a uniform fluid (ρ, v^i, p) in the conformally flat metric γ_ij = δ_ij/χ."
    function uniform(rho, v, p, chi)
        u = flat(FT, n, 30); u[1:N] .= chi
        v2 = sum(v .^ 2) / chi; W = 1 / sqrt(1 - v2); h = 1 + p / ((Gm - 1) * rho) + p / rho; sg = chi^-1.5
        D = sg * rho * W; hW2 = rho * h * W^2
        u[21N+1:22N] .= D
        for i in 1:3; u[(21+i)*N+1:(22+i)*N] .= sg * hW2 * v[i] / chi; end
        u[25N+1:26N] .= sg * (hW2 - p) - D; u[26N+1:27N] .= 0.3 * D
        u, hW2
    end
    for (rho, v, p, chi) in ((1e-3, (0.0, 0.0, 0.0), 1e-5, 1.0), (2e-3, (0.3, -0.2, 0.1), 4e-5, 0.8))
        u, hW2 = uniform(rho, v, p, chi)
        ug = dev(u); prim = dev(zeros(FT, 9N)); mat = dev(zeros(FT, 10N))
        run!(MS.hydro_c2p!, ug, prim, mat, Int32(n), Gm, rhoAtm, FT(0), FT(0.02), FT(10), FT(1e-6), Val(MS.F_BOX); ndrange = N)
        pr = host(prim); mt = host(mat); q = interior(n)[7]
        @test pr[q] ≈ rho rtol = tolr(1e-9, 2e-4)
        @test pr[4N+q] ≈ p rtol = tolr(1e-7, 2e-3)
        for i in 1:3; @test pr[i*N+q] ≈ v[i] atol = tolr(1e-9, 2e-4); end
        @test pr[5N+q] ≈ 0.3 rtol = tolr(1e-9, 1e-5)
        @test mt[q] ≈ hW2 - p rtol = tolr(1e-8, 2e-4)                                  # E
        @test mt[4N+q] ≈ hW2 * (v[1] / chi)^2 + p / chi rtol = tolr(1e-7, 1e-3)        # S_xx
        r = dev(fill(FT(5), 30N))
        run!(MS.hydro_rhs!, r, ug, prim, mat, dev(m), Int32(n), Gm, rhoAtm, FT(0.02), FT(1e-6); ndrange = N)
        ro = host(r)                                                                   # a uniform fluid in a uniform metric: nothing changes
        scale = hW2 * chi^-1.5 / 0.1
        @test maximum(abs, ro[[v * N + p for v in 21:29 for p in interior(n)]]) <= tolr(1e-10, 2e-4) * scale
        @test ro[1] == 5                                                               # the BSSN part is not this kernel's
    end
    # (almost) no matter, or inside a horizon: atmosphere
    u, _ = uniform(1e-3, (0.0, 0.0, 0.0), 1e-5, 1.0); u[21N+1:22N] .= 1e-12; u[17N+5] = 0.001
    ug = dev(u); prim = dev(zeros(FT, 9N)); mat = dev(zeros(FT, 10N))
    run!(MS.hydro_c2p!, ug, prim, mat, Int32(n), Gm, rhoAtm, FT(0), FT(0.02), FT(10), FT(1e-6), Val(MS.F_BOX); ndrange = N)
    @test all(host(prim)[1:N] .== rhoAtm) && all(host(ug)[22N+1:25N] .== 0)
    # a floor that rises toward holes (deep in χ): ρ_atm min(χ^-k, 1000); k = 0 is the flat floor; matter is untouched
    for (k, chi, want) in ((18, 0.5, 1000.0), (18, 0.9, 0.9^-18), (18, 1.0, 1.0), (0, 0.5, 1.0))
        u, _ = uniform(1e-3, (0.0, 0.0, 0.0), 1e-5, chi); u[21N+1:22N] .= 1e-13; u[21N+5] = 1e-3 * chi^-1.5
        ug = dev(u); prim = dev(zeros(FT, 9N)); mat = dev(zeros(FT, 10N))
        run!(MS.hydro_c2p!, ug, prim, mat, Int32(n), Gm, rhoAtm, FT(k), FT(0.02), FT(10), FT(1e-6), Val(MS.F_BOX); ndrange = N)
        pr = host(prim)
        @test pr[interior(n)[7]] ≈ want * rhoAtm rtol = tolr(1e-9, 1e-5)
        @test pr[5] ≈ 1e-3 rtol = tolr(1e-9, 2e-4)
    end
end

@testset "snapshot" begin
    n = 9; N = n^3; u = flat(FT, n); u[1:N] .= 0.5; u[17N+1:18N] .= FT.(1:N); ns = 5
    out = dev(zeros(FT, 10 * ns^3)); run!(MS.snapshot!, out, dev(u), Int32(n), Int32(2), Int32(ns); ndrange = ns^3); o = host(out)
    @test o[1] == 1 && o[10+1] == 3 && o[10*ns+1] == 1 + 2n && o[5] == 2 && o[6] == 0     # α at nodes 1, 3, 1+2n; γ_xx = γ̃_xx/χ
end
