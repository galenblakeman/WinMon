using System.Reflection;
using System.Runtime.InteropServices;
using MonCore.Monitoring;
using NUnit.Framework;

namespace MonCore.Tests;

[TestFixture]
public sealed class AssemblyBoundaryTests
{
    [TestCase(typeof(MonitorSession))]
    [TestCase(typeof(MonCore.Ai.AiProviderClient))]
    public void PortableAssembly_HasNoPlatformOrUiAssemblyReferencesAndNoNativeImports(Type portableType)
    {
        var assembly = portableType.Assembly;
        var references = assembly.GetReferencedAssemblies().Select(reference => reference.Name).ToArray();
        Assert.That(references, Has.None.Matches<string>(name =>
            name is not null && (name.StartsWith("Presentation", StringComparison.Ordinal) ||
                                 name.StartsWith("WindowsBase", StringComparison.Ordinal) ||
                                 name.StartsWith("System.Windows.Forms", StringComparison.Ordinal) ||
                                 name.StartsWith("System.Management", StringComparison.Ordinal) ||
                                 name.StartsWith("Avalonia", StringComparison.Ordinal) ||
                                 name.StartsWith("MonCore.Windows", StringComparison.Ordinal) ||
                                 name.StartsWith("WinMon", StringComparison.Ordinal))));

        var imports = assembly.GetTypes().SelectMany(type => type.GetMethods(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance))
            .Where(method => method.IsDefined(typeof(DllImportAttribute), false) ||
                             method.IsDefined(typeof(LibraryImportAttribute), false))
            .Select(method => $"{method.DeclaringType?.FullName}.{method.Name}");
        Assert.That(imports, Is.Empty);
    }
}