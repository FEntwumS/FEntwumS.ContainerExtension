using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Check for Updates &amp; Pull removed every image without a tag from the engine, those of other projects included. It
/// now removes the image that its pull has replaced, and no other one.
/// </summary>
public sealed class ReplacedImageTests
{
    private const string Reference = "hdlc/impl:latest";

    // An image as the engine lists it once it was pulled: with a digest for the repository of each of its tags.
    private static ImagesListResponse Image(string id, params string[] tags) => new()
    {
        ID = id,
        RepoTags = tags,
        RepoDigests = [.. tags.Where(tag => tag[0] != '<').Select(tag => $"{tag[..tag.LastIndexOf(':')]}@sha256:{new string('a', 64)}")],
    };

    private static ContainerListResponse ContainerOf(string imageId) => new() { ID = "c", ImageID = imageId, State = "exited" };

    [Fact]
    public void FindReplacedImage_ReturnsTheOldImageAloneAmongOthersWithoutATag()
    {
        ImagesListResponse[] before = [Image("other-1"), Image("old", Reference), Image("other-2", "<none>:<none>"), Image("base", "ubuntu:24.04")];
        ImagesListResponse[] after = [Image("other-1"), Image("old"), Image("other-2", "<none>:<none>"), Image("new", Reference), Image("base", "ubuntu:24.04")];

        Assert.Equal("old", DockerImageManager.FindReplacedImage(Reference, before, after, []));
    }

    [Fact]
    public void FindReplacedImage_KeepsAnImageThatIsStillNeeded()
    {
        ImagesListResponse[] before = [Image("old", Reference, "me/impl:tested")];

        // The pull found nothing newer.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, before, []));
        // The old image has another tag.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, [Image("old", "me/impl:tested"), Image("new", Reference)], []));
        // A container was created from it.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, [Image("old"), Image("new", Reference)], [ContainerOf("new"), ContainerOf("old")]));
    }

    [Fact]
    public void FindReplacedImage_ReturnsNoneWhenTheListsDoNotShowIt()
    {
        ImagesListResponse[] before = [Image("other"), Image("old", Reference)];
        ImagesListResponse[] after = [Image("other"), Image("old"), Image("new", Reference)];

        // The first pull of the image, and a list without an answer.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, [Image("other")], after, []));
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, [], []));
        // Somebody else removed the old image meanwhile.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, [Image("other"), Image("new", Reference)], []));
        // A digest always names the same image.
        Assert.Null(DockerImageManager.FindReplacedImage($"hdlc/impl@sha256:{new string('a', 64)}", before, after, []));
        // The lists are the last ones known, since the engine refused a new one.
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, new DockerImageManager.LastKnownImageCollection(before), after, []));
        Assert.Null(DockerImageManager.FindReplacedImage(Reference, before, new DockerImageManager.LastKnownImageCollection(after), []));
    }

    // An image that was built or loaded here under the name has no digest of the registry, so nobody else has it.
    [Theory]
    [InlineData(null)]
    [InlineData("me/impl@sha256:0")]
    public void FindReplacedImage_KeepsAnImageThatNoRegistryKnowsByTheName(string? digest)
    {
        var mine = Image("mine", Reference);
        mine.RepoDigests = digest is null ? null : [digest];

        Assert.Null(DockerImageManager.FindReplacedImage(Reference, [mine], [Image("mine"), Image("new", Reference)], []));
    }

    [Theory]
    [InlineData("hdlc/impl", "hdlc/impl:latest")]
    [InlineData("hdlc/impl:latest", "docker.io/hdlc/impl:latest")]          // Podman spells the registry out.
    [InlineData("docker.io/library/ubuntu:24.04", "ubuntu:24.04")]
    [InlineData("localhost:5000/tool", "localhost:5000/tool:latest")]
    public void FindReplacedImage_KnowsTheTagAsTheEngineListsIt(string reference, string tag)
    {
        Assert.Equal("old", DockerImageManager.FindReplacedImage(reference, [Image("old", tag)], [Image("old"), Image("new", tag)], []));
    }

    [Theory]
    [InlineData("hdlc/impl:latest", "quay.io/hdlc/impl:latest")]
    [InlineData("hdlc/impl:latest", "hdlc/impl:yosys")]
    [InlineData("hdlc/impl:latest", "me/hdlc/impl:latest")]
    public void FindReplacedImage_TakesNoOtherImageForTheReference(string reference, string tag)
    {
        Assert.Null(DockerImageManager.FindReplacedImage(reference, [Image("old", tag)], [Image("old"), Image("new", tag)], []));
    }
}
