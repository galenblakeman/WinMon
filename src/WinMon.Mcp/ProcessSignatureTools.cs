using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using MonCore.Headless;
using MonCore.Monitoring;
using MonCore.Windows.Monitoring;

namespace WinMon.Mcp;

internal sealed partial class DiagnosticTools
{
    private readonly SemaphoreSlim _signatureSlot = new(1, 1);
    private readonly Func<int, long, ProcessSignature> _readSignature =
        readProcessSignature ?? WindowsProcessDetailsReader.ReadSignature;

    [McpServerTool(Name = "get_process_signature", ReadOnly = true, Destructive = false, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiagnosticResponse))]
    [Description("Verify the executable signature of one observed Windows process lifetime. Pass PID and expected lifetime identity from list_processes. A valid signature does not prove safety; an unsigned file is not proof of malware. No executable path, command line, or user account.")]
    public async Task<CallToolResult> GetProcessSignature(int pid, string expectedStartToken, string expectedDomain,
        CancellationToken cancellationToken = default)
    {
        if (expectedStartToken is null || expectedDomain != "WindowsFileTime" ||
            !ValidIdentity(pid, expectedStartToken, expectedDomain)) return Invalid();
        await using var request = await owner.AcquireAsync(cancellationToken);
        var frame = await owner.CurrentAsync(cancellationToken);
        if (frame is null || !owner.IsFresh(frame)) return Responses.Result(Responses.Envelope(owner, frame, null));
        var detail = HeadlessQueries.GetProcessDetails(frame.Frame.Full, pid,
            ExpectedIdentity(pid, expectedStartToken, expectedDomain));
        if (detail.Status != LifetimeQueryStatus.Ok)
            return Responses.Result(Responses.Envelope(owner, frame, null, QueryStatus(detail.Status)));
        var process = detail.Process!;
        if (!await _signatureSlot.WaitAsync(0, cancellationToken)) return Historical("busy");
        var worker = Task.Run(() =>
        {
            try
            {
                var signature = _readSignature(pid, process.CreationTicks);
                return Historical(signature.Status == ProcessSignatureStatus.Unavailable ? "unavailable" : "ok",
                    new { identity = ProcessIdentity.From(process), status = signature.Status.ToString(),
                        signer = signature.Signer is null ? null : Responses.Text(signature.Signer) });
            }
            finally
            {
                _signatureSlot.Release();
            }
        });
        _ = worker.ContinueWith(task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return await worker.WaitAsync(cancellationToken);
    }
}
