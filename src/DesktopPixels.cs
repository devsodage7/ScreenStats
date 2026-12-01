using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Native = ScreenFrames;

internal sealed class DesktopPixels : IDisposable
{
    // Some drivers report a full desktop update on every refresh, even at idle.
    // Compare RGB on the GPU and read back one flag per 16-by-16 tile.
    private const string CompareShader = @"
Texture2D<float4> previous : register(t0);
Texture2D<float4> current : register(t1);
RWTexture2D<uint> changes : register(u0);
cbuffer Settings : register(b0) { int4 overlay; };
groupshared uint changed;

[numthreads(16, 16, 1)]
void main(uint3 pixel : SV_DispatchThreadID, uint3 tile : SV_GroupID, uint index : SV_GroupIndex)
{
    if (index == 0)
        changed = 0;
    GroupMemoryBarrierWithGroupSync();

    uint width, height;
    current.GetDimensions(width, height);
    int2 p = int2(pixel.xy);
    bool outside = any(p < overlay.xy) || any(p >= overlay.zw);
    if (pixel.x < width && pixel.y < height && outside)
    {
        if (any(current.Load(int3(p, 0)).rgb != previous.Load(int3(p, 0)).rgb))
            InterlockedOr(changed, 1);
    }

    GroupMemoryBarrierWithGroupSync();
    if (index == 0)
        changes[tile.xy] = changed;
}";

    private static readonly Guid TextureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    private readonly IntPtr device, context;
    private readonly CopyResource copyResource;
    private readonly UpdateBuffer updateBuffer;
    private readonly SetInputs setInputs;
    private readonly SetOutput setOutput;
    private readonly Dispatch dispatch;
    private readonly MapResource map;
    private readonly UnmapResource unmap;
    private IntPtr previous, current, shader, settings, changes, changesView, readback;
    private Views inputs;
    private int tilesX, tilesY;
    private int[] flags;
    private Rectangle overlay;

    public DesktopPixels(IntPtr device, IntPtr context)
    {
        this.device = device;
        this.context = context;
        // ID3D11DeviceContext slots from d3d11.h.
        map = Native.Method<MapResource>(context, 14);
        unmap = Native.Method<UnmapResource>(context, 15);
        dispatch = Native.Method<Dispatch>(context, 41);
        copyResource = Native.Method<CopyResource>(context, 47);
        updateBuffer = Native.Method<UpdateBuffer>(context, 48);
        setInputs = Native.Method<SetInputs>(context, 67);
        setOutput = Native.Method<SetOutput>(context, 68);
    }

    public bool Changed(IntPtr resource, Rectangle ignored)
    {
        Guid id = TextureId;
        IntPtr texture;
        Check(Marshal.QueryInterface(resource, ref id, out texture));
        try { return ChangedTexture(texture, ignored); }
        finally { Native.Release(ref texture); }
    }

    private bool ChangedTexture(IntPtr texture, Rectangle ignored)
    {
        if (previous == IntPtr.Zero)
        {
            Initialize(texture, ignored);
            copyResource(context, previous, texture);
            return false;
        }

        if (overlay != ignored)
            UpdateOverlay(ignored);
        copyResource(context, current, texture);
        setInputs(context, 0, 2, ref inputs);
        setOutput(context, 0, 1, ref changesView, IntPtr.Zero);
        dispatch(context, (uint)tilesX, (uint)tilesY, 1);
        var noInputs = new Views();
        IntPtr noOutput = IntPtr.Zero;
        setInputs(context, 0, 2, ref noInputs);
        setOutput(context, 0, 1, ref noOutput, IntPtr.Zero);
        copyResource(context, readback, changes);

        IntPtr old = previous;
        previous = current;
        current = old;
        old = inputs.Previous;
        inputs.Previous = inputs.Current;
        inputs.Current = old;

        MappedTexture data;
        Check(map(context, readback, 0, 1, 0, out data));
        try
        {
            for (int y = 0; y < tilesY; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Pixels, y * data.RowPitch), flags, 0, tilesX);
                for (int x = 0; x < tilesX; x++)
                    if (flags[x] != 0)
                        return true;
            }
            return false;
        }
        finally { unmap(context, readback, 0); }
    }

    private void Initialize(IntPtr texture, Rectangle ignored)
    {
        TextureDesc image;
        Native.Method<GetTextureDesc>(texture, 10)(texture, out image);

        var createTexture = Native.Method<CreateTexture>(device, 5); // ID3D11Device::CreateTexture2D
        var createView = Native.Method<CreateView>(device, 7);       // CreateShaderResourceView
        image.Usage = 0;
        image.Bind = 8; // Shader resource
        image.CpuAccess = image.Misc = 0;
        Check(createTexture(device, ref image, IntPtr.Zero, out previous));
        Check(createTexture(device, ref image, IntPtr.Zero, out current));
        Check(createView(device, previous, IntPtr.Zero, out inputs.Previous));
        Check(createView(device, current, IntPtr.Zero, out inputs.Current));

        tilesX = (int)((image.Width + 15) / 16);
        tilesY = (int)((image.Height + 15) / 16);
        flags = new int[tilesX];
        var tiles = new TextureDesc
        {
            Width = (uint)tilesX, Height = (uint)tilesY, MipLevels = 1, ArraySize = 1,
            Format = 42, Samples = 1, Bind = 128 // R32_UINT, unordered access
        };
        Check(createTexture(device, ref tiles, IntPtr.Zero, out changes));
        Check(Native.Method<CreateView>(device, 8)(device, changes, IntPtr.Zero, out changesView));
        tiles.Usage = 3; // Staging
        tiles.Bind = 0;
        tiles.CpuAccess = 0x20000; // CPU read
        Check(createTexture(device, ref tiles, IntPtr.Zero, out readback));

        var constants = new BufferDesc { Bytes = 16, Bind = 4 };
        Check(Native.Method<CreateBuffer>(device, 3)(device, ref constants, IntPtr.Zero, out settings));
        UpdateOverlay(ignored);
        Native.Method<SetConstants>(context, 71)(context, 0, 1, ref settings);

        IntPtr code, errors;
        int result = D3DCompile(CompareShader, new UIntPtr((uint)CompareShader.Length), IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, "main", "cs_5_0", 0, 0, out code, out errors);
        try
        {
            Check(result);
            IntPtr bytecode = Native.Method<BlobPointer>(code, 3)(code);
            UIntPtr bytes = Native.Method<BlobSize>(code, 4)(code);
            Check(Native.Method<CreateShader>(device, 18)(device, bytecode, bytes, IntPtr.Zero, out shader));
            Native.Method<SetShader>(context, 69)(context, shader, IntPtr.Zero, 0);
        }
        finally
        {
            Native.Release(ref errors);
            Native.Release(ref code);
        }
    }

    private void UpdateOverlay(Rectangle ignored)
    {
        var rect = new Clip { Left = ignored.Left, Top = ignored.Top, Right = ignored.Right, Bottom = ignored.Bottom };
        updateBuffer(context, settings, 0, IntPtr.Zero, ref rect, 0, 0);
        overlay = ignored;
    }

    private static void Check(int result)
    {
        if (result < 0)
            throw new COMException("Unable to compare desktop frames.", result);
    }

    public void Dispose()
    {
        Native.Release(ref readback);
        Native.Release(ref changesView);
        Native.Release(ref changes);
        Native.Release(ref settings);
        Native.Release(ref shader);
        Native.Release(ref inputs.Current);
        Native.Release(ref inputs.Previous);
        Native.Release(ref current);
        Native.Release(ref previous);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, Samples, Quality, Usage, Bind, CpuAccess, Misc;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferDesc
    {
        public uint Bytes, Usage, Bind, CpuAccess, Misc, Stride;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MappedTexture
    {
        public IntPtr Pixels;
        public int RowPitch, DepthPitch;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Views { public IntPtr Previous, Current; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Clip { public int Left, Top, Right, Bottom; }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void GetTextureDesc(IntPtr self, out TextureDesc desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateTexture(IntPtr self, ref TextureDesc desc, IntPtr initialData, out IntPtr texture);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateBuffer(IntPtr self, ref BufferDesc desc, IntPtr initialData, out IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateView(IntPtr self, IntPtr texture, IntPtr desc, out IntPtr view);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateShader(IntPtr self, IntPtr code, UIntPtr bytes, IntPtr linkage, out IntPtr shader);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetShader(IntPtr self, IntPtr shader, IntPtr instances, uint count);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetInputs(IntPtr self, uint slot, uint count, ref Views views);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetOutput(IntPtr self, uint slot, uint count, ref IntPtr view, IntPtr counters);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void SetConstants(IntPtr self, uint slot, uint count, ref IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void Dispatch(IntPtr self, uint x, uint y, uint z);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UpdateBuffer(IntPtr self, IntPtr buffer, uint subresource, IntPtr box, ref Clip data, uint rowPitch, uint depthPitch);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void CopyResource(IntPtr self, IntPtr dest, IntPtr source);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int MapResource(IntPtr self, IntPtr resource, uint subresource, uint type, uint flags, out MappedTexture mapped);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void UnmapResource(IntPtr self, IntPtr resource, uint subresource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr BlobPointer(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate UIntPtr BlobSize(IntPtr self);

    [DllImport("d3dcompiler_47.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int D3DCompile(string source, UIntPtr size, IntPtr sourceName, IntPtr macros, IntPtr include,
        string entry, string target, uint flags, uint effectFlags, out IntPtr code, out IntPtr errors);
}
