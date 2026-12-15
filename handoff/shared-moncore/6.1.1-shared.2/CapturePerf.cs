using System.Diagnostics;
using System.Text.Json;
using MonCore.Monitoring;

const string target = "/usr/local/bin/worker";
var processes = Enumerable.Range(1, 850)
    .Select(pid => new ProcessUsage(pid, pid, "worker", 0.01, 1_000_000)
    {
        ImagePath = pid % 10 == 0 ? target : "/opt/alternate/worker",
        LifetimeDomain = ProcessLifetimeDomain.UnixMicroseconds
    }).ToArray();
var sample = new MonitorSample(DateTimeOffset.UnixEpoch, 20, processes, 0);
var rule = new CaptureRuleSetting(CaptureMetric.ApplicationCpu, true, 1, 1) { Target = target };
var validation = new CaptureRules([rule], TimeSpan.Zero, 8, ProcessIdentityPolicy.ExactPaths);
var fired = validation.Observe(sample);
if (fired.Count != 1 || Math.Abs(fired[0].PeakValue - 6.8) > 0.00001)
    throw new InvalidOperationException("Portable capture did not match the fixture's exact executable path.");

var evaluator = new CaptureRules([rule with { Threshold = 25_600 }], TimeSpan.Zero, 8,
    ProcessIdentityPolicy.ExactPaths);
for (var i = 0; i < 1000; i++) evaluator.Observe(sample);

var batches = new List<object>();
for (var batch = 0; batch < 7; batch++)
{
    const int observations = 4000;
    GC.Collect();
    var bytes = GC.GetAllocatedBytesForCurrentThread();
    var start = Stopwatch.GetTimestamp();
    for (var i = 0; i < observations; i++) evaluator.Observe(sample);
    var elapsed = Stopwatch.GetElapsedTime(start);
    batches.Add(new
    {
        microseconds = elapsed.TotalMicroseconds / observations,
        bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / observations
    });
}
Console.WriteLine(JsonSerializer.Serialize(batches));
