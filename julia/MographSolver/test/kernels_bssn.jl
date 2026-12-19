# The BSSN right-hand side, checked against things known without the solver: flat space stays flat; a hole at rest in
# the gauge it settles to has a small right-hand side that shrinks as the grid is refined; and the kernel in this
# precision against itself in double on the CPU.
@testset "BSSN right-hand side" begin
    @testset "flat space stays flat" begin
        n = 24; u = flat(FT, n); m = uniformmap(FT, n, 0.1, (-1.15, -1.15, -1.15))
        for flags in (MS.F_BOX | MS.F_HAM, MS.F_HAM)       # a box, and the outermost grid with its radiative edge
            r, ham = rhs(BE, u, m, n; flags)
            @test maximum(abs, r) <= 100 * eps(FT)
            @test maximum(abs, ham) <= 100 * eps(FT)
        end
    end

    @testset "a hole at rest satisfies the Hamiltonian constraint, to fourth order" begin
        # Off-centre boxes that do not hold the puncture: the constraint residual is pure truncation error.
        errs = Float64[]
        for (n, h) in ((24, 0.1), (47, 0.05))
            org = (1.0, 0.7, 0.4); u = puncture(FT, n, h, org, 1.0); m = uniformmap(FT, n, h, org)
            _, ham = rhs(BE, u, m, n)
            push!(errs, maximum(abs, ham[interior(n, n == 24 ? 3 : 6)]))      # the same region on both grids
        end
        @test errs[1] < 2e-3
        if FT == Float64
            @test errs[1] / errs[2] > 12          # fourth order would give 16
        end
        # Time-symmetric: K, Ã and Γ̃ have no reason to change at first except through the gauge, χ and γ̃ not at all.
        n, h, org = 24, 0.1, (1.0, 0.7, 0.4); N = n^3
        r, _ = rhs(BE, puncture(FT, n, h, org, 1.0), uniformmap(FT, n, h, org), n; sigma = 0.0)   # (dissipation alone would move χ)
        tol = FT == Float64 ? 1e-9 : 2e-3
        for v in 0:6
            @test maximum(abs, r[v*N.+interior(n)]) <= tol
        end
    end

    @testset "inside a closed mouth, stronger dissipation" begin
        # Flat space with a grid-scale ripple in K: K's right-hand side is then the dissipation alone (to the ripple's
        # square). Inside a closed mouth (δ = −1e9 in the table) it takes `sigmain`; outside, and inside an open one, `sigma`.
        n = 32; N = n^3; h = 0.1; org = (-1.55, -1.55, -1.55); a = 1.0; eps = 1e-6
        u = flat(Float64, n)
        for k in 1:n, j in 1:n, i in 1:n
            u[7N+((k-1)*n+(j-1))*n+i] = eps * (-1)^(i + j + k)
        end
        rho(p) = (k = (p - 1) ÷ n^2; j = (p - 1) ÷ n % n; i = (p - 1) % n; hypot(org[1] + i * h, org[2] + j * h, org[3] + k * h))
        deep = [p for p in interior(n) if rho(p) < 0.7a]; far = [p for p in interior(n) if rho(p) > 1.1a]
        table(dl) = (t = zeros(FT, 41); t[1] = 1; t[5] = a; t[6] = dl; t)
        for (dl, want) in ((-1e9, 10.0), (0.5, 1.0))
            r, _ = rhs(BE, FT.(u), uniformmap(FT, n, h, org), n; sigma = 0.05, sigmain = 0.5, mouths = table(dl))
            kin = r[7N.+deep]; kout = r[7N.+far]
            @test maximum(abs, kout) > 0
            @test maximum(abs, kin) / maximum(abs, kout) ≈ want rtol = (FT == Float64 ? 1e-6 : 1e-3)
            @test minimum(abs, kin) / maximum(abs, kout) ≈ want rtol = (FT == Float64 ? 1e-6 : 1e-3)
        end
    end

    if FT != Float64 || BACKEND_NAME != "cpu"
        @testset "agrees with double precision on the CPU" begin
            n = 32; N = n^3; h = 0.05; org = (0.3, -0.2, 0.5)
            u64 = puncture(Float64, n, h, org, 0.5)
            for k in 1:n, j in 1:n, i in 1:n          # stir every field a little, smoothly
                p = ((k - 1) * n + (j - 1)) * n + i; x = i * h; y = j * h; z = k * h
                for v in 0:20
                    u64[v*N+p] += 0.01 * sin(1.3x + 0.2v) * cos(0.9y - 0.1v) * sin(1.1z + 0.3)
                end
            end
            r64, h64 = rhs(CPU(), u64, uniformmap(Float64, n, h, org), n)
            r, hm = rhs(BE, FT.(u64), uniformmap(FT, n, h, org), n)
            tol = FT == Float64 ? 1e-10 : 5e-3
            for v in 0:20
                a = r[v*N.+interior(n)]; b = r64[v*N.+interior(n)]
                @test maximum(abs, a .- b) <= tol * max(maximum(abs, b), 1)
            end
            @test maximum(abs, hm .- h64) <= tol * max(maximum(abs, h64), 1)
        end
    end
end

@testset "cross derivatives from stored first differences: the same right-hand side as from the state, to the bit" begin
    # with the phantom field (it has cross derivatives too), on a box and on a stretched outer grid
    n = 33; N = n^3; h = 0.1; org = (-1.65, -1.55, -1.75)
    u = vcat(puncture(FT, n, h, org, 0.5), zeros(FT, 11N))
    for p in 1:N
        k = (p - 1) ÷ n^2; j = (p - 1) ÷ n % n; i = (p - 1) % n
        for v in 1:6; u[v*N+p] += FT(0.01 * sin(0.3i + 0.2j * v + 0.1k)); end
        for v in 18:20; u[v*N+p] = FT(0.02 * cos(0.2i * v - 0.3j + 0.25k)); end
        u[30N+p] = FT(0.05 * sin(0.2i) * cos(0.3j) * sin(0.15k + 0.1i)); u[31N+p] = FT(0.01 * cos(0.1j))
    end
    gm = MS.GridMap(n, h, 0.6, 30.0, (0.0, 0.0, 0.0))
    stretched = zeros(FT, 4 * 3n)
    for a in 1:3, i in 0:n-1
        o = 4 * ((a - 1) * n + i); stretched[o+1] = gm.x[i+1]; stretched[o+2] = 1 / gm.j[i+1]; stretched[o+3] = gm.c2[i+1]; stretched[o+4] = gm.j[i+1]
    end
    for (map, flags) in ((uniformmap(FT, n, h, org), MS.F_BOX | MS.F_PHANTOM | MS.F_HAM), (stretched, MS.F_PHANTOM | MS.F_HAM))
        r1, h1 = rhs(BE, u, map, n; flags)
        r0, h0 = rhs(BE, u, map, n; flags = flags | MS.F_DIRECT_CROSS)
        @test maximum(abs, r0) > 0 && maximum(abs, view(r0, 30N+1:32N)) > 0
        @test r1 == r0 && h1 == h0
    end
end

# Against a kernel written independently (native CUDA, double precision), where its files are at hand:
# MOGRAPH_NATIVE_REF names a folder holding in_u_f64.bin (the state, 101³) and out_native_f64.bin (its right-hand side).
if haskey(ENV, "MOGRAPH_NATIVE_REF")
    @testset "agrees with the native CUDA kernel" begin
        dir = ENV["MOGRAPH_NATIVE_REF"]; n = 101; N = n^3; h = Float64(0.0077f0)
        u = collect(reinterpret(Float64, read(joinpath(dir, "in_u_f64.bin")))); ref = reinterpret(Float64, read(joinpath(dir, "out_native_f64.bin")))
        r, _ = rhs(BE, FT.(u), uniformmap(FT, n, h, (-50h, -50h, -50h)), n; flags = MS.F_BOX)
        worst = maximum(maximum(abs, view(r, v*N+1:(v+1)*N) .- view(ref, v*N+1:(v+1)*N)) / maximum(abs, view(ref, v*N+1:(v+1)*N)) for v in 0:20)
        @info "against the native kernel" worst
        @test worst <= (FT == Float64 ? 1e-10 : 3e-3)
    end
end
