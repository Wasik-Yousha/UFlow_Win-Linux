using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

public class HotkeyMachineTests
{
    public static IEnumerable<object[]> Cases() =>
        HotkeySelfTest.Cases().Select(c => new object[] { c.Item1, c.Item2 });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Behaves(string name, bool ok) => Assert.True(ok, name);
}
