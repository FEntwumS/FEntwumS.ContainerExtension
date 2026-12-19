using System.Globalization;
using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The dashboard shows memory and image sizes in one format. Each step divides by 1024, so the units are
/// the binary ones, and the decimal point does not depend on the system's culture.
/// </summary>
public sealed class ByteSizeTests
{
    [Theory]
    [InlineData(0L, "0.0 B")]
    [InlineData(1023L, "1023.0 B")]
    [InlineData(1024L, "1.0 KiB")]
    [InlineData(1536L, "1.5 KiB")]
    [InlineData(3L * 1024 * 1024, "3.0 MiB")]
    [InlineData(5L * 1024 * 1024 * 1024 / 2, "2.5 GiB")]
    [InlineData(2L * 1024 * 1024 * 1024 * 1024, "2.0 TiB")]
    [InlineData(2048L * 1024 * 1024 * 1024 * 1024, "2048.0 TiB")]
    public void Format_UsesBinaryUnits(long bytes, string expected)
    {
        Assert.Equal(expected, ByteSize.Format(bytes));
    }

    [Fact]
    public void Format_NegativeCount_IsUnknown()
    {
        Assert.Equal("unknown", ByteSize.Format(-1));
    }

    [Fact]
    public void Format_IgnoresTheCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1.5 KiB", ByteSize.Format(1536));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
