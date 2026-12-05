using System.Text.RegularExpressions;

namespace UFlow.Core.Text;

/// <summary>
/// How the text should look in the app it lands in, decided from the app that
/// was in front when the dictation began. Port of the Mac's <c>AppStyle</c>
/// (CleanupPipeline.swift). Never changes a word: only layout (line breaks)
/// and the closing period.
/// </summary>
public enum AppKind
{
    /// <summary>The Mac's <c>.standard</c>: mail, notes, docs, browsers, and any
    /// app that is unknown or not listed. Text is left exactly as it is.</summary>
    Other = 0,
    /// <summary>One-line messages lose the closing period, as people type them.</summary>
    Chat,
    /// <summary>The Mac's <c>.code</c>: no lists or paragraphs, and no closing period on a one-liner.</summary>
    CodeEditor,
    /// <summary>As <see cref="CodeEditor"/>, and never a line break: in a shell
    /// without bracketed paste a pasted newline runs whatever came before it.</summary>
    Terminal,
}

/// <summary>Maps the foreground app to an <see cref="AppKind"/>.</summary>
public static class AppClassifier
{
    // --- The Mac's lists, verbatim (bundle identifiers). ---------------------

    private static readonly string[] MacTerminals =
    [
        "com.apple.Terminal", "com.googlecode.iterm2", "com.mitchellh.ghostty", "dev.warp.Warp-Stable",
        "dev.warp.Warp", "net.kovidgoyal.kitty", "org.alacritty", "io.alacritty", "com.github.wez.wezterm",
        "co.zeit.hyper",
    ];
    private static readonly string[] MacEditors =
    [
        "com.microsoft.VSCode", "com.microsoft.VSCodeInsiders", "com.vscodium", "com.todesktop.230313mzl4w4u92",
        "com.exafunction.windsurf", "dev.zed.Zed", "dev.zed.Zed-Preview", "com.apple.dt.Xcode",
        "com.sublimetext.4", "com.sublimetext.3", "com.panic.Nova", "com.google.android.studio",
    ];
    private static readonly string[] MacChats =
    [
        "com.tinyspeck.slackmacgap", "net.whatsapp.WhatsApp", "com.apple.MobileSMS", "com.hnc.Discord",
        "ru.keepcoder.Telegram", "org.telegram.desktop", "com.facebook.archon", "com.microsoft.teams2",
        "com.microsoft.teams", "org.whispersystems.signal-desktop",
    ];

    // --- The same apps (and their obvious peers) on Windows and Linux. -------
    // Windows: process image name without ".exe". Linux: X11 WM_CLASS
    // (instance or class) or Wayland app-id. All compared case-insensitively.

    private static readonly string[] OtherTerminals =
    [
        // Windows
        "WindowsTerminal", "wt", "OpenConsole", "conhost", "cmd", "powershell", "pwsh", "mintty",
        "ConEmu", "ConEmu64", "Cmder", "putty", "kitty", "MobaXterm", "Tabby", "Hyper", "warp",
        "alacritty", "wezterm", "wezterm-gui", "ghostty",
        // Linux
        "gnome-terminal", "gnome-terminal-server", "org.gnome.Terminal", "org.gnome.Console", "kgx",
        "org.gnome.Ptyxis", "ptyxis", "konsole", "org.kde.konsole", "yakuake", "org.kde.yakuake",
        "xterm", "uxterm", "urxvt", "rxvt", "rxvt-unicode", "st", "st-256color", "terminator", "tilix",
        "com.gexperts.Tilix", "xfce4-terminal", "lxterminal", "mate-terminal", "qterminal",
        "deepin-terminal", "terminology", "guake", "tilda", "sakura", "foot", "footclient",
        "org.wezfurlong.wezterm", "com.raggesilver.BlackBox", "blackbox", "cool-retro-term",
        "dev.warp.Warp", "warp-terminal", "tabby",
    ];
    private static readonly string[] OtherEditors =
    [
        // Windows
        "Code", "Code - Insiders", "VSCodium", "Cursor", "Windsurf", "Zed", "sublime_text", "subl",
        "devenv", "notepad++", "fleet",
        // Linux
        "code-oss", "code-insiders", "codium", "com.visualstudio.code", "com.visualstudio.code-oss",
        "com.vscodium.codium", "dev.zed.Zed", "zed-editor", "zeditor", "com.sublimetext.three",
        "android-studio", "org.gnome.Builder", "gnome-builder",
    ];
    /// <summary>JetBrains IDE launchers on Windows: "idea64.exe", "pycharm64.exe" and so on.
    /// Android Studio ships as "studio64.exe".</summary>
    private static readonly string[] JetBrainsExecutables =
    [
        "idea", "pycharm", "webstorm", "rider", "clion", "goland", "phpstorm", "rubymine", "datagrip",
        "dataspell", "rustrover", "aqua", "studio",
    ];
    private static readonly string[] OtherChats =
    [
        // Windows
        "slack", "Discord", "DiscordPTB", "DiscordCanary", "Telegram", "WhatsApp", "Signal", "Teams",
        "ms-teams", "msteams", "Messenger",
        // Linux
        "com.slack.Slack", "com.discordapp.Discord", "discord-ptb", "discord-canary", "telegram-desktop",
        "TelegramDesktop", "org.telegram.desktop", "signal-desktop", "org.signal.Signal",
        "whatsapp-for-linux", "com.github.eneshecan.WhatsAppForLinux", "teams-for-linux",
        "com.github.IsmaelMartinez.teams_for_linux",
    ];

    private static readonly HashSet<string> Terminals = new(MacTerminals.Concat(OtherTerminals), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Editors = new(MacEditors.Concat(OtherEditors), StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> JetBrains = new(JetBrainsExecutables, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Chats = new(MacChats.Concat(OtherChats), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Classifies a macOS bundle id, a Windows process name or path
    /// ("Code.exe", @"C:\…\WindowsTerminal.exe"), or a Linux WM_CLASS / Wayland
    /// app-id ("gnome-terminal-server", "org.gnome.Terminal", "jetbrains-idea").
    /// Exact names only, never substrings. Precedence: terminal, then code
    /// editor, then chat. Null, empty or unlisted is <see cref="AppKind.Other"/>.
    /// </summary>
    public static AppKind Classify(string? processOrAppId)
    {
        if (string.IsNullOrWhiteSpace(processOrAppId)) return AppKind.Other;
        var id = processOrAppId.Trim();
        var slash = id.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) id = id[(slash + 1)..];
        // As given first: "org.telegram.desktop" is a real app-id, not a .desktop file.
        var kind = ClassifyName(id);
        if (kind != AppKind.Other) return kind;
        foreach (var suffix in (string[])[".exe", ".desktop"])
            if (id.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return ClassifyName(id[..^suffix.Length].Trim());
        return AppKind.Other;
    }

    private static AppKind ClassifyName(string id)
    {
        if (id.Length == 0) return AppKind.Other;
        if (Terminals.Contains(id)) return AppKind.Terminal;
        if (Editors.Contains(id)
            || id.StartsWith("com.jetbrains.", StringComparison.OrdinalIgnoreCase)  // Mac bundle ids
            || id.StartsWith("jetbrains-", StringComparison.OrdinalIgnoreCase)      // Linux WM_CLASS
            || JetBrains.Contains(id.EndsWith("64", StringComparison.Ordinal) ? id[..^2] : id))
            return AppKind.CodeEditor;
        if (Chats.Contains(id)) return AppKind.Chat;
        return AppKind.Other;
    }
}

/// <summary>The per-app rules, applied to finished text.</summary>
public static class AppFormatter
{
    /// <summary>
    /// Whether a clean-up step may lay the text out as lists and paragraphs.
    /// On the Mac this is the only "no lists" rule: it is handed to the LLM
    /// clean-up (<c>layout: false</c>) and nothing flattens lists afterwards.
    /// </summary>
    public static bool AllowsLayout(this AppKind kind) => kind is AppKind.Other or AppKind.Chat;

    private static readonly Regex LineBreak = new(@"[ \t]*(?:\r\n|\r|\n)\s*", RegexOptions.CultureInvariant);
    private static readonly Regex InnerSentenceEnd = new(@"[.!?।]\s", RegexOptions.CultureInvariant);

    private static readonly HashSet<string> Abbreviations = new(StringComparer.Ordinal)
    {
        "etc", "vs", "inc", "ltd", "co", "jr", "sr", "dr", "mr", "mrs", "ms", "st", "approx", "no",
    };

    /// <summary>
    /// Terminal: every line break (and the blanks around it) becomes one space.
    /// Terminal, code editor and chat: a one-line, one-sentence text loses its
    /// closing period. Other: unchanged.
    /// </summary>
    public static string Apply(AppKind kind, string text)
    {
        if (kind == AppKind.Other) return text;
        var output = text;
        // The Mac matches "\n" only; "\r\n" and "\r" are added for Windows text.
        if (kind == AppKind.Terminal) output = LineBreak.Replace(output, " ");
        return DroppingClosingPeriod(output);
    }

    /// <summary>
    /// "Sounds good." → "Sounds good", for a single sentence on a single line.
    /// Kept: questions and exclamations, ellipses, abbreviations ("etc.",
    /// "U.S."), and anything with more than one sentence or line.
    /// </summary>
    public static string DroppingClosingPeriod(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0) return text;
        var last = trimmed[^1];
        if ((last != '.' && last != '।') || trimmed.Contains('\n') || trimmed.Contains('\r')) return text;
        var body = trimmed[..^1];
        if (body.Length == 0) return text;
        var before = body[^1];
        if (!(TextChars.IsLetter(before) || TextChars.IsNumber(before))) return text;
        // Another sentence end inside means more than one sentence.
        if (InnerSentenceEnd.IsMatch(body)) return text;
        var space = body.LastIndexOf(' ');
        var lastWord = space >= 0 ? body[(space + 1)..] : body;
        if (lastWord.Contains('.') || Abbreviations.Contains(lastWord.ToLowerInvariant())) return text;
        return body;
    }
}
