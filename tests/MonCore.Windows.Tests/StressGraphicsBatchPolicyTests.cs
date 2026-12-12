using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MonCore.Windows.Monitoring;
using NUnit.Framework;

namespace MonCore.Windows.Tests;

[TestFixture]
public sealed class StressGraphicsBatchPolicyTests
{
    [Test]
    public void RetiredWorkKeepsItsSubmittedPhaseAcrossTransitions()
    {
        using var fixture = new FakeGraphics();
        fixture.Graphics.DrawBatch(default, phase: WindowsStressPhase.Geometry);
        fixture.Graphics.DrawBatch(default, phase: WindowsStressPhase.Texture);
        fixture.Graphics.DrawBatch(default);
        fixture.Graphics.DrawBatch(default);
        fixture.Graphics.DrawBatch(default, phase: WindowsStressPhase.Texture);
        Assert.That(fixture.Graphics.CompletedPhasePixels(WindowsStressPhase.Geometry), Is.EqualTo(8L * 1536 * 864));
        Assert.That(fixture.Graphics.CompletedPhasePixels(WindowsStressPhase.Texture), Is.Zero);
        fixture.Graphics.DrawBatch(default);
        Assert.That(fixture.Graphics.CompletedPhasePixels(WindowsStressPhase.Texture), Is.EqualTo(8L * 1536 * 864));
    }

    [Test]
    [Category("Integration")]
    public void WithStressAdapter_RejectsAnUnknownAdapterWithoutCallingTheWorkload()
    {
        var called = false;
        var id = "unavailable-" + Guid.NewGuid().ToString("N");
        Assert.That(
            Assert.Throws<InvalidOperationException>(() => WindowsGpuMemory.WithStressAdapter(id, _ => called = true))!
                .Message,
            Is.EqualTo("The selected hardware graphics adapter is unavailable."));
        Assert.That(called, Is.False);
    }

    [TestCase(8, 8, true, 16)]
    [TestCase(64, 64, true, 64)]
    [TestCase(8, 8, false, 4)]
    [TestCase(1, 1, false, 1)]
    [TestCase(8, 4, false, 8)]
    public void AdjustBatchSize_AdaptsOnlyTheCurrentBatch(int current, int completed, bool fast, int expected)
    {
        var type = typeof(WindowsStressGraphics);
        var graphics = (WindowsStressGraphics)RuntimeHelpers.GetUninitializedObject(type);
        var size = type.GetField("_drawsPerBatch", BindingFlags.Instance | BindingFlags.NonPublic)!;
        size.SetValue(graphics, current);
        var batchType = type.GetNestedType("Batch", BindingFlags.NonPublic)!;
        var submittedAt = Stopwatch.GetTimestamp() + (fast ? 60 : -60) * Stopwatch.Frequency;
        var batch = Activator.CreateInstance(batchType, 0UL, submittedAt, completed)!;
        type.GetMethod("AdjustBatchSize", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(graphics, [batch]);
        Assert.That(size.GetValue(graphics), Is.EqualTo(expected));
    }

    [Test]
    public void DrawBatch_RecyclesCompletedQueriesAndCountsRetiredPixels()
    {
        using var fixture = new FakeGraphics();
        for (var i = 0; i < 4; i++) fixture.Graphics.DrawBatch(CancellationToken.None);
        Assert.That(fixture.Graphics.CompletedPixels, Is.Zero);
        fixture.Graphics.DrawBatch(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Draws, Is.EqualTo(40));
            Assert.That(fixture.Ends, Is.EqualTo(5));
            Assert.That(fixture.Flushes, Is.EqualTo(5));
            Assert.That(fixture.Polls, Is.EqualTo(1));
            Assert.That(fixture.Graphics.CompletedPixels, Is.EqualTo(8L * 1536 * 864));
        });
    }

    [Test]
    public void DrawBatch_CancelledBeforeSubmissionDoesNotUseContext()
    {
        using var fixture = new FakeGraphics();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        fixture.Graphics.DrawBatch(cancellation.Token);
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Draws, Is.Zero);
            Assert.That(fixture.Ends, Is.Zero);
            Assert.That(fixture.Flushes, Is.Zero);
            Assert.That(fixture.Graphics.CompletedPixels, Is.Zero);
        });
    }

    [Test]
    public void DrawBatch_FailedQueryDoesNotRetireOrSubmitAnotherBatch()
    {
        using var fixture = new FakeGraphics();
        for (var i = 0; i < 4; i++) fixture.Graphics.DrawBatch(CancellationToken.None);
        fixture.QueryResult = unchecked((int)0x80004005);
        Assert.Throws<COMException>(() => fixture.Graphics.DrawBatch(CancellationToken.None));
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Ends, Is.EqualTo(4));
            Assert.That(fixture.Flushes, Is.EqualTo(4));
            Assert.That(fixture.Graphics.CompletedPixels, Is.Zero);
        });
    }

    [Test]
    public void DrawBatch_RecyclesCompletedFences()
    {
        using var fixture = new FakeGraphics();
        fixture.EnableFence();
        for (var i = 0; i < 5; i++) fixture.Graphics.DrawBatch(CancellationToken.None);
        Assert.Multiple(() =>
        {
            Assert.That(fixture.Signals, Is.EqualTo(new ulong[] { 1, 2, 3, 4, 5 }));
            Assert.That(fixture.Flushes, Is.EqualTo(5));
            Assert.That(fixture.Graphics.CompletedPixels, Is.EqualTo(8L * 1536 * 864));
        });
    }

    [Test]
    public void DrawBatch_RejectsRemovedDeviceBeforeRetiringFence()
    {
        using var fixture = new FakeGraphics();
        fixture.EnableFence();
        for (var i = 0; i < 4; i++) fixture.Graphics.DrawBatch(CancellationToken.None);
        fixture.CompletedFence = ulong.MaxValue;
        Assert.Throws<COMException>(() => fixture.Graphics.DrawBatch(CancellationToken.None));
        Assert.That(fixture.Signals, Has.Count.EqualTo(4));
        Assert.That(fixture.Graphics.CompletedPixels, Is.Zero);
    }

    [Test]
    public void DrawBatch_WaitsForAnIncompleteFenceBeforeRetiring()
    {
        using var fixture = new FakeGraphics();
        fixture.EnableFence();
        fixture.CompletedFence = 0;
        for (var i = 0; i < 5; i++) fixture.Graphics.DrawBatch(CancellationToken.None);
        Assert.That(fixture.FenceEvents, Is.EqualTo(new ulong[] { 1 }));
        Assert.That(fixture.Signals, Has.Count.EqualTo(5));
        Assert.That(fixture.Graphics.CompletedPixels, Is.EqualTo(8L * 1536 * 864));
    }

    [Test]
    public void CapturePreview_WaitsForCopyAndConvertsMappedPixels()
    {
        using var fixture = new FakeGraphics();
        fixture.EnablePreview();
        Assert.That(fixture.Graphics.CapturePreview(1, out var first), Is.False);
        Assert.That(first, Is.Empty);
        Assert.That(fixture.Graphics.CapturePreview(2, out var second), Is.False);
        Assert.That(second, Is.Empty);
        fixture.MapResult = unchecked((int)0x887A000A);
        Assert.That(fixture.Graphics.CapturePreview(3, out var pending), Is.False);
        Assert.That(pending, Is.Empty);
        Assert.That(fixture.Unmaps, Is.Zero);
        fixture.MapResult = 0;
        Assert.That(fixture.Graphics.CapturePreview(4, out var image), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(image, Has.Length.EqualTo(WindowsStressGraphics.PreviewBytes));
            Assert.That(BitConverter.ToUInt32(image, 0), Is.EqualTo(0x00112233u));
            Assert.That(BitConverter.ToUInt32(image, image.Length - 4), Is.EqualTo(0x00112233u));
            Assert.That(fixture.Maps, Is.EqualTo(2));
            Assert.That(fixture.Unmaps, Is.EqualTo(1));
            Assert.That(fixture.Copies, Is.EqualTo(2));
            Assert.That(fixture.Scenes, Is.EqualTo(new float[] { 1, 2, 3, 4 }));
        });
    }

    [Test]
    public void CapturePreview_MapFailurePropagatesWithoutUnmapping()
    {
        using var fixture = new FakeGraphics();
        fixture.EnablePreview();
        fixture.Graphics.CapturePreview(1, out _);
        fixture.Graphics.CapturePreview(2, out _);
        fixture.MapResult = unchecked((int)0x80004005);
        Assert.Throws<COMException>(() => fixture.Graphics.CapturePreview(3, out _));
        Assert.That(fixture.Unmaps, Is.Zero);
        Assert.That(fixture.Copies, Is.EqualTo(1));
    }

    [TestCase(1, 0, false, 0)]
    [TestCase(2, 0, false, 1)]
    [TestCase(0, -1, false, 2)]
    [TestCase(0, 0, true, 1)]
    public void TryCreateFence_HandlesInterfaceAndCreationResults(int failedQuery, int createResult,
        bool expected, int releases)
    {
        using var fixture = new FakeGraphics { FailedQuery = failedQuery, CreateFenceResult = createResult };
        fixture.EnableFenceCreation();
        var method =
            typeof(WindowsStressGraphics).GetMethod("TryCreateFence", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.That(method.Invoke(fixture.Graphics, null), Is.EqualTo(expected));
        Assert.That(fixture.Releases, Is.EqualTo(releases));
        Assert.That(fixture.Interfaces[0], Is.EqualTo(new Guid("8ffde202-a0e7-45df-9e01-e837801b5ea0")));
        if (failedQuery != 1)
            Assert.That(fixture.Interfaces[1], Is.EqualTo(new Guid("917600da-f58c-4c33-98d8-3e15b390fa24")));
        if (failedQuery == 0)
            Assert.That(fixture.CreatedFenceId, Is.EqualTo(new Guid("affde9d1-1df7-4bb7-8a34-0f46251dab80")));
    }

    private sealed class FakeGraphics : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Draw(IntPtr context, uint count, uint start);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void End(IntPtr context, IntPtr query);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetData(IntPtr context, IntPtr query, IntPtr result, uint size, uint flags);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Flush(IntPtr context);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate ulong Completed(IntPtr fence);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Signal(IntPtr context, IntPtr fence, ulong value);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetEvent(IntPtr fence, ulong value, IntPtr handle);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int Map(IntPtr context, IntPtr resource, uint subresource, uint mode, uint flags,
            IntPtr mapped);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Unmap(IntPtr context, IntPtr resource, uint subresource);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Copy(IntPtr context, IntPtr destination, IntPtr source);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate void Update(IntPtr context, IntPtr resource, uint subresource, IntPtr box, IntPtr data,
            uint row, uint depth);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int QueryInterface(IntPtr self, in Guid id, out IntPtr result);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate uint Release(IntPtr self);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int CreateFence(IntPtr device, ulong initial, uint flags, IntPtr id, IntPtr result);

        private readonly IntPtr _table = Marshal.AllocHGlobal(148 * IntPtr.Size);
        private readonly IntPtr _context = Marshal.AllocHGlobal(IntPtr.Size);
        private readonly Draw _draw;
        private readonly End _end;
        private readonly GetData _getData;
        private readonly Flush _flush;
        private readonly Completed _completed;
        private readonly Signal _signal;
        private readonly SetEvent _setEvent;
        private readonly Map _map;
        private readonly Unmap _unmap;
        private readonly Copy _copy;
        private readonly Update _update;
        private readonly QueryInterface _queryInterface;
        private readonly Release _release;
        private readonly CreateFence _createFence;
        private readonly AutoResetEvent _event = new(true);
        private IntPtr _pixels;
        private const int RowPitch = 1536 * sizeof(uint) + 64;
        public WindowsStressGraphics Graphics { get; }
        public int Draws { get; private set; }
        public int Ends { get; private set; }
        public int Polls { get; private set; }
        public int Flushes { get; private set; }
        public int QueryResult { get; set; }
        public ulong CompletedFence { get; set; } = ulong.MaxValue - 1;
        public List<ulong> Signals { get; } = [];
        public List<ulong> FenceEvents { get; } = [];
        public int MapResult { get; set; }
        public int Maps { get; private set; }
        public int Unmaps { get; private set; }
        public int Copies { get; private set; }
        public List<float> Scenes { get; } = [];
        public int FailedQuery { get; init; }
        public int CreateFenceResult { get; init; }
        public int Releases { get; private set; }
        public List<Guid> Interfaces { get; } = [];
        public Guid CreatedFenceId { get; private set; }

        public FakeGraphics()
        {
            _draw = (_, _, _) => Draws++;
            _end = (_, _) => Ends++;
            _getData = (_, _, result, _, _) =>
            {
                Polls++;
                Marshal.WriteInt32(result, 1);
                return QueryResult;
            };
            _flush = _ => Flushes++;
            _completed = _ => CompletedFence;
            _signal = (_, _, value) =>
            {
                Signals.Add(value);
                return 0;
            };
            _setEvent = (_, value, _) =>
            {
                FenceEvents.Add(value);
                return 0;
            };
            _map = (_, _, _, _, _, mapped) =>
            {
                Maps++;
                if (MapResult == 0)
                {
                    Marshal.WriteIntPtr(mapped, _pixels);
                    Marshal.WriteInt32(mapped, IntPtr.Size, RowPitch);
                    Marshal.WriteInt32(mapped, IntPtr.Size + sizeof(uint), 0);
                }

                return MapResult;
            };
            _unmap = (_, _, _) => Unmaps++;
            _copy = (_, _, _) => Copies++;
            _update = (_, _, _, _, data, _, _) => Scenes.Add(Marshal.PtrToStructure<float>(data));
            _queryInterface = (IntPtr _, in Guid id, out IntPtr result) =>
            {
                Interfaces.Add(id);
                result = Interfaces.Count == FailedQuery ? IntPtr.Zero : _context;
                return result == IntPtr.Zero ? unchecked((int)0x80004002) : 0;
            };
            _release = _ =>
            {
                Releases++;
                return 1;
            };
            _createFence = (_, _, _, id, result) =>
            {
                CreatedFenceId = Marshal.PtrToStructure<Guid>(id);
                if (CreateFenceResult >= 0) Marshal.WriteIntPtr(result, _context);
                return CreateFenceResult;
            };
            for (var i = 0; i < 148; i++) Marshal.WriteIntPtr(_table, i * IntPtr.Size, IntPtr.Zero);
            Marshal.WriteIntPtr(_table, 0, Marshal.GetFunctionPointerForDelegate(_queryInterface));
            Marshal.WriteIntPtr(_table, 2 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_release));
            Marshal.WriteIntPtr(_table, 8 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_completed));
            Marshal.WriteIntPtr(_table, 9 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_setEvent));
            Marshal.WriteIntPtr(_table, 13 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_draw));
            Marshal.WriteIntPtr(_table, 14 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_map));
            Marshal.WriteIntPtr(_table, 15 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_unmap));
            Marshal.WriteIntPtr(_table, 28 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_end));
            Marshal.WriteIntPtr(_table, 29 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_getData));
            Marshal.WriteIntPtr(_table, 47 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_copy));
            Marshal.WriteIntPtr(_table, 48 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_update));
            Marshal.WriteIntPtr(_table, 68 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_createFence));
            Marshal.WriteIntPtr(_table, 111 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_flush));
            Marshal.WriteIntPtr(_table, 147 * IntPtr.Size, Marshal.GetFunctionPointerForDelegate(_signal));
            Marshal.WriteIntPtr(_context, _table);
            var type = typeof(WindowsStressGraphics);
            Graphics = (WindowsStressGraphics)RuntimeHelpers.GetUninitializedObject(type);
            type.GetField("_context", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics, _context);
            type.GetField("_drawsPerBatch", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics, 8);
            type.GetField("_batchQueries", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics,
                new IntPtr[4]);
            var batch = type.GetNestedType("Batch", BindingFlags.NonPublic)!;
            type.GetField("_batches", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics,
                Array.CreateInstance(batch, 4));
        }

        public void EnableFenceCreation()
        {
            typeof(WindowsStressGraphics).GetField("_device", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(
                Graphics, _context);
        }

        public void EnablePreview()
        {
            var pixels = new byte[RowPitch * 864];
            for (var index = 0; index < pixels.Length; index += 4)
            {
                pixels[index] = 0x11;
                pixels[index + 1] = 0x22;
                pixels[index + 2] = 0x33;
                pixels[index + 3] = 0xff;
            }

            _pixels = Marshal.AllocHGlobal(pixels.Length);
            Marshal.Copy(pixels, 0, _pixels, pixels.Length);
        }

        public void EnableFence()
        {
            var type = typeof(WindowsStressGraphics);
            type.GetField("_fence", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics, _context);
            type.GetField("_fenceContext", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Graphics, _context);
            type.GetField("_batchCompleted", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Graphics, _event);
            type.GetField("_batchWait", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(Graphics,
                new[] { _event, CancellationToken.None.WaitHandle });
        }

        public void Dispose()
        {
            var createdEvent =
                typeof(WindowsStressGraphics).GetField("_batchCompleted",
                    BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Graphics) as AutoResetEvent;
            if (createdEvent is not null && !ReferenceEquals(createdEvent, _event)) createdEvent.Dispose();
            Marshal.FreeHGlobal(_context);
            Marshal.FreeHGlobal(_table);
            Marshal.FreeHGlobal(_pixels);
            _event.Dispose();
            GC.KeepAlive(_draw);
            GC.KeepAlive(_end);
            GC.KeepAlive(_getData);
            GC.KeepAlive(_flush);
            GC.KeepAlive(_completed);
            GC.KeepAlive(_signal);
            GC.KeepAlive(_setEvent);
            GC.KeepAlive(_map);
            GC.KeepAlive(_unmap);
            GC.KeepAlive(_copy);
            GC.KeepAlive(_update);
            GC.KeepAlive(_queryInterface);
            GC.KeepAlive(_release);
            GC.KeepAlive(_createFence);
        }
    }
}
