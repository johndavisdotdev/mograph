# Mirror of the driver's AlveoQDMAShared.h (ABI 1), after Darwin.V80Lib.Native/AlveoQdmaAbi.cs.
#
# The header uses #pragma pack(4): 64-bit fields may sit at offsets that are only 4-aligned (aq_queue_info.bytes is at
# 36), which a Julia struct (natural alignment) cannot reproduce. So the two structs that come out of the driver are
# received as raw bytes and decoded at the header's offsets; `aq_queue_conf` (six uint32) is an ordinary isbits struct.

const ABI_VERSION = UInt32(1)                          # kAQABIVersion

const PROP_DEVICE_NAME = "QDMADeviceName"              # kAQPropDeviceName
const PROP_ABI_VERSION = "QDMAABIVersion"              # kAQPropABIVersion
const PROP_PRODUCT_NAME = "QDMAProductName"            # kAQPropProductName (driver build 4+)
const SERVICE_CLASS_NAME = "Alveo_v80_QDMA_MacOS_Driver"

const MAX_BARS = 6                                     # AQ_MAX_BARS
const TEXT_MAX = 64 * 1024                             # AQ_TEXT_MAX
const INLINE_TRANSFER_MAX = 4096                       # AQ_INLINE_XFER_MAX

"Native sizes (sizeof) from the C header."
const SIZEOF_BAR_INFO = 16
const SIZEOF_DEVICE_INFO = 316
const SIZEOF_QUEUE_CONF = 24
const SIZEOF_QUEUE_INFO = 84

"External method selectors (IOConnectCallMethod)."
@enum AqSelector::UInt32 begin
    SEL_GET_DEVICE_INFO = 0  # out struct aq_device_info
    SEL_REG_READ = 1         # in [bar, offset] out [value]
    SEL_REG_WRITE = 2        # in [bar, offset, value]
    SEL_CFG_READ = 3         # in [offset, width] out [value]
    SEL_CFG_WRITE = 4        # in [offset, width, value]
    SEL_DEV_CONFIG = 5       # in [qmax, qbase (-1 = auto)]
    SEL_QUEUE_ADD = 6        # in struct aq_queue_conf
    SEL_QUEUE_START = 7      # in [qidx, dir_mask]
    SEL_QUEUE_STOP = 8       # in [qidx, dir_mask]
    SEL_QUEUE_DEL = 9        # in [qidx, dir_mask]
    SEL_QUEUE_LIST = 10      # out struct aq_queue_info[], out [bytes]
    SEL_QUEUE_DUMP = 11      # in [qidx, dir] out text, out [bytes]
    SEL_REG_DUMP = 12        # out text, out [bytes]
    SEL_XFER = 13            # in [qidx, dir, ep_addr, timeout_ms] + struct in/out, out [bytes_done]
end

"AQ_DIR_*: one transfer direction."
const AQ_DIR_H2C = UInt32(0)
const AQ_DIR_C2H = UInt32(1)

"AQ_DIR_MASK_*: directions for queue add/start/stop/delete."
const AQ_DIR_MASK_H2C = UInt32(1) << 0
const AQ_DIR_MASK_C2H = UInt32(1) << 1

"AQ_MODE_*: memory mapped; streaming is reserved (the driver does not implement it)."
const AQ_MODE_MM = UInt32(0)
const AQ_MODE_ST = UInt32(1)

"AQ_QSTATE_*."
const AQ_QSTATE_NONE = 0x00
const AQ_QSTATE_ADDED = 0x01
const AQ_QSTATE_STARTED = 0x02

"struct aq_queue_conf (24 bytes)."
struct AqQueueConf
    queue_index::UInt32     # relative to this function's qbase
    mode::UInt32
    directions::UInt32      # AQ_DIR_MASK_*
    ring_size_index::UInt32 # 0..15, index into the global ring size CSRs
    aperture::UInt32        # keyhole aperture in bytes; 0 = none
    mm_channel::UInt32
end

"struct aq_bar_info, decoded."
struct AqBarInfo
    size::UInt64      # 0 = BAR not implemented
    type::UInt8       # kPCIBARType*
    mem_index::UInt8  # DriverKit memory index
end

"struct aq_device_info (316 bytes), decoded."
struct AqDeviceInfo
    abi_version::UInt32
    vendor_id::UInt16; device_id::UInt16; subsystem_vendor_id::UInt16; subsystem_id::UInt16
    revision::UInt8; bus::UInt8; device::UInt8; func::UInt8
    name::String                          # qdma<bbddf>
    bars::NTuple{MAX_BARS,AqBarInfo}
    link_status::UInt16                   # PCIe Link Status register
    link_cap_speed_width::UInt16          # low 16 bits of Link Capabilities
    qdma_present::Bool
    config_bar::UInt8
    user_bar::Int8                        # -1 if none
    bypass_bar::Int8                      # -1 if none
    ip_type::UInt8; device_type::UInt8; vivado_release::UInt8
    is_master_pf::Bool; mm_enabled::Bool; st_enabled::Bool
    mm_channel_max::UInt8; num_pfs::UInt8
    function_id::UInt16
    hw_num_queues::UInt16                 # queues supported by the IP
    queue_max::UInt16                     # queues assigned to this function
    queue_base::UInt16
    initialized::Bool
    ip_string::String; device_string::String; version_string::String
    ring_sizes::NTuple{16,UInt32}         # global ring size CSRs (entries incl. the status slot)
end

"struct aq_queue_info (84 bytes), decoded. Two-element tuples are [H2C, C2H]."
struct AqQueueInfo
    queue_index::UInt32
    hw_queue_id::UInt32
    mode::UInt32
    ring_entries::UInt32                  # usable descriptors
    state::NTuple{2,UInt8}
    pidx::NTuple{2,UInt32}
    cidx::NTuple{2,UInt32}
    bytes::NTuple{2,UInt64}               # since add
    requests::NTuple{2,UInt64}
    errors::NTuple{2,UInt64}
end

# Little-endian loads at a byte offset (0-based, as in the header).
@inline ld(::Type{T}, b::AbstractVector{UInt8}, off::Integer) where T =
    GC.@preserve b unsafe_load(Ptr{T}(pointer(b, off + 1)))
cstring(b::AbstractVector{UInt8}, off, len) = (s = view(b, off+1:off+len); n = findfirst(==(0x00), s); String(s[1:(n === nothing ? len : n - 1)]))

function decode_device_info(b::AbstractVector{UInt8})
    length(b) >= SIZEOF_DEVICE_INFO || throw(ArgumentError("aq_device_info needs $SIZEOF_DEVICE_INFO bytes, got $(length(b))"))
    bars = ntuple(k -> AqBarInfo(ld(UInt64, b, 32 + 16(k - 1)), b[32+16(k-1)+9], b[32+16(k-1)+10]), MAX_BARS)
    AqDeviceInfo(
        ld(UInt32, b, 0),
        ld(UInt16, b, 4), ld(UInt16, b, 6), ld(UInt16, b, 8), ld(UInt16, b, 10),
        b[13], b[14], b[15], b[16],
        cstring(b, 16, 16),
        bars,
        ld(UInt16, b, 128), ld(UInt16, b, 130),
        b[133] != 0, b[134], reinterpret(Int8, b[135]), reinterpret(Int8, b[136]),
        b[137], b[138], b[139],
        b[140] != 0, b[141] != 0, b[142] != 0,
        b[143], b[144],
        ld(UInt16, b, 144), ld(UInt16, b, 146), ld(UInt16, b, 148), ld(UInt16, b, 150),
        b[153] != 0,
        cstring(b, 156, 32), cstring(b, 188, 32), cstring(b, 220, 32),
        ntuple(k -> ld(UInt32, b, 252 + 4(k - 1)), 16))
end

function decode_queue_info(b::AbstractVector{UInt8}, off::Integer = 0)
    pair(T, o) = (ld(T, b, off + o), ld(T, b, off + o + sizeof(T)))
    AqQueueInfo(ld(UInt32, b, off), ld(UInt32, b, off + 4), ld(UInt32, b, off + 8), ld(UInt32, b, off + 12),
                (b[off+17], b[off+18]), pair(UInt32, 20), pair(UInt32, 28),
                pair(UInt64, 36), pair(UInt64, 52), pair(UInt64, 68))
end

"Throws if a struct the driver reads does not have its native size (the decoded ones are checked by offset)."
function validate_layout()
    sizeof(AqQueueConf) == SIZEOF_QUEUE_CONF || error("AqQueueConf is $(sizeof(AqQueueConf)) bytes; native is $SIZEOF_QUEUE_CONF.")
    # the last field of each decoded struct ends exactly at its native size
    252 + 16 * 4 == SIZEOF_DEVICE_INFO || error("aq_device_info offsets do not add up")
    68 + 16 == SIZEOF_QUEUE_INFO || error("aq_queue_info offsets do not add up")
    nothing
end
