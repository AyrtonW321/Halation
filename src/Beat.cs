using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

// Turns raw samples into a 0..1 pulse that jumps on bass hits and falls away between them.
class BeatDetector
{
    readonly int blockSize;
    readonly float lowPass;
    float lp1, lp2, sum, avg, peak;
    int count;
    public float Pulse { get; private set; }

    public BeatDetector(int sampleRate)
    {
        blockSize = sampleRate / 50; // 20 ms
        lowPass = (float)(1 - Math.Exp(-2 * Math.PI * 150 / sampleRate));
    }

    public void Add(float sample)
    {
        lp1 += lowPass * (sample - lp1);
        lp2 += lowPass * (lp1 - lp2);
        sum += lp2 * lp2;
        if (++count == blockSize) EndBlock();
    }

    void EndBlock()
    {
        float rms = (float)Math.Sqrt(sum / count);
        sum = 0;
        count = 0;
        avg += 0.03f * (rms - avg);
        peak = Math.Max(rms, peak * 0.995f);
        // Measured against recent loudness, so quiet and loud songs pulse alike.
        float hit = rms < 0.00005f ? 0 : (rms - avg) / Math.Max(peak - avg, peak * 0.2f);
        Pulse = Math.Max(Math.Min(hit, 1), Pulse * 0.88f);
    }

    public void Fade() { Pulse *= 0.8f; }
}

// Reads the sound Spotify is playing, and no other app's. No microphone, nothing stored.
class SpotifyAudio : IDisposable
{
    const int Rate = 48000;
    IAudioClient client;
    IAudioCaptureClient capture;
    BeatDetector detector;
    int retryAt, lastBeat;
    float[] buffer = new float[0];

    public float Read()
    {
        int now = Environment.TickCount;
        try
        {
            if (client == null)
            {
                if (retryAt != 0 && now - retryAt < 0) return 0;
                Open();
                lastBeat = now;
            }
            float pulse = Drain();
            if (pulse > 0.05f) lastBeat = now;
            // The connection can go dead without an error, and a fresh one works.
            // During a quiet passage this only costs a reconnect every 3 seconds.
            else if (now - lastBeat > 3000) Dispose();
            return pulse;
        }
        catch (Exception) // Spotify is closing, or audio is restarting; the glow holds steady until it is back
        {
            Dispose();
            retryAt = now + 2000;
            return 0;
        }
    }

    float Drain()
    {
        int frames;
        bool any = false;
        while (true)
        {
            Check(capture.GetNextPacketSize(out frames));
            if (frames == 0) break;
            any = true;
            IntPtr data; int flags; long p1, p2;
            Check(capture.GetBuffer(out data, out frames, out flags, out p1, out p2));
            int n = frames * 2;
            if (buffer.Length < n) buffer = new float[n];
            if ((flags & 2) != 0) Array.Clear(buffer, 0, n); // AUDCLNT_BUFFERFLAGS_SILENT
            else Marshal.Copy(data, buffer, 0, n);
            Check(capture.ReleaseBuffer(frames));
            for (int i = 0; i < n; i += 2) detector.Add((buffer[i] + buffer[i + 1]) * 0.5f);
        }
        if (!any) detector.Fade();
        return detector.Pulse;
    }

    void Open()
    {
        client = Activate(SpotifyProcess());
        detector = new BeatDetector(Rate);
        // WAVEFORMATEX: stereo 32-bit float. Windows converts to it for us.
        IntPtr format = Marshal.AllocHGlobal(18);
        try
        {
            Marshal.WriteInt16(format, 0, 3);
            Marshal.WriteInt16(format, 2, 2);
            Marshal.WriteInt32(format, 4, Rate);
            Marshal.WriteInt32(format, 8, Rate * 8);
            Marshal.WriteInt16(format, 12, 8);
            Marshal.WriteInt16(format, 14, 32);
            Marshal.WriteInt16(format, 16, 0);
            Check(client.Initialize(0, 0x20000, 2000000, 0, format, IntPtr.Zero)); // shared, loopback, 200 ms
        }
        finally { Marshal.FreeHGlobal(format); }
        object service;
        Guid captureId = typeof(IAudioCaptureClient).GUID;
        Check(client.GetService(ref captureId, out service));
        capture = (IAudioCaptureClient)service;
        Check(client.Start());
    }

    // Spotify runs several processes; the oldest is the parent of the one making sound.
    static int SpotifyProcess()
    {
        var all = Process.GetProcessesByName("Spotify");
        try { return all.OrderBy(p => p.StartTime).First().Id; }
        finally { foreach (var p in all) p.Dispose(); }
    }

    // Needs Windows 10 2004 or later.
    static IAudioClient Activate(int processId)
    {
        IntPtr options = Marshal.AllocHGlobal(12), variant = Marshal.AllocHGlobal(24);
        try
        {
            Marshal.WriteInt32(options, 0, 1);         // process loopback
            Marshal.WriteInt32(options, 4, processId);
            Marshal.WriteInt32(options, 8, 0);         // include child processes
            for (int i = 0; i < 24; i += 8) Marshal.WriteInt64(variant, i, 0);
            Marshal.WriteInt16(variant, 0, 65);        // VT_BLOB
            Marshal.WriteInt32(variant, 8, 12);
            Marshal.WriteIntPtr(variant, 16, options);

            var done = new ActivationDone();
            IActivateAudioInterfaceAsyncOperation operation;
            Guid iid = typeof(IAudioClient).GUID;
            Check(ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, variant, done, out operation));
            if (!done.Signal.WaitOne(2000)) throw new TimeoutException();
            int hr;
            object result;
            Check(operation.GetActivateResult(out hr, out result));
            Check(hr);
            return (IAudioClient)result;
        }
        finally
        {
            Marshal.FreeHGlobal(variant);
            Marshal.FreeHGlobal(options);
        }
    }

    [DllImport("Mmdevapi.dll", CharSet = CharSet.Unicode)]
    static extern int ActivateAudioInterfaceAsync(string device, ref Guid iid, IntPtr parameters,
        IActivateAudioInterfaceCompletionHandler handler, out IActivateAudioInterfaceAsyncOperation operation);

    static void Check(int hr)
    {
        if (hr < 0) throw new COMException("Audio call failed", hr);
    }

    public void Dispose()
    {
        if (client != null) client.Stop();
        if (capture != null) Marshal.ReleaseComObject(capture);
        if (client != null) Marshal.ReleaseComObject(client);
        capture = null;
        client = null;
    }
}

class ActivationDone : IActivateAudioInterfaceCompletionHandler, IAgileObject
{
    public readonly ManualResetEvent Signal = new ManualResetEvent(false);
    public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation) { Signal.Set(); }
}

[ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAgileObject { }

[ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateAudioInterfaceCompletionHandler
{
    void ActivateCompleted(IActivateAudioInterfaceAsyncOperation operation);
}

[ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IActivateAudioInterfaceAsyncOperation
{
    [PreserveSig] int GetActivateResult(out int result, [MarshalAs(UnmanagedType.IUnknown)] out object activated);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, int flags, long bufferDuration, long period, IntPtr format, IntPtr session);
    [PreserveSig] int GetBufferSize(out int frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out int frames);
    [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long normal, out long minimum);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
}

[ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioCaptureClient
{
    [PreserveSig] int GetBuffer(out IntPtr data, out int frames, out int flags, out long devicePosition, out long counterPosition);
    [PreserveSig] int ReleaseBuffer(int frames);
    [PreserveSig] int GetNextPacketSize(out int frames);
}
