# Queue and device management for one QDMA function (QdmaQueueManager.cs, QdmaQueue.cs, QdmaQueueStream.cs), after
# the Linux dma-ctl commands (https://xilinx.github.io/dma_ip_drivers/master/QDMA/linux-kernel/html/dmactl.html):
#
#   dev list                  enumerate_cards, describe
#   dev qmax                  set_qmax!            (Linux: sysfs qmax)
#   q add / start / stop / del  add_queue!, start_queue!, stop_queue!, delete_queue!
#   q list / dev stat         list_queues
#   q dump                    dump_queue
#   reg dump / read / write   dump_registers, read_register, write_register
#
# `connect` adds and starts a queue in one step and returns a QdmaQueue for transfers, like opening
# /dev/qdma<bdf>-MM-<n>; closing it stops and deletes exactly what `connect` brought up.

"Queue management for the QDMA function `fn` (the dma-ctl equivalent)."
struct QdmaQueueManager
    fn::XilinxPcieFunction
end
queues(f::XilinxPcieFunction) = QdmaQueueManager(f)
conn(m::QdmaQueueManager) = m.fn.connection
device_name(m::QdmaQueueManager) = name(m.fn)

"Current QDMA information (re-read from the driver)."
qdma_info(m::QdmaQueueManager) = refresh!(m.fn).qdma

"One line in the format of \"dma-ctl dev list\"."
function describe(m::QdmaQueueManager)
    q = qdma_info(m); a = m.fn.address
    q.present ? "$(device_name(m))\t$a\tmax QP: $(q.queue_count), $(q.queue_base)~$(q.queue_base + q.queue_count - 1)" :
                "$(device_name(m))\t$a\t(no QDMA)"
end

# ── dev ──

"""
Assigns `qmax` queues to this function, starting at `qbase` (nothing: next to the other functions). Only possible
while the function has no queues.
"""
function set_qmax!(m::QdmaQueueManager, qmax::Integer; qbase::Union{Nothing,Integer} = nothing)
    qmax >= 0 || throw(ArgumentError("qmax must not be negative"))
    Native.configure_device(conn(m), qmax, qbase)
    refresh!(m.fn)
    nothing
end

# ── q ──

function add_queue!(m::QdmaQueueManager, index::Integer, dirs::QdmaDirections = BIDIRECTIONAL,
                    options::QdmaQueueOptions = QdmaQueueOptions())
    options.mode == STREAMING && throw(ArgumentError("streaming (ST) queues are not implemented by the macOS driver yet"))
    0 <= options.ring_size_index <= 15 || throw(ArgumentError("ring_size_index must be 0-15"))
    Native.add_queue(conn(m), Native.AqQueueConf(index, UInt32(options.mode), dirmask(dirs), options.ring_size_index,
                                                 options.keyhole_aperture, options.mm_channel))
end
start_queue!(m::QdmaQueueManager, index::Integer, dirs::QdmaDirections = BIDIRECTIONAL) = Native.start_queue(conn(m), index, dirmask(dirs))
stop_queue!(m::QdmaQueueManager, index::Integer, dirs::QdmaDirections = BIDIRECTIONAL) = Native.stop_queue(conn(m), index, dirmask(dirs))
delete_queue!(m::QdmaQueueManager, index::Integer, dirs::QdmaDirections = BIDIRECTIONAL) = Native.delete_queue(conn(m), index, dirmask(dirs))

"""
The function's queues. A function with no queues assigned (qmax = 0) has an uninitialized QDMA, for which the driver
answers NotReady: that is reported as no queues.
"""
function list_queues(m::QdmaQueueManager)
    try
        QdmaQueueStatus.(Native.list_queues(conn(m)))
    catch e
        (e isa QdmaDriverError && e.kr == Native.IO_RETURN_NOT_READY && qdma_info(m).queue_count == 0) || rethrow()
        QdmaQueueStatus[]
    end
end
function get_queue(m::QdmaQueueManager, index::Integer)
    qs = list_queues(m)
    i = findfirst(q -> q.index == index, qs)
    i === nothing ? nothing : qs[i]
end

"Hardware context dump of one direction of a queue."
dump_queue(m::QdmaQueueManager, index::Integer, dir::QdmaDirections) = Native.dump_queue(conn(m), index, aqdir(dir))

"Queue indices of this function (0 … qmax−1) that no one has added, lowest first."
function free_queue_indices(m::QdmaQueueManager)
    used = Set(q.index for q in list_queues(m) if inuse(q))
    [k for k in 0:qdma_info(m).queue_count-1 if k ∉ used]
end

# ── reg ──

dump_registers(m::QdmaQueueManager) = Native.dump_registers(conn(m))
read_register(m::QdmaQueueManager, bar::Integer, offset::Integer) = Native.read_register(conn(m), bar, offset)
write_register(m::QdmaQueueManager, bar::Integer, offset::Integer, value::Integer) = Native.write_register(conn(m), bar, offset, value)
read_config(m::QdmaQueueManager, offset::Integer, width::Integer = 4) = Native.read_config(conn(m), offset, width)
write_config(m::QdmaQueueManager, offset::Integer, value::Integer, width::Integer = 4) = Native.write_config(conn(m), offset, value, width)

# ── Queue ────────────────────────────────────────────────────────────────────

"Largest single driver call; longer transfers are split (as dma-to-device does)."
const MAX_CHUNK = 64 * 1024 * 1024

"""
A started memory-mapped QDMA queue: the macOS counterpart of reading and writing /dev/qdma<bdf>-MM-<n> at a card
address. Transfers are synchronous in the driver and serialized per queue; transfers on different queues may run on
different threads at once (the driver call is GC-safe). `close` stops and deletes what `connect` brought up.
"""
mutable struct QdmaQueue
    const manager::QdmaQueueManager
    const index::Int
    const directions::QdmaDirections
    const started_here::QdmaDirections
    const added_here::QdmaDirections
    timeout_ms::Int       # per driver call
    @atomic closed::Bool
end

"Linux device node name, e.g. qdma08001-MM-0."
name(q::QdmaQueue) = "$(device_name(q.manager))-MM-$(q.index)"
status(q::QdmaQueue) = get_queue(q.manager, q.index)
Base.isopen(q::QdmaQueue) = !q.closed
Base.show(io::IO, q::QdmaQueue) = print(io, "QdmaQueue(", name(q), ", ", q.directions, q.closed ? ", closed" : "", ")")

"""
    connect(manager, index; directions = BIDIRECTIONAL, options = QdmaQueueOptions()) -> QdmaQueue
    connect(f, manager, index; ...)

Opens queue `index` for transfers, adding and starting whichever of `directions` are not yet up. Closing the queue
stops and deletes only what this call created. If bringing a direction up fails, what was already brought up is torn
down again before the error is rethrown.
"""
function connect(m::QdmaQueueManager, index::Integer; directions::QdmaDirections = BIDIRECTIONAL,
                 options::QdmaQueueOptions = QdmaQueueOptions(), timeout_ms::Integer = 10_000)
    existing = get_queue(m, index)
    added = NO_DIRECTION; started = NO_DIRECTION
    try
        for d in singles(directions)
            state = existing === nothing ? QUEUE_NONE : existing[d].state
            if state == QUEUE_NONE
                add_queue!(m, index, d, options); added = added | d
            end
            if state != QUEUE_STARTED
                start_queue!(m, index, d); started = started | d
            end
        end
    catch
        started != NO_DIRECTION && try_stop!(m, index, started)
        added != NO_DIRECTION && try_delete!(m, index, added)
        rethrow()
    end
    QdmaQueue(m, index, directions, started, added, timeout_ms, false)
end
function connect(f::Function, m::QdmaQueueManager, index::Integer; kw...)
    q = connect(m, index; kw...)
    try
        f(q)
    finally
        close(q)
    end
end

function try_stop!(m::QdmaQueueManager, index, dirs)
    try
        stop_queue!(m, index, dirs)
    catch e
        e isa Native.QdmaDriverError || rethrow()
        @warn "$(device_name(m)): stopping queue $index ($dirs) failed" exception = e
    end
end
function try_delete!(m::QdmaQueueManager, index, dirs)
    try
        delete_queue!(m, index, dirs)
    catch e
        e isa Native.QdmaDriverError || rethrow()
        @warn "$(device_name(m)): deleting queue $index ($dirs) failed" exception = e
    end
end

"Stops and deletes the directions that `connect` brought up. Idempotent."
function Base.close(q::QdmaQueue)
    (@atomicswap q.closed = true) && return nothing
    q.started_here != NO_DIRECTION && try_stop!(q.manager, q.index, q.started_here)
    q.added_here != NO_DIRECTION && try_delete!(q.manager, q.index, q.added_here)
    nothing
end

function require(q::QdmaQueue, d::QdmaDirections)
    q.closed && throw(ArgumentError("$(name(q)) is closed"))
    hasdir(q.directions, d) || throw(ArgumentError("$(name(q)) was not opened for $d"))
end

"Writes `nbytes` at `ptr` to card memory at `card_address` (H2C). The memory must stay alive for the call."
function unsafe_write_card(q::QdmaQueue, card_address::Integer, ptr::Ptr, nbytes::Integer)
    require(q, H2C)
    c = conn(q.manager); done = 0
    while done < nbytes
        n = min(MAX_CHUNK, nbytes - done)
        moved = Native.write_to_card(c, q.index, card_address + done, ptr + done, n; timeout_ms = q.timeout_ms)
        moved == n || throw(EOFError())
        done += n
    end
    nothing
end

"Reads `nbytes` of card memory at `card_address` into `ptr` (C2H)."
function unsafe_read_card(q::QdmaQueue, card_address::Integer, ptr::Ptr, nbytes::Integer)
    require(q, C2H)
    c = conn(q.manager); done = 0
    while done < nbytes
        n = min(MAX_CHUNK, nbytes - done)
        moved = Native.read_from_card(c, q.index, card_address + done, ptr + done, n; timeout_ms = q.timeout_ms)
        moved == n || throw(EOFError())
        done += n
    end
    nothing
end

"Writes the whole of `data` (a dense array of plain bits) to card memory at `card_address` (H2C)."
write_card(q::QdmaQueue, card_address::Integer, data::DenseArray) =
    GC.@preserve data unsafe_write_card(q, card_address, pointer(data), sizeof(data))

"Fills the whole of `buffer` (a dense array of plain bits) from card memory at `card_address` (C2H)."
read_card!(buffer::DenseArray, q::QdmaQueue, card_address::Integer) =
    (GC.@preserve buffer unsafe_read_card(q, card_address, pointer(buffer), sizeof(buffer)); buffer)

# ── Card memory as an IO ──

"""
Card memory as a seekable `IO`: position 0 is `base`. Reads use C2H and writes H2C on the owning queue. Not
thread-safe. `length = nothing`: an unbounded window.
"""
mutable struct CardMemoryIO <: IO
    const queue::QdmaQueue
    const base::UInt64
    const length::Union{Nothing,Int}
    position::Int
end
open_card_memory(q::QdmaQueue, base::Integer = 0; length::Union{Nothing,Integer} = nothing) = CardMemoryIO(q, base, length, 0)

Base.isreadable(io::CardMemoryIO) = hasdir(io.queue.directions, C2H)
Base.iswritable(io::CardMemoryIO) = hasdir(io.queue.directions, H2C)
Base.isopen(io::CardMemoryIO) = isopen(io.queue)
Base.position(io::CardMemoryIO) = io.position
Base.seek(io::CardMemoryIO, pos::Integer) = (pos >= 0 || throw(ArgumentError("negative position")); io.position = pos; io)
Base.skip(io::CardMemoryIO, n::Integer) = seek(io, io.position + n)
Base.seekend(io::CardMemoryIO) = io.length === nothing ? throw(ArgumentError("an unbounded window has no end")) : seek(io, io.length)
Base.eof(io::CardMemoryIO) = io.length !== nothing && io.position >= io.length
Base.bytesavailable(io::CardMemoryIO) = io.length === nothing ? typemax(Int) : max(0, io.length - io.position)

function Base.unsafe_read(io::CardMemoryIO, p::Ptr{UInt8}, n::UInt)
    n <= bytesavailable(io) || throw(EOFError())
    unsafe_read_card(io.queue, io.base + io.position, p, n)
    io.position += n
    nothing
end
function Base.unsafe_write(io::CardMemoryIO, p::Ptr{UInt8}, n::UInt)
    n <= bytesavailable(io) || throw(ArgumentError("write past the end of the card memory window"))
    unsafe_write_card(io.queue, io.base + io.position, p, n)
    io.position += n
    Int(n)
end
Base.read(io::CardMemoryIO, ::Type{UInt8}) = (r = Ref{UInt8}(0); GC.@preserve r unsafe_read(io, Base.unsafe_convert(Ptr{UInt8}, r), UInt(1)); r[])
Base.write(io::CardMemoryIO, x::UInt8) = (r = Ref(x); GC.@preserve r unsafe_write(io, Base.unsafe_convert(Ptr{UInt8}, r), UInt(1)))
