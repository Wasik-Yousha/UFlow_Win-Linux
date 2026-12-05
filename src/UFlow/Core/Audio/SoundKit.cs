using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace UFlow.Core.Audio;

/// <summary>What happened to one click on its way out; for latency checks.</summary>
/// <param name="Sfx">The cue.</param>
/// <param name="PlayToWriteMs">From <see cref="SoundKit.Play"/> to the first write that carries its samples.</param>
/// <param name="ColdOpen">The output stream had to be opened for this click.</param>
/// <param name="WriteResult">The write's return code (0 = success; Windows always 0).</param>
public readonly record struct SoundTrace(Sfx Sfx, double PlayToWriteMs, bool ColdOpen, int WriteResult);

/// <summary>
/// Plays the synthesized key clicks (<see cref="SoundSynth"/>) behind the
/// <see cref="Sounds"/> facade. Every voice is rendered once at startup; Play
/// only enqueues a cached buffer, so it never blocks the caller. Clicks
/// overlap (mixed), unlike the Mac's retrigger — overlapping is cheaper here
/// than stopping a voice mid-buffer.
///
///   Windows: NAudio WaveOutEvent fed by a MixingSampleProvider.
///   Linux:   libpulse-simple (PipeWire or PulseAudio) on a dedicated thread.
///
/// Both open the output lazily on the first click and close it after ~10 s
/// without one, so no audio stream is held open while the app sits idle.
/// </summary>
public static class SoundKit
{
    private static readonly TimeSpan IdleClose = TimeSpan.FromSeconds(10);
    private static readonly object Gate = new();
    private static float[][]? _voices; // indexed by (int)Sfx, playback gain applied
    private static IOutput? _output;

    /// <summary>Raised on the audio thread after a click's first write. For diagnostics; keep handlers cheap.</summary>
    public static event Action<SoundTrace>? Traced;

    /// <summary>Renders every voice, starts the platform output and wires <see cref="Sounds.Backend"/>. Idempotent; never throws.</summary>
    public static void Install()
    {
        try
        {
            lock (Gate)
            {
                WarmUp();
                if (_output is null)
                {
                    if (OperatingSystem.IsWindows()) _output = new WaveOutOutput();
                    else if (OperatingSystem.IsLinux()) _output = new PulseOutput();
                }
                if (_output is not null) Sounds.Backend = Play;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("sound", $"sound kit unavailable: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Pre-renders every cue so the first key press is not the one that pays for the synthesis.</summary>
    public static void WarmUp()
    {
        if (_voices is not null) return;
        var all = Enum.GetValues<Sfx>();
        var voices = new float[all.Max(s => (int)s) + 1][];
        foreach (var s in all) voices[(int)s] = SoundSynth.RenderForPlayback(s.ToString());
        _voices = voices;
    }

    /// <summary>Queues one click. Returns immediately.</summary>
    public static void Play(Sfx sfx)
    {
        var voices = _voices;
        var output = _output;
        if (voices is null || output is null) return;
        var i = (int)sfx;
        if ((uint)i >= (uint)voices.Length) return;
        output.Play(new Pending(sfx, voices[i], Stopwatch.GetTimestamp()));
    }

    private static void Trace(in Pending p, long writeStamp, bool cold, int rc)
    {
        var handler = Traced;
        if (handler is null) return;
        var ms = (writeStamp - p.Stamp) * 1000.0 / Stopwatch.Frequency;
        try { handler(new SoundTrace(p.Sfx, ms, cold, rc)); } catch { }
    }

    private readonly record struct Pending(Sfx Sfx, float[] Samples, long Stamp);

    private interface IOutput { void Play(Pending p); }

    // -------------------------------------------------------------------------
    // Linux: libpulse-simple
    // -------------------------------------------------------------------------

    /// <summary>
    /// One playback thread owns the stream: it mixes every active click into
    /// 10 ms chunks and writes them. pa_simple_write blocks only that thread,
    /// paced by a ~30 ms server buffer; a click arriving mid-write lands in the
    /// next chunk. The stream is opened on demand and freed (by this thread,
    /// never under a write) after <see cref="IdleClose"/> of silence.
    /// </summary>
    [SupportedOSPlatform("linux")]
    private sealed unsafe class PulseOutput : IOutput
    {
        private const int Chunk = SoundSynth.SampleRate / 100; // 10 ms
        private const int ChunkBytes = Chunk * sizeof(float);
        private const int PA_STREAM_PLAYBACK = 1;
        private const int PA_SAMPLE_FLOAT32LE = 5;

        [StructLayout(LayoutKind.Sequential)]
        private struct SampleSpec { public int Format; public uint Rate; public byte Channels; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BufferAttr { public uint MaxLength, TLength, PreBuf, MinReq, FragSize; }

        [DllImport("libpulse-simple.so.0")]
        private static extern IntPtr pa_simple_new(string? server, string name, int dir, string? dev,
            string streamName, SampleSpec* ss, IntPtr map, BufferAttr* attr, int* error);
        [DllImport("libpulse-simple.so.0")]
        private static extern int pa_simple_write(IntPtr s, void* data, nuint bytes, int* error);
        [DllImport("libpulse-simple.so.0")]
        private static extern void pa_simple_free(IntPtr s);
        [DllImport("libpulse.so.0")]
        private static extern IntPtr pa_strerror(int error);

        private readonly ConcurrentQueue<Pending> _queue = new();
        private readonly AutoResetEvent _wake = new(false);
        private volatile bool _dead;            // library missing: stop trying for good
        private long _retryAfter;               // server refused: back off until this timestamp
        private bool _warned;

        public PulseOutput()
        {
            new Thread(Run) { Name = "UFlow.SoundKit", IsBackground = true }.Start();
        }

        public void Play(Pending p)
        {
            if (_dead || Stopwatch.GetTimestamp() < Volatile.Read(ref _retryAfter)) return;
            _queue.Enqueue(p);
            _wake.Set();
        }

        private sealed class Active
        {
            public Pending P;
            public int Pos;
            public bool Traced;
        }

        private void Run()
        {
            var active = new List<Active>();
            var mix = new float[Chunk];
            var stream = IntPtr.Zero;
            while (!_dead)
            {
                if (active.Count == 0 && _queue.IsEmpty)
                {
                    // Nothing to play: sleep until a click, or close the idle stream.
                    if (!_wake.WaitOne(stream != IntPtr.Zero ? IdleClose : Timeout.InfiniteTimeSpan))
                    {
                        Close(ref stream);
                        continue;
                    }
                }
                while (_queue.TryDequeue(out var p)) active.Add(new Active { P = p });
                if (active.Count == 0) continue;

                var cold = false;
                if (stream == IntPtr.Zero)
                {
                    stream = Open();
                    cold = true;
                    if (stream == IntPtr.Zero) { active.Clear(); continue; }
                }

                Array.Clear(mix);
                foreach (var a in active)
                {
                    var src = a.P.Samples;
                    var n = Math.Min(Chunk, src.Length - a.Pos);
                    for (var i = 0; i < n; i++) mix[i] += src[a.Pos + i];
                    a.Pos += n;
                }
                for (var i = 0; i < mix.Length; i++) mix[i] = Math.Clamp(mix[i], -1f, 1f);

                var stamp = Stopwatch.GetTimestamp();
                int err = 0, rc;
                fixed (float* m = mix) rc = pa_simple_write(stream, m, ChunkBytes, &err);
                foreach (var a in active)
                    if (!a.Traced) { a.Traced = true; Trace(a.P, stamp, cold, rc); }
                active.RemoveAll(a => a.Pos >= a.P.Samples.Length);

                if (rc < 0)
                {
                    Log.Warn("sound", $"pa_simple_write failed: {Why(err)}; reopening on the next click");
                    Close(ref stream);
                    active.Clear();
                }
            }
        }

        private IntPtr Open()
        {
            var ss = new SampleSpec { Format = PA_SAMPLE_FLOAT32LE, Rate = SoundSynth.SampleRate, Channels = 1 };
            // ~30 ms queued at most: low latency for the next click. prebuf of
            // one chunk: after the idle underrun, playback restarts on the very
            // first write instead of waiting for a full buffer (the default
            // prebuf would swallow a 32 ms click entirely).
            var attr = new BufferAttr
            {
                MaxLength = uint.MaxValue, TLength = ChunkBytes * 3, PreBuf = ChunkBytes,
                MinReq = ChunkBytes, FragSize = uint.MaxValue,
            };
            int err = 0;
            IntPtr s;
            try
            {
                s = pa_simple_new(null, "UFlow", PA_STREAM_PLAYBACK, null, "Key clicks", &ss, IntPtr.Zero, &attr, &err);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _dead = true;
                Log.Warn("sound", "libpulse-simple not found; key clicks are off");
                return IntPtr.Zero;
            }
            if (s == IntPtr.Zero)
            {
                // No server right now (headless session, PipeWire restarting): drop
                // clicks for a while rather than retry on every key press.
                Volatile.Write(ref _retryAfter, Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency);
                if (!_warned) { _warned = true; Log.Warn("sound", $"pa_simple_new failed: {Why(err)}; key clicks paused"); }
                return IntPtr.Zero;
            }
            return s;
        }

        private static void Close(ref IntPtr stream)
        {
            if (stream == IntPtr.Zero) return;
            pa_simple_free(stream);
            stream = IntPtr.Zero;
        }

        private static string Why(int err)
        {
            try { return Marshal.PtrToStringAnsi(pa_strerror(err)) ?? $"error {err}"; }
            catch { return $"error {err}"; }
        }
    }

    // -------------------------------------------------------------------------
    // Windows: NAudio
    // -------------------------------------------------------------------------

    /// <summary>
    /// A MixingSampleProvider is the bus; each click is one input that removes
    /// itself when done. The device is opened off the caller thread on the
    /// first click and disposed by an idle timer after <see cref="IdleClose"/>.
    /// Inputs added while the device is closed simply wait in the mixer.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private sealed class WaveOutOutput : IOutput
    {
        private readonly object _lock = new();
        private readonly MixingSampleProvider _mixer =
            new(WaveFormat.CreateIeeeFloatWaveFormat(SoundSynth.SampleRate, 1)) { ReadFully = true };
        private readonly Timer _idle;
        private WaveOutEvent? _out;
        private bool _opening;
        private long _lastPlay;
        private long _retryAfter; // no device: drop clicks until this timestamp
        private bool _warned;

        public WaveOutOutput()
        {
            _idle = new Timer(_ => CloseIfIdle(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        }

        public void Play(Pending p)
        {
            bool cold;
            lock (_lock)
            {
                if (Stopwatch.GetTimestamp() < _retryAfter) return;
                _lastPlay = Stopwatch.GetTimestamp();
                cold = _out is null;
                if (cold && !_opening)
                {
                    _opening = true;
                    ThreadPool.UnsafeQueueUserWorkItem(_ => Open(), null);
                }
            }
            _mixer.AddMixerInput(new Clip(p, _mixer.WaveFormat, cold));
        }

        private void Open()
        {
            WaveOutEvent? o = null;
            try
            {
                o = new WaveOutEvent { DesiredLatency = 50, NumberOfBuffers = 2 };
                o.Init(_mixer);
                o.Play();
                lock (_lock) { _out = o; _opening = false; }
            }
            catch (Exception ex)
            {
                try { o?.Dispose(); } catch { }
                bool warn;
                lock (_lock)
                {
                    _opening = false;
                    // Back off rather than retry (and log) on every key press.
                    _retryAfter = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
                    warn = !_warned;
                    _warned = true;
                }
                if (warn) Log.Warn("sound", $"no audio output: {ex.GetType().Name}: {ex.Message}; key clicks paused");
                // Don't let clicks pile up in a mixer nobody reads.
                _mixer.RemoveAllMixerInputs();
            }
        }

        private void CloseIfIdle()
        {
            WaveOutEvent? toClose = null;
            lock (_lock)
            {
                var idle = (Stopwatch.GetTimestamp() - _lastPlay) / (double)Stopwatch.Frequency;
                if (_out is not null && idle > IdleClose.TotalSeconds && !_mixer.MixerInputs.Any())
                {
                    toClose = _out;
                    _out = null;
                }
            }
            if (toClose is null) return;
            try { toClose.Stop(); toClose.Dispose(); } catch { }
        }

        /// <summary>One click as a sample source; reports its latency on the first read.</summary>
        private sealed class Clip : ISampleProvider
        {
            private readonly Pending _p;
            private readonly bool _cold;
            private int _pos;
            private bool _traced;

            public Clip(Pending p, WaveFormat format, bool cold) { _p = p; WaveFormat = format; _cold = cold; }
            public WaveFormat WaveFormat { get; }

            public int Read(float[] buffer, int offset, int count)
            {
                if (!_traced) { _traced = true; Trace(_p, Stopwatch.GetTimestamp(), _cold, 0); }
                var n = Math.Min(count, _p.Samples.Length - _pos);
                Array.Copy(_p.Samples, _pos, buffer, offset, n);
                _pos += n;
                return n;
            }
        }
    }
}
