# The red dwarf's light and the planet's air under it: julia --project=julia/MographLook -e 'using Pkg; Pkg.test()'
using Test, MographLook, LinearAlgebra
const L = MographLook
lum(c) = L.luminance(c)

@testset "MographLook" begin
@testset "star photometry" begin
    @testset "Planck peaks where Wien says" begin
        for T in (3100.0, 5772.0)
            nm = 200:1.0:3000
            at = nm[argmax([L.planck(x * 1e-9, T) for x in nm])]
            @test abs(at - 2.898e6 / T) <= 2
        end
    end
    @testset "CMF areas equal for illuminant E" begin
        x, y, z = L.spectrum_to_xyz(_ -> 1.0)
        @test .97 <= x / y <= 1.03
        @test .97 <= z / y <= 1.04
    end
    @testset "6500 K nearly white, 3100 K orange-red" begin
        w = L.blackbody_rgb(6500)
        @test .93 <= w[2] / w[1] <= 1.07 && .88 <= w[3] / w[1] <= 1.1
        m = L.blackbody_rgb(3100)
        @test m[1] > m[2] > m[3]
        @test .35 <= m[2] / m[1] <= .55 && .05 <= m[3] / m[1] <= .25
        @test lum(m) ≈ 1 atol = 1e-3
        h = L.helland_squared(3100)
        @test abs(m[2] / m[1] - h[2] / h[1]) <= .12
    end
    @testset "grey atmosphere: limb at T(0), Eddington-Barbier" begin
        T = 3100.0
        i0 = L.grey_intensity(550e-9, T, 0.0)
        @test i0 ≈ L.planck(550e-9, T * .5^.25) rtol = 1e-6
        for mu in (.2, .5, 1.0)
            r = L.grey_intensity(550e-9, T, mu) / L.planck(550e-9, T * (.75 * (mu + 2 / 3))^.25)
            @test 1 <= r <= 1.25          # convex source function (Wien regime): Jensen
        end
    end
    s = L.star(3100.0)
    @testset "limb darkening: blue stronger, quadratic fits" begin
        for c in 1:3
            @test 0 <= s.limb_a[c] <= 1.8 && .3 <= s.limb_a[c] + s.limb_b[c] <= 1
            for mu in .05:.05:1
                @test abs(L.quadratic(s.limb_a[c], s.limb_b[c], mu) - L.profile(s, c, mu)) <= .03
            end
        end
        @test L.quadratic(s.limb_a[3], s.limb_b[3], .2) < L.quadratic(s.limb_a[1], s.limb_b[1], .2)
        l = L.limb(s, .1)
        @test l[3] / l[1] < s.centre[3] / s.centre[1]
    end
    @testset "disk mean is the flux, dimmer than the centre" begin
        for c in 1:3
            @test s.mean[c] ≈ s.centre[c] * (1 - s.limb_a[c] / 3 - s.limb_b[c] / 6) rtol = .03
        end
        @test lum(s.mean) ≈ 1 atol = 1e-3
        @test lum(s.centre) > 1.2
    end
    @testset "Planck ratio: spots darker and redder" begin
        spot = [L.planck_ratio(s, c, 2600.0) for c in 1:3]
        @test spot[1] < 1 && spot[3] < spot[2] < spot[1]
        for c in 1:3
            x = s.x[c]
            @test (exp(x) - 1) / (exp(x * 3100 / 2600) - 1) ≈ spot[c] atol = 1e-4
        end
    end
end

@testset "atmosphere" begin
    air = L.Air()
    Teff = 3100.0
    ratio(c, a, b) = c[a] / c[b]
    @testset "Chapman matches direct integration" begin
        for (x, deg) in ((800.0, 0.0), (800.0, 60.0), (800.0, 85.0), (800.0, 90.0), (800.0, 93.0), (5300.0, 89.0), (200.0, 95.0))
            mu = cosd(deg)
            @test .97 <= L.chapman(x, mu) / L.chapman_numeric(x, mu) <= 1.03
        end
    end
    @testset "coefficients: λ⁻⁴, weighted by the star" begin
        @test L.rayleigh(air, 440) ≈ 13.558e-6 * (550 / 440)^4 atol = 1e-9
        red = L.bands(air, 3100.0); sun = L.bands(air, 5772.0)
        @test 2.5 <= red.rayleigh[3] / red.rayleigh[1] <= 6
        for b in (red, sun), c in 1:3
            @test L.rayleigh(air, 700) * 6.371e6 <= b.rayleigh[c] <= L.rayleigh(air, 420) * 6.371e6
        end
        @test .2 <= sun.rayleigh[3] * sun.hr <= .35
    end
    @testset "band sky agrees with the full spectrum" begin
        sun = normalize([.6, 0, .8])
        for v in ([0.0, 0, 1], normalize([-1, 0, .08]), normalize([0, 1, .3]))
            rgb = L.sky_rgb(air, Teff, 1e-6, v, sun); spec = L.sky_spectral(air, Teff, 1e-6, v, sun)
            @test .85 <= ratio(rgb, 2, 1) / ratio(spec, 2, 1) <= 1.15
            @test .75 <= ratio(rgb, 3, 1) / ratio(spec, 3, 1) <= 1.25
            @test .8 <= lum(rgb) / lum(spec) <= 1.25
        end
    end
    @testset "red dwarf sky: bluer than its star at the zenith, redder at the horizon" begin
        star = L.star(Teff).mean
        sun = normalize([.5, 0, .866])
        zen = L.sky_rgb(air, Teff, 1e-6, [0.0, 0, 1], sun)
        hor = L.sky_rgb(air, Teff, 1e-6, normalize([-1, 0, .02]), sun)
        @test ratio(zen, 3, 1) > 1.5 * ratio(star, 3, 1)
        @test ratio(zen, 3, 1) < ratio(L.sky_rgb(air, 5772.0, 1e-6, [0.0, 0, 1], sun), 3, 1)
        @test ratio(hor, 3, 1) < ratio(zen, 3, 1)
    end
    @testset "the star reddens toward the horizon" begin
        hi = L.transmittance_to_space(air, 1e-6, .9); lo = L.transmittance_to_space(air, 1e-6, .03)
        @test lo[1] < hi[1] && lo[3] / lo[1] < hi[3] / hi[1]
        @test .85 <= hi[1] <= 1
        @test L.transmittance_to_space(air, 1e-6, -.2)[1] < 1e-6
    end
    @testset "limb: bright by day, peaks low, dark at night" begin
        sun = normalize([0, -.3, 1])
        limb(hkm, l) = L.radiance(air, Teff, [-3, 0, 1 + hkm / air.radius_km], [1.0, 0, 0], l)
        l5, l30, l80 = lum(limb(5, sun)), lum(limb(30, sun)), lum(limb(80, sun))
        @test l5 > l30 > l80 > 0
        @test lum(limb(10, -sun)) < .01 * lum(limb(10, sun))
        @test lum(limb(150, sun)) ≈ 0 atol = 1e-9
    end
end

@testset "tables for the renderer" begin
    path = tempname()
    L.write_tables(path; temps = 3000:50:3200)
    t = L.read_tables(path)
    @test length(t) == 5
    row = t[3]                                   # 3100 K
    s = L.star(3100.0); b = L.bands(L.Air(), 3100.0)
    @test row.teff == 3100
    @test row.centre ≈ s.centre rtol = 1e-5
    @test row.mean ≈ s.mean rtol = 1e-5
    @test row.limb_a ≈ s.limb_a rtol = 1e-5
    @test row.x ≈ s.x rtol = 1e-5
    # air coefficients per metre at unit density, haze and ozone (the renderer scales them by the planet's radius)
    @test row.rayleigh .* 6.371e6 ≈ b.rayleigh rtol = 1e-5
    @test row.mie_ext ≈ row.mie_scat ./ .9 rtol = 1e-5
end
@testset "halogen world" begin
    @test L.cl2_sigma(329.5, 298) ≈ 2.55e-19 rtol = .01               # the band peak (JPL/IUPAC)
    @test L.cl2_sigma(450, 298) ≈ 3.9e-21 rtol = .05
    @test L.cl2_sigma(500, 195) < L.cl2_sigma(500, 298)               # colder: narrower bands
    @test L.cl2_psat(172.17) ≈ 1387 rtol = .03                         # triple point
    @test L.cl2_psat(239.1) ≈ 101325 rtol = .03                        # normal boiling point
    @test L.cl2_psat(172.0) < L.cl2_psat(172.17) < L.cl2_psat(172.4)  # monotone across the triple point
    @test L.cl2_psat(172.17 - 1e-6) ≈ L.cl2_psat(172.17 + 1e-6) rtol = 1e-6   # and continuous: the solid branch starts from the liquid's own value
    w = L.HalogenWorld()
    @test L.temperature(w, 0) == 200 && L.temperature(w, 10) == 170 && L.temperature(w, 30) == 140
    @test L.temperature(w, -9) ≈ 227                                   # the lapse continues below the datum
    @test L.frost_line_km(w) ≈ (200 - 172.17) / 3 rtol = 1e-9
    @test L.frost_line_km(L.HalogenWorld(lapse_K_km = 1)) == Inf       # a tropopause still above 172.17 K: no frost anywhere
    @test L.halogen_air(w).angstrom == 0                               # the haze is grey
    # Cl₂ scatters 8.5 times an O₂ molecule's Rayleigh cross-section
    rc = L.rayleigh_coefficient(w, 0)
    @test rc.cl2 / rc.o2 ≈ 8.5 * L.cl2_density(w, 0) / (w.o2_bar * 1e5 / (1.380649e-23 * w.datum_K) * 1e-6) rtol = 1e-9
    @test rc.o2 ≈ L.rayleigh(L.halogen_air(w), 550) * 1e3 rtol = 1e-9   # per km
    @test 5.0 < L.cl2_scale_height_km(w, 0) < 6.0                      # liquid branch near datum
    @test 2.5 < L.cl2_scale_height_km(w, 12) < 3.3                     # frost zone, solid branch
    @test L.cl2_density(w, 0) ≈ .5 * 12.16e3 / (1.380649e-23 * 200) * 1e-6 rtol = .02
    # above the tropopause the mixing ratio is frozen: n falls with the air
    @test L.cl2_density(w, 25) / L.cl2_density(w, 20) ≈ exp(-5 / L.air_scale_height_km(w, 140)) rtol = 1e-6
    # σ falls with λ over the whole grid, so each k-term's g-interval is one contiguous wavelength range
    σ = [L.cl2_sigma(nm, 195.0) for nm in L.GRID]
    @test all(σ[1:end-1] .> σ[2:end]) && sortperm(σ) == reverse(eachindex(σ))
    # the k-terms reproduce the exact band transmittance of any column and any O₂ Rayleigh depth, in all three weightings
    kt = L.cl2_kterms(3100.0)
    for N in [0; 10 .^ (-4:.25:7)], τR in (0, .1, .3, 1, 3), wt in (:rgb_flat, :xyz_flat, :xyz_rayleigh)
        t = getproperty(kt, wt); ex = L.band_transmittance(3100.0, N, τR; weighting = wt)
        @test all(abs.([sum(t.w[c, :] .* exp.(-t.k[c, :] .* N .- t.r[c, :] .* τR)) for c in 1:3] .- ex) .< .01)
    end
    for wt in (:rgb_flat, :xyz_flat, :xyz_rayleigh)                    # N = 0 transmits everything
        @test all(sum(getproperty(kt, wt).w, dims = 2) .≈ 1)
        @test all(getproperty(kt, wt).r .> 0)
    end
    # blue goes first, red last
    T5 = L.band_transmittance(3100.0, 1e4)
    @test T5[3] < T5[2] < T5[1]
    p = tempname(); L.write_halogen_tables(p; temps = 3000:100:3200)
    r = L.read_halogen_tables(p)
    @test length(r) == 3 && r[2].teff == 3100
    for wt in (:rgb_flat, :xyz_flat, :xyz_rayleigh)
        @test getproperty(r[2], wt).k ≈ getproperty(kt, wt).k rtol = 1e-6
        @test getproperty(r[2], wt).w ≈ getproperty(kt, wt).w rtol = 1e-6
        @test getproperty(r[2], wt).r ≈ getproperty(kt, wt).r rtol = 1e-6
    end
end

@testset "halogen sky: k-terms against the spectrum" begin
    # the renderer's scheme (camera side in RGB, starlight in XYZ, the ratio rule) against each wavelength on its own
    # σ(λ); at datum, the zenith and the horizon, the star 20 degrees up. Compared in XYZ, before any clamp.
    w = L.HalogenWorld(); Teff = 3100.0
    sun = [cosd(20), 0, sind(20)]
    chroma(c) = c[1:2] ./ sum(c)
    for v in ([0.0, 0, 1], normalize([-1, 0, .02]))
        band = L.sky_cl2_xyz(w, Teff, 1e-6, v, sun; guard = 0); spec = L.sky_cl2_spectral_xyz(w, Teff, 1e-6, v, sun)
        @test .9 <= band[2] / spec[2] <= 1.1
        @test all(abs.(chroma(band) .- chroma(spec)) .< .01)
    end
    @testset "the guard only drops what the clamp would" begin
        # the renderer's guarded twin and the unguarded one agree in the channels that survive the clamp
        for v in ([0.0, 0, 1], normalize([-1, 0, .02]))
            guarded = L.sky_cl2(w, Teff, 1e-6, v, sun)
            free = max.(L.SRGB * L.sky_cl2_xyz(w, Teff, 1e-6, v, sun; guard = 0), 0.0)
            @test guarded[1:2] ≈ free[1:2] rtol = .01
        end
    end
    @testset "the camera-side T stays finite and in [0, 1] on a long path" begin
        L_, T = L.cl2_pass(w, Teff, 1e-6, normalize([-1, 0, .02]), sun)
        @test all(isfinite, T) && all(0 .<= T .<= 1)
    end
    @testset "twilight: the glow outlives the star" begin
        dusk = [cosd(5), 0, -sind(5)]
        zen = L.sky_cl2(w, Teff, 1e-6, [0.0, 0, 1], dusk)
        @test zen[1] > 0 && zen[3] == 0
    end
end

@testset "valley gas pools (Task 6c, Ruling DG)" begin
    w = L.HalogenWorld(); R = w.radius_km
    d = L.pool_design()
    @test d.τ_rgb[2] ≈ .3 rtol = 1e-9                                  # the design: green τ 0.3 at full thickness
    @test d.τ_rgb[3] > 5 && d.τ_rgb[1] < .05                          # the blue gone, the red through
    @test d.n_cm3 ≈ 4.28184e18 rtol = 1e-5                            # HalogenPool.DensityCm3
    p = L.Pool(top_km = .1)                                           # a full pool on the datum
    ex = p.n_cm3 - L.cl2_density(w, .05)
    # the star-side column straight up from the floor is the profile's integral, 0.95 of the full thickness
    @test L.pool_star_column(w, p, [0, 0, 1.0], [0, 0, 1.0]) ≈ ex * .095e5 / 1e20 rtol = 1e-6
    @test L.pool_star_column(w, p, [0, 0, 1 + .2 / R], [0, 0, 1.0]) == 0                    # above the top: none
    @test L.pool_density(w, nothing, 0.0) == 0
    # with no pool the pass is the air's alone, and a pool only takes light away from the camera side
    o = [0, 0, 1 + 2 / R]; sun = [cosd(60), 0, sind(60)]
    L0, T0 = L.pool_pass(w, 3100.0, o, [0.0, 0, -1], sun, 0.0; samples = 400)
    L1, T1 = L.pool_pass(w, 3100.0, o, [0.0, 0, -1], sun, 0.0; pool = p, samples = 400)
    @test all(T1 .<= T0) && T1[2] < T0[2]
    @test all(L.pool_ground(w, 3100.0, o, [0.0, 0, -1], sun, 0.0; pool = p) .<= L.pool_ground(w, 3100.0, o, [0.0, 0, -1], sun, 0.0))
    @testset "Ruling O inside a pool: the glow's star-side path is horizontal" begin
        # the star 4° below the horizon, the camera 50 m over the floor inside the layer, looking 0.5° down across it.
        # The glow's pool column must be the horizontal path's (some 260 vertical columns), not the slant out through
        # the far side of the planet (some 5,800), which would leave the layer black at dusk: the pool keeps a third of
        # the clear air's red glow here, against 2% with the far-side column.
        dusk = [0.0, cosd(4), -sind(4)]; lv = 9.436935; q = L.Pool(top_km = lv + .1)
        oi = [0, 0, 1 + (lv + .05) / R]; di = [cosd(.5), 0, -sind(.5)]
        Lp, _ = L.pool_pass(w, 3100.0, oi, di, dusk, lv; pool = q, samples = 2000)
        Lc, _ = L.pool_pass(w, 3100.0, oi, di, dusk, lv; samples = 2000)
        @test Lp[1] / Lc[1] > .2
    end
end
@testset "the star's disc at the horizon (Task 8a, Ruling DK)" begin
    w = L.HalogenWorld(); R = w.radius_km; ang = .02
    r = 1 + .05 / R; μH = -sqrt(1 - 1 / r^2); sH = sqrt(1 - μH^2)
    # the share over the horizon is the circle's segment, and the visible part's centroid stands over the horizon
    @test L.disk_up(r, μH + 2ang * sH, ang) == (1.0, μH + 2ang * sH)
    @test L.disk_up(r, μH - 2ang * sH, ang)[1] == 0
    f, μv = L.disk_up(r, μH, ang)
    @test f ≈ .5 && μv ≈ μH + 4 / (3π) * ang * sH                     # half a disc: its centroid 4/3π radii up
    f, μv = L.disk_up(r, μH - .5ang * sH, ang)
    @test f ≈ .5 + (-.5 * sqrt(.75) + asin(-.5)) / π && μv > μH
    # the centre set, a fifth of the disc still up: the ground still gets red light through the limb's long column
    # (a point star's column, along the centre, is blocked: it gave none)
    sun = [sqrt(1 - (μH - .5ang * sH)^2), 0, μH - .5ang * sH]
    o = [0, 0, 1 + 2 / R]
    t = L.pool_ground(w, 3100.0, o, [1.0, 0, -1], sun, .05)
    @test t[1] > 0
    # and the direct scatter of the air carries it smoothly through the centre's setting: no step where it sets
    Ls = [L.pool_pass(w, 3100.0, [0, 0, 1 + .1 / R], [cosd(.5), 0, -sind(.5)], [cosd(e), 0, sind(e)], 0.0;
                      glow = false, samples = 2000)[1][1] for e in (-.6, -.5, -.4)]
    @test Ls[1] > 0 && Ls[1] < Ls[2] < Ls[3]
end
end
