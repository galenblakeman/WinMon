using System.Net.Sockets;
using System.Text.Json;
using NUnit.Framework;

namespace WinMon.NetworkProbe.Tests;

[TestFixture]
[NonParallelizable]
public sealed class SocketWorkloadTests
{
    private static readonly (string Name, bool Ipv6, int Bytes)[] ExpectedScenarios =
    [
        ("tcp4-existing", false, 16 * 1024 * 1024), ("tcp6-existing", true, 16 * 1024 * 1024),
        ("tcp4-short", false, 32 * 4096), ("tcp6-short", true, 32 * 4096),
        ("udp4", false, 1024 * 1024), ("udp6", true, 1024 * 1024),
        ("tcp4-load", false, 32 * 1024 * 1024), ("tcp6-load", true, 32 * 1024 * 1024),
        ("udp4-load", false, 2 * 1024 * 1024), ("udp6-load", true, 2 * 1024 * 1024)
    ];

    [Test]
    [Category("Integration")]
    public async Task Scenarios_TransferTheReportedPayloadAndStopCleanly()
    {
        var input = Console.In;
        var output = Console.Out;
        var names = ExpectedScenarios.Select(scenario => scenario.Name).ToArray();
        Assert.That(SocketWorkload.Scenarios.Select(scenario => scenario.Name), Is.EqualTo(names));
        using var commands = new StringReader(string.Join('\n', names.Append("stop")));
        using var report = new StringWriter();
        try
        {
            Console.SetIn(commands);
            Console.SetOut(report);
            Assert.That(await SocketWorkload.RunAsync(new LoadClock()), Is.Zero);
        }
        finally
        {
            Console.SetIn(input);
            Console.SetOut(output);
        }

        var lines = report.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.That(lines[0], Is.EqualTo("ready"));
        var results = lines.Skip(1).Select(line => JsonSerializer.Deserialize<WorkloadResult>(line)!).ToArray();
        Assert.That(results.Select(result => result.Scenario), Is.EqualTo(names));
        foreach (var (result, expected) in results.Zip(ExpectedScenarios))
        {
            if (expected.Ipv6 && !Socket.OSSupportsIPv6)
            {
                Assert.That(result.Skipped, Is.EqualTo("IPv6 unavailable"));
                Assert.That(result.PayloadSent, Is.Zero);
                Assert.That(result.PayloadReceived, Is.Zero);
                continue;
            }

            Assert.Multiple(() =>
            {
                Assert.That(result.Skipped, Is.Null, result.Scenario);
                Assert.That(result.PayloadSent, Is.EqualTo(expected.Bytes), result.Scenario);
                Assert.That(result.PayloadReceived, Is.EqualTo(result.PayloadSent), result.Scenario);
            });
        }
    }

    // Each load loop reads its start timestamp, then checks the clock after each real batch.
    private sealed class LoadClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Interlocked.Add(ref _timestamp, TimeSpan.FromMilliseconds(1500).Ticks);
        }
    }

    [Test]
    [Category("Integration")]
    public void UnknownScenario_IsRejected()
    {
        var input = Console.In;
        var output = Console.Out;
        using var commands = new StringReader("unknown\n");
        using var report = new StringWriter();
        try
        {
            Console.SetIn(commands);
            Console.SetOut(report);
            Assert.ThrowsAsync<ArgumentException>(async () => await SocketWorkload.RunAsync());
        }
        finally
        {
            Console.SetIn(input);
            Console.SetOut(output);
        }
    }

    [Test]
    [Category("Integration")]
    public async Task ExistingReport_IsNeverOverwritten()
    {
        var path = Path.GetTempFileName();
        var error = Console.Error;
        using var report = new StringWriter();
        try
        {
            await File.WriteAllTextAsync(path, "original");
            Console.SetError(report);
            Assert.That(await Program.Main(["--output", path]), Is.EqualTo(2));
            Assert.That(await File.ReadAllTextAsync(path), Is.EqualTo("original"));
            Assert.That(report.ToString(), Does.Contain("Refusing to replace"));
        }
        finally
        {
            Console.SetError(error);
            File.Delete(path);
        }
    }

    [Test]
    public async Task ReportUnderAFileIsRejectedBeforeStartingTheCapture()
    {
        var parent = Path.GetTempFileName();
        var originalError = Console.Error;
        var originalOutput = Console.Out;
        using var error = new StringWriter();
        using var output = new StringWriter();
        try
        {
            Console.SetError(error);
            Console.SetOut(output);
            var exitCode = await Program.Main(["--output", Path.Combine(parent, "report.json")]);
            Assert.Multiple(() =>
            {
                Assert.That(exitCode, Is.EqualTo(2));
                Assert.That(error.ToString(), Does.Contain("Cannot create report"));
                Assert.That(output.ToString(), Is.Empty);
            });
        }
        finally
        {
            Console.SetError(originalError);
            Console.SetOut(originalOutput);
            File.Delete(parent);
        }
    }

    [Test]
    public async Task MissingArguments_ReportsUsage()
    {
        var error = Console.Error;
        using var report = new StringWriter();
        try
        {
            Console.SetError(report);
            Assert.That(await Program.Main([]), Is.EqualTo(2));
            Assert.That(report.ToString(), Does.Contain("Usage: WinMon.NetworkProbe"));
        }
        finally
        {
            Console.SetError(error);
        }
    }
}
