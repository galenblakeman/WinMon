using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using MonCore.Windows.Monitoring;

namespace WinMon.NetworkSetup;

// Children still authenticate the original desktop pipe server and retain their own
// health/commit/rollback exchanges. This launcher accepts only fixed signed packages.
internal static class ServiceSetupBatchHost
{
    internal static async Task RunAsync(SetupArguments invocation)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        using var ownPackage = Program.OpenOwnPackage();
        var stagingParent = Path.GetDirectoryName(Path.GetDirectoryName(ownPackage.HelperStream.Name)!)!;
        await using var pipe = new NamedPipeClientStream(".", invocation.PipeName!,
            PipeAccessRights.ReadData | PipeAccessRights.WriteData | PipeAccessRights.ReadPermissions |
            PipeAccessRights.Synchronize, PipeOptions.Asynchronous | PipeOptions.WriteThrough,
            TokenImpersonationLevel.Identification, HandleInheritability.None);
        await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
        using var requester = PipeRequesterIdentity.FromServer(pipe);
        var children = new List<Process>();
        try
        {
            await ExchangeAsync(pipe, invocation, requester.VerifyStillSameProcess, LaunchAsync, timeout.Token)
                .ConfigureAwait(false);
            foreach (var child in children) await child.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            foreach (var child in children) child.Dispose();
        }

        Task<ServiceSetupLaunchReply> LaunchAsync(ServiceSetupLaunchRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var (_, descriptor) = ServiceSetupBatchWire.Describe(request.Service);
            ValidateStagingDirectory(request, stagingParent);
            ValidateAssets(request.Directory, descriptor);
            using var package = NetworkSetupPackage.Open(request.Directory,
                typeof(Program).Assembly.GetName().Version!.ToString(3), descriptor);
            var start = new ProcessStartInfo(package.HelperStream.Name)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = request.Directory
            };
            start.ArgumentList.Add("--pipe");
            start.ArgumentList.Add(request.PipeName);
            start.ArgumentList.Add("--token");
            start.ArgumentList.Add(request.ChildToken);
            var child = Process.Start(start) ?? throw new IOException("Service setup did not start.");
            children.Add(child); // Retain identity until the desktop opens its own handle.
            return Task.FromResult(new ServiceSetupLaunchReply(NetworkSetupWire.Version, child.Id,
                child.StartTime.ToFileTimeUtc()));
        }
    }

    /// <summary>Reject a staged asset that redirects elsewhere; a missing asset also fails.</summary>
    internal static void ValidateAssets(string directory, ProtectedSetupPackageDescriptor descriptor)
    {
        foreach (var name in new[] { descriptor.HelperFileName, descriptor.ArchiveFileName,
                     descriptor.ManifestFileName, descriptor.SignatureFileName })
            if ((File.GetAttributes(Path.Combine(directory, name)) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Untrusted service setup asset.");
    }

    internal static void ValidateStagingDirectory(ServiceSetupLaunchRequest request, string stagingParent)
    {
        var root = Path.GetFullPath(request.Directory);
        var (endpoint, _) = ServiceSetupBatchWire.Describe(request.Service);
        var drive = Path.GetPathRoot(root);
        if (drive is not { Length: 3 } || !char.IsAsciiLetter(drive[0]) || drive[1] != ':' ||
            !string.Equals(Path.GetDirectoryName(root), stagingParent, StringComparison.OrdinalIgnoreCase) ||
            !ServiceSetupBatchWire.IsPipe(Path.GetFileName(root), endpoint.SetupPipePrefix) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("Untrusted service setup staging directory.");
    }

    internal static async Task ExchangeAsync(Stream pipe, SetupArguments invocation, Action verifyRequester,
        Func<ServiceSetupLaunchRequest, CancellationToken, Task<ServiceSetupLaunchReply>> launch,
        CancellationToken token)
    {
        var launched = new HashSet<string>(StringComparer.Ordinal);
        while (launched.Count < 3)
        {
            ServiceSetupLaunchRequest request;
            try
            {
                request = await NetworkSetupWire.ReadAsync(pipe,
                    ServiceSetupBatchJsonContext.Default.ServiceSetupLaunchRequest, token).ConfigureAwait(false);
            }
            catch (EndOfStreamException) { break; }
            ServiceSetupBatchWire.Validate(request);
            if (!invocation.MatchesToken(request.Token) || !launched.Add(request.Service))
                throw new UnauthorizedAccessException("Invalid service setup batch request.");
            verifyRequester();
            var reply = await launch(request, token).ConfigureAwait(false);
            await NetworkSetupWire.WriteAsync(pipe, reply,
                ServiceSetupBatchJsonContext.Default.ServiceSetupLaunchReply, token).ConfigureAwait(false);
        }
    }
}
