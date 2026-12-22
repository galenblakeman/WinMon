using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonCore.Ai;
using WinMon;
using WinMon.Ai;
using WinMon.Controls;
using WinMon.Preferences;

// --ask-ai-memory: memory retained by Ask AI as a chat grows, through the real panel and request path.
// Replies come from a scripted local provider. It runs before the synthetic scenarios, because stopping the sampler
// cancels Ask AI requests, so readings questions collect live readings.
internal static partial class Program
{
    private static readonly string[] AskAiMemoryPrompts =
    [
        "How is my CPU right now?",
        "Which apps use the most memory?",
        "What’s the difference between physical and committed memory?",
        "Is anything slowing my PC down?"
    ];

    private static void MeasureAskAiMemory(MainWindow window, string output)
    {
        // Outside Application.Run nothing installs the dispatcher context, and Ask AI must resume on this thread.
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        using var http = new HttpClient(new ScriptedAskAiReply());
        var client = new AiClient(http, http);
        window.Preferences = (window.Preferences with
        {
            Ai = new AiPreferences { Enabled = true, LocalModel = "benchmark" }
        }).WithAiDataMode(AiDataMode.AutoApprove);
        var points = new List<object>();
        var turns = 0;
        var chatTurns = 0;
        var cpuPerTurn = 0.0;
        var uiPerTurn = 0.0;
        var thread = GetCurrentThread();
        var cyclesPerMs = CyclesPerMillisecond(thread);
        void Mark(string name)
        {
            for (var i = 0; i < 3; i++)
            {
                Flush();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            using var process = Process.GetCurrentProcess();
            var lines = (window.AskAiContent.Content as AskAiPanel)?.Transcript.Items.Count ?? 0;
            // A cancelled request still routes the question but adds no reply, which would understate the chat.
            if (lines != 2 * chatTurns)
                throw new InvalidOperationException($"Expected {2 * chatTurns} transcript lines, found {lines}.");
            var managed = GC.GetTotalMemory(false);
            points.Add(new
            {
                Name = name, Turns = turns, TranscriptLines = lines, ManagedBytes = managed,
                process.PrivateMemorySize64, process.WorkingSet64, CpuMillisecondsPerTurn = cpuPerTurn,
                UiThreadMillisecondsPerTurn = uiPerTurn
            });
            Console.WriteLine($"{name,-9} turns {turns,3} lines {lines,4} managed {managed / 1048576.0,6:F1} MiB  " +
                              $"private {process.PrivateMemorySize64 / 1048576.0,6:F1} MiB  CPU/turn {cpuPerTurn,6:F1} ms  " +
                              $"UI/turn {uiPerTurn,6:F1} ms");
        }

        void Ask(int count)
        {
            var cpu = Process.GetCurrentProcess().TotalProcessorTime;
            QueryThreadCycleTime(thread, out var cyclesBefore);
            for (var i = 0; i < count; i++, turns++, chatTurns++)
            {
                var task = window.AskAi.AskAiAsync(AskAiMemoryPrompts[turns % AskAiMemoryPrompts.Length], client);
                while (!task.IsCompleted)
                {
                    Flush();
                    Thread.Sleep(1);
                }

                task.GetAwaiter().GetResult();
            }

            QueryThreadCycleTime(thread, out var cyclesAfter);
            cpuPerTurn = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds / count;
            uiPerTurn = (cyclesAfter - cyclesBefore) / cyclesPerMs / count;
        }

        // Let live sampling fill some history, which readings questions draw on.
        var warmup = Stopwatch.StartNew();
        while (warmup.Elapsed < TimeSpan.FromSeconds(10))
        {
            Flush();
            Thread.Sleep(10);
        }

        Mark("closed");
        window.AskAiButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Mark("open");
        foreach (var count in new[] { 1, 9, 10, 20, 20 })
        {
            Ask(count);
            Mark("chat");
        }

        var panel = (AskAiPanel)window.AskAiContent.Content;
        panel.NewChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        chatTurns = 0;
        cpuPerTurn = uiPerTurn = 0;
        Mark("new chat");
        Ask(20);
        Mark("chat");
        panel.CloseChat.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Mark("closed");
        File.WriteAllText(output, JsonSerializer.Serialize(new { Points = points },
            new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// A local provider that streams one realistic, roughly 1,500-character Markdown reply, one event every 20 ms,
    /// so each turn goes through the panel's 100 ms streaming refreshes.
    /// </summary>
    private sealed class ScriptedAskAiReply : HttpMessageHandler
    {
        private static readonly string Body = BuildBody();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new PacedEvents(Body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)))
        });

        private sealed class PacedEvents(string[] events) : Stream
        {
            private int _next;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            {
                if (_next == events.Length) return 0;
                if (_next > 0) await Task.Delay(20, token);
                var bytes = Encoding.UTF8.GetBytes(events[_next++] + "\n\n");
                if (bytes.Length > buffer.Length) throw new InvalidOperationException("The read buffer is too small.");
                bytes.CopyTo(buffer);
                return bytes.Length;
            }

            public override int Read(byte[] buffer, int offset, int count) =>
                ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        private static string BuildBody()
        {
            var text = new StringBuilder();
            text.Append("**Short answer:** nothing looks wrong right now.\n\n");
            for (var i = 1; i <= 12; i++)
                text.Append($"- **Point {i}:** `app{i}.exe` used {i * 3}% CPU and {i * 41} MB of memory over the last minute.\n");
            text.Append("\nWatch the trend in History if it keeps climbing.");
            var reply = text.ToString();
            var chunks = new StringBuilder("data: {\"model\":\"benchmark\",\"choices\":[]}\n\n");
            for (var start = 0; start < reply.Length; start += 40)
            {
                var piece = JsonSerializer.Serialize(reply.Substring(start, Math.Min(40, reply.Length - start)));
                chunks.Append($"data: {{\"choices\":[{{\"delta\":{{\"content\":{piece}}}}}]}}\n\n");
            }

            chunks.Append("data: {\"choices\":[],\"usage\":{\"prompt_tokens\":1940,\"completion_tokens\":378}}\n\n");
            chunks.Append("data: [DONE]\n\n");
            return chunks.ToString();
        }
    }
}
