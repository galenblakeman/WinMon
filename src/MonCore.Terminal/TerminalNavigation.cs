namespace MonCore.Terminal;

/// <summary>Selection and viewport behavior shared by interactive terminal tables.</summary>
public static class TerminalNavigation
{
    public static (string? SelectedKey, int Offset) Reconcile(IReadOnlyList<TerminalRow> rows,
        string? selectedKey, int offset, int pageSize)
    {
        var selected = -1;
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Key == selectedKey)
            {
                selected = i;
                break;
            }
        if (selected < 0)
        {
            selected = rows.Count == 0 ? -1 : 0;
            selectedKey = selected < 0 ? null : rows[0].Key;
        }

        offset = Math.Clamp(offset, 0, Math.Max(0, rows.Count - pageSize));
        if (selected < offset) offset = Math.Max(0, selected);
        if (selected >= offset + pageSize) offset = selected - pageSize + 1;
        return (selectedKey, offset);
    }

    public static (string? SelectedKey, int Offset) Move(IReadOnlyList<TerminalRow> rows,
        string? selectedKey, int offset, int pageSize, int delta)
    {
        if (rows.Count == 0) return (selectedKey, Math.Max(0, offset + delta));
        var index = -1;
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Key == selectedKey)
            {
                index = i;
                break;
            }
        index = Math.Clamp(index + delta, 0, rows.Count - 1);
        return (rows[index].Key, Math.Clamp(offset, Math.Max(0, index - pageSize + 1), index));
    }
}
