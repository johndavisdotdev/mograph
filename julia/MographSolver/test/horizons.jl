# The horizon finder, on slices known in closed form (the C# HorizonTests, carried over).

"A moment of time symmetry of Schwarzschild in isotropic coordinates: γ = ψ⁴ δ, ψ = 1 + M/2r, K = 0."
isotropic(M, at) = x -> begin
    r = sqrt(sum(abs2, x .- at)); r < 1e-6 && return nothing
    p4 = (1 + M / (2r))^4
    (p4, 0.0, 0.0, p4, 0.0, p4, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0)
end

"A Kerr–Schild slice of Kerr (spin along z): γ = δ + 2H l l, K_ij = (D_i β_j + D_j β_i) / 2α with β_i = 2H l_i."
function kerrschild(M, a)
    function parts(x)
        R2 = sum(abs2, x); w = R2 - a * a
        r = sqrt(0.5 * (w + sqrt(w * w + 4 * a * a * x[3]^2)))
        H = M * r^3 / (r^4 + a * a * x[3]^2)
        l = ((r * x[1] + a * x[2]) / (r * r + a * a), (r * x[2] - a * x[1]) / (r * r + a * a), x[3] / r)
        g = (1 + 2H * l[1]^2, 2H * l[1] * l[2], 2H * l[1] * l[3], 1 + 2H * l[2]^2, 2H * l[2] * l[3], 1 + 2H * l[3]^2)
        g, 2H .* l, 1 / sqrt(1 + 2H)
    end
    S = MS.SYM3
    x -> begin
        g, b, al = parts(x); e = 1e-4
        dg = zeros(3, 6); db = zeros(3, 3)
        for k in 1:3
            o = MS.axis3(k) .* e
            gp, bp, _ = parts(x .+ o); gm, bm, _ = parts(x .- o)
            dg[k, :] .= (gp .- gm) ./ (2e); db[k, :] .= (bp .- bm) ./ (2e)
        end
        gu = MS.inverse6(g); K = zeros(6)
        for i in 1:3, j in i:3
            conn = 0.0
            for k in 1:3
                gam = 0.0
                for l in 1:3
                    gam += 0.5 * gu[S[k][l]] * (dg[i, S[l][j]] + dg[j, S[l][i]] - dg[l, S[i][j]])
                end
                conn += gam * b[k]
            end
            K[S[i][j]] = (db[i, j] + db[j, i] - 2 * conn) / (2 * al)
        end
        (g..., K...)
    end
end

@testset "horizons" begin
    @testset "Schwarzschild's isotropic slice has its horizon at M/2" begin
        h = MS.findhorizon(isotropic(1.0, (0.0, 0.0, 0.0)), (0.0, 0.0, 0.0), 0.8, (0.0, 0.0, 1.0), 1e-3)
        @test h !== nothing
        @test h.meanradius ≈ 0.5 atol = 1e-3
        @test h.mass ≈ 1 atol = 1e-3
        @test h.spin < 0.02
    end
    @testset "a Kerr–Schild slice gives the mass and the spin" begin
        h = MS.findhorizon(kerrschild(1.0, 0.6), (0.0, 0.0, 0.0), 2.2, (0.0, 0.0, 1.0), 1e-3)
        @test h !== nothing
        @test h.mass ≈ 1 atol = 0.01
        @test h.spin ≈ 0.6 atol = 0.03
    end
    @testset "a guess off the centre, about another axis, still finds it" begin
        h = MS.findhorizon(isotropic(2.0, (1.0, 2.0, 3.0)), (1.2, 2.1, 2.9), 1.5, (0.0, 1.0, 0.0), 1e-3)
        @test h !== nothing
        @test h.mass ≈ 2 atol = 2e-3
        @test sqrt(sum(abs2, h.centre .- (1.0, 2.0, 3.0))) < 0.01
    end
    @testset "a metric that is not positive definite is no horizon, not an error" begin
        # broken data near a mouth: the metric's xx part goes negative in a shell, as a failing solve's can
        bad(x) = begin
            v = isotropic(1.0, (0.0, 0.0, 0.0))(x); v === nothing && return nothing
            r = sqrt(sum(abs2, x)); f = 0.4 < r < 0.7 ? -0.5 : 1.0
            (f * v[1], v[2:end]...)
        end
        @test MS.findhorizon(bad, (0.0, 0.0, 0.0), 0.5, (0.0, 0.0, 1.0), 1e-3) === nothing
    end
    @testset "on several threads, every point is handed to `prepare` before a thread samples it" begin
        # grid data is fetched from the device on first use, which must not happen on the search's threads
        base = isotropic(2.0, (1.0, 2.0, 3.0)); main = current_task()
        prepared = Set{NTuple{3,Float64}}(); misses = Threads.Atomic{Int}(0); calls = Threads.Atomic{Int}(0)
        sample = x -> begin
            if current_task() !== main
                Threads.atomic_add!(calls, 1)
                x in prepared || Threads.atomic_add!(misses, 1)
            end
            base(x)
        end
        h = MS.findhorizon(sample, (1.2, 2.1, 2.9), 1.5, (0.0, 1.0, 0.0), 1e-3; prepare = xs -> union!(prepared, xs))
        plain = MS.findhorizon(base, (1.2, 2.1, 2.9), 1.5, (0.0, 1.0, 0.0), 1e-3)
        @test h !== nothing && plain !== nothing
        @test calls[] > 0
        @test misses[] == 0
        @test h.mass == plain.mass && h.centre == plain.centre
    end
    @testset "flat space has none" begin
        @test MS.findhorizon(_ -> (1.0, 0.0, 0.0, 1.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0), (0.0, 0.0, 0.0), 1.0, (0.0, 0.0, 1.0), 1e-3) === nothing
    end
end
