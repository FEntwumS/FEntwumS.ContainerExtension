using ContainerExtension.Views;
using Docker.DotNet.Models;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Regression coverage for the dashboard skip-if-unchanged fingerprint. The prior implementation
/// hashed only the first five containers (<c>Take(5)</c>), so a count-stable state change in any
/// later container left the fingerprint unchanged and the dashboard failed to repaint.
/// </summary>
public sealed class DashboardFingerprintTests
{
    private static List<ContainerListResponse> Make(int n)
    {
        var list = new List<ContainerListResponse>(n);
        for (var i = 0; i < n; i++)
        {
            list.Add(new ContainerListResponse { ID = $"id{i}", State = "running" });
        }
        return list;
    }

    [Fact]
    public void ForContainers_IdenticalState_ProducesEqualFingerprint()
    {
        Assert.Equal(DashboardFingerprint.ForContainers(Make(8)), DashboardFingerprint.ForContainers(Make(8)));
    }

    [Fact]
    public void ForContainers_StateChangeBeyondFifthContainer_ChangesFingerprint()
    {
        var baseline = Make(8);
        var changed = Make(8);
        changed[5].State = "exited"; // the sixth container — ignored by the old Take(5) prefix
        Assert.NotEqual(DashboardFingerprint.ForContainers(baseline), DashboardFingerprint.ForContainers(changed));
    }

    // Two images of the same size, as the dashboard gets them from the engine.
    private static List<ImagesListResponse> Images(params string[] tags) =>
        [new() { ID = "sha256:a", Size = 1000, RepoTags = tags }, new() { ID = "sha256:b", Size = 1000, RepoTags = null }];

    [Fact]
    public void ForImages_SameImages_ProduceEqualFingerprint()
    {
        Assert.Equal(DashboardFingerprint.ForImages(Images("me/tool:1", "me/tool:2")), DashboardFingerprint.ForImages(Images("me/tool:1", "me/tool:2")));
    }

    [Theory]
    [InlineData("me/tool:new")]
    [InlineData("me/tool:old", "me/tool:new")]
    [InlineData]
    public void ForImages_AnotherTag_ChangesFingerprint(params string[] tags)
    {
        Assert.NotEqual(DashboardFingerprint.ForImages(Images("me/tool:old")), DashboardFingerprint.ForImages(Images(tags)));
    }

    [Fact]
    public void ForImages_AnotherImageOfTheSameSize_ChangesFingerprint()
    {
        var replaced = Images("me/tool:old");
        replaced[0].ID = "sha256:c";

        Assert.NotEqual(DashboardFingerprint.ForImages(Images("me/tool:old")), DashboardFingerprint.ForImages(replaced));
    }

    [Fact]
    public void ForContainers_CountChange_ChangesFingerprint()
    {
        Assert.NotEqual(DashboardFingerprint.ForContainers(Make(8)), DashboardFingerprint.ForContainers(Make(9)));
    }
}
