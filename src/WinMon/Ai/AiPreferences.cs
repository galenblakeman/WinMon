namespace WinMon.Ai;

public enum AiProvider { Ollama, LmStudio, OpenAi, Claude }

public enum AiDataMode { Off, Review, AutoApprove }

public sealed record AiDataSharingPreferences(AiDataMode Ollama, AiDataMode LmStudio, AiDataMode OpenAi, AiDataMode Claude)
{
    internal AiDataMode For(AiProvider provider)
    {
        var mode = provider switch
        {
            AiProvider.Ollama => Ollama,
            AiProvider.LmStudio => LmStudio,
            AiProvider.OpenAi => OpenAi,
            AiProvider.Claude => Claude,
            _ => AiDataMode.Off
        };
        return mode switch
        {
            AiDataMode.Review => AiDataMode.Review,
            AiDataMode.AutoApprove when provider is AiProvider.OpenAi or AiProvider.Claude => AiDataMode.AutoApprove,
            AiDataMode.AutoApprove => AiDataMode.Review,
            _ => AiDataMode.Off
        };
    }

    internal AiDataSharingPreferences With(AiProvider provider, AiDataMode mode) => provider switch
    {
        AiProvider.Ollama => this with { Ollama = mode },
        AiProvider.LmStudio => this with { LmStudio = mode },
        AiProvider.OpenAi => this with { OpenAi = mode },
        AiProvider.Claude => this with { Claude = mode },
        _ => this
    };
}

public sealed record AiPreferences
{
    public bool Enabled { get; init; }
    public AiProvider Provider { get; init; }
    public AiProvider LocalRunner { get; init; }
    public string LocalAddress { get; init; } = AiEndpoint.Default(AiProvider.Ollama);
    public string LocalModel { get; init; } = "";
    public string CloudModel { get; init; } = "";
    public Guid? CredentialId { get; init; }
    public string ClaudeModel { get; init; } = "";
    public Guid? ClaudeCredentialId { get; init; }

    internal bool IsCloud => Provider is AiProvider.OpenAi or AiProvider.Claude;
    internal string Model => Provider switch
    {
        AiProvider.OpenAi => CloudModel,
        AiProvider.Claude => ClaudeModel,
        _ => LocalModel
    };
    internal Guid? ActiveCredentialId => Provider switch
    {
        AiProvider.OpenAi => CredentialId,
        AiProvider.Claude => ClaudeCredentialId,
        _ => null
    };
    internal string CloudProviderName => CloudName(Provider);
    internal static string CloudName(AiProvider provider) => provider == AiProvider.Claude ? "Anthropic" : "OpenAI";
    internal string ProviderName => DisplayName(Provider);

    internal static string DisplayName(AiProvider provider) => provider switch
    {
        AiProvider.LmStudio => "LM Studio",
        AiProvider.OpenAi => "OpenAI",
        AiProvider.Claude => "Claude",
        _ => "Ollama"
    };

    internal AiPreferences Normalize() => this with
    {
        Provider = Enum.IsDefined(Provider) ? Provider : AiProvider.Ollama,
        LocalRunner = LocalRunner == AiProvider.LmStudio ? AiProvider.LmStudio : AiProvider.Ollama,
        LocalAddress = AiEndpoint.Local(LocalAddress)?.AbsoluteUri ?? AiEndpoint.Default(LocalRunner),
        LocalModel = CleanModel(LocalModel),
        CloudModel = CleanModel(CloudModel),
        CredentialId = CredentialId == Guid.Empty ? null : CredentialId,
        ClaudeModel = CleanModel(ClaudeModel),
        ClaudeCredentialId = ClaudeCredentialId == Guid.Empty ? null : ClaudeCredentialId
    };

    internal static string CleanModel(string? model) =>
        model?.Trim() is { Length: <= 256 } value && !value.Any(char.IsControl) ? value : "";
}

internal static class AiEndpoint
{
    internal const string Ollama = "http://127.0.0.1:11434/v1/";
    internal const string LmStudio = "http://127.0.0.1:1234/v1/";
    internal static readonly Uri OpenAi = new("https://api.openai.com/v1/");
    internal static readonly Uri Claude = new("https://api.anthropic.com/v1/");

    internal static string Default(AiProvider runner) => runner == AiProvider.LmStudio
        ? LmStudio : OllamaDefault(Environment.GetEnvironmentVariable("OLLAMA_HOST"));

    internal static string OllamaDefault(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return Ollama;
        var address = host.Trim();
        var hasScheme = address.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        address = NormalizeOllamaAuthority(hasScheme ? address["http://".Length..] : address);
        if (!Uri.TryCreate($"http://{address}", UriKind.Absolute, out var uri) || !IsOllamaBaseAddress(uri))
            return Ollama;

        var authority = address.Split('/', 2)[0];
        var hasPort = authority.LastIndexOf(':') > authority.LastIndexOf(']');
        var endpoint = new UriBuilder(uri)
        {
            // Ollama uses 11434 for a bare host and the HTTP default for a URL without a port.
            Port = hasScheme || hasPort ? uri.Port : 11434,
            Host = uri.Host switch { "0.0.0.0" => "127.0.0.1", "[::]" => "[::1]", _ => uri.Host },
            Path = "/v1/"
        };
        return Local(endpoint.Uri.AbsoluteUri)?.AbsoluteUri ?? Ollama;
    }

    private static string NormalizeOllamaAuthority(string address)
    {
        if (address is "::" or "::1") return $"[{address}]";
        if (address.StartsWith(':') && !address.StartsWith("::", StringComparison.Ordinal))
            return "127.0.0.1" + address;
        return address;
    }

    private static bool IsOllamaBaseAddress(Uri uri) =>
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        uri.AbsolutePath is "/" or "/v1" or "/v1/" && uri.Port > 0;

    internal static Uri? Local(string? address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath is not ("/v1" or "/v1/") ||
            uri.Host is not ("localhost" or "127.0.0.1" or "[::1]"))
            return null;

        // A literal address avoids DNS and hosts-file resolution for the local connection.
        return new UriBuilder(uri)
        {
            Host = uri.Host == "localhost" ? "127.0.0.1" : uri.Host,
            Path = "/v1/"
        }.Uri;
    }
}
