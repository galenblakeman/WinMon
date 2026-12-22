using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace MonCore.Ai;

public enum AiFailure { Configuration, Authentication, Model, Limit, Response }
public sealed class AiException(AiFailure failure) : Exception
{
    public AiFailure Failure { get; } = failure;
}

public sealed record AiReplyOrigin(string Model, string Provider);

/// <summary>Part of a streamed reply. Tool calls arrive together, after the text, once the reply has finished.</summary>
public readonly record struct AiStreamUpdate(string? Text = null, AiToolCall[]? ToolCalls = null, string? Model = null,
    AiTokenUsage? Usage = null, bool CutOff = false);

/// <summary>Talks to Ollama, LM Studio, Jan, Unsloth Desktop, llama.cpp, OpenAI and Claude with bounded streaming.</summary>
public sealed class AiProviderClient(HttpClient local, HttpClient cloud)
{
    public const int PromptLimit = 4_000;
    public const int ReplyLimit = 16_000;
    public const int MaximumStreamBytes = 2 * 1024 * 1024;
    public const int MaximumEventBytes = 256 * 1024;
    private const string ClaudeApiVersion = "2026-10-21";
    public static AiProviderClient Shared { get; } = new(
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
            { MaxResponseContentBufferSize = 2 * 1024 * 1024 },
        new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { MaxResponseContentBufferSize = 2 * 1024 * 1024 });

    public async Task<string[]> ListModelsAsync(AiPreferences preferences, string? key, CancellationToken token)
    {
        var path = preferences.Provider == AiProvider.Claude ? "models?limit=100" : "models";
        using var request = Request(preferences, key, HttpMethod.Get, path);
        using var response = await Client(preferences).SendAsync(request, token).ConfigureAwait(false);
        CheckStatus(response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            throw new AiException(AiFailure.Response);

        return data.EnumerateArray()
            .Select(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var id) &&
                            id.ValueKind == JsonValueKind.String ? AiPreferences.CleanModel(id.GetString()) : "")
            .Where(id => id.Length != 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Take(512).ToArray();
    }

    public IAsyncEnumerable<AiStreamUpdate> ChatAsync(AiPreferences preferences, string? key, AiChatRequest chat,
        CancellationToken token) =>
        preferences.Provider == AiProvider.Ollama && chat.Tools.Count == 0 && chat.Rounds.Count == 0
            ? ReadOllamaTextAsync(preferences, chat, token)
            : ReadChatStreamAsync(preferences, key, chat, token);

    private async IAsyncEnumerable<AiStreamUpdate> ReadOllamaTextAsync(AiPreferences preferences, AiChatRequest chat,
        [EnumeratorCancellation] CancellationToken token)
    {
        var hasText = false;
        var hasUsage = false;
        await using (var stream = ReadChatStreamAsync(preferences, null, chat, token).GetAsyncEnumerator(token))
        {
            while (true)
            {
                try
                {
                    if (!await stream.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (Exception error) when (!hasText && error is (AiException { Failure: AiFailure.Response } or JsonException))
                {
                    break;
                }

                var update = stream.Current;
                hasText |= !string.IsNullOrWhiteSpace(update.Text);
                hasUsage |= update.Usage.HasValue;
                yield return update;
            }
        }

        if (hasText) yield break;
        token.ThrowIfCancellationRequested();
        using var request = Request(preferences, null, HttpMethod.Post, "chat/completions");
        request.Content = JsonContent.Create(chat.Body(preferences, stream: false));
        using var response = await local.SendAsync(request, token).ConfigureAwait(false);
        CheckStatus(response.StatusCode);
        using var completion = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
        var root = completion.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _) ||
            !root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0 || choices[0].ValueKind != JsonValueKind.Object ||
            !choices[0].TryGetProperty("message", out var message) || ReadString(message, "content") is not { } text ||
            string.IsNullOrWhiteSpace(text))
            throw new AiException(AiFailure.Response);

        var model = AiPreferences.CleanModel(ReadString(root, "model"));
        var usage = CompletionUsage(root);
        yield return new AiStreamUpdate(text.Length <= ReplyLimit ? text : text[..ReplyLimit],
            Model: model.Length > 0 ? model : null,
            Usage: hasUsage ? usage : usage.ReportedRequests > 0 ? AiTokenUsage.Unavailable + usage : null,
            CutOff: text.Length > ReplyLimit || IsCutOff(ReadString(choices[0], "finish_reason")));
    }

    private async IAsyncEnumerable<AiStreamUpdate> ReadChatStreamAsync(AiPreferences preferences, string? key,
        AiChatRequest chat, [EnumeratorCancellation] CancellationToken token)
    {
        if (preferences.Model.Length == 0) throw new AiException(AiFailure.Model);
        var isClaude = preferences.Provider == AiProvider.Claude;
        using var response = await OpenStreamAsync().ConfigureAwait(false);
        CheckStatus(response.StatusCode);
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var reader = new SseReader(stream);
        var tool = chat.Tools.Count > 0 && !chat.ForbidToolCalls ? new AiToolCallReader(chat.MaxToolCalls) : null;

        await foreach (var update in ReadStreamUpdatesAsync(reader, isClaude, tool, token).ConfigureAwait(false))
            yield return update;

        async Task<HttpResponseMessage> OpenStreamAsync()
        {
            var initial = await SendChatAsync(includeUsage: true).ConfigureAwait(false);
            // Older local servers can reject stream_options. Only retry a rejected request.
            if (!preferences.IsCloud && initial.StatusCode == HttpStatusCode.BadRequest)
            {
                initial.Dispose();
                initial = await SendChatAsync(includeUsage: false).ConfigureAwait(false);
            }
            // Some local model templates reject any tools. Keep ordinary text chat available for them.
            if (chat.WithoutTools is not { } fallback || preferences.IsCloud || initial.StatusCode != HttpStatusCode.BadRequest)
                return initial;
            initial.Dispose();
            chat = fallback;
            return await SendChatAsync(includeUsage: false).ConfigureAwait(false);
        }

        async Task<HttpResponseMessage> SendChatAsync(bool includeUsage)
        {
            using var request = Request(preferences, key, HttpMethod.Post, isClaude ? "messages" : "chat/completions");
            request.Content = JsonContent.Create(chat.Body(preferences, includeUsage: includeUsage));
            return await Client(preferences).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<AiStreamUpdate> ReadStreamUpdatesAsync(SseReader reader, bool isClaude,
        AiToolCallReader? tool, [EnumeratorCancellation] CancellationToken token)
    {
        var remaining = ReplyLimit;
        var finished = false;
        var usage = AiTokenUsage.Unavailable;
        long? claudeInput = null;
        long? claudeOutput = null;
        string? reportedModel = null;
        string? stopReason = null;
        while (await reader.ReadDataAsync(token).ConfigureAwait(false) is { } payload)
        {
            if (!isClaude && payload == "[DONE]")
            {
                finished = true;
                break;
            }
            using var chunk = ReadStreamDocument(payload);
            var root = chunk.RootElement;
            if (isClaude)
                ObserveClaudeUsage(root, ref claudeInput, ref claudeOutput);
            else if (CompletionUsage(root) is { ReportedRequests: > 0 } reported)
                usage = reported;
            var model = StreamModel(root, isClaude);
            if (model.Length > 0 && model != reportedModel)
            {
                reportedModel = model;
                yield return new AiStreamUpdate(Model: model);
            }
            var text = isClaude ? ClaudeText(root, tool, ref finished, ref stopReason)
                : CompletionText(root, tool, ref finished, ref stopReason);
            if (isClaude && finished) break;
            if (text is not { Length: > 0 }) continue;
            if (text.Length > remaining)
            {
                yield return new AiStreamUpdate(text[..remaining], CutOff: true);
                if (usage.ReportedRequests > 0) yield return new AiStreamUpdate(Usage: usage);
                yield break;
            }
            yield return new AiStreamUpdate(text);
            remaining -= text.Length;
        }

        if (!finished) throw new AiException(AiFailure.Response);
        if (isClaude && claudeInput is { } input && claudeOutput is { } output)
            usage = new(input, output, 1, 1);
        if (usage.ReportedRequests > 0) yield return new AiStreamUpdate(Usage: usage);
        if (IsCutOff(stopReason)) yield return new AiStreamUpdate(CutOff: true);
        if (tool?.Complete() is { Length: > 0 } calls) yield return new AiStreamUpdate(ToolCalls: calls);
    }

    private static bool IsCutOff(string? stopReason) => stopReason is
        "length" or "content_filter" or "max_tokens" or "model_context_window_exceeded" or "refusal";

    private static AiTokenUsage CompletionUsage(JsonElement root) =>
        root.TryGetProperty("usage", out var usage) &&
        TokenCount(usage, "prompt_tokens") is { } input && TokenCount(usage, "completion_tokens") is { } output
            ? new(input, output, 1, 1) : AiTokenUsage.Unavailable;

    private static void ObserveClaudeUsage(JsonElement root, ref long? input, ref long? output)
    {
        var eventType = ReadString(root, "type");
        if (eventType == "message_start" && root.TryGetProperty("message", out var message))
            root = message;
        else if (eventType != "message_delta")
            return;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("usage", out var usage)) return;

        if (TokenCount(usage, "input_tokens") is { } fresh)
            input = fresh + (long)(TokenCount(usage, "cache_read_input_tokens") ?? 0) +
                    (TokenCount(usage, "cache_creation_input_tokens") ?? 0);
        // The output count at message_start is provisional. Deltas report cumulative output.
        if (eventType == "message_delta" && TokenCount(usage, "output_tokens") is { } generated)
            output = generated;
    }

    private static int? TokenCount(JsonElement usage, string field) =>
        usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(field, out var count) &&
        count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out var value) && value >= 0 ? value : null;

    // Bound both the wire response and individual lines, including ignored comments and unterminated lines.
    private sealed class SseReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[8192];
        private readonly ArrayBufferWriter<byte> _line = new();
        private int _position, _length, _received;
        private bool _first = true, _skipLf;

        internal async ValueTask<string?> ReadDataAsync(CancellationToken token)
        {
            while (await ReadLineAsync(token).ConfigureAwait(false))
            {
                var line = _line.WrittenSpan;
                if (_first && line.StartsWith("\uFEFF"u8)) line = line[3..];
                _first = false;
                if (line.StartsWith("data:"u8))
                    return Encoding.UTF8.GetString(line[5..]).Trim();
            }
            return null;
        }

        private async ValueTask<bool> ReadLineAsync(CancellationToken token)
        {
            _line.Clear();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_position == _length)
                {
                    _length = await stream.ReadAsync(_buffer, token).ConfigureAwait(false);
                    _position = 0;
                    if (_length == 0) return _line.WrittenCount > 0;
                    _received += _length;
                    if (_received > MaximumStreamBytes) throw new AiException(AiFailure.Response);
                }
                if (_skipLf)
                {
                    _skipLf = false;
                    if (_buffer[_position] == (byte)'\n' && ++_position == _length) continue;
                }
                var remaining = _buffer.AsSpan(_position, _length - _position);
                var separator = remaining.IndexOfAny((byte)'\r', (byte)'\n');
                var count = separator < 0 ? remaining.Length : separator;
                if (count > MaximumEventBytes - _line.WrittenCount) throw new AiException(AiFailure.Response);
                _line.Write(remaining[..count]);
                _position += count;
                if (separator < 0) continue;
                _skipLf = _buffer[_position++] == (byte)'\r';
                return true;
            }
        }
    }

    private static JsonDocument ReadStreamDocument(string payload)
    {
        var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("error", out _))
            return document;
        document.Dispose();
        throw new AiException(AiFailure.Response);
    }

    private static string StreamModel(JsonElement root, bool isClaude) =>
        AiPreferences.CleanModel(isClaude && ReadString(root, "type") == "message_start" &&
                                 root.TryGetProperty("message", out var message)
            ? ReadString(message, "model") : ReadString(root, "model"));

    private static string? CompletionText(JsonElement root, AiToolCallReader? tool, ref bool finished, ref string? stopReason)
    {
        if (!root.TryGetProperty("choices", out var choices) ||
            choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return null;
        var choice = choices[0];
        stopReason = ReadString(choice, "finish_reason") ?? stopReason;
        finished |= stopReason is not null;
        if (!choice.TryGetProperty("delta", out var delta)) return null;
        tool?.ObserveCompletion(delta);
        return ReadString(delta, "content");
    }

    private static string? ClaudeText(JsonElement root, AiToolCallReader? tool, ref bool finished, ref string? stopReason)
    {
        var eventType = ReadString(root, "type");
        tool?.ObserveClaude(root, eventType);
        finished = eventType == "message_stop";
        if (eventType == "message_delta" && root.TryGetProperty("delta", out var ending))
            stopReason = ReadString(ending, "stop_reason") ?? stopReason;
        if (eventType == "content_block_delta" && root.TryGetProperty("delta", out var delta) &&
            ReadString(delta, "type") == "text_delta")
            return ReadString(delta, "text");
        if (eventType == "content_block_start" && root.TryGetProperty("content_block", out var block) &&
            ReadString(block, "type") == "text")
            return ReadString(block, "text");
        return null;
    }

    public static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private HttpClient Client(AiPreferences preferences) => preferences.IsCloud ? cloud : local;

    private static HttpRequestMessage Request(AiPreferences preferences, string? key, HttpMethod method, string path)
    {
        var endpoint = preferences.Provider switch
        {
            AiProvider.OpenAi => AiEndpoint.OpenAi,
            AiProvider.Claude => AiEndpoint.Claude,
            _ => AiEndpoint.Local(preferences.LocalAddress, preferences.Provider)
        };
        if (endpoint is null) throw new AiException(AiFailure.Configuration);
        if (preferences.RequiresKey && string.IsNullOrWhiteSpace(key)) throw new AiException(AiFailure.Authentication);
        var request = new HttpRequestMessage(method, new Uri(endpoint, path));
        if (preferences.Provider == AiProvider.Claude)
        {
            request.Headers.Add("anthropic-version", ClaudeApiVersion);
            request.Headers.Add("x-api-key", key);
        }
        else if (preferences.SupportsKey && !string.IsNullOrWhiteSpace(key))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        return request;
    }

    private static void CheckStatus(HttpStatusCode status)
    {
        if ((int)status is >= 200 and < 300) return;
        throw new AiException(status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiFailure.Authentication,
            HttpStatusCode.TooManyRequests => AiFailure.Limit,
            HttpStatusCode.NotFound => AiFailure.Model,
            _ => AiFailure.Response
        });
    }
}
