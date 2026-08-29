using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// `SelfCheck.Run()` ships inside the exe and is the thing that's supposed to
/// prove the app works on a real Windows box. It had zero test coverage of
/// its own, which is exactly how a sequencing bug in its scripted key events
/// (missing a Y key-up between two checks, leaving stale "trigger held"
/// state) went undetected until it failed on real CI — the xunit chord tests
/// never exercised the self-check's own event sequence, only the state
/// machine directly. This pins the whole battery to actually pass.
/// </summary>
public class SelfCheckTests
{
    [Fact]
    public void AllChecksPass()
    {
        var originalOut = Console.Out;
        try
        {
            Console.SetOut(TextWriter.Null);
            Assert.Equal(0, SelfCheck.Run());
        }
        finally
        {
            Console.SetOut(originalOut);
        }
    }
}
