using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace WinMon.NetworkSetup.Tests;

[TestFixture]
public sealed class ServiceSetupBatchTests
{
    private const string Nonce = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string Suffix = "0123456789abcdef0123456789abcdef";

    [Test]
    [Category("Integration")]
    public void HostAcceptsOnlySiblingStagingDirectoriesForTheRequestedService()
    {
        var parent = Directory.CreateTempSubdirectory("WinMon-batch-");
        try
        {
            var staged = parent.CreateSubdirectory(ProtectedServiceEndpoints.Sensor.SetupPipePrefix + Suffix);
            var request = new ServiceSetupLaunchRequest(NetworkSetupWire.Version, Nonce, "sensor", staged.FullName,
                ProtectedServiceEndpoints.Sensor.SetupPipePrefix + Suffix, Nonce);
            Assert.DoesNotThrow(() => ServiceSetupBatchHost.ValidateStagingDirectory(request, parent.FullName));
            Assert.Throws<UnauthorizedAccessException>(() => ServiceSetupBatchHost.ValidateStagingDirectory(
                request with { Service = "network" }, parent.FullName));
            Assert.Throws<UnauthorizedAccessException>(() => ServiceSetupBatchHost.ValidateStagingDirectory(
                request, Path.GetTempPath()));
            Assert.Throws<UnauthorizedAccessException>(() => ServiceSetupBatchHost.ValidateStagingDirectory(
                request with { Directory = @"\\server\share\WinMon.SensorSetup." + Suffix }, parent.FullName));
        }
        finally { parent.Delete(true); }
    }

    [TestCase("network")]
    [TestCase("sensor")]
    [Category("Integration")]
    public void HostRejectsMissingOrRedirectedAssets(string service)
    {
        var (_, descriptor) = ServiceSetupBatchWire.Describe(service);
        var parent = Directory.CreateTempSubdirectory("WinMon-assets-");
        try
        {
            var staged = parent.CreateSubdirectory("staged").FullName;
            string[] names = [descriptor.HelperFileName, descriptor.ArchiveFileName, descriptor.ManifestFileName,
                descriptor.SignatureFileName];
            foreach (var name in names) File.WriteAllText(Path.Combine(staged, name), "");
            Assert.DoesNotThrow(() => ServiceSetupBatchHost.ValidateAssets(staged, descriptor));
            foreach (var name in names)
            {
                var asset = Path.Combine(staged, name);
                File.Delete(asset);
                Assert.Throws<FileNotFoundException>(() => ServiceSetupBatchHost.ValidateAssets(staged, descriptor));
                InstalledTreeAndInventoryCharacterizationTests.CreateJunction(asset,
                    parent.CreateSubdirectory("target").FullName);
                Assert.Throws<UnauthorizedAccessException>(() =>
                    ServiceSetupBatchHost.ValidateAssets(staged, descriptor));
                Directory.Delete(asset);
                File.WriteAllText(asset, "");
            }
        }
        finally { parent.Delete(true); }
    }

    [Test]
    public void BatchArguments_RequireDedicatedPipeAndNonce()
    {
        var invocation = SetupArguments.Parse(["--batch", "--pipe", ServiceSetupBatchWire.PipePrefix + Suffix,
            "--token", Nonce]);
        Assert.That(invocation.Batch && invocation.MatchesToken(Nonce), Is.True);
        Assert.Throws<ArgumentException>(() => SetupArguments.Parse(
            ["--batch", "--pipe", "WinMon.NetworkSetup." + Suffix, "--token", Nonce]));
        Assert.Throws<ArgumentException>(() => SetupArguments.Parse(
            ["--batch", "--pipe", ServiceSetupBatchWire.PipePrefix + Suffix, "--token", "bad"]));
    }

    [TestCase("network")]
    [TestCase("sensor")]
    [TestCase("collection")]
    public void LaunchRequest_RejectsCrossServicePipesAndArgumentInjection(string service)
    {
        var (endpoint, _) = ServiceSetupBatchWire.Describe(service);
        var request = new ServiceSetupLaunchRequest(NetworkSetupWire.Version, Nonce, service,
            Path.GetTempPath(), endpoint.SetupPipePrefix + Suffix, Nonce);
        Assert.DoesNotThrow(() => ServiceSetupBatchWire.Validate(request));
        Assert.Throws<InvalidDataException>(() => ServiceSetupBatchWire.Validate(request with { Service = "cmd.exe" }));
        Assert.Throws<InvalidDataException>(() => ServiceSetupBatchWire.Validate(request with { Directory = "relative" }));
        Assert.Throws<InvalidDataException>(() => ServiceSetupBatchWire.Validate(request with { PipeName = request.PipeName + " --uninstall" }));
        Assert.Throws<InvalidDataException>(() => ServiceSetupBatchWire.Validate(request with { ChildToken = Nonce + " --uninstall" }));
        Assert.Throws<InvalidDataException>(() => ServiceSetupBatchWire.Validate(request with { Version = 999 }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task HostRejectsWrongTokenOrDuplicateBeforeLaunching(bool duplicate)
    {
        var invocation = SetupArguments.Parse(["--batch", "--pipe", ServiceSetupBatchWire.PipePrefix + Suffix,
            "--token", Nonce]);
        var request = new ServiceSetupLaunchRequest(NetworkSetupWire.Version, Nonce, "network", Path.GetTempPath(),
            ProtectedServiceEndpoints.Network.SetupPipePrefix + Suffix, Nonce);
        using var input = new MemoryStream();
        if (duplicate) await Write(request);
        await Write(duplicate ? request : request with { Token = new string('f', 64) });
        input.Position = 0;
        using var stream = new DuplexStream(input);
        var launches = 0;
        var verifications = 0;
        Assert.ThrowsAsync<UnauthorizedAccessException>(() => ServiceSetupBatchHost.ExchangeAsync(stream, invocation,
            () => verifications++, (_, _) =>
            {
                launches++;
                return Task.FromResult(new ServiceSetupLaunchReply(NetworkSetupWire.Version, 42, 1));
            }, CancellationToken.None));
        Assert.That((launches, verifications), Is.EqualTo(duplicate ? (1, 1) : (0, 0)));

        async Task Write(ServiceSetupLaunchRequest value) => await NetworkSetupWire.WriteAsync(input, value,
            ServiceSetupBatchJsonContext.Default.ServiceSetupLaunchRequest, CancellationToken.None);
    }

    private sealed class DuplexStream(Stream input) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => input.ReadAsync(buffer, token);
        public override void Write(byte[] buffer, int offset, int count) { }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) => ValueTask.CompletedTask;
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
