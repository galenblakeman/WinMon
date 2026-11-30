namespace WinMon.Preferences;

/// <summary>Shared Activity limits. Zero means all available entries.</summary>
internal static class TopCountChoices
{
    internal static IReadOnlyList<int> Counts { get; } = Array.AsReadOnly(new[] { 5, 10, 15, 20, 50, 0 });

    internal static bool IsSupported(int count)
    {
        return count is 0 or 5 or 10 or 15 or 20 or 50;
    }

    internal static IEnumerable<T> Limit<T>(IEnumerable<T> entries, int count)
    {
        return count == 0 ? entries : entries.Take(count);
    }
}
