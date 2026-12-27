namespace RotatingArtLauncher;

internal static class GameDisplaySize
{
    // Legacy's desktop menus need an 800x600 logical canvas. Preserve aspect
    // ratio in both orientations without restricting supported orientations.
    public static (int Width, int Height) FitLegacy(int width, int height)
    {
        if (width <= 0 || height <= 0) return (0, 0);
        var scale = Math.Max(1d, Math.Max(800d / width, 600d / height));
        return ((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale));
    }

    // iPhone panels are high-density and much wider than desktop's 16:9
    // canvas. Give tML a 600-pixel-high backbuffer so its fixed menu stack,
    // UIScale and touch coordinates agree, then let iOS stretch the result.
    public static (int Width, int Height) FitCompactPhone(int width, int height)
    {
        if (width <= 0 || height <= 0) return (0, 0);
        if (height < 700 || width / (double)height < 1.7) return (width, height);
        var scale = 600d / height;
        return (RoundEven(width * scale), RoundEven(height * scale));
    }

    private static int RoundEven(double value) =>
        Math.Max(2, (int)Math.Round(value / 2d, MidpointRounding.AwayFromZero) * 2);
}
