using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace WinMon.DiskSpeed;

internal enum DiskTestPhase
{
    Write,
    Read
}

internal readonly record struct DiskTestSample(double Seconds, double MegabytesPerSecond);

internal readonly record struct DiskTestUpdate(DiskTestPhase Phase, DiskTestSample? Sample = null);

internal readonly record struct DiskTestResult(double ReadMegabytesPerSecond, double WriteMegabytesPerSecond);

internal static class DiskBenchmark
{
    internal const int BlockSize = 1024 * 1024;
    private const int BufferAlignment = 64 * 1024;
    private const uint GenericReadWrite = 0xC0000000;
    private const uint CreateNew = 1;
    private const uint DeleteOnClose = 0x04000000;
    private const uint OverlappedIo = 0x40000000;
    private const uint NoBuffering = 0x20000000;
    private const uint WriteThrough = 0x80000000;
    private const int IoPending = 997;

    internal static DiskTestResult Run(string directory, long bytes, IProgress<DiskTestUpdate> progress,
        CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (bytes % BlockSize != 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        token.ThrowIfCancellationRequested();

        RemoveAbandonedFolders(directory);
        // A new directory also supports volumes where standard users can create folders, but not root files.
        var scratch = Path.Combine(directory, $"WinMon-DiskTest-{Guid.NewGuid():N}");
        if (CreateDirectory(scratch, 0) == 0) throw new Win32Exception();
        try
        {
            return RunFile(Path.Combine(scratch, "benchmark.tmp"), bytes, progress, token);
        }
        finally
        {
            Directory.Delete(scratch);
        }
    }

    // A killed run leaves its folder: the file inside is delete-on-close, the folder is not. Only empty ones go.
    private static void RemoveAbandonedFolders(string directory)
    {
        try
        {
            foreach (var folder in Directory.EnumerateDirectories(directory, "WinMon-DiskTest-*"))
                try
                {
                    Directory.Delete(folder);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static DiskTestResult RunFile(string path, long bytes, IProgress<DiskTestUpdate> progress,
        CancellationToken token)
    {
        var allocation = Marshal.AllocHGlobal(BlockSize + BufferAlignment - 1);
        try
        {
            var buffer = (allocation + BufferAlignment - 1) & ~(BufferAlignment - 1);
            var data = RandomNumberGenerator.GetBytes(BlockSize);
            Marshal.Copy(data, 0, buffer, data.Length);

            token.ThrowIfCancellationRequested();
            using var file = CreateFile(path, GenericReadWrite, 0, 0, CreateNew,
                NoBuffering | WriteThrough | DeleteOnClose | OverlappedIo, 0);
            if (file.IsInvalid) throw new Win32Exception();

            progress.Report(new(DiskTestPhase.Write));
            var write = Measure(file, buffer, bytes, DiskTestPhase.Write, progress, token);

            progress.Report(new(DiskTestPhase.Read));
            var read = Measure(file, buffer, bytes, DiskTestPhase.Read, progress, token);
            token.ThrowIfCancellationRequested();
            return new(read, write);
        }
        finally
        {
            Marshal.FreeHGlobal(allocation);
        }
    }

    private static double Measure(SafeFileHandle file, nint buffer, long bytes, DiskTestPhase phase,
        IProgress<DiskTestUpdate> progress, CancellationToken token)
    {
        using var completed = new EventWaitHandle(false, EventResetMode.ManualReset);
        var operations = new DiskOperation[1];
        var pinned = GCHandle.Alloc(operations, GCHandleType.Pinned);
        try
        {
            return Measure(file, buffer, bytes, phase, progress, token,
                completed.SafeWaitHandle.DangerousGetHandle(), operations, pinned.AddrOfPinnedObject());
        }
        finally
        {
            pinned.Free();
        }
    }

    private static double Measure(SafeFileHandle file, nint buffer, long bytes, DiskTestPhase phase,
        IProgress<DiskTestUpdate> progress, CancellationToken token, nint completed, DiskOperation[] operations,
        nint operation)
    {
        var start = Stopwatch.GetTimestamp();
        var sampleStart = 0d;
        var sampleBytes = 0L;
        var elapsed = 0d;
        // Only one request is in flight. Keep its buffer and completion event alive until it retires.
        using var registration = token.UnsafeRegister(_ => CancelIoEx(file, operation), null);
        for (long offset = 0; offset < bytes; offset += BlockSize)
        {
            operations[0] = new DiskOperation(0, 0, offset, completed);
            token.ThrowIfCancellationRequested();
            var success = phase == DiskTestPhase.Write
                ? WriteFile(file, buffer, BlockSize, 0, operation)
                : ReadFile(file, buffer, BlockSize, 0, operation);
            if (success == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != IoPending)
                {
                    token.ThrowIfCancellationRequested();
                    throw new Win32Exception(error);
                }
            }

            // Cancellation may have raced submission, before Windows knew about this request.
            if (token.IsCancellationRequested) CancelIoEx(file, operation);
            if (GetOverlappedResult(file, operation, out var transferred, 1) == 0)
            {
                var error = Marshal.GetLastPInvokeError();
                token.ThrowIfCancellationRequested();
                throw new Win32Exception(error);
            }

            if (transferred != BlockSize) throw new IOException();

            elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            sampleBytes += transferred;
            if (elapsed - sampleStart < 0.075 && offset + BlockSize < bytes) continue;

            var rate = Rate(sampleBytes, elapsed - sampleStart);
            if (sampleStart == 0) progress.Report(new(phase, new(0, rate)));
            progress.Report(new(phase, new(elapsed, rate)));
            sampleStart = elapsed;
            sampleBytes = 0;
        }

        return Rate(bytes, elapsed);
    }

    private static double Rate(long bytes, double seconds)
    {
        return bytes / 1_000_000d / Math.Max(seconds, 1d / Stopwatch.Frequency);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern int CreateDirectory(string path, nint securityAttributes);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint shareMode, nint securityAttributes,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int WriteFile(SafeFileHandle file, nint buffer, uint count, nint transferred,
        nint overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int ReadFile(SafeFileHandle file, nint buffer, uint count, nint transferred, nint overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetOverlappedResult(SafeFileHandle file, nint overlapped, out uint transferred, int wait);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int CancelIoEx(SafeFileHandle file, nint overlapped);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DiskOperation(nint Internal, nint InternalHigh, long Offset, nint Event);
}