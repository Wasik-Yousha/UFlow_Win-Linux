namespace UFlow.Core.Bangla;

/// <summary>One downloadable Whisper model (ggml), pinned by size and SHA-256.</summary>
/// <param name="BeamSize">The Mac's measured choice: the fastest beam with no
/// accuracy loss for this model (1 = greedy).</param>
public sealed record WhisperModelInfo(
    WhisperModelKind Kind,
    string FileName,
    string Url,
    string Sha256,
    long Bytes,
    int BeamSize,
    string Credit)
{
    public string SizeLabel => $"{Bytes / 1_000_000} MB";
}

/// <summary>
/// The Mac's two Whisper models (WhisperEngine.swift), same URLs and
/// checksums. Bangla mode on macOS 15+ moved to Indic-Transcribe-Flex
/// (CoreML only); this port keeps the Mac's macOS 14 path, Whisper, for it.
/// </summary>
public static class WhisperModels
{
    /// <summary>Bengali.AI 2023 winner (whisper-medium), q6_k. FLEURS 7.4% WER
    /// on the Mac's benchmark. Greedy matched beam 5 there at half the time.</summary>
    public static readonly WhisperModelInfo Bangla = new(
        WhisperModelKind.Bangla,
        "ggml-bengali-whisper-medium-q6_k.bin",
        "https://huggingface.co/SayedShaun/bengali-whisper-medium-ggml/resolve/main/ggml-model-q6_k.bin",
        "608e8eafd47c523b4a535c6c4ac3bc1c7a8441aedad37a3460be850d26919b13",
        639_896_719,
        BeamSize: 1,
        Credit: "Bengali.AI 2023 winning model (whisper-medium, Apache-2.0)");

    /// <summary>kayees/whisper-medium-bn-en-cs (Apache-2.0), converted to ggml and
    /// quantized to q5_0 for UFlow. Code-mixed 35% WER (MUCS 2021); beam 3 was
    /// as accurate as beam 5 with retries.</summary>
    public static readonly WhisperModelInfo CodeSwitch = new(
        WhisperModelKind.CodeSwitch,
        "ggml-whisper-medium-bn-en-cs-q5_0.bin",
        "https://github.com/Wasik-Yousha/UFlow/releases/download/models-v1/ggml-whisper-medium-bn-en-cs-q5_0.bin",
        "f559b0c997621a6212532525d90994bce82d5dba69c447df4a72bdd8961563b5",
        539_257_671,
        BeamSize: 3,
        Credit: "kayees/whisper-medium-bn-en-cs, the Bengali-English code-switch fine-tune (Apache-2.0)");

    public static WhisperModelInfo For(WhisperModelKind kind) => kind == WhisperModelKind.Bangla ? Bangla : CodeSwitch;

    /// <summary>Settings' credit line (the Mac's README wording).</summary>
    public const string Attribution =
        "Bangla runs on whisper.cpp with the Bengali.AI 2023 winning model and its Bengali-English code-switch fine-tune (both Apache-2.0).";

    /// <summary>The longest stretch one decode gets: the fine-tunes were trained
    /// on short clips and loop past ~30 s (the Mac's <c>WhisperChunker.maxPiece</c>).</summary>
    public static readonly TimeSpan MaxPiece = TimeSpan.FromSeconds(25);

    /// <summary>Long Bangla dictations: audio before a cut is considered (Mac: 10 s).</summary>
    public static readonly TimeSpan MinChunk = TimeSpan.FromSeconds(10);

    /// <summary>Quiet this long, between words, is where a cut goes (Mac: 0.4 s).</summary>
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(400);
}
