using UFlow.Core;
using UFlow.Core.Speech;
using UFlow.Platform;

namespace UFlow;

/// <summary>
/// Test switches, like the Mac's `--transcribe`: run audio through the same
/// engine and dictionary pass as a live dictation, from a terminal.
///   UFlow --transcribe file.wav …   (16-bit PCM WAV, any rate, mono or stereo)
///   UFlow --record-test 5            (5 s from the real microphone)
/// The words are printed, because the person running this asked for them.
/// </summary>
internal static class DevCommands
{
    public static async Task<int> TranscribeAsync(IEnumerable<string> files)
    {
        var (engine, dict) = await ReadyAsync();
        foreach (var f in files)
        {
            var samples = Wav.Read16kMono(f);
            await Decode(engine, dict, samples, Path.GetFileName(f));
        }
        return 0;
    }

    public static async Task<int> RecordTestAsync(double seconds)
    {
        var (engine, dict) = await ReadyAsync();
        using var mic = PlatformServices.CreateAudioCapture();
        var peak = 0f;
        mic.LevelChanged += l => peak = Math.Max(peak, l);
        var t0 = DateTime.UtcNow;
        mic.Start();
        Console.WriteLine($"mic open in {(DateTime.UtcNow - t0).TotalMilliseconds:F0} ms. Talk for {seconds:F0} s…");
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        var samples = mic.Stop();
        Console.WriteLine($"captured {samples.Length / 16000.0:F1} s, peak level {peak:F2}");
        await Decode(engine, dict, samples, "mic");
        return 0;
    }

    private static async Task<(ParakeetEngine, DictionaryService)> ReadyAsync()
    {
        var paths = AppPaths.CreateDefault();
        paths.EnsureDirectories();
        var engine = new ParakeetEngine(paths.ParakeetDir);
        if (!engine.ModelOnDisk())
        {
            Console.WriteLine($"downloading the speech model (~{ModelManifest.TotalBytes / 1_000_000} MB)…");
            var dl = new FirstRunModelDownloader(paths.ParakeetDir);
            var last = -1;
            dl.Progress += p => { if (p.Percent / 10 != last) { last = p.Percent / 10; Console.WriteLine($"  {p.Percent}%"); } };
            await dl.EnsureModelAsync(CancellationToken.None);
        }
        var t0 = DateTime.UtcNow;
        await engine.EnsureReadyAsync(CancellationToken.None);
        Console.WriteLine($"model loaded in {(DateTime.UtcNow - t0).TotalSeconds:F1} s");
        return (engine, new DictionaryService(paths.DictionaryFile));
    }

    private static async Task Decode(ParakeetEngine engine, DictionaryService dict, float[] samples, string label)
    {
        var t0 = DateTime.UtcNow;
        var text = await engine.DecodeAsync(samples, CancellationToken.None);
        var ms = (DateTime.UtcNow - t0).TotalMilliseconds;
        var (corrected, fixes) = dict.Correct(text ?? "");
        Console.WriteLine($"[{label}] {samples.Length / 16000.0:F1} s audio → {ms:F0} ms decode");
        Console.WriteLine($"  {corrected}");
        foreach (var c in fixes) Console.WriteLine($"  corrected: {c}");
    }
}

/// <summary>Minimal PCM16 WAV reader, downmixed and linearly resampled to 16 kHz.</summary>
internal static class Wav
{
    public static float[] Read16kMono(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("not a WAV file");
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") throw new InvalidDataException("not a WAV file");
        int channels = 1, rate = 16000, bits = 16;
        while (r.BaseStream.Position < r.BaseStream.Length)
        {
            var id = new string(r.ReadChars(4));
            var size = r.ReadInt32();
            if (id == "fmt ")
            {
                var fmt = r.ReadInt16(); channels = r.ReadInt16(); rate = r.ReadInt32();
                r.ReadInt32(); r.ReadInt16(); bits = r.ReadInt16();
                if (fmt != 1 || bits != 16) throw new InvalidDataException("only 16-bit PCM WAV");
                r.BaseStream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                var frames = size / (2 * channels);
                var mono = new float[frames];
                for (var i = 0; i < frames; i++)
                {
                    float sum = 0;
                    for (var c = 0; c < channels; c++) sum += r.ReadInt16() / 32768f;
                    mono[i] = sum / channels;
                }
                if (rate == 16000) return mono;
                var outLen = (int)((long)frames * 16000 / rate);
                var res = new float[outLen];
                for (var i = 0; i < outLen; i++)
                {
                    var src = i * (double)rate / 16000;
                    var j = (int)src; var f = (float)(src - j);
                    res[i] = j + 1 < frames ? mono[j] * (1 - f) + mono[j + 1] * f : mono[Math.Min(j, frames - 1)];
                }
                return res;
            }
            else r.BaseStream.Seek(size, SeekOrigin.Current);
        }
        throw new InvalidDataException("WAV has no data chunk");
    }
}
