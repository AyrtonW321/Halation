using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

// Turns raw samples into a 0..1 bass pulse, beat count, spectrum bands, and oscilloscope waveform.
class BeatDetector
{
    public const int BandCount = 32;
    public const int WaveCount = 160;
    const int RingSize = 1024;
    const int FftSize = 512;

    static readonly float[] Hann = new float[FftSize];
    static readonly int[] BitRev = new int[FftSize];
    static readonly float[] CosTable = new float[FftSize / 2];
    static readonly float[] SinTable = new float[FftSize / 2];
    static readonly int[] BandStart = new int[BandCount];
    static readonly int[] BandEnd = new int[BandCount];

    static BeatDetector()
    {
        for (int i = 0; i < FftSize; i++)
        {
            Hann[i] = (float)(0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1))));
            int r = 0, x = i;
            for (int b = 0; b < 9; b++) { r = (r << 1) | (x & 1); x >>= 1; }
            BitRev[i] = r;
        }
        for (int i = 0; i < FftSize / 2; i++)
        {
            double a = -2.0 * Math.PI * i / FftSize;
            CosTable[i] = (float)Math.Cos(a);
            SinTable[i] = (float)Math.Sin(a);
        }
        int prev = 1;
        for (int b = 0; b < BandCount; b++)
        {
            double nextF = Math.Pow(220.0, (double)(b + 1) / BandCount);
            int end = Math.Max(prev + 1, (int)Math.Round(nextF));
            if (end > FftSize / 2) end = FftSize / 2;
            BandStart[b] = prev;
            BandEnd[b] = end;
            prev = Math.Min(end, FftSize / 2 - 1);
        }
    }

    readonly int blockSize;
    readonly float lowPass;
    readonly float[] ring = new float[RingSize];
    readonly float[] fftRe = new float[FftSize];
    readonly float[] fftIm = new float[FftSize];
    readonly float[] rawBands = new float[BandCount];
    float lp1, lp2, sum, avg, peak;
    float fullSum, fullRms, fullPeak, specPeak;
    int count, ringPos, beatCooldown;
    bool beatArmed = true;

    public float Pulse { get; private set; }
    public int Beats { get; private set; }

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
        fullSum += sample * sample;
        ring[ringPos] = sample;
        ringPos = (ringPos + 1) & (RingSize - 1);
        if (++count == blockSize) EndBlock();
    }

    void EndBlock()
    {
        float rms = (float)Math.Sqrt(sum / count);
        fullRms = (float)Math.Sqrt(fullSum / count);
        sum = 0;
        fullSum = 0;
        count = 0;
        avg += 0.03f * (rms - avg);
        peak = Math.Max(rms, peak * 0.995f);
        fullPeak = Math.Max(fullRms, fullPeak * 0.992f);
        // Measured against recent loudness, so quiet and loud songs pulse alike.
        float hit = rms < 0.00005f ? 0 : (rms - avg) / Math.Max(peak - avg, peak * 0.2f);
        Pulse = Math.Max(Math.Min(hit, 1), Pulse * 0.88f);

        if (beatCooldown > 0) beatCooldown--;
        if (hit < 0.25f) beatArmed = true;
        if (beatArmed && beatCooldown == 0 && hit > 0.55f)
        {
            Beats++;
            beatArmed = false;
            beatCooldown = 12; // 240 ms minimum between beats
        }
    }

    public void Fade()
    {
        Pulse *= 0.8f;
        fullRms *= 0.7f;
    }

    public void FillBands(float[] bands)
    {
        if (fullRms < 0.00005f)
        {
            for (int i = 0; i < bands.Length; i++)
            {
                float v = bands[i] * 0.68f;
                bands[i] = v < 0.004f ? 0f : v;
            }
            return;
        }

        // Downsample 2x (1024 -> 512), apply Hann window, and bit-reverse in one pass.
        int pos = ringPos;
        for (int i = 0; i < FftSize; i++)
        {
            float s0 = ring[pos];
            pos = (pos + 1) & (RingSize - 1);
            float s1 = ring[pos];
            pos = (pos + 1) & (RingSize - 1);
            int rev = BitRev[i];
            fftRe[rev] = (s0 + s1) * 0.5f * Hann[i];
            fftIm[rev] = 0f;
        }

        // In-place iterative radix-2 FFT.
        for (int len = 2; len <= FftSize; len <<= 1)
        {
            int half = len >> 1;
            int step = FftSize / len;
            for (int i = 0; i < FftSize; i += len)
            {
                int tw = 0;
                for (int j = 0; j < half; j++)
                {
                    int u = i + j, v = u + half;
                    float wr = CosTable[tw], wi = SinTable[tw];
                    float tr = fftRe[v] * wr - fftIm[v] * wi;
                    float ti = fftRe[v] * wi + fftIm[v] * wr;
                    fftRe[v] = fftRe[u] - tr;
                    fftIm[v] = fftIm[u] - ti;
                    fftRe[u] += tr;
                    fftIm[u] += ti;
                    tw += step;
                }
            }
        }

        float frameMax = 0f;
        for (int b = 0; b < BandCount; b++)
        {
            int start = BandStart[b], end = BandEnd[b];
            float best = 0f;
            for (int k = start; k < end; k++)
            {
                float mag = (float)Math.Sqrt(fftRe[k] * fftRe[k] + fftIm[k] * fftIm[k]);
                if (mag > best) best = mag;
            }
            // Mild treble tilt so upper bands stay lively alongside bass.
            float tilted = best * (1f + 0.06f * b);
            rawBands[b] = tilted;
            if (tilted > frameMax) frameMax = tilted;
        }

        // Light neighbor blend so discrete harmonics form a cohesive wave across bands.
        float prevBand = rawBands[0];
        for (int b = 1; b < BandCount - 1; b++)
        {
            float cur = rawBands[b];
            rawBands[b] = prevBand * 0.22f + cur * 0.56f + rawBands[b + 1] * 0.22f;
            prevBand = cur;
        }
        frameMax = 0f;
        for (int b = 0; b < BandCount; b++) if (rawBands[b] > frameMax) frameMax = rawBands[b];

        specPeak = Math.Max(frameMax, specPeak * 0.985f);
        float invPeak = 1f / Math.Max(specPeak, 0.00001f);
        float energy = Math.Min(1f, fullRms / Math.Max(fullPeak, 0.00005f));
        int n = Math.Min(bands.Length, BandCount);
        for (int b = 0; b < n; b++)
        {
            float norm = rawBands[b] * invPeak;
            if (norm > 1f) norm = 1f;
            float target = Math.Min(1f, (float)Math.Pow(norm, 0.68) * 0.9f + energy * 0.14f);
            float cur = bands[b];
            float next = target > cur ? cur + (target - cur) * 0.55f : cur + (target - cur) * 0.25f;
            bands[b] = next < 0.004f ? 0f : next;
        }
    }

    public void FillWave(float[] wave)
    {
        if (fullRms < 0.00005f)
        {
            for (int i = 0; i < wave.Length; i++)
            {
                float v = wave[i] * 0.65f;
                wave[i] = Math.Abs(v) < 0.004f ? 0f : v;
            }
            return;
        }

        float scale = 1f / Math.Max(fullPeak * 1.9f, 0.00005f);
        int n = wave.Length;
        int start = ringPos;
        for (int i = 0; i < n; i++)
        {
            int a = i * RingSize / n;
            int b = (i + 1) * RingSize / n;
            float best = 0f, bestAbs = -1f;
            for (int k = a; k < b; k++)
            {
                float s = ring[(start + k) & (RingSize - 1)];
                float abs = Math.Abs(s);
                if (abs > bestAbs) { bestAbs = abs; best = s; }
            }
            float v = best * scale;
            if (v > 1f) v = 1f;
            else if (v < -1f) v = -1f;
            wave[i] = v;
        }
    }

    // Gentle synthetic motion used while the dashboard is open and Spotify is paused.
    public static void FillPreview(float phase, Look look, float[] bands, float[] wave)
    {
        if (look == Look.Radio)
        {
            for (int i = 0; i < wave.Length; i++)
            {
                double x = (double)i / wave.Length;
                double env = 0.45 + 0.35 * Math.Sin(x * Math.PI * 3.0 + phase * 1.4);
                double sig = Math.Sin(x * Math.PI * 18.0 + phase * 3.0) * 0.55
                           + Math.Sin(x * Math.PI * 41.0 - phase * 2.2) * 0.35
                           + Math.Sin(x * Math.PI * 73.0 + phase * 4.5) * 0.15;
                wave[i] = (float)(env * sig);
            }
            return;
        }
        for (int i = 0; i < bands.Length; i++)
        {
            double x = (double)i / bands.Length;
            double v = 0.42 + 0.24 * Math.Sin(x * Math.PI * 4.0 + phase * 1.6)
                            + 0.16 * Math.Sin(x * Math.PI * 9.0 - phase * 1.1)
                            + 0.08 * Math.Cos(x * Math.PI * 15.0 + phase * 2.1);
            bands[i] = (float)Math.Max(0.08, Math.Min(0.92, v));
        }
    }
}

// Slides the color wheel one color step every 4 beats, easing over half a second.
class ColorMover
{
    public const int BeatsPerMove = 4;
    public const float SlideSeconds = 0.5f;

    int lastGroup;
    float startShift, targetShift, progress = 1f;

    public float Shift { get; private set; }
    public bool Moving { get { return progress < 1f; } }

    public void Sync(int beats)
    {
        lastGroup = beats / BeatsPerMove;
        startShift = targetShift = Shift;
        progress = 1f;
    }

    public bool Update(int beats, float dt, bool enabled, int colorCount)
    {
        if (!enabled || colorCount <= 1)
        {
            lastGroup = beats / BeatsPerMove;
            if (progress < 1f) { progress = 1f; startShift = targetShift = Shift; }
            return false;
        }
        int group = beats / BeatsPerMove;
        if (group > lastGroup)
        {
            targetShift += group - lastGroup;
            startShift = Shift;
            lastGroup = group;
            progress = 0f;
        }
        else if (group < lastGroup)
        {
            lastGroup = group;
        }
        if (progress >= 1f) return false;
        progress = Math.Min(1f, progress + dt / SlideSeconds);
        float ease = progress * progress * (3f - 2f * progress);
        float next = startShift + (targetShift - startShift) * ease;
        if (next == Shift) return false;
        Shift = next;
        return true;
    }
}

// Reads the sound Spotify is playing, and no other app's. No microphone, nothing stored.
class SpotifyAudio : IDisposable
{
    const int Rate = 48000;
    IAudioClient client;
    IAudioCaptureClient capture;
    BeatDetector detector;
    int retryAt, lastBeat, totalBeats, lastDetectorBeats;
    float[] buffer = new float[0];

    public int Beats { get { return totalBeats; } }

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

    public void FillVisuals(Look look, float[] bands, float[] wave)
    {
        if (look == Look.Glow) return;
        if (detector == null)
        {
            if (look == Look.Radio)
                for (int i = 0; i < wave.Length; i++) wave[i] = Math.Abs(wave[i] *= 0.65f) < 0.004f ? 0f : wave[i];
            else
                for (int i = 0; i < bands.Length; i++) bands[i] = (bands[i] *= 0.68f) < 0.004f ? 0f : bands[i];
            return;
        }
        if (look == Look.Radio) detector.FillWave(wave);
        else detector.FillBands(bands);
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
        int b = detector.Beats;
        if (b > lastDetectorBeats) { totalBeats += b - lastDetectorBeats; lastDetectorBeats = b; }
        return detector.Pulse;
    }

    void Open()
    {
        client = Activate(SpotifyProcess());
        detector = new BeatDetector(Rate);
        lastDetectorBeats = 0;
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
        detector = null;
        lastDetectorBeats = 0;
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
