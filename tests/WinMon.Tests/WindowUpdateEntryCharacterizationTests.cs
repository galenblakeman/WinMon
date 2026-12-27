using System.Net;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NUnit.Framework;
using WinMon.Resources;
using WinMon.Updates;
using static WinMon.Tests.UpdateTests;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    private static Task? WindowUpdateTransfer(UpdateUi ui)
    {
        return (Task?)ui.Field("_updateDownloadTask").GetValue(ui.Window);
    }

    private static void ClickWindowUpdateNow(UpdateUi ui)
    {
        ui.Window.UpdateNowButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static (bool, bool, bool) UpdateActionEnablement(MainWindow window)
    {
        return (window.UpdateNowButton.IsEnabled, window.ReleaseNotesButton.IsEnabled,
            window.DismissUpdateButton.IsEnabled);
    }

    private static void FinishWindowTransfer(UpdateUi ui)
    {
        TestDispatcher.Run(() => WindowUpdateTransfer(ui) ??
                          throw new AssertionException("Update now did not start its coordinator"));
        // Drain the async-void entry handler's continuation after its tracked coordinator has completed.
        TestDispatcher.Run(() => ui.Window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle).Task);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowWithoutAClientOrOfferLeavesActionsAndTransportUntouched(bool clientPresent)
    {
        using var ui = new UpdateUi(_directory);
        var requests = 0;
        using var client = new UpdateClient(new HttpClient(new DelegateHandler(_ =>
        {
            requests++;
            throw new AssertionException("An ineligible update must not check HTTP");
        })), "unused", _directory);
        if (clientPresent) ui.Attach(client);
        ui.Window.ShowUpdateStatus("existing notice", true);
        ui.Window.UpdateNowButton.IsEnabled = false;
        ui.Window.DismissUpdateButton.IsEnabled = false;
        var before = UpdateUiState(ui.Window);
        var enabled = UpdateActionEnablement(ui.Window);
        ClickWindowUpdateNow(ui);
        Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
        Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo(enabled));
        Assert.That(WindowUpdateTransfer(ui), Is.Null);
        Assert.That(requests, Is.Zero);
        Assert.That(Directory.Exists(_directory), Is.False);
    }

#if !WINMON_STORE
    private UpdateClient WindowPreStagingClient(UpdateUi ui, RSA key, Func<string?> version,
        Func<string?>? processPath = null)
    {
        return WindowReleaseClient(key, version,
            processPath ?? (() => Path.Combine(_directory, "unpublished-host.exe")),
            _ =>
            {
                ui.UnexpectedInstallationLookups++;
                throw new AssertionException("The publication guard must stop before installation lookup");
            });
    }

    // The bridge here never reaches the registry, a process or a service of this PC.
    private static UpdateClient OfferResourceMon(UpdateUi ui, string root, ResourceMonBridge bridge,
        Func<HttpRequestMessage, HttpResponseMessage>? download = null)
    {
        ui.Window.ResourceMon = bridge;
        var client = new UpdateClient(new HttpClient(new DelegateHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : (download ?? throw new AssertionException("Unexpected download"))(request))), "unused", root);
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        return client;
    }

    private ResourceMonBridge IsolatedBridge(string keys, int serviceFailures)
    {
        return new ResourceMonBridge
        {
            UninstallKeys = keys,
            StagingRoot = _directory,
            IsInstalledCopy = () => false,
            IsUpdating = () => false,
            RemoveStartup = () => { },
            RemoveServices = () => Task.FromResult(serviceFailures),
            Run = (_, _) => throw new AssertionException("Nothing may start")
        };
    }

    [TestCase(true)]
    [TestCase(false)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNoticeGivesWayToTheResourceMonOfferOnceACheckHasFinished(bool checkedAlready)
    {
        using var ui = new UpdateUi(_directory);
        ui.Window.ShowUpdateStatus("Updated", true);
        if (checkedAlready)
        {
            using var client = OfferResourceMon(ui, _directory, IsolatedBridge(@"Software\WinMon.Tests\Missing", 0));
            Assert.That(ui.Window.UpdateStatusText.Text, Is.EqualTo("Updated"), "The notice keeps the footer first");
        }

        TestDispatcher.Run(() => ui.Window.PollCompletedUpdateNoticeAsync(() => "Updated", null, (_, _) =>
        {
            ui.Window.UpdateFooter.Visibility = Visibility.Collapsed;
            return Task.CompletedTask;
        }));
        if (checkedAlready) AssertResourceMonOffer(ui.Window);
        else Assert.That(ui.Window.UpdateFooter.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowFailedResourceMonDownloadChangesNothingAndCanBeRetried()
    {
        using var ui = new UpdateUi(_directory);
        var removals = 0;
        var bridge = new ResourceMonBridge
        {
            UninstallKeys = @"Software\WinMon.Tests\Missing",
            StagingRoot = _directory,
            IsInstalledCopy = () => ++removals > 0,
            RemoveServices = () => Task.FromResult(++removals),
            RemoveStartup = () => removals++,
            Run = (_, _) => throw new AssertionException("An unverified installer must not start")
        };
        using var client = OfferResourceMon(ui, _directory, bridge,
            _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        AssertResourceMonOffer(ui.Window);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            ClickWindowUpdateNow(ui);
            FinishWindowTransfer(ui);
            AssertResourceMonOffer(ui.Window, Strings.ResourceMonFailed);
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
        }

        Assert.That(removals, Is.Zero, "WinMon must stay until ResourceMon is installed");
        Assert.That(ui.Window.IsClosing, Is.False);
    }

    [TestCase(0)]
    [TestCase(1)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowWithResourceMonPresentSkipsItsInstallerAndExplainsThePortableFolder(int serviceFailures)
    {
        var keys = @"Software\WinMon.Tests\" + Guid.NewGuid().ToString("N");
        var program = Path.GetTempFileName();
        try
        {
            using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(
                       $@"{keys}\{ResourceMonBridge.ProductId}_is1"))
            {
                key.SetValue("UninstallString", program);
            }

            using var ui = new UpdateUi(_directory);
            using var client = OfferResourceMon(ui, _directory, IsolatedBridge(keys, serviceFailures));
            ClickWindowUpdateNow(ui);
            FinishWindowTransfer(ui);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((
                serviceFailures == 0 ? Strings.ResourceMonPortableDone : Strings.ResourceMonServicesLeft,
                Visibility.Visible, Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible,
                Visibility.Collapsed)));
            Assert.That(ui.Window.IsClosing, Is.False);
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(keys, false);
            File.Delete(program);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowClosingOrPendingGuardsKeepTheExistingActionsAndTask(bool pending)
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var reads = 0;
        using var client = WindowPreStagingClient(ui, key, () =>
        {
            reads++;
            return "99999.1.1";
        });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        var outstanding = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (pending) ui.Field("_updateDownloadTask").SetValue(ui.Window, outstanding.Task);
        else ui.Window.IsClosing = true;
        ui.Window.UpdateNowButton.IsEnabled = false;
        ui.Window.DismissUpdateButton.IsEnabled = false;
        var before = UpdateUiState(ui.Window);
        var enabled = UpdateActionEnablement(ui.Window);
        var task = WindowUpdateTransfer(ui);
        var previousReads = reads;
        try
        {
            ClickWindowUpdateNow(ui);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo(enabled));
            Assert.That(WindowUpdateTransfer(ui), Is.SameAs(task));
            Assert.That(reads, Is.EqualTo(previousReads));
            Assert.That(Directory.Exists(_directory), Is.False);
        }
        finally
        {
            outstanding.TrySetResult(true);
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowQueuedWithdrawalBlocksReentryThenRestoresActionsWithoutStaging()
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var version = "99999.1.1";
        var reads = 0;
        using var client = WindowPreStagingClient(ui, key, () =>
        {
            reads++;
            return version;
        });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        var beforeReads = reads;
        var ownsGate = true;
        ui.Gate.Wait();
        try
        {
            version = null;
            ClickWindowUpdateNow(ui);
            var transfer = WindowUpdateTransfer(ui);
            Assert.That(transfer, Is.Not.Null);
            Assert.That(transfer!.IsCompleted, Is.False);
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((false, false, false)));
            ClickWindowUpdateNow(ui);
            Assert.That(WindowUpdateTransfer(ui), Is.SameAs(transfer));
            Assert.That(reads, Is.EqualTo(beforeReads));
            ui.Gate.Release();
            ownsGate = false;
            FinishWindowTransfer(ui);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((Strings.UpToDate, Visibility.Visible,
                Visibility.Collapsed,
                Visibility.Collapsed, Visibility.Visible, Visibility.Collapsed)));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
            Assert.That(reads, Is.EqualTo(beforeReads + 1));
            Assert.That(Directory.Exists(_directory), Is.False);
        }
        finally
        {
            if (ownsGate) ui.Gate.Release();
            FinishWindowTransfer(ui);
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowPreStagingFailuresStayGenericAndCompletedAttemptsCanBeRetried(bool foreignCancellation)
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var targetReads = 0;
        using var client = WindowPreStagingClient(ui, key, () => "99999.1.1", () =>
        {
            targetReads++;
            if (foreignCancellation) throw new OperationCanceledException("private process boundary");
            return Path.Combine(_directory, "unpublished-host.exe");
        });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            ClickWindowUpdateNow(ui);
            FinishWindowTransfer(ui);
            Assert.That(WindowUpdateTransfer(ui)!.IsCompletedSuccessfully, Is.True);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((Strings.UpdateFailed, Visibility.Visible,
                Visibility.Visible,
                Visibility.Visible, Visibility.Visible, Visibility.Collapsed)));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
            Assert.That(targetReads, Is.EqualTo(attempt));
            Assert.That(Directory.Exists(_directory), Is.False);
        }

        TestDispatcher.Run(() => ui.Check(false, default));
        AssertWindowOffer(ui.Window, "99999.1.1");
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowRecheckFailureUsesTheRetainedSignedOfferBeforeThePublicationGuard()
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var fail = false;
        var targetReads = 0;
        using var client = WindowPreStagingClient(ui, key,
            () => fail ? throw new HttpRequestException("private recheck endpoint") : "99999.1.1",
            () =>
            {
                targetReads++;
                return Path.Combine(_directory, "unpublished-host.exe");
            });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        fail = true;
        ClickWindowUpdateNow(ui);
        FinishWindowTransfer(ui);
        Assert.That(targetReads, Is.EqualTo(1), "The signed fallback reaches publication validation");
        Assert.That(UpdateUiState(ui.Window), Is.EqualTo((Strings.UpdateFailed, Visibility.Visible, Visibility.Visible,
            Visibility.Visible, Visibility.Visible, Visibility.Collapsed)));
        Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
        Assert.That(ui.Window.UpdateStatusText.Text, Does.Not.Contain("private recheck endpoint"));
        Assert.That(Directory.Exists(_directory), Is.False);
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowRetainsTheNewerSignedVersionReturnedByItsImmediateRecheck()
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var version = "99999.1.1";
        var targetReads = 0;
        using var client = WindowPreStagingClient(ui, key, () => version,
            () =>
            {
                targetReads++;
                return Path.Combine(_directory, "unpublished-host.exe");
            });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        AssertWindowOffer(ui.Window, version);
        version = "99999.1.2";
        ClickWindowUpdateNow(ui);
        FinishWindowTransfer(ui);
        Assert.That(ui.Window.UpdateStatusText.Text, Is.EqualTo(Strings.UpdateFailed));
        Assert.That(targetReads, Is.EqualTo(1));
        RefreshWindowUpdateText(ui.Window)();
        AssertWindowOffer(ui.Window, version);
        Assert.That(Directory.Exists(_directory), Is.False);
    }

    [TestCase(false)]
    [TestCase(true)]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowDistinguishesCancelButtonFromForeignRecheckCancellation(bool foreignCancellation)
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        using var initial = WindowPreStagingClient(ui, key, () => "99999.1.1");
        ui.Attach(initial);
        TestDispatcher.Run(() => ui.Check(false, default));
        var response =
            new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var targetReads = 0;
        using var pending = new UpdateClient(new HttpClient(new AsyncWindowUpdateHandler(token =>
            {
                calls++;
                return response.Task.WaitAsync(token);
            })), key.ExportSubjectPublicKeyInfoPem(), _directory,
            () =>
            {
                targetReads++;
                return Path.Combine(_directory, "unpublished-host.exe");
            },
            isInstalled: _ =>
            {
                ui.UnexpectedInstallationLookups++;
                throw new AssertionException("Never stage an update");
            });
        ui.Attach(pending);
        ClickWindowUpdateNow(ui);
        try
        {
            Assert.That(WindowUpdateTransfer(ui)!.IsCompleted, Is.False);
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((false, false, false)));
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((Strings.UpdateChecking, Visibility.Visible,
                Visibility.Collapsed,
                Visibility.Collapsed, Visibility.Collapsed, Visibility.Visible)));
            if (foreignCancellation)
                response.SetException(new OperationCanceledException("private recheck cancellation"));
            else ui.Window.CancelUpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            FinishWindowTransfer(ui);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((
                foreignCancellation ? Strings.UpdateFailed : Strings.UpdateCancelled,
                Visibility.Visible, Visibility.Visible, Visibility.Visible, Visibility.Visible, Visibility.Collapsed)));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
            Assert.That(targetReads, Is.EqualTo(foreignCancellation ? 1 : 0));
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(Directory.Exists(_directory), Is.False);
            ui.Attach(initial);
            TestDispatcher.Run(() => ui.Check(false, default));
            AssertWindowOffer(ui.Window, "99999.1.1");
        }
        finally
        {
            response.TrySetCanceled();
            FinishWindowTransfer(ui);
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowClosingWhileQueuedStopsBeforeRecheckingAndKeepsClosingButtonsDisabled()
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        var reads = 0;
        using var client = WindowPreStagingClient(ui, key, () =>
        {
            reads++;
            return "99999.1.1";
        });
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        var before = UpdateUiState(ui.Window);
        var beforeReads = reads;
        var ownsGate = true;
        ui.Gate.Wait();
        try
        {
            ClickWindowUpdateNow(ui);
            Assert.That(WindowUpdateTransfer(ui)!.IsCompleted, Is.False);
            ui.Window.IsClosing = true;
            ui.Gate.Release();
            ownsGate = false;
            FinishWindowTransfer(ui);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo(before));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((false, false, false)));
            Assert.That(reads, Is.EqualTo(beforeReads));
            Assert.That(Directory.Exists(_directory), Is.False);
        }
        finally
        {
            if (ownsGate) ui.Gate.Release();
            FinishWindowTransfer(ui);
        }
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [NonParallelizable]
    [SetUICulture("en-US")]
    public void WindowUpdateNowLifetimeCancellationBeforeTheGateKeepsTheCallerLeaseAndExistingFailurePolicy()
    {
        using var ui = new UpdateUi(_directory);
        using var key = TestUpdateSigningKey.Create();
        using var client = WindowPreStagingClient(ui, key, () => "99999.1.1");
        ui.Attach(client);
        TestDispatcher.Run(() => ui.Check(false, default));
        ui.Gate.Wait();
        try
        {
            ClickWindowUpdateNow(ui);
            Assert.That(WindowUpdateTransfer(ui)!.IsCompleted, Is.False);
            ((CancellationTokenSource)ui.Field("_updateLifetime").GetValue(ui.Window)!).Cancel();
            FinishWindowTransfer(ui);
            Assert.That(ui.Gate.CurrentCount, Is.Zero);
            Assert.That(UpdateUiState(ui.Window), Is.EqualTo((Strings.UpdateFailed, Visibility.Visible,
                Visibility.Visible,
                Visibility.Visible, Visibility.Visible, Visibility.Collapsed)));
            Assert.That(UpdateActionEnablement(ui.Window), Is.EqualTo((true, true, true)));
            Assert.That(Directory.Exists(_directory), Is.False);
        }
        finally
        {
            if (ui.Gate.CurrentCount == 0) ui.Gate.Release();
            FinishWindowTransfer(ui);
        }
    }
#endif
}