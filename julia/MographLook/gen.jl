# Writes the renderer's star and air tables: julia -t auto --project=julia/MographLook julia/MographLook/gen.jl
using MographLook
out = normpath(joinpath(@__DIR__, "..", "..", "Mograph.Controls", "Preview", "Bodies", "look-tables.txt"))
println("wrote ", write_tables(out))
