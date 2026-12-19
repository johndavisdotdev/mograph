using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Mograph;

/// <summary>Plays decoded soundtrack samples through an AudioQueue (macOS). The timeline stays the clock: Play(t)
/// starts at a time, Seek happens by playing again, and Position is the time the listener is hearing.</summary>
public sealed unsafe class AudioPlayer : IDisposable
{
    const int Buffers = 3, BufferFrames = 2048;
    readonly float[] _samples; readonly int _channels; readonly double _rate;
    readonly IntPtr _queue; readonly IntPtr[] _buffers = new IntPtr[Buffers];
    GCHandle _self;
    long _frame;                // next frame to queue
    volatile bool _running;
    readonly Stopwatch _clock = new(); double _startTime;

    public double Volume { set { if (_queue != IntPtr.Zero) AQ.AudioQueueSetParameter(_queue, AQ.ParamVolume, (float)Math.Clamp(value, 0, 1)); } }
    public double Seconds => _samples.Length / (double)_channels / _rate;
    public bool IsPlaying => _running;
    /// <summary>Where playback is now, in seconds (the start time plus the wall-clock time since).</summary>
    public double Position => _running ? _startTime + _clock.Elapsed.TotalSeconds : _startTime;

    AudioPlayer(float[] samples, int channels, double rate)
    {
        _samples = samples; _channels = channels; _rate = rate;
        var fmt = new AQ.AudioStreamBasicDescription
        {
            SampleRate = rate, FormatID = AQ.LinearPCM, FormatFlags = AQ.FlagIsFloat | AQ.FlagIsPacked,
            BytesPerPacket = (uint)(4 * channels), FramesPerPacket = 1, BytesPerFrame = (uint)(4 * channels),
            ChannelsPerFrame = (uint)channels, BitsPerChannel = 32,
        };
        _self = GCHandle.Alloc(this);
        var status = AQ.AudioQueueNewOutput(ref fmt, &Callback, GCHandle.ToIntPtr(_self), IntPtr.Zero, IntPtr.Zero, 0, out _queue);
        if (status != 0) { _self.Free(); throw new InvalidOperationException($"AudioQueue could not open an output (status {status})."); }
        for (var i = 0; i < Buffers; i++) AQ.AudioQueueAllocateBuffer(_queue, (uint)(BufferFrames * 4 * channels), out _buffers[i]);
    }

    /// <summary>A player for the decoded audio, or null where samples or AudioQueue are not available.</summary>
    public static AudioPlayer? TryCreate(DecodedAudio a)
    {
        if (!OperatingSystem.IsMacOS() || a.Samples is not { Length: > 0 } s || a.PlayChannels < 1) return null;
        try { return new AudioPlayer(s, a.PlayChannels, a.SampleRate); }
        catch (Exception e) when (e is InvalidOperationException or DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public void Play(double seconds)
    {
        Stop();
        var total = _samples.Length / _channels;
        _frame = Math.Clamp((long)(Math.Max(0, seconds) * _rate), 0, total);
        _startTime = seconds;
        if (_frame >= total) return;                              // past the end of the music: silence
        _running = true;
        foreach (var b in _buffers) Fill(b);
        AQ.AudioQueueStart(_queue, IntPtr.Zero);
        _clock.Restart();
    }

    public void Stop()
    {
        if (!_running) return;
        _startTime = Position;
        _running = false; _clock.Stop();
        AQ.AudioQueueStop(_queue, true);
    }

    /// <summary>Copy the next frames into a buffer and queue it; at the end of the music the queue runs dry.</summary>
    void Fill(IntPtr buffer)
    {
        if (!_running) return;
        var b = (AQ.AudioQueueBuffer*)buffer;
        var total = _samples.Length / _channels;
        var n = (int)Math.Min(BufferFrames, total - _frame);
        if (n <= 0) return;
        fixed (float* src = &_samples[_frame * _channels])
            Buffer.MemoryCopy(src, (void*)b->AudioData, b->AudioDataBytesCapacity, (long)n * _channels * 4);
        b->AudioDataByteSize = (uint)(n * _channels * 4);
        _frame += n;
        AQ.AudioQueueEnqueueBuffer(_queue, buffer, 0, IntPtr.Zero);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Callback(IntPtr user, IntPtr queue, IntPtr buffer)
    {
        try { if (GCHandle.FromIntPtr(user).Target is AudioPlayer p) p.Fill(buffer); }
        catch { /* never throw into the audio thread */ }
    }

    public void Dispose()
    {
        _running = false;
        if (_queue != IntPtr.Zero) AQ.AudioQueueDispose(_queue, true);
        if (_self.IsAllocated) _self.Free();
    }

    static class AQ
    {
        const string Lib = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
        public static readonly uint LinearPCM = (uint)('l' << 24 | 'p' << 16 | 'c' << 8 | 'm');
        public const uint FlagIsFloat = 1, FlagIsPacked = 8, ParamVolume = 1;

        [StructLayout(LayoutKind.Sequential)]
        public struct AudioStreamBasicDescription
        {
            public double SampleRate;
            public uint FormatID, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct AudioQueueBuffer
        {
            public uint AudioDataBytesCapacity;
            public IntPtr AudioData;
            public uint AudioDataByteSize;
            public IntPtr UserData;
            public uint PacketDescriptionCapacity;
            public IntPtr PacketDescriptions;
            public uint PacketDescriptionCount;
        }

        [DllImport(Lib)] public static extern int AudioQueueNewOutput(ref AudioStreamBasicDescription format, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void> callback, IntPtr userData, IntPtr runLoop, IntPtr runLoopMode, uint flags, out IntPtr queue);
        [DllImport(Lib)] public static extern int AudioQueueAllocateBuffer(IntPtr queue, uint size, out IntPtr buffer);
        [DllImport(Lib)] public static extern int AudioQueueEnqueueBuffer(IntPtr queue, IntPtr buffer, uint packets, IntPtr descriptions);
        [DllImport(Lib)] public static extern int AudioQueueStart(IntPtr queue, IntPtr startTime);
        [DllImport(Lib)] public static extern int AudioQueueStop(IntPtr queue, [MarshalAs(UnmanagedType.U1)] bool immediate);
        [DllImport(Lib)] public static extern int AudioQueueDispose(IntPtr queue, [MarshalAs(UnmanagedType.U1)] bool immediate);
        [DllImport(Lib)] public static extern int AudioQueueSetParameter(IntPtr queue, uint id, float value);
    }
}
