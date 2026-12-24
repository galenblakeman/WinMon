using System.Net;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MonCore.Monitoring;
using NUnit.Framework;
using WinMon.Controls;
using WinMon.Monitoring;
using WinMon.Resources;

namespace WinMon.Tests;

[TestFixture]
[Apartment(ApartmentState.STA)]
[SetUICulture("en")]
public sealed class ConnectionsViewTests
{
    [TestCase(@"C:\Apps\sample.exe", true)]
    [TestCase("", false)]
    public void PopOutMenuTargetsTheDisplayedExecutableOrLifetime(string path, bool grouped)
    {
        var owner = Owner with { ImagePath = path };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [owner], false);
        var row = view.DisplayedRows.Single();
        view.Rows.SelectedItem = row;
        (ProcessUsage Process, bool Grouped, string Name)? request = null;
        view.PopOutRequested = (process, grouped, name) => request = (process, grouped, name);

        foreach (var menu in new[] { view.CreateConnectionMenu(row)!, view.CreateMoreMenu()! })
        {
            request = null;
            menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.PopOutMonitor))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.That(request?.Process, Is.SameAs(owner));
            Assert.That(request?.Grouped, Is.EqualTo(grouped));
            Assert.That(PopOutTarget.ForProcess(request!.Value.Process, request.Value.Grouped, request.Value.Name).Kind,
                Is.EqualTo(grouped ? PopOutTargetKind.App : PopOutTargetKind.Process));
        }
    }

    [Test]
    public void ProcessNavigationRevealsTheExactExecutableBelowTopAndRestrictiveFilters()
    {
        var owners = Enumerable.Range(1, 6).Select(i => Owner with
        {
            ProcessId = 100 + i, CreationTicks = i, Name = "owner" + i,
            AppName = "Owner " + i, ImagePath = "C:\\owner" + i + ".exe", HasAppWindow = false
        }).ToArray();
        var endpoints = owners.Select(owner => Tcp with
        {
            ProcessId = owner.ProcessId, ProcessCreationTicks = owner.CreationTicks
        }).ToArray();
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(5, ConnectionSort.Tcp, true, true));
        view.Update(Frame(endpoints), owners, false);
        view.SearchText = "not-found";
        Assert.That(view.ShowApp(owners[^1] with { ImagePath = owners[^1].ImagePath.ToUpperInvariant() }), Is.True);
        Assert.That(view.Rows.SelectedItem,
            Is.SameAs(view.DisplayedRows.Single(row => row.Process?.ProcessId == owners[^1].ProcessId)));
        Assert.That(view.Settings.TopCount, Is.Zero);
        var selected = view.Rows.SelectedItem;
        Assert.That(view.ShowApp(owners[^1] with { ImagePath = "", CreationTicks = 9999 }), Is.False);
        Assert.That(view.Rows.SelectedItem, Is.SameAs(selected), "A reused PID cannot retarget navigation.");
    }

    [Test]
    public void RankedSeparatorFollowsVisiblePinsAndSelectedRanking()
    {
        var other = Owner with { ProcessId = 99, CreationTicks = 456, ImagePath = @"C:\other.exe", AppName = "Other" };
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, ConnectionSort.Tcp));
        view.Update(Frame(Tcp, Udp with { ProcessId = 99, ProcessCreationTicks = 456 }), [Owner, other], false);
        Assert.That(view.DisplayedRows.All(row => row.RankedLabel.Length == 0), Is.True);
        view.TogglePin(Owner);
        Assert.That(view.DisplayedRows.First().RankedLabel, Is.Empty);
        Assert.That(view.DisplayedRows.Last().RankedLabel,
            Is.EqualTo(Strings.Format(Strings.RankedByMetric, Strings.ConnectionsTcpCount)));
        view.Load(new ConnectionListSettings(10, ConnectionSort.Udp));
        Assert.That(view.DisplayedRows.Last().RankedLabel,
            Is.EqualTo(Strings.Format(Strings.RankedByMetric, Strings.ConnectionsUdpCount)));
        view.PinnedOnly.IsChecked = true;
        Assert.That(view.DisplayedRows.All(row => row.RankedLabel.Length == 0), Is.True);
        view.PinnedOnly.IsChecked = false;
        view.SearchText = "Other";
        Assert.That(view.DisplayedRows.Single().RankedLabel, Is.Empty);
        view.SearchText = string.Empty;
        view.TogglePin(Owner);
        Assert.That(view.DisplayedRows.All(row => row.RankedLabel.Length == 0), Is.True);
        Assert.That(view.PinSummary.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void SearchFindsAFlowEndpointLikeTheSharedQuery()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var network = Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 100, 200, 10, 20)) with
        {
            FlowTrafficSupported = true,
            Flows =
            [
                new ProcessNetworkFlowReading(owner.ProcessId, owner.CreationTicks, TransportProtocol.Udp,
                    "192.168.1.25:53000", "8.8.8.8:53", 10, 20, 1, 2)
            ]
        };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [owner], false, network, true);
        view.SearchText = "8.8.8.8";
        Assert.That(view.DisplayedRows.Select(row => row.Process?.ProcessId), Is.EqualTo(new int?[] { owner.ProcessId }));
        view.SearchText = "9.9.9.9";
        Assert.That(view.DisplayedRows, Is.Empty);
    }

    [Test]
    public void ClearingTheConnectionsQueryRestoresMatchingRows()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        view.SearchText = "no-such-process";
        Assert.That(view.DisplayedRows, Is.Empty);
        view.SearchText = string.Empty;
        Assert.That(view.DisplayedRows, Is.Not.Empty);
    }

    [Test]
    public void ActionBarKeepsTotalsOnOneLineWithoutRepeatingGridRates()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false,
            Network(new ProcessNetworkReading(Owner.ProcessId, Owner.CreationTicks, 100, 200, 10, 20)), true);
        view.Rows.SelectedIndex = 0;
        Assert.Multiple(() =>
        {
            Assert.That(view.SelectionDetail.Text, Does.Contain("100 B / 200 B"));
            Assert.That(view.SelectionDetail.Text, Does.Not.Contain("B/s").And.Not.Contain("\n"));
            Assert.That(view.SelectionDetail.ToolTip, Does.Contain("10 B/s").And.Contain("20 B/s"));
            Assert.That(view.SelectedDetailsForFixture, Does.Contain("100 B / 200 B").And.Contain("10 B/s"));
        });
        view.Update(Frame(Tcp), [Owner], false);
        Assert.That(view.SelectionDetail.Text, Is.EqualTo($"PID {Owner.ProcessId}"));
    }

    [Test]
    public void ExecutableRowsKeepAllEndpointsInPropertiesAndPreserveSelection()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var sibling = owner with { ProcessId = 99, CreationTicks = 456 };
        var view = new ConnectionsView();
        var frame = Frame(Tcp, Udp, Tcp with { ProcessId = 99, ProcessCreationTicks = 456 });
        view.Update(frame, [owner, sibling], false);
        view.SelectConnectionForFixture(owner.ProcessId, owner.CreationTicks);
        var row = view.DisplayedRows.Single();
        Assert.That(row.Connections, Has.Count.EqualTo(3));
        Assert.That(view.SelectedDetailsForFixture, Does.Contain("203.0.113.24:443").And.Contain("[::]:5353"));
        view.Update(frame, [owner, sibling], false);
        Assert.That(view.Rows.SelectedItem, Is.SameAs(row));
        view.SearchText = "203.0.113.24";
        Assert.That(view.DisplayedRows.Single().Connections, Has.Count.EqualTo(3));
        Assert.That(view.FindName("IndividualChip"), Is.Null);
        Assert.That(view.FindName("GroupedChip"), Is.Null);
    }

    [Test]
    public void PinsStayAboveTopAndPersistWhileDisconnectedWithoutStaleReadings()
    {
        var first = Owner with { ImagePath = @"C:\sample.exe", HasAppWindow = true };
        var other = first with { ProcessId = 99, CreationTicks = 456, ImagePath = @"C:\other.exe", AppName = "Other" };
        var view = new ConnectionsView();
        var frame = Frame(Tcp, Tcp with { ProcessId = 99, ProcessCreationTicks = 456 },
            Udp with { ProcessId = 99, ProcessCreationTicks = 456 });
        view.Load(new ConnectionListSettings(5, ConnectionSort.Tcp));
        view.Update(frame, [first, other], false);
        var changed = 0;
        view.PinsChanged += () => changed++;
        view.TogglePin(first);
        Assert.That(view.DisplayedRows.First().Process, Is.EqualTo(first));
        Assert.That(view.DisplayedRows.First().Pinned, Is.True);
        Assert.That(view.PinnedCountLabel.Text, Is.EqualTo(Strings.Format(Strings.PinnedProcessCount, 1)));
        Assert.That(view.PinSummary.Visibility, Is.EqualTo(Visibility.Visible));
        view.PinnedOnly.IsChecked = true;
        Assert.That(view.DisplayedRows, Has.Count.EqualTo(1));
        var restored = new ConnectionsView();
        restored.RestorePins(view.SavedPins);
        var relaunched = first with { ProcessId = 100, CreationTicks = 987 };
        restored.Update(
            Frame(Tcp with { ProcessId = relaunched.ProcessId, ProcessCreationTicks = relaunched.CreationTicks }),
            [relaunched], false);
        Assert.That(restored.DisplayedRows.Single().Pinned, Is.True);
        Assert.That(restored.DisplayedRows.Single().Process, Is.EqualTo(relaunched));
        restored.Update(Frame(), [], false);
        var missing = restored.DisplayedRows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(missing.Pinned, Is.True);
            Assert.That(missing.Connections, Is.Empty);
            Assert.That(missing.Detail, Is.EqualTo(Strings.ConnectionsNoObservedEndpoints));
            Assert.That(missing.Graph.Visibility, Is.EqualTo(Visibility.Hidden));
        });
        restored.Update(null, [], true);
        Assert.That(restored.DisplayedRows, Is.Empty, "Capture does not add unrecorded pins.");
        restored.Update(Frame(), [], true);
        Assert.That(restored.DisplayedRows, Is.Empty);
        restored.TogglePin(first);
        Assert.That(restored.DisplayedRows, Is.Empty);
        view.TogglePin(first);
        Assert.That(changed, Is.EqualTo(2));
    }

    [Test]
    public void PinsDoNotConsumeTopLimitAndUnknownPathsUseExactLifetimes()
    {
        var owners = Enumerable.Range(1, 7).Select(pid => Owner with { ProcessId = pid, Name = $"app{pid}" }).ToArray();
        var endpoints = owners.Select(owner => Tcp with { ProcessId = owner.ProcessId }).ToArray();
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(5, ConnectionSort.Tcp));
        view.Update(Frame(endpoints), owners, false);
        view.TogglePin(owners[6]);
        Assert.That(view.DisplayedRows, Has.Count.EqualTo(6));
        view.Update(
            Frame(endpoints.Select(endpoint => endpoint with { ProcessCreationTicks = Owner.CreationTicks + 1 })
                .ToArray()),
            owners.Select(owner => owner with { CreationTicks = owner.CreationTicks + 1 }).ToArray(), false);
        Assert.That(view.DisplayedRows.First().Connections, Is.Empty);
        Assert.That(view.DisplayedRows.First().Pinned, Is.True);
    }

    [Test]
    public void LateExecutableMetadataPromotesAndDeduplicatesPinsInOriginalOrder()
    {
        var sibling = Owner with { ProcessId = 99, CreationTicks = 456 };
        var endpoints = Frame(Tcp, Tcp with { ProcessId = 99, ProcessCreationTicks = 456 });
        var view = new ConnectionsView();
        view.Update(endpoints, [Owner, sibling], false);
        view.TogglePin(Owner);
        view.TogglePin(sibling);
        var known = Owner with { ImagePath = @"C:\sample.exe" };
        view.Update(endpoints, [known, sibling with { ImagePath = known.ImagePath }], false);
        Assert.Multiple(() =>
        {
            Assert.That(view.DisplayedRows, Has.Count.EqualTo(1));
            Assert.That(view.DisplayedRows[0].Pinned, Is.True);
            Assert.That(view.DisplayedRows[0].Connections, Has.Count.EqualTo(2));
            Assert.That(view.SavedPins, Has.Length.EqualTo(1));
            Assert.That(view.SavedPins[0].Grouped, Is.True);
        });
        view.TogglePin(known);
        Assert.That(view.DisplayedRows[0].Pinned, Is.False);
    }

    [Test]
    public void TrafficHistorySumsExecutableOwnersAndLeavesGapsForMissingRates()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var sibling = owner with { ProcessId = 99, CreationTicks = 456 };
        var other = owner with { ProcessId = 100, ImagePath = @"C:\other.exe" };
        var traffic = Network(new(owner.ProcessId, owner.CreationTicks, 1, 2, 100, 50),
            new(sibling.ProcessId, sibling.CreationTicks, 1, 2, 200, 75),
            new(other.ProcessId, other.CreationTicks, 1, 2, 9999, 9999));
        var sample = new MonitorSample(DateTimeOffset.Now, 0, [owner, sibling, other], 0);
        var capture = new ConnectionCapture(sample, Frame(Tcp), [owner, sibling, other], traffic);
        ConnectionCapture[] history =
        [
            capture, capture with { Network = null },
            capture with { Network = traffic with { Quality = ProcessNetworkQuality.WarmingUp } },
            capture with
            {
                Network = Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks + 1, 0, 0, 999,
                    999))
            }
        ];
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [owner], false, traffic, true, history);
        var data = ConnectionGraphData.Build(history, view.DisplayedRows)[ConnectionGraphData.Key(owner)];
        Assert.That(data.Values, Is.EqualTo(new double?[] { 425, null, null, null }));
        Assert.That(data.ScaleMaximum, Is.EqualTo(467.5).Within(0.001));
    }

    [TestCase(false)]
    [TestCase(true)]
    [SetCulture("en-US")]
    public void CopyTrafficHistoryShowsEachDirectionWithinTheSelectedWindow(bool more)
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var sibling = owner with { ProcessId = 99, CreationTicks = 456 };
        var end = DateTimeOffset.UnixEpoch.AddHours(1);

        ConnectionCapture At(int seconds, double receive, double? send,
            ProcessNetworkQuality quality = ProcessNetworkQuality.None)
        {
            var sample = new MonitorSample(end.AddSeconds(seconds), 0, [owner, sibling], 0);
            var traffic = Network(new(owner.ProcessId, owner.CreationTicks, 0, 0, receive, send),
                    new(sibling.ProcessId, sibling.CreationTicks, 0, 0, receive, send)) with
                {
                    Quality = quality
                };
            return new ConnectionCapture(sample, Frame(Tcp), [owner, sibling], traffic);
        }

        var selected = At(0, 0, 350);
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(TrafficSeconds: 60));
        view.Update(selected.Connections, [owner, sibling], true, selected.Network, true,
        [
            At(-61, 900, 900), At(-60, 100, 0), At(-30, 50, null), At(-1, 800, 800, ProcessNetworkQuality.WarmingUp),
            selected, At(1, 700, 700)
        ], selected);
        var row = view.DisplayedRows.Single();
        view.Rows.SelectedItem = row;
        var menu = more ? view.CreateMoreMenu()! : view.CreateConnectionMenu(row)!;
        var items = menu.Items.OfType<MenuItem>().ToArray();
        if (more) Assert.That(items.Select(entry => entry.Header), Is.EqualTo(new[] { Strings.ConnectionsShowProcess, Strings.CopyTrafficHistory }));
        var item = items.Single(entry => Equals(entry.Header, Strings.CopyTrafficHistory));
        string? text = null;
        view.CopyHistoryRequested += report => text = report;

        Assert.That(item.IsEnabled, Is.True);
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        Assert.That(text, Does.Contain("Sample app · Traffic history"));
        var lines = text!.Split(Environment.NewLine);
        Assert.That(lines.Single(line => line.StartsWith("Received", StringComparison.Ordinal)),
            Does.Contain(TableMetricText.IoRate(200)).And.Contain("3/4 samples available"));
        Assert.That(lines.Single(line => line.StartsWith("Sent", StringComparison.Ordinal)),
            Does.Contain(TableMetricText.IoRate(700)).And.Contain("2/4 samples available"));
    }

    [Test]
    [SetCulture("en-US")]
    public void TrafficHistoryAttributesCounterGrowthToRemoteAddresses()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var other = owner with { ProcessId = 100, ImagePath = @"C:\other.exe" };
        var start = DateTimeOffset.UnixEpoch.AddHours(1);

        ProcessNetworkFlowReading Flow(string remote, long received, ProcessUsage? process = null) =>
            new((process ?? owner).ProcessId, owner.CreationTicks, TransportProtocol.Tcp, "192.168.1.25:50000",
                remote, received, 0, 0, 0);

        ConnectionCapture At(int seconds, bool shed, params ProcessNetworkFlowReading[] flows)
        {
            var sample = new MonitorSample(start.AddSeconds(seconds), 0, [owner, other], 0);
            var network = Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 0, 0, 100, 0)) with
            {
                FlowTrafficSupported = true, Flows = flows
            };
            return new ConnectionCapture(sample, shed ? null : Frame(Tcp), shed ? [] : [owner, other], network);
        }

        var idle = Enumerable.Range(1, 10).Select(i => Flow($"198.51.100.{i}:80", 5)).ToArray();
        ConnectionCapture[] history =
        [
            At(0, true),
            At(1, false, [Flow("203.0.113.24:443", 900), Flow("203.0.113.99:443", 0, other), .. idle]),
            At(2, false, [Flow("203.0.113.24:443", 990), Flow("[2001:db8::1]:443", 300), .. idle]),
            At(3, false,
                [Flow("203.0.113.24:8443", 40), Flow("[2001:db8::1]:443", 50), Flow("203.0.113.99:443", 700, other), .. idle])
        ];

        var text = RowHistoryText.Traffic("Sample app", owner, history, history[^1], 60,
            new ConnectionTrafficSummary(600, 0, true, false, 3));
        var lines = text.Split(Environment.NewLine);

        Assert.Multiple(() =>
        {
            // The new pair and the restarted counter count in full; bytes from before the first capture do not.
            Assert.That(lines.Single(line => line.StartsWith("2001:db8::1\t", StringComparison.Ordinal)),
                Does.StartWith("2001:db8::1\tTCP\t443\t1\t").And.Contain("≥ 350 B"));
            Assert.That(lines.Single(line => line.StartsWith("203.0.113.24\t", StringComparison.Ordinal)),
                Does.StartWith("203.0.113.24\tTCP\t443, 8443\t2\t").And.Contain("≥ 130 B"));
            Assert.That(text, Does.Not.Contain("203.0.113.99"), "Another app's address leaked into the copy.");
            Assert.That(text, Does.Contain("Other addresses: 2"));
            Assert.That(lines.Single(line => line.StartsWith("Not matched", StringComparison.Ordinal)),
                Does.Contain("≈ 120 B"));
            Assert.That(lines.Single(line => line.StartsWith("Received ·", StringComparison.Ordinal)),
                Does.Contain("600 B"));
        });
    }

    [Test]
    public void TrafficTimelineLeavesUnreadableSlicesBlank()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var start = DateTimeOffset.UnixEpoch.AddHours(1);
        var history = Enumerable.Range(0, 10).Select(i => new ConnectionCapture(
            new MonitorSample(start.AddSeconds(i), 0, [owner], 0), Frame(Tcp), [owner],
            i == 4 ? null : Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 0, 0, 100, 0))))
            .ToArray();
        var lines = RowHistoryText.Traffic("Sample app", owner, history, history[^1], 60).Split(Environment.NewLine);
        var slices = lines.SkipWhile(line => line != Strings.RowHistoryTimeline).Skip(2).Take(10)
            .Select(line => line.Split('\t')[1]).ToArray();
        Assert.That(slices.Count(rate => rate == Strings.MissingReading), Is.EqualTo(1));
        Assert.That(slices.Count(rate => rate == TableMetricText.IoRate(100)), Is.EqualTo(9));
    }

    [Test]
    public void LiveDetailsListEndpointTrafficAndObservedFlows()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var network = Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 100, 200, 10, 20)) with
        {
            FlowTrafficSupported = true,
            Flows =
            [
                new ProcessNetworkFlowReading(owner.ProcessId, owner.CreationTicks, TransportProtocol.Tcp,
                    "192.168.1.25:50000", "203.0.113.24:443", 300, 400, 30, 40),
                new ProcessNetworkFlowReading(owner.ProcessId, owner.CreationTicks, TransportProtocol.Udp,
                    "192.168.1.25:53000", "203.0.113.53:53", 10, 20, 1, 2)
            ]
        };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp, Udp), [owner], false, network, true);
        view.Rows.SelectedIndex = 0;
        string? copied = null;
        view.CopyRequested += text => copied = text;
        view.CopyDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        string? shown = null;
        view.PropertiesRequested += (_, text) => shown = text;
        view.Properties.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Multiple(() =>
        {
            Assert.That(shown, Does.Contain($"{Strings.ConnectionsTcpStateEstablished}{Environment.NewLine}\t↓ " +
                                            $"{TableMetricText.IoRate(30)}  ↑ {TableMetricText.IoRate(40)}"));
            Assert.That(copied, Does.Contain($"203.0.113.24:443\t{Strings.ConnectionsTcpStateEstablished}\t" +
                                             $"{TableMetricText.IoRate(30)}\t{TableMetricText.IoRate(40)}\t" +
                                             $"{UsageText.Bytes(300)}\t{UsageText.Bytes(400)}"));
            Assert.That(copied, Does.Contain("203.0.113.53:53"));
            Assert.That(copied, Does.Contain("[::]:5353"), "An endpoint without traffic must stay listed.");
        });
    }

    [Test]
    public void FlowOnlyOwnersAppearAsRowsWithoutEndpoints()
    {
        // The endpoint closed between polls, but its traffic was captured; the report, CLI and Ask AI list it too.
        var closed = Owner with { ProcessId = 515151, CreationTicks = 77, Name = "closed", AppName = "Closed app" };
        var network = Network(new ProcessNetworkReading(closed.ProcessId, closed.CreationTicks, 300, 400, 30, 40)) with
        {
            FlowTrafficSupported = true,
            Flows =
            [
                new ProcessNetworkFlowReading(closed.ProcessId, closed.CreationTicks, TransportProtocol.Tcp,
                    "192.168.1.25:50001", "203.0.113.25:443", 300, 400, 30, 40)
            ]
        };
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, ConnectionSort.Receive));
        view.Update(Frame(Tcp), [Owner, closed], false, network, true);
        var row = view.DisplayedRows.Single(row => row.Process?.ProcessId == closed.ProcessId);
        Assert.Multiple(() =>
        {
            Assert.That(view.DisplayedRows.Select(row => row.Name), Is.EqualTo(new[] { "Closed app", "Sample app" }));
            Assert.That(row.Connections, Is.Empty);
            Assert.That(row.Detail, Is.EqualTo(Strings.ConnectionsNoObservedEndpoints));
            Assert.That(row.Receive, Is.EqualTo(TableMetricText.IoRate(30)));
        });
    }

    private static MenuItem? ShowProcessItem(ConnectionsView view) =>
        view.CreateMoreMenu()?.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Strings.ConnectionsShowProcess));

    private static readonly ProcessUsage Owner = new(424242, 123, "sample", 1) { AppName = "Sample app" };

    private static readonly NetworkConnection Tcp = new(Owner.ProcessId, Owner.CreationTicks, TransportProtocol.Tcp,
        new(IPAddress.Parse("192.168.1.25"), 50000), new(IPAddress.Parse("203.0.113.24"), 443), TcpState.Established);

    private static readonly NetworkConnection Udp = new(Owner.ProcessId, Owner.CreationTicks, TransportProtocol.Udp,
        new(IPAddress.IPv6Any, 5353));

    private static NetworkConnectionsFrame Frame(params NetworkConnection[] connections)
    {
        return new NetworkConnectionsFrame(connections, NetworkAddressFamilyStatus.Success,
            NetworkAddressFamilyStatus.Success);
    }

    private static ProcessNetworkFrame Network(params ProcessNetworkReading[] readings)
    {
        return new ProcessNetworkFrame(10, 1, ProcessNetworkQuality.None, readings);
    }

    [Test]
    public void SinceStartTrafficHistoryCoversOnlyTheRetainedCounterSession()
    {
        var owner = Owner with { ImagePath = @"C:\sample.exe" };
        var (before, now) = (Guid.NewGuid(), Guid.NewGuid());

        ConnectionCapture At(int seconds, Guid session, string remote, long received)
        {
            var network = Network(new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, received, 0, 0, 0)) with
            {
                CounterSessionId = session, FlowTrafficSupported = true,
                Flows =
                [
                    new ProcessNetworkFlowReading(owner.ProcessId, owner.CreationTicks, TransportProtocol.Tcp,
                        "192.168.1.25:50000", remote, received, 0, 0, 0)
                ]
            };
            return new ConnectionCapture(new MonitorSample(DateTimeOffset.UnixEpoch.AddHours(1).AddSeconds(seconds), 0, [owner], 0),
                Frame(Tcp), [owner], network);
        }

        ConnectionCapture[] history =
        [
            At(0, before, "203.0.113.99:443", 100), At(10, before, "203.0.113.99:443", 900),
            At(20, now, "203.0.113.24:443", 5000), At(30, now, "203.0.113.24:443", 5300)
        ];
        var totals = ConnectionQuery.TrafficSummary(ConnectionTrafficTotals.Build(history, history[^1], 60), [owner],
            history[^1].Network!.Flows);
        var text = RowHistoryText.Traffic("Sample app", owner, history, history[^1], 60, totals);
        Assert.Multiple(() =>
        {
            Assert.That(totals.ReceivedBytes, Is.EqualTo(300), "The row's total since start is 5,300 bytes.");
            Assert.That(text, Does.Contain("203.0.113.24\t").And.Contain("≥ 300 B"));
            Assert.That(text, Does.Not.Contain("203.0.113.99"), "The app total does not cover the earlier session.");
        });
    }

    [Test]
    public void DisabledMonitoringUsesTcpRankingAndPreservesSavedThroughputChoice()
    {
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, ConnectionSort.Send));
        var changes = 0;
        view.SettingsChanged += _ => changes++;
        view.Update(Frame(Tcp), [Owner], false);
        var receive = (ComboBoxItem)view.Rank.Items[0];
        Assert.Multiple(() =>
        {
            Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Tcp));
            Assert.That(view.Settings.Sort, Is.EqualTo(ConnectionSort.Send));
            Assert.That(receive.IsEnabled, Is.False);
            Assert.That(((ComboBoxItem)view.Rank.Items[1]).IsEnabled, Is.False);
            Assert.That(receive.ToolTip, Is.Not.Null);
            Assert.That(view.ReceiveHeader.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(view.DisplayedRows, Has.Count.EqualTo(1));
        });
        view.Update(Frame(Tcp), [Owner], false,
            Network(new ProcessNetworkReading(Owner.ProcessId, Owner.CreationTicks, 1, 2, 3, 4)), true);
        Assert.Multiple(() =>
        {
            Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Send));
            Assert.That(((ComboBoxItem)view.Rank.Items[0]).IsEnabled, Is.True);
            Assert.That(view.TrafficPrompt.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(changes, Is.Zero);
        });
        view.Update(Frame(Tcp), [Owner], false);
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Tcp));
        view.SetTopCount(20);
        Assert.That(view.Settings.Sort, Is.EqualTo(ConnectionSort.Send));
        view.Rank.SelectedIndex = 0;
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Tcp));
        Assert.That(changes, Is.Zero);
    }

    [Test]
    public void EnableTrafficButtonOnlyOffersLiveSupportedSettingsAndRaisesRequest()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        Assert.That(view.TrafficPrompt.Visibility, Is.EqualTo(NetworkSetupBroker.Supported
            ? Visibility.Visible
            : Visibility.Collapsed));
        var requested = false;
        view.TrafficSettingsRequested += () => requested = true;
        view.EnableTrafficMonitoring.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(requested, Is.True);
        view.Update(Frame(Tcp), [Owner], true);
        Assert.That(view.TrafficPrompt.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [TestCase(800, false)]
    [TestCase(320, true)]
    public void TrafficSetupStripKeepsButtonWithinBoundsAndReflows(double width, bool wraps)
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        view.TrafficPrompt.Visibility = Visibility.Visible;
        foreach (var currentWidth in new[] { 800d, width, 800d, width })
        {
            view.Measure(new Size(currentWidth, 600));
            view.Arrange(new Rect(0, 0, currentWidth, 600));
            view.UpdateLayout();
        }

        var button = view.EnableTrafficMonitoring;
        var dismiss = view.DismissTrafficSetupButton;
        var origin = button.TranslatePoint(new Point(), view.TrafficPrompt);
        var dismissOrigin = dismiss.TranslatePoint(new Point(), view.TrafficPrompt);
        Assert.Multiple(() =>
        {
            Assert.That(button.ActualHeight, Is.EqualTo(24));
            Assert.That(view.TrafficPrompt.ActualHeight, wraps ? Is.GreaterThan(28) : Is.EqualTo(28));
            Assert.That(origin.X, Is.GreaterThanOrEqualTo(0));
            Assert.That(origin.Y, Is.GreaterThanOrEqualTo(0));
            Assert.That(origin.X + button.ActualWidth, Is.LessThanOrEqualTo(view.TrafficPrompt.ActualWidth));
            Assert.That(origin.Y + button.ActualHeight, Is.LessThanOrEqualTo(view.TrafficPrompt.ActualHeight));
            Assert.That(dismissOrigin.X, Is.GreaterThanOrEqualTo(origin.X + button.ActualWidth));
            Assert.That(dismissOrigin.X + dismiss.ActualWidth, Is.LessThanOrEqualTo(view.TrafficPrompt.ActualWidth));
            Assert.That(AutomationProperties.GetName(dismiss), Is.EqualTo(Strings.DismissTrafficSetupBanner));
            Assert.That(Grid.GetRow(view.TrafficPrompt),
                Is.LessThan(Grid.GetRow(view.HeaderScroller)));
            Assert.That(AutomationProperties.GetName(button),
                Is.EqualTo(Strings.ConnectionsEnableTrafficMonitoring));
        });
    }

    [Test]
    public void ThroughputRankingExplainsDisabledMonitoring()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        Assert.That(view.Notice.Text, Is.EqualTo(Strings.NetworkProcessMonitoringDisabled));
        Assert.That(view.Notice.Visibility, Is.EqualTo(Visibility.Collapsed));
        view.Load(new ConnectionListSettings(10, ConnectionSort.Tcp));
        Assert.That(view.Notice.Text, Is.Empty);
    }

    [Test]
    public void MissingProcessFromTargetSampleDisablesNavigationButKeepsProperties()
    {
        var view = new ConnectionsView { CanShowInProcesses = _ => false };
        view.Update(Frame(Tcp), [Owner], true);
        view.Rows.SelectedIndex = 0;
        Assert.Multiple(() =>
        {
            Assert.That(ShowProcessItem(view)?.IsEnabled == true, Is.False);
            Assert.That(view.Properties.IsEnabled, Is.True);
        });
    }

    [Test]
    public void ReusedPidAndUnknownLifetimeCannotNavigateToCurrentOwner()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp with { ProcessCreationTicks = 456 }), [Owner], false);
        view.SelectConnectionForFixture(Owner.ProcessId, 456);
        Assert.Multiple(() =>
        {
            Assert.That(view.SelectedProcessForFixture, Is.Null);
            Assert.That(ShowProcessItem(view)?.IsEnabled == true, Is.False);
            Assert.That(view.CopyDetails.IsEnabled, Is.True);
        });
        view.Update(Frame(Tcp with { ProcessCreationTicks = null }), [Owner], false);
        view.Rows.SelectedIndex = 0;
        Assert.That(ShowProcessItem(view)?.IsEnabled == true, Is.False);
    }

    [Test]
    public void UnavailableFrameClearsRowsAndActionsAndSuccessfulEmptyIsDistinct()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        view.SelectConnectionForFixture(Owner.ProcessId, Owner.CreationTicks);
        view.Update(new([], new(false, 5), new(false, 5)), [Owner], false);
        Assert.Multiple(() =>
        {
            Assert.That(view.DisplayedRows, Is.Empty);
            Assert.That(view.CopyDetails.IsEnabled, Is.False);
            Assert.That(ShowProcessItem(view)?.IsEnabled == true, Is.False);
            Assert.That(view.Notice.Text, Does.Contain("unavailable"));
        });
        view.Update(Frame(), [Owner], false);
        Assert.That(view.Notice.Text, Is.EqualTo("No matching connections."));
    }

    [Test]
    public void GroupCopyIncludesEveryFilteredEndpointAndUdpHasNoPeerOrState()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp, Udp), [Owner], true);
        view.Rows.SelectedIndex = 0;
        string? report = null;
        view.CopyRequested += text => report = text;
        view.CopyDetails.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Multiple(() =>
        {
            Assert.That(report, Does.Contain("Sample app").And.Contain("203.0.113.24:443").And.Contain("[::]:5353"));
            Assert.That(view.Notice.Text, Does.Contain("selected sample"));
            Assert.That(view.DisplayedRows[0].Icon, Is.Not.Null);
            Assert.That(TableMetricText.ConnectionState(null), Is.EqualTo(Strings.MissingReading));
        });
    }

    [Test]
    public void UnmatchedOwnerShowsItsPidInsteadOfZeroProcesses()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [], false);
        Assert.That(view.DisplayedRows.Single().Detail, Is.EqualTo("PID 424242"));
    }

    [Test]
    public void UnknownExecutablePathsNeverMergeAndGroupNavigationUsesLiveMembers()
    {
        var other = Owner with { ProcessId = 99, CreationTicks = 234, AppName = Owner.AppName };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp, Tcp with { ProcessId = other.ProcessId, ProcessCreationTicks = other.CreationTicks }),
            [Owner, other], false);
        Assert.That(view.DisplayedRows.Count, Is.EqualTo(2));

        IReadOnlyList<ProcessUsage>? requested = null;
        view.GroupRequested += members => requested = members;
        view.Rows.SelectedItem = view.DisplayedRows.First();
        ShowProcessItem(view)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(requested, Is.Not.Null.And.Count.EqualTo(1));
    }

    [Test]
    public void GroupedNetworkSummaryUsesAllKnownExecutableLifetimesNotEndpoints()
    {
        var sibling = Owner with { ProcessId = 99, CreationTicks = 234, ImagePath = @"C:\Apps\sample.exe" };
        var owner = Owner with { ImagePath = @"c:\apps\SAMPLE.exe" };
        var view = new ConnectionsView();
        var network = Network(
                new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 100, 200, 10, 20),
                new ProcessNetworkReading(sibling.ProcessId, sibling.CreationTicks, 300, 400, 30, 40)) with
            {
                Owners = [sibling]
            };
        view.Update(Frame(Tcp), [owner], false, network, true);

        var group = view.DisplayedRows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(group.Network, Does.Contain("40 B/s").And.Contain("60 B/s"));
            Assert.That(group.NetworkToolTip, Does.Contain("400 B / 600 B"));
            Assert.That(group.NetworkVisibility, Is.EqualTo(Visibility.Visible));
        });
    }

    [Test]
    public void DisabledNetworkPreservesExistingColumnWidths()
    {
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [Owner], false);
        Assert.Multiple(() =>
        {
            Assert.That(view.ReceiveHeaderColumn.Width.Value, Is.Zero);
            Assert.That(view.ReceiveHeader.Visibility, Is.EqualTo(Visibility.Collapsed));
            Assert.That(view.DisplayedRows.Single().ReceiveColumnWidth.Value, Is.Zero);
        });
    }

    [Test]
    public void RetainedExitedMemberTotalsDoNotMakeCurrentExecutableRatesUnavailable()
    {
        var owner = Owner with { ImagePath = @"C:\Apps\sample.exe" };
        var exited = owner with { ProcessId = 99, CreationTicks = 234 };
        var network = Network(
                new ProcessNetworkReading(owner.ProcessId, owner.CreationTicks, 100, 200, 10, 20),
                new ProcessNetworkReading(exited.ProcessId, exited.CreationTicks, 300, 400, null, null)) with
            {
                Owners = [exited],
                CurrentLifetimes = new HashSet<ProcessLifetimeIdentity> { owner.Identity }
            };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [owner], false, network, true);

        var group = view.DisplayedRows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(group.Network, Does.Contain("10 B/s").And.Contain("20 B/s"));
            Assert.That(group.NetworkToolTip, Does.Contain("400 B / 600 B"));
        });
    }

    [Test]
    public void UnavailableNetworkFrameNeverShowsItsNumericRates()
    {
        var view = new ConnectionsView();
        var network = Network(new ProcessNetworkReading(Owner.ProcessId, Owner.CreationTicks, 100, 200, 10, 20)) with
        {
            Quality = ProcessNetworkQuality.Unavailable
        };
        view.Update(Frame(Tcp), [Owner], false, network, true);

        var group = view.DisplayedRows.Single();
        Assert.Multiple(() =>
        {
            Assert.That(group.Network, Does.Contain(Strings.MissingReading));
            Assert.That(group.NetworkToolTip, Does.Contain("100 B / 200 B"));
        });
    }

    [Test]
    public void LoopbackEndpointsAreIncluded()
    {
        var view = new ConnectionsView();
        var local = Tcp with
        {
            LocalEndpoint = new(IPAddress.Loopback, 50000), RemoteEndpoint = new(IPAddress.Loopback, 443)
        };
        view.Update(Frame(Tcp, local, Udp), [Owner], false);
        Assert.That(view.DisplayedRows.Single().Connections, Has.Count.EqualTo(3));
    }

    [Test]
    public void IntervalColumnsUseSelectedPeriodAndKeepLiveRates()
    {
        var view = new ConnectionsView();
        var first = new ConnectionCapture(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 0, [], 0),
            Frame(Tcp), [Owner],
            Network(new ProcessNetworkReading(Owner.ProcessId, Owner.CreationTicks, 100, 200, 10, 20)));
        var last = first with
        {
            Sample = first.Sample with { Timestamp = first.Sample.Timestamp.AddSeconds(60) },
            Network = Network(new ProcessNetworkReading(Owner.ProcessId, Owner.CreationTicks, 400, 700, 10, 20))
        };
        var totals = ConnectionTrafficTotals.Build([first, last], last, 300);
        view.Update(Frame(Tcp), [Owner], false, last.Network, true, [first, last], last, totals);
        var row = view.DisplayedRows.Single();
        Assert.That(row.Received, Does.Contain("300 B"));
        Assert.That(row.Sent, Does.Contain("500 B"));
        Assert.That(row.Receive, Does.Contain("10 B/s"));
        Assert.That(row.TrafficToolTip, Does.Contain("60 seconds"));
        view.TrafficPeriod.SelectedIndex = 3;
        Assert.That(view.Settings.TrafficSeconds, Is.Zero);
        Assert.That(row.Received, Does.Contain("400 B"));
        Assert.That(row.Sent, Does.Contain("700 B"));
    }

    [TestCase(4)]
    [TestCase(5)]
    public void ByteRankingFollowsPeriodAndPreservesChoiceWhenMonitoringIsDisabled(int sort)
    {
        var firstOwner = Owner with { ImagePath = @"C:\first.exe" };
        var secondOwner = Owner with { ProcessId = 99, CreationTicks = 456, ImagePath = @"C:\second.exe" };
        var missingOwner = Owner with
        {
            ProcessId = 98, CreationTicks = 789, ImagePath = @"C:\missing.exe", AppName = "AAA"
        };
        var frame = Frame(Tcp, Tcp with { ProcessId = 99, ProcessCreationTicks = 456 },
            Tcp with { ProcessId = 98, ProcessCreationTicks = 789 });
        var first = new ConnectionCapture(new MonitorSample(DateTimeOffset.UnixEpoch.AddSeconds(1), 0, [], 0),
            frame, [firstOwner, secondOwner, missingOwner], Network(
                new(firstOwner.ProcessId, firstOwner.CreationTicks, 1000, 100, 20, 10),
                new(secondOwner.ProcessId, secondOwner.CreationTicks, 100, 1000, 10, 20)));
        var last = first with
        {
            Sample = first.Sample with { Timestamp = first.Sample.Timestamp.AddSeconds(60) },
            Network = Network(new(firstOwner.ProcessId, firstOwner.CreationTicks, 1300, 600, 20, 10),
                new(secondOwner.ProcessId, secondOwner.CreationTicks, 600, 1300, 10, 20))
        };
        var view = new ConnectionsView();
        view.Load(new ConnectionListSettings(10, (ConnectionSort)sort));
        view.Update(frame, first.Owners, false, last.Network, true, [first, last], last,
            ConnectionTrafficTotals.Build([first, last], last, 300));
        var intervalWinner = sort == (int)ConnectionSort.Received ? secondOwner : firstOwner;
        var sessionWinner = sort == (int)ConnectionSort.Received ? firstOwner : secondOwner;
        Assert.That(view.DisplayedRows.First().Process, Is.EqualTo(intervalWinner));
        Assert.That(view.DisplayedRows.Last().Process, Is.EqualTo(missingOwner));
        view.TrafficPeriod.SelectedIndex = 3;
        Assert.That(view.DisplayedRows.First().Process, Is.EqualTo(sessionWinner));
        view.Update(frame, first.Owners, false);
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo((int)ConnectionSort.Tcp));
        Assert.That(view.Settings.Sort, Is.EqualTo((ConnectionSort)sort));
        Assert.That(((ComboBoxItem)view.Rank.Items[sort]).IsEnabled, Is.False);
        view.Update(frame, first.Owners, false, last.Network, true, [first, last], last,
            ConnectionTrafficTotals.Build([first, last], last, 0));
        Assert.That(view.Rank.SelectedIndex, Is.EqualTo(sort));
        Assert.That(view.DisplayedRows.First().Process, Is.EqualTo(sessionWinner));
    }

    [Test]
    public void PropertiesUseCompleteEndpointDetails()
    {
        var owner = Owner with { ImagePath = @"C:\Apps\sample.exe" };
        var view = new ConnectionsView();
        view.Update(Frame(Tcp), [owner], false);
        view.Rows.SelectedIndex = 0;
        (string? Name, string? Details) properties = default;
        view.PropertiesRequested += (name, details) => properties = (name, details);
        view.Properties.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.That(properties.Details,
            Does.Contain("192.168.1.25:50000").And.Contain("203.0.113.24:443").And.Contain(owner.ImagePath));
        Assert.That(properties.Details, Does.Contain(Environment.NewLine + Strings.ProcessPathLabel));

        var expected = properties;
        var menuItem = view.CreateConnectionMenu(view.DisplayedRows.Single())!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, Strings.Properties));
        Assert.That(menuItem.IsEnabled, Is.True);
        view.Update(Frame(Udp), [owner], false);
        properties = default;
        menuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.That(properties, Is.EqualTo(expected));
    }
}
