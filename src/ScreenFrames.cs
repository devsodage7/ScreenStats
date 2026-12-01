using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class ScreenFrames : IDisposable
{
    private const int WaitTimeout = unchecked((int)0x887A0027);
    private static readonly Guid FactoryId = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid Output1Id = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
    private IntPtr monitor, device, context, duplication;
    private OutputDesc output;
    private AcquireFrame acquireFrame;
    private ReleaseFrame releaseFrame;
    private DesktopPixels pixels;

    public double? Read(Rectangle overlay, WaitHandle stop)
    {
        IntPtr primary = MonitorFromPoint(Point.Empty, 1);
        if (monitor != primary)
            CloseOutput();
        if (duplication == IntPtr.Zero && !OpenOutput(primary))
            return null;

        Rectangle ignored = ToOutputRect(overlay);
        long start = Stopwatch.GetTimestamp();
        long end = start + Stopwatch.Frequency / 2;
        long frames = 0;

        while (!stop.WaitOne(0))
        {
            long remaining = end - Stopwatch.GetTimestamp();
            if (remaining <= 0)
                return frames * (double)Stopwatch.Frequency / (Stopwatch.GetTimestamp() - start);

            uint wait = (uint)Math.Max(1, Math.Min(50, remaining * 1000 / Stopwatch.Frequency));
            FrameInfo frame;
            IntPtr resource;
            int result = acquireFrame(duplication, wait, out frame, out resource);
            if (result == WaitTimeout)
                continue;
            if (result < 0)
            {
                CloseOutput();
                return null;
            }

            try
            {
                // A zero timestamp means only the hardware pointer moved.
                if (frame.LastPresent != 0 && pixels.Changed(resource, ignored))
                    frames++;
            }
            catch (COMException)
            {
                return null;
            }
            finally
            {
                Release(ref resource);
                // A mode change can also invalidate the output while a frame is held.
                result = releaseFrame(duplication);
            }
            if (result < 0)
            {
                CloseOutput();
                return null;
            }
        }
        return null;
    }

    private Rectangle ToOutputRect(Rectangle rect)
    {
        Rectangle bounds = output.Desktop.Bounds;
        rect = Rectangle.Intersect(rect, bounds);
        if (rect.Width <= 0 || rect.Height <= 0)
            return Rectangle.Empty;
        rect.Offset(-bounds.X, -bounds.Y);

        // DXGI supplies update rectangles in the unrotated surface coordinates.
        switch (output.Rotation)
        {
            case 2: return Rectangle.FromLTRB(rect.Top, bounds.Width - rect.Right, rect.Bottom, bounds.Width - rect.Left);
            case 3: return Rectangle.FromLTRB(bounds.Width - rect.Right, bounds.Height - rect.Bottom,
                bounds.Width - rect.Left, bounds.Height - rect.Top);
            case 4: return Rectangle.FromLTRB(bounds.Height - rect.Bottom, rect.Left, bounds.Height - rect.Top, rect.Right);
            default: return rect;
        }
    }

    private bool OpenOutput(IntPtr primary)
    {
        Guid id = FactoryId;
        IntPtr factory;
        if (CreateDXGIFactory1(ref id, out factory) < 0)
            return false;
        try
        {
            var enumAdapters = Method<Enumerate>(factory, 12); // IDXGIFactory1::EnumAdapters1
            IntPtr adapter;
            for (uint i = 0; enumAdapters(factory, i, out adapter) >= 0; i++)
            {
                try
                {
                    var enumOutputs = Method<Enumerate>(adapter, 7); // IDXGIAdapter::EnumOutputs
                    IntPtr candidate;
                    for (uint j = 0; enumOutputs(adapter, j, out candidate) >= 0; j++)
                    {
                        try
                        {
                            OutputDesc desc;
                            if (Method<GetOutputDesc>(candidate, 7)(candidate, out desc) < 0 || desc.Monitor != primary)
                                continue;
                            if (!Duplicate(adapter, candidate))
                                return false;
                            output = desc;
                            monitor = primary;
                            return true;
                        }
                        finally { Release(ref candidate); }
                    }
                }
                finally { Release(ref adapter); }
            }
            return false;
        }
        finally { Release(ref factory); }
    }

    private bool Duplicate(IntPtr adapter, IntPtr candidate)
    {
        Guid id = Output1Id;
        IntPtr output1;
        if (Marshal.QueryInterface(candidate, ref id, out output1) < 0)
            return false;
        try
        {
            // Use the adapter that drives this monitor, including on hybrid-GPU laptops.
            const uint D3D11SdkVersion = 7;
            if (D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0, IntPtr.Zero, 0, D3D11SdkVersion,
                out device, IntPtr.Zero, out context) >= 0 &&
                Method<DuplicateOutput>(output1, 22)(output1, device, out duplication) >= 0)
            {
                acquireFrame = Method<AcquireFrame>(duplication, 8);
                releaseFrame = Method<ReleaseFrame>(duplication, 14);
                pixels = new DesktopPixels(device, context);
                return true;
            }
            CloseOutput();
            return false;
        }
        finally { Release(ref output1); }
    }

    internal static T Method<T>(IntPtr instance, int slot) where T : class
    {
        IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
        return VendorDll.Function<T>(address);
    }

    internal static void Release(ref IntPtr instance)
    {
        if (instance != IntPtr.Zero)
        {
            Marshal.Release(instance);
            instance = IntPtr.Zero;
        }
    }

    private void CloseOutput()
    {
        if (pixels != null)
        {
            pixels.Dispose();
            pixels = null;
        }
        Release(ref duplication);
        Release(ref context);
        Release(ref device);
        monitor = IntPtr.Zero;
    }

    public void Dispose()
    {
        CloseOutput();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
        public Rectangle Bounds { get { return Rectangle.FromLTRB(Left, Top, Right, Bottom); } }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public Rect Desktop;
        public int Attached, Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresent, LastMouseUpdate;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public Point Pointer;
        public int PointerVisible;
        public uint MetadataSize, PointerShapeSize;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Enumerate(IntPtr self, uint index, out IntPtr item);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetOutputDesc(IntPtr self, out OutputDesc desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int DuplicateOutput(IntPtr self, IntPtr device, out IntPtr duplication);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int AcquireFrame(IntPtr self, uint timeout, out FrameInfo info, out IntPtr resource);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int ReleaseFrame(IntPtr self);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(Point point, uint flags);
    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IntPtr factory);
    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint levelCount, uint sdkVersion, out IntPtr device, IntPtr selectedLevel, out IntPtr context);
}
