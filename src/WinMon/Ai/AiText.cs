using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using WinMon.Resources;

namespace WinMon.Ai;

internal static partial class AiText
{
    internal static bool IsPendingToolReply(string text) => PendingToolReply().IsMatch(text);

    [GeneratedRegex(@"^\s*(?:(?:sure[,!.\s]+)?I\s+can\s+help\b[^.!?\r\n]*[.!]\s*)?(?:to\s+[^.!?\r\n,]+,\s*)?I(?:['’]ll|\s+will)\s+(?:run|use|call)\s+[^.!?\r\n]*\b(?:skill|tool|system_health|read_winmon_data)\b[^.!?\r\n]*[.!]?\s*(?:please\s+wait\b[^.!?\r\n]*[.!]?\s*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PendingToolReply();

    internal static string Error(Exception error) => error switch
    {
        AiException { Failure: AiFailure.Configuration } => Strings.AiAddressInvalid,
        AiException { Failure: AiFailure.Authentication } or Win32Exception => Strings.AiKeyProblem,
        AiException { Failure: AiFailure.Model } => Strings.AiModelProblem,
        AiException { Failure: AiFailure.Limit } => Strings.AiLimit,
        HttpRequestException or IOException or OperationCanceledException => Strings.AiConnectionProblem,
        _ => Strings.AiResponseProblem
    };

    internal static bool IsRequestFailure(Exception error) =>
        error is AiException or Win32Exception or HttpRequestException or IOException or OperationCanceledException or
            JsonException or InvalidOperationException or FormatException;

    // InvalidDataException reports a damaged archive and does not derive from IOException.
    internal static bool IsHistoryReadFailure(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;
}
