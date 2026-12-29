using Avalonia.Media;

namespace ContainerExtension.Views;

/// <summary>
/// Contrast as WCAG 2.2 defines it (success criterion 1.4.3). The host names its colours for its own controls, and
/// several of them are too pale for a text of this size on the background of the same theme.
/// </summary>
internal static class ReadableColor
{
    /// <summary>What a text below 24 px, or below 18.5 px in bold, needs at least.</summary>
    internal const double Minimum = 4.5;

    private const int Steps = 40;

    /// <summary>
    /// The colour closest to <paramref name="color"/> that holds <see cref="Minimum"/> against each of
    /// <paramref name="others"/>: darker beside light colours, lighter beside dark ones, unchanged where it holds already.
    /// It serves a text on its backgrounds as well as a background under its text.
    /// </summary>
    internal static Color Beside(Color color, params ReadOnlySpan<Color> others)
    {
        var start = Over(color, others[0]);
        var end = Luminance(others[0]) > 0.18 ? Colors.Black : Colors.White;
        for (var step = 0; step < Steps; step++)
        {
            var share = (byte)Math.Round(255.0 * step / Steps);
            var candidate = Over(new Color(share, end.R, end.G, end.B), start);
            if (HoldsBeside(candidate, others))
            {
                return candidate;
            }
        }
        return end;
    }

    /// <summary>The opaque colour that shows when <paramref name="top"/> lies on the opaque <paramref name="below"/>.</summary>
    internal static Color Over(Color top, Color below)
    {
        var share = top.A / 255.0;
        return Color.FromRgb(Mix(top.R, below.R), Mix(top.G, below.G), Mix(top.B, below.B));

        byte Mix(byte upper, byte lower) => (byte)Math.Round((upper * share) + (lower * (1 - share)));
    }

    internal static double Contrast(Color first, Color second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static bool HoldsBeside(Color color, ReadOnlySpan<Color> others)
    {
        foreach (var other in others)
        {
            if (Contrast(color, other) < Minimum)
            {
                return false;
            }
        }
        return true;
    }

    private static double Luminance(Color color)
    {
        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }
}
