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
end
