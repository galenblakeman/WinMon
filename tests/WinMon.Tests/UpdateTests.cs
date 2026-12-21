using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Preferences;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
public sealed class UpdateTests
{
    private string _directory = null!;

    [SetUp]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), "WinMon.Tests", Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    [TestCase("1.0.0")]
    [TestCase("99999.99999.99999")]
    public void ParseVersion_AcceptsReleaseTriplets(string value)
    {
        Assert.That(UpdateManifest.ParseVersion(value).ToString(3), Is.EqualTo(value));
    }

    [TestCase("v1.0.0")]
    [TestCase("1.0")]
    [TestCase("1.0.0.0")]
    [TestCase("1.0.0-beta")]
    [TestCase("100000.1.1")]
    [TestCase("1.-1.1")]
    public void ParseVersion_RejectsAnythingExceptReleaseTriplets(string value)
    {
        Assert.That(() => UpdateManifest.ParseVersion(value), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void Verify_AcceptsExactlySignedExpectedManifest()
    {
        using var key = TestUpdateSigningKey.Create();
        var (bytes, signature) = SignedManifest(key, "1.2.3");

        var manifest = UpdateManifest.Verify(bytes, signature, key.ExportSubjectPublicKeyInfoPem(), "1.2.3");

        Assert.Multiple(() =>
        {
            Assert.That(manifest.Version, Is.EqualTo("1.2.3"));
            Assert.That(manifest.Portable.Name, Is.EqualTo("WinMon-1.2.3-win-x64.zip"));
            Assert.That(manifest.Installer.Name, Is.EqualTo("WinMon-1.2.3-Setup-x64.exe"));
        });
    }

    [Test]
    public void Verify_RejectsTamperingWrongKeyAndWrongExpectedVersion()
    {
        using var key = TestUpdateSigningKey.Create();
        using var wrongKey = RSA.Create(2048);
        var (bytes, signature) = SignedManifest(key, "1.2.3");
        var tampered = bytes.ToArray();
        tampered[^1] ^= 1;

        Assert.Multiple(() =>
        {
            Assert.That(() => UpdateManifest.Verify(tampered, signature, key.ExportSubjectPublicKeyInfoPem(), "1.2.3"),
                Throws.InstanceOf<InvalidDataException>());
            Assert.That(
                () => UpdateManifest.Verify(bytes, signature, wrongKey.ExportSubjectPublicKeyInfoPem(), "1.2.3"),
                Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => UpdateManifest.Verify(bytes, signature, key.ExportSubjectPublicKeyInfoPem(), "1.2.4"),
                Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => UpdateManifest.Verify(bytes, signature, "", "1.2.3"),
                Throws.InstanceOf<InvalidDataException>());
        });
    }

    [TestCase("schemaVersion", 2)]
    [TestCase("runtime", "win-arm64")]
    [TestCase("portable.name", "..\\WinMon.exe")]
    [TestCase("portable.sha256", "not-a-hash")]
    [TestCase("portable.size", 0)]
    [TestCase("installer.size", 536870913)]
    public void Verify_RejectsUnsupportedOrUnsafeFields(string path, object value)
    {
        using var key = TestUpdateSigningKey.Create();
        var document = ManifestDocument("1.2.3");
        Set(document, path, value);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        var signature =
            Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        Assert.That(() => UpdateManifest.Verify(bytes, signature, key.ExportSubjectPublicKeyInfoPem(), "1.2.3"),
            Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    [Category("Integration")]
    public async Task VerifyFileAsync_RequiresExactSizeAndHash()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "asset.bin");
        var bytes = Encoding.UTF8.GetBytes("update bytes");
        await File.WriteAllBytesAsync(path, bytes);
        var asset = new UpdateAsset("asset.bin", Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            bytes.Length);

        await UpdateManifest.VerifyFileAsync(path, asset, CancellationToken.None);
        await Assert.ThatAsync(
            () => UpdateManifest.VerifyFileAsync(path, asset with { Size = bytes.Length + 1 }, CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());
        await Assert.ThatAsync(
            () => UpdateManifest.VerifyFileAsync(path, asset with { Sha256 = new string('0', 64) },
                CancellationToken.None), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    [Category("Integration")]
    public async Task AutomaticCheckPreference_DefaultsAndRoundTrips()
    {
        Directory.CreateDirectory(_directory);
        var store = new PreferenceStore(Path.Combine(_directory, "settings.json"));

        Assert.That((await store.LoadAsync()).AutomaticallyCheckForUpdates, Is.True);
        await store.SaveAsync(new MonitorPreferences { AutomaticallyCheckForUpdates = false });
        Assert.That((await store.LoadAsync()).AutomaticallyCheckForUpdates, Is.False);
    }

    [Test]
    [Category("Integration")]
    public void PortableUpdate_ApplyAndRestorePreserveAdjacentPortableFiles()
    {
        Directory.CreateDirectory(_directory);
        var target = Path.Combine(_directory, "WinMon.exe");
        var staged = Path.Combine(_directory, ".WinMon-new.exe");
        var backup = Path.Combine(_directory, ".WinMon-backup.exe");
        var settings = Path.Combine(_directory, "settings.json");
        var flag = Path.Combine(_directory, "portable.flag");
        File.WriteAllText(target, "old");
        File.WriteAllText(staged, "new");
        File.WriteAllText(settings, "settings");
        File.WriteAllText(flag, "");

        PortableUpdate.Apply(staged, target, backup);

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(target), Is.EqualTo("new"));
            Assert.That(File.ReadAllText(backup), Is.EqualTo("old"));
            Assert.That(File.ReadAllText(settings), Is.EqualTo("settings"));
            Assert.That(File.Exists(flag), Is.True);
        });

        PortableUpdate.Restore(target, backup);
        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(target), Is.EqualTo("old"));
            Assert.That(File.Exists(backup), Is.False);
            Assert.That(File.ReadAllText(settings), Is.EqualTo("settings"));
            Assert.That(File.Exists(flag), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void PortableUpdate_RejectsFilesOutsideTheApplicationDirectory()
    {
        var application = Path.Combine(_directory, "app");
        var other = Path.Combine(_directory, "other");
        Directory.CreateDirectory(application);
        Directory.CreateDirectory(other);
        var target = Path.Combine(application, "WinMon.exe");
        var staged = Path.Combine(other, "WinMon.exe");
        var backup = Path.Combine(application, "backup.exe");
        File.WriteAllText(target, "old");
        File.WriteAllText(staged, "new");

        Assert.That(() => PortableUpdate.Apply(staged, target, backup), Throws.InstanceOf<InvalidDataException>());
        Assert.That(File.ReadAllText(target), Is.EqualTo("old"));
    }

    [Test]
    public void InstalledLocation_MatchesOnlyTheRegisteredDirectory()
    {
        var target = Path.Combine(_directory, "WinMon", "WinMon.exe");
        Assert.Multiple(() =>
        {
            Assert.That(UpdateInstallation.MatchesInstallDirectory(target, Path.Combine(_directory, "WinMon")),
                Is.True);
            Assert.That(UpdateInstallation.MatchesInstallDirectory(target, Path.Combine(_directory, "Other")),
                Is.False);
            Assert.That(UpdateInstallation.MatchesInstallDirectory(target, null), Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public async Task WriteJson_ConcurrentWritersLeaveACompleteReadableDocument()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "state.json");

        await Task.WhenAll(Enumerable.Range(0, 64).Select(index => Task.Run(() =>
            UpdateFiles.WriteJson(path, new UpdateState("writing", index.ToString())))));

        var state = UpdateFiles.ReadJson<UpdateState>(path);
        Assert.Multiple(() =>
        {
            Assert.That(state.Status, Is.EqualTo("writing"));
            Assert.That(int.TryParse(state.Error, out var writer), Is.True);
            Assert.That(writer, Is.InRange(0, 63));
            Assert.That(Directory.GetFiles(_directory, "*.tmp"), Is.Empty);
        });
    }

    [TestCase("Other.exe")]
    [TestCase("../WinMon.exe")]
    [Category("Integration")]
    public async Task ExtractExecutableAsync_RejectsArchiveWithoutExactExecutable(string entryName)
    {
        var archive = CreateArchive(entryName);
        var destination = Path.Combine(_directory, "output", "WinMon.exe");

        await Assert.ThatAsync(
            () => UpdateClient.ExtractExecutableAsync(archive, destination, "1.2.3", CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());
        Assert.That(File.Exists(destination), Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task ExtractExecutableAsync_RejectsDuplicateExactExecutable()
    {
        var archive = CreateArchive("WinMon.exe", "WinMon.exe");
        var destination = Path.Combine(_directory, "output", "WinMon.exe");

        await Assert.ThatAsync(
            () => UpdateClient.ExtractExecutableAsync(archive, destination, "1.2.3", CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());
        Assert.That(File.Exists(destination), Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task ExtractExecutableAsync_ValidatesTheOptionalCliAndRejectsDuplicates()
    {
        var archive = CreateArchive("WinMon.exe");
        var destination = Path.Combine(_directory, "cli.exe");
        Assert.That(await UpdateClient.ExtractExecutableAsync(archive, destination, AppInfo.Version,
            CancellationToken.None, "WinMon.Cli.exe", false), Is.False);
        await Assert.ThatAsync(() => UpdateClient.ExtractExecutableAsync(archive, destination, AppInfo.Version,
            CancellationToken.None, "WinMon.Cli.exe"), Throws.TypeOf<InvalidDataException>());

        File.Delete(archive);
        archive = CreateArchive("WinMon.Cli.exe", "WinMon.Cli.exe");
        await Assert.ThatAsync(() => UpdateClient.ExtractExecutableAsync(archive, destination, AppInfo.Version,
            CancellationToken.None, "WinMon.Cli.exe", false), Throws.TypeOf<InvalidDataException>());
        Assert.That(File.Exists(destination), Is.False);
    }

    [Test]
    [Category("Integration")]
    public async Task ExtractExecutableAsync_HandlesTheOptionalMcpCompanion()
    {
        var archive = CreateArchive("WinMon.exe");
        var destination = Path.Combine(_directory, "mcp.exe");
        Assert.That(await UpdateClient.ExtractExecutableAsync(archive, destination, AppInfo.Version,
            CancellationToken.None, "WinMon.Mcp.exe", false), Is.False);

        File.Delete(archive);
        archive = CreateArchive("WinMon.Mcp.exe", "WinMon.Mcp.exe");
        await Assert.ThatAsync(() => UpdateClient.ExtractExecutableAsync(archive, destination, AppInfo.Version,
            CancellationToken.None, "WinMon.Mcp.exe", false), Throws.TypeOf<InvalidDataException>());
        Assert.That(File.Exists(destination), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_RestoresLegacyCompanionsWhenDesktopReplacementNeverCompleted(
        bool existed)
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "replacing");
        job = job with { CliExisted = existed, McpExisted = existed };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var cliJob = UpdateFiles.CliJob(job);
        var mcpJob = UpdateFiles.McpJob(job);
        File.WriteAllText(cliJob.Target, "new CLI");
        File.WriteAllText(mcpJob.Target, "new MCP");
        if (existed) File.WriteAllText(UpdateFiles.BackupPath(cliJob), "old CLI");
        if (existed) File.WriteAllText(UpdateFiles.BackupPath(mcpJob), "old MCP");
        Age(directory);

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null,
            DateTime.UtcNow.AddMinutes(-1));

        Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
            Is.EqualTo("rolled-back"));
        if (existed) Assert.That(File.ReadAllText(cliJob.Target), Is.EqualTo("old CLI"));
        else Assert.That(File.Exists(cliJob.Target), Is.False);
        if (existed) Assert.That(File.ReadAllText(mcpJob.Target), Is.EqualTo("old MCP"));
        else Assert.That(File.Exists(mcpJob.Target), Is.False);
        Assert.That(File.Exists(target), Is.True);
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_FinalizesOnlyMatchingInactiveHealthyReplacement()
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "awaiting-ready");
        var backup = UpdateFiles.BackupPath(job);
        var settings = Path.Combine(Path.GetDirectoryName(target)!, "settings.json");
        File.WriteAllText(backup, "old executable");
        File.WriteAllText(settings, "portable settings");

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.3", null);

        Assert.Multiple(() =>
        {
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                Is.EqualTo("succeeded"));
            Assert.That(File.Exists(backup), Is.False);
            Assert.That(File.ReadAllText(settings), Is.EqualTo("portable settings"));
        });
    }

    [TestCase("1.2.3", "succeeded")]
    [TestCase("1.2.2", "failed")]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_ResolvesAnInstallerKilledAfterFiveMinutes(string running,
        string expected)
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "installer-running");
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job with { Installed = true });
        File.WriteAllText(Path.Combine(directory, "WinMon.Update.exe"), "helper");
        Age(directory);

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, running, null,
            DateTime.UtcNow.AddMinutes(-1));

        Assert.Multiple(() =>
        {
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                Is.EqualTo(expected));
            Assert.That(File.Exists(Path.Combine(directory, "WinMon.Update.exe")), Is.False);
        });
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_LeavesLiveHelperAndWrongVersionPending()
    {
        var (liveDirectory, liveTarget, liveJob) = PrepareRecovery("1.2.3", "awaiting-ready");
        var (oldDirectory, oldTarget, oldJob) = PrepareRecovery("1.2.2", "awaiting-ready");
        File.WriteAllText(UpdateFiles.BackupPath(liveJob), "live backup");
        File.WriteAllText(UpdateFiles.BackupPath(oldJob), "old backup");

        UpdateRuntime.CompleteInterruptedTransaction(liveDirectory, liveTarget, "1.2.3", liveJob.Token);
        UpdateRuntime.CompleteInterruptedTransaction(oldDirectory, oldTarget, "1.2.3", null);

        Assert.Multiple(() =>
        {
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(liveDirectory, "state.json")).Status,
                Is.EqualTo("awaiting-ready"));
            Assert.That(File.Exists(UpdateFiles.BackupPath(liveJob)), Is.True);
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(oldDirectory, "state.json")).Status,
                Is.EqualTo("awaiting-ready"));
            Assert.That(File.Exists(UpdateFiles.BackupPath(oldJob)), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_RemovesEarlierSessionsAbandonedDownloadsAndUnappliedJobs()
    {
        var interrupted = Path.Combine(_directory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(interrupted);
        File.WriteAllText(Path.Combine(interrupted, "WinMon-1.2.3-win-x64.zip"), "partial download");
        var (unapplied, target, _) = PrepareRecovery("1.2.3", "unused");
        File.Delete(Path.Combine(unapplied, "state.json"));
        File.WriteAllText(Path.Combine(unapplied, "WinMon.Update.exe"), "helper");
        var current = Path.Combine(_directory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(current);
        Age(interrupted);
        Age(unapplied);

        foreach (var directory in new[] { interrupted, unapplied, current })
            UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null,
                DateTime.UtcNow.AddMinutes(-1));

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(interrupted), Is.False);
            Assert.That(Directory.Exists(unapplied), Is.False);
            Assert.That(Directory.Exists(current), Is.True,
                "A download this session may have started must not be removed.");
            Assert.That(File.Exists(target), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_KeepsTheActiveTransactionAndTheResultNoticeOfAFailedOne()
    {
        var (active, activeTarget, activeJob) = PrepareRecovery("1.2.3", "awaiting-ready");
        File.Delete(Path.Combine(active, "state.json"));
        var (failed, target, _) = PrepareRecovery("1.2.3", "rolled-back");
        File.WriteAllText(Path.Combine(failed, "WinMon.Update.exe"), "helper");
        File.WriteAllText(Path.Combine(failed, "verified.exe"), "extracted");
        Age(active);
        Age(failed);
        var start = DateTime.UtcNow.AddMinutes(-1);

        UpdateRuntime.CompleteInterruptedTransaction(active, activeTarget, "1.2.2", activeJob.Token, start);
        UpdateRuntime.CompleteInterruptedTransaction(failed, target, "1.2.2", null, start);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(active), Is.True);
            Assert.That(File.Exists(Path.Combine(failed, "WinMon.Update.exe")), Is.False);
            Assert.That(File.Exists(Path.Combine(failed, "verified.exe")), Is.False);
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(failed, "state.json")).Status,
                Is.EqualTo("rolled-back"),
                "The result notice reads the state, so it stays until the notice has been shown.");
        });

        File.WriteAllText(Path.Combine(failed, "notice-shown"), "");
        UpdateRuntime.CompleteInterruptedTransaction(failed, target, "1.2.2", null, start);

        Assert.That(Directory.Exists(failed), Is.False);
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_KeepsTheBackupWhileTheTargetIsMissing()
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "failed");
        File.Delete(target);
        File.WriteAllText(UpdateFiles.BackupPath(job), "only copy");
        File.WriteAllText(Path.Combine(directory, "notice-shown"), "");
        Age(directory);

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null, DateTime.UtcNow.AddMinutes(-1));

        Assert.Multiple(() =>
        {
            Assert.That(File.ReadAllText(UpdateFiles.BackupPath(job)), Is.EqualTo("only copy"));
            Assert.That(Directory.Exists(directory), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void RecoverIncompleteReplace_RestoresTheOriginalOnlyWhenTheTargetIsMissing()
    {
        Directory.CreateDirectory(_directory);
        var target = Path.Combine(_directory, "WinMon.exe");
        var backup = Path.Combine(_directory, ".WinMon-token.backup.exe");
        File.WriteAllText(backup, "original");

        Assert.That(PortableUpdate.RecoverIncompleteReplace(target, backup), Is.True);
        Assert.That(File.ReadAllText(target), Is.EqualTo("original"));

        File.WriteAllText(backup, "second backup");
        Assert.Multiple(() =>
        {
            Assert.That(PortableUpdate.RecoverIncompleteReplace(target, backup), Is.False);
            Assert.That(File.ReadAllText(target), Is.EqualTo("original"));
            Assert.That(File.Exists(backup), Is.True);
        });
    }

    [Test]
    [Category("Integration")]
    public void AvailableFreeSpace_ReadsLocalDirectory()
    {
        Directory.CreateDirectory(_directory);
        Assert.That(UpdateClient.AvailableFreeSpace(_directory), Is.GreaterThan(0));
    }

    [Test]
    [Category("Integration")]
    public void AvailableFreeSpace_ReadsNetworkShareWhenAvailable()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(_directory))!;
        // An administrative share stands in for a network share where one is available.
        var share = $@"\\localhost\{root[0]}$";
        if (!Directory.Exists(share)) Assert.Ignore("No administrative share is available to read through UNC.");
        Assert.That(UpdateClient.AvailableFreeSpace(share), Is.GreaterThan(0));
    }

    [TestCase(null, true)]
    [TestCase("succeeded", true)]
    [TestCase("failed", true)]
    [TestCase("rolled-back", true)]
    [TestCase("replacing", false)]
    [TestCase("awaiting-ready", false)]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_RemovesOnlyAbandonedOrFinishedOrphans(string? status, bool removed)
    {
        var (directory, target, _) = PrepareRecovery("1.2.3", status ?? "unused");
        if (status is null) File.Delete(Path.Combine(directory, "state.json"));
        Directory.Delete(Path.GetDirectoryName(target)!, true);
        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddDays(-8));

        UpdateRuntime.CompleteInterruptedTransaction(directory, Environment.ProcessPath!, "4.0.6", null,
            DateTime.UtcNow);

        Assert.That(Directory.Exists(directory), Is.EqualTo(!removed));
    }

    [TestCase("recent")]
    [TestCase("existing-app")]
    [TestCase("live-parent")]
    [TestCase("active-token")]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_PreservesPotentiallyActiveForeignJobs(string reason)
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "succeeded");
        if (reason != "existing-app") Directory.Delete(Path.GetDirectoryName(target)!, true);
        if (reason == "live-parent")
        {
            using var current = Process.GetCurrentProcess();
            job = job with { ParentId = current.Id, ParentStartTicks = current.StartTime.ToUniversalTime().Ticks };
            UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        }

        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddDays(reason == "recent" ? -1 : -8));
        UpdateRuntime.CompleteInterruptedTransaction(directory, Environment.ProcessPath!, "4.0.6",
            reason == "active-token" ? job.Token : null, DateTime.UtcNow);

        Assert.That(Directory.Exists(directory), Is.True);
    }

    [Test]
    [Category("Integration")]
    public void CompleteInterruptedTransaction_PreservesOrphansWhileAnotherHelperOwnsTheGuard()
    {
        var (directory, target, _) = PrepareRecovery("1.2.3", "succeeded");
        Directory.Delete(Path.GetDirectoryName(target)!, true);
        Directory.SetLastWriteTimeUtc(directory, DateTime.UtcNow.AddDays(-8));
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var helper = Task.Run(() =>
        {
            using var mutex = new Mutex(false, UpdateRuntime.UpdateMutexName);
            mutex.WaitOne();
            try
            {
                acquired.Set();
                release.Wait();
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        });
        try
        {
            Assert.That(acquired.Wait(TimeSpan.FromSeconds(5)), Is.True);
            UpdateRuntime.CompleteInterruptedTransaction(directory, Environment.ProcessPath!, "4.0.6", null,
                DateTime.UtcNow);
            Assert.That(Directory.Exists(directory), Is.True);
        }
        finally
        {
            release.Set();
            helper.GetAwaiter().GetResult();
        }
    }

    [TestCase(-1, true)]
    [TestCase(0, false)]
    [TestCase(1, false)]
    [Category("Integration")]
    public void ForeignTransactionRequiresStrictlyMoreThanSevenDaysOfInactivity(int ticks, bool removed)
    {
        var (directory, target, _) = PrepareRecovery("1.2.3", "succeeded");
        Directory.Delete(Path.GetDirectoryName(target)!, true);
        var sessionStart = new DateTime(2030, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        var written = sessionStart.AddDays(-7).AddTicks(ticks);
        Directory.SetLastWriteTimeUtc(directory, written);
        Assert.That(Directory.GetLastWriteTimeUtc(directory), Is.EqualTo(written));

        UpdateRuntime.CompleteInterruptedTransaction(directory, Environment.ProcessPath!, "4.0.6", null, sessionStart);

        Assert.That(Directory.Exists(directory), Is.EqualTo(!removed));
    }

    [TestCase(false, -1, true)]
    [TestCase(false, 0, false)]
    [TestCase(false, 1, false)]
    [TestCase(true, -1, true)]
    [TestCase(true, 0, false)]
    [TestCase(true, 1, false)]
    [Category("Integration")]
    public void UnappliedTransactionMustPredateTheSessionBeforeDeletion(bool prepared, int ticks, bool removed)
    {
        var (directory, target, _) = PrepareRecovery("1.2.3", "unused");
        File.Delete(Path.Combine(directory, "state.json"));
        if (!prepared) File.Delete(Path.Combine(directory, "job.json"));
        File.WriteAllText(Path.Combine(directory, "payload.bin"), "owned partial download");
        var sessionStart = new DateTime(2030, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        var created = sessionStart.AddTicks(ticks);
        Directory.SetCreationTimeUtc(directory, created);
        Assert.That(Directory.GetCreationTimeUtc(directory), Is.EqualTo(created));

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null, sessionStart);

        Assert.Multiple(() =>
        {
            Assert.That(Directory.Exists(directory), Is.EqualTo(!removed));
            Assert.That(File.ReadAllText(target), Is.EqualTo("new executable"));
            if (!removed)
                Assert.That(File.ReadAllText(Path.Combine(directory, "payload.bin")),
                    Is.EqualTo("owned partial download"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    [Category("Integration")]
    public void HealthyRecoveryRejectsAnInvalidLegacyCompanionBeforeRecordingSuccess(bool cli)
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "awaiting-ready");
        job = cli ? job with { CliExisted = true } : job with { McpExisted = false };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var companion = cli ? UpdateFiles.CliJob(job) : UpdateFiles.McpJob(job);
        File.WriteAllText(companion.Target, "wrong executable version");
        File.WriteAllText(UpdateFiles.BackupPath(job), "original executable");

        Assert.That(() => UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.3", null),
            Throws.TypeOf<InvalidDataException>().With.Message
                .EqualTo("The executable version does not match the release."));
        Assert.Multiple(() =>
        {
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                Is.EqualTo("awaiting-ready"));
            Assert.That(File.ReadAllText(UpdateFiles.BackupPath(job)), Is.EqualTo("original executable"));
            Assert.That(File.ReadAllText(companion.Target), Is.EqualTo("wrong executable version"));
        });
    }

    [Test]
    [Category("Integration")]
    public void HealthyRecoveryValidatesBothLegacyCompanionsBeforeDiscardingBackups()
    {
        var (directory, target, job) = PrepareRecovery(AppInfo.Version, "awaiting-ready");
        job = job with { CliExisted = true, McpExisted = false };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var executable = File.ReadAllBytes(typeof(UpdateRuntime).Assembly.Location);
        foreach (var companion in new[] { UpdateFiles.CliJob(job), UpdateFiles.McpJob(job) })
        {
            File.WriteAllBytes(companion.Target, executable);
            File.WriteAllText(UpdateFiles.BackupPath(companion), "old companion");
        }

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, AppInfo.Version, null);

        Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
            Is.EqualTo("succeeded"));
        foreach (var companion in new[] { UpdateFiles.CliJob(job), UpdateFiles.McpJob(job) })
        {
            Assert.That(File.ReadAllBytes(companion.Target), Is.EqualTo(executable));
            Assert.That(File.Exists(UpdateFiles.BackupPath(companion)), Is.False);
        }
    }

    [Test]
    [Category("Integration")]
    public void LegacyCompanionRecoveryDefersWhileAnotherHelperOwnsTheGuard()
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "replacing");
        job = job with { McpExisted = false };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var companion = UpdateFiles.McpJob(job);
        File.WriteAllText(companion.Target, "new companion");
        Age(directory);
        using var acquired = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var helper = Task.Run(() =>
        {
            using var mutex = new Mutex(false, UpdateRuntime.UpdateMutexName);
            mutex.WaitOne();
            try
            {
                acquired.Set();
                release.Wait();
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        });
        try
        {
            Assert.That(acquired.Wait(TimeSpan.FromSeconds(5)), Is.True);
            UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null,
                DateTime.UtcNow.AddMinutes(-1));
            Assert.Multiple(() =>
            {
                Assert.That(File.ReadAllText(companion.Target), Is.EqualTo("new companion"));
                Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                    Is.EqualTo("replacing"));
            });
        }
        finally
        {
            release.Set();
            helper.GetAwaiter().GetResult();
        }
    }

    [Test]
    [Category("Integration")]
    public void AwaitingReadyRecoveryRollsBackLegacyChangesAndPreservesUnmanagedCompanions()
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", "awaiting-ready");
        job = job with { McpExisted = false };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var cli = UpdateFiles.CliJob(job);
        var mcp = UpdateFiles.McpJob(job);
        File.WriteAllText(cli.Target, "unmanaged CLI");
        File.WriteAllText(mcp.Target, "new MCP");
        Age(directory);

        UpdateRuntime.CompleteInterruptedTransaction(directory, target, "1.2.2", null, DateTime.UtcNow.AddMinutes(-1));

        Assert.Multiple(() =>
        {
            Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                Is.EqualTo("rolled-back"));
            Assert.That(File.ReadAllText(cli.Target), Is.EqualTo("unmanaged CLI"));
            Assert.That(File.Exists(mcp.Target), Is.False);
            Assert.That(File.ReadAllText(target), Is.EqualTo("new executable"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    [Category("Integration")]
    public void InterruptedRecoveryClaimsAndReleasesAnAbandonedGuard(bool foreign)
    {
        var (directory, target, job) = PrepareRecovery("1.2.3", foreign ? "failed" : "awaiting-ready");
        job = job with { McpExisted = false };
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        var mcp = UpdateFiles.McpJob(job);
        File.WriteAllText(mcp.Target, "new MCP");
        if (foreign) Directory.Delete(Path.GetDirectoryName(target)!, true);
        var session = new DateTime(2030, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        Directory.SetCreationTimeUtc(directory, session.AddHours(-1));
        Directory.SetLastWriteTimeUtc(directory, session.AddDays(-8));
        using var guard = new Mutex(false, UpdateRuntime.UpdateMutexName);
        var acquired = false;
        Exception? ownerError = null;
        var owner = new Thread(() =>
        {
            try
            {
                acquired = guard.WaitOne(3000);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }
            catch (Exception ex)
            {
                ownerError = ex;
            }
            // Thread exit leaves the acquired guard abandoned for recovery.
        }) { IsBackground = true };
        owner.Start();
        Assert.That(owner.Join(TimeSpan.FromSeconds(5)), Is.True);
        Assert.That(ownerError, Is.Null);
        Assert.That(acquired, Is.True);
        try
        {
            UpdateRuntime.CompleteInterruptedTransaction(directory,
                foreign ? Path.Combine(_directory, "current.exe") : target, "1.2.2", null, session);
            Assert.That(Task.Run(() =>
                {
                    using var observer = new Mutex(false, UpdateRuntime.UpdateMutexName);
                    if (!observer.WaitOne(0)) return false;
                    observer.ReleaseMutex();
                    return true;
                }).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult(), Is.True,
                "Another thread must be able to acquire the guard after recovery.");
            if (foreign) Assert.That(Directory.Exists(directory), Is.False);
            else
                Assert.Multiple(() =>
                {
                    Assert.That(UpdateFiles.ReadJson<UpdateState>(Path.Combine(directory, "state.json")).Status,
                        Is.EqualTo("rolled-back"));
                    Assert.That(File.Exists(mcp.Target), Is.False);
                    Assert.That(File.ReadAllText(target), Is.EqualTo("new executable"));
                });
        }
        finally
        {
            try
            {
                guard.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }
        }
    }

    private static void Age(string directory)
    {
        Directory.SetCreationTimeUtc(directory, DateTime.UtcNow.AddHours(-1));
    }

#if !WINMON_STORE
    // Store builds reject every check before contacting GitHub; StoreBuildTests covers that.
    [Test]
    public async Task CheckAsync_ReturnsOnlySignedNewerEligibleRelease_AndUsesEtagCache()
    {
        using var key = TestUpdateSigningKey.Create();
        var (manifest, signature) = SignedManifest(key, "1.2.3");
        var calls = new List<HttpRequestMessage>();
        using var client = new UpdateClient(new HttpClient(new DelegateHandler(request =>
        {
            calls.Add(request);
            if (request.RequestUri!.AbsolutePath.EndsWith("/latest"))
                return calls.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/latest")) == 1
                    ? JsonResponse(Release("v1.2.3"), "\"release-1\"")
                    : new HttpResponseMessage(HttpStatusCode.NotModified);
            if (request.RequestUri.AbsolutePath.EndsWith(UpdateClient.DesktopManifestName))
                return BytesResponse(manifest);
            if (request.RequestUri.AbsolutePath.EndsWith(UpdateClient.DesktopSignatureName))
                return BytesResponse(Encoding.UTF8.GetBytes(signature));
            throw new AssertionException(request.RequestUri.AbsolutePath);
        })), key.ExportSubjectPublicKeyInfoPem(), _directory);

        var first = await client.CheckAsync("1.0.2", CancellationToken.None);
        var second = await client.CheckAsync("1.0.2", CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(first?.Version, Is.EqualTo("1.2.3"));
            Assert.That(second?.Version, Is.EqualTo("1.2.3"));
            Assert.That(
                calls.Last(r => r.RequestUri!.AbsolutePath.EndsWith("/latest")).Headers.IfNoneMatch.Single().Tag,
                Is.EqualTo("\"release-1\""));
        });
    }

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task CheckAsync_IgnoresDraftAndPrerelease(bool draft, bool prerelease)
    {
        using var client =
            new UpdateClient(
                new HttpClient(new DelegateHandler(_ => JsonResponse(Release("v9.0.0", draft, prerelease)))), "unused",
                _directory);
        Assert.That(await client.CheckAsync("1.0.2", CancellationToken.None), Is.Null);
    }

    [Test]
    public void CheckAsync_RejectsUnsignedAndOversizedReleaseMetadata()
    {
        using var unsigned =
            new UpdateClient(new HttpClient(new DelegateHandler(_ => JsonResponse(Release("v1.2.3", assets: [])))),
                "unused", _directory);
        Assert.ThatAsync(() => unsigned.CheckAsync("1.0.2", CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());

        var excessive = new string('x', 1024 * 1024 + 1);
        using var oversized =
            new UpdateClient(new HttpClient(new DelegateHandler(_ => BytesResponse(Encoding.UTF8.GetBytes(excessive)))),
                "unused", _directory);
        Assert.ThatAsync(() => oversized.CheckAsync("1.0.2", CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void CheckAsync_RejectsLegacyManifestAssetsBeforeDownloadingMetadata()
    {
        var requests = new List<HttpRequestMessage>();
        using var client = new UpdateClient(new HttpClient(new DelegateHandler(request =>
        {
            requests.Add(request);
            return JsonResponse(Release("v1.2.3", assets:
            [
                "update-manifest.json", "update-manifest.sig", "WinMon-1.2.3-win-x64.zip", "WinMon-1.2.3-Setup-x64.exe"
            ]));
        })), "unused", _directory);

        Assert.ThatAsync(() => client.CheckAsync("1.0.2", CancellationToken.None),
            Throws.InstanceOf<InvalidDataException>());
        Assert.That(requests.Select(request => request.RequestUri!.AbsolutePath),
            Is.EqualTo(new[] { "/repos/galenblakeman/WinMon/releases/latest" }));
    }
#endif

    internal static (byte[] Bytes, string Signature) SignedManifest(RSA key, string version)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(ManifestDocument(version));
        return (bytes,
            Convert.ToBase64String(key.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)));
    }

    private string CreateArchive(params string[] names)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var name in names)
        {
            var entry = archive.CreateEntry(name);
            using var stream = entry.Open();
            stream.WriteByte(1);
        }

        return path;
    }

    private (string Directory, string Target, UpdateJob Job) PrepareRecovery(string version, string status)
    {
        var directory = Path.Combine(_directory, Guid.NewGuid().ToString("N"));
        var application = Path.Combine(_directory, "app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        Directory.CreateDirectory(application);
        var target = Path.Combine(application, "WinMon.exe");
        File.WriteAllText(target, "new executable");
        var job = new UpdateJob(target, 1, 1, version, false, Guid.NewGuid().ToString("N"));
        UpdateFiles.WriteJson(Path.Combine(directory, "job.json"), job);
        UpdateFiles.WriteJson(Path.Combine(directory, "state.json"), new UpdateState(status));
        return (directory, target, job);
    }

    private static Dictionary<string, object> ManifestDocument(string version)
    {
        return new Dictionary<string, object>
        {
            ["schemaVersion"] = 1,
            ["version"] = version,
            ["runtime"] = "win-x64",
            ["portable"] = Asset($"WinMon-{version}-win-x64.zip"),
            ["installer"] = Asset($"WinMon-{version}-Setup-x64.exe")
        };
    }

    private static Dictionary<string, object> Asset(string name)
    {
        return new Dictionary<string, object> { ["name"] = name, ["sha256"] = new string('a', 64), ["size"] = 128L };
    }

    private static void Set(Dictionary<string, object> document, string path, object value)
    {
        var split = path.Split('.');
        if (split.Length == 1) document[path] = value;
        else ((Dictionary<string, object>)document[split[0]])[split[1]] = value;
    }

    internal static object Release(string tag, bool draft = false, bool prerelease = false, string[]? assets = null)
    {
        return new
        {
            draft,
            prerelease,
            tag_name = tag,
            assets = (assets ??
            [
                UpdateClient.DesktopManifestName, UpdateClient.DesktopSignatureName, $"WinMon-{tag[1..]}-win-x64.zip",
                $"WinMon-{tag[1..]}-Setup-x64.exe"
            ]).Select(name => new { name })
        };
    }

    internal static HttpResponseMessage JsonResponse(object value, string? etag = null)
    {
        var response = BytesResponse(JsonSerializer.SerializeToUtf8Bytes(value));
        if (etag is not null) response.Headers.ETag = new EntityTagHeaderValue(etag);
        return response;
    }

    internal static HttpResponseMessage BytesResponse(byte[] bytes)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    internal sealed class DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(response(request));
        }
    }
}