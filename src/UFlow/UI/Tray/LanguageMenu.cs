using Avalonia.Controls;
using UFlow.Core.Bangla;

namespace UFlow.UI.Tray;

/// <summary>
/// Tray → Language: the Mac's menu-bar Language section (one click from any
/// app), as a submenu of radio items.
/// </summary>
public static class LanguageMenu
{
    /// <returns>The "Language" item, and an action that re-checks the current
    /// mode (after a change made in Settings).</returns>
    public static (NativeMenuItem Item, Action Refresh) Build(Func<LanguageMode> current, Action<LanguageMode> choose)
    {
        var submenu = new NativeMenu();
        var items = new List<(LanguageMode Mode, NativeMenuItem Item)>();
        foreach (var mode in LanguageModes.All)
        {
            var item = new NativeMenuItem(mode.Label())
            {
                ToggleType = NativeMenuItemToggleType.Radio,
                IsChecked = current() == mode,
            };
            var m = mode;
            item.Click += (_, _) => choose(m);
            submenu.Items.Add(item);
            items.Add((mode, item));
        }
        // Checks follow the setting however it changed (Settings, or here).
        submenu.Opening += (_, _) => Refresh(items, current());
        var root = new NativeMenuItem("Language") { Menu = submenu };
        return (root, () => Refresh(items, current()));
    }

    private static void Refresh(List<(LanguageMode Mode, NativeMenuItem Item)> items, LanguageMode now)
    {
        foreach (var (mode, item) in items) item.IsChecked = mode == now;
    }
}
