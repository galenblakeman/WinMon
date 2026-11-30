using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MonCore.Windows.Monitoring;

/// <summary>Draws a bounded batch to an offscreen render target on one hardware adapter.</summary>
public sealed unsafe partial class WindowsStressGraphics : IDisposable
{
    private const int Side = 1024;
    private const int DrawsPerBatch = 8;
    private const int MaxQueuedBatches = 4;
    private const int DeviceHung = unchecked((int)0x887A0006);
    private readonly nint[] _batchQueries = new nint[MaxQueuedBatches];
    private nint _device, _context, _texture, _target, _vertex, _pixel;
    private int _nextQuery, _queuedBatches;

    /// <summary>Check for a hardware adapter with a feature level that can run both workload shaders.</summary>
    public static bool SupportsAdapter(string adapterId)
    {
        var supported = false;
        try
        {
            WindowsGpuMemory.WithStressAdapter(adapterId, adapter =>
            {
                int* levels = stackalloc int[] { 0xb000, 0xa100, 0xa000 }; // D3D feature levels 11.0, 10.1 and 10.0
                supported = ProbeDevice(adapter, 0, 0, 0, (nint)levels, 3, 7, 0, out var featureLevel, 0) >= 0 && featureLevel >= 0xa000;
            });
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            Trace.TraceWarning("Direct3D hardware probe failed: {0}", ex);
        }
        return supported;
    }

    public WindowsStressGraphics(string adapterId)
    {
        try
        {
            WindowsGpuMemory.WithStressAdapter(adapterId, adapter =>
                Marshal.ThrowExceptionForHR(CreateDevice(adapter, 0, 0, 0, 0, 0, 7, out _device, 0, out _context)));

            // ID3D11Device and ID3D11DeviceContext slots follow their SDK C vtable declarations.
            var texture = new TextureDescription
            {
                Width = Side, Height = Side, MipLevels = 1, ArraySize = 1, Format = 28,
                SampleCount = 1, BindFlags = 0x20
            };
            var createTexture = (delegate* unmanaged[Stdcall]<nint, TextureDescription*, nint, nint*, int>)Slot(_device, 5);
            nint handle = 0;
            Check(createTexture(_device, &texture, 0, &handle));
            _texture = handle;

            var createTarget = (delegate* unmanaged[Stdcall]<nint, nint, nint, nint*, int>)Slot(_device, 9);
            Check(createTarget(_device, _texture, 0, &handle));
            _target = handle;
            _vertex = CreateShader(12, "vs", "vs_4_0");
            _pixel = CreateShader(15, "ps", "ps_4_0");
            uint* eventQuery = stackalloc uint[2]; // D3D11_QUERY_EVENT, no miscellaneous flags
            eventQuery[0] = eventQuery[1] = 0;
            var createQuery = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Slot(_device, 24);
            for (var index = 0; index < _batchQueries.Length; index++)
            {
                handle = 0;
                Check(createQuery(_device, eventQuery, &handle));
                _batchQueries[index] = handle;
            }

            handle = _target;
            var viewport = new Viewport(0, 0, Side, Side, 0, 1);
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

    public void DrawBatch(CancellationToken token)
    {
        // Recycle the oldest completed query only when the queue is full, keeping later draws in flight.
        var query = _batchQueries[_nextQuery];
        if (_queuedBatches == _batchQueries.Length)
            WaitForBatch(query, token);
        if (token.IsCancellationRequested) return;

        var draw = (delegate* unmanaged[Stdcall]<nint, uint, uint, void>)Slot(_context, 13);
        for (var index = 0; index < DrawsPerBatch && !token.IsCancellationRequested; index++)
            draw(_context, 3, 0);

        ((delegate* unmanaged[Stdcall]<nint, nint, void>)Slot(_context, 28))(_context, query);
        ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_context, 111))(_context);
        _queuedBatches = Math.Min(_queuedBatches + 1, _batchQueries.Length);
        _nextQuery = (_nextQuery + 1) % _batchQueries.Length;
    }

    private void WaitForBatch(nint query, CancellationToken token)
    {
        var getData = (delegate* unmanaged[Stdcall]<nint, nint, int*, uint, uint, int>)Slot(_context, 29);
        var start = Stopwatch.GetTimestamp();
        while (!token.IsCancellationRequested)
        {
            int finished = 0;
            var result = getData(_context, query, &finished, sizeof(int), 1); // do not flush on each poll
            Check(result);
            if (result == 0 && finished != 0) return;
            if (Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(5)) Check(DeviceHung);
            Thread.Sleep(1);
        }
    }

    private nint CreateShader(int slot, string entry, string profile)
    {
        var source = Encoding.ASCII.GetBytes(Shader);
        nint blob = 0, errors = 0;
        try
        {
            fixed (byte* bytes = source)
                Check(Compile(bytes, (nuint)source.Length, 0, 0, 0, entry, profile, 0, 0, out blob, out errors));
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

    private static void Check(int result) => Marshal.ThrowExceptionForHR(result);

    private static nint Slot(nint instance, int index) => (*(nint**)instance)[index];

    private static void Release(ref nint instance)
    {
        if (instance == 0) return;
        Marshal.Release(instance);
        instance = 0;
    }

    public void Dispose()
    {
        Release(ref _context);
        foreach (ref var query in _batchQueries.AsSpan())
            Release(ref query);
        Release(ref _pixel);
        Release(ref _vertex);
        Release(ref _target);
        Release(ref _texture);
        Release(ref _device);
    }

    private const string Shader = """
        float4 vs(uint vertex : SV_VertexID) : SV_Position
        {
            float2 uv = float2((vertex << 1) & 2, vertex & 2);
            return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
        }

        float4 ps(float4 position : SV_Position) : SV_Target
        {
            float3 value = frac(position.xyx * float3(0.00131, 0.00091, 0.00171));
            [loop] for (int i = 0; i < 48; ++i)
                value = frac(value.yzx * 1.39 + value * value + 0.17);
            return float4(value, 1);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality,
            Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Viewport(float X, float Y, float Width, float Height, float MinDepth, float MaxDepth);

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
