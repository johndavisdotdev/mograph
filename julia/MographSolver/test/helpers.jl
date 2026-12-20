# Helpers the test files share.
"A uniform grid's map buffer: per axis and node (offset, 1/J, second-derivative term, J)."
function uniformmap(::Type{T}, n, h, origin) where T
    m = zeros(T, 4 * 3n)
    for a in 0:2, i in 0:n-1
        o = 4 * (a * n + i); m[o+1] = origin[a+1] + i * h; m[o+2] = 1 / h; m[o+4] = h
    end
    m
end
"Flat space: χ = 1, γ̃ = δ, α = 1, the rest zero."
function flat(::Type{T}, n, nv = 21) where T
    N = n^3; u = zeros(T, nv * N)
    for v in (0, 1, 4, 6, 17); u[v*N+1:(v+1)*N] .= 1; end
    u
end
"Run the BSSN right-hand side on backend `be`; returns (rhs, ham) on the host."
function rhs(be, u::Vector{T}, map::Vector{T}, n; flags = MS.F_BOX | MS.F_HAM, sigma = 0.05, sigmain = 0.5, eta = 1.0, mat = zeros(T, 1), mouths = zeros(T, 41), ramps = zeros(T, MS.RAMP_HEAD + 1)) where T
    N = n^3
    d(a) = (g = KA.allocate(be, eltype(a), length(a)); copyto!(g, a); g)
    r = KA.zeros(be, T, length(u)); ham = KA.zeros(be, T, N)
    du = d(u); nf = MS.crossfields(flags); D = KA.zeros(be, T, 2nf * N)
    MS.crossfirst!(be, 256)(D, du, Int32(n), Int32(nf); ndrange = N)
    MS.bssn_rhs!(be, 256)(r, du, D, d(map), d(mat), ham, d(mouths), d(ramps), Int32(n), T(sigma), T(sigmain), T(eta), T(1e-6), Val(flags); ndrange = N)
    KA.synchronize(be)
    Array(r), Array(ham)
end
interior(n, m = 3) = [((k - 1) * n + (j - 1)) * n + i for k in 1+m:n-m for j in 1+m:n-m for i in 1+m:n-m]

"A puncture of mass M at the origin in isotropic coordinates with the pre-collapsed lapse α = ψ⁻²: a time-symmetric slice."
function puncture(::Type{T}, n, h, origin, M) where T
    N = n^3; u = flat(T, n)
    for k in 1:n, j in 1:n, i in 1:n
        p = ((k - 1) * n + (j - 1)) * n + i
        x = origin[1] + (i - 1) * h; y = origin[2] + (j - 1) * h; z = origin[3] + (k - 1) * h
        psi = 1 + M / (2 * sqrt(x * x + y * y + z * z))
        u[0N+p] = psi^-4; u[17N+p] = psi^-2
    end
    u
end
run!(k, args...; ndrange) = (k(BE, 256)(args...; ndrange); KA.synchronize(BE))
tolr(d, s) = FT == Float64 ? d : s
