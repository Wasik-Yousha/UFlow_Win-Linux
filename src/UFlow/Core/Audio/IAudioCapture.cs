namespace UFlow.Core.Audio;

/// <summary>Microphone capture as 16 kHz mono float, the model's format.</summary>
public interface IAudioCapture : IDisposable
{
    /// <summary>Opens the mic now. Throws <see cref="MicUnavailableException"/>.</summary>
    void Start();

    /// <summary>Stops and returns everything captured since Start.</summary>
    float[] Stop();

    bool IsRecording { get; }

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
