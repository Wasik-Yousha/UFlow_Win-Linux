using System.Text;
using System.Text.Json;
using UFlow.Core.Cleanup;

namespace UFlow.Tests;

/// <summary>
/// The graders of tools/cleanup-eval, ported as they are (guard.py <c>grade()</c>,
/// used by grade_app.py too, and polish.py <c>grade()</c>), plus fixture loading.
/// </summary>
internal static class CleanupEval
{
    public static string PathOf(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "CleanupEval" }.Concat(parts).ToArray());

    public static JsonElement Load(params string[] parts) =>
        JsonDocument.Parse(File.ReadAllText(PathOf(parts), Encoding.UTF8)).RootElement;

    public static string? Str(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>guard.py <c>grade()</c>; see <see cref="CleanupEvalGrader.Guard"/>.</summary>
    public static string GuardGrade(string said, string want, string output) => CleanupEvalGrader.Guard(said, want, output);

    /// <summary>polish.py <c>grade()</c>; see <see cref="CleanupEvalGrader.Polish"/>.</summary>
    public static string PolishGrade(string said, string want, string output) => CleanupEvalGrader.Polish(said, want, output);

    public static string Show(string s) => JsonSerializer.Serialize(s, new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}
