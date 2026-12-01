using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

// One small premultiplied bitmap. The desktop shows through the tint while the text stays solid.
internal sealed class GlassSurface : IDisposable
{
    public readonly Size Size;
    public readonly Bitmap Bitmap;
    private IntPtr dc, dib, oldBitmap;

    public GlassSurface(Size size)
    {
        Size = size;
        var header = new BitmapHeader
        {
            Size = (uint)Marshal.SizeOf(typeof(BitmapHeader)),
            Width = size.Width, Height = -size.Height, Planes = 1, Bits = 32
        };
        try
        {
            dc = CreateCompatibleDC(IntPtr.Zero);
            IntPtr pixels;
            dib = CreateDIBSection(dc, ref header, 0, out pixels, IntPtr.Zero, 0);
            if (dc == IntPtr.Zero || dib == IntPtr.Zero)
                throw new Win32Exception();
            oldBitmap = SelectObject(dc, dib);
            Bitmap = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, pixels);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Present(IntPtr window, Point position, byte opacity)
    {
        var origin = Point.Empty;
        Size size = Size;
        var blend = new Blend { Opacity = opacity, PerPixelAlpha = 1 };
        UpdateLayeredWindow(window, IntPtr.Zero, ref position, ref size, dc, ref origin, 0, ref blend, 2);
    }

    public void Dispose()
    {
        if (Bitmap != null)
            Bitmap.Dispose();
        if (oldBitmap != IntPtr.Zero)
            SelectObject(dc, oldBitmap);
        if (dib != IntPtr.Zero)
            DeleteObject(dib);
        if (dc != IntPtr.Zero)
            DeleteDC(dc);
        dc = dib = oldBitmap = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, Bits;
        public uint Compression, ImageSize;
        public int XResolution, YResolution;
        public uint Colors, Important;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Blend
    {
        public byte Operation, Flags, Opacity, PerPixelAlpha;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapHeader info, uint use, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr bitmap);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen,
        ref Point position, ref Size size, IntPtr pixels, ref Point origin, int key, ref Blend blend, int flags);
}
