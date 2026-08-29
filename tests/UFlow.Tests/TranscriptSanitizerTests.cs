using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

public class TranscriptSanitizerTests
{
    private const char Esc = (char)0x1B;
    private const char Bell = (char)0x07;
    private const char Nul = (char)0x00;

    [Fact]
    public void PassesOrdinaryTextThrough() =>
        Assert.Equal("Hello, world!", TranscriptSanitizer.StripControlCharacters("Hello, world!"));

    [Fact]
    public void KeepsNewlinesAndTabs() =>
        Assert.Equal("line one\n\tindented", TranscriptSanitizer.StripControlCharacters("line one\n\tindented"));

    [Fact]
    public void StripsAnsiEscapeSequence() =>
        Assert.Equal("[31mred[0m", TranscriptSanitizer.StripControlCharacters($"{Esc}[31mred{Esc}[0m"));

    [Fact]
    public void StripsBell() =>
        Assert.Equal("beforeafter", TranscriptSanitizer.StripControlCharacters($"before{Bell}after"));

    [Fact]
    public void StripsNul() =>
        Assert.Equal("a b", TranscriptSanitizer.StripControlCharacters($"a{Nul} b"));
}
