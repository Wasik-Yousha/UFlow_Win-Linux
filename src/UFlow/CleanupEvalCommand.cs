using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using UFlow.Core;
using UFlow.Core.Cleanup;
using UFlow.Core.Text;

namespace UFlow;

/// <summary>
/// <c>UFlow --cleanup-eval [cases.json …] [--threads N] [--model e2b] [--app-budget] [--out rows.json]</c>
///
/// Runs the Mac's clean-up eval cases (tools/cleanup-eval) through the real
/// model and <see cref="CleanupGuard"/>, the way a dictation runs them, and
/// grades each output with the eval's own graders. Opens no window.
/// <list type="bullet">
/// <item><c>polish*.json</c>: "Polish like an editor" (the app default), after the app's
/// padding/filler step, graded by polish.py's <c>grade()</c>; no layout pass (as polish.py).</item>
/// <item>the others: the conservative pass plus the English layout pass, graded by
/// guard.py's <c>grade()</c>.</item>
/// </list>
/// Each case gets a generous 60 s, as the reference scripts do, so a slow CPU
/// shows up as latency rather than as "unchanged"; the report says how many
/// fit the app's length-scaled budget. <c>--app-budget</c> uses that budget instead.
/// No files given: every case file in tests/UFlow.Tests/CleanupEval.
/// Exit code 1 when any output is WRONG, 2 when the model can't run.
/// </summary>
internal static class CleanupEvalCommand
{
    private static readonly string[] DefaultSets =
    {
        "cases.json", "heldout.json", "english_format.json", "english_format_heldout.json",
        "polish.json", "polish_heldout.json",
    };

    private sealed record Row(string File, string Kind, string Said, string Want, string Out, string Grade,
        string Outcome, double Ms, double BudgetMs, int PromptTokens, int ReusedTokens, int Generated, double PromptMs, double GenerateMs);

    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var files = new List<string>();
        int? threads = null;
        string? modelId = null, outPath = null;
        bool appBudget = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--threads" when i + 1 < args.Length: threads = int.Parse(args[++i]); break;
                case "--model" when i + 1 < args.Length: modelId = args[++i]; break;
                case "--out" when i + 1 < args.Length: outPath = args[++i]; break;
                case "--app-budget": appBudget = true; break;
                default:
                    if (!args[i].StartsWith("--")) files.Add(args[i]);
                    break;
            }
        }
        if (files.Count == 0)
        {
            var dir = FindCaseDirectory();
            if (dir is null)
            {
                Console.Error.WriteLine("No case files given and tests/UFlow.Tests/CleanupEval not found.");
                return 2;
            }
            files.AddRange(DefaultSets.Select(f => Path.Combine(dir, f)).Where(File.Exists));
        }

        var paths = AppPaths.CreateDefault();
        var settings = Settings.Load(paths.SettingsFile);
        using var store = new CleanupModelStore(paths.ModelsRoot, SystemMemory.Total, modelId ?? settings.CleanupModelId);
        var info = modelId is not null ? CleanupModels.ById(modelId) : store.Active ?? store.Model;
        if (info is null)
        {
            Console.Error.WriteLine($"Unknown model '{modelId}'.");
            return 2;
        }
        if (!store.IsInstalled(info))
        {
            if (info != store.Model)
            {
                Console.Error.WriteLine($"{info.DisplayName} is not installed.");
                return 2;
            }
            Console.WriteLine($"{info.DisplayName} is not installed; downloading (resumes a partial file)…");
            int lastPct = -1;
            store.Changed += () =>
            {
                if (store.Phase is CleanupPhase.Downloading d && (int)(d.Fraction * 100) is var pct && pct != lastPct)
                {
                    lastPct = pct;
                    Console.Write($"\r  {pct}%   ");
                }
            };
            await store.DownloadAsync(CancellationToken.None);
            Console.WriteLine();
            if (store.Phase is CleanupPhase.Failed f) { Console.Error.WriteLine(f.Reason); return 2; }
            if (!store.IsInstalled(info)) { Console.Error.WriteLine("Download did not finish."); return 2; }
        }

        if (!LlamaRuntime.EnsureLoaded(out var problem))
        {
            Console.Error.WriteLine($"llama.cpp can't run here: {problem}");
            return 2;
        }
        using var model = new LlamaCleanupModel(info, store.PathOf(info), threads, TimeSpan.FromHours(1));
        var memBefore = SystemMemory.Available;
        var clock = Stopwatch.StartNew();
        if (!await model.LoadAsync())
        {
            Console.Error.WriteLine($"{info.File} failed to load (see the log).");
            return 2;
        }
        var loadMs = clock.Elapsed.TotalMilliseconds;
        Console.WriteLine($"{info.DisplayName} on CPU ({LlamaRuntime.Variant}, {model.Threads} threads): "
                          + $"loaded in {loadMs:F0} ms; {Environment.ProcessorCount} logical CPUs; "
                          + $"available memory {Mb(memBefore)}");
        Console.WriteLine(appBudget ? "Budget: the app's (2 s + 40 ms/word, at most 6 s)." : "Budget: 60 s per case (the app's is reported).");

        var rows = new List<Row>();
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            var polish = name.StartsWith("polish", StringComparison.OrdinalIgnoreCase);
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(file));
            var cases = doc.RootElement.EnumerateArray().ToList();
            // Warm this mode's prompt prefix, as the app does on key-down.
            if (polish) await model.LoadAsync(CleanupPrompts.Polish(""));
            else await model.LoadAsync(CleanupPrompts.Pass1(""), CleanupPrompts.Layout(""));
            Console.WriteLine($"\n== {name} ({cases.Count} cases, {(polish ? "polish" : "conservative + layout")})");
            foreach (var c in cases)
            {
                var kind = c.TryGetProperty("kind", out var k) ? k.GetString() ?? "" : "";
                var said = c.GetProperty("said").GetString() ?? "";
                var want = c.GetProperty("want").GetString() ?? "";
                var input = polish ? UFlow.Core.Text.PaddingFilter.Apply(FillerFilter.Apply(said)) : said;
                var words = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                var budget = CleanupPipeline.Budget(words);
                var options = new CleanupOptions
                {
                    Polish = polish,
                    Layout = !polish,
                    Budget = appBudget ? null : TimeSpan.FromSeconds(60),
                };
                var t = Stopwatch.StartNew();
                var result = await CleanupPipeline.RunAsync(input, model, options);
                var ms = t.Elapsed.TotalMilliseconds;
                var output = PunctuationTidy.Apply(result.Text);
                var grade = polish ? CleanupEvalGrader.Polish(said, want, output) : CleanupEvalGrader.Guard(said, want, output);
                var st = model.LastStats;
                rows.Add(new Row(name, kind, said, want, output, grade, result.Outcome.ToString(), ms,
                    budget.TotalMilliseconds, st.PromptTokens, st.ReusedTokens, st.GeneratedTokens, st.PromptMs, st.GenerateMs));
                if (grade == "WRONG" || result.Outcome is CleanupOutcome.NoAnswer or CleanupOutcome.ModelFailed)
                {
                    Console.WriteLine($"  [{grade}/{result.Outcome}] {kind} ({ms:F0} ms)");
                    Console.WriteLine($"      said: {said}");
                    Console.WriteLine($"      out:  {output}");
                    Console.WriteLine($"      want: {want}");
                }
            }
            Summarize(rows.Where(r => r.File == name).ToList(), name);
        }

        Console.WriteLine();
        Summarize(rows, "ALL");
        var ran = rows.Where(r => r.Outcome is not (nameof(CleanupOutcome.TooShort) or nameof(CleanupOutcome.NotNeeded)))
            .ToList();
        var times = ran.Select(r => r.Ms).OrderBy(x => x).ToList();
        if (times.Count > 0)
        {
            Console.WriteLine($"latency (model ran, {times.Count}): p50 {Pct(times, 0.5):F0} ms, p95 {Pct(times, 0.95):F0} ms, "
                              + $"max {times[^1]:F0} ms; within the app's budget: {ran.Count(r => r.Ms <= r.BudgetMs)}/{ran.Count}");
            var perToken = ran.Where(r => r.Generated > 0).Select(r => r.Ms / Math.Max(1, r.Generated)).OrderBy(x => x).ToList();
            if (perToken.Count > 0) Console.WriteLine($"  per generated token (whole call): p50 {Pct(perToken, 0.5):F0} ms");
            // Last model call of each case (the layout pass when there was one).
            var gen = ran.Where(r => r.Generated > 0).Select(r => r.GenerateMs / r.Generated).OrderBy(x => x).ToList();
            var evalNew = ran.Where(r => r.PromptTokens > r.ReusedTokens)
                .Select(r => r.PromptMs / (r.PromptTokens - r.ReusedTokens)).OrderBy(x => x).ToList();
            if (gen.Count > 0 && evalNew.Count > 0)
                Console.WriteLine($"  decode p50 {Pct(gen, 0.5):F1} ms/token; prompt eval p50 {Pct(evalNew, 0.5):F1} ms per new token");
        }
        var rss = SystemMemory.ProcessResident();
        Console.WriteLine($"memory: {(rss is { } r ? $"RssAnon {Mb(r.Anon)}, RssFile {Mb(r.File)} (mapped weights)" : "n/a")}; "
                          + $"peak working set {Mb((ulong)Process.GetCurrentProcess().PeakWorkingSet64)}; "
                          + $"available now {Mb(SystemMemory.Available)}");

        if (outPath is not null)
        {
            await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(rows, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }));
            Console.WriteLine($"rows: {outPath}");
        }
        return rows.Any(r => r.Grade == "WRONG") ? 1 : 0;
    }

    private static void Summarize(List<Row> rows, string title)
    {
        var grades = rows.GroupBy(r => r.Grade).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
        var outcomes = rows.GroupBy(r => r.Outcome).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
        int changed = rows.Count(r => !SameWords(r.Said, r.Out));
        Console.WriteLine($"-- {title}: {rows.Count} cases | {string.Join(", ", grades)} | "
                          + $"words changed {changed}, unchanged {rows.Count - changed} | {string.Join(", ", outcomes)}");
    }

    /// <summary>Same words as spoken (only punctuation, casing or layout added).</summary>
    private static bool SameWords(string said, string output) =>
        CleanupGuard.FlatWords(said).SequenceEqual(CleanupGuard.FlatWords(output));

    private static double Pct(List<double> sorted, double p) =>
        sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    private static string Mb(ulong? bytes) => bytes is { } b ? $"{b >> 20} MB" : "?";

    private static string? FindCaseDirectory()
    {
        foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "tests", "UFlow.Tests", "CleanupEval");
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
