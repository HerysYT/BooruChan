using System;

namespace KinoshitaProductions.BooruNav.Media;

public static class VideoPlaybackSize
{
    public static bool NeedsReduction(int width, int height) => width > 0 && height > 0 &&
        (Math.Max(width, height) > 1920 || Math.Min(width, height) > 1080);

    public static (int Width, int Height) Fit1080(int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Video dimensions must be positive.");
        double scale = Math.Min(1, Math.Min(1920d / Math.Max(width, height), 1080d / Math.Min(width, height)));
        // H.264 hardware encoders generally need even dimensions.
        return (Math.Max(2, (int)(width * scale) / 2 * 2), Math.Max(2, (int)(height * scale) / 2 * 2));
    }
}
