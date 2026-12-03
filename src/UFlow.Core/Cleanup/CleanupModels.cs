namespace UFlow.Core.Cleanup;

/// <summary>
/// One clean-up model as the Mac app ships it (LocalLLM.swift,
/// <c>CleanupModel</c>): Google's chat-tuned Gemma 4, quantized Q4_0 by
/// ggml-org, pinned by SHA-256 (Hugging Face's LFS hash). Recorded here for
/// the runtime that is still to be written; nothing in UFlow.Core downloads
/// or loads a model.
/// </summary>
/// <param name="Id">The Mac's raw value ("e2b", "e4b", "e12b"), also the Settings key.</param>
/// <param name="Bytes">Exact file size; the Mac treats a file of exactly this size as installed.</param>
public sealed record CleanupModelInfo(
    string Id, string DisplayName, string Tradeoff, string File, string Repository, long Bytes, string Sha256)
{
    /// <summary>Download URL (Hugging Face, ggml-org).</summary>
    public string Url => $"https://huggingface.co/ggml-org/{Repository}/resolve/main/{File}";
}

/// <summary>
/// The Mac's model choices and the rule that picks one by memory.
/// </summary>
public static class CleanupModels
{
    public static readonly CleanupModelInfo E2B = new(
        "e2b", "Gemma 4 E2B", "fast, light on memory", "gemma-4-E2B-it-Q4_0.gguf", "gemma-4-E2B-it-GGUF",
        2_841_481_184, "8e30dff3ac4c8434c49a7036fa15564bdbb6044e42bf04550bf1a096ad7e6a52");

    public static readonly CleanupModelInfo E4B = new(
        "e4b", "Gemma 4 E4B", "fast, best for English", "gemma-4-E4B-it-Q4_0.gguf", "gemma-4-E4B-it-GGUF",
        4_590_807_392, "a555b900214b477d8880e7832e0b8925e139b0159640036b09fe472b6f2097f2");

    public static readonly CleanupModelInfo E12B = new(
        "e12b", "Gemma 4 12B", "best for Bangla, slower", "gemma-4-12B-it-Q4_0.gguf", "gemma-4-12B-it-GGUF",
        7_219_673_216, "3712b9bd32cae83a22f67ee7a4466d8d7a4f21646ac8a07d19bf9418e8767a70");

    /// <summary>All models, smallest first.</summary>
    public static IReadOnlyList<CleanupModelInfo> All { get; } = new[] { E2B, E4B, E12B };

    /// <summary>
    /// The models offered for this much physical memory, default first
    /// (<c>CleanupModel.choicesForThisMac</c>, compared in GiB): under 16 GiB
    /// E2B only; 16 up to 18 GiB E4B only; 18 GiB and up E4B (default) or 12B.
    /// 12B cleans Bangla best (35/36 vs 32/36 on the Mac) but takes about twice
    /// as long per word and lays out English lists less often, so E4B stays the
    /// default. Note: the Mac sized these tiers for unified memory alongside
    /// Whisper; a Windows/Linux runtime may want to count VRAM separately.
    /// </summary>
    public static IReadOnlyList<CleanupModelInfo> ChoicesForMemory(ulong physicalMemoryBytes)
    {
        double gib = physicalMemoryBytes / 1_073_741_824.0;
        if (gib < 16) return new[] { E2B };
        if (gib < 18) return new[] { E4B };
        return new[] { E4B, E12B };
    }

    /// <summary>
    /// The model clean-up actually runs on (<c>CleanupController.refresh</c>):
    /// the chosen one when installed, otherwise the largest smaller one already
    /// installed, never one above the chosen model. Null when none is installed.
    /// </summary>
    public static CleanupModelInfo? ActiveModel(CleanupModelInfo chosen, Func<CleanupModelInfo, bool> isInstalled) =>
        All.Where(m => m.Bytes <= chosen.Bytes && isInstalled(m)).MaxBy(m => m.Bytes);

    /// <summary>Find a model by its <see cref="CleanupModelInfo.Id"/> (e.g. a stored setting).</summary>
    public static CleanupModelInfo? ById(string? id) => All.FirstOrDefault(m => m.Id == id);
}

/// <summary>
/// How the Mac runs the model (LocalLLM.swift), for the runtime still to be
/// written. The pipeline itself only uses <see cref="MinimumLayoutTimeLeft"/>.
/// </summary>
public static class CleanupRuntimeDefaults
{
    /// <summary>Greedy decoding: temperature 0, no thinking (Gemma's thought channel off).</summary>
    public const double Temperature = 0;

    /// <summary>Context window: system prompt + few-shot examples + dictation + rewrite.
    /// A prompt that does not fit is refused (no answer), never truncated.</summary>
    public const int ContextSize = 2048;

    /// <summary>Reply cap: 1.5 × the tokens of the (trimmed) user text + 16. A reply that
    /// hits the cap without ending is not a usable rewrite: return null.</summary>
    public static int MaxTokens(int userTokens) => userTokens * 3 / 2 + 16;

    /// <summary>Pass 2 (layout) runs only if more than this is left of the budget.</summary>
    public static readonly TimeSpan MinimumLayoutTimeLeft = TimeSpan.FromMilliseconds(200);

    /// <summary>Unload the model after this long idle: 60 s on machines under 15 GiB, else 3 min.</summary>
    public static TimeSpan IdleUnloadDelay(ulong physicalMemoryBytes) =>
        physicalMemoryBytes < 15UL * 1_073_741_824 ? TimeSpan.FromSeconds(60) : TimeSpan.FromMinutes(3);

    /// <summary>After critical memory pressure, clean-up is skipped (raw text typed) for this long.
    /// The Mac also skips when the machine is hot or in Low Power Mode.</summary>
    public static readonly TimeSpan PressureCooldown = TimeSpan.FromSeconds(60);
}
