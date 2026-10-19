using UFlow.Platform;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// The second-launch channel replaced a Windows-only named event with a pipe
/// (the event threw PlatformNotSupportedException on Linux, so the app could
/// not start there at all). This pins the round trip `UFlow --toggle` relies on.
/// </summary>
public class SingleInstanceTests
{
    [Fact]
    public async Task SecondLaunchDeliversItsCommandToThePrimary()
    {
        using var primary = SingleInstance.AcquireOrSignal();
        Assert.True(primary.IsPrimary);
        var received = new TaskCompletionSource<string>();
        primary.WatchRequests(command => received.TrySetResult(command));

        using var second = SingleInstance.AcquireOrSignal(SingleInstance.ToggleCommand);

        Assert.False(second.IsPrimary);
        var done = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(received.Task, done);
        Assert.Equal(SingleInstance.ToggleCommand, await received.Task);
    }
}
