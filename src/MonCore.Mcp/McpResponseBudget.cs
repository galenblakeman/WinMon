using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace MonCore.Mcp;

/// <summary>Bounds the complete MCP result, including duplicate text and structured content.</summary>
public static class McpResponseBudget
{
    public const int MaximumBytes = 256 * 1024;

    public static CallToolResult Fit<T>(T response, Func<T, T?> trim, Func<T, bool> isError,
        JsonSerializerOptions options) where T : class
    {
        ArgumentNullException.ThrowIfNull(trim);
        ArgumentNullException.ThrowIfNull(isError);
        ArgumentNullException.ThrowIfNull(options);
        var previousSize = int.MaxValue;
        while (true)
        {
            var element = JsonSerializer.SerializeToElement(response, options);
            var result = new CallToolResult
            {
                StructuredContent = element,
                Content = [new TextContentBlock { Text = element.GetRawText() }],
                IsError = isError(response)
            };
            var size = JsonSerializer.SerializeToUtf8Bytes(result, options).Length;
            if (size <= MaximumBytes) return result;
            if (size >= previousSize) return OversizedResult();
            previousSize = size;
            var next = trim(response);
            if (next is null) return OversizedResult();
            response = next;
        }
    }

    public static CallToolResult OversizedResult() => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = "The diagnostic response could not fit within 256 KiB." }]
    };
}
