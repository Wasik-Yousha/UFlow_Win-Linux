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

        // 1. Native speech runtime present and loadable next to the exe.
        try
        {
            if (NativeLibrary.TryLoad("sherpa-onnx-c-api.dll", out var h))
            {
                NativeLibrary.Free(h);
                output.WriteLine("PASS  sherpa-onnx-c-api.dll loads");
            }
            else
            {
                output.WriteLine("FAIL  sherpa-onnx-c-api.dll NOT found beside UFlow.exe");
                ok = false;
            }
            if (NativeLibrary.TryLoad("onnxruntime.dll", out var h2))
                NativeLibrary.Free(h2);
            else
            {
                output.WriteLine("FAIL  onnxruntime.dll NOT found beside UFlow.exe");
                ok = false;
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"FAIL  native probe error: {ex.Message}");
            ok = false;
        }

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
