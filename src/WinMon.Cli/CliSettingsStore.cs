using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WinMon.Cli;

public sealed class CliSettingsStore(string? path = null)
{
    private const long MaximumFileBytes = 1024 * 1024;

    public string Path { get; } = System.IO.Path.GetFullPath(path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMon", "cli-settings.json"));

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true, WriteIndented = true,
        MaxDepth = 16, Converters = { new JsonStringEnumConverter() }
    };

    public CliPreferences Load(Action? warn = null)
    {
        try
        {
            return Read();
        }
        catch (Exception exception) when (IsSettingsError(exception))
        {
            Trace.TraceWarning("CLI settings load failed: {0}", exception);
            warn?.Invoke();
            return new();
        }
    }

    internal CliPreferences Read()
    {
        try
        {
            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumFileBytes) throw new InvalidDataException("CLI settings are too large.");
            var value = JsonSerializer.Deserialize<CliPreferences>(stream, JsonOptions) ??
                        throw new JsonException("Missing settings.");
            value.Normalize();
            return value;
        }
        catch (FileNotFoundException)
        {
            return new();
        }
        catch (DirectoryNotFoundException)
        {
            return new();
        }
    }

    public void Update(Action<CliPreferences> update, bool reset = false)
    {
        if (!TryUpdate(update, true, reset)) throw new IOException("CLI settings are busy.");
    }

    internal bool TryUpdate(Action<CliPreferences> update, bool waitForLock, bool reset = false)
    {
        var mutexName = "Local\\WinMon.Cli.Settings." +
                        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.ToUpperInvariant())));
        using var mutex = new Mutex(false, mutexName);
        var acquired = false;
        string? temporary = null;
        try
        {
            try
            {
                acquired = mutex.WaitOne(waitForLock ? TimeSpan.FromSeconds(2) : TimeSpan.Zero);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired) return false;
            CliPreferences preferences;
            try
            {
                preferences = reset ? new() : Read();
            }
            catch (JsonException)
            {
                File.Copy(Path, Path + ".invalid-" + Guid.NewGuid().ToString("N"));
                preferences = new();
            }

            update(preferences);
            preferences.Normalize();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            temporary = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, preferences, JsonOptions);
                if (stream.Length > MaximumFileBytes) throw new InvalidDataException("CLI settings are too large.");
                stream.Flush(true);
            }

            MoveIntoPlace(temporary, Path);
            return true;
        }
        finally
        {
            if (temporary is not null)
                try
                {
                    File.Delete(temporary);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

            if (acquired) mutex.ReleaseMutex();
        }
    }

    private static void MoveIntoPlace(string source, string destination)
    {
        for (var attempt = 0;; attempt++)
            try
            {
                File.Move(source, destination, true);
                return;
            }
            // A short-lived reader can briefly hold the replaced settings file open.
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && attempt < 4)
            {
                Thread.Sleep(25 << attempt);
            }
    }

    internal static bool IsSettingsError(Exception exception)
    {
        return exception is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or SecurityException or WaitHandleCannotBeOpenedException;
    }
}

public sealed class CliSettingsSession(CliSettingsStore store, InteractiveState state, Action warn)
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromMinutes(1);
    internal TimeProvider Clock { get; init; } = TimeProvider.System;
    private CliPreferences _observed = state.CapturePreferences();
    private CliPreferences? _before, _after;
    private long _changedAt;
    private long _failedAt;
    private TimeSpan _retryDelay;
    public bool Failed { get; private set; }

    public void Observe()
    {
        var next = state.CapturePreferences();
        if (CliPreferences.Serialize(next) == CliPreferences.Serialize(_observed)) return;
        _before ??= _observed;
        _after = _observed = next;
        _changedAt = Clock.GetTimestamp();
    }

    public void Flush(bool force = false)
    {
        if (_before is not { } before || _after is not { } after ||
            (!force && (Clock.GetElapsedTime(_changedAt) < SaveDelay ||
                        (Failed && Clock.GetElapsedTime(_failedAt) < _retryDelay)))) return;
        try
        {
            if (!store.TryUpdate(current => CliPreferences.Merge(before, after, current), force))
            {
                if (force) throw new IOException("CLI settings are busy.");
                _changedAt = Clock.GetTimestamp();
                return;
            }

            _before = _after = null;
            Failed = state.SettingsSaveFailed = false;
        }
        catch (Exception exception) when (CliSettingsStore.IsSettingsError(exception))
        {
            Trace.TraceWarning("CLI settings save failed: {0}", exception);
            _failedAt = Clock.GetTimestamp();
            _retryDelay = !Failed
                ? InitialRetryDelay
                : TimeSpan.FromTicks(Math.Min((_retryDelay * 2).Ticks, MaximumRetryDelay.Ticks));
            if (!Failed)
            {
                Failed = state.SettingsSaveFailed = true;
                warn();
            }
        }
    }
}
