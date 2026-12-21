using ContainerExtension.Views;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The box of the Toolchain Environment section must show the image that runs use: the one the setting names.
/// </summary>
public sealed class ToolchainImageBoxTests
{
    private static readonly string[] Tags = ["latest", "v5.040"];

    [Fact]
    public void PickingTheFirstImageAgain_ReportsItLikeAnyOther()
    {
        var picked = new List<string>();
        var box = ToolchainImageBox.Create("verilator/verilator:v5.040", Tags, picked.Add);
        Assert.Equal("verilator/verilator:v5.040", box.SelectedItem);
        Assert.Empty(picked);

        box.SelectedItem = "verilator/verilator:latest";
        box.SelectedItem = "verilator/verilator:v5.040";

        Assert.Equal(["verilator/verilator:latest", "verilator/verilator:v5.040"], picked);
    }

    [Theory]
    [InlineData("verilator/verilator:no-such-tag")] // a tag that is not among the newest ones the registry returns
    [InlineData("verilator/verilator:LATEST")]      // tags are case-sensitive, so this one is not latest
    [InlineData("verilator/verilator")]             // no tag at all
    public void ActiveImageThatTheTagsLeaveOut_IsOfferedAndShown(string activeImage)
    {
        var box = ToolchainImageBox.Create(activeImage, Tags, _ => { });

        Assert.Equal(activeImage, box.SelectedItem);
        Assert.Equal([activeImage, "verilator/verilator:latest", "verilator/verilator:v5.040"], box.Items.OfType<string>());
    }

    [Theory]
    [InlineData("verilator/verilator@sha256:0123")]
    [InlineData("verilator/verilator:v5.040@sha256:0123")]
    public void ActiveImageWithDigest_IsShownBesideTheTagsOfItsRepository(string activeImage)
    {
        var box = ToolchainImageBox.Create(activeImage, Tags, _ => { });

        Assert.Equal(activeImage, box.SelectedItem);
        Assert.Equal([activeImage, "verilator/verilator:latest", "verilator/verilator:v5.040"], box.Items.OfType<string>());
    }
}
