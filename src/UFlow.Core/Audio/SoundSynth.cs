namespace UFlow.Core.Audio;

/// <summary>
/// The mechanical response of the deck, ported line for line from the Mac's
/// SoundKit.swift. A latching plastic key is a short noise burst through a
/// one-pole low-pass plus a low body tone that drops in pitch as the key seats.
/// Nothing ships as an audio file: retune by editing the numbers in the table.
///
/// Pure math, no audio I/O, so it is unit-testable anywhere. The app's SoundKit
/// renders every voice once at startup and plays the cached buffers.
///
/// The one unavoidable deviation from Swift: the Mac draws its noise from
/// SystemRandomNumberGenerator (unseeded, different on every launch). Here each
/// voice uses SplitMix64 with a fixed seed, so a render is deterministic; the
/// mapping from 64-bit draws to [-1, 1] follows the Swift stdlib algorithm of
/// <c>Double.random(in: -1...1)</c> (from the stdlib source as recalled, not diffed).
/// </summary>
public static class SoundSynth
{
    public const int SampleRate = 44_100;

    /// <summary>Playback gain, Tok.Sfx.volume on the Mac (NSSound.volume). Applied by the player, not the render.</summary>
    public const float Volume = 0.35f;

    /// <summary>The render's full scale: samples are clamped to ±1 and scaled by this, as in Swift.</summary>
    public const int FullScale = 32_000;

    /// <summary>The tuning knobs of one cue.</summary>
    /// <param name="Body">Fundamental, Hz.</param>
    /// <param name="BodyDecay">Seconds to 1/e.</param>
    /// <param name="Noise">Burst amplitude, 0…1.</param>
    /// <param name="NoiseDecay">Seconds to 1/e.</param>
    /// <param name="Duration">Seconds.</param>
    /// <param name="PitchDrop">Fraction of Body lost over the sound; negative rises.</param>
    /// <param name="Damping">One-pole low-pass on the noise, 0 dull … 1 bright.</param>
    /// <param name="Square">Square wave body instead of sine.</param>
    public readonly record struct Voice(
        double Body, double BodyDecay, double Noise, double NoiseDecay, double Duration,
        double PitchDrop = 0, double Damping = 0.5, bool Square = false);

    /// <summary>
    /// Voice names, in the order of the app's Sfx enum (and the Mac's Tok.Sfx).
    /// The app maps Sfx to these by name; a test pins the two together.
    /// </summary>
    public static IReadOnlyList<string> Names { get; } = new[]
    {
        "RecordDown", "StopDown", "KeyUp", "TabSwitch", "Copy", "Add", "Delete", "Error",
    };

    private static readonly Voice[] Table =
    {
        new(Body: 96,   BodyDecay: 0.045, Noise: 0.55, NoiseDecay: 0.012, Duration: 0.12,  PitchDrop: 0.35, Damping: 0.35), // recordDown: heavy latching key going down
        new(Body: 150,  BodyDecay: 0.028, Noise: 0.70, NoiseDecay: 0.008, Duration: 0.08,  PitchDrop: 0.30, Damping: 0.50), // stopDown: shorter, harder clunk
        new(Body: 300,  BodyDecay: 0.012, Noise: 0.50, NoiseDecay: 0.005, Duration: 0.045, PitchDrop: 0.20, Damping: 0.70), // keyUp: soft release
        new(Body: 880,  BodyDecay: 0.010, Noise: 0.25, NoiseDecay: 0.004, Duration: 0.040, Damping: 0.80),                  // tabSwitch: small detent tick
        new(Body: 1250, BodyDecay: 0.008, Noise: 0.18, NoiseDecay: 0.003, Duration: 0.032, Damping: 0.85),                  // copy: light click
        new(Body: 620,  BodyDecay: 0.030, Noise: 0.20, NoiseDecay: 0.006, Duration: 0.10,  PitchDrop: -0.55, Damping: 0.70), // add: click with a rising tail
        new(Body: 80,   BodyDecay: 0.050, Noise: 0.30, NoiseDecay: 0.015, Duration: 0.13,  PitchDrop: 0.20, Damping: 0.25), // delete: dull thunk
        new(Body: 130,  BodyDecay: 0.120, Noise: 0.12, NoiseDecay: 0.020, Duration: 0.20,  Damping: 0.30, Square: true),    // error: low buzz
    };

    public static Voice VoiceFor(string name) => Table[IndexOf(name)];

    /// <summary>Fixed noise seed per voice, so every launch (and every test) renders the same click.</summary>
    public static ulong SeedFor(string name) => 0x55F1_0000_0000_0000UL + (ulong)IndexOf(name);

    private static int IndexOf(string name)
    {
        for (var i = 0; i < Names.Count; i++)
            if (Names[i] == name) return i;
        throw new ArgumentOutOfRangeException(nameof(name), name, "unknown voice");
    }

    /// <summary>Samples the voice runs for: <c>Int(duration * sampleRate)</c>, truncated like Swift.</summary>
    public static int SampleCount(Voice v) => (int)(v.Duration * SampleRate);

    /// <summary>The named voice as 16-bit mono PCM at 44.1 kHz, exactly as SoundKit.swift's render() fills its buffer.</summary>
    public static short[] RenderPcm16(string name) => RenderPcm16(VoiceFor(name), SeedFor(name));

    public static short[] RenderPcm16(Voice v, ulong seed)
    {
        const double sampleRate = SampleRate;
        var count = SampleCount(v);
        var samples = new short[count];

        var phase = 0.0;   // integrated, so the pitch can slide
        var lowpass = 0.0; // one-pole state for the noise
        var generator = new SplitMix64(seed);
        var fadeStart = (int)(count * 0.85);

        for (var i = 0; i < count; i++)
        {
            var t = i / sampleRate;
            var progress = t / v.Duration;

            var frequency = v.Body * (1 - v.PitchDrop * progress);
            phase += frequency / sampleRate;
            var wave = v.Square
                ? (Math.Sin(2 * Math.PI * phase) >= 0 ? 1.0 : -1.0)
                : Math.Sin(2 * Math.PI * phase);
            var sample = wave * Math.Exp(-t / v.BodyDecay);

            var white = generator.NextInClosedRange(-1, 1);
            lowpass += (white - lowpass) * v.Damping;
            sample += lowpass * v.Noise * Math.Exp(-t / v.NoiseDecay);

            // Fade the tail so the buffer never ends on a step.
            if (i >= fadeStart)
                sample *= 1 - (double)(i - fadeStart) / (count - fadeStart);

            // Int16(Double) truncates toward zero in Swift; so does the C# cast.
            samples[i] = (short)(Math.Max(-1, Math.Min(1, sample)) * FullScale);
        }
        return samples;
    }

    /// <summary>PCM16 to float with a playback gain folded in (int16 / 32768 · gain), ready for a float mixer.</summary>
    public static float[] ToFloat(short[] pcm, float gain = 1f)
    {
        var f = new float[pcm.Length];
        for (var i = 0; i < pcm.Length; i++) f[i] = pcm[i] / 32768f * gain;
        return f;
    }

    /// <summary>The named voice as float samples with the Mac's playback volume (0.35) applied.</summary>
    public static float[] RenderForPlayback(string name) => ToFloat(RenderPcm16(name), Volume);

    /// <summary>Minimal 16-bit mono RIFF/WAVE wrapper, byte-identical in layout to SoundKit.swift's wav().</summary>
    public static byte[] Wav(short[] samples)
    {
        var payload = samples.Length * 2;
        using var ms = new MemoryStream(44 + payload);
        using var w = new BinaryWriter(ms); // little-endian
        void Ascii(string s) { foreach (var c in s) w.Write((byte)c); }
        Ascii("RIFF"); w.Write((uint)(36 + payload)); Ascii("WAVE");
        Ascii("fmt "); w.Write(16u);
        w.Write((ushort)1);              // PCM
        w.Write((ushort)1);              // mono
        w.Write((uint)SampleRate);
        w.Write((uint)SampleRate * 2);   // byte rate
        w.Write((ushort)2);              // block align
        w.Write((ushort)16);             // bits per sample
        Ascii("data"); w.Write((uint)payload);
        foreach (var s in samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// SplitMix64, plus Swift's stdlib mapping of a 64-bit generator onto a
    /// closed Double range (Lemire's nearly-divisionless next(upperBound:)
    /// over 2^53 + 1 values, scaled by ulpOfOne / 2).
    /// </summary>
    public struct SplitMix64
    {
        private ulong _state;
        public SplitMix64(ulong seed) => _state = seed;

        public ulong Next()
        {
            var z = _state += 0x9E3779B97F4A7C15UL;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }

        /// <summary>Swift's <c>RandomNumberGenerator.next(upperBound:)</c>.</summary>
        public ulong Next(ulong upperBound)
        {
            var random = Next();
            var high = Math.BigMul(random, upperBound, out var low);
            if (low < upperBound)
            {
                var t = (0UL - upperBound) % upperBound;
                while (low < t)
                {
                    random = Next();
                    high = Math.BigMul(random, upperBound, out low);
                }
            }
            return high;
        }

        /// <summary>Swift's <c>Double.random(in: lower...upper, using:)</c>.</summary>
        public double NextInClosedRange(double lower, double upper)
        {
            var delta = upper - lower;
            const ulong maxSignificand = 1UL << 53; // significandBitCount + 1
            var rand = Next(maxSignificand + 1);
            if (rand == maxSignificand) return upper;
            var unitRandom = rand * Ulp1Half;
            return delta * unitRandom + lower;
        }

        private const double Ulp1Half = 1.1102230246251565e-16; // Double.ulpOfOne / 2 = 2^-53
    }
}
