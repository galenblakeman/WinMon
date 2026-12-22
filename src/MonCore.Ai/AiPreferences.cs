namespace MonCore.Ai;

public enum AiProvider { Ollama, LmStudio, OpenAi, Claude, Jan, UnslothDesktop, LlamaCpp }

public enum AiDataMode { Off, Review, AutoApprove }

public sealed record AiDataSharingPreferences(AiDataMode Ollama, AiDataMode LmStudio, AiDataMode OpenAi, AiDataMode Claude)
{
    public AiDataMode Jan { get; init; }
    public AiDataMode UnslothDesktop { get; init; }
    public AiDataMode LlamaCpp { get; init; }

    public AiDataMode For(AiProvider provider)
    {
        var mode = provider switch
        {
            AiProvider.Ollama => Ollama,
            AiProvider.LmStudio => LmStudio,
            AiProvider.OpenAi => OpenAi,
            AiProvider.Claude => Claude,
            AiProvider.Jan => Jan,
            AiProvider.UnslothDesktop => UnslothDesktop,
            AiProvider.LlamaCpp => LlamaCpp,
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

    public AiDataSharingPreferences With(AiProvider provider, AiDataMode mode) => provider switch
    {
        AiProvider.Ollama => this with { Ollama = mode },
        AiProvider.LmStudio => this with { LmStudio = mode },
        AiProvider.OpenAi => this with { OpenAi = mode },
        AiProvider.Claude => this with { Claude = mode },
        AiProvider.Jan => this with { Jan = mode },
        AiProvider.UnslothDesktop => this with { UnslothDesktop = mode },
        AiProvider.LlamaCpp => this with { LlamaCpp = mode },
        _ => this
    };
}

public sealed record AiLocalConnection(string Address, string Model, Guid? CredentialId = null,
    string? CredentialAddress = null);

public sealed record AiPreferences
{
    public bool Enabled { get; init; }
    public bool ShowTokenUsage { get; init; }
    public AiProvider Provider { get; init; }
    public AiProvider LocalRunner { get; init; }
    public string LocalAddress { get; init; } = AiEndpoint.Default(AiProvider.Ollama);
    public string LocalModel { get; init; } = "";
    public string CloudModel { get; init; } = "";
    public Guid? CredentialId { get; init; }
    public string ClaudeModel { get; init; } = "";
    public Guid? ClaudeCredentialId { get; init; }
    public AiLocalConnection? OllamaConnection { get; init; }
    public AiLocalConnection? LmStudioConnection { get; init; }
    public AiLocalConnection? JanConnection { get; init; }
    public AiLocalConnection? UnslothConnection { get; init; }
    public AiLocalConnection? LlamaCppConnection { get; init; }

    public bool IsCloud => IsCloudProvider(Provider);
    private static bool IsCloudProvider(AiProvider provider) => provider is AiProvider.OpenAi or AiProvider.Claude;
    public bool RequiresKey => IsCloud || Provider == AiProvider.UnslothDesktop;
    public bool SupportsKey => RequiresKey || Provider is AiProvider.Jan or AiProvider.LlamaCpp;
    public string Model => Provider switch
    {
        AiProvider.OpenAi => CloudModel,
        AiProvider.Claude => ClaudeModel,
        _ => LocalModel
    };
    public Guid? ActiveCredentialId
    {
        get
        {
            if (IsCloud) return SavedCredentialId(Provider);
            var address = AiEndpoint.Local(LocalAddress, Provider)?.AbsoluteUri;
            var connection = LocalConnection(Provider);
            return SupportsKey && address is not null && address == connection.CredentialAddress
                ? connection.CredentialId : null;
        }
    }

    public Guid? SavedCredentialId(AiProvider provider) => provider switch
    {
        AiProvider.OpenAi => CredentialId,
        AiProvider.Claude => ClaudeCredentialId,
        _ => LocalConnection(provider).CredentialId
    };

    public AiPreferences WithCredential(AiProvider provider, Guid? id)
    {
        if (provider == AiProvider.OpenAi) return this with { CredentialId = id };
        if (provider == AiProvider.Claude) return this with { ClaudeCredentialId = id };
        var connection = LocalConnection(provider);
        return WithLocalConnection(provider, connection with
        {
            CredentialId = id,
            CredentialAddress = id is null ? null : AiEndpoint.Local(connection.Address, provider)?.AbsoluteUri
        });
    }

    public string CloudProviderName => CloudName(Provider);
    public static string CloudName(AiProvider provider) => provider == AiProvider.Claude ? "Anthropic" : "OpenAI";
    public string ProviderName => DisplayName(Provider);

    public static string DisplayName(AiProvider provider) => provider switch
    {
        AiProvider.LmStudio => "LM Studio",
        AiProvider.OpenAi => "OpenAI",
        AiProvider.Claude => "Claude",
        AiProvider.Jan => "Jan",
        AiProvider.UnslothDesktop => "Unsloth Desktop",
        AiProvider.LlamaCpp => "llama.cpp",
        _ => "Ollama"
    };

    public AiLocalConnection LocalConnection(AiProvider provider)
    {
        var saved = provider switch
        {
            AiProvider.Ollama => OllamaConnection,
            AiProvider.LmStudio => LmStudioConnection,
            AiProvider.Jan => JanConnection,
            AiProvider.UnslothDesktop => UnslothConnection,
            AiProvider.LlamaCpp => LlamaCppConnection,
            _ => null
        };
        // The last local runner uses the original settings fields, including files saved by older versions.
        if (provider == LocalRunner)
            return new(LocalAddress, LocalModel, saved?.CredentialId, saved?.CredentialAddress);
        if (saved is null) return new(AiEndpoint.Default(provider), "");
        // Older versions saved a blank address for runners that had no default.
        return string.IsNullOrWhiteSpace(saved.Address) ? saved with { Address = AiEndpoint.Default(provider) } : saved;
    }

    private AiPreferences WithLocalConnection(AiProvider provider, AiLocalConnection connection) => provider switch
    {
        AiProvider.Ollama => this with { OllamaConnection = connection },
        AiProvider.LmStudio => this with { LmStudioConnection = connection },
        AiProvider.Jan => this with { JanConnection = connection },
        AiProvider.UnslothDesktop => this with { UnslothConnection = connection },
        AiProvider.LlamaCpp => this with { LlamaCppConnection = connection },
        _ => this
    };

    public AiPreferences SelectProvider(AiProvider provider)
    {
        if (IsCloudProvider(provider) || provider == LocalRunner) return this with { Provider = provider };
        var next = LocalConnection(provider);
        return WithLocalConnection(LocalRunner, LocalConnection(LocalRunner)) with
        {
            Provider = provider, LocalRunner = provider, LocalAddress = next.Address, LocalModel = CleanModel(next.Model)
        };
    }

    public AiPreferences Normalize()
    {
        var provider = Enum.IsDefined(Provider) ? Provider : AiProvider.Ollama;
        var runner = Enum.IsDefined(LocalRunner) && !IsCloudProvider(LocalRunner) ? LocalRunner : AiProvider.Ollama;
        var normalized = this with
        {
            LocalRunner = runner,
            CredentialId = CredentialId == Guid.Empty ? null : CredentialId,
            CloudModel = CleanModel(CloudModel),
            ClaudeModel = CleanModel(ClaudeModel),
            ClaudeCredentialId = ClaudeCredentialId == Guid.Empty ? null : ClaudeCredentialId
        };
        normalized = normalized.SelectProvider(provider);
        return normalized with
        {
            LocalAddress = AiEndpoint.Local(normalized.LocalAddress, normalized.LocalRunner)?.AbsoluteUri ??
                AiEndpoint.Default(normalized.LocalRunner),
            LocalModel = CleanModel(normalized.LocalModel)
        };
    }

    public static string CleanModel(string? model) =>
        model?.Trim() is { Length: <= 256 } value && !value.Any(char.IsControl) ? value : "";
}

public static class AiEndpoint
{
    public const string Ollama = "http://127.0.0.1:11434/v1/";
    public const string LmStudio = "http://127.0.0.1:1234/v1/";
    public const string Jan = "http://127.0.0.1:1337/v1/";
    public const string UnslothDesktop = "http://127.0.0.1:8888/v1/";
    public const string LlamaCpp = "http://127.0.0.1:9931/v1/";
    public static readonly Uri OpenAi = new("https://api.openai.com/v1/");
    public static readonly Uri Claude = new("https://api.anthropic.com/v1/");

    public static string Default(AiProvider runner) => runner switch
    {
        AiProvider.LmStudio => LmStudio,
        AiProvider.Jan => Jan,
        AiProvider.UnslothDesktop => UnslothDesktop,
        AiProvider.LlamaCpp => LlamaCpp,
        _ => OllamaDefault(Environment.GetEnvironmentVariable("OLLAMA_HOST"))
    };

    public static string OllamaDefault(string? host)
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

    public static Uri? Local(string? address, AiProvider runner = AiProvider.Ollama)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttp || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            (uri.AbsolutePath is not ("/v1" or "/v1/") &&
             !(runner == AiProvider.UnslothDesktop && uri.AbsolutePath == "/")) ||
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
