using ContainerExtension.Services.Docker;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The build-only toolchain image is known under both names a local build gets: fentwums/oss-cad-suite on Docker,
/// and localhost/fentwums/oss-cad-suite on Podman, which prepends the registry name localhost to a built image
/// whose name carries no registry. Neither is pulled, by a run or by Update All Images.
/// </summary>
public sealed class BuildOnlyImageNameTests
{
    [Theory]
    [InlineData("fentwums/oss-cad-suite:latest", true)]
    [InlineData("localhost/fentwums/oss-cad-suite:latest", true)]
    [InlineData("LOCALHOST/fentwums/oss-cad-suite:2026-11-28", true)]
    [InlineData("localhost:5000/fentwums/oss-cad-suite:latest", false)]
    [InlineData("localhost/hdlc/ghdl:yosys", false)]
    [InlineData("hdlc/ghdl:yosys", false)]
    public void IsBuildOnlyImage_KnowsTheDockerAndThePodmanName(string image, bool buildOnly)
    {
        Assert.Equal(buildOnly, ContainerExtensionModule.IsBuildOnlyImage(image));
    }

    [Theory]
    [InlineData("fentwums/oss-cad-suite:latest", false)]
    [InlineData("localhost/fentwums/oss-cad-suite:latest", false)]
    [InlineData("localhost/fentwums/oss-cad-suite:2026-11-28", false)]
    [InlineData("hdlc/ghdl:yosys", true)]
    [InlineData("ghcr.io/example/tool:1.0", true)]
    [InlineData("<none>:<none>", false)]
    [InlineData(null, false)]
    public void UpdateAllImages_PullsNoNameOfTheBuildOnlyImage(string? tag, bool pulled)
    {
        Assert.Equal(pulled, DockerImageManager.IsUpdateTarget(tag));
    }
}
