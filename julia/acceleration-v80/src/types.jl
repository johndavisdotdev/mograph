# Plain descriptions of a card's functions, links and QDMA IP (PcieLink.cs, QdmaInfo.cs, QdmaTypes.cs).

"PCI bus/device/function address."
struct PciAddress
    bus::Int; device::Int; func::Int
end
Base.show(io::IO, a::PciAddress) = print(io, string(a.bus, base = 16, pad = 2), ":", string(a.device, base = 16, pad = 2), ".", string(a.func, base = 16))
Base.isless(a::PciAddress, b::PciAddress) = (a.bus, a.device, a.func) < (b.bus, b.device, b.func)

"A BAR of a PCIe function."
struct PciBar
    index::Int; size::UInt64; type::Int
end

"A PCIe link speed and width, decoded from Link Status or Link Capabilities."
struct PcieLink
    speed_code::Int; width::Int
end
"From the Link Status register (current speed and negotiated width)."
link_from_status(s::Integer) = PcieLink(s & 0xF, (s >> 4) & 0x3F)
"From the low 16 bits of Link Capabilities (maximum speed and width)."
link_from_capabilities(c::Integer) = PcieLink(c & 0xF, (c >> 4) & 0x3F)
isup(l::PcieLink) = l.speed_code > 0 && l.width > 0
"PCIe generation: 1 (2.5 GT/s) to 6 (64 GT/s)."
generation(l::PcieLink) = l.speed_code
gigatransfers(l::PcieLink) = get((2.5, 5.0, 8.0, 16.0, 32.0, 64.0), l.speed_code, 0.0)
"Line encoding efficiency: 8b/10b, 128b/130b, or FLIT mode."
encoding(l::PcieLink) = l.speed_code in (1, 2) ? 8 / 10 : l.speed_code in (3, 4, 5) ? 128 / 130 : l.speed_code == 6 ? 242 / 256 : 0.0
"Raw per-direction bandwidth after line encoding, GB/s (before protocol overhead)."
gigabytes_per_second(l::PcieLink) = gigatransfers(l) * encoding(l) * l.width / 8
Base.show(io::IO, l::PcieLink) = isup(l) ?
    print(io, "PCIe Gen", generation(l), " x", l.width, " (", gigatransfers(l), " GT/s, ", round(gigabytes_per_second(l), digits = 2), " GB/s)") :
    print(io, "down")

"The QDMA IP on one PCIe function, as probed by the driver."
Base.@kwdef struct QdmaInfo
    present::Bool = false
    ip_type::String = ""                 # e.g. "CPM5 QDMA" or "EQDMA Soft IP"
    device_type::String = ""
    version::String = ""                 # Vivado release
    hardware_queue_count::Int = 0        # queues the IP supports in total
    queue_count::Int = 0                 # queues assigned to this function (qmax)
    queue_base::Int = 0                  # its first hardware queue (qbase)
    function_id::Int = 0
    physical_function_count::Int = 0
    is_master_pf::Bool = false
    mm_enabled::Bool = false
    st_enabled::Bool = false
    mm_channels::Int = 0
    config_bar::Int = 0
    user_bar::Union{Nothing,Int} = nothing     # AXI-Lite master BAR
    bypass_bar::Union{Nothing,Int} = nothing   # AXI bridge master BAR
    ring_sizes::Vector{Int} = Int[]            # usable entries for ring size index 0..15
    initialized::Bool = false
end

function QdmaInfo(i::Native.AqDeviceInfo)
    i.qdma_present || return QdmaInfo()
    QdmaInfo(present = true, ip_type = i.ip_string, device_type = i.device_string, version = i.version_string,
             hardware_queue_count = i.hw_num_queues, queue_count = i.queue_max, queue_base = i.queue_base,
             function_id = i.function_id, physical_function_count = i.num_pfs, is_master_pf = i.is_master_pf,
             mm_enabled = i.mm_enabled, st_enabled = i.st_enabled, mm_channels = i.mm_channel_max,
             config_bar = i.config_bar, user_bar = i.user_bar >= 0 ? Int(i.user_bar) : nothing,
             bypass_bar = i.bypass_bar >= 0 ? Int(i.bypass_bar) : nothing,
             ring_sizes = [r > 0 ? Int(r) - 1 : 0 for r in i.ring_sizes], initialized = i.initialized)
end

"Queue directions (dma-ctl \"dir h2c|c2h|bi\"), as a bit mask: `H2C | C2H == BIDIRECTIONAL`."
@enum QdmaDirections::UInt32 NO_DIRECTION = 0 H2C = 1 C2H = 2 BIDIRECTIONAL = 3
Base.:|(a::QdmaDirections, b::QdmaDirections) = QdmaDirections(UInt32(a) | UInt32(b))
Base.:&(a::QdmaDirections, b::QdmaDirections) = QdmaDirections(UInt32(a) & UInt32(b))
"Does `a` include every direction of `b`?"
hasdir(a::QdmaDirections, b::QdmaDirections) = UInt32(a) & UInt32(b) == UInt32(b)
"The single directions in a mask, H2C first."
singles(d::QdmaDirections) = filter(x -> hasdir(d, x), [H2C, C2H])
dirmask(d::QdmaDirections) = d == NO_DIRECTION ? throw(ArgumentError("no queue direction given")) : UInt32(d)
"The driver's AQ_DIR_* for a single direction."
aqdir(d::QdmaDirections) = d == H2C ? Native.AQ_DIR_H2C : d == C2H ? Native.AQ_DIR_C2H : throw(ArgumentError("$d is not a single direction"))

"Queue mode (dma-ctl \"mode mm|st\"). Streaming is not implemented by the macOS driver yet."
@enum QdmaQueueMode::UInt32 MEMORY_MAPPED = 0 STREAMING = 1

"Per-direction queue state."
@enum QdmaQueueState::UInt8 QUEUE_NONE = 0 QUEUE_ADDED = 1 QUEUE_STARTED = 2

"Options for adding a queue (dma-ctl q add)."
Base.@kwdef struct QdmaQueueOptions
    mode::QdmaQueueMode = MEMORY_MAPPED
    ring_size_index::Int = 0       # idx_ringsz: index into the global ring size table (0-15)
    keyhole_aperture::UInt32 = 0   # aperture_sz in bytes; 0 for none
    mm_channel::Int = 0            # mm_chn
end

"Counters and state of one direction of a queue."
struct QdmaDirectionStatus
    state::QdmaQueueState
    producer_index::UInt32; consumer_index::UInt32
    bytes::UInt64; requests::UInt64; errors::UInt64
end

"A queue as the driver lists it (dma-ctl q list / dev stat)."
struct QdmaQueueStatus
    index::Int; hardware_queue_id::Int; mode::QdmaQueueMode; ring_entries::Int
    h2c::QdmaDirectionStatus; c2h::QdmaDirectionStatus
end
function QdmaQueueStatus(q::Native.AqQueueInfo)
    d(k) = QdmaDirectionStatus(QdmaQueueState(q.state[k]), q.pidx[k], q.cidx[k], q.bytes[k], q.requests[k], q.errors[k])
    QdmaQueueStatus(q.queue_index, q.hw_queue_id, QdmaQueueMode(q.mode), q.ring_entries, d(1), d(2))
end
Base.getindex(s::QdmaQueueStatus, d::QdmaDirections) = d == H2C ? s.h2c : d == C2H ? s.c2h : throw(ArgumentError("$d is not a single direction"))
"Is any direction of the queue added or started?"
inuse(s::QdmaQueueStatus) = s.h2c.state != QUEUE_NONE || s.c2h.state != QUEUE_NONE
