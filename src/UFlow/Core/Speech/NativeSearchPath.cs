using System.Runtime.InteropServices;
using System.Text;
using UFlow.Core;
using UFlow.Win32;

namespace UFlow.Core.Speech;

/// <summary>
/// Makes the single-file bundle's extracted native DLLs resolvable by the
/// Windows loader.
///
/// The problem this exists for: `sherpa-onnx-c-api.dll` imports
/// `onnxruntime.dll` in its PE import table. In a self-contained single-file
/// publish both are extracted to %TEMP%\.net\UFlow\&lt;bundle-id&gt;\, and .NET can
/// load either one directly by name — but when the OS loader resolves
/// sherpa-onnx-c-api.dll's *own* imports, it uses the standard Windows DLL
/// search order, which does not include that extraction directory. The result
/// is a DllNotFoundException on a file that demonstrably exists, intact, right
/// beside the dependency it needs (verified on CI: both present, correct byte
/// counts, onnxruntime.dll loading fine on its own).
///
/// An already-loaded module satisfies an import by its name, whatever folder
/// it came from, so whichever onnxruntime.dll is loaded first is the one
/// sherpa-onnx binds to. This loads ours (from the extraction directory)
/// first, then also adds that directory to the search path.
/// </summary>
internal static class NativeSearchPath
{
    private static bool _done;

    public static void EnsureExtractedNativesResolvable()
    {
        if (_done || !OperatingSystem.IsWindows()) return;
        _done = true; // one shot: failure here is not worth retrying per session

        try
        {
            // Resolve the directory from a DLL .NET can already find, rather
            // than reconstructing the bundle path (which depends on TEMP,
            // DOTNET_BUNDLE_EXTRACT_BASE_DIR and a hashed bundle id).
            //
            // Assembly-scoped, like [DllImport]: it looks in the extraction
            // directory first. A bare-name TryLoad is a plain LoadLibrary that
            // never looks there, and System32 can hold an unrelated
            // onnxruntime.dll (some drivers, e.g. ELAN fingerprint ones, put
            // one there; PATH can hold others). Loading that one made it
            // the resident "onnxruntime.dll", and sherpa-onnx-c-api.dll's
            // import then bound to the wrong runtime. Loading ours first makes
            // the import bind to it.
            if (!NativeLibrary.TryLoad("onnxruntime.dll", typeof(NativeSearchPath).Assembly, null, out var handle))
            {
                Log.Warn("engine", "onnxruntime.dll not loadable; native search path unchanged");
                return;
            }

            var path = GetModuleFileName(handle);
            if (string.IsNullOrEmpty(path))
            {
                Log.Warn("engine", "could not resolve onnxruntime.dll path");
                return;
            }

            var dir = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(dir)) return;

            // AddDllDirectory requires LOAD_LIBRARY_SEARCH_* semantics, which
            // .NET's default resolver already uses for its own loads.
            if (NativeMethods.AddDllDirectory(dir) == IntPtr.Zero)
                Log.Warn("engine", $"AddDllDirectory failed ({Marshal.GetLastWin32Error()})");
            else
                Log.Info("engine", "native search path extended to bundle extraction dir");
        }
        catch (Exception ex)
        {
            // Never block startup on this: if it didn't help, the recognizer's
            // own load will fail right after with the real reason.
            Log.Warn("engine", $"native search path setup failed: {ex.GetType().Name}");
        }
    }

    /// <summary>Where a loaded native module actually came from on disk.
    /// A bare-name load can be satisfied by any same-named DLL on the search
    /// path, so "it loaded" is only meaningful alongside this.</summary>
    public static string? PathOf(IntPtr module) =>
        OperatingSystem.IsWindows() ? GetModuleFileName(module) : null;

    private static string? GetModuleFileName(IntPtr module)
    {
        var buffer = new StringBuilder(520);
        var len = NativeMethods.GetModuleFileNameW(module, buffer, buffer.Capacity);
        return len > 0 ? buffer.ToString() : null;
    }
}
