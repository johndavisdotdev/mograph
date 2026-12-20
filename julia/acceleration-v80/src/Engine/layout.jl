# ENGINE_HOST.md §3: from the solver's field-major arrays to the engine's node-major HBM words, and back.
#
# A host buffer of `w` words is a Matrix{Float64}(8, w): column = word, row = lane + 1, so its bytes are exactly the
# words as they lie in HBM. Node p (1-based here, the guide's p + 1) follows the solver's order p = (k·n + j)·n + i,
# x fastest; the solver keeps variable v of node p at u[v·N + p].

"The solver slot of each engine field index w = 0 … 22 (χ, γ̃ ×6, K, Ã ×6, Γ̃ ×3, α, β ×3, φ, Π)."
const ENGINE_SLOTS = (0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 30, 31)
const ENGINE_FIELDS = length(ENGINE_SLOTS)

"A page-aligned host buffer of `words` HBM words."
word_buffer(words::Integer) = dma_alloc(Float64, LANES, words)

check_words(buf::AbstractMatrix, words, what) =
    (size(buf, 1) == LANES && size(buf, 2) >= words) || throw(DimensionMismatch("$what needs an 8 × ≥$words word buffer, got $(size(buf))"))
check_nv(nv) = 21 <= nv <= 36 || throw(ArgumentError("nv (the solver's variable count) must be 21 … 36, got $nv"))

"""
    pack_fields!(fa, fb, fc, u, n, nv)

§3.1: the solver's state `u` (field-major, u[slot·N + p]) into the FA, FB, FC words: FA word p = w 0–7, FB = w 8–15,
FC = w 16–22 then 0. A field whose slot is ≥ nv is written as 0 (the engine reads it as 0 anyway).
"""
function pack_fields!(fa::AbstractMatrix{Float64}, fb::AbstractMatrix{Float64}, fc::AbstractMatrix{Float64},
                      u::AbstractVector, n::Integer, nv::Integer)
    N = n^3; check_nv(nv)
    length(u) >= nv * N || throw(DimensionMismatch("u holds $(length(u)) values; nv·N = $(nv * N)"))
    for (b, s) in ((fa, "FA"), (fb, "FB"), (fc, "FC")); check_words(b, N, s); end
    @inbounds Threads.@threads for p in 1:N
        for c in 1:LANES
            sa = ENGINE_SLOTS[c]; sb = ENGINE_SLOTS[8+c]
            fa[c, p] = u[sa*N+p]
            fb[c, p] = sb < nv ? u[sb*N+p] : 0.0
            if c < LANES
                sc = ENGINE_SLOTS[16+c]
                fc[c, p] = sc < nv ? u[sc*N+p] : 0.0
            else
                fc[c, p] = 0.0
            end
        end
    end
    nothing
end

"""
    unpack_rates!(k, ham, ka, kb, kc, n, nv)

§5: the KA, KB, KC words back into the solver's field-major rates `k` (lane c of KA word p is the rate of slot
ENGINE_SLOTS[c], and so on); KC lane 7 is the Hamiltonian constraint, written to `ham` unless it is `nothing`. Only
the 23 card fields with slot < nv are written: the fluid's rates (and the winding pair's) are the host's.
"""
function unpack_rates!(k::AbstractVector, ham::Union{Nothing,AbstractVector}, ka::AbstractMatrix{Float64},
                       kb::AbstractMatrix{Float64}, kc::AbstractMatrix{Float64}, n::Integer, nv::Integer)
    N = n^3; check_nv(nv)
    length(k) >= nv * N || throw(DimensionMismatch("k holds $(length(k)) values; nv·N = $(nv * N)"))
    ham === nothing || length(ham) >= N || throw(DimensionMismatch("ham holds $(length(ham)) values; N = $N"))
    for (b, s) in ((ka, "KA"), (kb, "KB"), (kc, "KC")); check_words(b, N, s); end
    @inbounds Threads.@threads for p in 1:N
        for c in 1:LANES
            k[ENGINE_SLOTS[c]*N+p] = ka[c, p]
            sb = ENGINE_SLOTS[8+c]
            sb < nv && (k[sb*N+p] = kb[c, p])
            if c < LANES
                sc = ENGINE_SLOTS[16+c]
                sc < nv && (k[sc*N+p] = kc[c, p])
            end
        end
        ham === nothing || (ham[p] = kc[LANES, p])
    end
    nothing
end

"""
    pack_map!(gz, map, n)

§3.2: the solver's map (4 doubles per (axis, index), axis-major: X, 1/J, c2, J; `Grid.mapbuf`) into the first
⌈3n/2⌉ words of GZ, two entries a word, in lanes 0–3 and 4–7. An odd last word's lanes 4–7 are 0.
"""
function pack_map!(gz::AbstractMatrix{Float64}, map::AbstractVector, n::Integer)
    length(map) >= 12n || throw(DimensionMismatch("the map holds $(length(map)) values; 4·3n = $(12n)"))
    check_words(gz, map_words(n), "GZ")
    @inbounds for q in 0:3n-1
        w = (q >> 1) + 1; l = 4 * (q & 1)
        for c in 1:4
            gz[l+c, w] = map[4q+c]
        end
    end
    isodd(3n) && (gz[5:8, map_words(n)] .= 0.0)
    nothing
end

"""
    gauge_terms(map, mouths, ramps, n, p, sigma, sigmain, eta, flags) -> NTuple{24,Float64}

§3.3: the 24 gauge doubles of node p (1-based): σ, gw, gΩ, gs (3), gv (3), K0, Γ̃0 (3), β0 (3), tc (3), 0 ×5. They
depend only on the node's position, the mouth and ramp tables, and σ, σ_in, η: this is the front of the solver's
`bssn_node!`, with the solver's own functions in the solver's order, so the numbers are the CPU solver's to the bit.
"""
@inline function gauge_terms(map, mouths, ramps, n::Integer, p::Integer, sigma::T, sigmain::T, eta::T, flags::Integer) where T
    S = MographSolver
    n32 = Int32(n)
    ix, iy, iz = S.node(Int32(p), n32)
    X = (map[S.mi(n32, 0, ix, 1)], map[S.mi(n32, 1, iy, 1)], map[S.mi(n32, 2, iz, 1)])
    box = (flags & S.F_BOX) != 0
    if box
        wc = S.closedweight(mouths, X)
        sigma = sigma + wc * (sigmain - sigma)
    end
    gw = zero(T); gOm = one(T); gs = (zero(T), zero(T), zero(T)); gv = (zero(T), zero(T), zero(T))
    box && ((gw, gOm, gs, gv) = S.mouthweight(mouths, X))
    K0 = zero(T); Gt0 = (zero(T), zero(T), zero(T)); be0 = (zero(T), zero(T), zero(T))
    nr = unsafe_trunc(Int32, ramps[1])
    if nr > 0
        ox = box ? zero(T) : ramps[2]; oy = box ? zero(T) : ramps[3]; oz = box ? zero(T) : ramps[4]
        Xr = (X[1] + ox, X[2] + oy, X[3] + oz)
        kr = Int32(0)
        while kr < nr
            b = Int32(5) + Int32(6) * kr
            _, k0, g0, bb0 = S.rampgauge(T, ramps[b+3], ramps[b+4], ramps[b+5], (Xr[1] - ramps[b], Xr[2] - ramps[b+1], Xr[3] - ramps[b+2]))
            K0 += k0; Gt0 = (Gt0[1] + g0[1], Gt0[2] + g0[2], Gt0[3] + g0[3]); be0 = (be0[1] + bb0[1], be0[2] + bb0[2], be0[3] + bb0[3])
            kr += Int32(1)
        end
    end
    tc = (zero(T), zero(T), zero(T))
    if mouths[1] > 0 || ramps[S.RAMP_HEAD+1] > 0
        Xt = (X[1] + (box ? zero(T) : ramps[2]), X[2] + (box ? zero(T) : ramps[3]), X[3] + (box ? zero(T) : ramps[4]))
        if ramps[S.RAMP_HEAD+1] > 0
            tk, tg, tb, tc = S.templategauge(ramps, mouths, Xt)
            K0 += tk; Gt0 = (Gt0[1] + tg[1], Gt0[2] + tg[2], Gt0[3] + tg[3]); be0 = (be0[1] + tb[1], be0[2] + tb[2], be0[3] + tb[3])
        end
        if mouths[1] > 0
            rb = S.rotgauge(mouths, Xt, eta)
            be0 = (be0[1] + rb[1], be0[2] + rb[2], be0[3] + rb[3])
        end
    end
    z = zero(T)
    (sigma, gw, gOm, gs..., gv..., K0, Gt0..., be0..., tc..., z, z, z, z, z)
end

"""
    pack_gauge!(gz, gh, map, mouths, ramps, n; sigma, sigmain, eta, flags)

§3.3: every node's gauge terms into GZ (after the map: word B + 2p = q 0–7, B + 2p + 1 = q 8–15, B = ⌈3n/2⌉) and GH
(word p = q 16–23). Once per grid, and again only when the mouths or ramps change. `map`, `mouths`, `ramps` are the
solver's buffers for this grid (`Grid.mapbuf`, `GridSet.mouths`, `GridSet.ramps`), on the CPU.
"""
function pack_gauge!(gz::AbstractMatrix{Float64}, gh::AbstractMatrix{Float64}, map::AbstractVector{Float64},
                     mouths::AbstractVector{Float64}, ramps::AbstractVector{Float64}, n::Integer;
                     sigma::Real, sigmain::Real = sigma, eta::Real, flags::Integer)
    N = n^3; B = map_words(n)
    check_words(gz, B + 2N, "GZ"); check_words(gh, N, "GH")
    s = Float64(sigma); si = Float64(sigmain); et = Float64(eta)
    @inbounds Threads.@threads for p in 1:N
        q = gauge_terms(map, mouths, ramps, n, p, s, si, et, flags)
        wa = B + 2(p - 1) + 1
        for c in 1:LANES
            gz[c, wa] = q[c]
            gz[c, wa+1] = q[8+c]
            gh[c, p] = q[16+c]
        end
    end
    nothing
end

"""
    pack_sources!(matw, mat, n)

§3.4: the fluid's sources (the solver's `mat`: E, Sx, Sy, Sz, Sxx, Sxy, Sxz, Syy, Syz, Szz, field-major) into MAT:
word 2p = E … Syy, word 2p + 1 = Syz, Szz, then 0.
"""
function pack_sources!(matw::AbstractMatrix{Float64}, mat::AbstractVector, n::Integer)
    N = n^3
    length(mat) >= 10N || throw(DimensionMismatch("mat holds $(length(mat)) values; 10N = $(10N)"))
    check_words(matw, 2N, "MAT")
    @inbounds Threads.@threads for p in 1:N
        w = 2(p - 1) + 1
        for c in 1:LANES
            matw[c, w] = mat[(c-1)*N+p]
        end
        matw[1, w+1] = mat[8N+p]; matw[2, w+1] = mat[9N+p]
        for c in 3:LANES
            matw[c, w+1] = 0.0
        end
    end
    nothing
end
