using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using UFlow.Core;

namespace UFlow;

/// <summary>
/// `UFlow.exe --self-check` on a real Windows box: verifies the pieces we
/// cannot exercise on the build machine — sherpa-onnx native loading, mic
/// enumeration, model artifacts. Read-only; never opens audio streams.
/// </summary>
internal static class WindowsDiagnostics
{
    /// <summary>Returns true when nothing code-level is broken.</summary>
    public static bool Run(TextWriter output)
    {
        if (!OperatingSystem.IsWindows())
            return true;

        var ok = true;

        // 0. Resolve every P/Invoke entry point up front. A typo'd export name
        //    (CallNextHookExW — no such thing) otherwise only surfaces when the
        //    call first runs, which for a hook proc means once per keystroke.
        //    PrelinkAll throws EntryPointNotFoundException here instead.
        try
        {
            Marshal.PrelinkAll(typeof(Win32.NativeMethods));
            Marshal.PrelinkAll(typeof(Win32.FatalErrorDialog));
            output.WriteLine("PASS  all Win32 entry points resolve");
        }
        catch (Exception ex)
        {
            output.WriteLine($"FAIL  Win32 entry point missing: {ex.Message}");
            ok = false;
        }

        // 1. Native speech runtime loadable the way PRODUCTION loads it.
        //
        //    Getting this wrong cost several release cycles, so the reasoning
        //    is recorded here. A bare-name NativeLibrary.Load("x.dll") is a
        //    plain LoadLibrary: it searches the OS search order, which does
        //    NOT include a single-file app's %TEMP% bundle-extraction
        //    directory. Production never loads that way — the sherpa-onnx
        //    managed wrapper uses [DllImport], which goes through .NET's
        //    default resolver and its NATIVE_DLL_SEARCH_DIRECTORIES (which
        //    DOES include the extraction directory).
        //
        //    So a bare-name probe tests a stricter environment than the app
        //    ever runs in, and can report a failure that production would
        //    never hit — while a bare-name "success" may not even be OUR
        //    copy (a same-named DLL anywhere on PATH satisfies it, which is
        //    live on CI runners carrying other ML toolchains). Both halves
        //    are misleading, which is why each load below reports the path
        //    it actually resolved to.
        Core.Speech.NativeSearchPath.EnsureExtractedNativesResolvable();

        foreach (var lib in new[] { "onnxruntime.dll", "sherpa-onnx-c-api.dll" })
        {
            try
            {
                // Assembly-scoped overload: same resolution [DllImport] gets,
                // including the single-file extraction directory.
                var handle = NativeLibrary.Load(lib, typeof(WindowsDiagnostics).Assembly, null);
                var from = Core.Speech.NativeSearchPath.PathOf(handle) ?? "(path unknown)";
                NativeLibrary.Free(handle);
                output.WriteLine($"PASS  {lib} loads from {from}");
            }
            catch (Exception ex)
            {
                output.WriteLine($"FAIL  {lib} did not load: {ex.GetType().Name}: {ex.Message}");
                ok = false;
            }
        }
        try
        {
            var baseDir = AppContext.BaseDirectory;
            var dlls = Directory.Exists(baseDir)
                ? Directory.GetFiles(baseDir, "*.dll").Select(Path.GetFileName)
                : Enumerable.Empty<string?>();
            output.WriteLine($"INFO  base directory: {baseDir}");
            output.WriteLine($"INFO  dlls there: {string.Join(", ", dlls)}");

            // AppContext.BaseDirectory is the exe's own folder, not where a
            // self-contained single-file app actually self-extracts bundled
            // natives (default %TEMP%\.net\<app>\<bundle-id>\, unless
            // DOTNET_BUNDLE_EXTRACT_BASE_DIR overrides it) — list that too,
            // so a real Windows run can show whether the DLL made it to disk
            // at all versus being written and then removed by something else.
            var netExtractRoot = Environment.GetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR")
                is { Length: > 0 } dir ? dir : Path.Combine(Path.GetTempPath(), ".net");
            if (Directory.Exists(netExtractRoot))
            {
                foreach (var appDir in Directory.GetDirectories(netExtractRoot, "UFlow*"))
                foreach (var bundleDir in Directory.GetDirectories(appDir))
                {
                    // Sizes, not just names: a filesystem entry can survive
                    // while its content is truncated, zeroed, or quarantined
                    // in place — the previous listing alone couldn't tell
                    // that apart from a genuinely intact file.
                    var found = Directory.GetFiles(bundleDir, "*.dll")
                        .Select(f => $"{Path.GetFileName(f)} ({new FileInfo(f).Length} bytes)");
                    output.WriteLine($"INFO  extracted at {bundleDir}: {string.Join(", ", found)}");
                }
            }
            else
            {
                output.WriteLine($"INFO  no extraction root at {netExtractRoot}");
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"INFO  could not list base directory: {ex.GetType().Name}");
        }

        // 1b. llama.cpp (clean-up) and whisper.cpp (Bangla). Both need the
        //     Visual C++ 2015-2022 runtime (MSVCP140, VCRUNTIME140, VCOMP140).
        NativeRuntimeChecks.Run(
            s => output.WriteLine($"PASS  {s}"),
            s => { output.WriteLine($"FAIL  {s}"); ok = false; });

        // 2. Capture devices visible to WASAPI.
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(
                DataFlow.Capture, DeviceState.Active).ToList();
            if (devices.Count == 0)
            {
                output.WriteLine("WARN  no active capture (microphone) devices");
            }
            else
            {
                MMDevice? defaultDev = null;
                try
                {
                    defaultDev = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
                }
                catch { /* communications-only systems */ }
                output.WriteLine($"PASS  {devices.Count} microphone device(s); default: {defaultDev?.FriendlyName ?? "(none)"}");
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"WARN  WASAPI enumeration failed: {ex.Message}");
        }

        // 3. Model artifacts state.
        try
        {
            var paths = AppPaths.CreateDefault();
            output.WriteLine(paths.Root.Contains("UFlow")
                ? $"INFO  data root:   {paths.Root}"
                : $"INFO  data root:   {paths.Root} (fallback)");
            output.WriteLine($"INFO  model dir:   {paths.ParakeetDir}");
            foreach (var f in ModelManifest.Files)
            {
                var path = Path.Combine(paths.ParakeetDir, f.FileName);
                var size = File.Exists(path) ? new FileInfo(path).Length : -1;
                var part = File.Exists(path + ".part")
                    ? $" (+partial {new FileInfo(path + ".part").Length})"
                    : "";
                output.WriteLine(size < 0
                    ? $"INFO  missing:     {f.FileName}"
                    : $"INFO  present:     {f.FileName} ({size}{part})");
            }
            output.WriteLine(ModelManifest.IsComplete(paths.ParakeetDir)
                ? "PASS  model complete"
                : "INFO  model incomplete — first run will download it in-app");
        }
        catch (Exception ex)
        {
            output.WriteLine($"FAIL  model probe error: {ex.Message}");
            ok = false;
        }

        return ok;
    }
}
