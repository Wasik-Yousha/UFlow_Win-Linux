namespace UFlow.Core;

/// <summary>
/// "Keep recordings on this computer" (off by default, as on the Mac): each
/// dictation's audio as a 16 kHz mono 16-bit WAV in a <c>recordings</c> folder
/// next to the history, named in the history entry. The oldest files beyond
/// <see cref="Limit"/> are deleted, and deleting an entry deletes its file.
/// </summary>
public sealed class Recordings
{
    public const int Limit = 300;

    public Recordings(string directory) => Directory = directory;

    public string Directory { get; }

    /// <summary>Writes the samples and returns the file name, null on failure.</summary>
    public string? Save(ReadOnlySpan<float> samples, DateTimeOffset at)
    {
        if (samples.IsEmpty) return null;
        var name = $"{at.ToUniversalTime():yyyyMMdd-HHmmss-fff}.wav";
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var path = Path.Combine(Directory, name);
            File.WriteAllBytes(path + ".tmp", Wav(samples));
            File.Move(path + ".tmp", path, overwrite: true);
            Prune();
            return name;
        }
        catch (Exception ex)
        {
            Log.Warn("recordings", $"could not save: {ex.GetType().Name}");
            return null;
        }
    }

    public string? PathOf(string? name) =>
        string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains('\\') ? null : Path.Combine(Directory, name);

    public void Delete(string? name)
    {
        if (PathOf(name) is { } p) try { File.Delete(p); } catch { }
    }

    public int Count
    {
        get
        {
            try { return System.IO.Directory.Exists(Directory) ? System.IO.Directory.GetFiles(Directory, "*.wav").Length : 0; }
            catch { return 0; }
        }
    }

    public void DeleteAll()
    {
        try { if (System.IO.Directory.Exists(Directory)) System.IO.Directory.Delete(Directory, recursive: true); } catch { }
    }

    private void Prune()
    {
        var files = new DirectoryInfo(Directory).GetFiles("*.wav");
        if (files.Length <= Limit) return;
        foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc).Take(files.Length - Limit))
            try { f.Delete(); } catch { }
    }

    /// <summary>16-bit PCM WAV, mono.</summary>
    public static byte[] Wav(ReadOnlySpan<float> samples, int sampleRate = 16_000)
    {
        var data = samples.Length * 2;
        var bytes = new byte[44 + data];
        var w = new BinaryWriter(new MemoryStream(bytes));
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(sampleRate); w.Write(sampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        foreach (var s in samples)
            w.Write((short)Math.Round(Math.Clamp(s, -1f, 1f) * short.MaxValue));
        return bytes;
    }
}
