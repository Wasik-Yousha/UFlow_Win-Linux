namespace UFlow.Core;

/// <summary>
/// `UFlow.exe --self-check`: runs the pure-logic battery without any UI.
/// The same cases live in the unit-test suite; this is the Windows-side
/// double-check that ships inside the binary.
/// </summary>
public static class SelfCheck
{
    public static int Run()
    {
        var failures = 0;
        void Check(string name, bool ok)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}");
            if (!ok) failures++;
        }

        // --- Hotkey battery (mirrors the macOS --hotkey-selftest) ----------
        foreach (var (name, ok) in HotkeySelfTest.Cases())
            Check(name, ok);

        // --- Model manifest sanity ------------------------------------------
        Check("manifest lists 4 artifacts", ModelManifest.Files.Length == 4);
        Check("manifest total ~661 MB",
            Math.Abs(ModelManifest.TotalBytes - 661_190_513) < 5_000_000);

        Console.WriteLine(failures == 0 ? "\nAll self-checks passed." : $"\n{failures} check(s) FAILED.");
        return failures == 0 ? 0 : 1;
    }
}
