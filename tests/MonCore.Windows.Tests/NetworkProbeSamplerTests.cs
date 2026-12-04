using MonCore.Monitoring;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class NetworkProbeSamplerTests
{
    [Test]
    public void CaptureIsOptInRateLimitedAndConsumesEachRotatedOutcomeOnce()
    {
        var clock = new ProbeClock();
        var sent = new List<string>();
        using var sampler = new NetworkProbeSampler(clock, (target, _) =>
        {
            sent.Add(target);
            return Task.FromResult(sent.Count == 1
                ? new NetworkProbeReading(target, NetworkProbeOutcome.Reply, 12)
                : new NetworkProbeReading(target, NetworkProbeOutcome.Timeout, null));
        });
        string[] targets = ["router.example", "192.0.2.10"];

        Assert.That(sampler.Capture([]), Is.Null);
        Assert.That(sent, Is.Empty);
        Assert.That(sampler.Capture(targets), Is.Null);
        Assert.That(sampler.Capture(targets),
            Is.EqualTo(new NetworkProbeReading(targets[0], NetworkProbeOutcome.Reply, 12)));
        clock.Advance(4);
        Assert.That(sampler.Capture(targets), Is.Null);
        Assert.That(sent, Has.Count.EqualTo(1));
        clock.Advance(1);
        Assert.That(sampler.Capture(targets), Is.Null);
        Assert.That(sampler.Capture(targets),
            Is.EqualTo(new NetworkProbeReading(targets[1], NetworkProbeOutcome.Timeout, null)));
        clock.Advance(5);
        sampler.Capture(targets);
        Assert.That(sent, Is.EqualTo(new[] { targets[0], targets[1], targets[0] }));
    }

    [Test]
    public void ChangingTargetsDiscardsPendingResultAndNeverOverlapsProbes()
    {
        var clock = new ProbeClock();
        var pending = new TaskCompletionSource<NetworkProbeReading>();
        var sent = new List<string>();
        using var sampler = new NetworkProbeSampler(clock, (target, _) =>
        {
            sent.Add(target);
            return sent.Count == 1
                ? pending.Task
                : Task.FromResult(new NetworkProbeReading(target, NetworkProbeOutcome.Unavailable, null));
        });
        string[] original = ["original.example"];
        string[] updated = ["updated.example"];
        sampler.Capture(original);
        clock.Advance(10);
        Assert.That(sampler.Capture(updated), Is.Null);
        Assert.That(sent, Is.EqualTo(original));
        pending.SetResult(new(original[0], NetworkProbeOutcome.Timeout, null));
        Assert.That(sampler.Capture(updated), Is.Null, "The previous target's pending observation must be discarded.");
        Assert.That(sent, Is.EqualTo(new[] { original[0], updated[0] }));
        Assert.That(sampler.Capture(updated),
            Is.EqualTo(new NetworkProbeReading(updated[0], NetworkProbeOutcome.Unavailable, null)));
        clock.Advance(10);
        Assert.That(sampler.Capture([]), Is.Null);
        Assert.That(sent, Has.Count.EqualTo(2));
    }

    [TestCase("router.local", true)]
    [TestCase("2001:db8::1", true)]
    [TestCase("192.0.2.1", true)]
    [TestCase("https://example.com/", false)]
    [TestCase("first.example second.example", false)]
    [TestCase("192.0.2.1:443", false)]
    [TestCase("example.com\n", false)]
    public void AcceptsOnlyIndividualHostnamesOrAddresses(string target, bool valid)
    {
        Assert.That(NetworkProbeReading.IsValidTarget(target), Is.EqualTo(valid));
    }

    private sealed class ProbeClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return _ticks;
        }

        internal void Advance(int seconds)
        {
            _ticks += seconds * TimestampFrequency;
        }
    }
}