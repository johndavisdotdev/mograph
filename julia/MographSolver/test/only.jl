# Run chosen test files: julia --project=… test/only.jl evolve grids
using Test, MographSolver
include("backend.jl"); const MS = MographSolver
include("helpers.jl")
foreach(f -> include(f * ".jl"), ARGS)
