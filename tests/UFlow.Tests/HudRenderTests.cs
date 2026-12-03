using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using UFlow.Core;
using UFlow.UI;
using UFlow.UI.Hud;
using Xunit;

namespace UFlow.Tests;

/// <summary>Renders the recorder bar in each phase and appearance. Set
/// UFLOW_SNAPSHOT_DIR to keep the PNGs for a visual check against
/// reference/macos/hud-*.png.</summary>
public class HudRenderTests
{
    [AvaloniaTheory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void HudDrawsEveryPhase(bool dark, bool transcribing)
    {
        Tok.IsDark = dark;
        var hud = new HudWindow();
        hud.ShowForRecording(DateTimeOffset.UtcNow.AddSeconds(-7));
        var rnd = new Random(3);
        for (var i = 0; i < 60; i++) hud.PushLevel((float)(0.2 + 0.6 * rnd.NextDouble()));
        if (transcribing) hud.ShowTranscribing();
        var frame = hud.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("UFLOW_SNAPSHOT_DIR") is { Length: > 0 } dir)
            frame!.Save(Path.Combine(dir, $"hud-{(dark ? "dark" : "light")}-{(transcribing ? "transcribing" : "rec")}.png"));
        hud.Close();
    }
}
