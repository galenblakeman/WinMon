using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Diagnostics;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    [Test]
    public void ConnectionPinDiagnosticReturnsNullForAnEmptyVisualTree()
    {
        var find = ConnectionsScenarioPinFinder(PinOwner());
        var root = new Grid();
        Assert.That(find(root), Is.Null);
        Assert.That(root.Children, Is.Empty);
    }

    [TestCase("not-button")]
    [TestCase("null-context")]
    [TestCase("wrong-context")]
    [TestCase("no-owner")]
    [TestCase("different-pid")]
    [TestCase("different-lifetime")]
    public void ConnectionPinDiagnosticRejectsNonOwnersAndDifferentProcessLifetimes(string partition)
    {
        var owner = PinOwner();
        var find = ConnectionsScenarioPinFinder(owner);
        var candidateOwner = partition switch
        {
            "different-pid" => owner with { ProcessId = owner.ProcessId - 1 },
            "different-lifetime" => owner with { CreationTicks = owner.CreationTicks + 1 },
            "no-owner" => null,
            _ => owner
        };
        var context = partition == "null-context" ? null :
            partition == "wrong-context" ? new object() : PinRow(candidateOwner);
        FrameworkElement candidate = partition == "not-button" ? new Border() : new Button();
        candidate.DataContext = context;
        var root = new Grid();
        root.Children.Add(candidate);

        Assert.That(find(root), Is.Null);

        Assert.That(root.Children.Count, Is.EqualTo(1));
        Assert.That(candidate.DataContext, Is.SameAs(context));
    }

    [TestCase("same")]
    [TestCase("renamed")]
    [TestCase("hidden")]
    [TestCase("disabled")]
    [TestCase("other-button-name")]
    public void ConnectionPinDiagnosticMatchesIdentityWithoutAddingNameVisibilityOrEnabledRules(string partition)
    {
        var owner = PinOwner();
        var find = ConnectionsScenarioPinFinder(owner);
        var candidate = new Button
        {
            Name = partition == "other-button-name" ? "OwnedOtherAction" : "OwnedPin",
            DataContext =
                PinRow(partition == "renamed" ? owner with { Name = "renamed owner", CpuPercent = 99 } : owner),
            Visibility = partition == "hidden" ? Visibility.Collapsed : Visibility.Visible,
            IsEnabled = partition != "disabled"
        };

        Assert.That(find(candidate), Is.SameAs(candidate));

        Assert.That(candidate.Name, Is.EqualTo(partition == "other-button-name" ? "OwnedOtherAction" : "OwnedPin"));
        Assert.That(candidate.Visibility,
            Is.EqualTo(partition == "hidden" ? Visibility.Collapsed : Visibility.Visible));
        Assert.That(candidate.IsEnabled, Is.EqualTo(partition != "disabled"));
    }

    [Test]
    public void ConnectionPinDiagnosticKeepsDepthFirstOrderAndFallsBackToTheNextMatchingBranch()
    {
        var owner = PinOwner();
        var find = ConnectionsScenarioPinFinder(owner);
        var first = new Button { DataContext = PinRow(owner) };
        var later = new Button { DataContext = PinRow(owner) };
        var firstBranch = new Border { Child = first };
        var root = new Grid();
        root.Children.Add(new Border { Child = new Button { DataContext = new object() } });
        root.Children.Add(firstBranch);
        root.Children.Add(later);

        Assert.That(find(root), Is.SameAs(first));
        Assert.That(firstBranch.Child, Is.SameAs(first));
        firstBranch.Child = null;
        Assert.That(find(root), Is.SameAs(later));
        Assert.That(root.Children.Count, Is.EqualTo(3));
    }

    [Test]
    public void ConnectionPinDiagnosticPreservesTheOriginalNullTreeFailure()
    {
        var find = ConnectionsScenarioPinFinder(PinOwner());
        Assert.Throws<ArgumentNullException>(() => find(null!));
    }

    private static ProcessUsage PinOwner()
    {
        return new ProcessUsage(int.MaxValue - 40, 100, "owned diagnostic process", 0);
    }

    private static ConnectionDisplayRow PinRow(ProcessUsage? owner)
    {
        // As in existing row tests, finish the lifetime-checked icon lookup before observing the row.
        if (owner is not null) FinishWindowCheck(ProcessIconProvider.GetAsync(owner));
        var row = new ConnectionDisplayRow("owned-row");
        row.UpdateGroup(new("owned-row", owner, owner is null ? [] : [owner], [], ConnectionNetworkSummary.Disabled,
            new ConnectionTrafficSummary(0, 0, false, false, 0)), false, owner is null ? "owned unavailable process" : null);
        return row;
    }

    private static Func<DependencyObject, Button?> ConnectionsScenarioPinFinder(ProcessUsage owner)
    {
        var find = (typeof(WindowDiagnostics).GetMethod("FindConnectionsScenarioPinButton",
                        BindingFlags.Static | BindingFlags.NonPublic)
                    ?? throw new InvalidOperationException("Missing Connections scenario pin search"))
            .CreateDelegate<Func<DependencyObject, ProcessUsage, Button?>>();
        return parent => find(parent, owner);
    }

    private static T CapturedDiagnostic<T>(string parent, string local, MainWindow window, ProcessUsage? process = null)
        where T : Delegate
    {
        var method = typeof(WindowDiagnostics).GetNestedTypes(BindingFlags.NonPublic)
            .SelectMany(type => type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                                                BindingFlags.DeclaredOnly))
            .Single(value => value.Name.StartsWith($"<{parent}>g__{local}|", StringComparison.Ordinal));
        var closure = Activator.CreateInstance(method.DeclaringType!, true)!;
        foreach (var field in method.DeclaringType!.GetFields(BindingFlags.Instance | BindingFlags.Public |
                                                              BindingFlags.NonPublic))
            if (field.FieldType == typeof(MainWindow)) field.SetValue(closure, window);
            else if (field.FieldType == typeof(ProcessUsage)) field.SetValue(closure, process);
        return (T)method.CreateDelegate(typeof(T), closure);
    }
}