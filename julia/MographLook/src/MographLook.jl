"""
    MographLook

The physics behind Mograph's star and planet looks: a star's light from its temperature, and a planet's air lit by it.
The renderer reads the tables `write_tables` makes (Mograph.Controls/Preview/Bodies/look-tables.txt); per-pixel
shading stays in Metal (Bodies.metal), whose air integral `inscatter!` here mirrors, so the tests check the shader's
own model against the full spectrum.

Star: Planck's law seen through the CIE 1931 2° observer (Wyman, Sloan and Shirley's 2013 multi-lobe fit) in linear
sRGB; limb darkening from the grey (Eddington) atmosphere T⁴(τ) = ¾ Teff⁴ (τ + ⅔), fitted per channel to the quadratic
law I(μ)/I(1) = 1 − a(1 − μ) − b(1 − μ)².

Air: Bruneton's Earth values, spectrally extended — Rayleigh 13.558e-6 m⁻¹ at 550 nm (λ⁻⁴, H 8 km); Mie 3.996e-6 m⁻¹ at
550 nm (Ångström 0.8, albedo 0.9, H 1.2 km, Cornette–Shanks g 0.8); ozone's Chappuis band (2.3e-6 m⁻¹ near 590 nm,
25 ± 15 km). Each of the shader's three bands gets the coefficient weighted by the star's own emergent spectrum,
β_c = RGB_c[S β] / RGB_c[S]. Optical depths toward the star use the Chapman function.
"""
module MographLook

using LinearAlgebra, Printf

export planck, star, Air, bands, write_tables, read_tables
export HalogenWorld, cl2_sigma, cl2_psat, cl2_density, cl2_kterms, band_transmittance, write_halogen_tables, read_halogen_tables, sky_cl2, sky_cl2_xyz, rayleigh_coefficient, frost_line_km, temperature

const C2 = 1.438777e-2                       # hc/k (m K)
const CHANNEL_NM = (610.0, 550.0, 465.0)      # the wavelengths each channel stands for (the engine's Doppler bands)
const LO, HI, STEP = 360.0, 830.0, 5.0        # the visible range (nm)
const GRID = LO:STEP:HI

# ── colour ──
"Spectral radiance B_λ(T), W sr⁻¹ m⁻³ (λ in metres)."
function planck(λ, T)
    c1 = 2 * 6.62607015e-34 * 299792458.0^2
    x = C2 / (λ * T)
    x > 700 ? 0.0 : c1 / λ^5 / expm1(x)
end

g(x, μ, s1, s2) = (t = (x - μ) / (x < μ ? s1 : s2); exp(-.5t^2))
"CIE 1931 colour-matching functions at λ (nm), Wyman–Sloan–Shirley multi-lobe fit."
cmf(nm) = (1.056g(nm, 599.8, 37.9, 31.0) + .362g(nm, 442.0, 16.0, 26.7) - .065g(nm, 501.1, 20.4, 26.2),
           .821g(nm, 568.8, 46.9, 40.5) + .286g(nm, 530.9, 16.3, 31.1),
           1.217g(nm, 437.0, 11.8, 36.0) + .681g(nm, 459.0, 26.0, 13.8))

function spectrum_to_xyz(S)
    x = y = z = 0.0
    for nm in GRID
        s = S(nm); a, b, c = cmf(nm)
        x += s * a; y += s * b; z += s * c
    end
    (x * STEP, y * STEP, z * STEP)
end
xyz_to_srgb((x, y, z)) = [3.2406x - 1.5372y - .4986z, -.9689x + 1.8758y + .0415z, .0557x - .2040y + 1.0570z]
"A spectrum's linear sRGB (D65 white; out-of-gamut components clamped to 0)."
spectrum_to_rgb(S) = max.(xyz_to_srgb(spectrum_to_xyz(S)), 0.0)
luminance(c) = .2126c[1] + .7152c[2] + .0722c[3]
"A blackbody's colour at unit luminance."
blackbody_rgb(T) = (c = spectrum_to_rgb(nm -> planck(nm * 1e-9, T)); c ./ luminance(c))

"Kerr.metal's own `blackbody(T)` (Helland's fit, squared), for comparison."
function helland_squared(T)
    T = clamp(T, 1000, 40000) / 100
    r = T <= 66 ? 1.0 : clamp(1.292936 * (T - 60)^-.1332047, 0, 1)
    gg = T <= 66 ? clamp(.3900816log(T) - .6318414, 0, 1) : clamp(1.1298909 * (T - 60)^-.0755148, 0, 1)
    b = T >= 66 ? 1.0 : T <= 19 ? 0.0 : clamp(.5432068log(T - 10) - 1.1962541, 0, 1)
    [r^2, gg^2, b^2]
end

# ── the star ──
"Emergent intensity at λ from a grey atmosphere at μ: ∫ B(T(μ s)) e⁻ˢ ds, T⁴(τ) = ¾ Teff⁴ (τ + ⅔)."
function grey_intensity(λ, Teff, μ)
    T(τ) = Teff * (.75 * (τ + 2 / 3))^.25
    μ <= 1e-9 && return planck(λ, T(0.0))
    n = 1200; h = 60.0 / n; sum = 0.0
    for i in 0:n
        s = i * h; w = i == 0 || i == n ? 1 : isodd(i) ? 4 : 2
        sum += w * planck(λ, T(μ * s)) * exp(-s)
    end
    sum * h / 3
end

const FLUX = Dict{Float64,Dict{Float64,Float64}}()
const FLUX_LOCK = ReentrantLock()
"The emergent flux spectrum F_λ/π = 2∫ I μ dμ on the visible grid (cached per Teff)."
function flux_spectrum(Teff)
    f = lock(FLUX_LOCK) do
        get!(FLUX, Float64(Teff)) do
            d = Dict{Float64,Float64}()
            for nm in GRID
                n = 20; sum = 0.0
                for k in 0:n
                    μ = k / n; w = k == 0 || k == n ? 1 : isodd(k) ? 4 : 2
                    sum += w * grey_intensity(nm * 1e-9, Teff, μ) * μ
                end
                d[nm] = 2sum / 3n
            end
            d
        end
    end
    nm -> get(f, Float64(nm), 0.0)
end

quadratic(a, b, μ) = (u = 1 - μ; 1 - a * u - b * u^2)

"A star's disk: centre and mean radiance (the mean disk at unit luminance), quadratic limb coefficients per channel,
x_c = c₂/(λ_c Teff) for the Planck ratio, and the grey atmosphere's own profile (for checks)."
struct Star
    teff::Float64
    centre::Vector{Float64}
    mean::Vector{Float64}
    limb_a::Vector{Float64}
    limb_b::Vector{Float64}
    x::Vector{Float64}
    mus::Vector{Float64}
    rgb::Vector{Vector{Float64}}
end

function star(Teff)
    n = 41
    mus = [(k - 1) / (n - 1) for k in 1:n]
    rgb = [spectrum_to_rgb(nm -> grey_intensity(nm * 1e-9, Teff, μ)) for μ in mus]
    centre = rgb[end]
    mean = zeros(3)
    for k in 2:n
        mean .+= (rgb[k] .* mus[k] .+ rgb[k-1] .* mus[k-1]) .* (mus[k] - mus[k-1])
    end
    unit = luminance(mean)
    a = zeros(3); b = zeros(3)
    for c in 1:3                                # least squares weighted by μ (each annulus by its projected area)
        s11 = s12 = s22 = r1 = r2 = 0.0
        for k in 1:n
            u = 1 - mus[k]; w = max(mus[k], .02); y = 1 - rgb[k][c] / centre[c]
            s11 += w * u^2; s12 += w * u^3; s22 += w * u^4; r1 += w * u * y; r2 += w * u^2 * y
        end
        det = s11 * s22 - s12^2
        a[c] = (r1 * s22 - r2 * s12) / det; b[c] = (s11 * r2 - s12 * r1) / det
    end
    Star(Teff, centre ./ unit, mean ./ unit, a, b, [C2 / (l * 1e-9 * Teff) for l in CHANNEL_NM], mus, [v ./ unit for v in rgb])
end

function limb(s::Star, μ)
    f = clamp(μ, 0, 1) * (length(s.mus) - 1); k = min(floor(Int, f), length(s.mus) - 2)
    s.rgb[k+1] .+ (s.rgb[k+2] .- s.rgb[k+1]) .* (f - k)
end
profile(s::Star, c, μ) = limb(s, μ)[c] / s.centre[c]
planck_ratio(s::Star, c, T) = expm1(s.x[c]) / expm1(s.x[c] * s.teff / T)

# ── the air ──
Base.@kwdef mutable struct Air
    radius_km::Float64 = 6371; top_km::Float64 = 100; rayleigh_h_km::Float64 = 8; mie_h_km::Float64 = 1.2
    density::Float64 = 1; haze::Float64 = 1; mie_g::Float64 = .8; mie_albedo::Float64 = .9; angstrom::Float64 = .8
    ozone::Float64 = 1; ozone_peak_km::Float64 = 25; ozone_half_km::Float64 = 15; multi::Float64 = 1; star_angle::Float64 = .02
end
rayleigh(a::Air, nm) = 13.558e-6 * (550 / nm)^4 * a.density
mie_scatter(a::Air, nm) = 3.996e-6 * (550 / nm)^a.angstrom * a.haze * a.density
mie_extinction(a::Air, nm) = mie_scatter(a, nm) / a.mie_albedo
ozone_absorption(a::Air, nm) = (t = (nm - 590) / (nm < 590 ? 52 : 60); 2.3e-6 * exp(-.5t^2) * a.ozone)

"The shader's three-band air (coefficients per planet radius, lengths in planet radii)."
Base.@kwdef struct Bands
    rayleigh::Vector{Float64}; mie_scat::Vector{Float64}; mie_ext::Vector{Float64}; ozone::Vector{Float64}
    top::Float64; hr::Float64; hm::Float64; g::Float64; ozone_c::Float64; ozone_w::Float64; ms::Float64
end

"One coefficient's band means over the star's emergent spectrum, per metre."
function band(β, Teff)
    flux = flux_spectrum(Teff)
    s = xyz_to_srgb(spectrum_to_xyz(flux)); w = xyz_to_srgb(spectrum_to_xyz(nm -> flux(nm) * β(nm)))
    max.([s[c] > 1e-12 * s[2] ? w[c] / s[c] : β(CHANNEL_NM[c]) for c in 1:3], 0.0)
end

function bands(a::Air, Teff)
    k = a.radius_km * 1000
    Bands(rayleigh = band(nm -> rayleigh(a, nm), Teff) .* k, mie_scat = band(nm -> mie_scatter(a, nm), Teff) .* k,
          mie_ext = band(nm -> mie_extinction(a, nm), Teff) .* k, ozone = band(nm -> ozone_absorption(a, nm), Teff) .* k,
          top = 1 + a.top_km / a.radius_km, hr = a.rayleigh_h_km / a.radius_km, hm = a.mie_h_km / a.radius_km, g = a.mie_g,
          ozone_c = a.ozone_peak_km / a.radius_km, ozone_w = a.ozone_half_km / a.radius_km, ms = a.multi)
end

"e^(y²) erfc(y), y ≥ 0: Abramowitz and Stegun 7.1.26 below 2.5, the asymptotic series above (as the shader)."
function erfcx(y)
    if y >= 2.5
        q = 1 / (2y^2)
        return (1 - q * (1 - 3q * (1 - 5q * (1 - 7q)))) / (y * sqrt(π))
    end
    t = 1 / (1 + .3275911y)
    t * (.254829592 + t * (-.284496736 + t * (1.421413741 + t * (-1.453152027 + t * 1.061405429))))
end
"Ch(x, μ): optical depth to space from x scale heights out, zenith cosine μ, in units of n(x) H."
function chapman(x, μ)
    μ >= 0 && return sqrt(π * x / 2) * erfcx(sqrt(x / 2) * μ)
    x0 = x * sqrt(1 - μ^2)
    2sqrt(π * x0 / 2) * exp(x - x0) - chapman(x, -μ)
end
function chapman_numeric(x, μ)
    sum = 0.0; h = .01; s = h / 2
    while true
        r = sqrt(x^2 + s^2 + 2x * s * μ)
        (r - x > 60 && s > -2x * μ) && break
        sum += exp(x - r) * h; s += h
    end
    sum
end
"∫ exp(−(r(s) − 1)/H) ds to space from radius r along μ (planet radii); Inf into the ground."
function optical_depth(r, μ, H)
    x = r / H
    μ >= 0 && return H * exp(-(r - 1) / H) * sqrt(π * x / 2) * erfcx(sqrt(x / 2) * μ)
    r0 = r * sqrt(1 - μ^2)
    r0 < 1 && return Inf
    H * (2exp(-(r0 - 1) / H) * sqrt(π * r0 / H / 2) - exp(-(r - 1) / H) * sqrt(π * x / 2) * erfcx(sqrt(x / 2) * -μ))
end
function ozone_column(h, c, w)
    h <= c - w && return w
    h >= c + w && return 0.0
    below = h < c ? (h - c + w)^2 / 2w : w - (c + w - h)^2 / 2w
    w - below
end
function transmit(a::Bands, r, μ)
    r >= a.top && return ones(3)
    tr = optical_depth(r, μ, a.hr); isinf(tr) && return zeros(3)
    tm = optical_depth(r, μ, a.hm)
    rl = 1 + a.ozone_c; ml = r < rl ? sqrt(max(0, 1 - r^2 / rl^2 * (1 - μ^2))) : μ
    to = ozone_column(r - 1, a.ozone_c, a.ozone_w) / max(ml, .05)
    exp.(-(a.rayleigh .* tr .+ a.mie_ext .* tm .+ a.ozone .* to))
end
function disk_above(r, μ, ang)
    μH = -sqrt(max(0, 1 - 1 / r^2)); sinH = sqrt(max(1e-6, 1 - μH^2))
    clamp((μ - μH) / (2ang * sinH) + .5, 0, 1)
end
phase_r(c) = 3 / 16π * (1 + c^2)
phase_m(c, g) = 3 / 8π * (1 - g^2) * (1 + c^2) / ((2 + g^2) * (1 + g^2 - 2g * c)^1.5)

"Single (and roughly multiple) scattering along o + t d for t in [t0, t1], lit by irradiance E from l — the shader's
`airScatter`. Adds to L and multiplies T."
function inscatter!(L, T, a::Bands, o, d, t0, t1, l, E, ang)
    N = 16
    tc = clamp(-dot(o, d), t0, t1); μ = dot(d, l); pr = phase_r(μ); pm = phase_m(μ, a.g); prev = t0
    for k in 1:2N
        f = k <= N ? 1 - k / N : (k - N) / N
        t = k <= N ? tc - (tc - t0) * f^2 : tc + (t1 - tc) * f^2
        dt = t - prev; dt <= 0 && (prev = t; continue)
        x = o .+ d .* ((prev + t) / 2); prev = t
        r = norm(x); h = r - 1
        rr = exp(-h / a.hr); rm = exp(-h / a.hm); ro = max(0, 1 - abs(h - a.ozone_c) / a.ozone_w)
        ext = a.rayleigh .* rr .+ a.mie_ext .* rm .+ a.ozone .* ro
        step = exp.(-ext .* dt)
        μS = dot(x, l) / r
        sun = transmit(a, r, μS) .* disk_above(r, μS, ang)
        scat = a.rayleigh .* (rr * pr) .+ a.mie_scat .* (rm * pm)
        col = a.rayleigh .* (a.hr * rr) .+ a.mie_scat .* (a.hm * rm)
        lit = clamp((μS + .15) / 1.15, 0, 1)
        ms = (a.rayleigh .* rr .+ a.mie_scat .* rm) .* (1 .- exp.(-col)) .* (lit * a.ms / 4π)
        src = (scat .* sun .+ ms) .* E
        w = [ext[c] > 1e-9 ? (1 - step[c]) / ext[c] : dt for c in 1:3]
        L .+= T .* src .* w; T .*= step
    end
end
function chord(a::Bands, o, d)
    b = dot(o, d); c = dot(o, o) - a.top^2; disc = b^2 - c
    disc <= 0 && return nothing
    s = sqrt(disc); t0 = max(-b - s, 0.0); t1 = -b + s
    t1 <= 0 && return nothing
    dg = b^2 - (dot(o, o) - 1)
    if dg > 0
        tg = -b - sqrt(dg); tg > 0 && (t1 = min(t1, tg))
    end
    t1 > t0 ? (t0, t1) : nothing
end
"The air's radiance along dir from cam (planet radii, centre at the origin), lit from sun by a star of unit mean disk."
function radiance(air::Air, Teff, cam, dir, sun)
    a = bands(air, Teff); d = normalize(dir); L = zeros(3); T = ones(3)
    ch = chord(a, cam, d)
    ch === nothing || inscatter!(L, T, a, cam, d, ch..., normalize(sun), star(Teff).mean, air.star_angle)
    L
end
sky_rgb(air::Air, Teff, alt, view, sun) = radiance(air, Teff, [0, 0, 1 + alt], view, sun)
"The same sky with each wavelength scattered on its own, then seen through the CIE observer."
function sky_spectral(air::Air, Teff, alt, view, sun)
    o = [0, 0, 1 + alt]; d = normalize(view); l = normalize(sun)
    flux = flux_spectrum(Teff); k = luminance(star(Teff).mean) / luminance(spectrum_to_rgb(flux))
    base = bands(air, Teff); scale = air.radius_km * 1000
    rad = Dict{Float64,Float64}()
    for nm in GRID
        a = Bands(rayleigh = fill(rayleigh(air, nm) * scale, 3), mie_scat = fill(mie_scatter(air, nm) * scale, 3),
                  mie_ext = fill(mie_extinction(air, nm) * scale, 3), ozone = fill(ozone_absorption(air, nm) * scale, 3),
                  top = base.top, hr = base.hr, hm = base.hm, g = base.g, ozone_c = base.ozone_c, ozone_w = base.ozone_w, ms = base.ms)
        L = zeros(3); T = ones(3); ch = chord(a, o, d)
        ch === nothing || inscatter!(L, T, a, o, d, ch..., l, fill(flux(nm) * k, 3), air.star_angle)
        rad[nm] = L[1]
    end
    spectrum_to_rgb(nm -> rad[nm])
end
transmittance_to_space(air::Air, h, μ) = transmit(bands(air, 3100.0), 1 + h, μ)

# ── tables for the renderer ──
const COLUMNS = "teff centre(3) mean(3) limb_a(3) limb_b(3) x(3) rayleigh(3) mie_scat(3) mie_ext(3) ozone(3)"

"""
    write_tables(path; temps = 2000:25:12000)

One row per temperature: the star's photometry and the air's band coefficients per metre at the ground for unit
density, haze and ozone (Earth's air; the renderer scales them by the layer's settings and the planet's radius).
"""
function write_tables(path; temps = 2000:25:12000)
    unit = Air(radius_km = 1e-3)                           # per metre
    rows = Vector{String}(undef, length(temps))
    Threads.@threads for i in eachindex(temps)
        T = Float64(temps[i]); s = star(T); b = bands(unit, T)
        v = vcat(T, s.centre, s.mean, s.limb_a, s.limb_b, s.x, b.rayleigh, b.mie_scat, b.mie_ext, b.ozone)
        rows[i] = join((@sprintf("%.9g", x) for x in v), ' ')
    end
    open(path, "w") do io
        println(io, "# mograph-look-tables/1 — written by julia/MographLook (write_tables); do not edit")
        println(io, "# columns: ", COLUMNS)
        foreach(r -> println(io, r), rows)
    end
    path
end

function read_tables(path)
    map(filter(l -> !isempty(l) && l[1] != '#', readlines(path))) do l
        v = parse.(Float64, split(l))
        (teff = v[1], centre = v[2:4], mean = v[5:7], limb_a = v[8:10], limb_b = v[11:13], x = v[14:16],
         rayleigh = v[17:19], mie_scat = v[20:22], mie_ext = v[23:25], ozone = v[26:28])
    end
end

include("Halogen.jl")

end
