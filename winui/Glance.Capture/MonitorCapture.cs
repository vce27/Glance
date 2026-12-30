using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Glance.Capture;

public sealed class MonitorSnapshot
{
    public required Rectangle Bounds { get; init; }
    public required Bitmap Bitmap { get; init; }
}

public static class MonitorCapture
{
    public static Rectangle FindCursorMonitor()
        => Screen.FromPoint(Cursor.Position).Bounds;

    /// <summary>Bounding rectangle of all screens (may have negative X/Y origins).</summary>
    public static Rectangle VirtualDesktopBounds()
    {
        var all = Screen.AllScreens;
        if (all.Length == 0) return Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1, 1);
        var bounds = Rectangle.Empty;
        foreach (var screen in all)
            bounds = bounds.IsEmpty ? screen.Bounds : Rectangle.Union(bounds, screen.Bounds);
        return bounds;
    }

    /// <summary>Grab every screen into one bitmap (used by the multi-monitor capture overlay).</summary>
    public static MonitorSnapshot CaptureVirtualDesktop()
        => CaptureMonitor(VirtualDesktopBounds());

    public static MonitorSnapshot CaptureMonitor(Rectangle monitor)
    {
        var bmp = new Bitmap(monitor.Width, monitor.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(monitor.X, monitor.Y, 0, 0, new Size(monitor.Width, monitor.Height), CopyPixelOperation.SourceCopy);
        }

        return new MonitorSnapshot
        {
            Bounds = monitor,
            Bitmap = bmp,
        };
    }

    public static byte[] CropToPng(Bitmap source, Rectangle rect)
    {
        rect = Rectangle.Intersect(rect, new Rectangle(0, 0, source.Width, source.Height));
        if (rect.Width <= 0 || rect.Height <= 0)
            throw new ArgumentException("empty crop rect");

        using var crop = source.Clone(rect, PixelFormat.Format32bppArgb);
        using var ms = new MemoryStream();
        crop.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>Grab a screen rectangle (screen coords) as PNG — used for terminal 划词 OCR.</summary>
    public static byte[] CaptureRegionPng(int x0, int y0, int x1, int y1, int pad = 6)
    {
        var left = Math.Min(x0, x1) - pad;
        var top = Math.Min(y0, y1) - pad;
        var right = Math.Max(x0, x1) + pad;
        var bottom = Math.Max(y0, y1) + pad;
        // Single-line selections are often flat — ensure a readable band for OCR.
        if (bottom - top < 28)
        {
            var mid = (top + bottom) / 2;
            top = mid - 14;
            bottom = mid + 14;
        }
        if (right - left < 24) right = left + 24;

        var w = Math.Max(1, right - left);
        var h = Math.Max(1, bottom - top);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Black);
            var requested = new Rectangle(left, top, w, h);
            foreach (var screen in Screen.AllScreens)
            {
                var part = Rectangle.Intersect(requested, screen.Bounds);
                if (part.Width <= 0 || part.Height <= 0) continue;
                g.CopyFromScreen(part.Location, new Point(part.X - left, part.Y - top), part.Size,
                    CopyPixelOperation.SourceCopy);
            }
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
