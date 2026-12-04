using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using UFlow.UI;
using UFlow.UI.Hud;
using Xunit;

namespace UFlow.Tests;

/// <summary>
/// Renders the recorder bar in each phase and appearance. Set
/// UFLOW_SNAPSHOT_DIR to keep the PNGs for a visual check against
/// reference/macos/hud-*.png (those are 2x; compare at 2x).
/// </summary>
public class HudRenderTests
{
    public enum State { Recording, Transcribing, Mode, ModeBangla }

    [AvaloniaTheory]
    [InlineData(false, State.Recording)]
    [InlineData(true, State.Recording)]
    [InlineData(false, State.Transcribing)]
    [InlineData(true, State.Transcribing)]
    [InlineData(false, State.Mode)]
    [InlineData(true, State.Mode)]
    [InlineData(false, State.ModeBangla)]
    [InlineData(true, State.ModeBangla)]
    public void HudDrawsEveryPhase(bool dark, State state)
    {
        Tok.IsDark = dark;
        HudWindow.AnimateFades = false;
        var start = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        // The counter reads 01:22 and the lamp is on a lit half of its blink.
        var now = start.AddSeconds(82.6);
        var hud = new HudWindow { Now = () => now };
        hud.SetModeLabel(state switch
        {
            State.Mode => "Bangla",
            State.ModeBangla => "EN+বাংলা",
            _ => null,
        });
        hud.ShowForRecording(start);

        // The Mac's own snapshot trace (0.2 + 0.6·|sin(i/3)| on its dB scale),
        // fed as the linear levels the capture reports: three reports 34 ms
        // apart per bar, then one more to let the last bar's ease finish.
        float Linear(int i) =>
            (float)(4 * Math.Pow(10, ((0.2 + 0.6 * Math.Abs(Math.Sin(i / 3.0))) * 50 - 50) / 20));
        for (var i = 0; i < Tok.L.HudBarCount; i++)
            for (var r = 0; r < 3; r++)
            {
                now = now.AddMilliseconds(34);
                hud.PushLevel(Linear(i));
            }
        now = now.AddMilliseconds(70);
        hud.PushLevel(Linear(Tok.L.HudBarCount));

        if (state == State.Transcribing)
        {
            hud.ShowTranscribing();
            // Mid-sweep: the hump a little left of centre, as on the Mac.
            now = now.AddSeconds(Tok.M.LampBlink * 2 * 0.42);
            hud.ShowTranscribing();
        }

        Assert.True(hud.IsVisible);

        // The headless capture can hand back the frame from before the latest
        // change, so take it twice and keep the second.
        hud.CaptureRenderedFrame();
        var frame = hud.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("UFLOW_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            var name = state switch
            {
                State.Recording => "rec",
                State.Transcribing => "transcribing",
                State.Mode => "mode",
                _ => "mode-bangla",
            };
            frame!.Save(Path.Combine(dir, $"hud-{(dark ? "dark" : "light")}-{name}.png"));
        }
        hud.HideBar();
        Assert.False(hud.IsVisible);
        hud.Close();
    }

    [AvaloniaTheory]
    [InlineData(20)]
    [InlineData(34)]
    [InlineData(40)]
    [InlineData(50)]
    [InlineData(100)]
    [InlineData(250)]
    public void TraceFollowsTheLevelAtAnyReportSpacing(int spacingMs)
    {
        var now = DateTimeOffset.UnixEpoch;
        var well = new HudWell();
        well.Reset(now);
        var expected = HudWindow.ToMeterScale(0.2f);
        // Two seconds of steady speech, reported at this spacing.
        for (var t = spacingMs; t <= 2000; t += spacingMs)
        {
            now = now.AddMilliseconds(spacingMs);
            well.Push(0.2f, now);
        }
        // The newest bars are up (not stuck on the baseline waiting for a
        // report that never comes) and settled at the level.
        Assert.InRange(well.Shown[^1], expected * 0.6, expected + 1e-6);
        Assert.InRange(well.Shown[^2], expected - 0.01, expected + 0.01);
        // A bar enters with the first report at least ~100 ms after the last
        // one, so about the Mac's 10 a second whatever the spacing.
        var barPeriod = spacingMs * (int)Math.Ceiling(95.0 / spacingMs);
        var bars = Math.Min(Tok.L.HudBarCount, 2000 / barPeriod);
        Assert.InRange(well.Shown.Count(v => v > 0.01), bars - 1, Math.Min(Tok.L.HudBarCount, bars + 1));
    }

    [Fact]
    public void LevelMapsOntoTheMacDecibelScale()
    {
        Assert.Equal(0, HudWindow.ToMeterScale(0f), 3);
        // Full scale of the port's meter (RMS 0.25) is -12 dBFS on the Mac's.
        Assert.Equal(0.759, HudWindow.ToMeterScale(1f), 3);
        Assert.InRange(HudWindow.ToMeterScale(0.2f), 0.45, 0.5);
    }

    [Fact]
    public void TranscribingSweepNeverReachesTheRedZone()
    {
        for (var p = 0.0; p <= 1.0; p += 0.01)
            Assert.All(HudWindow.Hump(p), l => Assert.InRange(l, 0, HudWell.OverloadPoint + 1e-9));
    }
}
