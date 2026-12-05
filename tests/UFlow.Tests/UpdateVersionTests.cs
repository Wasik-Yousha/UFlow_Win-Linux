using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

public class UpdateVersionTests
{
    [Theory]
    [InlineData("1.4.2", "1.4.1", true)]
    [InlineData("1.5", "1.4.9", true)]
    [InlineData("v0.5.0", "0.4.0", true)]
    [InlineData("1.4.1", "1.4.1", false)]
    [InlineData("1.4", "1.4.0", false)]
    [InlineData("1.4.0", "1.4.1", false)]
    [InlineData("models-v1", "0.4.0", false)]
    [InlineData("1.x", "0.1", false)]
    public void ComparesNumerically(string candidate, string current, bool newer) =>
        Assert.Equal(newer, UpdateVersion.IsNewer(candidate, current));

    [Fact]
    public void FindsTheRightChecksum()
    {
        var sums = "abc123  UFlow.exe\nDEF456  UFlow-linux-x64.tar.gz\n";
        Assert.Equal("def456", UpdateVersion.ChecksumFor(sums, "UFlow-linux-x64.tar.gz"));
        Assert.Equal("abc123", UpdateVersion.ChecksumFor(sums, "UFlow.exe"));
        Assert.Null(UpdateVersion.ChecksumFor(sums, "UFlow"));
    }
}
