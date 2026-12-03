using System.Diagnostics;
using UFlow.Core;

namespace UFlow.Core.Audio;

/// <summary>
/// Turns a voice note or audio file into 16 kHz mono float.
///  - WAV: read directly.
///  - Windows: Media Foundation (mp3, m4a/aac, wma, and Opus where the Web
///    Media Extensions are installed), then ffmpeg if it's on PATH.
///  - Linux: ffmpeg if present, else GStreamer, which every GNOME/KDE
///    desktop ships with its Opus/MP3/AAC decoders.
/// </summary>
public static class AudioFileDecoder
{
    /// <summary>What WhatsApp, Telegram, voice recorders and phones save.</summary>
    public static readonly string[] Extensions =
    {
        "opus", "ogg", "oga", "m4a", "mp3", "wav", "aac", "flac", "mp4", "3gp", "amr", "webm", "wma", "aif", "aiff",
    };

    public static bool IsAudioFile(string path) =>
        Extensions.Contains(Path.GetExtension(path).TrimStart('.').ToLowerInvariant());

    public static async Task<float[]> DecodeAsync(string path, CancellationToken ct)
    {
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            try { return Wav16k.Read(path); }
            catch (InvalidDataException) { /* compressed WAV: fall through */ }
        }

        if (OperatingSystem.IsWindows())
        {
            try { return DecodeMediaFoundation(path); }
            catch (Exception ex) { Log.Info("voicenote", $"media foundation couldn't: {ex.GetType().Name}"); }
        }

        if (await RunDecoderAsync("ffmpeg", new[]
            { "-nostdin", "-v", "error", "-i", path, "-f", "f32le", "-ac", "1", "-ar", "16000", "-" }, ct) is { } a)
            return a;

        if (!OperatingSystem.IsWindows() && await RunDecoderAsync("gst-launch-1.0", new[]
            {
                "-q", "filesrc", $"location={path}", "!", "decodebin", "!", "audioconvert", "!", "audioresample", "!",
                "audio/x-raw,format=F32LE,channels=1,rate=16000", "!", "fdsink", "fd=1",
            }, ct) is { } b)
            return b;

        throw new NotSupportedException(OperatingSystem.IsWindows()
            ? "This audio format needs ffmpeg on Windows. WAV, MP3 and M4A always work."
            : "No audio decoder found. Install ffmpeg or GStreamer's good plugins.");
    }

    private static float[] DecodeMediaFoundation(string path)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var reader = new NAudio.Wave.MediaFoundationReader(path);
        var sp = NAudio.Wave.WaveExtensionMethods.ToSampleProvider(reader);
        if (sp.WaveFormat.Channels > 1) sp = new NAudio.Wave.SampleProviders.StereoToMonoSampleProvider(sp);
        var resampled = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(sp, 16000);
        var all = new List<float>();
        var buf = new float[16000];
        int n;
        while ((n = resampled.Read(buf, 0, buf.Length)) > 0) all.AddRange(buf.AsSpan(0, n).ToArray());
        return all.ToArray();
    }

    private static async Task<float[]?> RunDecoderAsync(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch { return null; } // not installed
        using (p)
        {
            using var ms = new MemoryStream();
            var errTask = p.StandardError.ReadToEndAsync(ct);
            await p.StandardOutput.BaseStream.CopyToAsync(ms, ct);
            await p.WaitForExitAsync(ct);
            if (p.ExitCode != 0 || ms.Length < 4)
            {
                Log.Info("voicenote", $"{exe} failed (exit {p.ExitCode})");
                return null;
            }
            var bytes = ms.GetBuffer();
            var samples = new float[ms.Length / 4];
            Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
            return samples;
        }
    }
}

/// <summary>PCM16 WAV → 16 kHz mono float (downmix + linear resample).</summary>
public static class Wav16k
{
    public static float[] Read(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (new string(r.ReadChars(4)) != "RIFF") throw new InvalidDataException("not a WAV file");
        r.ReadInt32();
        if (new string(r.ReadChars(4)) != "WAVE") throw new InvalidDataException("not a WAV file");
        int channels = 1, rate = 16000;
        while (r.BaseStream.Position + 8 <= r.BaseStream.Length)
        {
            var id = new string(r.ReadChars(4));
            var size = r.ReadInt32();
            if (id == "fmt ")
            {
                var fmt = r.ReadInt16(); channels = r.ReadInt16(); rate = r.ReadInt32();
                r.ReadInt32(); r.ReadInt16(); var bits = r.ReadInt16();
                if (fmt != 1 || bits != 16) throw new InvalidDataException("only 16-bit PCM WAV is read directly");
                r.BaseStream.Seek(size - 16, SeekOrigin.Current);
            }
            else if (id == "data")
            {
                var frames = Math.Min(size, (int)(r.BaseStream.Length - r.BaseStream.Position)) / (2 * channels);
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
