using Avalonia;
using Avalonia.Headless;
using UFlow;

[assembly: Avalonia.Headless.AvaloniaTestApplication(
    typeof(UFlow.Tests.TestAppBuilder))]

namespace UFlow.Tests;

/// <summary>
/// Headless Avalonia host for the UI smoke tests. Skia is enabled and headless
/// drawing disabled so CaptureRenderedFrame actually rasterises — otherwise the
/// tests would only prove the window constructs, not that it draws.
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
