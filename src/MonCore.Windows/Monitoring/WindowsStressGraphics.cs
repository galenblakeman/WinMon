using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MonCore.Windows.Monitoring;

/// <summary>Draws a bounded batch to an offscreen render target on one hardware adapter.</summary>
public sealed unsafe partial class WindowsStressGraphics : IDisposable
{
    public const int PreviewWidth = 512;
    public const int PreviewHeight = 288;
    public const int PreviewBytes = PreviewWidth * PreviewHeight * sizeof(uint);
    private const int PreviewScale = 3;
    private const int Width = PreviewWidth * PreviewScale;
    private const int Height = PreviewHeight * PreviewScale;
    private const int MaxQueuedBatches = 4;
    private const int MaxDrawsPerBatch = 64;
    private static readonly TimeSpan BatchTimeout = TimeSpan.FromSeconds(5);
    private const int DeviceHung = unchecked((int)0x887A0006);
    private const int StillDrawing = unchecked((int)0x887A000A);
    private readonly nint[] _batchQueries = new nint[MaxQueuedBatches];
    private readonly Batch[] _batches = new Batch[MaxQueuedBatches];
    internal nint _device;
    private nint _context, _texture, _target, _vertex, _pixel, _staging, _scene;
    internal nint _fence, _fenceContext;
    private nint _geometryVertex, _geometryPixel, _texturePixel, _workTexture, _workView;
    private long[]? _phasePixels;
    private int _textureSize = 4096;
    internal AutoResetEvent? _batchCompleted;
    internal WaitHandle[]? _batchWait;
    private ulong _submitted;
    internal int _drawsPerBatch = 8;
    private int _nextQuery, _queuedBatches;
    private bool _hasScene, _previewPending;
    private long _completedPixels;

    /// <summary>Work retired from the queue within the configured measurement window.</summary>
    public long CompletedPixels => _completedPixels;

    public long TextureBytes => _workTexture == 0 ? 0 : (long)_textureSize * _textureSize * 4;

    public long CompletedPhasePixels(WindowsStressPhase phase) => _phasePixels?[(int)phase] ?? 0;

    /// <summary>Check for a hardware adapter with a feature level that can run both workload shaders.</summary>
    public static bool SupportsAdapter(string adapterId)
    {
        var supported = false;
        try
        {
            WindowsGpuMemory.WithStressAdapter(adapterId, adapter =>
            {
                var levels = stackalloc int[] { 0xb000, 0xa100, 0xa000 }; // D3D feature levels 11.0, 10.1 and 10.0
                supported = ProbeDevice(adapter, 0, 0, 0, (nint)levels, 3, 7, 0, out var featureLevel, 0) >= 0 &&
                            featureLevel >= 0xa000;
            });
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException
                                       or DllNotFoundException)
        {
            Trace.TraceWarning("Direct3D hardware probe failed: {0}", ex);
        }

        return supported;
    }

    /// <summary>Wraps an existing device context, so tests can drive the batch queue with a fake one.</summary>
    internal WindowsStressGraphics(nint context)
    {
        _context = context;
    }

    public WindowsStressGraphics(string adapterId, WindowsStressPhase workload = WindowsStressPhase.Shader)
    {
        try
        {
            WindowsGpuMemory.WithStressAdapter(adapterId, adapter =>
                Marshal.ThrowExceptionForHR(CreateDevice(adapter, 0, 0, 0, 0, 0, 7, out _device, 0, out _context)));

            // ID3D11Device and ID3D11DeviceContext slots follow their SDK C vtable declarations.
            var texture = new TextureDescription
            {
                Width = Width, Height = Height, MipLevels = 1, ArraySize = 1, Format = 28,
                SampleCount = 1, BindFlags = 0x20
            };
            var createTexture =
                (delegate* unmanaged[Stdcall]<nint, TextureDescription*, nint, nint*, int>)Slot(_device, 5);
            nint handle = 0;
            Check(createTexture(_device, &texture, 0, &handle));
            _texture = handle;
            texture.Usage = 3; // D3D11_USAGE_STAGING
            texture.BindFlags = 0;
            texture.CpuAccessFlags = 0x20000; // D3D11_CPU_ACCESS_READ
            handle = 0;
            Check(createTexture(_device, &texture, 0, &handle));
            _staging = handle;

            var buffer = stackalloc uint[6] { 16, 0, 4, 0, 0, 0 }; // D3D11_BUFFER_DESC, constant buffer
            handle = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, nint, nint*, int>)Slot(_device, 3))(
                _device, buffer, 0, &handle));
            _scene = handle;
            ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 16))(_context, 0, 1, &handle);

            var createTarget = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_device, 9);
            Check(createTarget(_device, _texture, 0, &handle));
            _target = handle;
            _vertex = CreateShader(12, "vs", "vs_4_0");
            _pixel = CreateShader(15, "ps", "ps_4_0");
            if (workload != WindowsStressPhase.Shader)
            {
                handle = _scene;
                ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 7))(_context, 0, 1, &handle);
                _geometryVertex = CreateShader(12, "geometryVs", "vs_4_0");
                _geometryPixel = CreateShader(15, "geometryPs", "ps_4_0");
                _texturePixel = CreateShader(15, "texturePs", "ps_4_0");
                if (workload != WindowsStressPhase.Geometry) CreateWorkTexture(adapterId);
            }
            if (!TryCreateFence()) CreateBatchQueries();

            handle = _target;
            var viewport = new Viewport(0, 0, Width, Height, 0, 1);
            ((delegate* unmanaged[Stdcall]<nint, uint, nint*, nint, void>)Slot(_context, 33))(_context, 1, &handle, 0);
            ((delegate* unmanaged[Stdcall]<nint, uint, Viewport*, void>)Slot(_context, 44))(_context, 1, &viewport);
            ((delegate* unmanaged[Stdcall]<nint, uint, void>)Slot(_context, 24))(_context, 4); // triangle list
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, _vertex, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, _pixel, 0, 0);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Sample the actual offscreen render without waiting for the GPU to finish a copy.</summary>
    public bool CapturePreview(float seconds, out byte[] frame)
    {
        frame = [];
        if (_previewPending)
        {
            var map =
                (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, MappedTexture*, int>)Slot(_context, 14);
            MappedTexture mapped;
            var result = map(_context, _staging, 0, 1, 0x100000, &mapped); // READ, DO_NOT_WAIT
            if (result != StillDrawing)
            {
                Check(result);
                try
                {
                    frame = new byte[PreviewBytes];
                    var pixels = MemoryMarshal.Cast<byte, uint>(frame.AsSpan());
                    for (var y = 0; y < PreviewHeight; y++)
                    {
                        var top = (uint*)((byte*)mapped.Data + y * PreviewScale * mapped.RowPitch);
                        var bottom = (uint*)((byte*)top + (PreviewScale - 1) * mapped.RowPitch);
                        for (var x = 0; x < PreviewWidth; x++)
                        {
                            var left = x * PreviewScale;
                            var right = left + PreviewScale - 1;
                            var rgba = AveragePixels(AveragePixels(top[left], top[right]),
                                AveragePixels(bottom[left], bottom[right]));
                            pixels[y * PreviewWidth + x] =
                                ((rgba & 0xff) << 16) | (rgba & 0xff00) | ((rgba >> 16) & 0xff);
                        }
                    }
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(_context, 15))(_context, _staging, 0);
                }
            }
        }

        // The first call initializes the scene. Later calls copy the previously rendered image.
        if (_hasScene && (!_previewPending || frame.Length != 0))
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(_context, 47))(_context, _staging, _texture);
            _previewPending = true;
        }

        _hasScene = true;
        var scene = stackalloc float[4] { seconds, 0, 0, 0 };
        ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, float*, uint, uint, void>)Slot(_context, 48))(
            _context, _scene, 0, 0, scene, 0, 0);
        return frame.Length != 0;
    }

    private static uint AveragePixels(uint left, uint right)
    {
        return (left & right) + (((left ^ right) & 0xfefefefe) >> 1);
    }

    public void DrawBatch(CancellationToken token, long measureFrom = 0, long measureUntil = long.MaxValue,
        WindowsStressPhase phase = WindowsStressPhase.Shader)
    {
        // Recycle only the oldest completed slot, keeping later draws in flight.
        var oldest = _batches[_nextQuery];
        if (_queuedBatches == MaxQueuedBatches)
        {
            if (_fence == 0)
            {
                WaitForBatch(_batchQueries[_nextQuery], token);
            }
            else
            {
                WaitForFence(oldest.Signal, token);
                AdjustBatchSize(oldest);
            }
        }

        if (token.IsCancellationRequested) return;

        var submittedAt = Stopwatch.GetTimestamp();
        if (_queuedBatches == MaxQueuedBatches && oldest.SubmittedAt >= measureFrom && submittedAt <= measureUntil)
        {
            var pixels = (long)oldest.Draws * Width * Height;
            _completedPixels += pixels;
            (_phasePixels ??= new long[3])[(int)oldest.Phase] += pixels;
        }
        if (_geometryVertex != 0)
        {
            var vertex = phase == WindowsStressPhase.Geometry ? _geometryVertex : _vertex;
            var pixel = phase switch
            {
                WindowsStressPhase.Geometry => _geometryPixel,
                WindowsStressPhase.Texture => _texturePixel,
                _ => _pixel
            };
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 11))(_context, vertex, 0, 0);
            ((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, void>)Slot(_context, 9))(_context, pixel, 0, 0);
        }
        var draw = (delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(_context, 13);
        var draws = 0;
        for (; draws < _drawsPerBatch && !token.IsCancellationRequested; draws++)
            draw(_context, phase == WindowsStressPhase.Geometry ? 256u * 144 * 6 : 3u, 0);

        if (_fence == 0)
            ((delegate* unmanaged[Stdcall]<nint, nint, void>)Slot(_context, 28))(_context, _batchQueries[_nextQuery]);
        else
            Check(((delegate* unmanaged[Stdcall]<nint, nint, ulong, int>)Slot(_fenceContext, 147))(
                _fenceContext, _fence, ++_submitted)); // ID3D11DeviceContext4::Signal
        ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_context, 111))(_context);
        _batches[_nextQuery] = new Batch(_submitted, submittedAt, draws) { Phase = phase };
        _queuedBatches = Math.Min(_queuedBatches + 1, MaxQueuedBatches);
        _nextQuery = (_nextQuery + 1) % MaxQueuedBatches;
    }

    internal bool TryCreateFence()
    {
        var deviceId = new Guid("8ffde202-a0e7-45df-9e01-e837801b5ea0"); // ID3D11Device5
        if (Marshal.QueryInterface(_device, in deviceId, out var fenceDevice) < 0) return false;
        try
        {
            var contextId = new Guid("917600da-f58c-4c33-98d8-3e15b390fa24"); // ID3D11DeviceContext4
            if (Marshal.QueryInterface(_context, in contextId, out _fenceContext) < 0) return false;
            var fenceId = new Guid("affde9d1-1df7-4bb7-8a34-0f46251dab80"); // ID3D11Fence
            var create = (delegate* unmanaged[Stdcall]<nint, ulong, uint, Guid*, nint*, int>)Slot(fenceDevice, 68);
            nint fence = 0;
            if (create(fenceDevice, 0, 0, &fenceId, &fence) < 0)
            {
                Release(ref _fenceContext);
                return false;
            }

            _fence = fence;
            _batchCompleted = new AutoResetEvent(false);
            _batchWait = [_batchCompleted, CancellationToken.None.WaitHandle];
            return true;
        }
        finally
        {
            Release(ref fenceDevice);
        }
    }

    private void CreateBatchQueries()
    {
        var eventQuery = stackalloc uint[2] { 0, 0 }; // D3D11_QUERY_EVENT
        var createQuery = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Slot(_device, 24);
        for (var index = 0; index < _batchQueries.Length; index++)
        {
            nint query = 0;
            Check(createQuery(_device, eventQuery, &query));
            _batchQueries[index] = query;
        }
    }

    private void WaitForFence(ulong signal, CancellationToken token)
    {
        var completed = (delegate* unmanaged[Stdcall]<nint, ulong>)Slot(_fence, 8);
        var value = completed(_fence);
        if (value == ulong.MaxValue) Check(DeviceHung);
        if (value >= signal || token.IsCancellationRequested) return;

        var setEvent = (delegate* unmanaged[Stdcall]<nint, ulong, nint, int>)Slot(_fence, 9);
        Check(setEvent(_fence, signal, _batchCompleted!.SafeWaitHandle.DangerousGetHandle()));
        _batchWait![1] = token.WaitHandle;
        var wait = WaitHandle.WaitAny(_batchWait, BatchTimeout);
        if (wait == WaitHandle.WaitTimeout || completed(_fence) == ulong.MaxValue) Check(DeviceHung);
    }

    internal void AdjustBatchSize(Batch batch)
    {
        if (batch.Draws != _drawsPerBatch) return;
        // Grow work per flush when a fast adapter retires the queue quickly. Shrink on slower adapters
        // so preview copies and cancellation keep making progress through the bounded queue.
        var age = Stopwatch.GetElapsedTime(batch.SubmittedAt).TotalMilliseconds;
        if (age < 7) _drawsPerBatch = Math.Min(MaxDrawsPerBatch, _drawsPerBatch * 2);
        else if (age > 45) _drawsPerBatch = Math.Max(1, _drawsPerBatch / 2);
    }

    private void WaitForBatch(nint query, CancellationToken token)
    {
        var getData = (delegate* unmanaged[Stdcall]<nint, nint, int*, uint, uint, int>)Slot(_context, 29);
        var start = Stopwatch.GetTimestamp();
        while (!token.IsCancellationRequested)
        {
            var finished = 0;
            var result = getData(_context, query, &finished, sizeof(int), 1); // do not flush on each poll
            Check(result);
            if (result == 0 && finished != 0) return;
            if (Stopwatch.GetElapsedTime(start) > BatchTimeout) Check(DeviceHung);
            Thread.Sleep(1);
        }
    }

    /// <summary>Reserve at most one eighth of the remaining local budget, capped at 64 MiB.</summary>
    internal static int WorkTextureSize(ulong budget, ulong usage, int size)
    {
        var available = budget > usage ? budget - usage : 0;
        if (available < 32 * 1024 * 1024) throw new InvalidOperationException("Insufficient GPU memory budget.");
        while (size > 1024 && (ulong)size * (ulong)size * 4 > available / 8) size /= 2;
        return size;
    }

    private void CreateWorkTexture(string adapterId)
    {
        WindowsGpuMemory.WithStressAdapter(adapterId, adapter =>
        {
            var id = new Guid("645967A4-1392-4310-A798-8053CE3E93FD"); // IDXGIAdapter3
            if (Marshal.QueryInterface(adapter, in id, out var adapter3) < 0)
            {
                _textureSize = 1024;
                return;
            }
            try
            {
                var query = (delegate* unmanaged[Stdcall]<nint, uint, uint, MemoryBudget*, int>)Slot(adapter3, 14);
                MemoryBudget budget;
                Check(query(adapter3, 0, 0, &budget));
                _textureSize = WorkTextureSize(budget.Budget, budget.CurrentUsage, _textureSize);
            }
            finally { Marshal.Release(adapter3); }
        });
        var pixels = new uint[_textureSize * _textureSize];
        uint value = 0x12345678;
        for (var i = 0; i < pixels.Length; i++)
        {
            value = unchecked(value * 1664525 + 1013904223);
            pixels[i] = value | 0xff000000;
        }
        fixed (uint* data = pixels)
        {
            var initial = new SubresourceData((nint)data, (uint)_textureSize * 4, 0);
            var description = new TextureDescription
            {
                Width = (uint)_textureSize, Height = (uint)_textureSize, MipLevels = 1, ArraySize = 1,
                Format = 28, SampleCount = 1, Usage = 1, BindFlags = 8
            };
            nint texture = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, SubresourceData*, nint*, int>)Slot(_device, 5))(
                _device, &description, &initial, &texture));
            _workTexture = texture;
        }
        nint view = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_device, 7))(
            _device, _workTexture, 0, &view));
        _workView = view;
        ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, void>)Slot(_context, 8))(_context, 0, 1, &view);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBudget
    {
        public ulong Budget, CurrentUsage, AvailableForReservation, CurrentReservation;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SubresourceData(nint Data, uint RowPitch, uint SlicePitch);

    private nint CreateShader(int slot, string entry, string profile)
    {
        var source = Encoding.ASCII.GetBytes(Shader);
        nint blob = 0, errors = 0;
        try
        {
            fixed (byte* bytes = source)
            {
                Check(Compile(bytes, (nuint)source.Length, 0, 0, 0, entry, profile, 0, 0, out blob, out errors));
            }

            var buffer = ((delegate* unmanaged[Stdcall]<nint, nint>)Slot(blob, 3))(blob);
            var length = ((delegate* unmanaged[Stdcall]<nint, nuint>)Slot(blob, 4))(blob);
            nint shader = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, nuint, nint, nint*, int>)Slot(_device, slot))
                (_device, buffer, length, 0, &shader));
            return shader;
        }
        finally
        {
            Release(ref errors);
            Release(ref blob);
        }
    }

    private static void Check(int result)
    {
        Marshal.ThrowExceptionForHR(result);
    }

    private static nint Slot(nint instance, int index)
    {
        return (*(nint**)instance)[index];
    }

    private static void Release(ref nint instance)
    {
        if (instance == 0) return;
        Marshal.Release(instance);
        instance = 0;
    }

    public void Dispose()
    {
        Release(ref _fenceContext);
        Release(ref _context);
        Release(ref _fence);
        _batchCompleted?.Dispose();
        foreach (ref var query in _batchQueries.AsSpan())
            Release(ref query);
        Release(ref _geometryVertex);
        Release(ref _geometryPixel);
        Release(ref _texturePixel);
        Release(ref _workView);
        Release(ref _workTexture);
        Release(ref _pixel);
        Release(ref _scene);
        Release(ref _staging);
        Release(ref _vertex);
        Release(ref _target);
        Release(ref _texture);
        Release(ref _device);
    }

    private const string Shader = """
                                  cbuffer Scene : register(b0) { float seconds; };
                                  Texture2D<float4> workTexture : register(t0);

                                  float4 geometryVs(uint vertex : SV_VertexID) : SV_Position
                                  {
                                      uint cell = vertex / 6;
                                      uint corner = vertex % 6;
                                      float2 offset = corner == 0 ? float2(0, 0) :
                                          corner == 1 || corner == 3 ? float2(1, 0) :
                                          corner == 2 || corner == 5 ? float2(0, 1) : float2(1, 1);
                                      float2 uv = (float2(cell % 256, cell / 256) + offset) / float2(256, 144);
                                      float wave = sin(uv.x * 45 + seconds) * cos(uv.y * 36 + seconds);
                                      return float4(uv.x * 2 - 1, 1 - uv.y * 2 + wave * 0.006, 0.5, 1);
                                  }

                                  float4 geometryPs(float4 position : SV_Position) : SV_Target
                                  {
                                      float light = 0.5 + 0.5 * sin(position.x * 0.025 + seconds) * cos(position.y * 0.025);
                                      return float4(float3(0.04, 0.6, 0.65) * light, 1);
                                  }

                                  float4 texturePs(float4 position : SV_Position) : SV_Target
                                  {
                                      uint width, height;
                                      workTexture.GetDimensions(width, height);
                                      uint2 coord = uint2(position.xy) + uint(seconds * 127);
                                      float3 color = 0;
                                      [unroll] for (uint i = 0; i < 16; ++i)
                                      {
                                          coord = (coord * uint2(1664525, 22695477) + uint2(1013904223, 1)) & (width - 1);
                                          color += workTexture.Load(int3(coord, 0)).rgb;
                                      }
                                      return float4(color / 16, 1);
                                  }

                                  float4 vs(uint vertex : SV_VertexID) : SV_Position
                                  {
                                      float2 uv = float2((vertex << 1) & 2, vertex & 2);
                                      return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
                                  }

                                  float4 ps(float4 position : SV_Position) : SV_Target
                                  {
                                      // Do arithmetic across the full render target, including the background.
                                      float3 value = frac(position.xyx * float3(0.00131, 0.00091, 0.00171));
                                      [loop] for (int i = 0; i < 48; ++i)
                                          value = frac(value.yzx * 1.39 + value * value + 0.17);

                                      float2 screen = (position.xy - float2(768, 432)) / 465;
                                      float tilt = 0.52 + 0.10 * sin(seconds * 0.85);
                                      float s = sin(tilt), c = cos(tilt);
                                      float3 ray = float3(0, -s, c);
                                      float3 origin = float3(screen.x, -screen.y * c + 2.5 * s, -screen.y * s - 2.5 * c);
                                      float distance = 1.35;
                                      float3 p = 0;
                                      [loop] for (int j = 0; j < 30; ++j)
                                      {
                                          p = origin + ray * distance;
                                          float surface = length(float2(length(p.xz) - 0.79, p.y)) - 0.26;
                                          if (surface < 0.004)
                                          {
                                              float across = length(p.xz) - 0.79;
                                              float around = atan2(p.z, p.x) * (40 / 6.2831853) + seconds * 1.2;
                                              float tube = atan2(p.y, across) * (16 / 6.2831853);
                                              float wire = 1 - smoothstep(0.045, 0.15,
                                                  min(abs(frac(around + 0.5) - 0.5), abs(frac(tube + 0.5) - 0.5)));
                                              float3 normal = normalize(float3(normalize(p.xz) * across, p.y).xzy);
                                              float diffuse = saturate(dot(normal, float3(-0.45, 0.66, -0.60)));
                                              float rim = 1 - saturate(dot(normal, -ray));
                                              float3 surfaceColor = lerp(float3(0.020, 0.047, 0.068), float3(0.026, 0.148, 0.164), diffuse);
                                              float3 wireColor = lerp(float3(0.04, 0.48, 0.52), float3(0.20, 0.96, 0.91), diffuse);
                                              return float4(lerp(surfaceColor, wireColor, wire) + rim * rim * float3(0.025, 0.12, 0.15)
                                                  + 0.007 * value, 1);
                                          }
                                          distance += surface;
                                          if (distance > 3.65) break;
                                      }
                                      float floorDistance = (origin.y + 0.35) / -ray.y;
                                      float2 floorPoint = (origin + ray * floorDistance).xz;
                                      float2 grid = abs(frac(floorPoint * 3 + 0.5) - 0.5);
                                      float lines = 1 - smoothstep(0.008, 0.023, min(grid.x, grid.y));
                                      float floorFade = exp2(-0.7 * dot(floorPoint, floorPoint));
                                      float2 edge = 1 - smoothstep(0.62, 0.98, abs(position.xy / float2(768, 432) - 1));
                                      // Match the GPU preview panel at every edge, including when WPF letterboxes the render.
                                      float3 background = float3(7, 12, 15) / 255;
                                      return float4(background + edge.x * edge.y * (0.007 * value +
                                          floorFade * (float3(0.016, 0.085, 0.098) + float3(0.018, 0.071, 0.085) * lines)), 1);
                                  }
                                  """;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width,
            Height,
            MipLevels,
            ArraySize,
            Format,
            SampleCount,
            SampleQuality,
            Usage,
            BindFlags,
            CpuAccessFlags,
            MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Viewport(
        float X,
        float Y,
        float Width,
        float Height,
        float MinDepth,
        float MaxDepth);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct MappedTexture(nint Data, uint RowPitch, uint DepthPitch);

    internal readonly record struct Batch(ulong Signal, long SubmittedAt, int Draws)
    {
        public WindowsStressPhase Phase { get; init; }
    }

    [LibraryImport("d3d11.dll", EntryPoint = "D3D11CreateDevice")]
    private static partial int CreateDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, nint featureLevel,
        out nint context);

    [LibraryImport("d3d11.dll", EntryPoint = "D3D11CreateDevice")]
    private static partial int ProbeDevice(nint adapter, int driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, nint device, out int featureLevel, nint context);

    // D3DCompile takes narrow, ASCII entry point and profile names.
    [LibraryImport("d3dcompiler_47.dll", EntryPoint = "D3DCompile", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Compile(byte* source, nuint size, nint sourceName, nint defines, nint include,
        string entry, string profile, uint flags, uint effectFlags, out nint code, out nint errors);
}
