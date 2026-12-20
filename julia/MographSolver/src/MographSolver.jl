"""
Mograph's solved spacetimes: Einstein's equations in the BSSN form with moving-puncture gauge, a perfect fluid in the
Valencia form and the phantom field that holds wormholes open, on nested Cartesian grids. Geometric units (G = c = 1).

Kernels are written once with KernelAbstractions and run on whatever backend the caller hands in: Metal (single
precision), CUDA, or the CPU (single or double).
"""
module MographSolver

using KernelAbstractions
const KA = KernelAbstractions
using Printf
using Serialization
using SHA
import Random

include("Kernels/common.jl")
include("Kernels/bssn.jl")
include("Kernels/update.jl")
include("Kernels/transfer.jl")
include("Kernels/relax.jl")
include("Kernels/join.jl")
include("Kernels/hydro.jl")
include("Grids.jl")
include("Evolve.jl")
include("InitialData.jl")
include("StartData.jl")
include("Horizons.jl")
include("Atlas.jl")
include("Torus.jl")
include("Trumpet.jl")
include("Pulses.jl")                # before Solve.jl: `solve` takes a Vector{Pulse}
include("Solve.jl")
include("RestFrame.jl")
include("Wormholes.jl")
include("Momentum.jl")
include("Spin.jl")
include("Drainhole.jl")
include("Winding.jl")
include("Offset.jl")
include("Mouths.jl")
include("Light.jl")
include("Saved.jl")

end
