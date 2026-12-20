using System.Buffers;
using System.Runtime.InteropServices;

namespace Darwin.V80Lib.Native;

/// <summary>
/// Page-aligned native memory (16 KiB pages on Apple silicon) for DMA.
/// Aligned buffers map to the fewest DMA segments in the driver, which allows
/// the largest single transfers. Usable as <see cref="Memory{T}"/>.
/// </summary>
public sealed unsafe class DmaBuffer : MemoryManager<byte>
{
    private byte* _ptr;
    private readonly nuint _allocated;

    public DmaBuffer(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(length);
        nuint page = (nuint)Environment.SystemPageSize;
        _allocated = ((nuint)length + page - 1) / page * page;
        _ptr = (byte*)NativeMemory.AlignedAlloc(_allocated, page);
        NativeMemory.Clear(_ptr, _allocated);
        Length = length;
    }

    public int Length { get; }

    public override Span<byte> GetSpan()
    {
        ObjectDisposedException.ThrowIf(_ptr == null, this);
        return new Span<byte>(_ptr, Length);
    }

    public override MemoryHandle Pin(int elementIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_ptr == null, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)elementIndex, (uint)Length);
        return new MemoryHandle(_ptr + elementIndex);   // native memory never moves
    }

    public override void Unpin() { }

    protected override void Dispose(bool disposing)
    {
        if (_ptr != null)
        {
            NativeMemory.AlignedFree(_ptr);
            _ptr = null;
        }
    }
}
