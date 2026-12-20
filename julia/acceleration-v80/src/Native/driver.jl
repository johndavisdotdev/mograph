# The driver's I/O Registry entries and user client connections (QdmaDriverService.cs, QdmaDriverConnection.cs).

"A failed IOKit call to the QDMA driver; `kr` is the IOReturn / kern_return_t."
struct QdmaDriverError <: Exception
    operation::String
    kr::Int32
end
Base.showerror(io::IO, e::QdmaDriverError) =
    print(io, "QdmaDriverError: ", e.operation, ": ", mach_error_string(e.kr), " (0x", string(e.kr % UInt32, base = 16, pad = 8), ")")

# Common IOReturn values (IOKit/IOReturn.h) returned by the driver.
const IO_RETURN_BAD_ARGUMENT = reinterpret(Int32, 0xE00002C2)
const IO_RETURN_NO_MEMORY = reinterpret(Int32, 0xE00002BD)
const IO_RETURN_NOT_READY = reinterpret(Int32, 0xE00002D8)
const IO_RETURN_BUSY = reinterpret(Int32, 0xE00002D5)
const IO_RETURN_TIMEOUT = reinterpret(Int32, 0xE00002D6)
const IO_RETURN_UNSUPPORTED = reinterpret(Int32, 0xE00002C7)
const IO_RETURN_NOT_PERMITTED = reinterpret(Int32, 0xE00002E2)
const IO_RETURN_NO_DEVICE = reinterpret(Int32, 0xE00002C0)

check(kr::Integer, operation) = kr == KERN_SUCCESS || throw(QdmaDriverError(String(operation), kr % Int32))

# ── Service ──────────────────────────────────────────────────────────────────

"""
One PCIe function bound to the Alveo V80 QDMA DriverKit extension, as found in the I/O Registry. Owns a reference
to the registry entry: `close` it (or let the GC finalize it).
"""
mutable struct QdmaDriverService
    entry::UInt32
    const name::String                         # qdma<bb><dd><f>, e.g. qdma08000
    const product_name::Union{Nothing,String}  # AlveoProductName, or nothing for older drivers
    const abi_version::UInt32
    const registry_entry_id::UInt64            # stable while the device stays attached
    function QdmaDriverService(entry::UInt32, name::String)
        product = registry_string(entry, PROP_PRODUCT_NAME)
        abi = something(registry_int(entry, PROP_ABI_VERSION), 0)
        _, id = IORegistryEntryGetRegistryEntryID(entry)
        finalizer(close, new(entry, name, product, UInt32(abi), id))
    end
end

Base.isopen(s::QdmaDriverService) = s.entry != 0
function Base.close(s::QdmaDriverService)
    s.entry == 0 && return nothing
    e = s.entry; s.entry = 0
    IOObjectRelease(e)
    nothing
end
Base.show(io::IO, s::QdmaDriverService) = print(io, s.product_name === nothing ? s.name : "$(s.name) ($(s.product_name))")

function copy_property(f, entry::UInt32, key::AbstractString)
    cf = with_cfstring(k -> IORegistryEntryCreateCFProperty(entry, k), key)
    cf == C_NULL && return nothing
    try
        f(cf)
    finally
        CFRelease(cf)
    end
end
registry_string(entry::UInt32, key) = copy_property(cf_to_string, entry, key)
registry_int(entry::UInt32, key) = copy_property(cf_to_int64, entry, key)

registry_string(s::QdmaDriverService, key) = (isopen(s) || throw(ArgumentError("$(s.name) is closed")); registry_string(s.entry, key))
registry_int(s::QdmaDriverService, key) = (isopen(s) || throw(ArgumentError("$(s.name) is closed")); registry_int(s.entry, key))

"Every function bound to the driver, sorted by name. Close each when done."
function enumerate_services()
    # dexts register as IOUserService; keep the entries that publish the driver's device name
    matching = IOServiceMatching("IOUserService")
    matching == C_NULL && return QdmaDriverService[]
    kr, it = IOServiceGetMatchingServices(matching)
    check(kr, "IOServiceGetMatchingServices")
    found = QdmaDriverService[]
    try
        while (obj = IOIteratorNext(it)) != 0
            name = registry_string(obj, PROP_DEVICE_NAME)
            if name === nothing
                IOObjectRelease(obj)
            else
                push!(found, QdmaDriverService(obj, name))
            end
        end
    finally
        IOObjectRelease(it)
    end
    sort!(found, by = s -> s.name)
end

# ── Connection ───────────────────────────────────────────────────────────────

"""
An open user client connection to one function of the QDMA driver: one typed method per external selector. The
driver serializes control calls and each queue's transfers, so calls may come from several threads; but `close` must
not race with calls in flight.
"""
mutable struct QdmaDriverConnection
    port::UInt32
    const name::String
    QdmaDriverConnection(port::UInt32, name::String) = finalizer(close, new(port, name))
end

"Opens a user client connection to this function."
function Base.open(s::QdmaDriverService)
    isopen(s) || throw(ArgumentError("$(s.name) is closed"))
    kr, port = IOServiceOpen(s.entry)
    check(kr, "IOServiceOpen($(s.name))")
    QdmaDriverConnection(port, s.name)
end

Base.isopen(c::QdmaDriverConnection) = c.port != 0
function Base.close(c::QdmaDriverConnection)
    c.port == 0 && return nothing
    p = c.port; c.port = 0
    IOServiceClose(p)
    nothing
end
Base.show(io::IO, c::QdmaDriverConnection) = print(io, "QdmaDriverConnection(", c.name, isopen(c) ? "" : ", closed", ")")

"Output buffer size for the text and list selectors."
const LARGE_OUTPUT = TEXT_MAX * 4

"""
One IOConnectCallMethod. `input`: scalar inputs; `instruct`: input struct bytes (pointer and length, kept alive by
the caller); `nout`: scalar outputs wanted; `outstruct`: output struct buffer and its capacity. Returns the scalar
outputs and the output struct's length.
"""
function call_method(c::QdmaDriverConnection, sel::AqSelector, input::Vector{UInt64}, what;
                     instruct::Ptr{Cvoid} = C_NULL, ninstruct::Integer = 0, nout::Integer = 0,
                     outstruct::Ptr{Cvoid} = C_NULL, noutstruct::Integer = 0)
    isopen(c) || throw(ArgumentError("$(c.name): connection is closed"))
    out = zeros(UInt64, max(nout, 1)); outcnt = UInt32[nout]; outlen = Csize_t[noutstruct]
    kr = GC.@preserve input out outcnt outlen IOConnectCallMethod(
        c.port, UInt32(sel),
        isempty(input) ? Ptr{UInt64}(C_NULL) : pointer(input), UInt32(length(input)),
        instruct, Csize_t(ninstruct),
        nout == 0 ? Ptr{UInt64}(C_NULL) : pointer(out), nout == 0 ? Ptr{UInt32}(C_NULL) : pointer(outcnt),
        outstruct, outstruct == C_NULL ? Ptr{Csize_t}(C_NULL) : pointer(outlen))
    check(kr, what)
    out, Int(outlen[1])
end

# ── Device ──

function get_device_info(c::QdmaDriverConnection)
    buf = zeros(UInt8, SIZEOF_DEVICE_INFO)
    GC.@preserve buf call_method(c, SEL_GET_DEVICE_INFO, UInt64[], "get device info";
                                 outstruct = Ptr{Cvoid}(pointer(buf)), noutstruct = length(buf))
    decode_device_info(buf)
end

"A 32-bit read of a BAR of this function."
read_register(c::QdmaDriverConnection, bar::Integer, offset::Integer) =
    call_method(c, SEL_REG_READ, UInt64[bar, offset], "$(c.name) reg read bar $bar 0x$(string(offset, base = 16))"; nout = 1)[1][1] % UInt32

"A 32-bit write to a BAR of this function."
write_register(c::QdmaDriverConnection, bar::Integer, offset::Integer, value::Integer) =
    (call_method(c, SEL_REG_WRITE, UInt64[bar, offset, value % UInt32], "$(c.name) reg write bar $bar 0x$(string(offset, base = 16))"); nothing)

"PCI configuration space read; `width` is 1, 2 or 4 bytes."
read_config(c::QdmaDriverConnection, offset::Integer, width::Integer = 4) =
    call_method(c, SEL_CFG_READ, UInt64[offset, width], "$(c.name) config read 0x$(string(offset, base = 16))"; nout = 1)[1][1] % UInt32

write_config(c::QdmaDriverConnection, offset::Integer, value::Integer, width::Integer = 4) =
    (call_method(c, SEL_CFG_WRITE, UInt64[offset, width, value % UInt32], "$(c.name) config write 0x$(string(offset, base = 16))"); nothing)

"Assigns queues to this function (FMAP). Fails with IO_RETURN_BUSY while queues exist. `qbase = nothing`: automatic."
configure_device(c::QdmaDriverConnection, qmax::Integer, qbase::Union{Nothing,Integer} = nothing) =
    (call_method(c, SEL_DEV_CONFIG, UInt64[qmax, qbase === nothing ? typemax(UInt64) : qbase], "$(c.name) dev config"); nothing)

# ── Queues ──

function add_queue(c::QdmaDriverConnection, conf::AqQueueConf)
    r = Ref(conf)
    GC.@preserve r call_method(c, SEL_QUEUE_ADD, UInt64[], "$(c.name) queue add $(conf.queue_index)";
                               instruct = Ptr{Cvoid}(Base.unsafe_convert(Ptr{AqQueueConf}, r)), ninstruct = sizeof(AqQueueConf))
    nothing
end

start_queue(c::QdmaDriverConnection, index::Integer, dirs::UInt32) =
    (call_method(c, SEL_QUEUE_START, UInt64[index, dirs], "$(c.name) queue start $index"); nothing)
stop_queue(c::QdmaDriverConnection, index::Integer, dirs::UInt32) =
    (call_method(c, SEL_QUEUE_STOP, UInt64[index, dirs], "$(c.name) queue stop $index"); nothing)
delete_queue(c::QdmaDriverConnection, index::Integer, dirs::UInt32) =
    (call_method(c, SEL_QUEUE_DEL, UInt64[index, dirs], "$(c.name) queue delete $index"); nothing)

function list_queues(c::QdmaDriverConnection)
    buf = zeros(UInt8, LARGE_OUTPUT)
    out, _ = GC.@preserve buf call_method(c, SEL_QUEUE_LIST, UInt64[], "$(c.name) queue list"; nout = 1,
                                          outstruct = Ptr{Cvoid}(pointer(buf)), noutstruct = length(buf))
    count = Int(min(out[1], LARGE_OUTPUT)) ÷ SIZEOF_QUEUE_INFO
    [decode_queue_info(buf, SIZEOF_QUEUE_INFO * (k - 1)) for k in 1:count]
end

function text_method(c::QdmaDriverConnection, sel::AqSelector, input::Vector{UInt64}, what)
    buf = zeros(UInt8, LARGE_OUTPUT)
    out, _ = GC.@preserve buf call_method(c, sel, input, what; nout = 1, outstruct = Ptr{Cvoid}(pointer(buf)), noutstruct = length(buf))
    String(buf[1:Int(min(out[1], LARGE_OUTPUT))])
end
dump_queue(c::QdmaDriverConnection, index::Integer, dir::UInt32) = text_method(c, SEL_QUEUE_DUMP, UInt64[index, dir], "$(c.name) queue dump $index")
dump_registers(c::QdmaDriverConnection) = text_method(c, SEL_REG_DUMP, UInt64[], "$(c.name) reg dump")

# ── Data path ──

"""
Host to card: one synchronous MM transfer of `nbytes` at `ptr` to `card_address`. Buffers over 4 KiB are DMA'd in
place (zero copy); page-aligned buffers (`dma_alloc`) map to the fewest DMA segments. Returns bytes transferred. The
memory at `ptr` must stay alive for the call.
"""
write_to_card(c::QdmaDriverConnection, queue::Integer, card_address::Integer, ptr::Ptr, nbytes::Integer; timeout_ms::Integer = 10_000) =
    Int(call_method(c, SEL_XFER, UInt64[queue, AQ_DIR_H2C, card_address, timeout_ms],
                    "$(c.name) queue $queue H2C @0x$(string(card_address, base = 16))";
                    instruct = Ptr{Cvoid}(ptr), ninstruct = nbytes, nout = 1)[1][1])

"Card to host: fills `nbytes` at `ptr` from `card_address`. Returns bytes transferred."
read_from_card(c::QdmaDriverConnection, queue::Integer, card_address::Integer, ptr::Ptr, nbytes::Integer; timeout_ms::Integer = 10_000) =
    Int(call_method(c, SEL_XFER, UInt64[queue, AQ_DIR_C2H, card_address, timeout_ms],
                    "$(c.name) queue $queue C2H @0x$(string(card_address, base = 16))";
                    nout = 1, outstruct = Ptr{Cvoid}(ptr), noutstruct = nbytes)[1][1])
