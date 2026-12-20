# The chlorine world: Cl₂'s absorption, its vapour pressure, the atmosphere's Cl₂ profile, and the correlated-k terms
# that let the renderer treat a Cl₂ column per colour channel (included from MographLook.jl, which has the colour pipeline).
#
# Units: σ in cm²; a k-term's k in 1e-20 cm² and a column N in 1e20 cm⁻², so τ = k·N and the renderer's tables are
# well-scaled floats; densities in cm⁻³; heights in km.

const KB = 1.380649e-23                         # J/K
const RGAS = 8.314462618                        # J/(mol K)
const M_O2 = 31.998 * 1.66053906660e-27         # kg
const CL2_TRIPLE_T = 172.17                     # K (the literature's triple point pressure is 1.387 kPa; the fit gives 1.3716)
const CL2_A, CL2_B, CL2_C = 14.2483, 2087.76, 22.32 # ln P[kPa] = A − B/(T − C), the liquid branch
const CL2_DH_FUS = 6406.0                       # J/mol

"""
    cl2_sigma(nm, T) -> cm²

Cl₂ absorption cross-section, Maric et al. (1993), as JPL and IUPAC recommend: two Gaussians in ln λ (the 330 nm band
and the weak 406 nm one) whose width follows the vibrational population, α = tanh(402.7/T): colder gas has narrower
bands. T is clamped to the fit's range, 195–300 K; past 550 nm the formula's tail stands.
"""
function cl2_sigma(nm, T)
    α = tanh(402.7 / clamp(T, 195, 300))
    1e-20 * sqrt(α) * (27.3 * exp(-99.0 * α * log(329.5 / nm)^2) + .932 * exp(-91.5 * α * log(406.5 / nm)^2))
end

"d ln P/dT of the liquid branch, 1/K."
dlnp_liquid(T) = CL2_B / (T - CL2_C)^2
"Sublimation enthalpy (J/mol): the fit's vaporisation enthalpy at the triple point (Clausius–Clapeyron) plus the fusion enthalpy."
cl2_dh_sub() = RGAS * CL2_TRIPLE_T^2 * dlnp_liquid(CL2_TRIPLE_T) + CL2_DH_FUS
"d ln P/dT, 1/K: liquid above the triple point, solid (ΔH_sub / R T²) below."
dlnpsat(T) = T >= CL2_TRIPLE_T ? dlnp_liquid(T) : cl2_dh_sub() / (RGAS * T^2)

"""
    cl2_psat(T) -> Pa

Cl₂ vapour pressure. Liquid (T ≥ 172.17 K): the NIST/Chemeo fit ln P[kPa] = 14.2483 − 2087.76/(T − 22.32). Solid
below: Clausius–Clapeyron from the triple point (172.17 K) with ΔH_sub = ΔH_vap(T_tp) + ΔH_fus, the
vaporisation enthalpy taken from the fit's own slope there. The solid branch starts from the liquid fit's own value
at 172.17 K (1.3716 kPa, 1% under the literature's 1.387), so the curve is continuous.
"""
function cl2_psat(T)
    liquid(T) = 1e3 * exp(CL2_A - CL2_B / (T - CL2_C))
    T >= CL2_TRIPLE_T && return liquid(T)
    liquid(CL2_TRIPLE_T) * exp(-cl2_dh_sub() / RGAS * (1 / T - 1 / CL2_TRIPLE_T))
end

"""
    HalogenWorld

A rocky O₂ world with chlorine vapour: datum temperature `datum_K` falling at `lapse_K_km` to a tropopause at
`trop_km`, isothermal above. Cl₂ is `humidity` times saturated up to the tropopause (a cold trap), then its mixing
ratio is frozen and it falls with the air.
"""
Base.@kwdef struct HalogenWorld
    radius_km::Float64 = 3390.0; g::Float64 = 3.71; o2_bar::Float64 = .8
    datum_K::Float64 = 200.0; lapse_K_km::Float64 = 3.0; trop_km::Float64 = 20.0; humidity::Float64 = .5
end

"Temperature (K) at height z_km: the lapse (continued below the datum) to the tropopause, then constant."
temperature(w::HalogenWorld, z_km) = w.datum_K - w.lapse_K_km * min(z_km, w.trop_km)
"Pressure scale height kT/(m g) of the O₂ air at temperature T (km)."
air_scale_height_km(w::HalogenWorld, T) = KB * T / (M_O2 * w.g) / 1e3
"Altitude (km) where the air falls to the Cl₂ triple-point temperature: frost above, liquid basins below (`Inf` if the tropopause stays warmer)."
frost_line_km(w::HalogenWorld) = temperature(w, w.trop_km) > CL2_TRIPLE_T ? Inf : (w.datum_K - CL2_TRIPLE_T) / w.lapse_K_km

"Cl₂ number density (cm⁻³) at height z_km."
function cl2_density(w::HalogenWorld, z_km)
    n(T) = w.humidity * cl2_psat(T) / (KB * T) * 1e-6
    z_km <= w.trop_km && return n(temperature(w, z_km))
    n(temperature(w, w.trop_km)) * exp(-(z_km - w.trop_km) / air_scale_height_km(w, temperature(w, w.trop_km)))
end

"Cl₂ density scale height −n/(dn/dz) (km): the vapour pressure's fall with T less the 1/T of the gas law, over the lapse."
function cl2_scale_height_km(w::HalogenWorld, z_km)
    z_km > w.trop_km && return air_scale_height_km(w, temperature(w, w.trop_km))
    T = temperature(w, z_km)
    1 / ((dlnpsat(T) - 1 / T) * w.lapse_K_km)
end

"The vertical Cl₂ column (cm⁻²) from height z_km to space."
function cl2_column(w::HalogenWorld, z_km = 0.0)
    # piecewise Simpson, 0.1 km panels to 200 km (the density is down by 1e-6 or more there)
    n = round(Int, (200 - z_km) / .1); n += isodd(n); h = (200 - z_km) / n * 1e5     # cm
    s = 0.0
    for i in 0:n
        s += (i == 0 || i == n ? 1 : isodd(i) ? 4 : 2) * cl2_density(w, z_km + (200 - z_km) * i / n)
    end
    s * h / 3
end

# ── the colour channels' view of a Cl₂ column ──
const SRGB = [3.2406 -1.5372 -.4986; -.9689 1.8758 .0415; .0557 -.2040 1.0570]    # `xyz_to_srgb`
const SRGB_INV = inv(SRGB)

"""
Each channel's weight on the 5 nm grid, normalised to 1, in one of three weightings:
- `:rgb_flat`: the star's flux times the channel's sensitivity, the CIE observer in linear sRGB as `band` uses it with
  the negative lobes dropped (a transmittance folded into the ray state must stay a mean over positive weights);
- `:xyz_flat`: the star's flux times x̄, ȳ, z̄, which are all non-negative, so the band means are exact for the star's own light;
- `:xyz_rayleigh`: the same with the (550/λ)⁴ of the scattering, for light that scattered before the Cl₂.
"""
function channel_weights(teff, weighting)
    flux = flux_spectrum(teff)
    wt = zeros(3, length(GRID))
    for (i, nm) in enumerate(GRID)
        sens = weighting === :rgb_flat ? max.(xyz_to_srgb(cmf(nm)), 0.0) : collect(cmf(nm))
        wt[:, i] .= sens .* flux(nm) .* (weighting === :xyz_rayleigh ? (550 / nm)^4 : 1.0)
    end
    wt ./ sum(wt, dims = 2)
end

"""
    band_transmittance(teff, N, τR = 0.0; weighting = :rgb_flat, T = 195.0) -> [c₁, c₂, c₃]

The exact spectral integral: each channel's weighted mean of e^(−σ(λ,T) N − τR (550/λ)⁴) over the grid (weightings as
`channel_weights`), for a Cl₂ column N in 1e20 cm⁻² and an O₂ Rayleigh optical depth τR at 550 nm.
"""
function band_transmittance(teff, N, τR = 0.0; weighting = :rgb_flat, T = 195.0)
    wt = channel_weights(teff, weighting)
    τ = [cl2_sigma(nm, T) * 1e20 * N + τR * (550 / nm)^4 for nm in GRID]
    [sum(wt[c, :] .* exp.(-τ)) for c in 1:3]
end

"Gauss–Legendre nodes and weights on [-1, 1] (Golub–Welsch)."
function gauss_legendre(n)
    β = [i / sqrt(4i^2 - 1) for i in 1:n-1]
    e = eigen(SymTridiagonal(zeros(n), β))
    e.values, 2 .* e.vectors[1, :] .^ 2
end

"The k-distribution: k(g) at each g in `gs`, the grid's σ sorted ascending (log-linear between the bin centres in g)."
function k_at(g, lnσ, gs)
    map(gs) do x
        i = clamp(searchsortedlast(g, x), 1, length(g) - 1)
        exp(lnσ[i] + clamp((x - g[i]) / (g[i+1] - g[i]), 0, 1) * (lnσ[i+1] - lnσ[i]))
    end
end

"Gauss–Legendre nodes and weights on g ∈ [0, 1], n[i] points on [b[i], b[i+1]]."
function g_nodes(b, n)
    nodes = Float64[]; wts = Float64[]
    for i in eachindex(n)
        x, wx = gauss_legendre(n[i]); a, c = b[i], b[i+1]
        append!(nodes, (x .+ 1) ./ 2 .* (c - a) .+ a); append!(wts, wx ./ 2 .* (c - a))
    end
    nodes, wts
end

"The mean of ρ over g ∈ [lo, hi], where bin i of the sorted grid covers g ∈ [cum[i-1], cum[i]] (cum[0] = 0)."
function interval_mean(cum, ρ, lo, hi)
    s = 0.0; a = 0.0
    for i in eachindex(cum)
        s += max(0.0, min(cum[i], hi) - max(a, lo)) * ρ[i]; a = cum[i]
    end
    s / (hi - lo)
end

"""
    cl2_kterms(teff; T = 195.0, K = 8)

Correlated-k terms: for each channel and each of the three weightings of `channel_weights`, K triples (k, w, r) with

    T_c(N, τR) ≈ Σⱼ w[c,j] exp(−k[c,j] N − r[c,j] τR),

k in 1e-20 cm², N the Cl₂ column in 1e20 cm⁻², τR the O₂ Rayleigh optical depth at 550 nm. The grid's σ(λ) is sorted
ascending (σ falls with λ over the whole grid, so that is the grid backwards) and the channel weights accumulate to
g ∈ [0, 1], so T_c(N) = ∫₀¹ e^(−k(g) N) dg, and K Gauss–Legendre points integrate it (k_j = k(g_j), w_j = the point's
weight in g). Each term's g-interval (the intervals cut at the running sums of w) is one contiguous wavelength range;
r_j is the mean of (550/λ)⁴ over it, with the channel's weights, which carries the Rayleigh extinction along with the
Cl₂ in the same basis. The k(g) of a channel climbs gently over most of g and then jumps at the top (the blue the red
channel still sees), so the points sit on two or three g-panels, [0, b₁], [b₁, b₂], [b₂, 1]; the panel edges and counts
are picked from a short list, by the smallest worst error against the exact transmittance for N from 1e-4 to 1e7 and
τR ∈ {0, .1, .3, 1, 3}. K = 6 is not enough for 0.01 at 3100 K; 8 is. Returns
`(rgb_flat = (k = 3×K, w, r), xyz_flat = (k, w, r), xyz_rayleigh = (k, w, r))`.
"""
function cl2_kterms(teff; T = 195.0, K = 8)
    key = (Float64(teff), Float64(T), K)
    lock(KTERMS_LOCK) do
        get!(KTERMS, key) do
            kterms(teff, T, K)
        end
    end
end
const KTERMS = Dict{Tuple{Float64,Float64,Int},Any}()
const KTERMS_LOCK = ReentrantLock()

function kterms(teff, T, K)
    σ = [cl2_sigma(nm, T) * 1e20 for nm in GRID]
    order = sortperm(σ); lnσ = log.(σ[order]); ρ = [(550 / nm)^4 for nm in GRID][order]
    cols = [0; 10 .^ (-4:.125:7)]; taus = (0.0, .1, .3, 1.0, 3.0)
    out = map((:rgb_flat, :xyz_flat, :xyz_rayleigh)) do weighting
        wt = channel_weights(teff, weighting)[:, order]
        cum = cumsum(wt, dims = 2); g = cum .- wt ./ 2                       # bin ends and centres in g, per channel
        exact = [[sum(wt[c, :] .* exp.(-σ[order] .* N .- ρ .* τ)) for c in 1:3] for N in cols, τ in taus]
        best = (Inf, nothing)
        for b1 in (.3, .5, .6, .7, .8, .85, .9, .95), b2 in (.96, .97, .98, .99, .995, .998, 1.0), n1 in 1:K-1, n2 in 1:K-n1
            n3 = K - n1 - n2
            (b2 <= b1 || (b2 == 1.0) != (n3 == 0)) && continue
            nodes, gw = b2 == 1.0 ? g_nodes((0, b1, 1), (n1, n2)) : g_nodes((0, b1, b2, 1), (n1, n2, n3))
            edges = [0.0; cumsum(gw)]; edges[end] = 1.0
            k = reduce(vcat, (k_at(g[c, :], lnσ, nodes)' for c in 1:3))
            r = reduce(vcat, ([interval_mean(cum[c, :], ρ, edges[j], edges[j+1]) for j in 1:K]' for c in 1:3))
            e = 0.0
            for (i, N) in enumerate(cols), (j, τ) in enumerate(taus)
                ex = exact[i, j]
                for c in 1:3
                    e = max(e, abs(sum(gw .* exp.(-k[c, :] .* N .- r[c, :] .* τ)) - ex[c]))
                end
            end
            e < best[1] && (best = (e, (k = k, w = repeat(gw', 3), r = r)))
        end
        best[2]
    end
    (rgb_flat = out[1], xyz_flat = out[2], xyz_rayleigh = out[3])
end

"The transmittance of a Cl₂ column N (1e20 cm⁻²) with O₂ Rayleigh depth τR (at 550 nm) in the three channels from a set of k-terms."
kterm_transmittance(t, N, τR = 0.0) = [sum(t.w[c, :] .* exp.(-t.k[c, :] .* N .- t.r[c, :] .* τR)) for c in 1:3]

# ── tables for the renderer ──
const HALOGEN_COLUMNS = "teff, then for each of rgb_flat, xyz_flat, xyz_rayleigh: k(3K) w(3K) r(3K), each channel-major (channel 1's K values, then 2's, then 3's); k in 1e-20 cm², column N in 1e20 cm⁻², O₂ Rayleigh depth τR at 550 nm, T_c = Σⱼ w exp(−k N − r τR)"

"""
    write_halogen_tables(path; temps = 2000:100:12000, K = 8)

One row per star temperature: the k-terms of the three channels in the three weightings (see `cl2_kterms`).
The header carries K.
"""
function write_halogen_tables(path; temps = 2000:100:12000, K = 8)
    rows = Vector{String}(undef, length(temps))
    Threads.@threads for i in eachindex(temps)
        T = Float64(temps[i]); kt = cl2_kterms(T; K)
        v = vcat(T, (vec(permutedims(getproperty(getproperty(kt, wt), f))) for wt in (:rgb_flat, :xyz_flat, :xyz_rayleigh) for f in (:k, :w, :r))...)
        rows[i] = join((@sprintf("%.9g", x) for x in v), ' ')
    end
    open(path, "w") do io
        println(io, "# mograph-halogen-tables/1 K=$K")
        println(io, "# columns: ", HALOGEN_COLUMNS)
        foreach(r -> println(io, r), rows)
    end
    path
end

function read_halogen_tables(path)
    lines = readlines(path)
    K = parse(Int, match(r"K=(\d+)", first(lines)).captures[1])
    m(v, i) = permutedims(reshape(v[1+(i-1)*3K+1:1+i*3K], K, 3))     # the i-th block of 3K, channel-major, as 3×K
    map(filter(l -> !isempty(l) && l[1] != '#', lines)) do l
        v = parse.(Float64, split(l))
        (teff = v[1], rgb_flat = (k = m(v, 1), w = m(v, 2), r = m(v, 3)), xyz_flat = (k = m(v, 4), w = m(v, 5), r = m(v, 6)),
         xyz_rayleigh = (k = m(v, 7), w = m(v, 8), r = m(v, 9)))
    end
end

# ── the halogen sky ──
"""
The world's air as an `Air` for the Rayleigh scattering of the O₂ (no ozone; the haze is grey dust, Ångström 0, and off here): density relative to Earth's
n(datum)/2.547e25 m⁻³ times 0.89 (O₂ scatters a little less than the air's mix), scale height at the datum temperature.
"""
function halogen_air(w::HalogenWorld; top_km = 100.0)
    n = w.o2_bar * 1e5 / (KB * w.datum_K)
    Air(radius_km = w.radius_km, top_km = top_km, rayleigh_h_km = air_scale_height_km(w, w.datum_K),
        density = n / 2.547e25 * .89, haze = 0.0, angstrom = 0.0, ozone = 0.0)
end

"""
The Cl₂ column (1e20 cm⁻²) from x along unit direction l to the edge of the air (radii; `Inf` where the planet blocks).
Panels grow 6% each from 100 m, so the sum resolves the 3 km scale height near x and spans a grazing path of hundreds of km.
"""
function star_column(w::HalogenWorld, a::Bands, x, l)
    r2 = dot(x, x); b = dot(x, l); disc = b^2 - (r2 - a.top^2)
    disc <= 0 && return 0.0
    (b < 0 && r2 - b^2 < 1) && return Inf
    smax = -b + sqrt(disc); km = w.radius_km; unit = km * 1e5 / 1e20
    s = 0.0; ds = .1 / km; N = 0.0
    while s < smax
        step = min(ds, smax - s); sm = s + step / 2
        r = sqrt(r2 + 2b * sm + sm^2)
        N += cl2_density(w, (r - 1) * km) * step * unit
        s += step; ds *= 1.06
    end
    N
end

"""
Cl₂'s Rayleigh cross-section over O₂'s, at every wavelength: 8.5. Rayleigh scattering goes as the square of the
polarisability: α(Cl₂) = 4.61 Å³ against α(O₂) = 1.58 Å³ (CRC Handbook), a ratio of 2.92, squared 8.5; the King
(depolarisation) factors of the two are both about 1.09–1.10 and cancel.
"""
const CL2_RAYLEIGH = 8.5

"O₂ number density at the datum (cm⁻³)."
o2_density_datum(w::HalogenWorld) = w.o2_bar * 1e5 / (KB * w.datum_K) * 1e-6

"""
    rayleigh_coefficient(w, z_km) -> (o2, cl2)

The Rayleigh scattering coefficients (per km, at 550 nm) at height z_km: n_O₂ σ_O₂ with the O₂ air's own scale height
(`halogen_air`), and 8.5 σ_O₂ n_Cl₂ for the Cl₂ vapour, which has its own profile. Their sum scatters the starlight.
"""
function rayleigh_coefficient(w::HalogenWorld, z_km)
    air = halogen_air(w)
    o2 = rayleigh(air, 550) * 1e3 * exp(-z_km / air.rayleigh_h_km)
    (o2 = o2, cl2 = rayleigh(air, 550) * 1e3 * CL2_RAYLEIGH * cl2_density(w, z_km) / o2_density_datum(w))
end

"""
    disk_up(r, μ, ang) -> (f, μv)

The star's disc (angular radius `ang`) seen from radius r with its centre at zenith cosine μ: the share `f` of it over
the horizon — the circle's segment, not `disk_above`'s linear ramp — and the zenith cosine `μv` of the visible part's
centroid, which is where its light comes through the air from (Task 8a, Ruling DK). A point star's column runs along
the centre, so a disc whose centre has set but whose upper limb has not passed nothing at all, though its limb's light
comes through a long but finite column; and while the whole disc is up the centroid is the centre. μv lies above the
horizon whenever any of the disc does, so its column is finite.
"""
function disk_up(r, μ, ang)
    μH = -sqrt(max(0, 1 - 1 / r^2)); sinH = sqrt(max(1e-6, 1 - μH^2))
    x = (μ - μH) / (ang * sinH)                    # the centre's height over the horizon, in disc radii
    x >= 1 && return (1.0, μ)
    x <= -1 && return (0.0, μ)
    f = .5 + (x * sqrt(1 - x^2) + asin(x)) / π
    (f, μ + 2 / 3 * (1 - x^2)^1.5 / (π * f) * ang * sinH)
end

"The direction of zenith cosine μv in the vertical plane through x and l (unit; x the point, l the star's centre)."
function toward(x, l, μv)
    up = x ./ norm(x); h = l .- dot(l, up) .* up; nh = norm(h)
    nh < 1e-12 && return l
    h ./ nh .* sqrt(max(0, 1 - μv^2)) .+ up .* μv
end

"""
    inscatter_cl2!(L, T, a, w, kR, o, d, t0, t1, l, E, ang, tf, tx, tr; guard = 1e-30)

`inscatter!` with the world's Cl₂ added and the Rayleigh extinction moved onto the k-terms: `a` supplies the O₂
scattering coefficients, the Mie and ozone extinction and the heights (its per-RGB Rayleigh extinction is not used);
`kR` is the O₂ Rayleigh extinction at 550 nm per planet radius, and the Cl₂ vapour adds its own, 8.5 times per molecule,
both to the scattering and to τR. `tf(N, τR)`, `tx(N, τR)` and `tr(N, τR)` give the three channels' transmittance of a
path with Cl₂ column N (1e20 cm⁻²) and Rayleigh depth τR (at 550 nm): `tf` the positive-weight RGB flat set, `tx` and
`tr` the XYZ flat and Rayleigh-weighted sets. The ray state is the cumulative (Ncl, τR) from the camera, and `T` (RGB)
keeps tf(Ncl, τR) folded in by telescoping: each piece multiplies it by tf(after)/tf(before), besides the Mie and ozone
decay. Haze is grey, so exp(−τ_M) stays an ordinary factor. At a sample with camera-side (Ncl, τR) at the piece's middle
and star-side (Ns, τRs), the Rayleigh source goes to XYZ, is multiplied by tr(Ncl + Ns, τR + τRs) and comes back to linear
sRGB, and Mie likewise with tx; the result is then scaled by T/tf(before), the camera side with its own Cl₂ and
Rayleigh cancelled: Tc ⊙ [M⁻¹ diag(T_xyz) M src] / T_f. The multiple-scatter glow is scattered sunlight too and gets
the Rayleigh form; while the star is up to 8.6° below the horizon (the glow's own `lit` range) its star-side column and
τRs are those of the horizontal path (μS = 0), so a red glow survives the star's setting. L keeps its sign (out-of-gamut
light has a negative channel); the caller clamps at the end. The star side of the direct scatter is the disc's
visible part (`disk_up`, Task 8a): its share over the horizon, and the air's column and the haze toward its centroid; a
valley pool's thin column stays on the centre's line. Where tf < `guard` (the renderer's 1e-30) in a channel,
that channel's camera side is 0; `guard = 0` instead keeps the camera side without Cl₂ and Rayleigh beside T and
divides nothing (for checking the scheme without the renderer's guard). The ground's light is not in this twin.
"""
function inscatter_cl2!(L, T, a::Bands, w::HalogenWorld, kR, o, d, t0, t1, l, E, ang, tf, tx, tr; guard = 1e-30,
                        pool = nothing, samples = 16)
    N = samples; km = w.radius_km; unit = km * 1e5 / 1e20
    n_o2 = o2_density_datum(w); κ = kR * CL2_RAYLEIGH * 1e20 / (n_o2 * km * 1e5)    # Cl₂ Rayleigh depth per unit column
    tc = clamp(-dot(o, d), t0, t1); μ = dot(d, l); pr = phase_r(μ); pm = phase_m(μ, a.g); prev = t0
    Nb = 0.0; τb = 0.0; Tfb = tf(0.0, 0.0); Tn = ones(3)             # Tn: the camera side without Cl₂ and Rayleigh, for `guard = 0`
    a0 = Bands(rayleigh = zeros(3), mie_scat = a.mie_scat, mie_ext = a.mie_ext, ozone = a.ozone, top = a.top, hr = a.hr,
               hm = a.hm, g = a.g, ozone_c = a.ozone_c, ozone_w = a.ozone_w, ms = a.ms)
    through(src, t) = SRGB * (t .* (SRGB_INV * src))              # an RGB source seen through XYZ transmittances t
    for k in 1:2N
        f = k <= N ? 1 - k / N : (k - N) / N
        t = k <= N ? tc - (tc - t0) * f^2 : tc + (t1 - tc) * f^2
        dt = t - prev; dt <= 0 && (prev = t; continue)
        x = o .+ d .* ((prev + t) / 2); prev = t
        r = norm(x); h = r - 1
        rr = exp(-h / a.hr); rm = exp(-h / a.hm); ro = max(0, 1 - abs(h - a.ozone_c) / a.ozone_w)
        fc = CL2_RAYLEIGH * cl2_density(w, h * km) / n_o2; reff = rr + fc         # the Rayleigh profile, relative to O₂ at the datum
        np = pool_density(w, pool, h * km); fp = CL2_RAYLEIGH * np / n_o2          # a valley gas pool's excess (single scatter only)
        hc = cl2_scale_height_km(w, h * km) / km
        ext = a.mie_ext .* rm .+ a.ozone .* ro
        step = exp.(-ext .* dt)
        μS = dot(x, l) / r
        f, μv = disk_up(r, μS, ang); lv = toward(x, l, μv)            # the visible part of the disc (Task 8a)
        sun = transmit(a0, r, μv) .* f                               # Mie and ozone toward the star
        ΔN = (cl2_density(w, h * km) + np) * dt * unit; Δτ = kR * rr * dt + κ * ΔN
        Nm = Nb + ΔN / 2; Na = Nb + ΔN; τm = τb + Δτ / 2; τa = τb + Δτ
        Tfm = tf(Nm, τm); Tfa = tf(Na, τa)
        Np = pool_star_column(w, pool, x, l)
        Ns = (f > 0 ? star_column(w, a, x, lv) : Inf) + Np; τs = kR * optical_depth(r, μv, a.hr) + κ * Ns
        if μS < 0                                                    # the glow's star-side path, horizontal
            lh = normalize(l .- (μS / r) .* x)
            Nh = star_column(w, a, x, lh) + pool_star_column(w, pool, x, lh); τh = kR * optical_depth(r, 0.0, a.hr) + κ * Nh
        else
            Nh, τh = Ns, τs
        end
        col = a.rayleigh .* (a.hr * rr + hc * fc) .+ a.mie_scat .* (a.hm * rm)
        lit = clamp((μS + .15) / 1.15, 0, 1)
        ms = (a.rayleigh .* reff .+ a.mie_scat .* rm) .* (1 .- exp.(-col)) .* (lit * a.ms / 4π)
        wgt = [ext[c] > 1e-9 ? (1 - step[c]) / ext[c] : dt for c in 1:3]
        ray = (a.rayleigh .* ((reff + fp) * pr) .* sun) .* E .* wgt
        glow = ms .* E .* wgt
        mie = (a.mie_scat .* (rm * pm) .* sun) .* E .* wgt
        c = through(ray, tr(Nm + Ns, τm + τs)) .+ through(glow, tr(Nm + Nh, τm + τh)) .+ through(mie, tx(Nm + Ns, τm + τs))
        for i in 1:3
            if guard > 0
                dead = Tfb[i] < guard || Tfm[i] < guard                      # nothing of this channel gets through
                L[i] += dead ? 0.0 : T[i] / Tfb[i] * c[i]
                T[i] = dead ? 0.0 : T[i] * step[i] * Tfa[i] / Tfb[i]
            else
                L[i] += Tn[i] * c[i]                                         # the same without the division
                T[i] = Tfb[i] > 0 ? T[i] * step[i] * Tfa[i] / Tfb[i] : 0.0
            end
            Tn[i] *= step[i]
        end
        Nb = Na; τb = τa; Tfb = Tfa
    end
end

# ── valley gas pools (Task 6c; Rulings CY, DG) ──
"""
    Pool(; top_km, thick_km = .1, n_cm3 = 4.28184e18, top_frac = .1)

A valley gas pool as the renderer draws it (`HalogenPool`): a designed layer for a still scene, not a model of any
release. Its top is level at `top_km`; under the last `top_frac` of its thickness the density is `n_cm3`, and over that
it falls by smoothstep to the air's own at the top. The excess over the air is taken against the air at mid-layer, as the
shader does. n_cm3 is Ruling DG's: τ_green ≈ 0.3 through a full 100 m at the datum (see `pool_design`).
"""
Base.@kwdef struct Pool
    top_km::Float64; thick_km::Float64 = .1; n_cm3::Float64 = 4.28184e18; top_frac::Float64 = .1
end

"The pool's excess Cl₂ density (cm⁻³) at height z_km over the air's own; 0 above its top or with no pool."
function pool_density(w::HalogenWorld, p, z_km)
    p === nothing && return 0.0
    d = p.top_frac * p.thick_km; e0 = p.top_km - d
    z_km >= p.top_km && return 0.0
    f = z_km <= e0 ? 1.0 : (u = (z_km - e0) / d; 1 - u^2 * (3 - 2u))
    max(p.n_cm3 - cl2_density(w, p.top_km - p.thick_km / 2), 0.0) * f
end

"The pool's Cl₂ (1e20 cm⁻²) from x (radii) along unit l out through its top: Simpson, 800 panels over the path under it."
function pool_star_column(w::HalogenWorld, p, x, l)
    p === nothing && return 0.0
    km = w.radius_km; rt = 1 + p.top_km / km; b = dot(x, l); c = dot(x, x) - rt^2
    c >= 0 && return 0.0
    smax = -b + sqrt(b^2 - c); n = 800; h = smax / n; s = 0.0
    for i in 0:n
        s += (i == 0 || i == n ? 1 : isodd(i) ? 4 : 2) * pool_density(w, p, (norm(x .+ l .* (i * h)) - 1) * km)
    end
    s * h / 3 * km * 1e5 / 1e20
end

"""
    pool_design(teff = 3100.0; τ = .3) -> (N, n_cm3, τ_rgb)

Ruling DG's design point: the excess column N (1e20 cm⁻²) whose green rgb-flat k-band depth, with Cl₂'s Rayleigh σ_R N,
is τ, by bisection; the density that puts it into 0.95 of a 100 m layer over the datum's air; and the three channels' τ.
"""
function pool_design(teff = 3100.0; τ = .3, thick_km = .1, top_frac = .1)
    w = HalogenWorld(); kt = cl2_kterms(teff)
    σR = rayleigh(halogen_air(w), 550) * 1e3 * CL2_RAYLEIGH / (o2_density_datum(w) * 1e5) * 1e20
    tau(N) = -log.(kterm_transmittance(kt.rgb_flat, N, σR * N))
    lo, hi = 0.0, 1e7
    for _ in 1:200
        mid = (lo + hi) / 2; tau(mid)[2] < τ ? (lo = mid) : (hi = mid)
    end
    N = (lo + hi) / 2
    (N = N, n_cm3 = N * 1e20 / ((1 - top_frac / 2) * thick_km * 1e5) + cl2_density(w, 0.0), τ_rgb = tau(N))
end

"""
    pool_pass(w, Teff, o, view, sun, ground_km; pool = nothing, samples = 4000) -> (L, T)

One ray from o (radii, any direction from the centre) along `view` to the sphere at `ground_km` (or out of the air),
through the halogen air and a valley gas pool, finely marched: the signed linear-sRGB in-scatter and the camera-side
transmittance (RGB flat) at the ground, `cl2_pass`'s scheme with the pool's Cl₂ added to every column and its Rayleigh
to the single scatter. The renderer's `halogen_pool_view_probe` draws the same ray in 4 samples through the layer.
`glow = false` leaves out the multiple-scatter glow (the air's `ms` 0), so what is left is the star's direct single
scatter (Task 8a: the star-rise comparison, Ruling DK).
"""
function pool_pass(w::HalogenWorld, Teff, o, view, sun, ground_km; pool = nothing, samples = 4000, guard = 1e-30, glow = true)
    air = halogen_air(w); a = bands(air, Teff); d = normalize(view); km = w.radius_km
    glow || (a = Bands(rayleigh = a.rayleigh, mie_scat = a.mie_scat, mie_ext = a.mie_ext, ozone = a.ozone, top = a.top,
                       hr = a.hr, hm = a.hm, g = a.g, ozone_c = a.ozone_c, ozone_w = a.ozone_w, ms = 0.0))
    kt = cl2_kterms(Teff)
    tf(N, τ) = kterm_transmittance(kt.rgb_flat, N, τ); tx(N, τ) = kterm_transmittance(kt.xyz_flat, N, τ)
    tr(N, τ) = kterm_transmittance(kt.xyz_rayleigh, N, τ)
    rg = 1 + ground_km / km; b = dot(o, d); c = dot(o, o) - rg^2; disc = b^2 - c
    ch = chord(a, o, d)
    t1 = disc > 0 && -b - sqrt(disc) > 0 ? -b - sqrt(disc) : ch[2]
    L = zeros(3); T = ones(3)
    inscatter_cl2!(L, T, a, w, rayleigh_550(air), o, d, max(ch[1], 0.0), t1, normalize(sun), star(Teff).mean, air.star_angle,
                   tf, tx, tr; guard, pool, samples)
    L, T
end

"""
    pool_ground(w, Teff, o, view, sun, ground_km; pool = nothing, steps = 20000) -> t

The light a surface on that ray sends the camera, as a factor on its bare radiance (no air on either side): the flat
XYZ band transmittance of the joint column — the camera side, finely integrated along the ray, and the star side at the
ground, the pool's among them — times the star disk's rise over the horizon and the grey haze and ozone toward it
(the share of the disc over the horizon and, for the air's column, its visible part's centroid: `disk_up`; the pool's
thin column stays on the centre's line)
(Ruling G for reflected light). A bare radiance `c` (linear sRGB) then reaches the camera as SRGB (t .* (SRGB⁻¹ c)).
"""
function pool_ground(w::HalogenWorld, Teff, o, view, sun, ground_km; pool = nothing, steps = 20000)
    air = halogen_air(w); a = bands(air, Teff); d = normalize(view); l = normalize(sun); km = w.radius_km
    kt = cl2_kterms(Teff); kR = rayleigh_550(air); unit = km * 1e5 / 1e20
    n_o2 = o2_density_datum(w); κ = kR * CL2_RAYLEIGH * 1e20 / (n_o2 * km * 1e5)
    rg = 1 + ground_km / km; b = dot(o, d); c = dot(o, o) - rg^2
    t1 = -b - sqrt(b^2 - c); dt = t1 / steps; N = 0.0; τ = 0.0
    for i in 1:steps
        h = norm(o .+ d .* ((i - .5) * dt)) - 1
        N += (cl2_density(w, h * km) + pool_density(w, pool, h * km)) * dt * unit; τ += kR * exp(-h / a.hr) * dt
    end
    τ += κ * N
    xg = o .+ d .* t1; μS = dot(xg, l) / norm(xg)
    a0 = Bands(rayleigh = zeros(3), mie_scat = a.mie_scat, mie_ext = a.mie_ext, ozone = a.ozone, top = a.top, hr = a.hr,
               hm = a.hm, g = a.g, ozone_c = a.ozone_c, ozone_w = a.ozone_w, ms = a.ms)
    f, μv = disk_up(norm(xg), μS, air.star_angle); lv = toward(xg, l, μv)   # the visible part of the disc (Task 8a)
    f > 0 || return zeros(3)
    Ns = star_column(w, a, xg, lv) + pool_star_column(w, pool, xg, l)
    τs = kR * optical_depth(norm(xg), μv, a.hr) + κ * Ns
    kterm_transmittance(kt.xyz_flat, N + Ns, τ + τs) .* transmit(a0, norm(xg), μv) .* f
end

"Rayleigh extinction of the world's O₂ air at 550 nm, per planet radius."
rayleigh_550(air::Air) = rayleigh(air, 550) * air.radius_km * 1000

"""
The pass behind `sky_cl2_xyz`: `(L, T)`, the signed linear-sRGB radiance and the camera-side state at the end of the path
(T is 0 where a channel is opaque).
"""
function cl2_pass(w::HalogenWorld, Teff, alt, view, sun; guard = 1e-30)
    air = halogen_air(w); a = bands(air, Teff); o = [0, 0, 1 + alt]; d = normalize(view)
    kt = cl2_kterms(Teff)
    tf(N, τ) = kterm_transmittance(kt.rgb_flat, N, τ); tx(N, τ) = kterm_transmittance(kt.xyz_flat, N, τ)
    tr(N, τ) = kterm_transmittance(kt.xyz_rayleigh, N, τ)
    L = zeros(3); T = ones(3); ch = chord(a, o, d)
    ch === nothing || inscatter_cl2!(L, T, a, w, rayleigh_550(air), o, d, ch..., normalize(sun), star(Teff).mean, air.star_angle,
                                     tf, tx, tr; guard)
    L, T
end

"""
    sky_cl2_xyz(w, Teff, alt, view, sun; guard = 1e-30)

The halogen world's sky as the renderer will draw it, in CIE XYZ before any clamp: Rayleigh air (O₂ and Cl₂) in the
shader's three bands, Cl₂ and the Rayleigh extinction through the k-terms (RGB flat for the camera side, XYZ for the
starlight) and the ratio rule. `alt` in planet radii above the datum, `view` and `sun` directions (x, y horizontal, z up).
The renderer's guard zeroes an RGB channel whose camera-side transmittance is below 1e-30; read back as XYZ that leaves
the other channels' conversions without their partner (a spurious Z), so the XYZ comparison passes `guard = 0`.
"""
sky_cl2_xyz(w::HalogenWorld, Teff, alt, view, sun; guard = 1e-30) = SRGB_INV * cl2_pass(w, Teff, alt, view, sun; guard)[1]
"The same sky as linear sRGB, clamped at 0 (out-of-gamut channels) as the last step."
sky_cl2(w::HalogenWorld, Teff, alt, view, sun) = max.(SRGB * sky_cl2_xyz(w, Teff, alt, view, sun), 0.0)

"The same sky with each wavelength on its own σ(λ, 195 K) and Rayleigh coefficient, in XYZ through the CIE observer."
function sky_cl2_spectral_xyz(w::HalogenWorld, Teff, alt, view, sun; T = 195.0)
    air = halogen_air(w); o = [0, 0, 1 + alt]; d = normalize(view); l = normalize(sun)
    flux = flux_spectrum(Teff); k = luminance(star(Teff).mean) / luminance(spectrum_to_rgb(flux))
    base = bands(air, Teff); scale = air.radius_km * 1000; kR = rayleigh_550(air)
    rad = Dict{Float64,Float64}()
    for nm in GRID
        a = Bands(rayleigh = fill(rayleigh(air, nm) * scale, 3), mie_scat = fill(mie_scatter(air, nm) * scale, 3),
                  mie_ext = fill(mie_extinction(air, nm) * scale, 3), ozone = fill(ozone_absorption(air, nm) * scale, 3),
                  top = base.top, hr = base.hr, hm = base.hm, g = base.g, ozone_c = base.ozone_c, ozone_w = base.ozone_w, ms = base.ms)
        σ = cl2_sigma(nm, T) * 1e20
        t(N, τ) = fill(exp(-σ * N - τ * (550 / nm)^4), 3)
        Ls = zeros(3); Ts = ones(3); ch = chord(a, o, d)
        ch === nothing || inscatter_cl2!(Ls, Ts, a, w, kR, o, d, ch..., l, fill(flux(nm) * k, 3), air.star_angle, t, t, t)
        rad[nm] = Ls[1]
    end
    collect(spectrum_to_xyz(nm -> rad[nm]))
end
sky_cl2_spectral(w::HalogenWorld, Teff, alt, view, sun) = max.(SRGB * sky_cl2_spectral_xyz(w, Teff, alt, view, sun), 0.0)
