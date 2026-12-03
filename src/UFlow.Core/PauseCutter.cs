namespace UFlow.Core;

/// <summary>
/// Finds where a long recording can be cut so each piece is transcribed
/// while the person is still talking (the Mac does this for long dictations:
/// letting go then only waits for the last few seconds). Cuts land in the
/// middle of a real pause, so no word is split.
/// </summary>
public static class PauseCutter
{
    public const int Rate = 16000;
    private const int Frame = Rate / 50; // 20 ms

    /// <summary>
    /// The sample index (relative to <paramref name="audio"/>) of the middle of
    /// the LAST pause of at least <paramref name="minPause"/> that starts after
    /// <paramref name="minPiece"/> of audio, or null when there is none.
    /// "Pause" is relative to this recording's own loudness, so a quiet mic and
    /// a loud one cut alike.
    /// </summary>
    public static int? FindCut(ReadOnlySpan<float> audio, TimeSpan minPause, TimeSpan minPiece)
    {
        var frames = audio.Length / Frame;
        if (frames < 10) return null;
        var rms = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            double sum = 0;
            var s = audio.Slice(f * Frame, Frame);
            foreach (var x in s) sum += x * x;
            rms[f] = (float)Math.Sqrt(sum / Frame);
        }

        var sorted = (float[])rms.Clone();
        Array.Sort(sorted);
        var loud = sorted[(int)(frames * 0.9)];
        if (loud < 0.003f) return null; // nothing but silence: nothing to cut
        var quiet = Math.Max(0.0015f, loud * 0.12f);

        var needFrames = (int)Math.Ceiling(minPause.TotalMilliseconds / 20);
        var firstFrame = (int)(minPiece.TotalSeconds * 50);
        int? best = null;
        var run = 0;
        for (var f = 0; f < frames; f++)
        {
            if (rms[f] <= quiet) run++;
            else
            {
                if (run >= needFrames && f - run >= firstFrame)
                    best = (f - run / 2) * Frame; // middle of the pause
                run = 0;
            }
        }
        // A pause still running at the end isn't closed yet: the person may
        // be mid-breath, and the tail is decoded at stop anyway.
        return best;
    }
}
