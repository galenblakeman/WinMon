using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;
using Path = System.Windows.Shapes.Path;

namespace WinMon.Tests;

[TestFixture]
[SetUICulture("en")]
public sealed class ProcessActionsTests
{
    private static ProcessUsage Example => new(12345, DateTime.UtcNow.AddHours(-1).ToFileTimeUtc(), "example.exe", 87.6,
        42 * 1_048_576, 250_000) { ImagePath = @"C:\Apps\example.exe", ThreadCount = 12, HandleCount = 400 };

    [TestCase(@"C:\Apps\example.exe", @"C:\Apps\example.exe")]
    [TestCase("", "example.exe")]
    [TestCase("relative.exe", "example.exe")]
    [Apartment(ApartmentState.STA)]
    public void AddAutoCaptureRuleUsesTheExecutableFromTheOriginalRow(string path, string expected)
    {
        var row = new ProcessRow();
        row.EnableProcessActions(_ => false, _ => { });
        string? target = null;
        row.EnableCaptureRuleAction(value => target = value);
        row.Update(Example with { ImagePath = path }, [], 120, false, null);
        Assert.That(row.PrepareProcessMenu(), Is.True);
        var addRule = row.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Strings.CaptureAddRuleMenu));
        row.Update(Example with { ImagePath = @"C:\Apps\replacement.exe", Name = "replacement.exe" }, [],
            120, false, null);
        addRule.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(target, Is.EqualTo(expected));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    [SetCulture("en-US")]
    public void CopyHistoryUsesTheOriginalLifetimeAndDisplayedWindow()
    {
        var owner = Example with { CpuPercent = 10 };
        var now = DateTimeOffset.Now;

        MonitorSample At(int seconds, ProcessUsage process)
        {
            return new MonitorSample(now.AddSeconds(seconds), 100, [process], 0);
        }

        var history = new[]
        {
            At(-121, owner with { CpuPercent = 80 }),
            At(-120, owner with { CpuPercent = 40 }),
            At(-1, owner with { CreationTicks = owner.CreationTicks + 1, CpuPercent = 90 }),
            At(0, owner)
        };
        var row = new ProcessRow();
        string? text = null;
        row.EnableProcessActions(_ => false, _ => { });
        row.EnableInspectionActions(_ => { }, _ => { }, _ => { }, _ => { }, _ => false, () => true,
            copyHistory: report => text = report);
        row.Update(owner, history, 120, false, null);
        Assert.That(row.PrepareProcessMenu(), Is.True);
        var copy = row.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.CopyHistory));
        row.Update(owner with { Name = "replacement.exe" }, [At(1, owner with { CpuPercent = 99 })], 120, false, null);

        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.That(text, Does.Contain("example.exe").And.Not.Contain("replacement.exe"));
        var cpu = text!.Split(Environment.NewLine).Single(line => line.StartsWith("CPU", StringComparison.Ordinal));
        Assert.That(cpu, Does.Contain("40.0%").And.Contain("2/3 samples available"));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void NavigationMenuCapturesTheRowBeforeTheNextRefresh()
    {
        var process = Example;
        var time = DateTimeOffset.Now;
        var row = new ProcessRow();
        row.EnableProcessActions(_ => false, _ => { });
        string? target = null;
        ProcessDetailsSnapshot? captured = null;
        row.EnableInspectionActions(_ => { }, _ => { }, _ => { }, _ => { }, _ => false, () => false,
            (action, snapshot) =>
            {
                target = action;
                captured = snapshot;
            }, (action, _) => action == "usage");
        row.Update(process, [new MonitorSample(time, 1, [process], 0)], 120, false, null);
        row.PrepareProcessMenu();
        var usage = row.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.ShowInUsage));
        var connections = row.ContextMenu.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Strings.ShowInConnections));
        Assert.That(connections.IsEnabled, Is.False);
        row.Update(process with { ProcessId = 999 }, [], 120, false, null);
        usage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(target, Is.EqualTo("usage"));
        Assert.That(captured!.Process, Is.EqualTo(process));
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public void Menu_CapturesOriginalRowAndDisplaysEveryIcon()
    {
        var process = Example;
        var time = DateTimeOffset.Now.AddMinutes(-5);
        ProcessDetailsSnapshot? captured = null;
        ProcessUsage? location = null;
        ProcessUsage? dumped = null;
        var row = new ProcessRow();
        row.EnableProcessActions(_ => true, _ => { });
        row.EnablePinning((_, _) => false, (_, _) => { });
        row.EnableInspectionActions(s => captured = s, s => captured = s, p => location = p, p => dumped = p,
            _ => true, () => true);
        row.Update(process, [new MonitorSample(time, 1, [process], 0)], 120, true, null);
        row.PrepareProcessMenu();
        var items = row.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        Assert.That(items.Select(i => i.Header), Is.EqualTo(new[]
        {
            Strings.ProcessProperties + "…", Strings.OpenFileLocation,
            Strings.CopyDetails, Strings.PinProcess, Strings.CreateDumpFile + "…",
            Strings.Format(Strings.EndPID, process.Name, process.ProcessId)
        }));
        Assert.That(items.Select(i => i.Icon), Is.All.InstanceOf<Path>());
        row.Update(process with { ProcessId = 23456, Name = "replacement.exe" }, [], 120, true, null);
        foreach (var index in new[] { 0, 2 })
        {
            items[index].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.That(captured!.Process, Is.EqualTo(process));
            Assert.That(captured.Timestamp, Is.EqualTo(time));
            Assert.That(captured.Sample?.Timestamp, Is.EqualTo(time));
            Assert.That(captured.Historical, Is.True);
        }

        items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        items[4].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(location, Is.EqualTo(process));
        Assert.That(dumped, Is.EqualTo(process));
    }

    [TestCase(false, 1, false, true, true)]
    [TestCase(true, 1, false, true, true)]
    [TestCase(true, 2, false, true, false)]
    [TestCase(true, 1, true, true, false)]
    [TestCase(true, 1, false, false, false)]
    [TestCase(false, 1, true, true, false)]
    [TestCase(false, 1, false, false, false)]
    [Apartment(ApartmentState.STA)]
    public void Menu_DumpAllowsOnlySingleAvailableLiveProcesses(bool grouped, int count, bool unavailable, bool live,
        bool expected)
    {
        var row = new ProcessRow();
        var process = Example with
        {
            ImagePath = "", MemberCount = count,
            MemberIds = grouped ? count == 1 ? [12345] : [12345, 23456] : []
        };
        row.EnableProcessActions(_ => live, _ => { });
        ProcessUsage? dumped = null;
        row.EnableInspectionActions(_ => { }, _ => { }, _ => { }, p => dumped = p,
            p => ProcessDumpWriter.IsEligible(p, live, grouped), () => !live);
        row.Update(process, [], 120, true, null, grouped,
            unavailable ? PinnedProcessState.Exited : PinnedProcessState.Present);
        row.PrepareProcessMenu();
        var items = row.ContextMenu!.Items.OfType<MenuItem>().ToArray();
        Assert.That(items.Single(i => (string)i.Header == Strings.CreateDumpFile + "…").IsEnabled,
            Is.EqualTo(expected));
        Assert.That(items.Single(i => (string)i.Header == Strings.OpenFileLocation).IsEnabled, Is.False);
        Assert.That(items.Take(3).Where(i => (string)i.Header != Strings.OpenFileLocation).All(i => i.IsEnabled),
            Is.True);
        if (expected)
        {
            row.Update(Example with { ProcessId = 23456 }, [], 120, true, null, grouped);
            items.Single(i => (string)i.Header == Strings.CreateDumpFile + "…")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.That(dumped, Is.EqualTo(process), "Dump retains the original single member and its creation time");
        }
    }

    [Test]
    public void Details_IncludeCapturedIdentityAndSuppressUnavailableMetrics()
    {
        var p = Example;
        var snapshot = new ProcessDetailsSnapshot(p, false, DateTimeOffset.Now, true, false, Strings.ProcessExited);
        var text = snapshot.Format();
        Assert.That(text,
            Does.Contain(p.ImagePath).And.Contain($"PID: {p.ProcessId}").And.Contain(Strings.ProcessHistoricalView));
        Assert.That(text, Does.Contain(Strings.ProcessExited));
        Assert.That(text, Does.Contain("CPU: " + Strings.MissingReading));
        Assert.That(text, Does.Contain(Strings.Threads + ": " + Strings.MissingReading));
        var group = snapshot with { Grouped = true, Process = p with { MemberIds = [12, 24], MemberCount = 2 } };
        Assert.That(group.Format(),
            Does.Contain("12, 24").And.Not.Contain("PID:").And.Not.Contain(Strings.ProcessStartedLabel + ":"));
    }

    [TestCase(20, 5, 0, "devenv.exe · PID 20", TestName = "Details_NameTheRunningParent")]
    [TestCase(20, 15, 0, "PID 20 · no longer running", TestName = "Details_RejectAReusedParentPid")]
    [TestCase(20, 10, 0, "PID 20 · no longer running", TestName = "Details_RejectAParentCreatedWithTheChild")]
    [TestCase(99, 5, 0, "PID 20 · no longer running", TestName = "Details_ReportAnExitedParent")]
    [TestCase(99, 5, 1, null, TestName = "Details_DoNotGuessFromACompactedSample")]
    [TestCase(20, 0, 0, null, TestName = "Details_DoNotGuessWithoutACreationTime")]
    public void Details_ShowTheParentProcess(int parentPid, long parentCreated, int compacted, string? expected)
    {
        var child = Example with { CreationTicks = 10, ParentProcessId = 20 };
        var sample = new MonitorSample(DateTimeOffset.Now, 1,
            [child, new ProcessUsage(parentPid, parentCreated, "devenv.exe", 1)], 0)
            { CompactedProcesses = compacted };
        var snapshot = new ProcessDetailsSnapshot(child, false, sample.Timestamp, false, true, "",
            Parent: ProcessParent.Find(child, sample));
        Assert.That(snapshot.Format(),
            Does.Contain($"{Strings.AiParentProcess}: {expected ?? Strings.MissingReading}"));
        Assert.That((snapshot with { Grouped = true }).Format(), Does.Not.Contain(Strings.AiParentProcess));
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void Details_IncludeVersionsOrMissingReadings(bool grouped, bool missing)
    {
        var process = Example with
        {
            FileVersion = missing ? "" : "1.2.3.4",
            ProductVersion = missing ? "" : "1.2 release"
        };
        var snapshot =
            new ProcessDetailsSnapshot(process, grouped, DateTimeOffset.Now, true, false, Strings.ProcessExited);
        var text = snapshot.Format();
        Assert.Multiple(() =>
        {
            Assert.That(text,
                Does.Contain(Strings.ProcessFileVersionLabel + ": " +
                             (missing ? Strings.MissingReading : process.FileVersion)));
            Assert.That(text,
                Does.Contain(Strings.ProcessProductVersionLabel + ": " +
                             (missing ? Strings.MissingReading : process.ProductVersion)));
        });
    }

    [Test]
    [SetCulture("en-US")]
    public void Details_UseOneDecimalForMemoryAndIo()
    {
        var snapshot = new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, false, true, "");
        var text = snapshot.Format();
        Assert.That(text, Does.Contain("42.0 MiB").And.Contain("0.3 MB/s"));
    }

    [Test]
    public void Details_FormatsOnDemandInspectionAndNeverAddsItToHistoricalOrGroupedViews()
    {
        var inspection = new ProcessInspection(false, "example.exe --token secret",
            new ProcessOwner("DOMAIN\\user", 1, true),
            new ProcessSignature(ProcessSignatureStatus.Verified, "Example Corp"));
        var live = new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, false, true, "")
            { Inspection = inspection }.Format();
        Assert.Multiple(() =>
        {
            Assert.That(live, Does.Contain(Strings.ProcessCommandLineLabel + ": " + inspection.CommandLine));
            Assert.That(live,
                Does.Contain(Strings.Format(Strings.ProcessSignatureVerified, inspection.Signature.Signer)));
            Assert.That(live, Does.Contain("DOMAIN\\user · " + Strings.Format(Strings.ProcessSession, 1) + " · " +
                                           Strings.ProcessElevated));
        });

        foreach (var unavailable in new[]
                 {
                     new ProcessDetailsSnapshot(Example, true, DateTimeOffset.Now, false, true, "")
                         { Inspection = inspection },
                     new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, true, true, "")
                         { Inspection = inspection }
                 })
            Assert.That(unavailable.Format(), Does.Not.Contain(inspection.CommandLine));
    }

    [TestCase(ProcessSignatureStatus.Verified, "Example Corp")]
    [TestCase(ProcessSignatureStatus.NotSigned, null)]
    [TestCase(ProcessSignatureStatus.Invalid, null)]
    [TestCase(ProcessSignatureStatus.Unavailable, null)]
    public void Details_FormatsEverySignatureStatus(ProcessSignatureStatus status, string? signer)
    {
        var snapshot = new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, false, true, "")
        {
            Inspection = new ProcessInspection(false, null, new ProcessOwner(null, null, null),
                new ProcessSignature(status, signer))
        };
        var expected = status switch
        {
            ProcessSignatureStatus.Verified => Strings.Format(Strings.ProcessSignatureVerified, signer),
            ProcessSignatureStatus.NotSigned => Strings.ProcessSignatureNotSigned,
            ProcessSignatureStatus.Invalid => Strings.ProcessSignatureInvalid,
            _ => Strings.MissingReading
        };
        Assert.That(snapshot.Format(), Does.Contain(Strings.ProcessFileSignedByLabel + ": " + expected));
    }

    [Test]
    public void Details_RejectsStaleInspectionAndShowsMissingRowsWithoutAnInspection()
    {
        var stale = new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, false, true, "")
        {
            Inspection = new ProcessInspection(true, "must not appear", new ProcessOwner("DOMAIN\\user", 1, true),
                new ProcessSignature(ProcessSignatureStatus.Verified, "Example Corp"))
        }.Format();
        var pending = new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now, false, true, "").Format();
        Assert.Multiple(() =>
        {
            Assert.That(stale, Does.Contain(Strings.ProcessExited).And.Not.Contain("must not appear"));
            Assert.That(stale,
                Does.Contain(Strings.ProcessCommandLineLabel + ": " + Strings.ProcessDetailsUnavailableForView));
            Assert.That(pending, Does.Contain(Strings.ProcessCommandLineLabel + ": " + Strings.MissingReading));
        });
    }

    [Test]
    [Apartment(ApartmentState.STA)]
    public async Task Properties_StartsAfterLoadedAndDiscardsACompletionAfterClose()
    {
        var completion = new TaskCompletionSource<ProcessInspection>();
        var reads = 0;
        var window = new ProcessPropertiesWindow(new ProcessDetailsSnapshot(Example, false, DateTimeOffset.Now,
            false, true, ""), _ => { }, _ =>
        {
            reads++;
            return completion.Task;
        });
        window.Resources["Surface"] = Brushes.Black;
        window.Resources["Text"] = Brushes.White;
        window.Resources["Accent"] = Brushes.Lime;
        Assert.That(reads, Is.Zero);
        window.Show();
        Assert.That(reads, Is.EqualTo(1));
        Assert.That(
            TestTree.Visual<Button>(window).Single(button => Equals(button.Content, Strings.CopyDetails))
                .IsEnabled,
            Is.False);
        window.Close();
        completion.SetResult(new ProcessInspection(false, "must not appear", null,
            new ProcessSignature(ProcessSignatureStatus.Unavailable, null)));
        await Task.Yield();
        Assert.That(window.IsVisible, Is.False);
    }

    [Test]
    public void Dump_RejectsUnidentifiedGroupedHistoricalAndSelfTargets()
    {
        var p = Example;
        Assert.That(ProcessDumpWriter.IsEligible(p, true, false), Is.True);
        Assert.That(ProcessDumpWriter.IsEligible(p, false, false), Is.False);
        Assert.That(ProcessDumpWriter.IsEligible(p, true, true), Is.False);
        var singleton = p with { MemberIds = [p.ProcessId] };
        Assert.That(ProcessDumpWriter.IsEligible(singleton, true, true), Is.True);
        Assert.That(ProcessDumpWriter.IsEligible(singleton with { MemberIds = [23456] }, true, true), Is.False);
        Assert.That(
            ProcessDumpWriter.IsEligible(singleton with { MemberCount = 2, MemberIds = [p.ProcessId, 23456] }, true,
                true), Is.False);
        foreach (var invalid in new[]
                 {
                     p with { ProcessId = 4 }, p with { CreationTicks = 0 },
                     p with { MemberIds = [p.ProcessId] }, p with { ProcessId = Environment.ProcessId }
                 })
            Assert.That(ProcessDumpWriter.IsEligible(invalid, true, false), Is.False);
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    [Category("Integration")]
    public void Native_DumpChecksLifetimeAndWritesOwnedHelper(bool fullMemory, bool grouped)
    {
        using var helper = Process.Start(new ProcessStartInfo
        {
            FileName = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments =
                "-NoProfile -NonInteractive -Command \"[Console]::WriteLine('ready'); Start-Sleep -Seconds 60\"",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
        })!;
        var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "WinMon-dump-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, "helper.dmp");
        try
        {
            Assert.That(
                helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)).GetAwaiter().GetResult(),
                Is.EqualTo("ready"));
            var usage = new ProcessUsage(helper.Id, helper.StartTime.ToUniversalTime().ToFileTimeUtc(), "Owned helper",
                0);
            if (grouped) usage = usage with { MemberIds = [helper.Id] };
            File.WriteAllText(path, "Existing destination");
            Assert.Throws<InvalidOperationException>(() =>
                ProcessDumpWriter.Write(usage with { CreationTicks = usage.CreationTicks + 1 }, path, fullMemory));
            Assert.That(File.ReadAllText(path), Is.EqualTo("Existing destination"));
            ProcessDumpWriter.Write(usage, path, fullMemory);
            using var reader = new BinaryReader(File.OpenRead(path));
            Assert.That(reader.ReadUInt32(), Is.EqualTo(0x504d444d), "MDMP signature");
            reader.BaseStream.Position = 24;
            var flags = reader.ReadUInt64();
            Assert.That((flags & 2) != 0, Is.EqualTo(fullMemory));
            Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1), "No partial file left behind");
            Assert.That(helper.HasExited, Is.False);
        }
        finally
        {
            if (!helper.HasExited)
            {
                helper.Kill();
                helper.WaitForExit(5000);
            }

            Directory.Delete(directory, true);
        }
    }
}