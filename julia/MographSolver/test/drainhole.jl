# Mouth mass (stage 3): the Ellis–Bronnikov drainhole. With r² = s² + a², α(s) = (π/2 − atan(s/a))/a and n² = a² + m²,
#   ds² = −e^{−2mα} dt² + e^{2mα} (ds² + r² dΩ²),  φ = −(n/√4π) α:
# mouth A's mass is m, mouth B's −m e^{mπ/a}; the field's period is n/a times the Ellis one. Mass makes the data
# asymmetric across the join, so they are seeded from the exact slice, not found by the relaxation.

@testset "mouth mass: the drainhole" begin
    b = 2.0; m = 0.2
    d = MS.drainholeparams(b, m)

    @testset "the exact slice satisfies the constraints and has the masses asked" begin
        # the throat (smallest sphere, at s = m) has the areal radius asked
        @test MS.drainhole(m; m, n = d.n)[1] ≈ b rtol = 1e-10
        @test MS.drainhole(m + 1e-3; m, n = d.n)[1] > b && MS.drainhole(m - 1e-3; m, n = d.n)[1] > b
        @test d.P ≈ MS.PERIOD * d.n / d.a rtol = 1e-12
        @test d.mB ≈ -m * exp(m * pi / d.a) rtol = 1e-12
        # in isotropic radius on each side: ∇²ψ = π ψ |∂φ|² and ∇·(ψ²∇φ) = 0 (the relaxation's equations), and ψ → 1 + M/2ρ
        for side in 0:1, rho in (1.1d.abar, 1.7d.abar, 3d.abar)
            h = 1e-3 * rho
            f(r) = MS.drainholelocal(r, side, d)
            (p0, f0) = f(rho); (pp, fp) = f(rho + h); (pm, fm) = f(rho - h)
            p1 = (pp - pm) / 2h; p2 = (pp - 2p0 + pm) / h^2; f1 = (fp - fm) / 2h
            @test abs(p2 + 2p1 / rho - pi * p0 * f1^2) < 1e-5 * abs(p2)
            # (the static field equation carries the lapse: ∇·(N ψ² ∇φ) = 0 with N = e^{−mα}, not the relaxation's ∇·(ψ² ∇φ) = 0)
            lapse(r) = (q = f(r); rr = side == 0 ? r - d.a^2 / 4r : -(r * exp(-m * pi / d.a) - d.a^2 / (4r * exp(-m * pi / d.a))); MS.drainhole(rr; m, n = d.n)[3])
            g(r) = (q = f(r); lapse(r) * r^2 * q[1]^2); fl(r) = (f(r + h)[2] - f(r - h)[2]) / 2h
            @test abs(g(rho + h) * fl(rho + h) - g(rho - h) * fl(rho - h)) < 1e-6 * abs(g(rho) * fl(rho))
        end
        far = 1e5 * d.abar
        @test 2far * (MS.drainholelocal(far, 0, d)[1] - 1) ≈ m rtol = 1e-3
        @test 2far * (MS.drainholelocal(far, 1, d)[1] - 1) ≈ d.mB rtol = 1e-3
        # the join: ψ(x) = (ā/ρ) ψ(T x), φ_A(x) = φ_B(T x) − P at the join sphere's inversion ρ_B = ā²/ρ_A
        for rho in (0.9d.abar, d.abar, 1.2d.abar)
            pa, fa = MS.drainholelocal(rho, 0, d); pb, fb = MS.drainholelocal(d.abar^2 / rho, 1, d)
            @test pa ≈ (d.abar / rho) * pb rtol = 1e-10
            @test fa ≈ fb - d.P atol = 1e-10
        end
    end

    @testset "with no mass it is stage 2's Ellis wormhole" begin
        e = MS.drainholeparams(b, 0.0)
        @test e.n == b && e.a == b && e.abar == b / 2 && e.P ≈ MS.PERIOD && e.mB == 0
        for rho in (1.0, 1.3, 2.9)
            @test all(MS.drainholelocal(rho, 0, e) .≈ (sqrt(1 + (b / 2)^2 / rho^2), MS.ellisphi(rho, b / 2)))
            @test all(MS.drainholelocal(rho, 1, e) .≈ (sqrt(1 + (b / 2)^2 / rho^2), -MS.ellisphi(rho, b / 2)))
        end
    end

    @testset "a mass mouth B cannot have is reported, not solved for" begin
        w = MS.Wormhole("W", b, (-40, 0, 0), (40, 0, 0); massa = 0.2, massb = 0.2)
        @test MS.stage3refusal(w) === nothing
        notes = String[]; MS.drainholefor(w, notes)
        @test any(x -> occursin("mouth B's mass follows from A's", x), notes)
        # only B asked: A's follows from it, and B's is kept
        notes = String[]; q = MS.drainholefor(MS.Wormhole("W", b, (-40, 0, 0), (40, 0, 0); massb = d.mB), notes)
        @test q.m ≈ m rtol = 1e-8
        @test any(x -> occursin("mouth A's mass follows from B's", x), notes)
    end

    @testset "drainhole data match the exact slice" begin
        got = Ref{Any}(nothing)
        q = MS.SolveOptions(n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, atend = function (s, f)
            mc = s.atlas.mouths
            prof = [(side, rho, MS.something(MS.interp(f, 0, mc[side+1].c .+ mc[side+1].ex .* rho), NaN)^-0.25,
                     MS.something(MS.interp(f, 30, mc[side+1].c .+ mc[side+1].ex .* rho), NaN)) for side in 0:1 for rho in range(mc[1].a, 4mc[1].a; length = 13)]
            got[] = (prof, MS.mouthmass(s, f, 1), MS.mouthmass(s, f, 2))
        end)
        s = MS.solve(BE, FT, MS.Body[], 10, 0.0005, q; wormholes = [MS.Wormhole("W", b, (-40, 0, 0), (40, 0, 0); massa = m)])
        @test s !== nothing && !s.crashed
        @test s.atlas.mouths[1].a ≈ d.abar
        prof, mA, mB = got[]
        # the other mouth's far field adds a near-constant to φ about each mouth: compared up to its mean
        for side in 0:1
            rows = filter(r -> r[1] == side, prof)
            off = sum(r -> r[4] - MS.drainholelocal(r[2], side, d)[2], rows) / length(rows)
            for (_, rho, psi, phi) in rows
                pe, fe = MS.drainholelocal(rho, side, d)
                @test abs(psi - pe) < 0.01 * pe
                @test abs(phi - off - fe) < 0.01 * d.P
            end
        end
        @info "mouth masses" A = mA B = mB exactB = d.mB
        @test mA ≈ m rtol = 0.03
        @test mB ≈ d.mB rtol = 0.03
    end
end
