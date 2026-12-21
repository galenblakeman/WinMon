using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;

namespace WinMon.MemorySpeedTest;

internal readonly record struct MemoryBandwidth(double Read, double Write, double Copy);

internal readonly record struct MemoryPass(MemoryBandwidth Bandwidth, double Latency);

internal static class MemoryBenchmark
{
    internal const int PassCount = 10;
    internal const int BufferMiB = 256;
    internal const int AllocationMiB = 2 * BufferMiB;
    private const int MiB = 1024 * 1024;
    private const int BufferLength = BufferMiB * MiB / sizeof(int);
    private const int BlockLength = 4 * MiB / sizeof(int);
    private const int CacheLineStride = 64 / sizeof(int);
    private const int LatencyReads = 1 << 20;
    private const int BatchReads = 1 << 12;

    internal static MemoryPass[] Run(IProgress<MemoryBandwidth> progress, CancellationToken token,
        Action? beforeLatencyPass = null)
    {
        token.ThrowIfCancellationRequested();
        // Leave headroom for WinMon and other processes, including under memory pressure.
        if (WindowsHardwareProbe.AvailablePhysicalMemory() is not { } available ||
            available < 4UL * AllocationMiB * MiB)
            throw new InsufficientMemoryException();

        var source = GC.AllocateUninitializedArray<int>(BufferLength);
        var destination = GC.AllocateUninitializedArray<int>(BufferLength);
        for (var offset = 0; offset < BufferLength; offset += BlockLength)
        {
            token.ThrowIfCancellationRequested();
            var block = source.AsSpan(offset, BlockLength);
            block.Fill(offset);
            destination.AsSpan(offset, BlockLength).Fill(~offset);
        }

        WarmUp(source, destination, token);
        var passes = new MemoryPass[PassCount];
        var bandwidth = new MemoryBandwidth[PassCount];
        for (var pass = 0; pass < PassCount; pass++)
        {
            bandwidth[pass] = new(Read(source, token), Write(destination, token), Copy(source, destination, token));
            progress.Report(bandwidth[pass]);
        }

        BuildAccessChain(source, token);
        var node = 0;
        _ = Latency(source, ref node, BatchReads, token);
        for (var pass = 0; pass < PassCount; pass++)
        {
            beforeLatencyPass?.Invoke();
            passes[pass] = new(bandwidth[pass], Latency(source, ref node, LatencyReads, token));
        }

        return passes;
    }

    private static void WarmUp(int[] source, int[] destination, CancellationToken token)
    {
        _ = Read(source, token);
        _ = Write(destination, token);
        _ = Copy(source, destination, token);
    }

    private static double Read(int[] source, CancellationToken token)
    {
        var sum0 = Vector<int>.Zero;
        var sum1 = Vector<int>.Zero;
        var sum2 = Vector<int>.Zero;
        var sum3 = Vector<int>.Zero;
        var start = Stopwatch.GetTimestamp();
        for (var offset = 0; offset < source.Length; offset += BlockLength)
        {
            token.ThrowIfCancellationRequested();
            var vectors = MemoryMarshal.Cast<int, Vector<int>>(source.AsSpan(offset, BlockLength));
            // Each 4 MiB block contains a whole number of four-vector groups.
            for (var i = 0; i < vectors.Length; i += 4)
            {
                sum0 += vectors[i];
                sum1 += vectors[i + 1];
                sum2 += vectors[i + 2];
                sum3 += vectors[i + 3];
            }
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        GC.KeepAlive(sum0 + sum1 + (sum2 + sum3));
        return Rate(source.Length, elapsed);
    }

    private static double Write(int[] destination, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        for (var offset = 0; offset < destination.Length; offset += BlockLength)
        {
            token.ThrowIfCancellationRequested();
            destination.AsSpan(offset, BlockLength).Fill(~offset);
        }

        return Rate(destination.Length, Stopwatch.GetElapsedTime(start));
    }

    private static double Copy(int[] source, int[] destination, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        for (var offset = 0; offset < source.Length; offset += BlockLength)
        {
            token.ThrowIfCancellationRequested();
            source.AsSpan(offset, BlockLength).CopyTo(destination.AsSpan(offset, BlockLength));
        }

        // Effective bandwidth includes the bytes read and the bytes written.
        return Rate(2 * source.Length, Stopwatch.GetElapsedTime(start));
    }

    private static double Rate(int elements, TimeSpan elapsed)
    {
        return elements * (double)sizeof(int) / (elapsed.TotalSeconds * 1e9);
    }

    internal static void BuildAccessChain(int[] buffer, CancellationToken token)
    {
        for (var offset = 0; offset < buffer.Length; offset += CacheLineStride)
        {
            if (offset % BlockLength == 0) token.ThrowIfCancellationRequested();
            buffer[offset] = offset;
        }

        // Sattolo's shuffle produces a single cycle visiting one slot per 64 bytes.
        var random = new Random(527);
        for (var offset = buffer.Length - CacheLineStride; offset > 0; offset -= CacheLineStride)
        {
            if (offset % BlockLength == 0) token.ThrowIfCancellationRequested();
            var other = random.Next(offset / CacheLineStride) * CacheLineStride;
            (buffer[offset], buffer[other]) = (buffer[other], buffer[offset]);
        }
    }

    private static double Latency(int[] buffer, ref int node, int reads, CancellationToken token)
    {
        var current = node;
        var start = Stopwatch.GetTimestamp();
        for (var offset = 0; offset < reads; offset += BatchReads)
        {
            token.ThrowIfCancellationRequested();
            for (var i = 0; i < BatchReads; i++)
                current = buffer[current];
        }

        var elapsed = Stopwatch.GetElapsedTime(start);
        node = current;
        return elapsed.TotalNanoseconds / reads;
    }
}
