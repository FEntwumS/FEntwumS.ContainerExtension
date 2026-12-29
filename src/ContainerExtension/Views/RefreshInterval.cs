using System.Globalization;

namespace ContainerExtension.Views;

/// <summary>
/// Reads the setting <b>Dashboard Refresh</b>.
/// Kept free of any Avalonia dependency so the logic is unit-testable in isolation from the UI.
/// </summary>
internal static class RefreshInterval
{
    /// <summary>
    /// The seconds between two automatic refreshes for a value such as "30s" or "2m", and 0 for "Manual" or any other
    /// value that names no time.
    /// </summary>
    internal static int SecondsOf(string? setting)
    {
        if (string.IsNullOrEmpty(setting) ||
            !int.TryParse(setting.AsSpan(0, setting.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return 0;
        }
        return char.ToLowerInvariant(setting[^1]) switch
        {
            's' => number,
            'm' when number <= int.MaxValue / 60 => number * 60,
            _ => 0
        };
    }
}
