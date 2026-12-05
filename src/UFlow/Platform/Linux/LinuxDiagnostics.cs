using System.Runtime.InteropServices;
using UFlow.Core;
using UFlow.Platform.Linux;

namespace UFlow;

/// <summary>
/// `UFlow --self-check` on Linux: the pieces a desktop session can break —
/// keyboard access, the virtual keyboard, the sound server, the speech
/// runtime, the model. Read-only apart from creating and removing a uinput
/// device for a moment.
/// </summary>
internal static class LinuxDiagnostics
{
    public static bool Run(TextWriter output)
    {
        var ok = true;
        void Pass(string s) => output.WriteLine($"PASS  {s}");
        void Fail(string s) { output.WriteLine($"FAIL  {s}"); ok = false; }
        void Note(string s) => output.WriteLine($"NOTE  {s}");

        var session = Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "unknown";
        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "unknown";
        Note($"session {session}, desktop {desktop}");
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            Fail("no DISPLAY: UFlow's windows need X11 or XWayland");

        if (EvdevKeyboard.HasReadAccess(out var why)) Pass("can read the keyboard (/dev/input)");
        else Fail($"can't read the keyboard: {why}. Run scripts/linux-setup.sh, then log out and in.");

        using (var kb = new UinputKeyboard())
        {
            if (kb.TryCreate()) Pass("virtual keyboard for pasting (/dev/uinput)");
            else Fail($"no virtual keyboard: {kb.FailureReason}");
        }

        if (PulseCapture.IsAvailable(out var audio)) Pass($"sound server client ({audio})");
        else Fail($"no sound server client: {audio}");

        foreach (var lib in new[] { "libonnxruntime.so", "libsherpa-onnx-c-api.so" })
        {
            try
            {
                var h = NativeLibrary.Load(lib, typeof(LinuxDiagnostics).Assembly, null);
                NativeLibrary.Free(h);
                Pass($"{lib} loads");
            }
            catch (Exception ex) { Fail($"{lib} did not load: {ex.GetType().Name}: {ex.Message}"); }
        }
        NativeRuntimeChecks.Run(Pass, Fail);

        var paths = AppPaths.CreateDefault();
        if (ModelManifest.IsComplete(paths.ParakeetDir)) Pass("model complete");
        else Note($"model not downloaded yet ({paths.ParakeetDir}); it downloads on first launch");

        return ok;
    }
}
