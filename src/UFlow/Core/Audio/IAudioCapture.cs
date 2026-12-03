namespace UFlow.Core.Audio;

/// <summary>Microphone capture as 16 kHz mono float, the model's format.</summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>Opens the mic now. Throws <see cref="MicUnavailableException"/>.</summary>
    void Start();

    /// <summary>Stops and returns everything captured since Start.</summary>
    float[] Stop();

    bool IsRecording { get; }

    /// <summary>16 kHz samples captured so far (while recording).</summary>
    int SampleCount { get; }

    /// <summary>A copy of samples [start, end) captured so far, so pieces can
    /// be transcribed while the person is still talking.</summary>
    float[] Slice(int start, int end);

    /// <summary>Real-time level 0..1 (~30 Hz) for the HUD waveform and VU meter.</summary>
    event Action<float>? LevelChanged;
}

/// <summary>Shared RMS → 0..1 level with headroom for speech, rate-limited.</summary>
public sealed class LevelMeter
{
    private DateTime _last = DateTime.MinValue;

    public bool TryLevel(ReadOnlySpan<float> chunk, out float level)
    {
        level = 0;
        var now = DateTime.UtcNow;
        if ((now - _last).TotalMilliseconds < 33 || chunk.Length == 0) return false;
        _last = now;
        double sumSq = 0;
        foreach (var s in chunk) sumSq += s * s;
        level = (float)Math.Min(1.0, Math.Sqrt(sumSq / chunk.Length) * 4.0);
        return true;
    }
}

/// <summary>Append-only sample store shared by the capture backends; thread-safe.</summary>
public sealed class SampleBuffer
{
    private readonly object _lock = new();
    private float[] _data = new float[16000 * 30];
    private int _count;

    public int Count { get { lock (_lock) return _count; } }

    public void Clear() { lock (_lock) _count = 0; }

    public void Append(ReadOnlySpan<float> samples)
    {
        lock (_lock)
        {
            if (_count + samples.Length > _data.Length)
                Array.Resize(ref _data, Math.Max(_data.Length * 2, _count + samples.Length));
            samples.CopyTo(_data.AsSpan(_count));
            _count += samples.Length;
        }
    }

    public float[] Slice(int start, int end)
    {
        lock (_lock)
        {
            start = Math.Clamp(start, 0, _count);
            end = Math.Clamp(end, start, _count);
            return _data.AsSpan(start, end - start).ToArray();
        }
    }

    public float[] ToArray() => Slice(0, int.MaxValue);
}
