# A physical card: its PCIe functions grouped (XilinxAcceleratorCard.cs).

const MODEL_NAMES = Dict{UInt16,String}(0x50B4 => "AMD Alveo V80", 0x50B5 => "AMD Alveo V80",
                                        0x50BC => "AMD Alveo V80P", 0x50BD => "AMD Alveo V80P")

"""
A physical AMD/Xilinx accelerator card (e.g. Alveo V80) bound to the macOS QDMA driver. Groups the card's PCIe
functions: management data (AMC, loaded PDI) comes from PF0, DMA from the function that carries the QDMA IP. Holds
open driver connections: `close` it when done.

```julia
for card in enumerate_cards()
    println(card, ": PDI ", loaded_pdi(card))
    close(card)
end
```
"""
mutable struct XilinxAcceleratorCard
    const functions::Vector{XilinxPcieFunction}     # PF0 first
    management::AmcInfo
    function XilinxAcceleratorCard(fs::Vector{XilinxPcieFunction})
        isempty(fs) && throw(ArgumentError("a card has at least one function"))
        c = new(fs, AMC_NOT_PRESENT)
        refresh!(c)
    end
end

"The lowest-numbered function (PF0 on a V80)."
primary_function(c::XilinxAcceleratorCard) = c.functions[1]
"The function used for DMA: the first with QDMA present, else PF0."
function qdma_function(c::XilinxAcceleratorCard)
    i = findfirst(f -> f.qdma.present, c.functions)
    i === nothing ? primary_function(c) : c.functions[i]
end
"Card model from the PCI device ID, e.g. \"AMD Alveo V80\"."
model(c::XilinxAcceleratorCard) = get(MODEL_NAMES, primary_function(c).device_id, "Xilinx " * string(primary_function(c).device_id, base = 16, pad = 4))
"Display name: the driver's configured product name, else the model."
device_name(c::XilinxAcceleratorCard) = something(product_name(primary_function(c)), model(c))
"Linux-style name of PF0, e.g. qdma08000."
name(c::XilinxAcceleratorCard) = name(primary_function(c))
address(c::XilinxAcceleratorCard) = primary_function(c).address
"Negotiated PCIe link to the host."
uplink(c::XilinxAcceleratorCard) = primary_function(c).uplink
card_capability(c::XilinxAcceleratorCard) = primary_function(c).capability
"True when the link runs below the card's maximum (behind Thunderbolt the tunnel, not the card, limits it)."
link_degraded(c::XilinxAcceleratorCard) = uplink(c).speed_code < card_capability(c).speed_code || uplink(c).width < card_capability(c).width
"Logic UUID of the loaded PDI, from the AMC (nothing if the AMC is not detected)."
loaded_pdi(c::XilinxAcceleratorCard) = c.management.logic_uuid
qdma(c::XilinxAcceleratorCard) = qdma_function(c).qdma
"Queue manager of the DMA function."
queues(c::XilinxAcceleratorCard) = queues(qdma_function(c))

"Re-reads link, QDMA and AMC information."
function refresh!(c::XilinxAcceleratorCard)
    foreach(refresh!, c.functions)
    pf = primary_function(c)
    c.management = pf.address.func == 0 ? read_amc(pf.connection) : AMC_NOT_PRESENT
    c
end

"""
Every card bound to the driver. Each holds open driver connections: close the cards when done.
"""
function enumerate_cards()
    Native.validate_layout()
    fs = XilinxPcieFunction[]
    for svc in Native.enumerate_services()
        try
            push!(fs, XilinxPcieFunction(svc))
        catch
            close(svc); foreach(close, fs)
            rethrow()
        end
    end
    groups = Dict{Tuple{Int,Int},Vector{XilinxPcieFunction}}()
    for f in fs
        push!(get!(groups, (f.address.bus, f.address.device), XilinxPcieFunction[]), f)
    end
    cards = XilinxAcceleratorCard[]
    try
        for key in sort!(collect(keys(groups)))
            push!(cards, XilinxAcceleratorCard(sort!(groups[key], by = f -> f.address.func)))
        end
    catch
        foreach(close, fs)
        rethrow()
    end
    cards
end

"""
    find_card(spec) -> Union{Nothing,XilinxAcceleratorCard}
    find_card(f, spec)

A card by function name or address: "qdma08000", "08000", "08:00.0" or "0000:08:00.0" (any function of the card).
The cards that do not match are closed. The do-block form closes the card afterwards.
"""
function find_card(spec::AbstractString)
    want = normalize_name(spec); hit = nothing
    for c in enumerate_cards()
        if hit === nothing && any(f -> name(f) == want, c.functions)
            hit = c
        else
            close(c)
        end
    end
    hit
end
function find_card(f::Function, spec::AbstractString)
    c = find_card(spec)
    c === nothing && throw(ArgumentError("no card matches \"$spec\""))
    try
        f(c)
    finally
        close(c)
    end
end

"Normalizes the dma-ctl device spellings to qdma<bb><dd><f>."
function normalize_name(spec::AbstractString)
    s = lowercase(strip(spec))
    startswith(s, "/dev/") && (s = s[6:end])
    (d = findfirst('-', s)) !== nothing && d > 1 && (s = s[1:d-1])     # qdma08000-MM-0
    startswith(s, "qdma") && return String(s)
    parts = split(s, (':', '.'))
    if length(parts) >= 3
        b, d, f = tryparse.(Int, parts[end-2:end], base = 16)
        b !== nothing && d !== nothing && f !== nothing &&
            return "qdma" * string(b, base = 16, pad = 2) * string(d, base = 16, pad = 2) * string(f, base = 16)
    end
    "qdma" * s
end

Base.isopen(c::XilinxAcceleratorCard) = all(isopen, c.functions)
Base.close(c::XilinxAcceleratorCard) = foreach(close, c.functions)
Base.show(io::IO, c::XilinxAcceleratorCard) = print(io, device_name(c), " (", name(c), ", ", uplink(c), ")")
