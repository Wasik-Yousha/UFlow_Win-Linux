using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using UFlow.Core;
using UFlow.Linux;

namespace UFlow;

/// <summary>
/// `UFlow --self-check` on a real machine: verifies the pieces we cannot
/// exercise on the build machine — native loading, the global chord, mic
/// enumeration, model artifacts. Read-only; never opens audio streams.
/// </summary>
internal static class Diagnostics
{
    /// <summary>Returns true when nothing code-level is broken.</summary>
    public static bool Windows(TextWriter output)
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
                var handle = NativeLibrary.Load(lib, typeof(Diagnostics).Assembly, null);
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

        return Model(output) && ok;
    }

    /// <summary>The Linux twin: X display + chord grab, XTest, sound server,
    /// speech natives. Missing pieces the user can install are WARN, not FAIL.</summary>
    public static bool Linux(TextWriter output)
    {
        var ok = true;
        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "(unset)";
        output.WriteLine($"INFO  session: {session}, DISPLAY={Environment.GetEnvironmentVariable("DISPLAY") ?? "(unset)"}, " +
                         $"WAYLAND_DISPLAY={Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? "(unset)"}");

        // 1. X11: the hotkey and paste both need a display and these libraries.
        foreach (var lib in new[] { "libX11.so.6", "libXtst.so.6" })
        {
            if (NativeLibrary.TryLoad(lib, out var h)) { NativeLibrary.Free(h); output.WriteLine($"PASS  {lib} loads"); }
            else { output.WriteLine($"FAIL  {lib} missing — install your distro's libx11/libxtst package"); ok = false; }
        }
        try
        {
            var display = X11.OpenOwnedDisplay();
            if (display == IntPtr.Zero)
            {
                output.WriteLine("WARN  cannot open the X display; run --self-check inside your desktop session");
            }
            else
            {
                try
                {
                    // Grab and immediately release the chord: proves nobody else owns it.
                    var root = X11.XDefaultRootWindow(display);
                    int y = X11.XKeysymToKeycode(display, X11.XkY);
                    X11.XGrabKey(display, y, X11.ControlMask, root, 0, X11.GrabModeAsync, X11.GrabModeSync);
                    X11.XSync(display, 0);
                    var err = X11.TakeError(display);
                    X11.XUngrabKey(display, y, X11.ControlMask, root);
                    X11.XSync(display, 0);
                    output.WriteLine(err == 0
                        ? "PASS  Right-Ctrl+Y can be grabbed"
                        : $"FAIL  Ctrl+Y grab refused (X error {err}){(err == X11.BadAccess ? " — another app owns it" : "")}");
                    ok &= err == 0;
                }
                finally { X11.CloseOwnedDisplay(display); }
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"FAIL  X11 probe error: {ex.GetType().Name}: {ex.Message}");
            ok = false;
        }
        if (session.Equals("wayland", StringComparison.OrdinalIgnoreCase))
        {
            output.WriteLine("WARN  Wayland: Right-Ctrl+Y only works while an X11 app has focus. " +
                             "Bind a desktop shortcut to `UFlow --toggle` for a global one.");
            output.WriteLine(OnPath("ydotool") || OnPath("wtype")
                ? "INFO  wtype/ydotool found: paste into native Wayland apps enabled"
                : "INFO  no wtype/ydotool: native Wayland apps get the text on the clipboard (Ctrl+V)");
        }

        // 2. Speech natives, resolved the way the sherpa-onnx [DllImport]s resolve them.
        foreach (var lib in new[] { "onnxruntime", "sherpa-onnx-c-api" })
        {
            try
            {
                var handle = NativeLibrary.Load(lib, typeof(Diagnostics).Assembly, null);
                NativeLibrary.Free(handle);
                output.WriteLine($"PASS  lib{lib}.so loads");
            }
            catch (Exception ex)
            {
                output.WriteLine($"FAIL  lib{lib}.so did not load: {ex.GetType().Name}: {ex.Message}");
                ok = false;
            }
        }

        // 3. Sound server client library (PulseAudio, or PipeWire's pulse shim).
        if (NativeLibrary.TryLoad("libpulse-simple.so.0", out var pulse))
        {
            NativeLibrary.Free(pulse);
            output.WriteLine("PASS  libpulse-simple.so.0 loads (PulseAudio / PipeWire capture)");
        }
        else
        {
            output.WriteLine("WARN  libpulse-simple.so.0 missing — install libpulse0 (works with PipeWire too)");
        }

        return Model(output) && ok;
    }

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, tool)));

    /// <summary>Model artifacts state (both platforms).</summary>
    private static bool Model(TextWriter output)
    {
        var ok = true;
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
