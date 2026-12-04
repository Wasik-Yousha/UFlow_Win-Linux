using LLama.Native;
using UFlow.Core.Cleanup;
using UFlow.Core.Speech;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace UFlow;

/// <summary>
/// `--self-check` lines (Windows and Linux) for the two native runtimes the
/// speech checks don't cover: llama.cpp (clean-up) and whisper.cpp (Bangla).
/// Each is loaded the way the app loads it, which in a single-file build
/// means from the bundle's extraction directory, and one call goes through
/// its library's own P/Invokes so the import resolution is exercised too.
/// </summary>
internal static class NativeRuntimeChecks
{
    public static void Run(Action<string> pass, Action<string> fail)
    {
        try
        {
            if (LlamaRuntime.EnsureLoaded(out var problem))
            {
                _ = NativeApi.llama_max_devices();
                pass($"llama.cpp loads ({LlamaRuntime.Variant}) from {LlamaRuntime.Directory}");
            }
            else fail($"llama.cpp did not load: {problem}");
        }
        catch (Exception ex) { fail($"llama.cpp did not load: {ex.GetType().Name}: {ex.Message}"); }

        try
        {
            WhisperNatives.Configure();
            var info = WhisperFactory.GetRuntimeInfo();
            // "from" is the root Whisper.net searches (runtimes/<rid>/ under it).
            var from = RuntimeOptions.LibraryPath is { } p ? Path.GetDirectoryName(p) : "(default search)";
            if (string.IsNullOrWhiteSpace(info) || RuntimeOptions.LoadedLibrary is null)
                fail($"whisper.cpp did not load (searched {from})");
            else
                pass($"whisper.cpp loads ({RuntimeOptions.LoadedLibrary}) from {from}");
        }
        catch (Exception ex) { fail($"whisper.cpp did not load: {ex.GetType().Name}: {ex.Message}"); }
    }
}
