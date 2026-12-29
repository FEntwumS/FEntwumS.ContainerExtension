using Avalonia.Media;
using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The colours of the Container Dashboard hold the contrast of WCAG 2.2 for a text of its size, 4.5:1, whatever the
/// theme of the host names. The first colours are those of OneWare Studio, dark and light.
/// </summary>
public sealed class ReadableColorTests
{
    private static readonly Color[] Dark = [Color.Parse("#282828"), Color.Parse("#1E1E1E"), Color.Parse("#2E2E2E")];
    private static readonly Color[] Light = [Color.Parse("#FFFFFF"), Color.Parse("#FAFAFD"), Color.Parse("#F0F1F5")];

    [Theory]
    [InlineData("#CC119EDA")] // the accent, which the host has slightly transparent
    [InlineData("#FF0000")] // the red of an error
    [InlineData("#2E9E4F")]
    [InlineData("#C77F0A")]
    [InlineData("#808080")]
    public void ATextIsReadableOnEveryBackgroundOfBothThemes(string color)
    {
        foreach (var backgrounds in new[] { Dark, Light })
        {
            var text = ReadableColor.Beside(Color.Parse(color), backgrounds);

            Assert.Equal(255, text.A);
            Assert.All(backgrounds, background => Assert.InRange(ReadableColor.Contrast(text, background), 4.5, 7.5));
        }
    }

    // A button and the banner have a colour of their own under a text that is given.
    [Theory]
    [InlineData("#119EDA", "#FFFFFF")]
    [InlineData("#CA545E", "#1F2329")]
    [InlineData("#0C68A5", "#D6D2D2")]
    public void ABackgroundIsMovedAwayFromItsText(string background, string text)
    {
        var moved = ReadableColor.Beside(Color.Parse(background), Color.Parse(text));

        Assert.InRange(ReadableColor.Contrast(moved, Color.Parse(text)), 4.5, 5.5);
    }

    [Fact]
    public void AColorThatIsReadableAlreadyStaysAsItIs()
    {
        var text = Color.Parse("#1F2329");

        Assert.Equal(text, ReadableColor.Beside(text, Light));
    }

    // 21:1 is the largest contrast there is, and #767676 the palest grey that WCAG accepts on white.
    [Theory]
    [InlineData("#000000", "#FFFFFF", 21.0)]
    [InlineData("#767676", "#FFFFFF", 4.54)]
    [InlineData("#FFFFFF", "#FFFFFF", 1.0)]
    public void TheContrastIsThatOfWcag(string first, string second, double expected)
    {
        Assert.Equal(expected, ReadableColor.Contrast(Color.Parse(first), Color.Parse(second)), 0.01);
        Assert.Equal(expected, ReadableColor.Contrast(Color.Parse(second), Color.Parse(first)), 0.01);
    }
}
