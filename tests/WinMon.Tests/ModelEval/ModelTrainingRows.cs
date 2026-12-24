using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MonCore.Ai;
using WinMon.Ai;

namespace WinMon.Tests.ModelEval;

/// <summary>One training example: the request WinMon would send and the reply the model should learn.</summary>
internal sealed record ModelTrainingRow(string Kind, string Question, JsonObject Json);

/// <summary>Builds the training rows. Questions, names and values are separate from the test set in questions.json.</summary>
internal static class ModelTrainingRows
{
    private const string Tool = "read_winmon_data";
    private static readonly AiPreferences Local = new()
    {
        Enabled = true, Provider = AiProvider.LlamaCpp, LocalRunner = AiProvider.LlamaCpp, LocalModel = "model"
    };
    private static readonly (string Text, int Minutes)[] Windows =
    [
        ("in the last 30 minutes", 30), ("in the past 45 minutes", 45), ("in the last hour", 60), ("in the last 90 minutes", 90),
        ("in the past 2 hours", 120), ("in the last 4 hours", 240), ("in the past 6 hours", 360), ("in the last 12 hours", 720)
    ];
    // Extra wordings, so questions without a name or period are not outnumbered by those with one.
    private static readonly string[] Wrappers = ["{0}", "Quick one: {0}", "{0} Thanks", "Hi. {0}", "One more thing. {0}", "Please check this. {0}"];
    private static readonly string[] Days = ["today", "yesterday"];
    private static readonly string[] Services = ["Print Spooler", "Windows Search", "Windows Audio", "DHCP Client", "Task Scheduler", "Windows Defender Firewall"];
    private static readonly string[] Small = ["in the last 10 minutes", "in the past 20 minutes", "in the last hour", "in the past 2 hours"];

    // Questions that need a second read chosen from the first one, the first reading, and the second read. {0} is the app it names.
    // With a condition, the second read is only needed when the first reading matches it.
    private static readonly (string Questions, string First, string Second, string? Condition)[] Steps =
    [
        ("Name the app loading the processor most and tell me who signed it|Which app is top on CPU, and is its signature valid?", "live_cpu", """{"scope":"process_signature","application":"{0}"}""", null),
        ("Find what loads the processor most and list its open ports|Take the top CPU app and show which ports it uses", "live_cpu", """{"scope":"app_ports","application":"{0}"}""", null),
        ("Work out which app loads the processor most, then show its live details|Take the top CPU app and tell me how many threads it runs", "live_cpu", """{"scope":"process_details","application":"{0}"}""", null),
        ("Pick the top CPU app and measure it for {sec} seconds|See who leads on CPU, then observe that app for {sec} seconds", "live_cpu", """{"scope":"sample_performance","duration_seconds":{sec},"application":"{0}"}""", null),
        ("Pick the app with the most RAM and measure it for {sec} seconds", "live_memory", """{"scope":"sample_performance","duration_seconds":{sec},"application":"{0}"}""", null),
        ("Which software fails most, and is it open at the moment?|Name the least stable app and tell me if it is still open", "crashes", """{"scope":"process_details","application":"{0}"}""", null),
        ("Find the app holding the most RAM and tell me whether it has been crashing", "live_memory", """{"scope":"app_crashes","application":"{0}"}""", null),
        ("Find the app holding the most RAM and show its live details|Pick out the biggest RAM hog and show its open handles", "live_memory", """{"scope":"process_details","application":"{0}"}""", null),
        ("Which software fails most, and does it have a valid signature?", "crashes", """{"scope":"process_signature","application":"{0}"}""", null),
        ("Which software fails most, and what are its crash details?|Find the least stable app and show which module takes it down", "crashes", """{"scope":"app_crashes","application":"{0}"}""", null),
        ("What led the CPU at its peak in the last hour, and what else was that app up to?|Take the app behind the CPU peak in the last hour and show its own history", "cpu_history", """{"scope":"process_history","application":"{0}.exe"}""", null),
        ("Which app was behind the CPU peak in the last hour, and is its publisher known?", "cpu_history", """{"scope":"process_signature","application":"{0}.exe"}""", null),
        ("Is the processor overheating? If it is, name the app responsible|Is the processor too hot? Only if so, tell me which app is behind it", "health", """{"scope":"live_performance","metric":"cpu"}""", "^CPU temperature .*At or above"),
        ("Are the drives lagging? If one is, name the app using them most|Check drive response times, and only if one is too slow show the top disk apps", "health", """{"scope":"live_performance","metric":"io"}""", "^(Primary|Second) disk .*At or above"),
        ("Has the PC reset itself lately? If it has, list application failures too", "events", """{"scope":"app_crashes"}""", null)
    ];

    /// <summary>Written rows and the test that WinMon leaves their questions to the model share a seed.</summary>
    internal const int Seed = 20261223;

    internal static async Task<List<ModelTrainingRow>> CreateAsync(int seed = Seed, int answers = 720, int missing = 240, int reads = 520, int steps = 180, int general = 150, int retries = 100)
    {
        var random = new Random(seed);
        var rows = new List<ModelTrainingRow>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wrong = new List<string>();
        await AddAnswersAsync("answer", ModelTrainingAnswer.All.Where(item => !item.Missing).ToArray(), answers);
        await AddAnswersAsync("missing", ModelTrainingAnswer.All.Where(item => item.Missing).ToArray(), missing);
        AddReads("read", reads, retry: false);
        AddReads("retry", retries, retry: true);
        for (var index = 0; index < steps; index++) rows.Add(await StepAsync(index));
        var talk = Lines("training-general.txt").SelectMany(line => line.Questions.Select(question => (Question: question, line.Target))).ToArray();
        random.Shuffle(talk);
        foreach (var (question, target) in talk.Take(general))
            rows.Add(Row("general", question, ModelEvalCase.Offered, null, Reply(target.Replace("\\n", "\n"))));
        if (wrong.Count > 0) throw new InvalidOperationException(string.Join("\n", wrong));
        return rows;

        async Task AddAnswersAsync(string kind, ModelTrainingAnswer[] items, int count)
        {
            for (var index = 0; index < count; index++)
            {
                var item = items[index % items.Length];
                var pc = new ModelTrainingPc(new Random(random.Next())) { Size = random.Next(5, 60) * 10 };
                var reading = (await pc.ReadAsync(item.Reading)) with { AlwaysDirect = item.Direct || random.Next(2) == 0 };
                var facts = new ModelTrainingFacts(pc, reading.Text, random);
                var questions = item.Questions.Split('|');
                var question = questions[index / items.Length % questions.Length].Replace("{x}", facts.Absent).Replace("{gb}", $"{pc.Size}");
                for (var app = 0; app < pc.Apps.Length; app++) question = question.Replace($"{{{app}}}", pc.Apps[app]);
                if (random.Next(5) < 2) question = Wrappers[random.Next(Wrappers.Length)].Replace("{0}", question);
                var test = new ModelEvalCase(kind, question) { Reading = item.Reading, Missing = item.Missing, Derived = [24, facts.Crashes] }; // Crash and event windows are 24 hours, shown as dates.
                var readings = new Dictionary<string, ModelEvalReading> { [item.Reading] = reading };
                var answer = item.Answer(facts);
                if (test.Grade(answer, [], readings) is { Length: > 0 } problems)
                    wrong.Add($"{question}\n{answer}\n{string.Join(", ", problems)}\n{reading.Text}");
                var (messages, available, rounds) = test.Request(readings);
                if (rounds is not null)
                {
                    // The model learns this first call too, so WinMon has to accept it and offer the tool.
                    var call = Read(reading.Arguments, question, retry: false);
                    if (call.Rejection is not null || test.Meaning(call.Request) is null) wrong.Add($"WinMon refuses {reading.Arguments}: {question}");
                    (available, rounds) = (ModelEvalCase.Offered, [Round(reading, call)]);
                }
                rows.Add(Row(kind, messages[0].Content, available, rounds, Reply(answer)));
            }
        }

        void AddReads(string kind, int count, bool retry)
        {
            var lines = Lines("training-reads.txt").ToArray();
            for (int index = 0, added = 0; added < count; index++)
            {
                if (index > count * 20) throw new InvalidOperationException($"Too few different {kind} questions.");
                var line = lines[index % lines.Length];
                var pass = index / lines.Length;
                if (pass > 2 && line.Target.StartsWith("history", StringComparison.Ordinal)) continue;
                var wrapper = Wrappers[pass / line.Questions.Length % Wrappers.Length];
                var (question, values) = Fill(wrapper.Replace("{0}", line.Questions[pass % line.Questions.Length]), random);
                var calls = line.Target.Split(" ; ").Select(read => Arguments(values(read.Replace("{service}", "{service_}")))).ToArray();
                if (retry && calls.Length > 1 || !seen.Add(kind + question)) continue;
                var test = new ModelEvalCase(kind, question);
                foreach (var call in calls)
                    if (Read(call, question, retry) is var made && (made.Rejection is not null || test.Meaning(made.Request, retry) is null))
                        wrong.Add($"WinMon refuses {call}: {question}");
                AiDataRound[]? rounds = null;
                if (retry)
                {
                    var refused = Read(Spoil(calls[0], random), question, retry: false);
                    if (refused.Rejection is not { } reason) continue;
                    rounds = [new([new(refused, reason)])];
                }
                rows.Add(Row(kind, question, ModelEvalCase.Offered, rounds, Calls(calls, rounds is null ? 1 : 2)));
                added++;
            }
        }

        async Task<ModelTrainingRow> StepAsync(int index)
        {
            var step = Steps[index % Steps.Length];
            var wordings = step.Questions.Split('|');
            var question = Wrappers[random.Next(Wrappers.Length)].Replace("{0}", wordings[index / Steps.Length % wordings.Length]);
            var seconds = $"{random.Next(2, 13) * 5}";
            question = question.Replace("{sec}", seconds);
            var pc = new ModelTrainingPc(new Random(random.Next()));
            var reading = await pc.ReadAsync(step.First);
            var facts = new ModelTrainingFacts(pc, reading.Text, random);
            var app = step.First.StartsWith("live", StringComparison.Ordinal) ? facts.Row(0)[0] : pc.Apps[0];
            var call = Read(reading.Arguments, question, retry: false);
            var next = step.Second.Replace("{0}", app).Replace("{sec}", seconds);
            var test = new ModelEvalCase("step", question);
            if (call.Rejection is not null || test.Meaning(call.Request) is null ||
                Read(next, question, retry: true) is var second && (second.Rejection is not null || test.Meaning(second.Request, retry: true) is null))
                throw new InvalidOperationException($"WinMon refuses a read for {question}");
            var reply = step.Condition is null || Regex.IsMatch(reading.Text, step.Condition, RegexOptions.Multiline) ? Calls([next], 2)
                : Reply(step.Second.Contains("cpu", StringComparison.Ordinal)
                    ? $"No. The CPU is at {facts[@"^CPU temperature · (.+? °C)"]}, below the {facts[@"^CPU temperature .*reference of (.+)$"]} reference, so I did not look for an app."
                    : $"No. The primary disk responds in {facts[@"^Primary disk .*? response · (.+?) ·"]} and the second disk in {facts[@"^Second disk .*? response · (.+?) ·"]}, both below the {facts[@"^Primary disk .*?reference of (.+?) ·"]} reference, so I did not look for an app.");
            return Row("step", question, ModelEvalCase.Offered, [Round(reading, call)], reply);
        }
    }

    // WinMon replays an accepted call with every default filled in, which it would refuse if the model copied it.
    private static AiDataRound Round(ModelEvalReading reading, AiDataCall call) =>
        new([new(call with { RawArguments = reading.Arguments }, reading.Text)]);

    private static AiDataCall Read(string arguments, string question, bool retry) =>
        new AiDataTool(ModelEvalCase.Offered, null, retry ? null : question, explicitRanges: false).Read([new AiToolCall("call_1", Tool, arguments)])[0];

    /// <summary>A call with a mistake the stock models make: a period the scope refuses, or a made-up scope or field.</summary>
    private static string Spoil(string arguments, Random random)
    {
        var fields = JsonNode.Parse(arguments)!.AsObject();
        switch (random.Next(3))
        {
            case 0: fields["usage_period"] = random.GetItems(["today", "yesterday", "last_24_hours"], 1)[0]; break;
            case 1: fields["scope"] = $"{fields["scope"]}_{random.GetItems(["info", "details", "status"], 1)[0]}"; break;
            default: fields["window_minutes"] = 0; break;
        }
        return fields.ToJsonString();
    }

    private static ModelTrainingRow Row(string kind, string content, AiDataSources available, AiDataRound[]? rounds, JsonObject reply)
    {
        var body = JsonSerializer.SerializeToNode(AiDataTool.RequestBody(Local, [new("user", content)], available, rounds))!.AsObject();
        var messages = body["messages"]!.DeepClone().AsArray();
        messages.Add((JsonNode)reply);
        var row = new JsonObject { ["messages"] = messages };
        if (body["tools"] is { } tools) row["tools"] = tools.DeepClone();
        return new(kind, content, row);
    }

    private static JsonObject Reply(string text) => new() { ["role"] = "assistant", ["content"] = text };

    private static JsonObject Calls(string[] calls, int first) => new()
    {
        ["role"] = "assistant", ["content"] = "",
        ["tool_calls"] = new JsonArray(calls.Select((call, index) => (JsonNode)new JsonObject
        {
            ["id"] = $"call_{first + index}", ["type"] = "function", ["function"] = new JsonObject { ["name"] = Tool, ["arguments"] = call }
        }).ToArray())
    };

    private static string Arguments(string read)
    {
        var parts = read.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var fields = new JsonObject { ["scope"] = parts[0] };
        foreach (var part in parts[1..])
        {
            var (name, value) = (part[..part.IndexOf('=')], part[(part.IndexOf('=') + 1)..]);
            fields[name] = name == "application" ? value.Replace('_', ' ') : name == "history_interval" ? true : int.TryParse(value, out var number) ? number : value;
        }
        return fields.ToJsonString();
    }

    private static (string Text, Func<string, string> Values) Fill(string question, Random random)
    {
        var window = Windows[random.Next(Windows.Length)];
        var service = Services[random.Next(Services.Length)];
        (string Key, string Value)[] values =
        [
            ("{win}", window.Text), ("{min}", $"{window.Minutes}"), ("{day}", Days[random.Next(2)]), ("{small}", Small[random.Next(4)]),
            ("{app}", ModelTrainingPc.AppNames[random.Next(ModelTrainingPc.AppNames.Length)]), ("{pid}", $"{random.Next(300, 7000) * 4}"),
            ("{date}", $"2026-{random.Next(1, 12):00}-{random.Next(1, 29):00}"), ("{clock}", $"{random.Next(1, 13):00}:{random.Next(0, 12) * 5:00}"), ("{service}", service), ("{service_}", service.Replace(' ', '_')), ("{port}", $"{random.Next(1100, 49000)}"), ("{sec}", $"{random.Next(2, 13) * 5}"), ("{size}", $"{random.Next(2, 30) * 5}"), ("{size2}", $"{random.Next(3, 9) * 2}")
        ];
        string Apply(string text) => values.Aggregate(text, (current, value) => current.Replace(value.Key, value.Value));
        return (Apply(question), Apply);
    }

    private static IEnumerable<(string[] Questions, string Target)> Lines(string file) =>
        File.ReadLines(Path.Combine(AppContext.BaseDirectory, "ModelEval", file)).Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Split(" => ", 2)).Select(parts => (parts[0].Split('|'), parts[1]));
}
