using System.Runtime.InteropServices;

namespace Mograph.Controls.Preview;

/// <summary>
/// The HIP/ROCm compute backend for the same packed scene as <see cref="MetalKerrRenderer"/>. The native library
/// (hip/build-native.sh) runs Mograph's Kerr kernel translated from Kerr.metal; this side uploads the scene's buffers
/// and reads back RGBA floats. GPU time is measured with HIP events; the caller also gets the upload and readback
/// times, which are reported separately from shading.
/// </summary>
internal sealed unsafe class HipKerrRenderer : IDisposable
{
    const string Library = "libmograph_hip";
    static IntPtr _lib;

    /// <summary>Where the native library is: MOGRAPH_HIP_LIB, beside the app, or hip/build under the source tree.</summary>
    public static string? LibraryPath()
    {
        if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_LIB") is { Length: > 0 } given) return File.Exists(given) ? given : null;
        var file = "libmograph_hip.so";
        if (File.Exists(Path.Combine(AppContext.BaseDirectory, file))) return Path.Combine(AppContext.BaseDirectory, file);
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "hip", "build", file))) return Path.Combine(dir.FullName, "hip", "build", file);
        var source = typeof(HipKerrRenderer).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .OfType<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "MographSourceRoot")?.Value;
        return source is { Length: > 0 } && File.Exists(Path.Combine(source, "hip", "build", file)) ? Path.Combine(source, "hip", "build", file) : null;
    }

    public static bool Available => LibraryPath() is not null;

    static HipKerrRenderer()
    {
        var path = LibraryPath();
        if (path is null) return;
        _lib = NativeLibrary.Load(path);
        NativeLibrary.SetDllImportResolver(typeof(HipKerrRenderer).Assembly, (name, _, _) => name == Library ? _lib : IntPtr.Zero);
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mg_hip_device_name();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr mg_hip_last_error();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    static extern int mg_hip_render(int width, int height, void* uniforms, void* scene, int nbuf,
        void** bufs, long* sizes, float* outRgba, double* times);

    public string DeviceName => Marshal.PtrToStringUTF8(mg_hip_device_name()) ?? "HIP";
    /// <summary>Initialise HIP now, before another GPU runtime (Julia's ROCm) is loaded into this process.</summary>
    public static void WarmUp()
    {
        if (LibraryPath() is null) return;
        _ = Marshal.PtrToStringUTF8(mg_hip_device_name());
    }

    static T[] One<T>(T[] a) where T : unmanaged => a.Length > 0 ? a : [default];

    static object?[] Arrays(SceneData scene)
    {
        var a = new object?[31];
        a[2] = One(scene.Nodes); a[3] = One(scene.Tris); a[4] = One(scene.TriNormals);
        a[5] = One(scene.Instances); a[6] = One(scene.Materials); a[7] = One(scene.Lights);
        a[8] = One(scene.Env); a[9] = One(scene.EnvSmall);
        a[10] = scene.CustomParams; a[11] = One(scene.CustomHeaders);
        a[12] = One(scene.TriUVs); a[13] = One(scene.Textures); a[14] = One(scene.Texels);
        a[15] = One(scene.Bodies); a[16] = One(scene.Disks); a[17] = One(scene.Field.Length > 0 ? scene.Field : [default]);
        a[18] = One(scene.Motion); a[19] = scene.NrHeader.Length > 0 ? scene.NrHeader : [0f, 0f, 0f, 0f];
        a[20] = scene.NrData.Length > 0 ? scene.NrData : [default(Half)];
        a[21] = One(scene.Worms); a[22] = One(scene.Looks); a[23] = One(scene.Worlds);
        a[24] = scene.Lakes.Length > 0 ? scene.Lakes : [0f];
        a[25] = new[] { scene.Swarm.Scene };
        a[26] = scene.Swarm.Crafts.Length > 0 ? scene.Swarm.Crafts : [default];
        a[27] = scene.Swarm.Parts.Length > 0 ? scene.Swarm.Parts : [default];
        a[28] = scene.Swarm.Nodes.Length > 0 ? scene.Swarm.Nodes : [default];
        a[29] = scene.Swarm.Tris.Length > 0 ? scene.Swarm.Tris : [default];
        a[30] = scene.Swarm.Track.Length > 0 ? scene.Swarm.Track : [default];
        return a;
    }

    /// <summary>Run the kernel and copy its RGBA float output back. Times are upload, kernel and readback seconds.</summary>
    (float[] Rgba, double[] Times) Core(int width, int height, in KerrUniforms uniforms, SceneData scene)
    {
        if (_lib == IntPtr.Zero) throw new InvalidOperationException("The HIP renderer library was not found (build hip/build-native.sh).");
        var arrays = Arrays(scene);
        var handles = new GCHandle[31];
        var ptrs = (void**)NativeMemory.Alloc(31, (nuint)sizeof(void*));
        var sizes = (long*)NativeMemory.Alloc(31, sizeof(long));
        var outRgba = GC.AllocateUninitializedArray<float>(width * height * 4, pinned: true);
        var times = new double[3];
        try
        {
            for (var i = 2; i < 31; i++)
            {
                if (arrays[i] is null) { ptrs[i] = null; sizes[i] = 0; continue; }
                handles[i] = GCHandle.Alloc(arrays[i], GCHandleType.Pinned);
                ptrs[i] = (void*)handles[i].AddrOfPinnedObject();
                var elem = Marshal.SizeOf(arrays[i]!.GetType().GetElementType()!);
                sizes[i] = (long)elem * ((Array)arrays[i]!).Length;
                if (Environment.GetEnvironmentVariable("MOGRAPH_HIP_DEBUG") == "1")
                    Console.Error.WriteLine($"[hip] buffer {i}: {sizes[i]} bytes ({sizes[i] / 1048576.0:0.0} MiB)");
            }
            var u = uniforms; var su = scene.U;
            fixed (float* po = outRgba) fixed (double* pt = times)
            {
                var code = mg_hip_render(width, height, &u, &su, 31, ptrs, sizes, po, pt);
                if (code != 0) throw new InvalidOperationException("The HIP render failed: " + Marshal.PtrToStringUTF8(mg_hip_last_error()));
            }
            return (outRgba, times);
        }
        finally
        {
            for (var i = 0; i < 31; i++) if (handles[i].IsAllocated) handles[i].Free();
            NativeMemory.Free(ptrs); NativeMemory.Free(sizes);
        }
    }

    /// <summary>Render into BGRA bytes as the app's Metal surface would hold them.</summary>
    public (byte[] Bgra, double GpuMs, double[] Times) Render(int width, int height, in KerrUniforms uniforms, SceneData scene)
    {
        var (rgba, times) = Core(width, height, uniforms, scene);
        var bgra = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var r = Math.Clamp(rgba[i * 4], 0, 1);
            var g = Math.Clamp(rgba[i * 4 + 1], 0, 1);
            var b = Math.Clamp(rgba[i * 4 + 2], 0, 1);
            bgra[i * 4] = (byte)Math.Round(b * 255); bgra[i * 4 + 1] = (byte)Math.Round(g * 255);
            bgra[i * 4 + 2] = (byte)Math.Round(r * 255); bgra[i * 4 + 3] = 255;
        }
        return (bgra, times[1] * 1000, times);
    }

    /// <summary>The meter's pass: linear RGBA floats (the kernel writes them when debug &lt; 0), with no tone map.</summary>
    public (float[] Rgba, double[] Times) RenderFloats(int width, int height, in KerrUniforms uniforms, SceneData scene) =>
        Core(width, height, uniforms, scene);

    public void Dispose() { }
}
