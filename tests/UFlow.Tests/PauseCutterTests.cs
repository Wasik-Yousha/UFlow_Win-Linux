using UFlow.Core;
using Xunit;

namespace UFlow.Tests;

public class PauseCutterTests
{
    private static float[] Speech(double seconds, float amp = 0.2f)
    {
        var n = (int)(seconds * 16000);
        var a = new float[n];
        for (var i = 0; i < n; i++) a[i] = amp * MathF.Sin(i * 0.07f) * (0.6f + 0.4f * MathF.Sin(i * 0.0009f));
        return a;
    }

    private static float[] Silence(double seconds) => new float[(int)(seconds * 16000)];

    private static float[] Join(params float[][] parts) => parts.SelectMany(p => p).ToArray();

    [Fact]
    public void CutsInTheMiddleOfTheLastRealPause()
    {
        var a = Join(Speech(4), Silence(0.6), Speech(3), Silence(0.8), Speech(2));
        var cut = PauseCutter.FindCut(a, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3));
        Assert.NotNull(cut);
        var sec = cut!.Value / 16000.0;
        Assert.InRange(sec, 7.6 + 0.2, 7.6 + 0.6); // inside the second pause
    }

    [Fact]
    public void ShortGapsBetweenWordsAreNotPauses()
    {
        var a = Join(Speech(3), Silence(0.15), Speech(3), Silence(0.2), Speech(3));
        Assert.Null(PauseCutter.FindCut(a, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void APauseStillGoingAtTheEndIsNotCut()
    {
        var a = Join(Speech(5), Silence(1.0));
        Assert.Null(PauseCutter.FindCut(a, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void NeverCutsBeforeTheMinimumPiece()
    {
        var a = Join(Speech(1), Silence(0.8), Speech(5));
        Assert.Null(PauseCutter.FindCut(a, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void WorksOnAQuietMic()
    {
        var a = Join(Speech(4, 0.02f), Silence(0.7), Speech(3, 0.02f));
        Assert.NotNull(PauseCutter.FindCut(a, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void SilenceAloneHasNoCut() =>
        Assert.Null(PauseCutter.FindCut(Silence(10), TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3)));
}
