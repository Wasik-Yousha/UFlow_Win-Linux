using UFlow.Core.Audio;
using Xunit;

namespace UFlow.Tests;

public class SoundSynthTests
{
    public static IEnumerable<object[]> AllVoices => SoundSynth.Names.Select(n => new object[] { n });

    [Fact]
    public void VoiceNamesMatchTheSfxEnumInOrder() =>
        Assert.Equal(Enum.GetNames<Sfx>(), SoundSynth.Names);

    [Theory]
    [InlineData("RecordDown", 5292)] // 0.12 s
    [InlineData("StopDown", 3528)]   // 0.08 s
    [InlineData("KeyUp", 1984)]      // 0.045 s, truncated like Swift's Int(Double)
    [InlineData("TabSwitch", 1764)]  // 0.040 s
    [InlineData("Copy", 1411)]       // 0.032 s
    [InlineData("Add", 4410)]        // 0.10 s
    [InlineData("Delete", 5733)]     // 0.13 s
    [InlineData("Error", 8820)]      // 0.20 s
    public void LengthIsDurationTimesSampleRate(string name, int expected)
    {
        Assert.Equal(expected, SoundSynth.SampleCount(SoundSynth.VoiceFor(name)));
        Assert.Equal(expected, SoundSynth.RenderPcm16(name).Length);
    }

    [Theory]
    [MemberData(nameof(AllVoices))]
    public void StaysWithinFullScale(string name)
    {
        // Swift clamps to ±1 and scales by 32 000; the clamp may engage (Error's
        // square body plus noise starts above 1), but nothing exceeds full scale.
        var pcm = SoundSynth.RenderPcm16(name);
        Assert.All(pcm, s => Assert.InRange((int)s, -SoundSynth.FullScale, SoundSynth.FullScale));
    }

    [Theory]
    [MemberData(nameof(AllVoices))]
    public void IsAudibleAndAttacksFirst(string name)
    {
        var pcm = SoundSynth.RenderPcm16(name);
        var peak = pcm.Max(s => Math.Abs((int)s));
        Assert.InRange(peak, 8_000, SoundSynth.FullScale); // a click, not silence

        // The loudest moment is in the attack, not the tail.
        var peakAt = Array.FindIndex(pcm, s => Math.Abs((int)s) == peak);
        Assert.True(peakAt < pcm.Length / 2, $"{name} peaks at {peakAt}/{pcm.Length}");
    }

    [Theory]
    [MemberData(nameof(AllVoices))]
    public void EndsOnSilenceAfterTheFade(string name)
    {
        var pcm = SoundSynth.RenderPcm16(name);
        Assert.InRange((int)pcm[^1], -200, 200);
    }

    [Theory]
    [MemberData(nameof(AllVoices))]
    public void RenderIsDeterministic(string name) =>
        Assert.Equal(SoundSynth.RenderPcm16(name), SoundSynth.RenderPcm16(name));

    [Fact]
    public void VoicesDiffer()
    {
        var a = SoundSynth.RenderPcm16("Copy");
        var b = SoundSynth.RenderPcm16("TabSwitch");
        Assert.NotEqual(a.Take(1411), b.Take(1411));
    }

    [Fact]
    public void ErrorIsTheOnlySquareVoice() =>
        Assert.Equal(new[] { "Error" }, SoundSynth.Names.Where(n => SoundSynth.VoiceFor(n).Square));

    [Fact]
    public void PlaybackBufferCarriesTheMacVolume()
    {
        var pcm = SoundSynth.RenderPcm16("RecordDown");
        var f = SoundSynth.RenderForPlayback("RecordDown");
        Assert.Equal(pcm.Length, f.Length);
        var i = Array.FindIndex(pcm, s => Math.Abs((int)s) > 10_000);
        Assert.Equal(pcm[i] / 32768f * 0.35f, f[i], 6);
        Assert.All(f, x => Assert.InRange(x, -0.35f, 0.35f));
    }

    [Fact]
    public void NoiseIsUniformOnTheClosedUnitRange()
    {
        var g = new SoundSynth.SplitMix64(42);
        double min = 1, max = -1, sum = 0;
        const int n = 200_000;
        for (var i = 0; i < n; i++)
        {
            var x = g.NextInClosedRange(-1, 1);
            min = Math.Min(min, x); max = Math.Max(max, x); sum += x;
        }
        Assert.InRange(min, -1, -0.999);
        Assert.InRange(max, 0.999, 1);
        Assert.InRange(sum / n, -0.01, 0.01);
    }

    [Fact]
    public void WavHeaderMatchesSwiftLayout()
    {
        var pcm = SoundSynth.RenderPcm16("Copy");
        var wav = SoundSynth.Wav(pcm);
        Assert.Equal(44 + pcm.Length * 2, wav.Length);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(36 + pcm.Length * 2, BitConverter.ToInt32(wav, 4));
        Assert.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(wav, 8, 8));
        Assert.Equal(1, BitConverter.ToInt16(wav, 20));       // PCM
        Assert.Equal(1, BitConverter.ToInt16(wav, 22));       // mono
        Assert.Equal(44_100, BitConverter.ToInt32(wav, 24));
        Assert.Equal(88_200, BitConverter.ToInt32(wav, 28));
        Assert.Equal(16, BitConverter.ToInt16(wav, 34));
        Assert.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        Assert.Equal(pcm[100], BitConverter.ToInt16(wav, 44 + 200));
    }
}
