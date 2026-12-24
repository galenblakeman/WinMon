using System.Net.Http;
using System.Text.Json;
using MonCore.Ai;
using NUnit.Framework;
using WinMon.Ai;
using WinMon.Tests.ModelEval;

namespace WinMon.Tests;

public sealed partial class MainWindowWorkflowCharacterizationTests
{
    /// <summary>Keyword routing would answer some questions without the model's choice, so those cannot score its reads.</summary>
    [TestCase(false)]
    [TestCase(true)]
    [SetCulture("en-US")]
    public async Task ModelEvalToolQuestionsReachALocalModelExactlyAsWinMonSendsThem(bool training)
    {
        var readings = await ModelEvalReadings.CreateAsync();
        // Nothing may be awaited once the window is open, because no message loop runs here.
        var cases = training
            ? (await ModelTrainingRows.CreateAsync()).Where(row => row.Kind is not ("answer" or "missing")).DistinctBy(row => row.Question)
                .Select(row => new ModelEvalCase("training", row.Question)).ToArray()
            : ModelEvalCase.Load().Where(item => item.Calls is not null && item.Prior.Length == 0).ToArray();
        using var ui = new UpdateUi(_directory, diagnostic: true);
        var window = ui.Window;
        OpenApprovalPanel(window);
        var preferences = ChartProvider(AiProvider.LlamaCpp);
        window.Preferences = (window.Preferences with { Ai = preferences }).WithAiDataMode(AiDataMode.Review);
        var wrong = new List<string>();
        foreach (var item in cases)
        {
            window.AskAi.SelectAskAiChat(null);
            using var handler = new UsageReplyHandler(answer: "Hello.");
            using var http = new HttpClient(handler);
            try { TestDispatcher.Run(() => window.AskAi.AskAiAsync(item.Question, new AiClient(http, http), _ => null), TimeSpan.FromSeconds(2)); }
            catch (TimeoutException)
            {
                window.AskAi.SelectAskAiChat(null);
                TestDispatcher.Run(() => Task.Delay(200));
            }
            var (messages, available, rounds) = item.Request(readings);
            if (!handler.Payloads.SequenceEqual([JsonSerializer.Serialize(AiDataTool.RequestBody(preferences, messages, available, rounds))]))
                wrong.Add($"{item.Id} {item.Question}");
        }
        Assert.That(wrong, Is.Empty, "WinMon reads or answers these itself, or sends them differently:\n" + string.Join("\n", wrong));
    }
}
