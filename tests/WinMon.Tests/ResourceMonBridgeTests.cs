#if !WINMON_STORE
using System.Diagnostics;
using System.Net;
using Microsoft.Win32;
using NUnit.Framework;
using WinMon.Updates;

namespace WinMon.Tests;

[TestFixture]
[NonParallelizable]
[Category("Integration")]
public sealed class ResourceMonBridgeTests
{
    private string _root = null!;
    private string _keys = null!;
    private List<string> _runs = null!;

    [SetUp]
    public void SetUp()
    {
        var id = Guid.NewGuid().ToString("N");
        _root = Path.Combine(Path.GetTempPath(), "WinMon.ResourceMonBridgeTests", id);
        _keys = @"Software\WinMon.Tests\" + id;
        _runs = [];
        Directory.CreateDirectory(_root);
        ResourceMonBridge.UninstallerOnExit = null;
    }

    [TearDown]
    public void TearDown()
    {
        ResourceMonBridge.UninstallerOnExit = null;
        Registry.CurrentUser.DeleteSubKeyTree(_keys, false);
        Directory.Delete(_root, true);
    }

    [TestCase(0, true, null)]
    [TestCase(0, false, typeof(IOException))]
    [TestCase(1, true, typeof(IOException))]
    [TestCase(2, false, typeof(OperationCanceledException))]
    [TestCase(5, false, typeof(OperationCanceledException))]
    public void InstallSucceedsOnlyWhenSetupFinishesAndRegistersResourceMon(int code, bool registers, Type? error)
    {
        var bridge = Bridge(run: () =>
        {
            if (registers) Register(ResourceMonBridge.ProductId);
            return code;
        });
        Assert.That(bridge.IsInstalled, Is.False);
        Assert.That(() => bridge.InstallAsync("setup.exe", CancellationToken.None),
            error is null ? Throws.Nothing : Throws.TypeOf(error));
        Assert.That(_runs, Is.EqualTo(new[] { "setup.exe " }));
    }

    [Test]
    public void AnUninstallEntryWithoutItsProgramDoesNotCount()
    {
        File.Delete(Register(ResourceMonBridge.ProductId));
        Assert.That(Bridge().IsInstalled, Is.False);
    }

    [Test]
    public async Task InstalledCopyRemovesToolsAndStagedUpdatesThenLeavesItsOwnUninstallerForExit()
    {
        var cli = Register(ResourceMonBridge.CliProductId);
        var mcp = Register(ResourceMonBridge.McpProductId);
        var desktop = Register(ResourceMonBridge.DesktopProductId);
        var staging = Staging();
        // A tool that cannot be removed must not stop the rest.
        var result = await Bridge(installed: true, run: () => 1).RemoveWinMonAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo((true, true)));
            Assert.That(_runs, Is.EqualTo(new[] { cli + " /SILENT /NORESTART", mcp + " /SILENT /NORESTART" }));
            Assert.That(Directory.Exists(staging), Is.False);
            Assert.That(ResourceMonBridge.UninstallerOnExit!.FileName, Is.EqualTo(desktop));
            Assert.That(ResourceMonBridge.UninstallerOnExit.ArgumentList, Is.Empty, "The user must see and confirm it");
            Assert.That(ResourceMonBridge.UninstallerOnExit.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
        });
    }

    [TestCase(0, true)]
    [TestCase(2, false)]
    public async Task PortableCopyLeavesAnotherInstallationAloneAndRemovesServicesAndStartup(int failures, bool removed)
    {
        Register(ResourceMonBridge.DesktopProductId);
        var result = await Bridge(installed: false, serviceFailures: failures)
            .RemoveWinMonAsync(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo((false, removed)));
            Assert.That(_runs, Is.EqualTo(new[] { "startup", "services" }));
            Assert.That(ResourceMonBridge.UninstallerOnExit, Is.Null);
        });
    }

    [Test]
    public async Task StagedUpdatesStayWhileAnotherCopyIsUpdating()
    {
        var staging = Staging();
        await Bridge(updating: true).RemoveWinMonAsync(CancellationToken.None);
        Assert.That(Directory.Exists(staging), Is.True);
    }

    [Test]
    public async Task DownloadRejectsAnInstallerOtherThanThePinnedOneAndLeavesNothingBehind()
    {
        var requests = new List<Uri>();
        using var client = new UpdateClient(new HttpClient(new Handler(request =>
        {
            requests.Add(request.RequestUri!);
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new ByteArrayContent(new byte[ResourceMonBridge.Installer.Size]) };
        })), "unused", Path.Combine(_root, "updates"));
        await Assert.ThatAsync(() => client.DownloadResourceMonAsync(null, CancellationToken.None),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(requests, Is.EqualTo(new[] { ResourceMonBridge.InstallerUrl }));
        Assert.That(Directory.GetDirectories(Path.Combine(_root, "updates")), Is.Empty);
    }

    private ResourceMonBridge Bridge(bool installed = false, Func<int>? run = null, int serviceFailures = 0,
        bool updating = false)
    {
        return new ResourceMonBridge
        {
            UninstallKeys = _keys,
            StagingRoot = Path.Combine(_root, "updates"),
            IsInstalledCopy = () => installed,
            IsUpdating = () => updating,
            RemoveStartup = () => _runs.Add("startup"),
            RemoveServices = () =>
            {
                _runs.Add("services");
                return Task.FromResult(serviceFailures);
            },
            Run = (start, _) =>
            {
                _runs.Add(start.FileName + " " + string.Join(' ', start.ArgumentList));
                return Task.FromResult(run?.Invoke() ?? 0);
            }
        };
    }

    private string Register(string product)
    {
        var path = Path.Combine(_root, product + ".exe");
        File.WriteAllText(path, "");
        using var key = Registry.CurrentUser.CreateSubKey($@"{_keys}\{product}_is1");
        key.SetValue("UninstallString", $"\"{path}\"");
        return path;
    }

    private string Staging()
    {
        var directory = Path.Combine(_root, "updates");
        Directory.CreateDirectory(Path.Combine(directory, "old"));
        File.WriteAllText(Path.Combine(directory, "old", "WinMon.Update.exe"), "");
        return directory;
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(response(request));
        }
    }
}
#endif
