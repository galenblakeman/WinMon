using System.Security;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MonCore.Windows.Monitoring;

/// <summary>Lists startup tasks declared by the packaged apps registered for the current user.</summary>
internal static class WindowsPackagedStartup
{
    private const string AppModel =
        @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\";

    /// <summary>Returns false when the package list or an app's manifest or state could not be read.</summary>
    internal static bool Read(List<WindowsStartupRegistration> entries)
    {
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(AppModel + @"Repository\Packages", false);
            if (packages is null) return false;
            var complete = true;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var fullName in packages.GetSubKeyNames())
                try
                {
                    using var package = packages.OpenSubKey(fullName, false);
                    if (package?.GetValue("PackageRootFolder") is not string root) continue;
                    var manifest = Path.Combine(root, "AppxManifest.xml");
                    using var stream = File.OpenRead(manifest);
                    foreach (var entry in Parse(stream, fullName, root, package.GetValue("DisplayName") as string,
                                 ReadState))
                        if (seen.Add(FamilyName(fullName) + entry.Location[fullName.Length..])) entries.Add(entry);
                }
                // Bundles and resource packages have no app manifest, and removed packages have no folder.
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                }
                catch (Exception ex) when (IsReadFailure(ex))
                {
                    complete = false;
                }

            return complete;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }
    }

    internal static IEnumerable<WindowsStartupRegistration> Parse(Stream manifest, string fullName, string root,
        string? packageName, Func<string, string, int?> readState)
    {
        using var reader = XmlReader.Create(manifest,
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var document = XDocument.Load(reader);
        foreach (var extension in document.Descendants().Where(element =>
                     element.Name.LocalName == "Extension" &&
                     (string?)element.Attribute("Category") == "windows.startupTask"))
        {
            var executable = (string?)extension.Attribute("Executable") ??
                             (string?)extension.Ancestors().FirstOrDefault(element =>
                                 element.Name.LocalName == "Application")?.Attribute("Executable");
            foreach (var task in extension.Elements().Where(element => element.Name.LocalName == "StartupTask"))
            {
                if ((string?)task.Attribute("TaskId") is not { Length: > 0 } id) continue;
                // Names stored as resource references need the app's own resources; fall back to a plain name.
                var name = Plain((string?)task.Attribute("DisplayName")) ?? Plain(packageName) ??
                           fullName.Split('_')[0];
                yield return new WindowsStartupRegistration(name, WindowsStartupSource.PackagedApp,
                    executable is null ? "" : $"\"{Path.Combine(root, executable)}\"", $@"{fullName}\{id}",
                    DecodeState(readState(FamilyName(fullName), id)));
            }
        }
    }

    // The values are those of Windows.ApplicationModel.StartupTaskState.
    internal static WindowsStartupState DecodeState(int? state) => state switch
    {
        0 or 1 or 3 => WindowsStartupState.Disabled,
        2 or 4 => WindowsStartupState.Enabled,
        _ => WindowsStartupState.Unknown
    };

    private static int? ReadState(string familyName, string taskId)
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"{AppModel}SystemAppData\{familyName}\{taskId}", false);
        return key?.GetValue("State") as int?;
    }

    // Name_Version_Architecture_ResourceId_PublisherId
    private static string FamilyName(string fullName)
    {
        var parts = fullName.Split('_');
        return parts[0] + "_" + parts[^1];
    }

    private static string? Plain(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.StartsWith('@') ||
        name.StartsWith("ms-resource", StringComparison.OrdinalIgnoreCase) ? null : name.Trim();

    private static bool IsReadFailure(Exception ex) =>
        ex is UnauthorizedAccessException or SecurityException or IOException or XmlException or ArgumentException;
}
