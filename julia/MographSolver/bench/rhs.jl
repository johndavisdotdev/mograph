# Time of one BSSN right-hand side on a 101³ refinement box (a smooth, rippled state), each submitted on its own.
#   MOGRAPH_BACKEND=metal julia --project=../env-metal bench/rhs.jl
include("../test/backend.jl"); include("../test/helpers.jl")
using MographSolver; const MS = MographSolver
n = 101; N = n^3; h = 0.0077
u = flat(FT, n)
for v in 0:20, k in 1:n, j in 1:n, i in 1:n
    u[v*N+((k-1)*n+(j-1))*n+i] += FT(0.02 * sin(0.9v + 0.31i + 0.17j - 0.23k))
end
g = dev(u); r = dev(zeros(FT, 21N)); ham = dev(zeros(FT, N)); m = dev(uniformmap(FT, n, h, (-0.385, -0.385, -0.385)))
mat = dev(zeros(FT, 4)); mouths = dev(zeros(FT, 41))
k = MS.bssn_rhs!(BE, 256)
once() = (k(r, g, m, mat, ham, mouths, Int32(n), FT(0.05), FT(0.5), FT(1), FT(1e-6), Val(MS.F_BOX); ndrange = N); KA.synchronize(BE))
foreach(_ -> once(), 1:5)
ts = [(@elapsed once()) for _ in 1:40]
println("bssn_rhs 101³ ", BACKEND_NAME, " ", FT, ": median ", round(1e3 * sort(ts)[20], digits = 2), " ms, best ", round(1e3 * minimum(ts), digits = 2), " ms")
