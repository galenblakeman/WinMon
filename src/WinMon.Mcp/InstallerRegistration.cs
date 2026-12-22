using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMon.Mcp;

internal enum InstallerRegistrationExitCode
{
    Success = 0,
    Conflict = 10,
    ClientUnavailable = 11,
    Failed = 12,
    InvalidArguments = 64
}

internal sealed record InstallerRegistrationRecord(string Client, string ExecutablePath, string Fingerprint)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Pending { get; init; }
}

internal sealed record CurrentRegistration(string ExecutablePath, string Fingerprint, bool IsExactDefault);

internal sealed class InstallerRegistration
{
    private const string Name = "winmon";
    private static readonly Mutex RegistrationMutex = new(false, @"Local\WinMon.McpInstallerRegistration");
    private readonly Func<string, IReadOnlyList<string>, ProcessResult> _run;
    private readonly string _recordPath;
    private readonly string? _claudeConfigurationPath;
    private readonly bool _usesDefaultConfiguration;
    private readonly Func<string?> _codexHome;
    private readonly Func<string?> _claudeCli;

    internal InstallerRegistration(Func<string, IReadOnlyList<string>, ProcessResult>? run = null,
        string? recordPath = null,
        string? claudeConfigurationPath = null,
        Func<string?>? codexHome = null,
        Func<string?>? claudeCli = null)
    {
        _usesDefaultConfiguration = run is null;
        _codexHome = codexHome ?? (run is null
            ? () => Environment.GetEnvironmentVariable("CODEX_HOME")
            : () => null);
        _claudeCli = claudeCli ?? (run is null ? () => ClaudeDiscovery.Resolve().Path : () => null);
        _run = run ?? ((command, arguments) => ProcessRunner.Run(command, arguments));
        _recordPath = recordPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WinMon", "McpInstaller", "registrations.json");
        _claudeConfigurationPath = claudeConfigurationPath;
    }

    internal InstallerRegistrationExitCode Register(string client, string executablePath, TextWriter error)
    {
        return ReportClaudeCli(client, WithLock(() => RegisterCore(client, executablePath, error)), error);
    }

    private InstallerRegistrationExitCode ReportClaudeCli(string client, InstallerRegistrationExitCode result,
        TextWriter error)
    {
        if (client != "claude" || result is InstallerRegistrationExitCode.Success
                or InstallerRegistrationExitCode.InvalidArguments || _claudeCli() is not { } path) return result;

        // The installer script reads this line to show a command that works without claude on PATH.
        error.WriteLine("Claude Code CLI: " + path);
        return result == InstallerRegistrationExitCode.ClientUnavailable
            ? InstallerRegistrationExitCode.Failed
            : result;
    }

    private InstallerRegistrationExitCode RegisterCore(string client, string executablePath, TextWriter error)
    {
        if (!TryGetCommand(client, out var command, out var addArguments))
        {
            error.WriteLine("Unsupported MCP client.");
            return InstallerRegistrationExitCode.InvalidArguments;
        }

        if (!Path.IsPathFullyQualified(executablePath))
        {
            error.WriteLine("The installed WinMon MCP executable path is invalid.");
            return InstallerRegistrationExitCode.InvalidArguments;
        }

        var target = Path.GetFullPath(executablePath);
        if (!File.Exists(target))
        {
            error.WriteLine("The installed WinMon MCP executable is missing.");
            return InstallerRegistrationExitCode.InvalidArguments;
        }

        var existing = ReadCurrent(client, command, error);
        if (existing.Status == RegistrationState.Found)
        {
            if (existing.Value!.IsExactDefault && SamePath(existing.Value.ExecutablePath, target))
            {
                // A Claude entry added by hand after a failed attempt works, but stays unowned.
                if (client == "codex" && ReadRecords().Any(record =>
                        record.Client == client && record.Pending &&
                        string.Equals(record.ExecutablePath, target, StringComparison.OrdinalIgnoreCase)))
                    return PreserveUnverifiedEntry(error);
                return InstallerRegistrationExitCode.Success;
            }

            error.WriteLine("The WinMon MCP entry already exists and was preserved.");
            return InstallerRegistrationExitCode.Conflict;
        }

        if (existing.Status == RegistrationState.Unavailable)
        {
            return InstallerRegistrationExitCode.ClientUnavailable;
        }

        if (existing.Status != RegistrationState.Absent)
        {
            error.WriteLine("The existing WinMon MCP entry could not be inspected and was preserved.");
            return InstallerRegistrationExitCode.Failed;
        }

        return RegisterAbsentEntry(client, command, target, addArguments, error);
    }

    private InstallerRegistrationExitCode RegisterAbsentEntry(string client, string command, string target,
        Func<string, IReadOnlyList<string>> addArguments, TextWriter error)
    {
        // Intent records an interrupted attempt, but cannot establish ownership of a matching entry.
        WriteRecord(new InstallerRegistrationRecord(client, target, "") { Pending = true });
        var added = _run(command, addArguments(target));
        if (added.ExitCode != 0)
        {
            if (added.Unavailable) DeleteRecord(client);
            added.WriteFailure(error, "Adding the WinMon MCP entry");
            return added.Unavailable
                ? InstallerRegistrationExitCode.ClientUnavailable
                : InstallerRegistrationExitCode.Failed;
        }

        var verified = ReadCurrent(client, command, error);
        if (verified.Status != RegistrationState.Found || !verified.Value!.IsExactDefault ||
            !SamePath(verified.Value.ExecutablePath, target))
        {
            if (verified.Status is RegistrationState.Absent or RegistrationState.Found) DeleteRecord(client);
            error.WriteLine("The WinMon MCP entry could not be verified.");
            return InstallerRegistrationExitCode.Failed;
        }

        WriteRecord(new InstallerRegistrationRecord(client, target, verified.Value.Fingerprint));
        return InstallerRegistrationExitCode.Success;
    }

    internal InstallerRegistrationExitCode Unregister(string client, string executablePath, TextWriter error)
    {
        return ReportClaudeCli(client, WithLock(() => UnregisterCore(client, executablePath, error)), error);
    }

    private InstallerRegistrationExitCode UnregisterCore(string client, string executablePath, TextWriter error)
    {
        if (!Path.IsPathFullyQualified(executablePath)) return InstallerRegistrationExitCode.InvalidArguments;
        var target = Path.GetFullPath(executablePath);
        var record = ReadRecords().SingleOrDefault(candidate => candidate.Client == client);
        if (record is null) return InstallerRegistrationExitCode.Success;
        if (!string.Equals(record.ExecutablePath, target, StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("The recorded WinMon MCP entry does not match this installation.");
            return InstallerRegistrationExitCode.Conflict;
        }

        if (!TryGetCommand(client, out var command, out _)) return InstallerRegistrationExitCode.ClientUnavailable;

        var current = ReadCurrent(client, command, error);
        if (current.Status == RegistrationState.Absent)
        {
            DeleteRecord(client);
            return InstallerRegistrationExitCode.Success;
        }

        if (record.Pending && current.Status == RegistrationState.Found)
            return PreserveUnverifiedEntry(error);
        if (!MatchesOwnedEntry(current, target, record.Fingerprint))
        {
            error.WriteLine("The WinMon MCP entry changed and was preserved.");
            return InstallerRegistrationExitCode.Conflict;
        }

        var removed = _run(command, RemoveArguments(client));
        if (removed.ExitCode != 0)
        {
            removed.WriteFailure(error, "Removing the WinMon MCP entry");
            return removed.Unavailable
                ? InstallerRegistrationExitCode.ClientUnavailable
                : InstallerRegistrationExitCode.Failed;
        }

        DeleteRecord(client);
        return InstallerRegistrationExitCode.Success;
    }

    private static bool MatchesOwnedEntry(CurrentResult current, string target, string fingerprint)
    {
        return current.Status == RegistrationState.Found && current.Value!.IsExactDefault &&
               SamePath(current.Value.ExecutablePath, target) && current.Value.Fingerprint == fingerprint;
    }

    private static InstallerRegistrationExitCode PreserveUnverifiedEntry(TextWriter error)
    {
        error.WriteLine("The WinMon MCP entry could not be verified as installer-owned and was preserved.");
        return InstallerRegistrationExitCode.Conflict;
    }

    private InstallerRegistrationExitCode WithLock(Func<InstallerRegistrationExitCode> operation)
    {
        try
        {
            if (!RegistrationMutex.WaitOne(TimeSpan.FromSeconds(15))) return InstallerRegistrationExitCode.Failed;
            try
            {
                return operation();
            }
            finally
            {
                RegistrationMutex.ReleaseMutex();
            }
        }
        catch (AbandonedMutexException)
        {
            try
            {
                return operation();
            }
            finally
            {
                RegistrationMutex.ReleaseMutex();
            }
        }
    }

    private static bool TryGetCommand(string client, out string command,
        out Func<string, IReadOnlyList<string>> addArguments)
    {
        command = client;
        addArguments = client switch
        {
            "codex" => target => ["mcp", "add", Name, "--", target],
            "claude" => target => ["mcp", "add", "--scope", "user", "--transport", "stdio", Name, "--", target],
            _ => null!
        };
        return addArguments is not null;
    }

    private static IReadOnlyList<string> GetArguments(string client)
    {
        return client == "codex"
            ? ["mcp", "get", Name, "--json"]
            : ["mcp", "get", Name];
    }

    private static IReadOnlyList<string> RemoveArguments(string client)
    {
        return client == "codex"
            ? ["mcp", "remove", Name]
            : ["mcp", "remove", "--scope", "user", Name];
    }

    private enum RegistrationState
    {
        Absent,
        Found,
        Unavailable,
        Failed
    }

    private sealed record CurrentResult(RegistrationState Status, CurrentRegistration? Value = null);

    private CurrentResult ReadCurrent(string client, string command, TextWriter error)
    {
        if (client == "codex" && UsesCustomCodexHome(_codexHome()))
        {
            error.WriteLine("A custom CODEX_HOME requires manual registration or cleanup.");
            return new CurrentResult(RegistrationState.Failed);
        }
        if (client == "claude" && _usesDefaultConfiguration &&
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR")))
        {
            error.WriteLine("A custom CLAUDE_CONFIG_DIR requires manual registration or cleanup.");
            return new CurrentResult(RegistrationState.Failed);
        }
        if (client == "claude") return ReadClaudeConfiguration();
        var result = _run(command, GetArguments(client));
        if (result.Unavailable)
        {
            result.WriteFailure(error, "Looking up the WinMon MCP entry");
            return new CurrentResult(RegistrationState.Unavailable);
        }
        if (result.ExitCode != 0)
        {
            if (result.Output.Contains("No MCP server named 'winmon' found.", StringComparison.Ordinal))
                return new CurrentResult(RegistrationState.Absent);
            result.WriteFailure(error, "Looking up the WinMon MCP entry");
            return new CurrentResult(RegistrationState.Failed);
        }
        try
        {
            using var json = JsonDocument.Parse(result.Output);
            var transport = json.RootElement.GetProperty("transport");
            if (!transport.TryGetProperty("type", out var type) || type.GetString() != "stdio" ||
                !transport.TryGetProperty("command", out var executable) || executable.GetString() is not { } path)
                return new CurrentResult(RegistrationState.Failed);
            var exact = IsEmptyArray(transport, "args") && IsNull(transport, "env") && IsNull(transport, "cwd");
            return new CurrentResult(RegistrationState.Found,
                new CurrentRegistration(path, Fingerprint(json.RootElement), exact));
        }
        catch (JsonException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
        catch (KeyNotFoundException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
        catch (InvalidOperationException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
    }

    private CurrentResult ReadClaudeConfiguration()
    {
        var path = _claudeConfigurationPath ??
                   Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json");
        if (!File.Exists(path)) return new CurrentResult(RegistrationState.Absent);
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            if (!json.RootElement.TryGetProperty("mcpServers", out var servers))
                return new CurrentResult(RegistrationState.Absent);
            if (servers.ValueKind != JsonValueKind.Object) return new CurrentResult(RegistrationState.Failed);
            if (!servers.TryGetProperty(Name, out var entry)) return new CurrentResult(RegistrationState.Absent);
            if (entry.TryGetProperty("type", out var type) && type.GetString() != "stdio")
                return new CurrentResult(RegistrationState.Failed);
            if (!entry.TryGetProperty("command", out var executable) || executable.GetString() is not { } target)
                return new CurrentResult(RegistrationState.Failed);
            var exact = IsEmptyArray(entry, "args") && IsEmptyEnvironment(entry) && !entry.TryGetProperty("cwd", out _);
            return new CurrentResult(RegistrationState.Found,
                new CurrentRegistration(target, Fingerprint(entry), exact));
        }
        catch (JsonException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
        catch (IOException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
        catch (InvalidOperationException)
        {
            return new CurrentResult(RegistrationState.Failed);
        }
    }

    private static bool IsEmptyArray(JsonElement value, string property)
    {
        return !value.TryGetProperty(property, out var array) ||
               (array.ValueKind == JsonValueKind.Array && array.GetArrayLength() == 0);
    }

    private static bool IsNull(JsonElement value, string property)
    {
        return !value.TryGetProperty(property, out var item) || item.ValueKind == JsonValueKind.Null;
    }

    private static bool IsEmptyEnvironment(JsonElement value)
    {
        return !value.TryGetProperty("env", out var environment) ||
               environment.ValueKind == JsonValueKind.Null || (environment.ValueKind == JsonValueKind.Object &&
                                                               !environment.EnumerateObject().Any());
    }

    private static string Fingerprint(JsonElement element)
    {
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(element.GetRawText())));
    }

    private static bool SamePath(string first, string second)
    {
        return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool UsesCustomCodexHome(string? codexHome)
    {
        if (string.IsNullOrWhiteSpace(codexHome)) return false;
        if (!Path.IsPathFullyQualified(codexHome)) return true;
        var standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        return !SamePath(codexHome, standard);
    }

    private List<InstallerRegistrationRecord> ReadRecords()
    {
        try
        {
            return JsonSerializer.Deserialize<List<InstallerRegistrationRecord>>(File.ReadAllText(_recordPath)) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    private void WriteRecord(InstallerRegistrationRecord record)
    {
        WriteRecords(ReadRecords().Where(existing => existing.Client != record.Client).Append(record).ToList());
    }

    private void WriteRecords(List<InstallerRegistrationRecord> records)
    {
        var directory = Path.GetDirectoryName(_recordPath)!;
        Directory.CreateDirectory(directory);
        var temporary = _recordPath + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(records));
            File.Move(temporary, _recordPath, true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private void DeleteRecord(string client)
    {
        var records = ReadRecords().Where(record => record.Client != client).ToList();
        if (records.Count == 0)
        {
            if (File.Exists(_recordPath)) File.Delete(_recordPath);
            return;
        }

        WriteRecords(records);
    }
}

internal sealed record ProcessResult(int ExitCode, string Output, bool Unavailable = false, string? Diagnostic = null)
{
    internal void WriteFailure(TextWriter error, string operation)
    {
        // Command output may contain configuration or environment values.
        var reason = Diagnostic ?? (Unavailable ? "Client CLI unavailable." : "Client CLI returned an error.");
        error.WriteLine(ExitCode == -1
            ? $"{operation} failed. {reason}"
            : $"{operation} failed (client exit {ExitCode}). {reason}");
    }
}

internal sealed record ExecutableResolution(string? Path, string? Diagnostic = null);

internal static class ProcessRunner
{
    internal static ProcessResult Run(string command, IReadOnlyList<string> arguments, TimeSpan? timeout = null)
    {
        return Run(command, arguments,
            name => name == "claude"
                ? ClaudeDiscovery.Resolve()
                : Resolve(name, Environment.GetEnvironmentVariable("PATH"), CodexDesktopDiscovery.Resolve),
            (path, args) => RunProcess(CreateStartInfo(path, args), timeout));
    }

    internal static ProcessResult Run(string command, IReadOnlyList<string> arguments,
        Func<string, ExecutableResolution> resolve, Func<string, IReadOnlyList<string>, ProcessResult> execute)
    {
        var resolution = resolve(command);
        return resolution.Path is { } path
            ? execute(path, arguments)
            : new ProcessResult(-1, "", true, resolution.Diagnostic);
    }

    internal static ProcessResult RunProcess(ProcessStartInfo startInfo, TimeSpan? timeout = null)
    {
        using var process = new Process { StartInfo = startInfo };
        using var cancellation = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(15));
        try
        {
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync(cancellation.Token);
            var error = process.StandardError.ReadToEndAsync(cancellation.Token);
            process.WaitForExitAsync(cancellation.Token).GetAwaiter().GetResult();
            var text = Task.WhenAll(output, error).WaitAsync(cancellation.Token).GetAwaiter().GetResult();
            return new ProcessResult(process.ExitCode, text[0] + text[1]);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }

            process.WaitForExit(2000);
            return new ProcessResult(-1, "", Diagnostic: "The command timed out.");
        }
        catch (Win32Exception ex)
        {
            return new ProcessResult(-1, "", true,
                $"The command could not be started (Windows error {ex.NativeErrorCode}).");
        }
        catch (IOException ex)
        {
            return new ProcessResult(-1, "", true,
                $"The command could not be run or its output read (HRESULT 0x{ex.HResult:X8}).");
        }
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, IReadOnlyList<string> arguments)
    {
        var isPowerShellScript = executable.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo
        {
            FileName = isPowerShellScript
                ? WindowsPowerShellPath
                : executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (isPowerShellScript)
        {
            info.ArgumentList.Add("-NoProfile");
            // npm installs codex and claude as .ps1 shims, which the default client policy refuses to run.
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(executable);
        }

        if (executable.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            // cmd.exe parses this line, so quote every argument to keep characters such as & literal.
            // shortcut: %NAME% in an install path still expands, call the npm package's exe if that ever matters.
            info.Arguments = string.Join(' ', arguments.Select(argument => $"\"{argument}\""));
            return info;
        }

        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    internal static string WindowsPowerShellPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0",
            "powershell.exe");

    internal static ExecutableResolution Resolve(string command, string? path,
        Func<ExecutableResolution> discoverCodexDesktop)
    {
        if (FindOnPath(command, path, [".exe", ".ps1"]) is { } executable)
            return new ExecutableResolution(executable);

        return command == "codex"
            ? discoverCodexDesktop()
            : new ExecutableResolution(null, "The selected MCP client was not found on PATH.");
    }

    internal static string? FindOnPath(string command, string? path, string[] extensions)
    {
        foreach (var directory in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        foreach (var extension in extensions)
        {
            var root = directory.Trim('"');
            if (!Path.IsPathFullyQualified(root)) continue;
            var candidate = Path.Combine(root, command + extension);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
