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
