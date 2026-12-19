using System.Globalization;
using MonCore.Monitoring;
using WinMon.Resources;

namespace WinMon.Ai;

internal static class AiInspectSelection
{
    internal static AiPromptSuggestion Process(string? executable) => Inspect(
        Strings.AiSuggestionRunningAppPrompt, executable, Strings.AiSuggestionTopCpuPrompt);

    internal static AiPromptSuggestion Service(string? service, int? hostPid = null)
    {
        if (string.IsNullOrWhiteSpace(service) && hostPid is > 0)
            return new(Strings.AiInspectSelection, Strings.AiInspectServiceHostPrompt,
                DefaultValue: hostPid.Value.ToString(CultureInfo.InvariantCulture));
        return Inspect(Strings.AiInspectServicePrompt, service, Strings.AiSuggestionServicesPrompt);
    }

    internal static AiPromptSuggestion Connection(string? executable, IReadOnlyList<NetworkConnection>? connections)
    {
        if (!string.IsNullOrWhiteSpace(executable))
            return Inspect(Strings.AiInspectTrafficPrompt, executable, Strings.AiSuggestionNetworkTrafficPrompt);

        var endpoints = connections?.Select(connection => (connection.Protocol, connection.LocalEndpoint.Port))
            .Where(endpoint => endpoint.Port > 0).Distinct().Take(2).ToArray();
        if (endpoints is [var local])
        {
            var template = local.Protocol == TransportProtocol.Tcp
                ? Strings.AiInspectTcpPortPrompt : Strings.AiInspectUdpPortPrompt;
            return new(Strings.AiInspectSelection, template, DefaultValue: local.Port.ToString(CultureInfo.InvariantCulture));
        }

        return new(Strings.AiInspectSelection, Strings.AiSuggestionNetworkTrafficPrompt);
    }

    internal static AiPromptSuggestion Usage(string? executable, DateOnly? day, bool session)
    {
        if (day is { } selectedDay)
        {
            var date = selectedDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(executable)
                ? new(Strings.AiInspectSelection, Strings.AiInspectUsageDayOverviewPrompt, DefaultValue: date)
                : new(Strings.AiInspectSelection, Strings.AiInspectUsageDayPrompt, DefaultValue: executable, SecondValue: date);
        }

        return session
            ? Inspect(Strings.AiInspectUsageSessionPrompt, executable, Strings.AiInspectUsageSessionOverviewPrompt)
            : Inspect(Strings.AiInspectUsageDayRollingPrompt, executable, Strings.AiSuggestionTopAppsPrompt);
    }

    internal static AiPromptSuggestion Startup(string? entry) => Inspect(
        Strings.AiInspectStartupPrompt, entry, Strings.AiSuggestionStartupPrompt);

    private static AiPromptSuggestion Inspect(string template, string? value, string overview) =>
        string.IsNullOrWhiteSpace(value)
            ? new(Strings.AiInspectSelection, overview)
            : new(Strings.AiInspectSelection, template, DefaultValue: value);
}
