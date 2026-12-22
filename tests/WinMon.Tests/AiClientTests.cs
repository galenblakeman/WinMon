using System.Net;
using System.Net.Http;
using System.Text.Json;
using NUnit.Framework;
using WinMon.Ai;

namespace WinMon.Tests;

[TestFixture]
public sealed class AiClientTests
{
    [TestCase("http://127.0.0.1:11434/v1", "http://127.0.0.1:11434/v1/")]
    [TestCase("http://localhost:1234/v1/", "http://127.0.0.1:1234/v1/")]
    [TestCase("http://[::1]:1234/v1", "http://[::1]:1234/v1/")]
    [TestCase("http://localhost.example/v1", null)]
    [TestCase("http://localhost@192.168.1.10/v1", null)]
    [TestCase("http://localhost/v1?destination=outside", null)]
    [TestCase("http://192.168.1.10/v1", null)]
    [TestCase("https://localhost/v1", null)]
    public void LocalEndpointRequiresLoopback(string input, string? expected) =>
        Assert.That(AiEndpoint.Local(input)?.AbsoluteUri, Is.EqualTo(expected));

    [TestCase("127.0.0.1:11435", "http://127.0.0.1:11435/v1/", TestName = "OllamaDefault_UsesConfiguredLoopbackPort")]
    [TestCase("http://localhost:11435/", "http://127.0.0.1:11435/v1/", TestName = "OllamaDefault_NormalizesHttpAddress")]
    [TestCase("0.0.0.0:11435", "http://127.0.0.1:11435/v1/", TestName = "OllamaDefault_MapsWildcardToLoopback")]
    [TestCase("[::]:11435", "http://[::1]:11435/v1/", TestName = "OllamaDefault_MapsIpv6WildcardToLoopback")]
    [TestCase("localhost", AiEndpoint.Ollama, TestName = "OllamaDefault_BareHostUsesDefaultPort")]
    [TestCase("http://localhost", "http://127.0.0.1/v1/", TestName = "OllamaDefault_HttpUrlUsesHttpPort")]
    [TestCase(null, AiEndpoint.Ollama, TestName = "OllamaDefault_FallsBackWhenUnset")]
    [TestCase("localhost:bad", AiEndpoint.Ollama, TestName = "OllamaDefault_FallsBackForMalformedAddress")]
    [TestCase("192.0.2.10:11435", AiEndpoint.Ollama, TestName = "OllamaDefault_FallsBackForRemoteAddress")]
    [TestCase("::1", "http://[::1]:11434/v1/", TestName = "OllamaDefault_BracketsTheBareIpv6Address")]
    [TestCase(":11435", "http://127.0.0.1:11435/v1/", TestName = "OllamaDefault_UsesLoopbackForPortOnly")]
    public void OllamaDefaultResolvesOnlyLocalAddresses(string? host, string expected) =>
        Assert.That(AiEndpoint.OllamaDefault(host), Is.EqualTo(expected));

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReportsTheModelFromTheProviderWithoutSendingPriorDisplayMetadata(bool claude)
    {
        var sse = claude ? """
            data: {"type":"message_start","message":{"model":"resolved-model"}}
            data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Answer"}}
            data: {"type":"message_stop"}
            """ : """
            data: {"model":"resolved-model","choices":[{"delta":{"content":"Answer"}}]}
            data: {"model":"resolved-model","choices":[{"delta":{}}]}
            data: [DONE]
            """;
        using var handler = new Reply(sse);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var preferences = new AiPreferences
        {
            Provider = claude ? AiProvider.Claude : AiProvider.Ollama,
            LocalModel = "requested-model", ClaudeModel = "requested-model"
        };
        AiMessage[] messages =
        [
            new("user", "Previous question"),
            new("assistant", "Previous answer")
                { Origin = new("previous-model", "previous-provider"), Usage = new(123, 456, 1, 1) },
            new("user", "Question")
        ];
        var updates = new List<AiChatUpdate>();
        await foreach (var update in client.ChatAsync(preferences, "test-key", messages, AiDataSources.None, null,
                           CancellationToken.None))
            updates.Add(update);

        Assert.Multiple(() =>
        {
            Assert.That(updates.Where(update => update.Model is not null).Select(update => update.Model),
                Is.EqualTo(new[] { "resolved-model" }));
            Assert.That(string.Concat(updates.Select(update => update.Text)), Is.EqualTo("Answer"));
            Assert.That(handler.Body, Does.Contain("requested-model").And.Contain("Previous answer")
                .And.Not.Contain("previous-model").And.Not.Contain("previous-provider").And.Not.Contain("456"));
        });
    }

    [TestCase(AiProvider.OpenAi)]
    [TestCase(AiProvider.Ollama)]
    [TestCase(AiProvider.LmStudio)]
    [TestCase(AiProvider.Claude)]
    public async Task ReadsFinalUsageOncePerModelResponse(AiProvider provider)
    {
        var sse = provider == AiProvider.Claude ? """
            data: {"type":"message_start","message":{"usage":{"input_tokens":40,"cache_read_input_tokens":6,"cache_creation_input_tokens":4,"output_tokens":1}}}
            data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Answer"}}
            data: {"type":"message_delta","usage":{"output_tokens":4}}
            data: {"type":"message_delta","usage":{"output_tokens":8}}
            data: {"type":"message_stop"}
            """ : """
            data: {"choices":[{"delta":{"content":"Answer"}}],"usage":null}
            data: {"choices":[{"delta":{},"finish_reason":"stop"}],"usage":null}
            data: {"choices":[],"usage":{"prompt_tokens":50,"completion_tokens":8}}
            data: [DONE]
            """;
        using var handler = new Reply(sse);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var preferences = new AiPreferences
        {
            Provider = provider, LocalModel = "test", CloudModel = "test", ClaudeModel = "test"
        };
        var usage = new List<AiTokenUsage>();
        await foreach (var update in client.ChatAsync(preferences, "test-key", [new("user", "Question")],
                           AiDataSources.None, null, CancellationToken.None))
            if (update.Usage is { } reported) usage.Add(reported);

        Assert.That(usage, Is.EqualTo(new[] { new AiTokenUsage(50, 8, 1, 1) }));
        Assert.That(handler.Body, Does.Not.Contain("cache_control"), "A single request has nothing to reuse.");
        using var request = JsonDocument.Parse(handler.Body!);
        var hasStreamOptions = request.RootElement.TryGetProperty("stream_options", out var streamOptions);
        Assert.That(hasStreamOptions, Is.EqualTo(provider != AiProvider.Claude));
        if (hasStreamOptions) Assert.That(streamOptions.GetProperty("include_usage").GetBoolean(), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StreamsTextAndSendsTheKeyOnlyToCloud(bool cloud)
    {
        using var handler = new Reply(
            """
            data: {"choices":[{"delta":{"content":"Hello"}}]}

            data: {"choices":[{"delta":{"content":" there"}}]}

            data: [DONE]
            """);
        using var unused = new Reply("");
        using var selected = new HttpClient(handler);
        using var other = new HttpClient(unused);
        var client = cloud ? new AiClient(other, selected) : new AiClient(selected, other);
        var settings = new AiPreferences
        {
            Provider = cloud ? AiProvider.OpenAi : AiProvider.Ollama,
            LocalAddress = AiEndpoint.Ollama, LocalModel = "local-test", CloudModel = "cloud-test"
        };
        var replies = new List<string>();
        await foreach (var update in client.ChatAsync(settings, "fake-key", [new("user", "Question")], AiDataSources.None, null,
                           CancellationToken.None))
            if (update.Text is { } text) replies.Add(text);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new[] { "Hello", " there" }));
            Assert.That(unused.Uri, Is.Null);
            Assert.That(handler.Uri, Is.EqualTo(cloud ? "https://api.openai.com/v1/chat/completions" :
                "http://127.0.0.1:11434/v1/chat/completions"));
            Assert.That(handler.Authorization, Is.EqualTo(cloud ? "Bearer fake-key" : null));
            Assert.That(handler.Body, Does.Contain(cloud ? "cloud-test" : "local-test"));
            Assert.That(handler.Body, Does.Contain("Question").And.Not.Contain("fake-key"));
        });
    }

    [Test]
    public async Task ClaudeStreamsOnlyTextAndSendsItsKeyToAnthropic()
    {
        using var handler = new Reply(
            """
            event: ping
            data: {"type":"ping"}

            data: {"type":"content_block_start","content_block":{"type":"text","text":"Hello"}}

            data: {"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"not shown"}}

            data: {"type":"content_block_delta","delta":{"type":"text_delta","text":" there"}}

            data: {"type":"message_delta","delta":{"stop_reason":"end_turn"}}

            data: {"type":"message_stop"}
            """);
        using var unused = new Reply("");
        using var cloud = new HttpClient(handler);
        using var local = new HttpClient(unused);
        var replies = new List<string>();
        await foreach (var update in new AiClient(local, cloud).ChatAsync(
                           new AiPreferences { Provider = AiProvider.Claude, ClaudeModel = "claude-test", CloudModel = "openai-test" },
                           "claude-fake-key", [new("user", "Question")], AiDataSources.None, null,
                           CancellationToken.None))
            if (update.Text is { } reply) replies.Add(reply);

        Assert.Multiple(() =>
        {
            Assert.That(replies, Is.EqualTo(new[] { "Hello", " there" }));
            Assert.That(unused.Uri, Is.Null);
            Assert.That(handler.Uri, Is.EqualTo("https://api.anthropic.com/v1/messages"));
            Assert.That(handler.AnthropicKey, Is.EqualTo("claude-fake-key"));
            Assert.That(handler.AnthropicVersion, Is.EqualTo("2026-10-21"));
            Assert.That(handler.Authorization, Is.Null);
            Assert.That(handler.Body, Does.Contain("claude-test").And.Contain("max_tokens").And.Contain("Question")
                .And.Not.Contain("openai-test").And.Not.Contain("claude-fake-key"));
        });
    }

    [TestCase("""data: {"type":"error","error":{"type":"overloaded_error"}}""")]
    [TestCase("""data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Partial"}}""")]
    public void ClaudeRequiresAMessageStop(string stream)
    {
        using var http = new HttpClient(new Reply(stream));
        var client = new AiClient(http, http);
        Assert.That(async () =>
        {
            await foreach (var _ in client.ChatAsync(new AiPreferences { Provider = AiProvider.Claude, ClaudeModel = "test" },
                               "test-key", [new("user", "Question")], AiDataSources.None, null,
                               CancellationToken.None)) { }
        }, Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(AiFailure.Response));
    }

    [TestCase(AiProvider.Claude, "max_tokens", true)]
    [TestCase(AiProvider.Claude, "refusal", true)]
    [TestCase(AiProvider.Claude, "end_turn", false)]
    [TestCase(AiProvider.OpenAi, "length", true)]
    [TestCase(AiProvider.OpenAi, "stop", false)]
    public async Task ReportsRepliesTheProviderCutOff(AiProvider provider, string reason, bool cutOff)
    {
        using var http = new HttpClient(new Reply(provider == AiProvider.Claude
            ? $$$"""
               data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"Partial"}}
               data: {"type":"message_delta","delta":{"stop_reason":"{{{reason}}}"}}
               data: {"type":"message_stop"}
               """
            : $$$"""
               data: {"choices":[{"delta":{"content":"Partial"}}]}
               data: {"choices":[{"delta":{},"finish_reason":"{{{reason}}}"}]}
               data: [DONE]
               """));
        Assert.That(await IsCutOffAsync(http, provider), Is.EqualTo(cutOff));
    }

    [TestCase(AiProviderClient.ReplyLimit, false)]
    [TestCase(AiProviderClient.ReplyLimit + 1, true)]
    public async Task ReportsRepliesCutAtTheLocalLimit(int length, bool cutOff)
    {
        using var http = new HttpClient(new Reply($$$"""
            data: {"choices":[{"delta":{"content":"{{{new string('a', length)}}}"}}]}
            data: [DONE]
            """));
        Assert.That(await IsCutOffAsync(http, AiProvider.OpenAi), Is.EqualTo(cutOff));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RejectsAnOversizedEventBeforeParsing(bool terminated)
    {
        using var http = new HttpClient(new Reply("data: " + new string('x', AiProviderClient.MaximumEventBytes) +
                                                  (terminated ? "\r\n" : "")));
        Assert.That(async () => await IsCutOffAsync(http, AiProvider.OpenAi),
            Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(AiFailure.Response));
    }

    [Test]
    public void CountsIgnoredEventsAgainstTheWireBudget()
    {
        var comment = ":" + new string('x', AiProviderClient.MaximumEventBytes / 2) + "\n";
        using var http = new HttpClient(new Reply(string.Concat(Enumerable.Repeat(comment, 17)) + "data: [DONE]"));
        Assert.That(async () => await IsCutOffAsync(http, AiProvider.OpenAi),
            Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(AiFailure.Response));
    }

    [Test]
    public async Task ReadsUtf8AndCrLfAcrossBufferBoundaries()
    {
        var message = new string('x', 8190) + "雪";
        using var http = new HttpClient(new Reply("\uFEFFdata: {\"choices\":[{\"delta\":{\"content\":\"" +
            message + "\"}}]}\r\ndata: [DONE]\r\n"));
        var text = new List<string>();
        await foreach (var update in new AiClient(http, http).ChatAsync(
            new AiPreferences { Provider = AiProvider.OpenAi, CloudModel = "test" }, "test-key",
            [new("user", "Question")], AiDataSources.None, null, CancellationToken.None))
            if (update.Text is { } part) text.Add(part);
        Assert.That(string.Concat(text), Is.EqualTo(message));
    }

    private static async Task<bool> IsCutOffAsync(HttpClient http, AiProvider provider)
    {
        var cutOff = false;
        await foreach (var update in new AiClient(http, http).ChatAsync(
                           new AiPreferences { Provider = provider, ClaudeModel = "test", CloudModel = "test" }, "test-key",
                           [new("user", "Question")], AiDataSources.None, null, CancellationToken.None))
            cutOff |= update.CutOff;
        return cutOff;
    }

    [Test]
    public void InterruptedStreamIsAnError()
    {
        using var handler = new Reply("""data: {"choices":[{"delta":{"content":"Partial"}}]}""");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        Assert.That(async () =>
        {
            await foreach (var _ in client.ChatAsync(new AiPreferences { LocalModel = "test" }, null,
                               [new("user", "Question")], AiDataSources.None, null,
                               CancellationToken.None)) { }
        }, Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(AiFailure.Response));
        Assert.That(handler.Bodies, Has.Count.EqualTo(1));
    }

    [TestCase("data: [DONE]")]
    [TestCase("data: {broken")]
    public async Task OllamaRetriesUnusableStreamsAsNonStreamingText(string stream)
    {
        using var handler = new Reply(stream, """{"model":"resolved","choices":[{"message":{"content":"Measured answer"}}]}""");
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);
        var updates = new List<AiChatUpdate>();
        await foreach (var update in client.ChatAsync(new AiPreferences { Provider = AiProvider.Ollama, LocalModel = "test" },
                           null, [new("user", "Question with WinMon readings")], AiDataSources.None, null, CancellationToken.None))
            updates.Add(update);

        Assert.That(updates, Is.EqualTo(new[] { new AiChatUpdate("Measured answer", Model: "resolved") }));
        Assert.That(handler.Bodies, Has.Count.EqualTo(2));
        using var original = JsonDocument.Parse(handler.Bodies[0]);
        using var retry = JsonDocument.Parse(handler.Bodies[1]);
        Assert.That(original.RootElement.GetProperty("stream").GetBoolean(), Is.True);
        Assert.That(retry.RootElement.GetProperty("stream").GetBoolean(), Is.False);
        Assert.That(retry.RootElement.GetProperty("messages").GetRawText(),
            Is.EqualTo(original.RootElement.GetProperty("messages").GetRawText()));
    }

    [TestCase(AiProvider.Ollama, "http://127.0.0.1:11434/v1/models", null)]
    [TestCase(AiProvider.Claude, "https://api.anthropic.com/v1/models?limit=100", "claude-fake-key")]
    public async Task ConnectionTestUsesModelListingWithoutSendingChatContent(AiProvider provider, string endpoint,
        string? key)
    {
        using var handler = new Reply("""{"data":[{"id":"one"},{"id":"one"},{"id":"two"}]}""");
        using var http = new HttpClient(handler);
        var models = await new AiClient(http, http).ListModelsAsync(new AiPreferences { Provider = provider, LocalAddress = AiEndpoint.Ollama }, key,
            CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(models, Is.EqualTo(new[] { "one", "two" }));
            Assert.That(handler.Method, Is.EqualTo(HttpMethod.Get));
            Assert.That(handler.Uri, Is.EqualTo(endpoint));
            Assert.That(handler.AnthropicKey, Is.EqualTo(key));
            Assert.That(handler.Body, Is.Null);
        });
    }

    [TestCase(HttpStatusCode.Unauthorized, nameof(AiFailure.Authentication))]
    [TestCase(HttpStatusCode.Forbidden, nameof(AiFailure.Authentication))]
    [TestCase(HttpStatusCode.TooManyRequests, nameof(AiFailure.Limit))]
    [TestCase(HttpStatusCode.NotFound, nameof(AiFailure.Model))]
    [TestCase(HttpStatusCode.ServiceUnavailable, nameof(AiFailure.Response))]
    public void ConnectionTestClassifiesProviderFailuresWithoutReadingTheErrorBody(HttpStatusCode status, string failure)
    {
        using var handler = new Reply("provider returned a non-JSON message", status: status);
        using var http = new HttpClient(handler);
        var client = new AiClient(http, http);

        Assert.That(async () => await client.ListModelsAsync(
                new AiPreferences { Provider = AiProvider.Ollama }, null, CancellationToken.None),
            Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(Enum.Parse<AiFailure>(failure)));
    }

    [TestCase(AiProvider.Jan, null)]
    [TestCase(AiProvider.Jan, "jan-key")]
    [TestCase(AiProvider.UnslothDesktop, "unsloth-key")]
    [TestCase(AiProvider.LlamaCpp, "llama-key")]
    public async Task NewLocalRunnersUseLoopbackModelDiscoveryAndStreaming(AiProvider provider, string? key)
    {
        using var local = new Reply("""{"data":[{"id":"local-model"}]}""");
        using var localHttp = new HttpClient(local);
        using var cloud = new Reply("", status: HttpStatusCode.BadRequest);
        using var cloudHttp = new HttpClient(cloud);
        var preferences = new AiPreferences().SelectProvider(provider) with
        {
            LocalAddress = provider == AiProvider.UnslothDesktop ? "http://localhost:8888" : AiEndpoint.Default(provider),
            LocalModel = "local-model"
        };
        var endpoint = AiEndpoint.Local(preferences.LocalAddress, provider)!;

        var models = await new AiClient(localHttp, cloudHttp).ListModelsAsync(preferences, key, CancellationToken.None);
        Assert.That(models, Is.EqualTo(new[] { "local-model" }));
        Assert.That(local.Uri, Is.EqualTo(new Uri(endpoint, "models").AbsoluteUri));
        Assert.That(local.Authorization, Is.EqualTo(key is null ? null : $"Bearer {key}"));

        using var chat = new Reply("""
            data: {"choices":[{"delta":{"content":"Local reply"}}]}

            data: [DONE]
            """);
        using var chatHttp = new HttpClient(chat);
        var text = new List<string>();
        await foreach (var update in new AiClient(chatHttp, cloudHttp).ChatAsync(preferences, key,
                           [new AiMessage("user", "Hello")], AiDataSources.None, null,
                           CancellationToken.None))
            if (update.Text is { } part) text.Add(part);
        Assert.That(text, Is.EqualTo(new[] { "Local reply" }));
        Assert.That(chat.Uri, Is.EqualTo(new Uri(endpoint, "chat/completions").AbsoluteUri));
        Assert.That(chat.Authorization, Is.EqualTo(local.Authorization));
        Assert.That(cloud.Uri, Is.Null);
    }

    [Test]
    public async Task LocalServerThatRejectsToolsGetsThePlainQuestion()
    {
        using var local = new RejectsTools("""
            data: {"choices":[{"delta":{"content":"Plain reply"}}]}

            data: [DONE]
            """);
        using var localHttp = new HttpClient(local);
        using var cloudHttp = new HttpClient(new Reply(""));
        var preferences = new AiPreferences { LocalModel = "local-model" };

        var text = new List<string>();
        await foreach (var update in new AiClient(localHttp, cloudHttp).ChatAsync(preferences, null,
                           [new AiMessage("user", "Hello")], AiDataSources.LivePerformance, null, CancellationToken.None))
        {
            Assert.That(update.DataCall, Is.Null);
            if (update.Text is { } part) text.Add(part);
        }

        Assert.That(text, Is.EqualTo(new[] { "Plain reply" }));
        Assert.That(local.Bodies, Has.Count.EqualTo(3), "With usage, without usage, then without tools.");
        Assert.That(local.Bodies[1], Does.Not.Contain("stream_options"));
        Assert.That(local.Bodies[2], Does.Not.Contain("\"tools\"").And.Not.Contain("\"role\":\"system\""));
    }

    [Test]
    public void UnslothRequiresAKeyBeforeMakingARequest()
    {
        using var handler = new Reply("");
        using var http = new HttpClient(handler);
        var preferences = new AiPreferences().SelectProvider(AiProvider.UnslothDesktop) with
        {
            LocalAddress = "http://localhost:8888"
        };
        Assert.That(async () => await new AiClient(http, http).ListModelsAsync(preferences, null, CancellationToken.None),
            Throws.TypeOf<AiException>().With.Property("Failure").EqualTo(AiFailure.Authentication));
        Assert.That(handler.Uri, Is.Null);
    }

    [TestCase(AiProvider.OpenAi)]
    [TestCase(AiProvider.Claude)]
    [Category("Integration")]
    public void MissingSavedCredentialIsTreatedAsAbsent(AiProvider provider)
    {
        var preferences = new AiPreferences
        {
            Provider = provider, CredentialId = Guid.NewGuid(), ClaudeCredentialId = Guid.NewGuid()
        };

        Assert.That(AiCredentials.Read(preferences), Is.Null);
        Assert.That(AiCredentials.HasSavedKey(preferences), Is.False);
    }

    private sealed class RejectsTools(string content) : HttpMessageHandler
    {
        internal List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            return body.Contains("\"tools\"", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.BadRequest)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) };
        }
    }

    private sealed class Reply(string content, string? retryContent = null, HttpStatusCode status = HttpStatusCode.OK)
        : HttpMessageHandler
    {
        internal List<string> Bodies { get; } = [];
        internal string? Uri { get; private set; }
        internal string? Authorization { get; private set; }
        internal string? AnthropicKey { get; private set; }
        internal string? AnthropicVersion { get; private set; }
        internal HttpMethod? Method { get; private set; }
        internal string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri = request.RequestUri?.AbsoluteUri;
            Authorization = request.Headers.Authorization?.ToString();
            AnthropicKey = request.Headers.TryGetValues("x-api-key", out var keys) ? keys.Single() : null;
            AnthropicVersion = request.Headers.TryGetValues("anthropic-version", out var versions) ? versions.Single() : null;
            Method = request.Method;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            if (Body is not null) Bodies.Add(Body);
            return new HttpResponseMessage(status)
                { Content = new StringContent(Bodies.Count > 1 ? retryContent ?? content : content) };
        }
    }
}
