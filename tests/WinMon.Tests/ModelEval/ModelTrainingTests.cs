using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace WinMon.Tests.ModelEval;

/// <summary>Checks the training rows and, on demand, writes them. Building a row already checks its calls and its numbers.</summary>
[TestFixture]
[Category("Unit")]
[SetCulture("en-US")]
public sealed class ModelTrainingTests
{
    [Test]
    public async Task TrainingQuestionsStayOutOfTheTestSet()
    {
        var tests = ModelEvalCase.Load().Select(item => (item.Question, Words: Words(item.Question))).ToArray();
        var rows = await ModelTrainingRows.CreateAsync();
        var close = rows.Select(row => row.Question.Split("\n\n")[0]).Distinct().SelectMany(question => tests
            .Where(test => Words(question) is var words && words.Intersect(test.Words).Count() >= 0.8 * words.Union(test.Words).Count())
            .Select(test => $"{question}  ~  {test.Question}")).ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(close, Is.Empty, string.Join("\n", close));
            Assert.That(rows.CountBy(row => row.Kind).ToDictionary(), Is.EquivalentTo(new Dictionary<string, int>
                { ["answer"] = 720, ["missing"] = 240, ["read"] = 400, ["step"] = 140, ["general"] = 150, ["retry"] = 100 }));
        });
    }

    /// <summary>A model once learned that a reading inside the question means the value is missing, because most such rows said so.</summary>
    [Test]
    public async Task MissingValuesDoNotFollowFromTheFormOfTheRow()
    {
        var rows = (await ModelTrainingRows.CreateAsync()).Where(row => row.Kind is "answer" or "missing").ToArray();
        foreach (var form in rows.GroupBy(row => row.Json["tools"] is null))
            Assert.That(form.Count(row => row.Kind == "missing") / (double)form.Count(), Is.InRange(0.1, 0.4), $"reading inside the question: {form.Key}");
    }

    /// <summary>docs/design/ASK-AI-SMALL-MODEL.md says how to use the files.</summary>
    [Test]
    [Explicit("Writes the local model training rows.")]
    public async Task WriteTrainingRows()
    {
        var folder = Directory.CreateDirectory(Environment.GetEnvironmentVariable("WINMON_TRAIN_OUTPUT") ?? Path.GetTempPath()).FullName;
        var rows = await ModelTrainingRows.CreateAsync();
        var main = rows.Where(row => row.Kind != "retry").ToArray();
        new Random(1).Shuffle(main);
        Write("winmon-train.jsonl", main);
        Write("winmon-train-50.jsonl", main.Take(50));
        // Unsloth trains every assistant turn, so these would also teach the refused call.
        Write("winmon-retries.jsonl", rows.Where(row => row.Kind == "retry"));

        void Write(string name, IEnumerable<ModelTrainingRow> some)
        {
            var options = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            var file = Path.Combine(folder, name);
            File.WriteAllLines(file, some.Select(row => row.Json.ToJsonString(options)));
            TestContext.Out.WriteLine($"{file}: {string.Join(", ", some.CountBy(row => row.Kind).Select(kind => $"{kind.Value} {kind.Key}"))}");
        }
    }

    private static HashSet<string> Words(string text) =>
        Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\d']+").Select(match => match.Value).ToHashSet();
}
