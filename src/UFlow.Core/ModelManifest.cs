namespace UFlow.Core;

/// <summary>One ONNX artifact of the speech model.</summary>
public sealed record ModelFile(string FileName, long ExpectedBytes)
{
    public string Url => $"{ModelManifest.RepoBaseUrl}{FileName}";
}

/// <summary>
/// The exact Parakeet TDT 0.6B v2 int8 export consumed by sherpa-onnx
/// (NeMo transducer: encoder + decoder + joiner + tokens).
///
/// Byte counts are the Content-Length values returned by the Hugging Face
/// mirror at build time; the downloader treats them as sanity floors (>=99%),
/// not strict pins, in case upstream re-uploads.
/// </summary>
public static class ModelManifest
{
    public const string RepoBaseUrl =
        "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/resolve/main/";

    public static readonly ModelFile[] Files =
    {
        new("encoder.int8.onnx", 652_184_296),
        new("decoder.int8.onnx",   7_257_753),
        new("joiner.int8.onnx",    1_739_080),
        new("tokens.txt",              9_384),
    };

    public const string EncoderFileName = "encoder.int8.onnx";
    public const string DecoderFileName = "decoder.int8.onnx";
    public const string JoinerFileName = "joiner.int8.onnx";
    public const string TokensFileName = "tokens.txt";

    public static long TotalBytes => Files.Sum(f => f.ExpectedBytes);

    /// <summary>True when every artifact is present and plausibly complete.</summary>
    public static bool IsComplete(string modelDir) =>
        Files.All(f => IsFileOk(modelDir, f));

    public static bool IsFileOk(string modelDir, ModelFile f)
    {
        try
        {
            var path = Path.Combine(modelDir, f.FileName);
            if (!File.Exists(path)) return false;
            return new FileInfo(path).Length >= f.ExpectedBytes * 0.99;
        }
        catch
        {
            return false;
        }
    }

    public static string PathFor(string modelDir, string fileName) =>
        Path.Combine(modelDir, fileName);
}
