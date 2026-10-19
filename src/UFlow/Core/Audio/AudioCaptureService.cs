using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using UFlow.Core;

namespace UFlow.Core.Audio;

/// <summary>Raised when no usable microphone exists.</summary>
public sealed class MicUnavailableException : Exception
{
    public MicUnavailableException(string message) : base(message) { }
}

/// <summary>
/// Mic capture as 16 kHz mono float for the model: WASAPI shared mode via
/// NAudio on Windows, the PulseAudio simple API on Linux (which PipeWire
/// serves too). Start() is near-instant (the contract's <150 ms bar): the mic
/// opens immediately; all model work waits until stop.
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    private const int TargetSampleRate = 16000;

    private WasapiCapture? _capture;
    private BufferedWaveProvider? _rawBuffer;
    private ISampleProvider? _resampler;
    private readonly List<float[]> _chunks = new();
    private long _totalSamples;
    private float[] _drainBuf = new float[16000]; // 1 s at target rate
    private DateTime _lastLevelEmit = DateTime.MinValue;

    /// <summary>Real-time mic level 0..1 (RMS), for the HUD's waveform/VU.</summary>
    public event Action<float>? LevelChanged;

    public bool IsRecording { get; private set; }

    public void Start()
    {
        if (IsRecording) return;
        if (!OperatingSystem.IsWindows())
        {
            StartPulse();
            return;
        }

        MMDevice device;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            try
            {
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            }
            catch
            {
                // Some systems only expose the communications default.
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("audio", $"no capture device: {ex.GetType().Name}");
            throw new MicUnavailableException("No microphone is available.");
        }

        _capture = new WasapiCapture(device)
        {
            ShareMode = AudioClientShareMode.Shared,
        };
        var rawFormat = _capture.WaveFormat;
        _rawBuffer = new BufferedWaveProvider(rawFormat)
        {
            ReadFully = false,          // no silence padding: real samples only
            BufferDuration = TimeSpan.FromMinutes(10), // backstop; drained continuously
        };

        ISampleProvider chain = _rawBuffer.ToSampleProvider();
        if (rawFormat.Channels > 1)
            chain = chain.ToMono(); // average channels
        _resampler = new WdlResamplingSampleProvider(chain, TargetSampleRate);

        _chunks.Clear();
        _totalSamples = 0;

        _capture.DataAvailable += OnDataAvailable;
        _capture.RecordingStopped += OnRecordingStopped;
        try
        {
            _capture.StartRecording();
        }
        catch (Exception ex)
        {
            Log.Error("audio", $"start failed: {ex.GetType().Name}");
            TeardownCapture();
            throw new MicUnavailableException("Microphone could not be started.");
        }

        IsRecording = true;
        Log.Info("audio",
            $"recording started format={rawFormat.SampleRate}Hz/{rawFormat.Channels}ch/{rawFormat.Encoding}");
    }

    /// <summary>
    /// Stops capture and returns every captured sample as 16 kHz mono float,
    /// including whatever is still buffered. Returns an empty array when the
    /// session was too short to contain speech.
    /// </summary>
    public float[] Stop()
    {
        if (!IsRecording)
            return Array.Empty<float>();

        if (OperatingSystem.IsWindows())
        {
            if (_capture is null || _resampler is null)
                return Array.Empty<float>();
            try
            {
                _capture.StopRecording();
                // RecordingStopped fires on the capture thread; bounded wait keeps
                // this deterministic without risking a hang.
                _stopEvent.Wait(2000);
            }
            catch (Exception ex)
            {
                Log.Error("audio", $"stop failed: {ex.GetType().Name}");
            }

            DrainResampler(finalDrain: true);
        }
        else
        {
            StopPulse();
        }

        IsRecording = false;

        if (_totalSamples == 0)
        {
            Log.Info("audio", "stopped, empty");
            TeardownCapture();
            return Array.Empty<float>();
        }

        var result = new float[_totalSamples];
        var offset = 0;
        foreach (var chunk in _chunks)
        {
            Buffer.BlockCopy(chunk, 0, result, offset * sizeof(float), chunk.Length * sizeof(float));
            offset += chunk.Length;
        }

        var seconds = _totalSamples / (double)TargetSampleRate;
        Log.Info("audio", $"stopped, seconds={seconds:F1}");
        TeardownCapture();
        return result;
    }

    private readonly ManualResetEventSlim _stopEvent = new(false);

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception is not null)
            Log.Warn("audio", $"capture thread reported: {e.Exception.GetType().Name}");
        _stopEvent.Set();
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        // Runs on the capture thread. Convert what arrived into target-rate
        // floats right away so latency stays tiny and memory stays flat.
        if (e.BytesRecorded <= 0) return;
        try
        {
            _rawBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
            DrainResampler(finalDrain: false);
        }
        catch (Exception ex)
        {
            Log.Error("audio", $"data handler error: {ex.GetType().Name}");
        }
    }

    private void DrainResampler(bool finalDrain)
    {
        if (_resampler is null) return;
        while (true)
        {
            var read = _resampler.Read(_drainBuf, 0, _drainBuf.Length);
            if (read <= 0) break;

            var chunk = new float[read];
            Buffer.BlockCopy(_drainBuf, 0, chunk, 0, read * sizeof(float));
            _chunks.Add(chunk);
            _totalSamples += read;

            EmitLevel(chunk);

            if (!finalDrain && read < _drainBuf.Length)
                break; // caught up; final drain loops to zero instead
        }
    }

    private void EmitLevel(float[] chunk)
    {
        var now = DateTime.UtcNow;
        if ((now - _lastLevelEmit).TotalMilliseconds < 33) return; // ~30 Hz cap
        _lastLevelEmit = now;

        double sumSq = 0;
        for (var i = 0; i < chunk.Length; i++) sumSq += chunk[i] * chunk[i];
        var rms = Math.Sqrt(sumSq / chunk.Length);
        LevelChanged?.Invoke((float)Math.Min(1.0, rms * 4.0)); // speech headroom
    }

    private void TeardownCapture()
    {
        if (_capture is null) return;
        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        _capture.Dispose();
        _capture = null;
        _rawBuffer = null;
        _resampler = null;
        _stopEvent.Reset();
    }

    // ---------- Linux: PulseAudio simple API ----------
    // The server converts to 16 kHz mono float itself, so there is no
    // resampler on this path: what pa_simple_read returns is model-ready.

    private const string LibPulseSimple = "libpulse-simple.so.0";
    private const int ReadSamples = 512; // 32 ms: one HUD level tick per read

    [StructLayout(LayoutKind.Sequential)]
    private struct PaSampleSpec { public int Format; public uint Rate; public byte Channels; }

    [StructLayout(LayoutKind.Sequential)]
    private struct PaBufferAttr { public uint MaxLength, TLength, PreBuf, MinReq, FragSize; }

    [DllImport(LibPulseSimple)]
    private static extern IntPtr pa_simple_new(string? server, string name, int dir, string? dev,
        string streamName, ref PaSampleSpec spec, IntPtr channelMap, ref PaBufferAttr attr, out int error);

    [DllImport(LibPulseSimple)]
    private static extern int pa_simple_read(IntPtr s, [Out] float[] data, nuint bytes, out int error);

    [DllImport(LibPulseSimple)]
    private static extern void pa_simple_free(IntPtr s);

    private IntPtr _pulse;
    private Thread? _pulseThread;
    private volatile bool _pulseStop;

    private void StartPulse()
    {
        var spec = new PaSampleSpec { Format = 5 /*FLOAT32LE*/, Rate = TargetSampleRate, Channels = 1 };
        // Small fragments: the server's default for a record stream can be
        // seconds, which would starve the live level meter.
        var attr = new PaBufferAttr
        {
            MaxLength = uint.MaxValue, TLength = uint.MaxValue, PreBuf = uint.MaxValue, MinReq = uint.MaxValue,
            FragSize = ReadSamples * sizeof(float),
        };
        int error;
        try
        {
            _pulse = pa_simple_new(null, "UFlow", 2 /*PA_STREAM_RECORD*/, null, "Dictation",
                ref spec, IntPtr.Zero, ref attr, out error);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn("audio", "libpulse-simple not available");
            throw new MicUnavailableException("No sound server found. UFlow needs PulseAudio or PipeWire.");
        }
        if (_pulse == IntPtr.Zero)
        {
            Log.Warn("audio", $"no capture device: pulse error={error}");
            throw new MicUnavailableException("No microphone found. Plug one in or pick it in your sound settings.");
        }

        _chunks.Clear();
        _totalSamples = 0;
        _pulseStop = false;
        var stream = _pulse;
        _pulseThread = new Thread(() => PulseReadLoop(stream)) { Name = "UFlow.Capture", IsBackground = true };
        _pulseThread.Start();
        IsRecording = true;
        Log.Info("audio", "recording started format=16000Hz/1ch/pulse-float32");
    }

    private void PulseReadLoop(IntPtr stream)
    {
        var buf = new float[ReadSamples];
        while (!_pulseStop)
        {
            if (pa_simple_read(stream, buf, (nuint)(buf.Length * sizeof(float)), out var error) < 0)
            {
                Log.Warn("audio", $"capture read failed: pulse error={error}");
                return;
            }
            var chunk = (float[])buf.Clone();
            _chunks.Add(chunk);
            _totalSamples += chunk.Length;
            EmitLevel(chunk);
        }
    }

    private void StopPulse()
    {
        _pulseStop = true;
        // One read is 32 ms. If the thread somehow is still inside the server
        // after a second, leak the stream rather than free it under its feet.
        if (_pulseThread?.Join(1000) == false)
        {
            Log.Error("audio", "capture thread did not stop; stream leaked");
            _pulse = IntPtr.Zero;
        }
        if (_pulse != IntPtr.Zero) pa_simple_free(_pulse);
        _pulse = IntPtr.Zero;
        _pulseThread = null;
    }

    public void Dispose()
    {
        if (IsRecording) Stop();
        TeardownCapture();
        _stopEvent.Dispose();
    }
}
