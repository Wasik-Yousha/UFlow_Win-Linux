using UFlow.Core;
using UFlow.Core.Cleanup;
using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The clean-up step as a dictation and a voice note run it
/// (<see cref="SessionCleanup.Step"/> inside <see cref="TextPipeline.ProcessAsync"/>,
/// which SessionController calls): the model's guarded edit when it answers,
/// and the plain text, exactly as without clean-up, on timeout or error.
/// </summary>
public class SessionCleanupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("uflow-session-cleanup").FullName;
    private readonly DictionaryService _dictionary;

    public SessionCleanupTests() => _dictionary = new DictionaryService(Path.Combine(_dir, "dictionary.json"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private sealed class FakeModel(Func<CleanupPrompt, CancellationToken, Task<string?>> answer) : ICleanupChatModel
    {
        public readonly List<CleanupPrompt> Prompts = new();
        public Task<string?> CompleteAsync(string prompt, CancellationToken ct) => throw new InvalidOperationException("chat expected");
        public Task<string?> CompleteChatAsync(CleanupPrompt prompt, CancellationToken ct)
        {
            lock (Prompts) Prompts.Add(prompt);
            return answer(prompt, ct);
        }
    }

    private sealed class FakeHook(ICleanupModel? model, bool polish = true) : ICleanupHook
    {
        public void WarmUp() { }
        public CleanupSetup? Begin() => model is null ? null : new CleanupSetup(model, polish);
    }

    // english_format_results.json, gemma4:e2b, first row
    private const string Said = "i need three things first send the invoice second call the bank and third update the sheet";
    private const string Pass1 = "I need three things, first send the invoice, second call the bank, and third update the sheet.";
    private const string Listed = "I need three things:\n1. Send the invoice.\n2. Call the bank.\n3. Update the sheet.";

    private static FakeModel Answers() => new((p, _) => Task.FromResult<string?>(
        p.System == CleanupPrompts.LayoutSystem ? Listed : Pass1));

    private async Task<string> Run(ICleanupHook? hook, TextContext? context = null, TimeSpan? budget = null,
        CancellationToken ct = default)
    {
        context ??= new TextContext();
        var r = await TextPipeline.ProcessAsync(Said, _dictionary, context, SessionCleanup.Step(hook, context, budget), ct);
        return r.Text;
    }

    private string Plain(TextContext? context = null) =>
        TextPipeline.Process(Said, _dictionary, context ?? new TextContext()).Text;

    [Fact]
    public async Task TheModelsGuardedEditIsUsed()
    {
        var model = Answers();
        Assert.Equal(Listed, await Run(new FakeHook(model)));
        Assert.Equal(CleanupPrompts.PolishSystem, model.Prompts[0].System);   // polish is the default
        Assert.NotEqual(Listed, Plain());
    }

    [Fact]
    public async Task ConservativeModeWhenPolishIsOff()
    {
        var model = Answers();
        await Run(new FakeHook(model, polish: false));
        Assert.Equal(CleanupPrompts.System, model.Prompts[0].System);
    }

    [Fact]
    public async Task NoHookOrNoModelIsThePlainPipeline()
    {
        Assert.Null(SessionCleanup.Step(null, new TextContext()));
        Assert.Null(SessionCleanup.Step(new FakeHook(null), new TextContext()));
        Assert.Equal(Plain(), await Run(null));
        Assert.Equal(Plain(), await Run(new FakeHook(null)));
    }

    [Fact]
    public async Task AModelErrorFallsBackToThePlainText()
    {
        var boom = new FakeModel((_, _) => throw new InvalidOperationException("llama died"));
        Assert.Equal(Plain(), await Run(new FakeHook(boom)));
        var faulted = new FakeModel((_, _) => Task.FromException<string?>(new IOException("disk")));
        Assert.Equal(Plain(), await Run(new FakeHook(faulted)));
    }

    [Fact]
    public async Task ATimeoutFallsBackWithinTheBudget()
    {
        // A model that ignores cancellation entirely still can't hold the dictation.
        var deaf = new FakeModel(async (_, _) => { await Task.Delay(TimeSpan.FromSeconds(30)); return Pass1; });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(Plain(), await Run(new FakeHook(deaf), budget: TimeSpan.FromMilliseconds(300)));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");

        var nothing = new FakeModel((_, _) => Task.FromResult<string?>(null));
        Assert.Equal(Plain(), await Run(new FakeHook(nothing)));
    }

    [Fact]
    public async Task ABeginThatThrowsMeansNoCleanup()
    {
        Assert.Null(SessionCleanup.Step(new ExplodingHook(), new TextContext()));
        Assert.Equal(Plain(), await Run(new ExplodingHook()));
    }

    private sealed class ExplodingHook : ICleanupHook
    {
        public void WarmUp() { }
        public CleanupSetup? Begin() => throw new DllNotFoundException("llama");
    }

    [Fact]
    public async Task CancellingTheDictationStillCancels()
    {
        using var cts = new CancellationTokenSource();
        var model = new FakeModel(async (_, ct) => { cts.Cancel(); await Task.Delay(Timeout.Infinite, ct); return null; });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run(new FakeHook(model), ct: cts.Token));
    }

    [Theory]
    [InlineData(AppKind.Terminal, true, false)]
    [InlineData(AppKind.CodeEditor, true, false)]
    [InlineData(AppKind.Chat, true, true)]
    [InlineData(AppKind.Other, true, true)]
    [InlineData(AppKind.Terminal, false, true)]   // "Format for the app I'm in" off: laid out as anywhere
    public async Task NoLayoutPassInCodeEditorsAndTerminals(AppKind app, bool formatForApp, bool layout)
    {
        var model = Answers();
        await Run(new FakeHook(model), new TextContext { App = app, FormatForApp = formatForApp });
        Assert.Equal(layout, model.Prompts.Any(p => p.System == CleanupPrompts.LayoutSystem));
    }
}
