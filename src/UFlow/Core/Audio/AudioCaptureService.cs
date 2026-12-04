using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using UFlow.Core;

namespace UFlow.Core.Audio;

/// <summary>Raised when no usable microphone exists.</summary>
/// <summary>A feature can't run on this machine (a missing system runtime);
/// the message says what to install. Shown to the user as is.</summary>
public sealed class FeatureUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class MicUnavailableException : Exception
{
    public MicUnavailableException(string message) : base(message) { }
}

/// <summary>
/// WASAPI shared-mode capture via NAudio, resampled to 16 kHz mono float for
/// the model. Start() is near-instant (the contract's <150 ms bar): the mic
/// opens immediately; all model work waits until stop.
/// </summary>
public sealed class AudioCaptureService : IAudioCapture
{
    private const int TargetSampleRate = 16000;

    private WasapiCapture? _capture;
    private BufferedWaveProvider? _rawBuffer;
    private ISampleProvider? _resampler;
    private readonly SampleBuffer _samples = new();
    private float[] _drainBuf = new float[16000]; // 1 s at target rate
    private DateTime _lastLevelEmit = DateTime.MinValue;

    /// <summary>Real-time mic level 0..1 (RMS), for the HUD's waveform/VU.</summary>
    public event Action<float>? LevelChanged;

    public bool IsRecording { get; private set; }
    public int SampleCount => _samples.Count;
    public float[] Slice(int start, int end) => _samples.Slice(start, end);

    public void Start()
    {
        if (IsRecording) return;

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

        _samples.Clear();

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
        if (!IsRecording || _capture is null || _resampler is null)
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

        IsRecording = false;

        var result = _samples.ToArray();
        if (result.Length == 0)
        {
            Log.Info("audio", "stopped, empty");
            TeardownCapture();
            return result;
        }

        var seconds = result.Length / (double)TargetSampleRate;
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
            _samples.Append(chunk);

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

    public void Dispose()
    {
        if (IsRecording) Stop();
        TeardownCapture();
        _stopEvent.Dispose();
    }
}
