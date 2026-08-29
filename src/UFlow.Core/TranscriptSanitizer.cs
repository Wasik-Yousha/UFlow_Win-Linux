namespace UFlow.Core;

/// <summary>
/// Last line of defense before a transcript reaches history or gets pasted:
/// a stray control/escape character — from the engine or from a dictionary
/// replacement — could do something clever wherever it lands, terminal
/// emulators especially.
/// </summary>
public static class TranscriptSanitizer
{
    /// <summary>Keeps newline and tab; drops every other control character.</summary>
    public static string StripControlCharacters(string s)
    {
        var hasControl = false;
        foreach (var c in s)
        {
            if (char.IsControl(c) && c != '\n' && c != '\t') { hasControl = true; break; }
        }
        if (!hasControl) return s;

        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (!char.IsControl(c) || c == '\n' || c == '\t') sb.Append(c);
        }
        return sb.ToString();
    }
}
