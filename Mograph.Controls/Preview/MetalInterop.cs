using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Mograph.Controls.Preview;

// Pure Metal through the Objective-C runtime: no bindings package, just objc_msgSend with the signatures we need.

[StructLayout(LayoutKind.Sequential)]
internal struct MTLSize(nuint w, nuint h, nuint d) { public nuint Width = w, Height = h, Depth = d; }

[SupportedOSPlatform("macos")]
internal static unsafe partial class ObjC
{
    const string Lib = "/usr/lib/libobjc.A.dylib";

    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint objc_getClass(string name);
    [LibraryImport(Lib, StringMarshalling = StringMarshalling.Utf8)] public static partial nint sel_registerName(string name);
    [LibraryImport(Lib)] public static partial nint objc_autoreleasePoolPush();
    [LibraryImport(Lib)] public static partial void objc_autoreleasePoolPop(nint pool);

    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a, nint b);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a, nint b, nint c);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a, nuint b, nuint c);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nuint a, nuint b, nuint c, [MarshalAs(UnmanagedType.I1)] bool d);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a, nint b, nuint c);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nuint a);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nint a, nuint b);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, void* a, nuint b, nuint c);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, MTLSize a, MTLSize b);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nint Send(nint self, nint sel, nuint a, nuint b);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial nuint SendU(nint self, nint sel);
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial double SendD(nint self, nint sel);

    static readonly Dictionary<string, nint> Sels = [];
    public static nint Sel(string name) { lock (Sels) return Sels.TryGetValue(name, out var s) ? s : Sels[name] = sel_registerName(name); }

    public static nint NSString(string s)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(s + "\0");
        fixed (byte* p = bytes) return Send(objc_getClass("NSString"), Sel("stringWithUTF8String:"), (nint)p);
    }
    public static string? FromNSString(nint s) => s == 0 ? null : Marshal.PtrToStringUTF8(Send(s, Sel("UTF8String")));
    public static string ErrorText(nint err) => err == 0 ? "unknown error" : FromNSString(Send(err, Sel("localizedDescription"))) ?? "unknown error";
    public static void Release(nint o) { if (o != 0) Send(o, Sel("release")); }
}

[SupportedOSPlatform("macos")]
internal static unsafe partial class Native
{
    const string Metal = "/System/Library/Frameworks/Metal.framework/Metal";
    const string IOSurfaceLib = "/System/Library/Frameworks/IOSurface.framework/IOSurface";
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(Metal)] public static partial nint MTLCreateSystemDefaultDevice();
    [LibraryImport(IOSurfaceLib)] public static partial nint IOSurfaceCreate(nint properties);
    [LibraryImport(CF)] public static partial nint CFNumberCreate(nint allocator, nint type, void* value);
    [LibraryImport(CF)] public static partial nint CFDictionaryCreate(nint allocator, nint* keys, nint* values, nint count, nint keyCallbacks, nint valueCallbacks);
    [LibraryImport(CF)] public static partial void CFRelease(nint cf);

    static nint Symbol(string lib, string name, bool deref)
    {
        var addr = NativeLibrary.GetExport(NativeLibrary.Load(lib), name);
        return deref ? *(nint*)addr : addr;
    }

    /// <summary>A BGRA IOSurface: shareable memory that both our Metal texture and Avalonia's compositor can see. With
    /// <paramref name="linear"/>, four 32-bit floats a pixel instead ('RGfA'), for the exposure meter's pass.</summary>
    public static nint CreateIOSurface(int width, int height, bool linear = false)
    {
        nint* keys = stackalloc nint[4];
        nint* vals = stackalloc nint[4];
        int bgra = linear ? 0x52476641 : 0x42475241, bpe = linear ? 16 : 4;
        keys[0] = Symbol(IOSurfaceLib, "kIOSurfaceWidth", true); vals[0] = CFNumberCreate(0, 3, &width);
        keys[1] = Symbol(IOSurfaceLib, "kIOSurfaceHeight", true); vals[1] = CFNumberCreate(0, 3, &height);
        keys[2] = Symbol(IOSurfaceLib, "kIOSurfaceBytesPerElement", true); vals[2] = CFNumberCreate(0, 3, &bpe);
        keys[3] = Symbol(IOSurfaceLib, "kIOSurfacePixelFormat", true); vals[3] = CFNumberCreate(0, 3, &bgra);
        var dict = CFDictionaryCreate(0, keys, vals, 4, Symbol(CF, "kCFTypeDictionaryKeyCallBacks", false), Symbol(CF, "kCFTypeDictionaryValueCallBacks", false));
        for (var i = 0; i < 4; i++) CFRelease(vals[i]);
        var surface = IOSurfaceCreate(dict);
        CFRelease(dict);
        return surface;
    }
}

/// <summary>
/// A Metal device, queue and the Kerr compute pipeline, compiled from MSL source. The pipeline is rebuilt when custom
/// shader layers change; a build that fails leaves the previous pipeline running and reports the compiler's message.
/// </summary>
[SupportedOSPlatform("macos")]
internal sealed unsafe class MetalKerrRenderer : IDisposable
{
    const nuint PixelFormatBGRA8Unorm = 80, PixelFormatRGBA32Float = 125, UsageShaderRead = 1, UsageShaderWrite = 2;

    public nint Device { get; }
    readonly nint _queue;
    nint _pipeline;
    nuint _tgW, _tgH;
    readonly string _source;
    readonly object _lock = new();
    readonly Dictionary<int, (nint Buffer, nuint Length)> _buffers = [];
    int _geometryVersion = -1, _envVersion = -1, _textureVersion = -1, _fieldVersion = -1, _nrVersion = -1, _lakesVersion = -1;
    public string CompiledKey { get; private set; } = "";

    public MetalKerrRenderer()
    {
        Device = Native.MTLCreateSystemDefaultDevice();
        if (Device == 0) throw new InvalidOperationException("No Metal device is available.");
        _queue = ObjC.Send(Device, ObjC.Sel("newCommandQueue"));
        _source = KernelSource();
        var error = Build(SceneCompiler.Generate([]), "");
        if (error is not null) throw new InvalidOperationException("The Kerr shader did not compile: " + error);
    }

    /// <summary>The Kerr kernel's source as it is compiled, less the custom layers (their marker, <c>// @@CUSTOM_LAYERS@@</c>,
    /// is still in it): Kerr.metal with the star and planet looks (Bodies.metal) and, ahead of them, the halogen world's
    /// helpers (Halogen.metal, with its probe kernels) spliced in.</summary>
    internal static string KernelSource()
    {
        static string Res(string name, string what)
        {
            using var s = typeof(MetalKerrRenderer).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The {what} shader resource is missing.");
            return new StreamReader(s).ReadToEnd();
        }
        var kerr = Res("Mograph.Controls.Kerr.metal", "Kerr");
        // The kernel's tail, rerouted as it is compiled (Task 8a fix round 1, Ruling DQ). Kerr.metal is not edited
        // (Ruling AT); each line below must be there exactly once, or the build stops here.
        //  · the meter's pass (Uniforms.debug < 0) writes the linear radiance before exposure and stops;
        //  · the exposure gain is ExposureMeter.Gain's (review M6: one constant, read by the meter and the kernel);
        //  · the grade is bit 0 of Uniforms.grade, and bit 1 asks for the filmic curve (Tone.metal) in place of Kerr's.
        // A frame with debug ≥ 0 and grade 0 or 1 runs the same arithmetic as before.
        kerr = Splice(kerr, "    col *= exp2(u.expo) * .9f;\n",
            "    if (u.debug < 0.f) { out.write(float4(col, 1.f), gid); return; }   // the exposure meter's pass (ExposureMeter)\n" +
            $"    col *= exp2(u.expo) * {ExposureMeter.GainLiteral};\n");
        kerr = Splice(kerr, "    if (u.grade) {", "    if ((u.grade & 1) != 0) {");
        kerr = Splice(kerr, "    col = col * (2.51f * col + .03f) / (col * (2.43f * col + .59f) + .14f);   // ACES fit\n",
            "    col = (u.grade & 2) != 0 ? filmicTone(col) : col * (2.51f * col + .03f) / (col * (2.43f * col + .59f) + .14f);   // ACES fit, or the filmic curve\n");
        kerr = Splice(kerr, "kernel void kerr(", Res("Mograph.Controls.Tone.metal", "Tone") + "kernel void kerr(");
        return kerr
            .Replace("// @@BODIES@@", Res("Mograph.Controls.Bodies.metal", "Bodies"))
            .Replace("// @@HALOGEN@@", Res("Mograph.Controls.Halogen.metal", "Halogen"));

        static string Splice(string source, string line, string with)
        {
            int at = source.IndexOf(line, StringComparison.Ordinal);
            if (at < 0 || source.IndexOf(line, at + 1, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException($"Kerr.metal no longer has the line the kernel's tone stage is spliced at, once: {line.Trim()}");
            return string.Concat(source.AsSpan(0, at), with, source.AsSpan(at + line.Length));
        }
    }

    /// <summary>A new MTLCompileOptions (retained; the caller releases it) as the Kerr kernel is compiled: fast math on, the
    /// OS's default language version (MSL 3.2 on macOS 27). Probes that must behave as the kernel does compile with these.</summary>
    internal static nint NewKernelCompileOptions()
    {
        var options = ObjC.Send(ObjC.Send(ObjC.objc_getClass("MTLCompileOptions"), ObjC.Sel("alloc")), ObjC.Sel("init"));
        ObjC.Send(options, ObjC.Sel("setFastMathEnabled:"), 1);
        return options;
    }

    /// <summary>Compile with the custom layers' code spliced in; null on success, else the compiler's message.</summary>
    public string? Build(string customSource, string key)
    {
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            nint err = 0;
            var options = NewKernelCompileOptions();
            var full = _source.Replace("// @@CUSTOM_LAYERS@@", customSource);
            if (Environment.GetEnvironmentVariable("MOGRAPH_DUMP_KERNEL") is { Length: > 0 } dump) File.WriteAllText(dump, full);
            var library = ObjC.Send(Device, ObjC.Sel("newLibraryWithSource:options:error:"), ObjC.NSString(full), options, (nint)(&err));
            ObjC.Release(options);
            if (library == 0) { var e = ObjC.ErrorText(err); Console.Error.WriteLine("[mograph] shader build failed: " + e); return e; }
            var fn = ObjC.Send(library, ObjC.Sel("newFunctionWithName:"), ObjC.NSString("kerr"));
            err = 0;
            var pipeline = ObjC.Send(Device, ObjC.Sel("newComputePipelineStateWithFunction:error:"), fn, (nint)(&err));
            ObjC.Release(fn); ObjC.Release(library);
            if (pipeline == 0) return ObjC.ErrorText(err);
            lock (_lock)
            {
                ObjC.Release(_pipeline);
                _pipeline = pipeline;
                _tgW = ObjC.SendU(_pipeline, ObjC.Sel("threadExecutionWidth"));
                _tgH = Math.Max(1, ObjC.SendU(_pipeline, ObjC.Sel("maxTotalThreadsPerThreadgroup")) / _tgW);
                CompiledKey = key;
            }
            return null;
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }

    /// <summary>A texture that writes straight into an IOSurface.</summary>
    public nint CreateTexture(nint ioSurface, int width, int height, bool linear = false)
    {
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            var desc = ObjC.Send(ObjC.objc_getClass("MTLTextureDescriptor"), ObjC.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                linear ? PixelFormatRGBA32Float : PixelFormatBGRA8Unorm, (nuint)width, (nuint)height, false);
            ObjC.Send(desc, ObjC.Sel("setUsage:"), UsageShaderRead | UsageShaderWrite);
            return ObjC.Send(Device, ObjC.Sel("newTextureWithDescriptor:iosurface:plane:"), desc, ioSurface, (nuint)0);
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }

    /// <summary>Copy an array into the shared buffer for a slot, growing it when needed. Only called between frames.</summary>
    void Upload<T>(int index, T[] data) where T : unmanaged
    {
        var bytes = (nuint)Math.Max(16L, (long)data.Length * sizeof(T));   // light data runs past 2 GB
        if (!_buffers.TryGetValue(index, out var b) || b.Length < bytes)
        {
            if (b.Buffer != 0) ObjC.Release(b.Buffer);
            var cap = Math.Max(bytes, (nuint)(b.Length * 3 / 2));
            b = (ObjC.Send(Device, ObjC.Sel("newBufferWithLength:options:"), cap, (nuint)0), cap);   // shared storage
            if (b.Buffer == 0) throw new InvalidOperationException($"Could not allocate a {cap / 1024} KB GPU buffer.");
            _buffers[index] = b;
        }
        var dst = (void*)ObjC.Send(b.Buffer, ObjC.Sel("contents"));
        fixed (T* src = data) Buffer.MemoryCopy(src, dst, (long)b.Length, (long)data.Length * sizeof(T));
    }

    /// <summary>Encode and run one frame, blocking until the GPU is done. Returns GPU time in milliseconds.</summary>
    public double Render(nint texture, int width, int height, in KerrUniforms uniforms, SceneData scene)
    {
        var pool = ObjC.objc_autoreleasePoolPush();
        try
        {
            if (scene.GeometryVersion != _geometryVersion) { Upload(2, scene.Nodes); Upload(3, scene.Tris); Upload(4, scene.TriNormals); Upload(12, scene.TriUVs); _geometryVersion = scene.GeometryVersion; }
            if (scene.TextureVersion != _textureVersion) { Upload(13, scene.Textures); Upload(14, scene.Texels); _textureVersion = scene.TextureVersion; }
            if (scene.EnvVersion != _envVersion) { Upload(8, scene.Env); Upload(9, scene.EnvSmall); _envVersion = scene.EnvVersion; }
            Upload(5, scene.Instances.Length > 0 ? scene.Instances : [default]);
            Upload(6, scene.Materials.Length > 0 ? scene.Materials : [default]);
            Upload(7, scene.Lights.Length > 0 ? scene.Lights : [default]);
            Upload(10, scene.CustomParams);
            Upload(11, scene.CustomHeaders);
            Upload(15, scene.Bodies.Length > 0 ? scene.Bodies : [default]);
            Upload(16, scene.Disks.Length > 0 ? scene.Disks : [default]);
            Upload(21, scene.Worms.Length > 0 ? scene.Worms : [default]);
            Upload(22, scene.Looks.Length > 0 ? scene.Looks : [default]);
            Upload(23, scene.Worlds.Length > 0 ? scene.Worlds : [default]);
            if (scene.LakesVersion != _lakesVersion || !_buffers.ContainsKey(24)) { Upload(24, scene.Lakes.Length > 0 ? scene.Lakes : [0f]); _lakesVersion = scene.LakesVersion; }
            if (scene.FieldVersion != _fieldVersion) { Upload(17, scene.Field.Length > 0 ? scene.Field : [default]); _fieldVersion = scene.FieldVersion; }
            Upload(18, scene.Motion.Length > 0 ? scene.Motion : [default]);
            if (scene.NrVersion != _nrVersion || !_buffers.ContainsKey(19))
            {
                Upload(19, scene.NrHeader.Length > 0 ? scene.NrHeader : [0f, 0f, 0f, 0f]);
                Upload(20, scene.NrData.Length > 0 ? scene.NrData : [default(Half)]);
                _nrVersion = scene.NrVersion;
            }
            lock (_lock)
            {
                var cmd = ObjC.Send(_queue, ObjC.Sel("commandBuffer"));
                var enc = ObjC.Send(cmd, ObjC.Sel("computeCommandEncoder"));
                ObjC.Send(enc, ObjC.Sel("setComputePipelineState:"), _pipeline);
                ObjC.Send(enc, ObjC.Sel("setTexture:atIndex:"), texture, (nuint)0);
                var u = uniforms;
                ObjC.Send(enc, ObjC.Sel("setBytes:length:atIndex:"), &u, (nuint)sizeof(KerrUniforms), (nuint)0);
                var su = scene.U;
                ObjC.Send(enc, ObjC.Sel("setBytes:length:atIndex:"), &su, (nuint)sizeof(SceneUniforms), (nuint)1);
                foreach (var (index, b) in _buffers) ObjC.Send(enc, ObjC.Sel("setBuffer:offset:atIndex:"), b.Buffer, (nuint)0, (nuint)index);
                ObjC.Send(enc, ObjC.Sel("dispatchThreads:threadsPerThreadgroup:"), new MTLSize((nuint)width, (nuint)height, 1), new MTLSize(_tgW, _tgH, 1));
                ObjC.Send(enc, ObjC.Sel("endEncoding"));
                ObjC.Send(cmd, ObjC.Sel("commit"));
                ObjC.Send(cmd, ObjC.Sel("waitUntilCompleted"));
                var ms = (ObjC.SendD(cmd, ObjC.Sel("GPUEndTime")) - ObjC.SendD(cmd, ObjC.Sel("GPUStartTime"))) * 1000;
                var status = ObjC.SendU(cmd, ObjC.Sel("status"));
                if (status == 5) throw new InvalidOperationException("The GPU rejected the frame: " + ObjC.ErrorText(ObjC.Send(cmd, ObjC.Sel("error"))));
                return ms;
            }
        }
        finally { ObjC.objc_autoreleasePoolPop(pool); }
    }

    public void Dispose()
    {
        foreach (var b in _buffers.Values) ObjC.Release(b.Buffer);
        ObjC.Release(_pipeline); ObjC.Release(_queue); ObjC.Release(Device);
    }
}

/// <summary>Must match <c>Uniforms</c> in Kerr.metal byte for byte (float4 members first keep the layout trivial).</summary>
[StructLayout(LayoutKind.Sequential, Size = 192)]
internal struct KerrUniforms
{
    public System.Numerics.Vector4 X, U, EF, ER, EU;
    public System.Numerics.Vector2 Res;
    public float FieldLoX, FieldLoY, FieldLoZ, FieldH, FieldN, TanY, Stars, CamShift, Time, Debug, Expo;
    public int Steps, Guides, NBody, Grade, NDisk, Numerical, NWorm;
    public float LightSpeed, HistW, HistK, Chart;
    public int ChartBody, Universe, CamSheet; public float HistLead;
}
