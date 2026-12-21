using System.Windows;
using System.Windows.Media;

namespace WinMon.Tests;

/// <summary>Depth-first searches of a WPF tree, including the root.</summary>
internal static class TestTree
{
    internal static IEnumerable<T> Logical<T>(object? root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        if (root is not DependencyObject parent) yield break;
        foreach (var child in LogicalTreeHelper.GetChildren(parent))
        foreach (var nested in Logical<T>(child))
            yield return nested;
    }

    internal static IEnumerable<T> Visual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        foreach (var nested in Visual<T>(VisualTreeHelper.GetChild(root, index)))
            yield return nested;
    }
}
