# Stage 5: maintenance pulses — ingoing shells of the phantom field that prop a wormhole's throat, and the search over
# their strength and arrival time (plan 2026-12-18-solved-tier-stage5-maintenance-pulses.md).

using SHA, Serialization

@testset "pulses" begin
    @testset "a throat's lifetime is when it first leaves its band" begin
        s = MS.Solved(MS.Body[], 10.0, [MS.Wormhole("W", 2.0, (-40, 0, 0), (40, 0, 0))])
        sample(t, r) = MS.ThroatSample(t, r, 1.0, (-40.0, 0.0, 0.0), (40.0, 0.0, 0.0), NaN, NaN)
        append!(s.throats[1], [sample(0.0, 2.0), sample(1.0, 2.05), sample(2.0, 2.19), sample(3.0, 2.25), sample(4.0, 2.0)])
        @test MS.throatlifetime(s, 1) == 3.0
        @test MS.throatlifetime(s, 1; band = 0.2) == Inf
        # narrowing counts as leaving too
        empty!(s.throats[1]); append!(s.throats[1], [sample(0.0, 2.0), sample(0.5, 1.9), sample(1.0, 1.75)])
        @test MS.throatlifetime(s, 1) == 1.0
        # the throat samples of a closed throat (radius < 0: not measured) do not count as inside the band
        empty!(s.throats[1]); append!(s.throats[1], [sample(0.0, 2.0), sample(0.5, -1.0)])
        @test MS.throatlifetime(s, 1) == 0.5
        empty!(s.throats[1])
        @test MS.throatlifetime(s, 1) == Inf
    end

    @testset "the pulse field is an ingoing shell, mirrored through the throat" begin
        WA = 1.0; WH = WA / 16
        cutp(c, side, ex, ey, ez) = MS.MouthCut(c, (0.0, 0.0, 0.0), ex, ey, ez, WA, WA - 4WH, 4WH, 1, side)
        at = MS.Atlas([cutp((-6.0, 0.0, 0.0), 0, (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0)),
                       cutp((6.0, 0.5, 0.0), 1, (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), (1.0, 0.0, 0.0))])
        p = MS.Pulse(1, 1.5, 0.02, 0.25)          # arrives at the join sphere at t = 1.5: R₀ = a + 1.5
        A = at.mouths[1]; B = at.mouths[2]
        # Π̃ = −∂_tφ of φ = F(ρ + t)/ρ at t = 0 (α = 1 far out), by central differences in t
        R0 = WA + 1.5
        F(u) = 0.02 * WA * exp(-((u - R0) / 0.25)^2)
        for rho in (R0 - 0.3, R0 - 0.1, R0, R0 + 0.2)
            x = A.c .+ (0.0, rho, 0.0)
            phi, pit = MS.pulsefield([p], at, x)
            @test phi ≈ F(rho) / rho rtol = 1e-12
            h = 1e-5; dtphi = (F(rho + h) - F(rho - h)) / (2h * rho)
            @test pit ≈ -dtphi rtol = 1e-6
        end
        # mirrored: the same profile about B (in its own frame), with the opposite sign, as the static field has
        for rho in (R0 - 0.2, R0, R0 + 0.15), k in 1:3
            dA = (A.ex, A.ey, A.ez)[k] .* rho; dB = (B.ex, B.ey, B.ez)[k] .* rho
            @test MS.pulsefield([p], at, B.c .+ dB)[1] ≈ -MS.pulsefield([p], at, A.c .+ dA)[1] rtol = 1e-12
            @test MS.pulsefield([p], at, B.c .+ dB)[2] ≈ -MS.pulsefield([p], at, A.c .+ dA)[2] rtol = 1e-12
        end
        # nothing at the join sphere, nothing far from the shell
        @test all(r -> abs(MS.pulsefield([p], at, A.c .+ (r, 0.0, 0.0))[1]) < 1e-6 * 0.02, (0.5, 0.9, 1.1))
        @test MS.pulsefield([p], at, A.c .+ (0.0, 0.0, R0 + 4 * 0.25 + 0.01)) == (0.0, 0.0)
        # its energy term is Π̃² (the gradients come from the held field the relaxation differentiates)
        x = A.c .+ (0.0, R0 - 0.1, 0.0)
        @test MS.pulseenergy([p], at, x) ≈ MS.pulsefield([p], at, x)[2]^2
        # a pulse of another wormhole is not this one's
        @test MS.pulsefield([MS.Pulse(2, 1.5, 0.02, 0.25)], at, x) == (0.0, 0.0)
    end

    @testset "pulses that cannot be laid are refused, saying why" begin
        WA = 1.0; WH = WA / 16
        cutp(c, side) = MS.MouthCut(c, (0.0, 0.0, 0.0), (1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0), WA, WA - 4WH, 4WH, 1, side)
        at = MS.Atlas([cutp((-6.0, 0.0, 0.0), 0), cutp((6.0, 0.0, 0.0), 1)])
        map = MS.GridMap(96, 0.5, 26.0, 60.0, (0.0, 0.0, 0.0))
        centres = [MS.Centre(m.c, WH, 1.5 * MS.donorreach(m)) for m in at.mouths]; notes = String[]
        boxes = MS.layout(map, centres, 32, 3, 400 << 20, notes)
        gs = MS.GridSet(BE, FT, map, boxes, MS.Params{FT}(dt = 0.01); nv = 32, centres)
        # legal: its whole path in (R₀ + 4w → 1.1a) lies on the finest level (h = a/16), 2w = 6.4 points
        @test MS.pulsecheck([MS.Pulse(1, 1.1, 0.02, 0.2)], at, gs) === nothing
        @test MS.pulsecheck(MS.Pulse[], at, gs) === nothing
        # its inner tail (R₀ − 4w) reaches the join sphere (1.1a)
        m = MS.pulsecheck([MS.Pulse(1, 0.5, 0.02, 0.3)], at, gs)
        @test m isa String && occursin("join sphere", m)
        # too thin for the coarsest spacing it crosses on its way in (fewer than 6 points across 2w)
        m = MS.pulsecheck([MS.Pulse(1, 3.0, 0.02, 0.05)], at, gs)
        @test m isa String && occursin("points across", m)
        # its outer tail reaches the other mouth
        m = MS.pulsecheck([MS.Pulse(1, 9.0, 0.02, 0.4)], at, gs)
        @test m isa String && occursin("other mouth", m)
        # starts beyond level 0's core (13 about the origin: 7 from the mouth at −6): names the farthest arrival possible
        m = MS.pulsecheck([MS.Pulse(1, 60.0, 0.02, 0.5)], at, gs)
        @test m isa String && occursin("farthest arrival", m) && occursin("4.0", m)
        # a pulse of a wormhole that does not exist
        @test occursin("no wormhole 3", MS.pulsecheck([MS.Pulse(3, 1.1, 0.02, 0.2)], at, gs))
    end

    @testset "starting data with pulses" begin
        draftp(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
        lone() = [MS.Wormhole("W", 2.0, (-20, 0, 0), (20, 0, 0))]
        paired() = [MS.Wormhole("W", 2.0, (-20, 0, 0), (20, 0, 0); spina = 0.2, spinb = 0.1)]
        @testset "a pulse that cannot be laid stops the solve, saying why" begin
            @test_throws "join sphere" MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(); wormholes = lone(), pulses = [MS.Pulse(1, 0.5, 0.02, 0.3)])
            @test_throws "no wormholes" MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(); pulses = [MS.Pulse(1, 2.0, 0.02, 0.4)])
        end
        if BACKEND_NAME == "cpu" && FT === Float64
            @testset "without pulses the data are what they were, bit for bit" begin
                # reference: SHA-256 of every grid's starting state, taken before the pulse code existed
                ref = Serialization.deserialize(joinpath(@__DIR__, "fixtures", "pulses-start-ref.jls"))
                hashes(gs) = [bytes2hex(SHA.sha256(reinterpret(UInt8, Array(g.u)))) for g in gs.grids]
                for (name, w) in (("lone", lone()), ("pair", paired()))
                    h = String[]
                    MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(atstart = (s, gs) -> append!(h, hashes(gs))); wormholes = w, pulses = MS.Pulse[])
                    @test h == ref[name]
                end
            end
        end
        if BACKEND_NAME == "metal"
            # the state just laid: χ (slot 0), φ (slot 30) and Π (slot 31) per grid, and the momentum constraint's residual
            # against the pulses' own source −8πψ⁴Π̃∂φ (Π̃ = Πψ²) and that source's size, near the mouths
            function laid(ps)
                cap = Dict{Symbol,Any}()
                function grab(s, gs)
                    us = [Array(g.u) for g in gs.grids]
                    chi = MS.gridsampler(gs, us, 1)
                    phi = MS.gridsampler(gs, [u[30g.N+1:31g.N] for (u, g) in zip(us, gs.grids)], 1)
                    pis = MS.gridsampler(gs, [u[31g.N+1:32g.N] for (u, g) in zip(us, gs.grids)], 1)
                    psi(x) = chi(x)[1]^-0.25
                    function src(x)
                        P = pis(x)[1]; P == 0 && return (0.0, 0.0, 0.0)
                        g = MS.finest(gs, x); h = g === nothing ? 1e-2 : MS.spacing(g, x)
                        d = ntuple(a -> (e = ntuple(i -> i == a ? h : 0.0, 3); (phi(x .+ e)[1] - phi(x .- e)[1]) / 2h), 3)
                        ps4 = psi(x)^4
                        (-8pi * ps4 * P * psi(x)^2) .* d
                    end
                    within(x) = any(m -> 1.3 * m.a < MS.norm3(x .- m.c) < 8, s.atlas.mouths)
                    cap[:mom] = MS.momentumnorm(gs, within, src)
                    acc = 0.0; cnt = 0
                    for g in gs.grids
                        g.map === nothing || continue
                        n = g.n
                        for k in 3:n-4, j in 3:n-4, i in 3:n-4
                            x = MS.node(g, i, j, k); within(x) || continue
                            MS.finest(gs, x) === g || continue
                            acc += sum(abs2, src(x)); cnt += 1
                        end
                    end
                    cap[:srcrms] = sqrt(acc / max(cnt, 1))
                    cap[:psi] = psi; cap[:phi] = x -> phi(x)[1]; cap[:atlas] = s.atlas
                end
                s = MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(atstart = grab); wormholes = lone(), pulses = ps)
                cap[:ham] = s.hamstart
                cap
            end
            pulse = [MS.Pulse(1, 2.0, 0.02, 0.4)]          # A = 0.02, arrival 2a, w = 0.4a (a = b/2 = 1)
            none = laid(MS.Pulse[]); with = laid(pulse)
            # the search picks the sign: −A couples to the static field's gradient the other way, and its ψ relaxes along
            # another path (a slow stretch early on that a chunk-to-chunk stall test took for the end)
            against = laid([MS.Pulse(1, 2.0, -0.02, 0.4)])
            @testset "with a pulse of either sign the data still satisfy the constraints" begin
                @info "constraints" ham_none = none[:ham] ham_pulse = with[:ham] mom_pulse = with[:mom] source = with[:srcrms] ham_against = against[:ham] mom_against = against[:mom] source_against = against[:srcrms]
                for c in (with, against)
                    @test c[:ham] <= 1.5 * none[:ham]
                    # the pulse-free data have no momentum (Ā = 0): the pulse's residual is measured against its own source
                    @test c[:srcrms] > 0
                    @test c[:mom] <= 0.1 * c[:srcrms]
                end
            end
            @testset "the ADM mass changes by the energy the pulse brings" begin
                at = with[:atlas]; Rs = 8.0; dr = 0.05
                nt, np = 24, 48
                sphere(c, R, f) = sum(begin
                        ct = -1 + (i - 0.5) * 2 / nt; st = sqrt(1 - ct^2); ph = 2pi * (j - 0.5) / np
                        f(c .+ R .* (st * cos(ph), st * sin(ph), ct))
                    end for i in 1:nt, j in 1:np) * 4pi * R^2 / (nt * np)
                dpsi(x) = with[:psi](x) - none[:psi](x)
                flux = sum(m -> sphere(m.c, Rs, x -> begin
                        n = (x .- m.c) ./ Rs
                        (dpsi(x .+ dr .* n) - dpsi(x .- dr .* n)) / 2dr
                    end), at.mouths)
                measured = -flux / 2pi
                # predicted from the seed: −½∫(Π̃² + 2∂φ_s·∂φ_p + |∂φ_p|²)ψ d³x over each mouth's shell
                predicted = 0.0
                for m in at.mouths
                    R0 = m.a + pulse[1].arrival; w = pulse[1].width; nr = 81
                    rs = range(R0 - 4w, R0 + 4w, length = nr); drr = step(rs)
                    for r in rs
                        predicted += sphere(m.c, r, x -> begin
                            pit = MS.pulsefield(pulse, at, x)[2]
                            gs_ = ntuple(a -> (e = ntuple(i -> i == a ? 0.02 : 0.0, 3); (none[:phi](x .+ e) - none[:phi](x .- e)) / 0.04), 3)
                            gp = ntuple(a -> (e = ntuple(i -> i == a ? 1e-4 : 0.0, 3); (MS.pulsefield(pulse, at, x .+ e)[1] - MS.pulsefield(pulse, at, x .- e)[1]) / 2e-4), 3)
                            (pit^2 + 2 * MS.dot3(gs_, gp) + MS.dot3(gp, gp)) * none[:psi](x)
                        end) * drr
                    end
                end
                predicted *= -0.5
                @info "ADM mass change" measured predicted
                @test sign(measured) == sign(predicted)
                @test abs(measured - predicted) <= 0.2 * abs(predicted)
            end
            @testset "a winding pair and a pulse together: both enter the data" begin
                hp = MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(); wormholes = paired()).hamstart
                hb = MS.solve(BE, FT, MS.Body[], 10, 0.002, draftp(); wormholes = paired(), pulses = pulse).hamstart
                @info "pair and pulse" pair = hp both = hb
                @test hb <= 1.5 * hp
            end
        end
    end

    if BACKEND_NAME == "metal"
        @testset "a solve can stop once the throat has left its band" begin
            # spin sets off the Ellis throat's instability early (spin.jl: χ = 0.2 starts to inflate at 0.16 film-s)
            draft(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
            w() = [MS.Wormhole("W", 2.0, (-40, 0, 0), (40, 0, 0); spina = 0.2, spinb = -0.2)]
            full = MS.solve(BE, FT, MS.Body[], 10, 0.5, draft(); wormholes = w())
            stopped = MS.solve(BE, FT, MS.Body[], 10, 0.5, draft(stopband = 0.1); wormholes = w())
            T = MS.throatlifetime(stopped, 1)
            @info "stopband" lifetime = T full = full.endt stopped = stopped.endt
            @test isfinite(T)
            @test !stopped.crashed
            @test stopped.endt < full.endt
            # it stops at the first interval's end after leaving: no more than one interval later
            dts = diff([x.t for x in stopped.throats[1]])
            @test stopped.endt <= T + maximum(dts) + 1e-9
            @test any(e -> occursin("left 10% of its starting radius", e), stopped.events)
        end
        @testset "the pulse arrives and moves the throat" begin
            draftp(; kw...) = MS.SolveOptions(; n = 96, holepoints = 6, starpoints = 7, levels = 2, boxn = 32, kw...)
            lone() = [MS.Wormhole("W", 2.0, (-20, 0, 0), (20, 0, 0))]
            p0 = MS.Pulse(1, 2.0, 0.02, 0.4)                # A = 0.02, arrival 2a, w = 0.4a (a = b/2 = 1)
            tp(amp) = [MS.Pulse(p0.wormhole, p0.arrival, amp, p0.width)]
            # to t = 3.2: past the arrival (near 2.65), before the throat's fate is called (it inflates or traps by about 3.5)
            fs = 0.32
            # the predicted arrival: the coordinate time light takes from R₀ in to the join sphere through the laid data,
            # ∫ ψ²/α dρ (ψ⁴δ the metric, α the starting lapse), averaged over 26 radii about each mouth
            arrive = Ref(NaN)
            function lighttime(s, gs)
                us = [Array(g.u) for g in gs.grids]
                chi = MS.gridsampler(gs, us, 1)
                alp = MS.gridsampler(gs, [u[17g.N+1:18g.N] for (u, g) in zip(us, gs.grids)], 1)
                ts = Float64[]
                for m in s.atlas.mouths, dx in -1:1, dy in -1:1, dz in -1:1
                    (dx, dy, dz) == (0, 0, 0) && continue
                    n = (dx, dy, dz) ./ sqrt(dx^2 + dy^2 + dz^2); R0 = MS.pulsestart(p0, m); nr = 400; dr = (R0 - m.a) / nr
                    push!(ts, sum(chi(m.c .+ (m.a + (i - 0.5) * dr) .* n)[1]^-0.5 / alp(m.c .+ (m.a + (i - 0.5) * dr) .* n)[1] for i in 1:nr) * dr)
                end
                arrive[] = sum(ts) / length(ts)
            end
            run(ps; kw...) = MS.solve(BE, FT, MS.Body[], 10, fs, draftp(; kw...); wormholes = lone(), pulses = ps)
            bare = run(MS.Pulse[]; atstart = lighttime)
            plus = run(tp(p0.amplitude)); minus = run(tp(-p0.amplitude))
            # each pulsed run's radius against the bare run's at the same sampled time: (r − r_bare)/r_bare
            rel(s) = [s.throats[1][i].radius / x.radius - 1 for (i, x) in enumerate(bare.throats[1])]
            t = [x.t for x in bare.throats[1]]
            @test all(s -> length(s.throats[1]) == length(t) && all(i -> s.throats[1][i].t == t[i], eachindex(t)), (plus, minus))
            dp = rel(plus); dm = rel(minus)
            @testset "the throat departs by more than 1% when the pulse arrives" begin
                departs(d) = (i = findfirst(x -> abs(x) > 0.01, d); i === nothing ? Inf : t[i])
                @info "arrival" predicted = arrive[] plus = departs(dp) minus = departs(dm)
                @test isfinite(arrive[])
                @test abs(departs(dp) - arrive[]) <= 0.3
                @test abs(departs(dm) - arrive[]) <= 0.3
            end
            @testset "+A and −A move it opposite ways at first" begin
                # from where each starts (the pulse's own energy sets the throat a little apart already at t = 0), at the
                # first sample where either has moved by 0.5%
                mp = dp .- dp[1]; mm = dm .- dm[1]
                i = findfirst(k -> max(abs(mp[k]), abs(mm[k])) > 0.005, eachindex(t))
                @info "opposite" t = i === nothing ? NaN : t[i] plus = i === nothing ? NaN : mp[i] minus = i === nothing ? NaN : mm[i]
                @test i !== nothing
                i === nothing || @test mp[i] * mm[i] < 0
            end
            @testset "the constraints hold through the passage" begin
                @info "hamiltonian at the end" bare = bare.hamend plus = plus.hamend minus = minus.hamend
                @test !plus.crashed && !minus.crashed
                @test plus.hamend <= 2 * bare.hamend
                @test minus.hamend <= 2 * bare.hamend
            end
        end
    end
end
