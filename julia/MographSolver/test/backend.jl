# Which backend the tests run on: MOGRAPH_BACKEND = cpu (default), metal or cuda; MOGRAPH_FLOAT = Float64 or Float32
# (default: Float64 where the backend has it).
using KernelAbstractions
const KA = KernelAbstractions
const BACKEND_NAME = get(ENV, "MOGRAPH_BACKEND", "cpu")
if BACKEND_NAME == "metal"
    using Metal
    const BE = MetalBackend()
elseif BACKEND_NAME == "cuda"
    using CUDA
    const BE = CUDABackend()
else
    const BE = CPU()
end
const FT = BACKEND_NAME == "metal" ? Float32 : (get(ENV, "MOGRAPH_FLOAT", "Float64") == "Float32" ? Float32 : Float64)
dev(a::AbstractArray) = (g = KA.allocate(BE, eltype(a), size(a)...); copyto!(g, a); g)
host(a) = Array(a)
