using UFlow.Core.Text;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// "Format for the app I'm in": classification, the per-app rules and the
/// cursor fit. Mac self-check cases first, then the Windows/Linux names.
/// </summary>
public class AppFormattingTests
{
    // --- Classification ------------------------------------------------------

    [Theory]
    // The Mac's own self-check.
    [InlineData("com.apple.Terminal", AppKind.Terminal)]
    [InlineData("com.jetbrains.intellij", AppKind.CodeEditor)]
    [InlineData("com.tinyspeck.slackmacgap", AppKind.Chat)]
    [InlineData("com.apple.mail", AppKind.Other)]
    [InlineData(null, AppKind.Other)]
    [InlineData("", AppKind.Other)]
    // Windows process names and paths.
    [InlineData("WindowsTerminal.exe", AppKind.Terminal)]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", AppKind.Terminal)]
    [InlineData("cmd.exe", AppKind.Terminal)]
    [InlineData("Code.exe", AppKind.CodeEditor)]
    [InlineData("Code - Insiders.exe", AppKind.CodeEditor)]
    [InlineData("Cursor.exe", AppKind.CodeEditor)]
    [InlineData("idea64.exe", AppKind.CodeEditor)]
    [InlineData("pycharm64.exe", AppKind.CodeEditor)]
    [InlineData("devenv.exe", AppKind.CodeEditor)]
    [InlineData("slack.exe", AppKind.Chat)]
    [InlineData("Discord.exe", AppKind.Chat)]
    [InlineData("Telegram.exe", AppKind.Chat)]
    [InlineData("ms-teams.exe", AppKind.Chat)]
    [InlineData("WINWORD.EXE", AppKind.Other)]
    [InlineData("chrome.exe", AppKind.Other)]
    // Linux WM_CLASS / Wayland app-ids.
    [InlineData("gnome-terminal-server", AppKind.Terminal)]
    [InlineData("org.gnome.Terminal", AppKind.Terminal)]
    [InlineData("konsole", AppKind.Terminal)]
    [InlineData("kitty", AppKind.Terminal)]
    [InlineData("code", AppKind.CodeEditor)]
    [InlineData("code-oss", AppKind.CodeEditor)]
    [InlineData("jetbrains-idea", AppKind.CodeEditor)]
    [InlineData("discord", AppKind.Chat)]
    [InlineData("telegram-desktop", AppKind.Chat)]
    [InlineData("org.telegram.desktop", AppKind.Chat)]
    [InlineData("code.desktop", AppKind.CodeEditor)]
    [InlineData("firefox", AppKind.Other)]
    // Never a substring match.
    [InlineData("codeblocks", AppKind.Other)]
    [InlineData("slacker", AppKind.Other)]
    public void Classifies(string? id, AppKind expected) =>
        Assert.Equal(expected, AppClassifier.Classify(id));

    [Fact]
    public void LayoutAllowedOnlyWhereListsBelong()
    {
        Assert.False(AppKind.Terminal.AllowsLayout());
        Assert.False(AppKind.CodeEditor.AllowsLayout());
        Assert.True(AppKind.Chat.AllowsLayout());
        Assert.True(AppKind.Other.AllowsLayout());
    }

    // --- Per-app style: layout and the closing period only, never a word -----

    [Theory]
    [InlineData(AppKind.Chat, "Sounds good, see you at 6.", "Sounds good, see you at 6")]
    [InlineData(AppKind.Chat, "আমি কালকে আসবো।", "আমি কালকে আসবো")]
    [InlineData(AppKind.Chat, "Are you coming?", "Are you coming?")]
    [InlineData(AppKind.Chat, "Done. Sending it now.", "Done. Sending it now.")]
    [InlineData(AppKind.Chat, "Wait for it...", "Wait for it...")]
    [InlineData(AppKind.Chat, "Apples, pears, etc.", "Apples, pears, etc.")]
    [InlineData(AppKind.Chat, "She moved to the U.S.", "She moved to the U.S.")]
    [InlineData(AppKind.Chat, "Hi team,\n\nThe build is green.", "Hi team,\n\nThe build is green.")]
    [InlineData(AppKind.CodeEditor, "Rename the variable to user count.", "Rename the variable to user count")]
    [InlineData(AppKind.Terminal, "git status\nthen push.", "git status then push")]
    [InlineData(AppKind.Terminal, "Fix the failing test.", "Fix the failing test")]
    [InlineData(AppKind.Other, "See you at 6.", "See you at 6.")]
    // Windows line endings are line breaks too.
    [InlineData(AppKind.Terminal, "git status\r\nthen push.", "git status then push")]
    [InlineData(AppKind.Chat, "Hi team,\r\nThe build is green.", "Hi team,\r\nThe build is green.")]
    [InlineData(AppKind.Other, "Line one\nline two", "Line one\nline two")]
    public void AppliesTheAppsStyle(AppKind kind, string input, string expected) =>
        Assert.Equal(expected, AppFormatter.Apply(kind, input));

    // --- Cursor context: a dictation into the middle of a sentence fits it ---

    private static bool Known(string w) => w is "send" or "the" or "and";

    [Theory]
    [InlineData("Send it today.", "and ", "send it today.")]
    [InlineData("Send it today.", "and", " send it today.")]
    [InlineData("Send it today.", "done. ", "Send it today.")]
    [InlineData("Send it today.", "done.", " Send it today.")]
    [InlineData("Send it today.", "", "Send it today.")]
    [InlineData("Send it today.", "ok\n", "Send it today.")]
    [InlineData("Sarah will call.", "and ", "Sarah will call.")]
    [InlineData("API keys rotate.", "the ", "API keys rotate.")]
    [InlineData("I agree.", "and ", "I agree.")]
    [InlineData("আমি আসবো", "ok", " আমি আসবো")]
    [InlineData("Send it today.", "(", "Send it today.")]
    [InlineData("Send it today.", "ok\r\n", "Send it today.")]
    [InlineData("Send it today.", null, "Send it today.")]
    public void FitsTheCursor(string text, string? before, string expected) =>
        Assert.Equal(expected, CursorContext.Fit(text, before, Known));

    [Fact]
    public void WithoutASpellCheckerTheCapitalStays_ButTheSpaceIsStillAdded()
    {
        Assert.Equal("Send it.", CursorContext.Fit("Send it.", "and "));
        Assert.Equal(" Send it.", CursorContext.Fit("Send it.", "and"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", false)]
    [InlineData("and ", true)]
    [InlineData("so,", true)]
    [InlineData("done. ", false)]
    [InlineData("ok\n", false)]
    [InlineData("(", false)]
    public void KnowsWhenItIsMidSentence(string? before, bool? expected) =>
        Assert.Equal(expected, CursorContext.IsMidSentence(before));
}
