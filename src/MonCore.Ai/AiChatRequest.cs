using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace MonCore.Ai;

/// <summary>A message as providers receive it.</summary>
public sealed record AiChatMessage(
    [property: JsonPropertyName("role")] string Role,
    [property: JsonPropertyName("content")] string Content);

/// <summary>A tool the model may call. <paramref name="Schema"/> is serialized as the tool's JSON schema.</summary>
public sealed record AiToolDefinition(string Name, string Description, object Schema);

/// <summary>A tool call from a finished reply, with its arguments as a JSON object.</summary>
public sealed record AiToolCall(string Id, string Name, string Arguments)
{
    /// <summary>Claude's complete turn, thinking included. It is only valid when replayed exactly, after the same system text and tools.</summary>
    public JsonObject[]? ClaudeTurn { get; init; }
}

/// <summary>A tool call and the result the host sends back for it.</summary>
public sealed record AiToolExchange(string CallId, string Name, string Arguments, string Result);

/// <summary>
/// The calls from one model turn with their results. Claude replays <paramref name="ClaudeTurn"/> and receives
/// <paramref name="ClaudeText"/> after the results; other providers get the guidance in the system text instead.
/// </summary>
public sealed record AiToolRound(IReadOnlyList<AiToolExchange> Exchanges, string ClaudeText, JsonObject[]? ClaudeTurn);

/// <summary>One chat request, built by the host and formatted here for each provider.</summary>
public sealed record AiChatRequest(IReadOnlyList<AiChatMessage> Messages)
{
    // Thinking counts toward this limit, so leave room for an answer after it.
    private const int ClaudeMaxTokens = 16_000;

    /// <summary>The system text, or null to send none.</summary>
    public string? System { get; init; }
    /// <summary>Lets Claude cache the tools and system text, for requests that later rounds repeat.</summary>
    public bool CacheSystem { get; init; }
    public IReadOnlyList<AiToolDefinition> Tools { get; init; } = [];
    public IReadOnlyList<AiToolRound> Rounds { get; init; } = [];
    /// <summary>Keeps Claude's tools, so earlier turns stay valid, but asks for an answer instead of another call.</summary>
    public bool ForbidToolCalls { get; init; }
    /// <summary>The most calls accepted from one reply.</summary>
    public int MaxToolCalls { get; init; } = 16;
    /// <summary>The request to send instead when a local server rejects tools.</summary>
    public AiChatRequest? WithoutTools { get; init; }

    public object Body(AiPreferences preferences, bool stream = true, bool includeUsage = true)
    {
        var claude = preferences.Provider == AiProvider.Claude;
        var wireMessages = new List<object>();
        if (System is not null && !claude) wireMessages.Add(new AiChatMessage("system", System));
        wireMessages.AddRange(Messages);
        foreach (var round in Rounds)
        {
            if (claude) AddClaudeRound(wireMessages, round);
            else AddRound(wireMessages, round);
        }

        var body = new Dictionary<string, object>
        {
            ["model"] = preferences.Model, ["messages"] = wireMessages, ["stream"] = stream
        };
        if (claude) body["max_tokens"] = ClaudeMaxTokens;
        // Every round of a question repeats the tools and system text, so Claude caches them up to this mark.
        if (claude && System is not null)
            body["system"] = CacheSystem
                ? new[] { new { type = "text", text = System, cache_control = new { type = "ephemeral" } } }
                : System;
        if (preferences.Provider == AiProvider.OpenAi) body["store"] = false;
        if (!claude && stream && includeUsage) body["stream_options"] = new { include_usage = true };
        if (Tools.Count > 0)
            body["tools"] = claude
                ? Tools.Select(object (tool) => new { name = tool.Name, description = tool.Description, input_schema = tool.Schema }).ToArray()
                : Tools.Select(object (tool) => new { type = "function",
                    function = new { name = tool.Name, description = tool.Description, parameters = tool.Schema } }).ToArray();
        if (claude && ForbidToolCalls) body["tool_choice"] = new { type = "none" };
        return body;
    }

    private static void AddClaudeRound(List<object> wireMessages, AiToolRound round)
    {
        wireMessages.Add(new
        {
            role = "assistant",
            content = round.ClaudeTurn ?? throw new ArgumentException("Claude's tool turn is missing.", nameof(round))
        });
        wireMessages.Add(new
        {
            role = "user", content = round.Exchanges.Select(object (exchange) => new
                    { type = "tool_result", tool_use_id = exchange.CallId, content = exchange.Result })
                .Append(new { type = "text", text = round.ClaudeText }).ToArray()
        });
    }

    private static void AddRound(List<object> wireMessages, AiToolRound round)
    {
        wireMessages.Add(new
        {
            role = "assistant", content = "",
            tool_calls = round.Exchanges.Select(exchange => new
            {
                id = exchange.CallId, type = "function",
                function = new { name = exchange.Name, arguments = exchange.Arguments }
            }).ToArray()
        });
        wireMessages.AddRange(round.Exchanges.Select(exchange =>
            new { role = "tool", tool_call_id = exchange.CallId, content = exchange.Result }));
    }
}
