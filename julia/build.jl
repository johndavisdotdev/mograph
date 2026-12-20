# Builds the solver as a C library the app loads: julia -t 8 --project=julia/env-build julia/build.jl [where]
# (default: julia/build/mographsolver).
# Takes about ten minutes. The library finds Julia's own libraries beside itself (the run path is given at link time:
# patching it afterwards breaks the code signature under a hardened host).
using PackageCompiler
here = @__DIR__
out = isempty(ARGS) ? joinpath(here, "build", "mographsolver") : abspath(ARGS[1])
ENV["JULIA_CC"] = "cc -Wl,-rpath,@loader_path -Wl,-rpath,@loader_path/julia"
create_library(joinpath(here, "MographSolverLib"), out; lib_name = "mographsolver", force = true, incremental = false, filter_stdlibs = false,
               precompile_execution_file = joinpath(here, "MographSolverLib", "warm.jl"))
println("built ", joinpath(out, "lib"))
