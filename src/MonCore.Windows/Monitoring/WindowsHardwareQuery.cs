using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using System.Security;
using EnumerationOptions = System.Management.EnumerationOptions;

namespace MonCore.Windows.Monitoring;

/// <summary>Read-only hardware observations supplied by Windows Management Instrumentation.</summary>
public interface IHardwareQuery
{
    IReadOnlyList<HardwareRow>? Read(string scope, string className, params string[] properties);
}

public sealed class HardwareRow : Dictionary<string, object?>
{
    public HardwareRow() : base(StringComparer.OrdinalIgnoreCase)
    {
    }

    public string Text(string key)
    {
        return TryGetValue(key, out var value)
            ? Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim() ?? ""
            : "";
    }

    public ulong? Number(string key)
    {
        return ulong.TryParse(Text(key), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }
}

public sealed class WmiHardwareQuery : IHardwareQuery
{
    private const int MaximumRows = 256;

    public IReadOnlyList<HardwareRow>? Read(string scope, string className, params string[] properties)
    {
        try
        {
            var options = new EnumerationOptions
            {
                ReturnImmediately = true, Rewindable = false,
                Timeout = TimeSpan.FromSeconds(2), BlockSize = 1
            };
            using var searcher = new ManagementObjectSearcher(new ManagementScope(scope),
                new ObjectQuery($"SELECT {string.Join(",", properties)} FROM {className}"), options);
            using var results = searcher.Get();
            var elapsed = Stopwatch.StartNew();
            return ReadRows(Enumerate(results), item =>
            {
                var row = new HardwareRow();
                foreach (var property in properties) row[property] = item[property];
                return row;
            }, () => elapsed.Elapsed > TimeSpan.FromSeconds(4));
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or
                                       SecurityException or TimeoutException)
        {
            Trace.TraceInformation("Hardware inventory unavailable ({0}): {1}", className, ex.Message);
            return null;
        }
    }

    internal static IReadOnlyList<HardwareRow>? ReadRows<T>(IEnumerable<T> source,
        Func<T, HardwareRow> project, Func<bool> expired)
    {
        var rows = new List<HardwareRow>();
        foreach (var item in source)
        {
            if (expired()) return null;
            if (rows.Count == MaximumRows) return new TruncatedHardwareRows(rows);
            rows.Add(project(item));
        }

        return rows;
    }

    private static IEnumerable<ManagementBaseObject> Enumerate(ManagementObjectCollection results)
    {
        foreach (var item in results)
            using (item)
            {
                yield return item;
            }
    }
}

// The row prefix is usable, but matches that depend on all provider rows are uncertain.
internal sealed class TruncatedHardwareRows(List<HardwareRow> rows) : ReadOnlyCollection<HardwareRow>(rows);