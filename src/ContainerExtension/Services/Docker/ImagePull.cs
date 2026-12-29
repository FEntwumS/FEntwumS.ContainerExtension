using ContainerExtension.Validations;
using Docker.DotNet;
using Docker.DotNet.Models;
using OneWare.Essentials.Services;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// The one way the extension asks the daemon's API for an image: for a run, at the start and for Update Tool Images.
/// </summary>
internal static class ImagePull
{
    /// <summary>
    /// The reference to ask the daemon for when it pulls <paramref name="image"/>. A pull that names neither a tag nor
    /// a digest downloads every tag of the repository, while a run of such a name takes <c>latest</c>; so the pull
    /// names <c>latest</c> as well.
    /// </summary>
    internal static string Reference(string image)
    {
        var hasTagOrDigest = image.Contains('@', StringComparison.Ordinal)
            || image.IndexOf(':', image.LastIndexOf('/') + 1) >= 0;
        return hasTagOrDigest ? image : image + ":latest";
    }

    /// <summary>
    /// The digest by which the registry of <paramref name="image"/> knows the image that the engine
    /// <paramref name="inspected"/> under that name. The engine lists a digest for every repository it knows the image
    /// from, and another repository's says nothing about this one. Without a digest of its own the image has its ID,
    /// marked with <c>local:</c>, since no other engine knows it.
    /// </summary>
    internal static string DigestOf(string image, ImageInspectResponse inspected)
    {
        var repository = DockerImageFormatValidation.RepositoryOf(image);
        var reference = inspected.RepoDigests?.FirstOrDefault(digest => DockerImageFormatValidation.RepositoryOf(digest) == repository);
        return reference is null ? $"local:{inspected.ID}" : reference[(reference.IndexOf('@', StringComparison.Ordinal) + 1)..];
    }

    /// <summary>
    /// The reference that names the image of a run on every machine, from the <paramref name="digest"/> recorded for
    /// it. Null for a run on the host and for an image without a digest of its registry. Docker's containerd image store
    /// lists a digest for an image built here too, so the build-only image is told by its name.
    /// </summary>
    internal static string? PinnedReference(string image, string? digest) =>
        digest?.StartsWith("sha256:", StringComparison.Ordinal) == true && !ContainerExtensionModule.IsBuildOnlyImage(image)
            ? $"{image.Split('@')[0]}@{digest}"
            : null;

    /// <summary>The platform that the setting <b>Image Platform</b> names, or null for <c>auto</c>.</summary>
    internal static string? PlatformOf(ISettingsService settings)
    {
        var platform = settings.SafeGetSetting<string>(ContainerExtensionModule.PlatformSetting, "auto")?.Trim();
        return string.IsNullOrEmpty(platform) || string.Equals(platform, "auto", StringComparison.OrdinalIgnoreCase) ? null : platform;
    }

    /// <summary>
    /// Pulls <paramref name="image"/> once, for <paramref name="platform"/> when one is given. The daemon passes on the
    /// refusal of a registry as an error status or, once its answer has begun, in a line of an answer whose status is
    /// 200; either way this throws an exception that names the reason.
    /// </summary>
    internal static async Task PullAsync(DockerClient client, string image, string? platform, Action<JSONMessage>? onMessage, CancellationToken ct)
    {
        string? refusal = null;
        var progress = new InlineProgress<JSONMessage>(message =>
        {
            if (message is null)
            {
                return;
            }
            refusal ??= message.Error?.Message ?? message.ErrorMessage;
            onMessage?.Invoke(message);
        });
        await client.Images.CreateImageAsync(
            new ImagesCreateParameters { FromImage = Reference(image), Platform = platform }, null, progress, ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(refusal))
        {
            throw new DockerExecutionException($"Failed to pull image '{image}': {refusal}");
        }
    }
}
