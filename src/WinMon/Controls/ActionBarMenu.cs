using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace WinMon.Controls;

internal static class ActionBarMenu
{
    internal static ContextMenu Create()
    {
        var menu = new ContextMenu();
        menu.SetResourceReference(Control.BackgroundProperty, "Raised");
        menu.SetResourceReference(Control.ForegroundProperty, "Text");
        return menu;
    }

    internal static ContextMenu? WithItems(ContextMenu menu)
    {
        if (menu.Items.Count > 0 && menu.Items[menu.Items.Count - 1] is Separator)
            menu.Items.RemoveAt(menu.Items.Count - 1);
        return menu.Items.Count > 0 ? menu : null;
    }

    internal static void Open(Button button, ContextMenu? menu)
    {
        if (menu is null) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }
}
