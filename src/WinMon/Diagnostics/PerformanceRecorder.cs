using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MonCore.Monitoring;
using MonCore.Windows.Diagnostics;

namespace WinMon.Diagnostics;

internal enum PerformanceRecordingState
{
    Idle,
    Starting,
    Recording,
    Stopping,
    Complete,
    Incomplete
}

internal enum PerformanceStopReason
{
    User,
    Deadline,
    FileLimit,
    Exit,
    WriteFailure,
    FinalizationTimeout
}

internal readonly record struct PerformanceRecordingStatus(
    PerformanceRecordingState State,
    TimeSpan Elapsed,
    long DroppedRecords,
    PerformanceStopReason? Reason,
    string? Folder);

/// <summary>Owns one opt-in desktop performance recording and its independent file writer.</summary>
internal sealed partial class PerformanceRecorder : IMonitorPerformanceLog
{
    private const int DefaultFileLimit = 8 * 1024 * 1024;
    private const int DefaultQueueLimit = 1024;
    private const int RetainedFiles = 4;
    private const int FooterReserve = 512;
    private const string FilePrefix = "performance-";
    private const string FileStampFormat = "yyyyMMdd'T'HHmmssfffffff'Z'";
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private readonly Func<string> _prepareFolder;
    private readonly Func<string, Stream> _openFile;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _duration;
    private readonly TimeSpan _finalizationBudget;
    private readonly int _fileLimit;
    private readonly int _queueLimit;
    private Recording? _current;
    private Recording? _active;
    private long _nextGeneration;
    private bool _closing;
    private string? _folder;
    private PerformanceRecordingStatus _last;

    internal PerformanceRecorder(TimeSpan interval, Func<string>? prepareFolder = null,
        TimeSpan? duration = null, int fileLimit = DefaultFileLimit, int queueLimit = DefaultQueueLimit,
        Func<string, Stream>? openFile = null, TimeSpan? finalizationBudget = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(fileLimit, FooterReserve);
        _interval = interval;
        _prepareFolder = prepareFolder ?? PrepareAppFolder;
        _openFile = openFile ?? (path => new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        _duration = duration ?? TimeSpan.FromMinutes(30);
        _fileLimit = fileLimit;
        _queueLimit = queueLimit;
        _finalizationBudget = finalizationBudget ?? TimeSpan.FromSeconds(2);
    }

    private static string PrepareAppFolder()
    {
        return LogDirectories.PreparePerformancePath(DiagnosticLog.AppFolder);
    }

    public long ActiveGeneration => Volatile.Read(ref _active)?.Generation ?? 0;

    internal Task<string> ResolveFolderAsync()
    {
        return Task.Run(_prepareFolder);
    }

    internal PerformanceRecordingStatus GetStatus()
    {
        lock (_gate)
        {
            if (_current is not { } run) return _last;
            var reason = run.Reason;
            var state = reason.HasValue ? PerformanceRecordingState.Stopping :
                run.ActiveAt.HasValue ? PerformanceRecordingState.Recording : PerformanceRecordingState.Starting;
            return new(state, Elapsed(run), Interlocked.Read(ref run.Dropped), reason, _folder);
        }
    }

    internal async Task<bool> StartAsync()
    {
        Recording run;
        lock (_gate)
        {
            if (_closing || _current is not null) return false;
            _current = run = new Recording(Interlocked.Increment(ref _nextGeneration), _queueLimit);
            run.Writer = Task.Run(() => WriteAsync(run));
        }

        try
        {
            return await run.Ready.Task.WaitAsync(_finalizationBudget).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            End(run, PerformanceStopReason.FinalizationTimeout);
            return false;
        }
    }

    internal async Task<bool> StopAsync(PerformanceStopReason reason)
    {
        Recording? run;
        lock (_gate)
        {
            if (reason == PerformanceStopReason.Exit) _closing = true;
            run = _current;
            if (run is null) return true;
            EndLocked(run, reason);
        }

        try
        {
            return await run.Writer.WaitAsync(_finalizationBudget).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_current, run)) run.Reason = PerformanceStopReason.FinalizationTimeout;
            }

            return false;
        }
    }

    private void End(Recording run, PerformanceStopReason reason)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_current, run)) EndLocked(run, reason);
        }
    }

    private void EndLocked(Recording run, PerformanceStopReason reason)
    {
        if (run.Reason.HasValue) return;
        Volatile.Write(ref _active, null);
        run.Reason = reason;
        run.StoppedAt = Stopwatch.GetTimestamp();
        run.Queue.Writer.TryComplete();
        run.Ready.TrySetResult(false);
    }

    private async Task<bool> WriteAsync(Recording run)
    {
        var complete = false;
        try
        {
            var folder = _prepareFolder();
            var leasePath = Path.Combine(folder, "writer.lock");
            if (Path.Exists(leasePath) && (File.GetAttributes(leasePath) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Untrusted performance writer lease.");
            using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
            Prune(folder);
            var utc = DateTimeOffset.UtcNow;
            var stamp = utc.ToString(FileStampFormat, CultureInfo.InvariantCulture);
            var path = Path.Combine(folder, $"{FilePrefix}{stamp}-{run.Id:N}.jsonl");
            var startedAt = Stopwatch.GetTimestamp();
            var header = JsonSerializer.SerializeToUtf8Bytes(new
            {
                kind = "header", schemaVersion = 1, winMonVersion = AppInfo.Version,
                startUtc = utc, sessionId = run.Id, sampleIntervalMs = _interval.TotalMilliseconds,
                durationLimitMs = _duration.TotalMilliseconds, fileLimitBytes = _fileLimit,
                queueLimit = _queueLimit, retainedFiles = RetainedFiles
            });
            if (header.Length + 1 + FooterReserve > _fileLimit)
                throw new IOException("The performance log file limit is too small for its header and footer.");

            using var file = _openFile(path);
            WriteLine(file, header);
            file.Flush();

            using var deadline = new Timer(_ => End(run, PerformanceStopReason.Deadline), null,
                Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            lock (_gate)
            {
                _folder = folder;
                if (!run.Reason.HasValue)
                {
                    run.GcBaseline = GcDelta.Totals();
                    run.ActiveAt = Stopwatch.GetTimestamp();
                    run.DeadlineAt = run.ActiveAt.Value + (long)(_duration.TotalSeconds * Stopwatch.Frequency);
                    deadline.Change(_duration, Timeout.InfiniteTimeSpan);
                    Volatile.Write(ref _active, run);
                    run.Ready.TrySetResult(true);
                }
            }

            var (written, finalDropped) =
                await DrainAsync(run, file, startedAt, header.Length + 1).ConfigureAwait(false);
            PerformanceStopReason reason;
            lock (_gate)
            {
                reason = run.Reason ?? PerformanceStopReason.WriteFailure;
            }

            WriteLine(file, JsonSerializer.SerializeToUtf8Bytes(new
            {
                kind = "footer", reason = reason.ToString(), recordsWritten = written,
                droppedRecords = finalDropped, recordsOmittedAtLimit = run.OmittedAtLimit
            }));
            file.Flush();
            complete = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            complete = false;
            Trace.TraceWarning("PerformanceRecording.StorageFailure: {0}", ex);
        }
        finally
        {
            lock (_gate)
            {
                EndLocked(run, PerformanceStopReason.WriteFailure);
                if (!complete && run.Reason != PerformanceStopReason.FinalizationTimeout)
                    run.Reason = PerformanceStopReason.WriteFailure;
                complete &= run.Reason is not PerformanceStopReason.FinalizationTimeout;
                _last = new(complete ? PerformanceRecordingState.Complete : PerformanceRecordingState.Incomplete,
                    Elapsed(run), Interlocked.Read(ref run.Dropped), run.Reason, _folder);
                _current = null;
            }
        }

        return complete;
    }

    private async Task<(long Written, long Dropped)> DrainAsync(Recording run, Stream file, long startedAt, int bytes)
    {
        long written = 0;
        var reader = run.Queue.Reader;
        using var flushTimer = new PeriodicTimer(FlushInterval);
        var flush = flushTimer.WaitForNextTickAsync().AsTask();
        var dirty = false;

        while (true)
        {
            var ready = reader.WaitToReadAsync().AsTask();
            while (!ready.IsCompleted)
            {
                if (await Task.WhenAny(ready, flush).ConfigureAwait(false) != flush) break;
                if (dirty) file.Flush();
                dirty = false;
                flush = flushTimer.WaitForNextTickAsync().AsTask();
            }

            if (!await ready.ConfigureAwait(false)) break;
            while (reader.TryRead(out var record))
            {
                var line = record.Serialize(startedAt, Interlocked.Read(ref run.Dropped));
                if (bytes + line.Length + 1 + FooterReserve > _fileLimit)
                {
                    End(run, PerformanceStopReason.FileLimit);
                    run.OmittedAtLimit++;
                    while (reader.TryRead(out _)) run.OmittedAtLimit++;
                    return (written, Interlocked.Read(ref run.Dropped));
                }

                WriteLine(file, line);
                bytes += line.Length + 1;
                written++;
                dirty = true;
                if (!flush.IsCompleted) continue;
                file.Flush();
                dirty = false;
                flush = flushTimer.WaitForNextTickAsync().AsTask();
            }
        }

        return (written, Interlocked.Read(ref run.Dropped));
    }

    private static void WriteLine(Stream file, byte[] utf8)
    {
        file.Write(utf8);
        file.WriteByte((byte)'\n');
    }

    private static TimeSpan Elapsed(Recording run)
    {
        return run.ActiveAt is { } active
            ? Stopwatch.GetElapsedTime(active, run.StoppedAt ?? Stopwatch.GetTimestamp())
            : TimeSpan.Zero;
    }

    private static void Prune(string folder)
    {
        var files = Directory.EnumerateFiles(folder, $"{FilePrefix}*.jsonl")
            .Where(IsRecordingFile)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
            .Skip(RetainedFiles - 1);
        foreach (var path in files) File.Delete(path);
    }

    private static bool IsRecordingFile(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).AsSpan();
        var stampLength = FileStampFormat.Length - 4; // Two literal delimiters in the date format.
        return name.Length == FilePrefix.Length + stampLength + 1 + 32 &&
               name.StartsWith(FilePrefix, StringComparison.Ordinal) && name[FilePrefix.Length + stampLength] == '-' &&
               DateTime.TryParseExact(name.Slice(FilePrefix.Length, stampLength), FileStampFormat,
                   CultureInfo.InvariantCulture, DateTimeStyles.None, out _) &&
               Guid.TryParseExact(name[(FilePrefix.Length + stampLength + 1)..], "N", out _) &&
               (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;
    }

    private sealed class Recording(long generation, int queueLimit)
    {
        public long Generation { get; } = generation;
        public Guid Id { get; } = Guid.NewGuid();
        public TaskCompletionSource<bool> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Channel<QueuedObservation> Queue { get; } = Channel.CreateBounded<QueuedObservation>(
            new BoundedChannelOptions(queueLimit) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

        public Task<bool> Writer { get; set; } = Task.FromResult(false);
        public long? ActiveAt;
        public long DeadlineAt;
        public long? StoppedAt;
        public long Dropped;
        public long OmittedAtLimit;
        public PerformanceStopReason? Reason;
        public GcDelta GcBaseline;

        public GcDelta TakeGcDelta()
        {
            var now = GcDelta.Totals();
            var delta = now.Since(GcBaseline);
            GcBaseline = now;
            return delta;
        }
    }
}