using System.Reflection;
using System.Runtime.Loader;

// Reflection-only dump of the sherpa-onnx managed API surface we code against.
var asmPath = args.Length > 0 ? args[0] : null!;
var pkgBase = Path.Combine(asmPath, "org.k2fsa.sherpa.onnx", "1.13.5", "lib");
var coreAsm = Path.Combine(pkgBase, "net8.0", "sherpa-onnx.dll");

var paths = new List<string> { coreAsm };
paths.AddRange(Directory.GetFiles(Path.Combine(asmPath), "*.dll", SearchOption.AllDirectories)
    .Where(p => !p.EndsWith("org.k2fsa.sherpa.onnx.dll")));
// MetadataLoadContext needs System.Private.CoreLib, which lives in the
// runtime directory (the ref pack omits implementation assemblies).
var packs = Path.Combine(Environment.GetEnvironmentVariable("DOTNET_ROOT")!, "packs", "Microsoft.NETCore.App.Ref");
paths.AddRange(Directory.GetFiles(Directory.GetDirectories(packs)[^1], "*.dll"));
var runtimeDir = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
paths.AddRange(Directory.GetFiles(runtimeDir, "*.dll"));
var mlc = new MetadataLoadContext(new PathAssemblyResolver(paths));

var asm = mlc.LoadFromAssemblyPath(coreAsm);
foreach (var t in asm.GetExportedTypes().OrderBy(t => t.Name))
{
    if (!t.Name.Contains("Offline") && !t.Name.Contains("OnlineRecognizer")) continue;
    Console.WriteLine($"== {t.FullName} {(t.IsEnum ? "[enum]" : "")}");
    if (t.IsEnum)
    {
        foreach (var v in Enum.GetValues(t)) Console.WriteLine($"   {v}");
        continue;
    }
    foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        Console.WriteLine($"   ctor({string.Join(", ", c.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}{(p.HasDefaultValue ? "=def" : "")}"))})");
    foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        Console.WriteLine($"   prop {p.PropertyType.Name} {p.Name} {{get{(p.CanWrite ? ";set" : "")}}}");
    foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
        Console.WriteLine($"   field {f.FieldType.Name} {f.Name}");
    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        if (!m.IsSpecialName)
            Console.WriteLine($"   method {m.ReturnType.Name} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType.Name} {p.Name}"))})");
}
