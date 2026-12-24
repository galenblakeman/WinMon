using System.Text;
using MonCore.Monitoring;

namespace WinMon.Monitoring;

/// <summary>The row captured when its menu opened, independent of subsequent ranking updates.</summary>
internal sealed record ProcessDetailsSnapshot(
    ProcessUsage Process,
    bool Grouped,
    DateTimeOffset? Timestamp,
    bool Historical,
    bool Available,
    string State,
    SampleKey? Sample = null,
    ProcessInspection? Inspection = null,
    ProcessParent Parent = default)
{
    internal string Format(bool reading = false)
    {
        var text = new StringBuilder();
        var exited = Inspection?.Exited == true;
        AppendCapturedDetails(text, exited);
        AppendIdentity(text);
        AppendInspection(text, reading, exited);
        AppendMetrics(text);
        text.AppendLine().Append(Strings.ProcessMetricsNote);
        return text.ToString();
    }

    private void AppendCapturedDetails(StringBuilder text, bool exited)
    {
        Add(text, Strings.ProcessNameLabel, Process.Name);
        Add(text, Strings.ProcessApplicationLabel, Process.AppName);
        Add(text, Strings.ProcessProductLabel, Process.ProductName);
        Add(text, Strings.ProcessFileVersionLabel, Process.FileVersion);
        Add(text, Strings.ProcessProductVersionLabel, Process.ProductVersion);
        Add(text, Strings.ProcessPublisherLabel, Process.Publisher);
        Add(text, Strings.ProcessPathLabel, Process.ImagePath);
        Add(text, Strings.ProcessObservationLabel, Timestamp?.ToLocalTime().ToString("G"));
        Add(text, Strings.ProcessViewLabel, Historical ? Strings.ProcessHistoricalView : Strings.ProcessCapturedView);
        if (!Available || exited) Add(text, Strings.ProcessStateLabel, exited ? Strings.ProcessExited : State);
    }

    private void AppendIdentity(StringBuilder text)
    {
        if (Grouped)
        {
            Add(text, Strings.ProcessMembersLabel, string.Join(", ", Process.MemberIds));
        }
        else
        {
            Add(text, "PID", Process.ProcessId.ToString());
            string? started = null;
            try
            {
                if (Process.CreationTicks > 0)
                    started = DateTime.FromFileTimeUtc(Process.CreationTicks).ToLocalTime().ToString("G");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            Add(text, Strings.ProcessStartedLabel, started);
            Add(text, Strings.AiParentProcess, ParentText());
        }
    }

    private string? ParentText()
    {
        return Parent.Process is { } running
            ? $"{running.Name} · {Strings.Format(Strings.PID, running.ProcessId)}"
            : Parent.Exited
                ? $"{Strings.Format(Strings.PID, Process.ParentProcessId)} · {Strings.AiParentProcessNotRunning}"
                : null;
    }

    private void AppendInspection(StringBuilder text, bool reading, bool exited)
    {
        if (Grouped || Historical || !Available || exited)
        {
            Add(text, Strings.ProcessCommandLineLabel, Strings.ProcessDetailsUnavailableForView);
            Add(text, Strings.ProcessFileSignedByLabel, Strings.ProcessDetailsUnavailableForView);
            Add(text, Strings.ProcessUserLabel, Strings.ProcessDetailsUnavailableForView);
        }
        else if (reading)
        {
            Add(text, Strings.ProcessCommandLineLabel, Strings.ProcessReadingDetails);
            Add(text, Strings.ProcessFileSignedByLabel, Strings.ProcessReadingDetails);
            Add(text, Strings.ProcessUserLabel, Strings.ProcessReadingDetails);
        }
        else if (Inspection is { } inspection)
        {
            Add(text, Strings.ProcessCommandLineLabel, inspection.CommandLine);
            Add(text, Strings.ProcessFileSignedByLabel, Signature(inspection.Signature));
            Add(text, Strings.ProcessUserLabel, Owner(inspection.Owner));
        }
        else
        {
            Add(text, Strings.ProcessCommandLineLabel, null);
            Add(text, Strings.ProcessFileSignedByLabel, null);
            Add(text, Strings.ProcessUserLabel, null);
        }
    }

    private void AppendMetrics(StringBuilder text)
    {
        Add(text, "CPU", Available ? Strings.Format(Strings.PercentOneDecimal, Process.CpuPercent) : null);
        Add(text, "GPU",
            Available && Process.GpuPercent is { } gpu ? Strings.Format(Strings.PercentOneDecimal, gpu) : null);
        Add(text, Strings.GpuMemory, Available ? Bytes(Process.GpuMemoryBytes) : null);
        Add(text, Strings.ProcessWorkingSetLabel, !Grouped && Available ? Bytes(Process.WorkingSetBytes) : null);
        Add(text, Strings.ProcessPrivateMemoryLabel, Available ? Bytes(Process.PrivateBytes) : null);
        Add(text, Strings.ProcessIoLabel,
            Available && Process.IoBytesPerSecond is { } io ? $"{io / 1_000_000:0.0} MB/s" : null);
        Add(text, Strings.Threads, Available ? Process.ThreadCount?.ToString() : null);
        Add(text, Strings.Handles, Available ? Process.HandleCount?.ToString() : null);
    }

    private static void Add(StringBuilder text, string label, string? value)
    {
        text.AppendLine($"{label}: {(string.IsNullOrWhiteSpace(value) ? Strings.MissingReading : value)}");
    }

    internal static string? Signature(ProcessSignature signature)
    {
        return signature.Status switch
        {
            ProcessSignatureStatus.Verified when !string.IsNullOrWhiteSpace(signature.Signer) =>
                Strings.Format(Strings.ProcessSignatureVerified, signature.Signer),
            ProcessSignatureStatus.NotSigned => Strings.ProcessSignatureNotSigned,
            ProcessSignatureStatus.Invalid => Strings.ProcessSignatureInvalid,
            _ => null
        };
    }

    private static string? Owner(ProcessOwner? owner)
    {
        if (owner is null) return null;
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(owner.AccountName)) parts.Add(owner.AccountName);
        if (owner.SessionId is { } session) parts.Add(Strings.Format(Strings.ProcessSession, session));
        if (owner.Elevated is { } elevated) parts.Add(elevated ? Strings.ProcessElevated : Strings.ProcessNotElevated);
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static string? Bytes(ulong? bytes)
    {
        return bytes is { } value ? Strings.Format(Strings.MiB, value / 1_048_576d) : null;
    }
}