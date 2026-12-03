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

    /// <summary>
    /// Splits a whole recording (a voice note) into pieces no longer than
    /// <paramref name="maxPiece"/>, each cut at a pause where there is one and
    /// at the quietest moment otherwise. Long notes stay complete: the Mac's
    /// fix for "a long voice note loses its second half".
    /// </summary>
    public static List<(int Start, int End)> Split(float[] audio, TimeSpan maxPiece)
    {
        var pieces = new List<(int, int)>();
        var max = (int)(maxPiece.TotalSeconds * Rate);
        var start = 0;
        while (audio.Length - start > max)
        {
            var window = audio.AsSpan(start, max);
            var cut = FindCut(window, TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(maxPiece.TotalSeconds / 3))
                      ?? QuietestPoint(window, max / 2);
            pieces.Add((start, start + cut));
            start += cut;
        }
        if (audio.Length - start > Rate / 10) pieces.Add((start, audio.Length));
        return pieces;
    }

    private static int QuietestPoint(ReadOnlySpan<float> audio, int from)
    {
        var best = audio.Length - Frame;
        var bestEnergy = double.MaxValue;
        for (var f = from; f + Frame * 15 <= audio.Length; f += Frame)
        {
            double e = 0;
            foreach (var x in audio.Slice(f, Frame * 15)) e += x * x; // 300 ms
            if (e < bestEnergy) { bestEnergy = e; best = f + Frame * 7; }
        }
        return best;
    }
}
