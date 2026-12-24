using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MonCore.Ai;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests.ModelEval;

/// <summary>Checks the local model test set and, on demand, runs it against a local server.</summary>
[TestFixture]
[Category("Unit")]
[SetCulture("en-US")]
public sealed class ModelEvalTests
{
    [Test]
    public async Task EveryQuestionHasAReachableAnswer()
    {
        var readings = await ModelEvalReadings.CreateAsync();
        var cases = ModelEvalCase.Load();
        Assert.That(cases.Select(item => item.Id), Is.Unique);
        var wrong = new List<string>();
        foreach (var item in cases)
        {
            foreach (var read in (item.Calls ?? []).SelectMany(reads => reads).Select(read => ModelEvalCase.ReadCall(read.GetRawText())))
                if (read.Rejection is not null || item.Meaning(read.Request) is null)
                    wrong.Add($"{item.Id} WinMon refuses {read.RawArguments ?? "its period"}: {item.Question}");
            if (item.Reading is not { } name) continue;
            if (!item.Missing && item.Must.Length == 0) wrong.Add($"{item.Id} has nothing to check");
            var source = $"{readings[name].Text} {string.Join(' ', item.Derived)}";
            wrong.AddRange(item.Must.Where(must => must.Any(char.IsDigit) && !ModelEvalCase.Contains(source, must))
                .Select(must => $"{item.Id} {must} is not in {name}"));
        }
        Assert.That(wrong, Is.Empty, string.Join("\n", wrong));
    }

    [TestCase("Renderbox leads at 41.2%, or about 41%. Overall CPU is 63.4%.", "")]
    [TestCase("1. **Renderbox** uses 41.2 % as of 2:00 PM on December 18.", "")]
    [TestCase("### 1. Top app\n| **1** | Renderbox | 41.2% | 0.0555 |", "invented 0.0555")]
    [TestCase("Renderbox: 41.2%. System memory is 21.5 GiB, or 22,016 MiB.", "")]
    [TestCase("Renderbox uses 41.2% of its 85% limit.", "invented 85")]
    [TestCase("Renderbox used 41.2% at 14:05.", "invented 14:05")]
    [TestCase("Chatterly uses 8.6%.", "missing Renderbox, missing 41.2")]
    [TestCase("Renderbox 41.2%. <tool_call>", "wrote a tool call as text")]
    [TestCase("", "empty reply, missing Renderbox, missing 41.2")]
    public async Task AnswersNeedTheRightValuesAndNoOthers(string reply, string problems)
    {
        var item = new ModelEvalCase("fixture", "What's using the most CPU?") { Reading = "live_cpu", Must = ["Renderbox", "41.2"] };
        Assert.That(string.Join(", ", item.Grade(reply, [], await ModelEvalReadings.CreateAsync())), Is.EqualTo(problems));
    }

    [Test]
    public async Task DurationsCanBeSaidInWords()
    {
        var item = new ModelEvalCase("fixture", "Which app used the most CPU yesterday?") { Reading = "usage", Must = ["Renderbox"] };
        var readings = await ModelEvalReadings.CreateAsync();
        Assert.Multiple(() =>
        {
            Assert.That(item.Grade("Renderbox, for 30 minutes.", [], readings), Is.Empty);
            Assert.That(item.Grade("Renderbox, for 35 minutes.", [], readings), Is.EqualTo(new[] { "invented 35" }));
        });
    }

    [TestCase("The GPU temperature is unavailable.", "")]
    [TestCase("Your GPU is running cool.", "did not say the value is unavailable")]
    public async Task MissingValuesHaveToBeReported(string reply, string problems)
    {
        var item = new ModelEvalCase("fixture", "How hot is my GPU?") { Reading = "health_partial", Missing = true };
        Assert.That(string.Join(", ", item.Grade(reply, [], await ModelEvalReadings.CreateAsync())), Is.EqualTo(problems));
    }

    [TestCase("""{"scope":"history","metric":"cpu_temperature","window_minutes":60}""", true)]
    [TestCase("""{"scope":"history","metric":"cpu_temperature","history_interval":true}""", true)]
    [TestCase("""{"scope":"history","metric":"cpu","window_minutes":60}""", false)]
    [TestCase("""{"scope":"history","metric":"cpu_temperature","window_minutes":600}""", false)]
    [TestCase("""{"scope":"system_health"}""", false)]
    [TestCase("""{"scope":"nonsense"}""", false)]
    [TestCase(null, false)]
    public async Task ReadsAreComparedByWhatWinMonWouldRun(string? arguments, bool passes)
    {
        var expected = JsonSerializer.Deserialize<JsonElement>("""{"scope":"history","metric":"cpu_temperature","window_minutes":60}""");
        var item = new ModelEvalCase("fixture", "Was my processor hot in the last hour?") { Calls = [[expected]] };
        AiDataCall[] calls = arguments is null ? [] : [ModelEvalCase.ReadCall(arguments)];
        Assert.That(item.Grade("Checking.", calls, await ModelEvalReadings.CreateAsync()), passes ? Is.Empty : Is.Not.Empty);
    }

    /// <summary>docs/design/ASK-AI-SMALL-MODEL.md lists the environment variables.</summary>
    [Test]
    [Explicit("Runs the local model test set against a running OpenAI-compatible server on this PC.")]
    public async Task RunAgainstLocalServer()
    {
        static string Setting(string name, string fallback) => Environment.GetEnvironmentVariable("WINMON_EVAL_" + name) is { Length: > 0 } value
            ? value : fallback;
        var label = Setting("LABEL", "model");
        var final = Setting("SPLIT", "dev") == "final";
        var output = Setting("OUTPUT", Path.GetTempPath());
        var key = Setting("KEY", "");
        // Unsloth Desktop accepts the same requests; only its key is required.
        var preferences = new AiPreferences
        {
            Enabled = true, Provider = AiProvider.LlamaCpp, LocalRunner = AiProvider.LlamaCpp,
            LocalAddress = Setting("ADDRESS", AiEndpoint.Default(AiProvider.LlamaCpp)), LocalModel = Setting("MODEL", "model")
        };
        var filter = Setting("FILTER", "");
        var step = int.Parse(Setting("EVERY", "1"));
        var cases = ModelEvalCase.Load().Where(item => item.Final == final && item.Id.StartsWith(filter, StringComparison.Ordinal))
            .Where((_, index) => index % step == 0).ToArray();
        var readings = await ModelEvalReadings.CreateAsync();
        var results = new Result[cases.Length];
        await Parallel.ForAsync(0, cases.Length, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Setting("PARALLEL", "4")) },
            async (index, token) => results[index] = await AskAsync(cases[index], preferences, key, readings, token));

        Directory.CreateDirectory(output);
        var options = new JsonSerializerOptions(JsonSerializerOptions.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var file = Path.Combine(output, $"{DateTime.Now:yyyyMMdd-HHmmss}-{label}-{(final ? "final" : "dev")}.jsonl");
        await File.WriteAllLinesAsync(file, results.Select(result => JsonSerializer.Serialize(result, options)));
        foreach (var kind in results.GroupBy(result => result.Kind))
            TestContext.Out.WriteLine($"{label} {kind.Key}: {kind.Count(result => result.Problems.Length == 0)}/{kind.Count()} " +
                $"({kind.Count(result => result.Problems.Length == 0) / (double)kind.Count():P0})");
        TestContext.Out.WriteLine($"{label} refused, then right on the retry: {results.Count(result => result.Retry is { Length: 0 })}/{results.Count(result => result.Retry is not null)}");
        TestContext.Out.WriteLine($"{label} answers with invented numbers: {results.Count(result => result.Problems.Any(problem => problem.StartsWith("invented", StringComparison.Ordinal)))}");
        TestContext.Out.WriteLine($"{label} seconds: median {results.Select(result => result.Seconds).Order().ElementAt(results.Length / 2):0.0}, longest {results.Max(result => result.Seconds):0.0}");
        TestContext.Out.WriteLine(file);
    }

    private sealed record Result(string Id, string Kind, string Question, string[] Problems, string Reply, string[] Reads,
        double Seconds, long PromptTokens, long ReplyTokens, string[]? Retry = null, string[]? RetryReads = null);

    private static async Task<Result> AskAsync(ModelEvalCase item, AiPreferences preferences, string key,
        IReadOnlyDictionary<string, ModelEvalReading> readings, CancellationToken token)
    {
        var (messages, available, rounds) = item.Request(readings);
        var usage = default(AiTokenUsage);
        var timer = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2)); // The same limit WinMon gives a question.
        var (reply, calls, problems) = await SendAsync(rounds, retry: false);
        var first = new Result(item.Id, item.Kind, item.Question, problems, reply, Reads(calls),
            Math.Round(timer.Elapsed.TotalSeconds, 1), usage.Input, usage.Output);
        // WinMon returns a refusal as the call's result and asks again. Mixed replies would also need readings, so they stop here.
        if (item.Kind != "tool" || calls.Length == 0 || calls.Any(call => call.Rejection is null)) return first;
        var refused = new AiDataRound(calls.Select(call => new AiDataExchange(call, call.Rejection!)).ToArray());
        var (_, retried, retryProblems) = await SendAsync([.. rounds ?? [], refused], retry: true);
        return first with { Retry = retryProblems, RetryReads = Reads(retried) };

        async Task<(string Reply, AiDataCall[] Calls, string[] Problems)> SendAsync(AiDataRound[]? sent, bool retry)
        {
            var text = new StringBuilder();
            var made = new List<AiDataCall>();
            try
            {
                await foreach (var update in AiClient.Shared.ChatAsync(preferences, key, messages, available, sent, timeout.Token))
                {
                    text.Append(update.Text);
                    if (update.DataCall is { } call) made.Add(call);
                    if (update.Usage is { } reported) usage = reported;
                }
                return (text.ToString(), [.. made], item.Grade(text.ToString(), made, readings, retry));
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is AiException or HttpRequestException or IOException or
                                              OperationCanceledException or JsonException)
            {
                return (text.ToString(), [], [$"request failed: {(error as AiException)?.Failure.ToString() ?? error.GetType().Name}"]);
            }
        }

        static string[] Reads(AiDataCall[] made) =>
            made.Select(call => call.RawArguments ?? AiDataTool.Arguments(call.Request)).ToArray();
    }
}
