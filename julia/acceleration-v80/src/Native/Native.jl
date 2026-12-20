"""
The native interop layer (the Julia counterpart of Darwin.V80Lib.Native): IOKit, CoreFoundation and Mach bindings,
the driver's user client ABI, and one method per external selector of the Alveo V80 QDMA DriverKit extension.
Everything here is a thin, typed mirror of the driver; policy (which queues, when to tear down) lives a level up.
"""
module Native

include("interop.jl")
include("abi.jl")
include("driver.jl")

"The VM page size (16 KiB on Apple silicon)."
pagesize() = Int(ccall(:getpagesize, Cint, ()))

"""
    dma_alloc(T, dims...) -> Array{T}

A zero-filled, page-aligned array for DMA: aligned buffers map to the fewest DMA segments in the driver, which allows
the largest single transfers. Its memory is freed with the array (it comes from posix_memalign, so free() releases it).
"""
function dma_alloc(::Type{T}, dims::Integer...) where T
    isbitstype(T) || throw(ArgumentError("DMA buffers hold plain bits types; $T is not one"))
    n = prod(dims; init = 1)
    n > 0 || throw(ArgumentError("a DMA buffer needs at least one element"))
    page = pagesize()
    bytes = cld(n * sizeof(T), page) * page
    p = Ref{Ptr{Cvoid}}(C_NULL)
    rc = ccall(:posix_memalign, Cint, (Ref{Ptr{Cvoid}}, Csize_t, Csize_t), p, page, bytes)
    rc == 0 || throw(OutOfMemoryError())
    ccall(:memset, Ptr{Cvoid}, (Ptr{Cvoid}, Cint, Csize_t), p[], 0, bytes)
    unsafe_wrap(Array, Ptr{T}(p[]), Int.(dims); own = true)
end

end
