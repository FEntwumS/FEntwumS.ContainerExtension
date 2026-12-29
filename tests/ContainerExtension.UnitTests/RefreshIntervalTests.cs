using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The dashboard compares the setting Dashboard Refresh with the interval it runs at. "Manual" left the seconds of the
/// interval before it in place, so the two could not be told apart.
/// </summary>
public sealed class RefreshIntervalTests
{
    [Theory]
    [InlineData("2s", 2)]
    [InlineData("60s", 60)]
    [InlineData("120S", 120)]
    [InlineData("2m", 120)]
    [InlineData("Manual", 0)]
    [InlineData("", 0)]
    [InlineData(null, 0)]
    [InlineData("s", 0)]
    [InlineData("0s", 0)]
    [InlineData("-2s", 0)]
    [InlineData("30", 0)]
    [InlineData("99999999m", 0)]
    public void SecondsOf_ReadsATimeAndTakesAnythingElseAsManual(string? setting, int expected)
    {
        Assert.Equal(expected, RefreshInterval.SecondsOf(setting));
    }
}
