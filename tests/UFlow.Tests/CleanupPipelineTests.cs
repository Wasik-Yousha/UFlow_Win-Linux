using UFlow.Core.Cleanup;
using Xunit;

namespace UFlow.Tests;

public class CleanupPipelineTests
{
    private sealed class FakeModel : ICleanupModel
    {
        private readonly Func<string, CancellationToken, Task<string?>> _answer;
        public readonly List<string> Prompts = new();
        public FakeModel(Func<string, CancellationToken, Task<string?>> answer) => _answer = answer;
        public FakeModel(Func<string, string?> answer) => _answer = (p, _) => Task.FromResult(answer(p));
        public Task<string?> CompleteAsync(string prompt, CancellationToken ct) { Prompts.Add(prompt); return _answer(prompt, ct); }
    }

    private sealed class FakeChatModel : ICleanupChatModel
    {
        public readonly List<CleanupPrompt> Prompts = new();
        public Task<string?> CompleteAsync(string prompt, CancellationToken ct) => throw new InvalidOperationException("chat expected");
        public Task<string?> CompleteChatAsync(CleanupPrompt prompt, CancellationToken ct)
        {
            Prompts.Add(prompt);
            return Task.FromResult<string?>("সে আজকে আসবে না।");
        }
    }

    private const string Said = "সে সে আজকে আসবে না";

    [Fact]
    public async Task ShortOrMissingModelOrCleanTextSkipsTheModel()
    {
        var model = new FakeModel(_ => throw new InvalidOperationException("must not be called"));
        Assert.Equal(new CleanupResult("ok thanks", CleanupOutcome.TooShort), await CleanupPipeline.RunAsync("ok thanks", model));
        Assert.Equal(new CleanupResult(Said, CleanupOutcome.NoModel), await CleanupPipeline.RunAsync(Said, null));
        Assert.Equal(CleanupOutcome.NotNeeded, (await CleanupPipeline.RunAsync("Sounds good, see you then.", model)).Outcome);
        Assert.Empty(model.Prompts);
    }

    [Fact]
    public async Task PolishIsTheDefaultAndTheGuardDecides()
    {
        var model = new FakeModel(_ => "<|channel>thought\n<channel|>সে আজকে আসবে।");   // dropped না: comes back
        var r = await CleanupPipeline.RunAsync(Said, model);
        // The না is restored. Unlike Project, polish.py's polish_project does not move
        // the model's "।" past restored words, so the Mac types "আসবে। না।" here too
        // (python_reference.json agrees). Kept as on the Mac; see the port's notes.
        Assert.Equal(new CleanupResult("সে আজকে আসবে। না।", CleanupOutcome.Cleaned), r);
        Assert.Equal("সে আজকে আসবে না।", CleanupGuard.Finalize(Said, "সে আজকে আসবে।", null));
        var prompt = Assert.Single(model.Prompts);
        Assert.Equal(CleanupPrompts.Polish(Said).ToGemmaPrompt(), prompt);
        Assert.Contains(CleanupPrompts.PolishSystem, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConservativeModeUsesThePass1Prompt()
    {
        var model = new FakeModel(_ => "সে আজকে আসবে না।");
        var r = await CleanupPipeline.RunAsync(Said, model, new CleanupOptions { Polish = false });
        Assert.Equal("সে আজকে আসবে না।", r.Text);
        Assert.Equal(CleanupPrompts.Pass1(Said).ToGemmaPrompt(), Assert.Single(model.Prompts));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnglishListGetsTheLayoutPass(bool polish)
    {
        // english_format_results.json, gemma4:e2b, first row
        const string said = "i need three things first send the invoice second call the bank and third update the sheet";
        var model = new FakeModel(p => p.Contains(CleanupPrompts.LayoutSystem, StringComparison.Ordinal)
            ? "I need three things:\n1. Send the invoice.\n2. Call the bank.\n3. Update the sheet."
            : "I need three things, first send the invoice, second call the bank, and third update the sheet.");
        var r = await CleanupPipeline.RunAsync(said, model, new CleanupOptions { Polish = polish });
        Assert.Equal(new CleanupResult("I need three things:\n1. Send the invoice.\n2. Call the bank.\n3. Update the sheet.",
            CleanupOutcome.CleanedWithLayout), r);
        Assert.Equal(2, model.Prompts.Count);

        var flat = await CleanupPipeline.RunAsync(said, model, new CleanupOptions { Polish = polish, Layout = false });
        Assert.Equal(new CleanupResult("I need three things, first send the invoice, second call the bank, and third update the sheet.",
            CleanupOutcome.Cleaned), flat);
    }

    [Fact]
    public async Task SpokenCommandsApplyOnlyInConservativeMode()
    {
        // As on the Mac: in polish mode LayoutRequest returns null for a spoken
        // command and the polished text is typed, so "new paragraph" stays as words.
        const string said = "hi team new paragraph the report is ready new line thanks";
        var model = new FakeModel(_ => "Hi team new paragraph the report is ready new line thanks.");
        Assert.Equal("Hi team,\n\nThe report is ready.\nThanks.",
            (await CleanupPipeline.RunAsync(said, model, new CleanupOptions { Polish = false })).Text);
        Assert.Equal("Hi team new paragraph the report is ready new line thanks.",
            (await CleanupPipeline.RunAsync(said, model)).Text);
    }

    [Fact]
    public async Task ZeroBudgetKeepsTheText() =>
        Assert.Equal(new CleanupResult(Said, CleanupOutcome.NoAnswer),
            await CleanupPipeline.RunAsync(Said, new FakeModel(_ => "x"), new CleanupOptions { Budget = TimeSpan.FromSeconds(-1) }));

    [Fact]
    public async Task NoAnswerInTimeKeepsTheText()
    {
        var hangs = new FakeModel(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return "never"; });
        var options = new CleanupOptions { Budget = TimeSpan.FromMilliseconds(100) };
        Assert.Equal(new CleanupResult(Said, CleanupOutcome.NoAnswer), await CleanupPipeline.RunAsync(Said, hangs, options));

        // A runtime that ignores the token still cannot hold the dictation past the budget.
        var deaf = new FakeModel(async (_, _) => { await Task.Delay(TimeSpan.FromSeconds(5)); return "late"; });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(CleanupOutcome.NoAnswer, (await CleanupPipeline.RunAsync(Said, deaf, options)).Outcome);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3));

        Assert.Equal(new CleanupResult(Said, CleanupOutcome.NoAnswer), await CleanupPipeline.RunAsync(Said, new FakeModel(_ => null)));
    }

    [Fact]
    public async Task ModelFailureKeepsTheText()
    {
        var boom = new InvalidOperationException("runtime crashed");
        var r = await CleanupPipeline.RunAsync(Said, new FakeModel(_ => throw boom));
        Assert.Equal(new CleanupResult(Said, CleanupOutcome.ModelFailed, boom), r);
    }

    [Fact]
    public async Task CallerCancellationThrows()
    {
        using var cts = new CancellationTokenSource();
        var model = new FakeModel(async (_, ct) => { cts.Cancel(); await Task.Delay(Timeout.Infinite, ct); return null; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CleanupPipeline.RunAsync(Said, model, null, cts.Token));
    }

    [Fact]
    public async Task ChatModelsGetMessages()
    {
        var model = new FakeChatModel();
        var r = await CleanupPipeline.RunAsync(Said, model);
        Assert.Equal("সে আজকে আসবে না।", r.Text);
        Assert.Equal(CleanupPrompts.Polish(Said), Assert.Single(model.Prompts));
    }
}
