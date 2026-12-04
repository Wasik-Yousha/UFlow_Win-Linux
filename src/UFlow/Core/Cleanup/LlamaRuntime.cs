using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using LLama.Native;

namespace UFlow.Core.Cleanup;

/// <summary>
/// Finds and loads llama.cpp (LLamaSharp.Backend.Cpu's build) once per process.
///
/// LLamaSharp's own loader, which picks an AVX variant, exists only in its
/// net10 build; a net8 app gets the netstandard2.0 build, which just
/// DllImports "llama" by name. So this picks the variant itself and answers
/// LLamaSharp's DllImports with libraries loaded by full path, dependencies
/// first (ggml-base, ggml-cpu, ggml, llama: LLamaSharp's own order, and what
/// makes Windows find the siblings without touching the DLL search path).
///
/// Where the files are: runtimes/&lt;rid&gt;/native/&lt;variant&gt;/ under the app
/// directory, or, in a single-file publish, under the directory the bundle
/// extracted its natives to (listed in NATIVE_DLL_SEARCH_DIRECTORIES, which is
/// how sherpa-onnx's natives are found too).
/// </summary>
internal static class LlamaRuntime
{
    private static readonly object Gate = new();
    private static bool _tried;
    private static string? _problem;
    private static readonly Dictionary<string, IntPtr> Handles = new(StringComparer.Ordinal);

    /// <summary>The variant in use (avx512, avx2, avx, noavx), after a successful load.</summary>
    public static string? Variant { get; private set; }

    /// <summary>Directory the libraries were loaded from, after a successful load.</summary>
    public static string? Directory { get; private set; }

    /// <summary>
    /// Loads the natives (once). False with a reason when this machine can't
    /// run them: not x64, files missing, or (Windows) the Visual C++ runtime
    /// they need is not installed. Safe to call from any thread.
    /// </summary>
    public static bool EnsureLoaded(out string? problem)
    {
        lock (Gate)
        {
            if (!_tried)
            {
                _tried = true;
                try { _problem = Load(); }
                catch (Exception ex) { _problem = $"{ex.GetType().Name}: {ex.Message}"; }
                if (_problem is null)
                    Log.Info("llm", $"llama.cpp loaded ({Variant}) from {Directory}");
                else
                    Log.Warn("llm", $"llama.cpp unavailable: {_problem}");
            }
            problem = _problem;
            return _problem is null;
        }
    }

    /// <summary>Whether a load was attempted, and its problem (null when it worked).
    /// Doesn't load.</summary>
    public static bool EnsureLoadedTried(out string? problem)
    {
        lock (Gate)
        {
            problem = _problem;
            return _tried;
        }
    }

    private static string? Load()
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return $"clean-up needs an x64 processor (this is {RuntimeInformation.ProcessArchitecture})";
        var rid = OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsLinux() ? "linux-x64" : null;
        if (rid is null) return "clean-up runs on Windows and Linux only";

        var roots = SearchRoots().Select(r => Path.Combine(r, "runtimes", rid, "native"))
            .Where(System.IO.Directory.Exists).ToList();
        if (roots.Count == 0) return $"llama.cpp libraries not found (runtimes/{rid}/native)";

        string? lastError = null;
        foreach (var variant in Variants())
        foreach (var root in roots)
        {
            var dir = Path.Combine(root, variant);
            if (!File.Exists(Path.Combine(dir, FileName("llama")))) continue;
            var loaded = new Dictionary<string, IntPtr>(StringComparer.Ordinal);
            try
            {
                foreach (var name in new[] { "ggml-base", "ggml-cpu", "ggml", "llama" })
                    loaded[name] = NativeLibrary.Load(Path.Combine(dir, FileName(name)));
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            {
                // A missing dependency (Windows: MSVCP140/VCOMP140) or a CPU the
                // variant doesn't suit: try the next one.
                lastError = ex.Message;
                foreach (var h in loaded.Values) NativeLibrary.Free(h);
                continue;
            }
            foreach (var (k, v) in loaded) Handles[k] = v;
            Variant = variant;
            Directory = dir;
            NativeLibrary.SetDllImportResolver(typeof(NativeApi).Assembly, Resolve);
            return null;
        }
        return OperatingSystem.IsWindows()
            ? "llama.cpp could not load; it needs the Microsoft Visual C++ 2015-2022 Redistributable (x64)"
              + (lastError is null ? "" : $" ({lastError})")
            : $"llama.cpp could not load ({lastError ?? "no usable variant"})";
    }

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path)
    {
        // "llama", "ggml", "ggml-base"; anything else (mtmd: multimodal) is not shipped.
        var key = name.StartsWith("lib", StringComparison.Ordinal) ? name[3..] : name;
        foreach (var ext in new[] { ".so", ".dll" })
            if (key.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) key = key[..^ext.Length];
        return Handles.TryGetValue(key, out var h) ? h : IntPtr.Zero;
    }

    private static string FileName(string name) => OperatingSystem.IsWindows() ? $"{name}.dll" : $"lib{name}.so";

    /// <summary>Best first. avx512 also wants the BW/VL/DQ subsets ggml's build assumes.</summary>
    private static IEnumerable<string> Variants()
    {
        if (Avx512F.IsSupported && Avx512BW.IsSupported && Avx512DQ.IsSupported && Avx512F.VL.IsSupported) yield return "avx512";
        if (Avx2.IsSupported && Fma.IsSupported) yield return "avx2";
        if (Avx.IsSupported) yield return "avx";
        yield return "noavx";
    }

    /// <summary>The app directory and, in a single-file app, the extraction directory.</summary>
    private static IEnumerable<string> SearchRoots()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var dirs = (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Prepend(AppContext.BaseDirectory);
        foreach (var d in dirs)
            if (seen.Add(Path.GetFullPath(d))) yield return d;
    }
}
