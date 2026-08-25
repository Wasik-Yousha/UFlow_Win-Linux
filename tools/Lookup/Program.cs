using System.Reflection;
using System.Runtime.InteropServices;

// One-off: locate exact member names in restored assemblies.
var pkg = Environment.GetEnvironmentVariable("NUGET_PACKAGES")!;
var targets = new List<string>();
void Collect(string package, string version, string tfm)
{
    var dir = Path.Combine(pkg, package, version, "lib", tfm);
    if (Directory.Exists(dir)) targets.AddRange(Directory.GetFiles(dir, "*.dll"));
}
Collect("avalonia", "11.3.20", "net8.0");
Collect("naudio.core", "2.2.1", "netstandard2.0");
Collect("naudio.wasapi", "2.2.1", "netstandard2.0");
Collect("naudio.winmm", "2.2.1", "netstandard2.0");
Collect("avalonia.win32", "11.3.20", "net8.0");
Collect("avalonia.skia", "11.3.20", "net8.0");

var packs = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT")!, "packs", "Microsoft.NETCore.App.Ref");
var paths = new List<string>(targets);
paths.AddRange(Directory.GetFiles(Directory.GetDirectories(packs)[^1], "*.dll"));
paths.AddRange(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"));
using var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths));

string[] wanted =
{
    "ShutdownMode", "TrayIcon", "NativeMenuItem",
    "Screen",
    "Win32PlatformOptions", "Win32RenderingMode",
};
foreach (var asmPath in targets)
{
    Assembly asm;
    try { asm = mlc.LoadFromAssemblyPath(asmPath); } catch { continue; }
    foreach (var t in asm.GetExportedTypes())
    {
        if (!wanted.Any(w => t.Name.Contains(w))) continue;
        Console.WriteLine($"== {t.FullName}   [{Path.GetFileName(asmPath)}]");
        try
        {
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
                Console.WriteLine($"   prop {p.PropertyType.Name} {p.Name}");
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly).Take(12))
                if (!m.IsSpecialName)
                    Console.WriteLine($"   static {m.ReturnType.Name} {m.Name}({m.GetParameters().Length} args)");
        }
        catch { }
    }
}
