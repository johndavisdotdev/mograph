# Writes the renderer's star, air and chlorine tables: julia -t auto --project=julia/MographLook julia/MographLook/gen.jl
using MographLook
bodies = normpath(joinpath(@__DIR__, "..", "..", "Mograph.Controls", "Preview", "Bodies"))
println("wrote ", write_tables(joinpath(bodies, "look-tables.txt")))
println("wrote ", write_halogen_tables(joinpath(bodies, "halogen-tables.txt")))
