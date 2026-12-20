# The Alveo Management Controller's shared memory window in PF0 BAR0 (AmcInfo.cs), read as the AMI VFIO backend does
# (sw/AMI/api/vfio-driver: ami_amc_shared_mem.h, gcq_userspace.c). Read only: no command is ever sent to the AMC.

"AMC firmware version."
struct AmcVersion
    major::Int; minor::Int; patch::Int
end
Base.show(io::IO, v::AmcVersion) = print(io, v.major, ".", v.minor, ".", v.patch)

const AMC_SHARED_MEM_OFFSET = 0x1000
const AMC_MAGIC = 0x564D_5230            # "VMR0"
const AMC_STATUS_READY = 0x0101_0101
const AMC_LOG_ENTRY_SIZE = 96
const AMC_LOG_MAX_RECORDS = 50
# struct amc_shared_mem field offsets
const AMC_OFF_STATUS_OFF = 12
const AMC_OFF_UUID_OFF = 20
const AMC_OFF_UUID_LEN = 24
const AMC_OFF_LOG_INDEX = 28
const AMC_OFF_LOG_BUF_OFF = 32

"State of the AMC, its version and the logic UUID of the loaded PDI."
Base.@kwdef struct AmcInfo
    present::Bool = false                       # the window carries the AMC magic
    ready::Bool = false
    status::UInt32 = 0
    logic_uuid::Union{Nothing,String} = nothing # 32 hex digits, as ami_tool shows it
    version::Union{Nothing,AmcVersion} = nothing
end
const AMC_NOT_PRESENT = AmcInfo()
amc_state(a::AmcInfo) = !a.present ? "not detected" : a.ready ? "READY" : "0x" * string(a.status, base = 16, pad = 8)

"""
Reads the AMC window through BAR `bar` (BAR0 of PF0) of `conn`. `version = false` skips the scan of the log ring for
the version (about 1200 register reads), for a quick check of the state and the loaded PDI.
"""
function read_amc(conn::Native.QdmaDriverConnection; bar::Integer = 0, version::Bool = true)
    rd(off) = try
        Native.read_register(conn, bar, AMC_SHARED_MEM_OFFSET + off)
    catch e
        e isa Native.QdmaDriverError || rethrow()
        nothing
    end
    rd(0) == AMC_MAGIC || return AMC_NOT_PRESENT
    status = something(rd(something(rd(AMC_OFF_STATUS_OFF), 0)), 0) % UInt32
    AmcInfo(present = true, status = status, ready = status == AMC_STATUS_READY,
            logic_uuid = amc_uuid(rd), version = version ? amc_version_from_log(rd) : nothing)
end

function amc_uuid(rd)
    off = rd(AMC_OFF_UUID_OFF)
    (off === nothing || rd(AMC_OFF_UUID_LEN) != 16) && return nothing
    b = zeros(UInt8, 16)
    for w in 0:3
        v = rd(off + 4w)
        v === nothing && return nothing
        b[4w+1:4w+4] .= reinterpret(UInt8, [htol(UInt32(v))])   # little endian, as in BAR memory
    end
    format_uuid(b)
end

"""
ami_format_logic_uuid(): a 32-bit parentUniqueId in the first four bytes is shown right-aligned; otherwise all 16
bytes in order.
"""
function format_uuid(b::AbstractVector{UInt8})
    if all(iszero, b[5:16]) && any(!iszero, b[1:4])
        return string(ltoh(reinterpret(UInt32, b[1:4])[1]), base = 16, pad = 32)
    end
    bytes2hex(b)
end

"""
gcq_userspace_get_amc_version_from_log(): newest to oldest, find "AMC" followed by an optional separator and
major.minor.patch. Unlike AMI, this also scans the wrapped part of the ring.
"""
function amc_version_from_log(rd)
    index = rd(AMC_OFF_LOG_INDEX); bufoff = rd(AMC_OFF_LOG_BUF_OFF)
    (index === nothing || bufoff === nothing || index > AMC_LOG_MAX_RECORDS || bufoff == 0) && return nothing
    rec = zeros(UInt8, AMC_LOG_ENTRY_SIZE)
    for k in 0:AMC_LOG_MAX_RECORDS-1
        i = mod(Int(index) - 1 - k, AMC_LOG_MAX_RECORDS)
        recoff = bufoff + i * AMC_LOG_ENTRY_SIZE
        for w in 0:AMC_LOG_ENTRY_SIZE÷4-1
            rec[4w+1:4w+4] .= reinterpret(UInt8, [htol(UInt32(something(rd(recoff + 4w), 0)))])
        end
        nul = findfirst(==(0x00), rec)
        v = parse_amc_version(String(rec[1:(nul === nothing ? end : nul - 1)]))
        v === nothing || return v
    end
    nothing
end

function parse_amc_version(msg::AbstractString)
    for m in eachmatch(r"amc[ :vV]*([0-9.]+)"i, msg)
        parts = split(m.captures[1], '.')
        length(parts) >= 3 || continue
        v = tryparse.(Int, parts[1:3])
        any(isnothing, v) && continue
        all(<(100), v) && return AmcVersion(v...)
    end
    nothing
end
