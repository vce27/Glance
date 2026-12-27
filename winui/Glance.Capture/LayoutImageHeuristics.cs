using System.Drawing;

namespace Glance.Capture;

/// <summary>
/// Decides whether a Youdao layout JPEG is safe to stretch into the selection.
/// Kept separate from the overlay form so paint code stays thin and heuristics stay testable.
/// </summary>
public static class LayoutImageHeuristics
{
    /// <summary>True when stretching the JPEG would show empty white bars / washout.</summary>
    public static bool ShouldSkip(Bitmap bmp)
        => LooksMostlyBlank(bmp) || LooksLikeEmptyInpaint(bmp);

    /// <summary>Near-all-white layout JPEG; stretching washes the selection white.</summary>
    public static bool LooksMostlyBlank(Bitmap bmp)
    {
        if (bmp.Width < 2 || bmp.Height < 2) return true;
        var nearWhite = 0;
        var samples = 0;
        const int stepX = 8;
        const int stepY = 8;
        for (var y = 0; y < bmp.Height; y += Math.Max(1, bmp.Height / stepY))
        for (var x = 0; x < bmp.Width; x += Math.Max(1, bmp.Width / stepX))
        {
            var c = bmp.GetPixel(x, y);
            samples++;
            if (IsNearWhite(c, 245))
                nearWhite++;
        }
        return samples > 0 && nearWhite * 10 >= samples * 9;
    }

    /// <summary>
    /// Failed Youdao inpaint: white text-replacement bars sandwiched in a darker crop, no ink glyphs.
    /// LooksMostlyBlank misses this because the surrounding UI stays dark.
    /// Requires dark chrome above and below the bars so a white page with a black mark is not flagged.
    /// </summary>
    public static bool LooksLikeEmptyInpaint(Bitmap bmp)
    {
        if (bmp.Width < 2 || bmp.Height < 2) return true;
        var stepY = Math.Max(1, bmp.Height / 24);
        var stepX = Math.Max(1, bmp.Width / 16);

        var whiteBandRows = 0;
        var inkOnWhiteBands = 0;
        var darkAbove = false;
        var darkBelow = false;
        var seenWhite = false;

        for (var y = 0; y < bmp.Height; y += stepY)
        {
            ClassifyRow(bmp, y, stepX, out var whiteBand, out var rowInk);
            if (whiteBand)
            {
                seenWhite = true;
                whiteBandRows++;
                inkOnWhiteBands += rowInk;
                continue;
            }

            if (!seenWhite) darkAbove = true;
            else darkBelow = true;
        }

        return whiteBandRows >= 2 && inkOnWhiteBands == 0 && darkAbove && darkBelow;
    }

    private static void ClassifyRow(Bitmap bmp, int y, int stepX, out bool whiteBand, out int rowInk)
    {
        var rowWhite = 0;
        var rowSamples = 0;
        var minWhiteX = int.MaxValue;
        var maxWhiteX = -1;
        for (var x = 0; x < bmp.Width; x += stepX)
        {
            var c = bmp.GetPixel(x, y);
            rowSamples++;
            if (IsNearWhite(c, 235))
            {
                rowWhite++;
                if (x < minWhiteX) minWhiteX = x;
                if (x > maxWhiteX) maxWhiteX = x;
            }
        }
        whiteBand = rowSamples > 0 && rowWhite * 100 >= rowSamples * 55;
        rowInk = 0;
        if (!whiteBand || maxWhiteX < minWhiteX) return;

        // Only count ink inside the white span — side chrome must not look like glyphs.
        for (var x = minWhiteX; x <= maxWhiteX; x += stepX)
        {
            var c = bmp.GetPixel(x, y);
            if (IsNearWhite(c, 235)) continue;
            var luma = (c.R * 30 + c.G * 59 + c.B * 11) / 100;
            if (luma < 120) rowInk++;
        }
    }

    private static bool IsNearWhite(Color c, int threshold)
        => c.A < 20 || (c.R >= threshold && c.G >= threshold && c.B >= threshold);
}
