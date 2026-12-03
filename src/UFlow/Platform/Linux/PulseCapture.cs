using System.Runtime.InteropServices;
using UFlow.Core;
using UFlow.Core.Audio;

namespace UFlow.Platform.Linux;

/// <summary>
/// Microphone capture through libpulse-simple, which PipeWire (Ubuntu 22.10+,
/// Fedora) and PulseAudio both serve. The server resamples to 16 kHz mono
/// float for us, and opening the stream takes a few milliseconds, so the mic
/// is live well inside the 150 ms start budget.
/// </summary>
public sealed unsafe class PulseCapture : IAudioCapture
{
    private const int Rate = 16000;
    private const int ChunkSamples = Rate / 50; // 20 ms reads

    [StructLayout(LayoutKind.Sequential)]
    private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BufferAttr { public uint MaxLength, TLength, PreBuf, MinReq, FragSize; }

    private const int PA_STREAM_RECORD = 2;
    private const int PA_SAMPLE_FLOAT32LE = 5;

    [DllImport("libpulse-simple.so.0")]
    private static extern IntPtr pa_simple_new(string? server, string name, int dir, string? dev,
        string streamName, SampleSpec* ss, IntPtr map, BufferAttr* attr, int* error);
    [DllImport("libpulse-simple.so.0")]
    private static extern int pa_simple_read(IntPtr s, void* data, nuint bytes, int* error);
    [DllImport("libpulse-simple.so.0")]
    private static extern void pa_simple_free(IntPtr s);
    [DllImport("libpulse.so.0")]
    private static extern IntPtr pa_strerror(int error);

    private readonly object _lock = new();
    private readonly List<float[]> _chunks = new();
    private readonly LevelMeter _meter = new();
    private IntPtr _stream;
    private Thread? _reader;
    private volatile bool _running;

    public bool IsRecording => _running;
    public event Action<float>? LevelChanged;

    public static bool IsAvailable(out string detail)
    {
        try
        {
            NativeLibrary.Free(NativeLibrary.Load("libpulse-simple.so.0"));
            detail = "libpulse-simple present";
            return true;
        }
        catch (Exception ex)
        {
            detail = $"libpulse-simple missing ({ex.GetType().Name})";
            return false;
        }
    }

    public void Start()
    {
        if (_running) return;
        var ss = new SampleSpec { Format = PA_SAMPLE_FLOAT32LE, Rate = Rate, Channels = 1 };
        // Small fragments: level updates stay smooth and Stop returns quickly.
        var attr = new BufferAttr
        {
            MaxLength = uint.MaxValue, TLength = uint.MaxValue, PreBuf = uint.MaxValue,
            MinReq = uint.MaxValue, FragSize = (uint)(ChunkSamples * sizeof(float)),
        };
        int err = 0;
        IntPtr s;
        try
        {
            s = pa_simple_new(null, "UFlow", PA_STREAM_RECORD, null, "Dictation", &ss, IntPtr.Zero, &attr, &err);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new MicUnavailableException("No sound server found (PipeWire or PulseAudio).");
        }
        if (s == IntPtr.Zero)
        {
            var why = Marshal.PtrToStringAnsi(pa_strerror(err)) ?? $"error {err}";
            Log.Warn("audio", $"pa_simple_new failed: {why}");
            throw new MicUnavailableException("No microphone is available. Pick one in Settings → Sound → Input.");
        }

        lock (_lock) _chunks.Clear();
        _stream = s;
        _running = true;
        _reader = new Thread(ReadLoop) { Name = "UFlow.PulseCapture", IsBackground = true };
        _reader.Start();
        Log.Info("audio", "recording started (pulse 16k mono f32)");
    }

    private void ReadLoop()
    {
        var buf = new float[ChunkSamples];
        while (_running)
        {
            int err = 0;
            int rc;
            fixed (float* p = buf) rc = pa_simple_read(_stream, p, (nuint)(buf.Length * sizeof(float)), &err);
            if (rc < 0)
            {
                Log.Warn("audio", $"read failed ({err}); capture ends");
                break;
            }
            var copy = (float[])buf.Clone();
            lock (_lock) _chunks.Add(copy);
            if (_meter.TryLevel(copy, out var level))
                try { LevelChanged?.Invoke(level); } catch { }
        }
    }

    public float[] Stop()
    {
        if (!_running && _stream == IntPtr.Zero) return Array.Empty<float>();
        _running = false;
        // A read returns within one 20 ms fragment. If the thread is somehow
        // still inside pa_simple_read, freeing the stream under it would crash
        // the process: leak the handle instead.
        var joined = _reader?.Join(1000) ?? true;
        if (_stream != IntPtr.Zero && joined)
        {
            pa_simple_free(_stream);
        }
        _stream = IntPtr.Zero;
        float[] result;
        lock (_lock)
        {
            var total = _chunks.Sum(c => c.Length);
            result = new float[total];
            var o = 0;
            foreach (var c in _chunks) { c.CopyTo(result, o); o += c.Length; }
            _chunks.Clear();
        }
        Log.Info("audio", $"stopped, seconds={result.Length / (double)Rate:F1}");
        return result;
    }

    public void Dispose()
    {
        if (_running || _stream != IntPtr.Zero) Stop();
    }
}
