using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LapDance
{
    internal sealed class RasterSurface : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapHeader
        {
            internal uint Size;
            internal int Width, Height;
            internal ushort Planes, BitsPerPixel;
            internal uint Compression, ImageSize;
            internal int HorizontalPixelsPerMeter, VerticalPixelsPerMeter;
            internal uint ColorsUsed, ImportantColors;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr device);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr device, ref BitmapHeader header, uint usage, out IntPtr pixels, IntPtr section, uint offset);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr device, IntPtr item);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr item);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr device);

        [DllImport("gdi32.dll")]
        private static extern bool GdiFlush();

        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);

        private const uint CopyPixels = 0x00cc0020;
        private readonly IntPtr device, handle, previous;
        private readonly Bitmap pixels;
        internal readonly int Width, Height;

        internal RasterSurface(int width, int height)
        {
            Width = width;
            Height = height;
            BitmapHeader header = new BitmapHeader {
                Size = (uint)Marshal.SizeOf(typeof(BitmapHeader)), Width = width, Height = -height, Planes = 1, BitsPerPixel = 32
            };
            device = CreateCompatibleDC(IntPtr.Zero);
            if (device == IntPtr.Zero) throw new Win32Exception();
            try
            {
                IntPtr address;
                handle = CreateDIBSection(device, ref header, 0, out address, IntPtr.Zero, 0);
                if (handle == IntPtr.Zero) throw new Win32Exception();
                previous = SelectObject(device, handle);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1)) throw new Win32Exception();
                pixels = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, address);
            }
            catch
            {
                Release();
                throw;
            }
        }

        internal void SetResolution(float x, float y) { pixels.SetResolution(x, y); }

        internal Graphics BeginDraw() { return Graphics.FromImage(pixels); }

        internal void CopyFrom(RasterSurface source, Rectangle area)
        {
            BitBlt(device, area.X, area.Y, area.Width, area.Height, source.device, area.X, area.Y, CopyPixels);
            // GDI+ draws directly into this DIB. Finish the GDI copy before handing it over.
            GdiFlush();
        }

        internal void PaintTo(Graphics target, Rectangle area)
        {
            IntPtr output = target.GetHdc();
            bool copied;
            try { copied = BitBlt(output, area.X, area.Y, area.Width, area.Height, device, area.X, area.Y, CopyPixels); }
            finally { target.ReleaseHdc(output); }
            if (!copied) target.DrawImage(pixels, area, area, GraphicsUnit.Pixel);
        }

        private void Release()
        {
            if (previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(device, previous);
            if (handle != IntPtr.Zero) DeleteObject(handle);
            DeleteDC(device);
        }

        public void Dispose()
        {
            pixels.Dispose();
            Release();
        }
    }
}
