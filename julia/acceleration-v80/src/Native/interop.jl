# The macOS system libraries: IOKit, CoreFoundation and the Mach calls of libSystem (Darwin.V80Lib.Native/Interop).
#
# macOS is LP64: mach_port_t, io_object_t, kern_return_t and IOOptionBits are 32-bit; size_t is Csize_t; CFIndex (C
# long) is Int; a CF Boolean is an unsigned char. These install names resolve from the dyld shared cache.

const LIBIOKIT = "/System/Library/Frameworks/IOKit.framework/IOKit"
const LIBCF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation"
const LIBSYSTEM = "/usr/lib/libSystem.B.dylib"

const KERN_SUCCESS = Int32(0)
"kIOMainPortDefault: let IOKit pick the main port."
const MAIN_PORT_DEFAULT = UInt32(0)

# ── Mach ────────────────────────────────────────────────────────────────────

"The send right for the current task: mach_task_self() is a macro over the exported global `mach_task_self_`."
mach_task_self() = unsafe_load(cglobal((:mach_task_self_, LIBSYSTEM), UInt32))

"mach_error_string: a static string, not to be freed."
function mach_error_string(kr::Integer)
    s = ccall((:mach_error_string, LIBSYSTEM), Cstring, (Int32,), kr % Int32)
    s == C_NULL ? string("0x", string(kr % UInt32, base = 16, pad = 8)) : unsafe_string(s)
end

# ── IOKit (IOKitLib.h) ─────────────────────────────────────────────────────

"A +1 CFMutableDictionary matching services of class `name`, or C_NULL."
IOServiceMatching(name::AbstractString) = ccall((:IOServiceMatching, LIBIOKIT), Ptr{Cvoid}, (Cstring,), name)

"Consumes one reference on `matching`, even on failure. Returns (kr, iterator)."
function IOServiceGetMatchingServices(matching::Ptr{Cvoid})
    it = Ref{UInt32}(0)
    kr = ccall((:IOServiceGetMatchingServices, LIBIOKIT), Int32, (UInt32, Ptr{Cvoid}, Ref{UInt32}), MAIN_PORT_DEFAULT, matching, it)
    kr, it[]
end

"A +1 object, or 0 at the end."
IOIteratorNext(it::UInt32) = ccall((:IOIteratorNext, LIBIOKIT), UInt32, (UInt32,), it)
IOObjectRelease(obj::UInt32) = ccall((:IOObjectRelease, LIBIOKIT), Int32, (UInt32,), obj)

"A +1 CF object, or C_NULL."
IORegistryEntryCreateCFProperty(entry::UInt32, key::Ptr{Cvoid}) =
    ccall((:IORegistryEntryCreateCFProperty, LIBIOKIT), Ptr{Cvoid}, (UInt32, Ptr{Cvoid}, Ptr{Cvoid}, UInt32), entry, key, C_NULL, 0)

function IORegistryEntryGetRegistryEntryID(entry::UInt32)
    id = Ref{UInt64}(0)
    kr = ccall((:IORegistryEntryGetRegistryEntryID, LIBIOKIT), Int32, (UInt32, Ref{UInt64}), entry, id)
    kr, id[]
end

function IOServiceOpen(service::UInt32, type::Integer = 0)
    conn = Ref{UInt32}(0)
    kr = ccall((:IOServiceOpen, LIBIOKIT), Int32, (UInt32, UInt32, UInt32, Ref{UInt32}), service, mach_task_self(), type, conn)
    kr, conn[]
end

IOServiceClose(conn::UInt32) = ccall((:IOServiceClose, LIBIOKIT), Int32, (UInt32,), conn)

"""
kern_return_t IOConnectCallMethod(connection, selector, input, inputCnt, inputStruct, inputStructCnt, output,
outputCnt, outputStruct, outputStructCnt). Synchronous: it blocks until the driver answers (a DMA transfer included),
so it runs GC-safe, and other Julia threads keep collecting meanwhile. Struct buffers over 4 KiB are wired and mapped
by the kernel for the call, so Julia arrays (which never move) are safe to pass, kept alive by the caller.
"""
IOConnectCallMethod(conn::UInt32, sel::UInt32, input::Ptr{UInt64}, nin::UInt32, instruct::Ptr{Cvoid}, ninstruct::Csize_t,
                    output::Ptr{UInt64}, nout::Ptr{UInt32}, outstruct::Ptr{Cvoid}, noutstruct::Ptr{Csize_t}) =
    @ccall gc_safe = true LIBIOKIT.IOConnectCallMethod(conn::UInt32, sel::UInt32, input::Ptr{UInt64}, nin::UInt32,
        instruct::Ptr{Cvoid}, ninstruct::Csize_t, output::Ptr{UInt64}, nout::Ptr{UInt32}, outstruct::Ptr{Cvoid},
        noutstruct::Ptr{Csize_t})::Int32

# ── CoreFoundation ─────────────────────────────────────────────────────────

const CF_STRING_ENCODING_UTF8 = UInt32(0x0800_0100)
const CF_NUMBER_SINT64_TYPE = 4

CFRelease(cf::Ptr{Cvoid}) = ccall((:CFRelease, LIBCF), Cvoid, (Ptr{Cvoid},), cf)
CFGetTypeID(cf::Ptr{Cvoid}) = ccall((:CFGetTypeID, LIBCF), UInt, (Ptr{Cvoid},), cf)
CFStringGetTypeID() = ccall((:CFStringGetTypeID, LIBCF), UInt, ())
CFNumberGetTypeID() = ccall((:CFNumberGetTypeID, LIBCF), UInt, ())

"Calls f with a +1 CFString of `s`, released afterwards."
function with_cfstring(f, s::AbstractString)
    cf = ccall((:CFStringCreateWithCString, LIBCF), Ptr{Cvoid}, (Ptr{Cvoid}, Cstring, UInt32), C_NULL, s, CF_STRING_ENCODING_UTF8)
    cf == C_NULL && error("CFStringCreateWithCString failed for \"$s\"")
    try
        f(cf)
    finally
        CFRelease(cf)
    end
end

"A CFString as a String; nothing if `cf` is not a CFString."
function cf_to_string(cf::Ptr{Cvoid})
    (cf == C_NULL || CFGetTypeID(cf) != CFStringGetTypeID()) && return nothing
    len = ccall((:CFStringGetLength, LIBCF), Int, (Ptr{Cvoid},), cf)
    max = ccall((:CFStringGetMaximumSizeForEncoding, LIBCF), Int, (Int, UInt32), len, CF_STRING_ENCODING_UTF8) + 1
    buf = zeros(UInt8, max)
    ok = ccall((:CFStringGetCString, LIBCF), UInt8, (Ptr{Cvoid}, Ptr{UInt8}, Int, UInt32), cf, buf, max, CF_STRING_ENCODING_UTF8)
    ok == 0 && return nothing
    n = findfirst(==(0x00), buf)
    String(buf[1:(n === nothing ? max : n - 1)])
end

"A CFNumber as an Int64; nothing if `cf` is not a CFNumber."
function cf_to_int64(cf::Ptr{Cvoid})
    (cf == C_NULL || CFGetTypeID(cf) != CFNumberGetTypeID()) && return nothing
    v = Ref{Int64}(0)
    ok = ccall((:CFNumberGetValue, LIBCF), UInt8, (Ptr{Cvoid}, Int, Ref{Int64}), cf, CF_NUMBER_SINT64_TYPE, v)
    ok == 0 ? nothing : v[]
end
