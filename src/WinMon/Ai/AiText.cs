using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using WinMon.Resources;

namespace WinMon.Ai;

internal static class AiText
{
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
}
