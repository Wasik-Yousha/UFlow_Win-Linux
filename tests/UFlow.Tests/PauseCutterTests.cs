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

public class PauseSplitTests
{
    [Fact]
    public void LongAudioSplitsIntoBoundedPiecesCoveringEverything()
    {
        var rnd = new Random(1);
        var parts = new List<float>();
        for (var i = 0; i < 12; i++)
        {
            parts.AddRange(Enumerable.Range(0, 16000 * (5 + i % 4)).Select(n => 0.2f * MathF.Sin(n * 0.05f)));
            parts.AddRange(new float[16000 / 2]);
        }
        var audio = parts.ToArray();
        var pieces = PauseCutter.Split(audio, TimeSpan.FromSeconds(25));
        Assert.True(pieces.Count >= 3);
        Assert.Equal(0, pieces[0].Start);
        Assert.Equal(audio.Length, pieces[^1].End);
        for (var i = 1; i < pieces.Count; i++) Assert.Equal(pieces[i - 1].End, pieces[i].Start);
        Assert.All(pieces, p => Assert.True(p.End - p.Start <= 25 * 16000));
    }

    [Fact]
    public void ContinuousSpeechStillGetsCut()
    {
        var audio = Enumerable.Range(0, 16000 * 70).Select(n => 0.2f * MathF.Sin(n * 0.05f)).ToArray();
        var pieces = PauseCutter.Split(audio, TimeSpan.FromSeconds(25));
        Assert.Equal(audio.Length, pieces[^1].End);
        Assert.All(pieces, p => Assert.True(p.End - p.Start <= 25 * 16000));
    }
}
