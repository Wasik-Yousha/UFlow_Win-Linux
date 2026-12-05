namespace UFlow.Core;

/// <summary>Release-version arithmetic, ported from the Mac's UpdateChecker.</summary>
public static class UpdateVersion
{
    /// <summary>Numeric, part by part ("1.4.2" &gt; "1.4.1", "1.5" &gt; "1.4.9").
    /// A tag that isn't a version is never newer.</summary>
    public static bool IsNewer(string candidate, string current)
    {
        var a = Parts(candidate);
        var b = Parts(current);
        if (a is null || b is null) return false;
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var x = i < a.Length ? a[i] : 0;
            var y = i < b.Length ? b[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }

    /// <summary>"v1.2.3" → "1.2.3".</summary>
    public static string FromTag(string tag) => tag.TrimStart('v', 'V');

    /// <summary>The hash for <paramref name="fileName"/> in a SHA256SUMS file
    /// ("hash  name" or "hash *name" lines), or null.</summary>
    public static string? ChecksumFor(string sums, string fileName) =>
        sums.Split('\n')
            .Select(l => l.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].Trim().TrimStart('*') == fileName)
            .Select(p => p[0].ToLowerInvariant())
            .FirstOrDefault();

    private static int[]? Parts(string v)
    {
        var p = FromTag(v).Split('.');
        var r = new int[p.Length];
        for (var i = 0; i < p.Length; i++)
            if (!int.TryParse(p[i], out r[i])) return null;
        return p.Length == 0 ? null : r;
    }
}
