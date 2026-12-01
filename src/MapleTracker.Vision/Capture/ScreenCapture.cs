using System.Runtime.InteropServices;
using MapleTracker.Vision.Imaging;

namespace MapleTracker.Vision.Capture;

/// <summary>
/// Copies a rectangle of the screen (what is already displayed), the way a screenshot tool does.
/// Nothing is sent to the game. The overlay's own windows are excluded from capture by the app
/// (WDA_EXCLUDEFROMCAPTURE), so they never end up in the readings.
/// </summary>
public static class ScreenCapture
{
    public static Frame? Capture(PixelRect rect)
    {
        if (rect.IsEmpty) return null;
        var screen = Native.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) return null;
        var mem = Native.CreateCompatibleDC(screen);
        try
        {
            var bmi = new Native.BITMAPINFO
            {
                bmiHeader = new Native.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
                    biWidth = rect.Width,
                    biHeight = -rect.Height, // top-down rows
                    biPlanes = 1,
                    biBitCount = 32,
                },
            };
            var dib = Native.CreateDIBSection(mem, ref bmi, 0, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero) return null;
            var old = Native.SelectObject(mem, dib);
            try
            {
                if (!Native.BitBlt(mem, 0, 0, rect.Width, rect.Height, screen, rect.X, rect.Y, Native.SRCCOPY))
                    return null;
                var data = new byte[rect.Width * rect.Height * 4];
                Marshal.Copy(bits, data, 0, data.Length);
                for (var i = 3; i < data.Length; i += 4) data[i] = 255;
                return new Frame(rect.Width, rect.Height, data);
            }
            finally
            {
                Native.SelectObject(mem, old);
                Native.DeleteObject(dib);
            }
        }
        finally
        {
            Native.DeleteDC(mem);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
