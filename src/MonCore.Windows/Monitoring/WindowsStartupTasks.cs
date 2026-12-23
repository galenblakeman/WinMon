using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CSharp.RuntimeBinder;

namespace MonCore.Windows.Monitoring;

/// <summary>Lists scheduled tasks that Windows starts at sign-in or startup. It never changes a task.</summary>
internal static class WindowsStartupTasks
{
    private const string WindowsFolder = @"\Microsoft\Windows\";
    private const int IncludeHidden = 1;

    /// <summary>Returns false when Task Scheduler, a folder or a task could not be read.</summary>
    internal static bool Read(List<WindowsStartupRegistration> entries)
    {
        try
        {
            if (Type.GetTypeFromProgID("Schedule.Service") is not { } type ||
                Activator.CreateInstance(type) is not { } instance) return false;
            dynamic service = instance;
            service.Connect();
            return ReadFolder(service.GetFolder(@"\"), entries);
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            return false;
        }
    }

    internal static bool ReadFolder(dynamic folder, List<WindowsStartupRegistration> entries)
    {
        var complete = true;
        try
        {
            foreach (var task in folder.GetTasks(IncludeHidden))
                try
                {
                    if (Parse((string)task.Path, (string)task.Name, (bool)task.Enabled, (string)task.Xml) is { } entry)
                        entries.Add(entry);
                }
                catch (Exception ex) when (IsReadFailure(ex))
                {
                    complete = false;
                }
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            complete = false;
        }

        try
        {
            foreach (var child in folder.GetFolders(0)) complete &= (bool)ReadFolder(child, entries);
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            complete = false;
        }

        return complete;
    }

    /// <summary>Returns the registration for a task with a sign-in or startup trigger, and null for any other task.</summary>
    internal static WindowsStartupRegistration? Parse(string path, string name, bool enabled, string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var root = XDocument.Load(reader).Root;
        var triggers = Child(root, "Triggers")?.Elements()
            .Where(trigger => trigger.Name.LocalName is "LogonTrigger" or "BootTrigger").ToArray();
        if (triggers is not { Length: > 0 }) return null;

        var actions = Child(root, "Actions");
        var command = "";
        if (Child(actions, "Exec") is { } exec)
        {
            command = Child(exec, "Command")?.Value.Trim() ?? "";
            var arguments = Child(exec, "Arguments")?.Value.Trim() ?? "";
            if (arguments.Length > 0)
                command = (command.Contains(' ') && !command.StartsWith('"') ? $"\"{command}\"" : command) + " " +
                          arguments;
        }
        else if (Child(Child(actions, "ComHandler"), "ClassId") is { } handler)
        {
            command = handler.Value.Trim();
        }

        var starts = enabled && triggers.Any(trigger =>
            !string.Equals(Child(trigger, "Enabled")?.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase));
        return new WindowsStartupRegistration(name,
            path.StartsWith(WindowsFolder, StringComparison.OrdinalIgnoreCase)
                ? WindowsStartupSource.WindowsTask
                : WindowsStartupSource.ScheduledTask, command, path,
            starts ? WindowsStartupState.Enabled : WindowsStartupState.Disabled);
    }

    private static XElement? Child(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(element => element.Name.LocalName == name);

    private static bool IsReadFailure(Exception ex) => ex is COMException or UnauthorizedAccessException or IOException
        or XmlException or RuntimeBinderException or InvalidCastException or ArgumentException;
}
