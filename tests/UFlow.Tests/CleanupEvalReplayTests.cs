using System.Text;
using System.Text.Json;
using UFlow.Core.Cleanup;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The Mac's <c>--cleanup-replay</c>, in C#: every row of
/// tools/cleanup-eval/recorded/*_results.json holds a real model's pass-1
/// (and pass-2) output for one case; the C# guard must turn it into exactly
/// the <c>final</c> (and <c>flat</c>) text guard.py and the Swift guard
/// produced, gate pass 2 the same way, and get the same grade.
/// </summary>
public class CleanupEvalReplayTests
{
    /// <summary>Per set and model, the grades guard.py gives the recorded finals
    /// (python3 -I guard.py; README: WRONG must stay 0).</summary>
    public static IEnumerable<object[]> Sets() => new[]
    {
        new object[] { "cases_results.json", "gemma4:e2b", 14, 0, 6 },
        new object[] { "cases_results.json", "gemma4:12b-mlx", 18, 0, 2 },
        new object[] { "heldout_results.json", "gemma4:e2b", 29, 1, 6 },
        new object[] { "heldout_results.json", "gemma4:12b-mlx", 35, 0, 1 },
        new object[] { "english_format_results.json", "gemma4:e2b", 28, 0, 0 },
        new object[] { "english_format_results.json", "gemma4:12b-mlx", 28, 0, 0 },
        new object[] { "english_format_heldout_results.json", "gemma4:e2b", 12, 0, 1 },
        new object[] { "english_format_heldout_results.json", "gemma4:12b-mlx", 13, 0, 0 },
    };

    [Theory]
    [MemberData(nameof(Sets))]
    public void RecordedModelOutputsGiveTheMacsFinalText(string file, string model, int right, int partial, int unchanged)
    {
        var rows = CleanupEval.Load("recorded", file).GetProperty(model).EnumerateArray().ToList();
        Assert.Equal(right + partial + unchanged, rows.Count);
        var problems = new StringBuilder();
        var tally = new Dictionary<string, int> { ["right"] = 0, ["partial"] = 0, ["unchanged"] = 0, ["WRONG"] = 0 };
        foreach (var r in rows)
        {
            string said = r.Str("said")!, want = r.Str("want")!, raw = r.Str("raw")!, final = r.Str("final")!, flat = r.Str("flat")!;
            string? layoutRaw = r.Str("layout_raw");
            var pass1 = CleanupPrompts.Pass1Output(raw);
            var layout = layoutRaw is null ? null : CleanupPrompts.LayoutOutput(layoutRaw);

            var got = CleanupGuard.Finalize(said, pass1, layout);
            var gotFlat = CleanupGuard.Flat(said, pass1);
            var request = CleanupGuard.LayoutRequest(said, pass1);
            var note = request is null
                ? (CleanupGuard.ApplyCommands(CleanupGuard.Project(said, pass1)) != CleanupGuard.Project(said, pass1) ? "spoken command" : "not gated")
                : layout is null ? "no layout output" : CleanupGuard.Layout(request, layout).Note;
            var grade = CleanupEval.GuardGrade(said, want, got);
            tally[grade]++;

            void Diff(string what, string expected, string actual)
            {
                if (expected != actual)
                    problems.Append($"\n[{what}] said {CleanupEval.Show(said)}\n   mac: {CleanupEval.Show(expected)}\n   c#:  {CleanupEval.Show(actual)}");
            }
            Diff("final", final, got);
            Diff("flat", flat, gotFlat);
            Diff("layout gate", (layoutRaw is not null).ToString(), (request is not null).ToString());
            if (request is not null) Diff("layout request", flat, request);
            Diff("layout note", r.Str("layout_note")!, note);
            Diff("grade", r.Str("grade")!, grade);
            // The grader must be able to say WRONG: the model's raw output is graded too.
            Diff("raw grade", r.Str("raw_grade")!, CleanupEval.GuardGrade(said, want, raw));
        }
        Assert.True(problems.Length == 0, $"{file} [{model}]:{problems}");
        Assert.Equal(0, tally["WRONG"]);
        Assert.Equal((right, partial, unchanged), (tally["right"], tally["partial"], tally["unchanged"]));
    }

    [Fact]
    public void AllRecordedRowsAreReplayed()
    {
        int total = 0;
        foreach (var file in new[] { "cases_results.json", "heldout_results.json", "english_format_results.json", "english_format_heldout_results.json" })
            foreach (var model in CleanupEval.Load("recorded", file).EnumerateObject())
                total += model.Value.GetArrayLength();
        Assert.Equal(194, total);
        Assert.Equal(194, Sets().Sum(s => (int)s[2] + (int)s[3] + (int)s[4]));
    }
}
