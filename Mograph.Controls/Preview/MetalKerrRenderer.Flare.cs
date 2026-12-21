using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Mograph.Controls.Preview.Bodies;

namespace Mograph.Controls.Preview;

/// <summary>A texture region for getBytes (MTLRegion: an origin and a size).</summary>
internal struct MTLRegion(nuint x, nuint y, nuint w, nuint h) { public nuint X = x, Y = y, Z = 0, W = w, H = h, D = 1; }

internal static unsafe partial class ObjC
{
    /// <summary>getBytes:bytesPerRow:fromRegion:mipmapLevel: (the lens's probe readback).</summary>
    [LibraryImport(Lib, EntryPoint = "objc_msgSend")] public static partial void SendGetBytes(nint self, nint sel, void* bytes, nuint bytesPerRow, MTLRegion region, nuint level);
}

/// <summary>The star looks' flares (RHI-2044): the light speed each star's flare is delayed by, and, before the frame,
/// the probe pass that finds where the stars' images land on the sensor (<see cref="FlareProbe"/>), whose sources the
/// frame's lens flare is drawn from (Bodies.metal, lensFlare).</summary>
internal sealed unsafe partial class MetalKerrRenderer
{
    const nuint PixelFormatRGBA32Float = 125, StorageModeShared = 0;
    const int ProbeSide = 256;                       // the probe texture: every window is at most this a side
    nint _probeTex;

    /// <summary>The flare sources of the last frame (none when it had no star with a lens flare).</summary>
    public FlareSource[] LastFlareSources { get; private set; } = [];
    /// <summary>The last frame's probe: GPU milliseconds and dispatches (0 when it was skipped).</summary>
    public double LastProbeMs { get; private set; }
    public int LastProbeDispatches { get; private set; }

    /// <summary>The looks buffer for a frame: the scene's looks, each star's H.w set to the light speed (its flare reaches a
    /// planet late by their distance over it).</summary>
    GpuLook[] FlareLooks(SceneData scene, in KerrUniforms u)
    {
        if (scene.Looks.Length == 0) return [default];
        var looks = (GpuLook[])scene.Looks.Clone();
        for (var i = 0; i < looks.Length && looks[i].Info.Y != BodyLook.End; i++)
            if (looks[i].Info.Y == BodyLook.Star) looks[i].H.W = u.LightSpeed;
        return looks;
    }

    /// <summary>Before the frame: when a star look has a lens flare, trace the probe windows (the kernel with debug &lt; 0),
    /// find the star images and put them after the looks' end entry (its info.z counts them). Skipped for the ray check
    /// (debug &gt; 0) and when no star has a lens flare.</summary>
    void ProbeFlare(in KerrUniforms u, SceneData scene)
    {
        LastFlareSources = []; LastProbeMs = 0; LastProbeDispatches = 0;
        var looks = FlareLooks(scene, u);
        var end = Array.FindIndex(looks, l => l.Info.Y == BodyLook.End);
        if (u.Debug != 0 || end < 0 || end > 8) return;               // the kernel reads at most 8 looks
        var stars = Enumerable.Range(0, end).Where(i => looks[i].Info.Y == BodyLook.Star && looks[i].D.Y > 0).ToList();
        if (stars.Count == 0) return;

        var uu = u; var su = scene.U;
        var mainPx = 2.0 * u.TanY / u.Res.Y;
        var x = new D3(u.X.X, u.X.Y, u.X.Z);
        var beta = u.U.W > 0 ? new D3(u.U.X, u.U.Y, u.U.Z) : default;
        D3 Ax(Vector4 v) => new(v.X, v.Y, v.Z);
        var predicted = new List<ProbeWindow>();
        foreach (var i in stars)
        {
            var inst = looks[i].Info.X;
            if (inst < 0 || inst >= scene.Instances.Length) continue;
            var o2w = scene.Instances[inst].O2W;
            var c = new D3(o2w.M41, o2w.M42, o2w.M43);
            var rad = looks[i].A.X * new Vector3(o2w.M11, o2w.M12, o2w.M13).Length();
            var to = c - x; var dist = to.Length;
            if (dist <= rad * 1.02) continue;
            if (FlareProbe.Predicted(to * (1 / dist), Math.Asin(rad / dist), beta, Ax(u.EF), Ax(u.ER), Ax(u.EU), mainPx) is { } w) predicted.Add(w);
        }
        // the lenses' windows (Ruling 14): a mouth's throat as it looks from here; a hole's Einstein zone and shadow, when a
        // star sits within 5 Einstein radii (and its own size) behind it
        var coarse = FlareProbe.Coarse(u.TanY, u.Res.X / u.Res.Y);
        var lenses = new List<ProbeWindow>();
        D3 eF = Ax(u.EF), eR = Ax(u.ER), eU = Ax(u.EU);
        void AddLens(D3 c, double zone)
        {
            var to = c - x; var d = to.Length;
            if (!(d > 0) || zone <= 0) return;
            zone = Math.Min(zone, Math.Atan(coarse.Half));
            if (FlareProbe.Lens(to * (1 / d), zone, beta, eF, eR, eU, mainPx) is not { } w) return;
            if (Math.Abs(w.Cx) - w.HalfW < coarse.HalfW && Math.Abs(w.Cy) - w.Half < coarse.Half) lenses.Add(w);
        }
        foreach (var wm in scene.Worms)
            foreach (var c in (ReadOnlySpan<Vector4>)[wm.CA, wm.CB])
            {
                var d = (Ax(c) - x).Length;
                if (wm.K.X > 0 && d > wm.K.X) AddLens(Ax(c), Math.Asin(wm.K.X / d));
            }
        foreach (var b in scene.Bodies)
        {
            if (b.Ez.W < .5f || b.C.W <= 0) continue;
            var c = Ax(b.C); var dl = (c - x).Length; if (!(dl > 0)) continue;
            var nl = (c - x) * (1 / dl);
            var zone = 0.0;
            foreach (var i in stars)
            {
                var inst = looks[i].Info.X;
                if (inst < 0 || inst >= scene.Instances.Length) continue;
                var o2w = scene.Instances[inst].O2W;
                var sc = new D3(o2w.M41, o2w.M42, o2w.M43); var ds = (sc - x).Length;
                var rad = looks[i].A.X * new Vector3(o2w.M11, o2w.M12, o2w.M13).Length();
                if (ds <= dl) continue;
                var thE = Math.Sqrt(4 * b.C.W * (sc - c).Length / (dl * ds));
                var sep = Math.Acos(Math.Clamp(D3.Dot(nl, (sc - x) * (1 / ds)), -1, 1));
                if (sep < 5 * thE + Math.Asin(Math.Min(rad / ds, 1))) zone = Math.Max(zone, Math.Max(thE, Math.Atan(5.2 * b.C.W / dl)));
            }
            AddLens(c, zone);
        }
        var ms = 0.0; var n = 0;
        float[] Probe(ProbeWindow w)
        {
            var pu = uu;
            pu.Debug = -1; pu.Guides = 0; pu.TanY = (float)w.Half; pu.Res = new Vector2(w.W, w.H);
            pu.EF.W = (float)w.Cx; pu.ER.W = (float)w.Cy;
            var px = new float[w.W * w.H * 4];
            ms += DispatchProbe(pu, su, w.W, w.H, px); n++;
            return px;
        }
        var sources = FlareProbe.Run(Probe, coarse, predicted, mainPx, s => looks[s].D.Y, lenses);
        LastFlareSources = sources; LastProbeMs = ms; LastProbeDispatches = n;
        if (FrameProfile.On) { FrameProfile.Add("gpu.flare probe (GPUEnd-GPUStart)", ms); FrameProfile.Count("gpu.flare probe dispatches", n); }
        if (sources.Length == 0) return;
        var withSources = new GpuLook[end + 1 + sources.Length];
        Array.Copy(looks, withSources, end + 1);
        withSources[end].Info.Z = sources.Length;
        for (var k = 0; k < sources.Length; k++)
        {
            var s = sources[k];
            withSources[end + 1 + k] = new GpuLook
            {
                Info = new LookInfo { X = s.Star, Y = 3, Z = 0, W = 0 },
                A = new Vector4((float)s.Sx, (float)s.Sy, (float)s.Radius, 0),
                B = new Vector4(s.Phi, 0),
            };
        }
        Upload(22, withSources);
    }

    /// <summary>Trace one probe window into the probe texture and read its rgba floats back. GPU milliseconds.</summary>
    double DispatchProbe(KerrUniforms u, SceneUniforms su, int w, int h, float[] dst)
    {
        if (w > ProbeSide || h > ProbeSide) throw new ArgumentException($"A probe window is at most {ProbeSide} a side, not {w}×{h}.");
        lock (_lock)
        {
            if (_probeTex == 0)
            {
                var desc = ObjC.Send(ObjC.objc_getClass("MTLTextureDescriptor"), ObjC.Sel("texture2DDescriptorWithPixelFormat:width:height:mipmapped:"),
                    PixelFormatRGBA32Float, (nuint)ProbeSide, (nuint)ProbeSide, false);
                ObjC.Send(desc, ObjC.Sel("setUsage:"), UsageShaderRead | UsageShaderWrite);
                ObjC.Send(desc, ObjC.Sel("setStorageMode:"), StorageModeShared);
                _probeTex = ObjC.Send(Device, ObjC.Sel("newTextureWithDescriptor:"), desc);
                if (_probeTex == 0) throw new InvalidOperationException("Could not make the lens probe's texture.");
            }
            var cmd = ObjC.Send(_queue, ObjC.Sel("commandBuffer"));
            var enc = ObjC.Send(cmd, ObjC.Sel("computeCommandEncoder"));
            ObjC.Send(enc, ObjC.Sel("setComputePipelineState:"), _pipeline);
            ObjC.Send(enc, ObjC.Sel("setTexture:atIndex:"), _probeTex, (nuint)0);
            ObjC.Send(enc, ObjC.Sel("setBytes:length:atIndex:"), &u, (nuint)sizeof(KerrUniforms), (nuint)0);
            ObjC.Send(enc, ObjC.Sel("setBytes:length:atIndex:"), &su, (nuint)sizeof(SceneUniforms), (nuint)1);
            foreach (var (index, b) in _buffers) ObjC.Send(enc, ObjC.Sel("setBuffer:offset:atIndex:"), b.Buffer, (nuint)0, (nuint)index);
            ObjC.Send(enc, ObjC.Sel("dispatchThreads:threadsPerThreadgroup:"), new MTLSize((nuint)w, (nuint)h, 1), new MTLSize(_tgW, _tgH, 1));
            ObjC.Send(enc, ObjC.Sel("endEncoding"));
            ObjC.Send(cmd, ObjC.Sel("commit"));
            ObjC.Send(cmd, ObjC.Sel("waitUntilCompleted"));
            if (ObjC.SendU(cmd, ObjC.Sel("status")) == 5) throw new InvalidOperationException("The GPU rejected the lens probe: " + ObjC.ErrorText(ObjC.Send(cmd, ObjC.Sel("error"))));
            fixed (float* p = dst) ObjC.SendGetBytes(_probeTex, ObjC.Sel("getBytes:bytesPerRow:fromRegion:mipmapLevel:"), p, (nuint)(w * 16), new MTLRegion(0, 0, (nuint)w, (nuint)h), 0);
            return (ObjC.SendD(cmd, ObjC.Sel("GPUEndTime")) - ObjC.SendD(cmd, ObjC.Sel("GPUStartTime"))) * 1000;
        }
    }

    void ReleaseFlare() { ObjC.Release(_probeTex); _probeTex = 0; }
}
