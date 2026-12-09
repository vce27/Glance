using System.Drawing;
using System.Drawing.Imaging;

namespace Glance.Tests;

internal static class LayoutImageFixtures
{
    public static Bitmap Solid(Color color, int w = 64, int h = 64)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(color);
        return bmp;
    }

    public static Bitmap EmptyInpaint(int w = 160, int h = 80)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(40, 40, 44));
        g.FillRectangle(Brushes.White, 12, 14, w - 24, 18);
        g.FillRectangle(Brushes.White, 12, h / 2 + 4, w - 24, 18);
        return bmp;
    }

    public static Bitmap DiagramWithInk(int w = 160, int h = 80)
    {
        var bmp = EmptyInpaint(w, h);
        using var g = Graphics.FromImage(bmp);
        g.FillRectangle(Brushes.Black, 18, 18, w - 50, 10);
        g.FillRectangle(Brushes.Black, 18, h / 2 + 8, w - 60, 10);
        g.FillRectangle(Brushes.Black, w / 2 - 14, h / 2 - 12, 28, 16);
        return bmp;
    }

    public static Bitmap WhiteWithInkBlock()
    {
        var bmp = Solid(Color.White);
        using var g = Graphics.FromImage(bmp);
        g.FillRectangle(Brushes.Black, 8, 8, 40, 40);
        return bmp;
    }

    public static byte[] ToPngBytes(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}
