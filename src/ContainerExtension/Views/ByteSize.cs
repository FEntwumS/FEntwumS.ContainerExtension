using System.Globalization;

namespace ContainerExtension.Views;

/// <summary>
/// The one byte-size format of the diagnostics dashboard, for memory and image sizes alike.
/// Kept free of any Avalonia dependency so the logic is unit-testable in isolation from the UI.
/// </summary>
internal static class ByteSize
{
    private static readonly string[] Units = { "B", "KiB", "MiB", "GiB", "TiB" };

    /// <summary>
    /// Formats a byte count in binary units with one decimal (e.g. "1.5 GiB"), or "unknown" when the
    /// count is negative. The units are named KiB, MiB and so on because each step divides by 1024; the
    /// invariant culture keeps the decimal point the same on every system.
    /// </summary>
    internal static string Format(long bytes)
    {
        if (bytes < 0) return "unknown";
        double size = bytes;
        int i = 0;
        while (size >= 1024 && i < Units.Length - 1) { size /= 1024; i++; }
        return string.Create(CultureInfo.InvariantCulture, $"{size:F1} {Units[i]}");
    }
}
