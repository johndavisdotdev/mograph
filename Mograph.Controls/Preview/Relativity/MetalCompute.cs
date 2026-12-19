using System.Runtime.InteropServices;

namespace Mograph.Controls.Preview.Relativity;

/// <summary>A Metal device, queue and a library of compute kernels, with shared (CPU-visible) buffers.</summary>
internal sealed unsafe class MetalCompute : IDisposable
{
    public nint Device { get; }
    readonly nint _queue;
    readonly Dictionary<string, (nint Pso, nuint Width)> _kernels = [];
    readonly List<nint> _buffers = [];

    /// <summary>A library compiled from embedded shader resources, their sources concatenated in order: one file, or a
    /// prelude and then a file that is otherwise spliced into a larger kernel (HalogenProbe.metal, then Halogen.metal).
    /// Compiled without fast math.</summary>
    public MetalCompute(params string[] resources) : this(string.Join("\n", resources.Select(ReadResource)), false) { }

    /// <summary>As <see cref="MetalCompute(string[])"/>, but compiled with the Kerr kernel's own options (fast math on), for
    /// probes of code that is spliced into the kernel and must behave there as it does in the probe.</summary>
    public static MetalCompute WithKernelOptions(params string[] resources) => new(string.Join("\n", resources.Select(ReadResource)), true);

    /// <summary>A library compiled from MSL source text (for checks of a struct's layout and the like), without fast math,
    /// or with the Kerr kernel's own options (for probes run from the kernel's whole source); pipelines are made for the
    /// kernels whose names start with <paramref name="kernelPrefix"/> (all by default).</summary>
    public static MetalCompute FromSource(string source, bool kernelOptions = false, string kernelPrefix = "") => new(source, kernelOptions, kernelPrefix);

    static string ReadResource(string resource)
    {
        using var stream = typeof(MetalCompute).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"The shader resource {resource} is missing.");
        return new StreamReader(stream).ReadToEnd();
    }

    MetalCompute(string source, bool kernelOptions, string kernelPrefix = "")
    {
        Device = Native.MTLCreateSystemDefaultDevice();
        if (Device == 0) throw new InvalidOperationException("No Metal device is available.");
        _queue = ObjC.Send(Device, ObjC.Sel("newCommandQueue"));
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            nint err = 0;
            nint options;
            if (kernelOptions) options = MetalKerrRenderer.NewKernelCompileOptions();
            else
            {
                options = ObjC.Send(ObjC.Send(ObjC.objc_getClass("MTLCompileOptions"), ObjC.Sel("alloc")), ObjC.Sel("init"));
                ObjC.Send(options, ObjC.Sel("setFastMathEnabled:"), 0);
            }
            var library = ObjC.Send(Device, ObjC.Sel("newLibraryWithSource:options:error:"), ObjC.NSString(source), options, (nint)(&err));
            ObjC.Release(options);
            if (library == 0) throw new InvalidOperationException("The relativity shaders did not compile: " + ObjC.ErrorText(err));
            var names = ObjC.Send(library, ObjC.Sel("functionNames"));
            var count = ObjC.SendU(names, ObjC.Sel("count"));
            for (nuint i = 0; i < count; i++)
            {
                var name = ObjC.FromNSString(ObjC.Send(names, ObjC.Sel("objectAtIndex:"), i))!;
                if (!name.StartsWith(kernelPrefix, StringComparison.Ordinal)) continue;
                var fn = ObjC.Send(library, ObjC.Sel("newFunctionWithName:"), ObjC.NSString(name));
                err = 0;
                var pso = ObjC.Send(Device, ObjC.Sel("newComputePipelineStateWithFunction:error:"), fn, (nint)(&err));
                ObjC.Release(fn);
                if (pso == 0) throw new InvalidOperationException($"Kernel {name}: " + ObjC.ErrorText(err));
                _kernels[name] = (pso, ObjC.SendU(pso, ObjC.Sel("maxTotalThreadsPerThreadgroup")));
            }
            ObjC.Release(library);
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }

    public nint Buffer(long bytes)
    {
        var b = ObjC.Send(Device, ObjC.Sel("newBufferWithLength:options:"), (nuint)Math.Max(16, bytes), (nuint)0);
        if (b == 0) throw new OutOfMemoryException($"Could not allocate {bytes / (1 << 20)} MB on the GPU.");
        _buffers.Add(b); return b;
    }
    /// <summary>Release a buffer made by <see cref="Buffer"/> before the device goes.</summary>
    public void Free(nint buffer) { if (buffer != 0 && _buffers.Remove(buffer)) ObjC.Release(buffer); }
    public static T* Ptr<T>(nint buffer) where T : unmanaged => (T*)ObjC.Send(buffer, ObjC.Sel("contents"));

    /// <summary>Records dispatches into one command buffer; <see cref="Commit"/> runs them in order and waits.</summary>
    public sealed class Batch
    {
        readonly MetalCompute _m; readonly nint _pool, _cmd, _enc;
        internal Batch(MetalCompute m)
        {
            _m = m; _pool = ObjC.objc_autoreleasePoolPush();
            _cmd = ObjC.Send(m._queue, ObjC.Sel("commandBuffer"));
            _enc = ObjC.Send(_cmd, ObjC.Sel("computeCommandEncoder"));
        }
        /// <summary>Run kernel over `threads` threads: the bytes at index 0, then the buffers at 1, 2, …</summary>
        public void Run<TU>(string kernel, long threads, in TU uniforms, params nint[] buffers) where TU : unmanaged
        {
            var (pso, w) = _m._kernels[kernel];
            ObjC.Send(_enc, ObjC.Sel("setComputePipelineState:"), pso);
            var uu = uniforms;
            ObjC.Send(_enc, ObjC.Sel("setBytes:length:atIndex:"), &uu, (nuint)sizeof(TU), (nuint)0);
            for (var i = 0; i < buffers.Length; i++) ObjC.Send(_enc, ObjC.Sel("setBuffer:offset:atIndex:"), buffers[i], (nuint)0, (nuint)(i + 1));
            ObjC.Send(_enc, ObjC.Sel("dispatchThreads:threadsPerThreadgroup:"), new MTLSize((nuint)threads, 1, 1), new MTLSize(Math.Min(w, 256), 1, 1));
        }
        public void Bytes<T>(int index, in T value) where T : unmanaged
        {
            var v = value; ObjC.Send(_enc, ObjC.Sel("setBytes:length:atIndex:"), &v, (nuint)sizeof(T), (nuint)index);
        }
        public double Commit()
        {
            try
            {
                ObjC.Send(_enc, ObjC.Sel("endEncoding"));
                ObjC.Send(_cmd, ObjC.Sel("commit"));
                ObjC.Send(_cmd, ObjC.Sel("waitUntilCompleted"));
                if (ObjC.SendU(_cmd, ObjC.Sel("status")) == 5) throw new InvalidOperationException("The GPU failed: " + ObjC.ErrorText(ObjC.Send(_cmd, ObjC.Sel("error"))));
                return (ObjC.SendD(_cmd, ObjC.Sel("GPUEndTime")) - ObjC.SendD(_cmd, ObjC.Sel("GPUStartTime"))) * 1000;
            }
            finally { ObjC.objc_autoreleasePoolPop(_pool); }
        }
    }
    public Batch Begin() => new(this);

    public void Dispose()
    {
        foreach (var b in _buffers) ObjC.Release(b);
        foreach (var (pso, _) in _kernels.Values) ObjC.Release(pso);
        ObjC.Release(_queue); ObjC.Release(Device);
    }
}
