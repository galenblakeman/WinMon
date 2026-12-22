using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MonCore.Ai;

/// <summary>Collects tool calls streamed in OpenAI-compatible deltas or Claude content blocks, within fixed bounds.</summary>
public sealed class AiToolCallReader(int maxCalls)
{
    private const int MaximumCallText = 1024;
    private readonly SortedDictionary<int, PendingCall> _pending = new();
    private readonly SortedDictionary<int, JsonObject> _claudeBlocks = new();

    public void ObserveCompletion(JsonElement delta)
    {
        if (delta.ValueKind != JsonValueKind.Object || !delta.TryGetProperty("tool_calls", out var calls) ||
            calls.ValueKind != JsonValueKind.Array) return;
        foreach (var call in calls.EnumerateArray())
        {
            var index = Index(call);
            var pending = AiProviderClient.ReadString(call, "id") is { } id ? Start(id, index) : Find(index);
            if (!call.TryGetProperty("function", out var function)) continue;
            Append(pending.Name, AiProviderClient.ReadString(function, "name"));
            Append(pending.Arguments, AiProviderClient.ReadString(function, "arguments"));
        }
    }

    public void ObserveClaude(JsonElement root, string? type)
    {
        RecordClaudeBlock(root, type);
        if (type == "content_block_start" && root.TryGetProperty("content_block", out var block) &&
            AiProviderClient.ReadString(block, "type") == "tool_use")
        {
            var pending = Start(AiProviderClient.ReadString(block, "id"), Index(root));
            Append(pending.Name, AiProviderClient.ReadString(block, "name"));
            if (block.TryGetProperty("input", out var input))
            {
                if (input.ValueKind != JsonValueKind.Object) throw new AiException(AiFailure.Response);
                if (input.EnumerateObject().Any()) Append(pending.Arguments, input.GetRawText());
            }
        }

        if (type == "content_block_delta" && root.TryGetProperty("delta", out var delta) &&
            AiProviderClient.ReadString(delta, "type") == "input_json_delta")
        {
            Append(Find(Index(root)).Arguments, AiProviderClient.ReadString(delta, "partial_json"));
        }
    }

    private void RecordClaudeBlock(JsonElement root, string? type)
    {
        if (type == "content_block_start" && root.TryGetProperty("content_block", out var block) &&
            block.ValueKind == JsonValueKind.Object)
        {
            _claudeBlocks[Index(root)] = JsonObject.Create(block.Clone())!;
            return;
        }
        if (type != "content_block_delta" || !root.TryGetProperty("delta", out var delta)) return;
        var field = AiProviderClient.ReadString(delta, "type") switch
        {
            "text_delta" => "text", "thinking_delta" => "thinking", "signature_delta" => "signature", _ => null
        };
        if (field is not null && _claudeBlocks.TryGetValue(Index(root), out var recorded))
            recorded[field] = (string?)recorded[field] + AiProviderClient.ReadString(delta, field);
    }

    /// <summary>The finished calls in stream order. Each call's arguments are a JSON object.</summary>
    public AiToolCall[] Complete()
    {
        var calls = _pending.Values.Select(Complete).ToArray();
        if (_claudeBlocks.Count == 0) return calls;
        foreach (var (index, pending) in _pending)
            _claudeBlocks[index]["input"] = JsonNode.Parse(pending.Arguments.ToString());
        // The API rejects empty text blocks. Thinking with no visible text still carries its signature.
        var turn = _claudeBlocks.Values
            .Where(block => (string?)block["type"] != "text" || (string?)block["text"] is { Length: > 0 }).ToArray();
        return calls.Select(call => call with { ClaudeTurn = turn }).ToArray();
    }

    private static AiToolCall Complete(PendingCall pending)
    {
        if (pending.Name.Length == 0 || pending.Arguments.Length == 0) throw new AiException(AiFailure.Response);
        var arguments = pending.Arguments.ToString();
        using var json = JsonDocument.Parse(arguments);
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new AiException(AiFailure.Response);
        return new AiToolCall(pending.Id, pending.Name.ToString(), arguments);
    }

    private PendingCall Start(string? id, int index)
    {
        if (id is not { Length: > 0 and <= 128 } || id.Any(char.IsControl) || index < 0)
            throw new AiException(AiFailure.Response);
        if (_pending.TryGetValue(index, out var existing))
            return existing.Id == id ? existing : throw new AiException(AiFailure.Response);
        if (_pending.Count == maxCalls || _pending.Values.Any(call => call.Id == id))
            throw new AiException(AiFailure.Response);
        var pending = new PendingCall(id);
        _pending.Add(index, pending);
        return pending;
    }

    private PendingCall Find(int index) => _pending.TryGetValue(index, out var call)
        ? call : throw new AiException(AiFailure.Response);

    private sealed record PendingCall(string Id)
    {
        internal StringBuilder Name { get; } = new();
        internal StringBuilder Arguments { get; } = new();
    }

    private static int Index(JsonElement element) =>
        element.TryGetProperty("index", out var index) && index.ValueKind == JsonValueKind.Number &&
        index.TryGetInt32(out var value) ? value : 0;

    private static void Append(StringBuilder builder, string? value)
    {
        if (value is null) return;
        if (builder.Length + value.Length > MaximumCallText) throw new AiException(AiFailure.Response);
        builder.Append(value);
    }
}
