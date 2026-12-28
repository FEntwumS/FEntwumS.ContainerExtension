using System.Collections.Frozen;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Lists the images of the engine for the dashboard, and updates, removes and prunes them.
/// </summary>
public sealed class DockerImageManager : IDisposable
{
    private static readonly System.Diagnostics.ActivitySource ImageActivitySource = new("OneWare.ContainerExtension.Image");
    private static readonly SemaphoreSlim PruneSemaphore = new(1, 1);
    private static readonly FrozenDictionary<string, IDictionary<string, bool>> DanglingFilters =
        new Dictionary<string, IDictionary<string, bool>>(StringComparer.Ordinal)
        {
            { "dangling", new Dictionary<string, bool>(StringComparer.Ordinal) { { "true", true } }.ToFrozenDictionary(StringComparer.Ordinal) }
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private readonly DockerClient _client;
    private readonly SemaphoreSlim _listImagesSemaphore = new(1, 1);

    // The prune semaphore is static (process-lifetime); only the per-instance gate is owned here.
    public void Dispose() => _listImagesSemaphore.Dispose();

    public DockerImageManager(DockerClient client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    private static bool CheckFreeDiskSpace(long requiredBytes, out string? errorMessage)
    {
        errorMessage = null;
        // Docker's image store determines whether a pull fits, not the host UserProfile volume. On macOS
        // and Windows the daemon runs inside a VM, so host free space here is unrelated to the store and
        // this check would spuriously abort (or falsely pass); skip it and let the daemon report a real
        // out-of-space error. On native Linux the UserProfile and /var/lib/docker usually share a volume,
        // so the check stays a useful rough pre-flight.
        if (!OperatingSystem.IsLinux())
        {
            return true;
        }
        try
        {
            var path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(path))
            {
                path = OperatingSystem.IsWindows() ? "C:\\" : "/";
            }
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root))
            {
                root = OperatingSystem.IsWindows() ? "C:\\" : "/";
            }
            var drive = new DriveInfo(root);
            if (drive.AvailableFreeSpace < requiredBytes)
            {
                errorMessage = $"Insufficient disk space on host system. Free: {drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0):N1} GB, Required: {requiredBytes / (1024.0 * 1024.0 * 1024.0):N1} GB.";
                return false;
            }
        }
        catch (Exception)
        {
            // Fail open
        }
        return true;
    }

    private IList<ImagesListResponse>? _cachedImages;
    private long _cacheExpiration;
    private readonly System.Threading.Lock _cacheLock = new();

    private void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cachedImages = null;
            _cacheExpiration = 0;
        }
        ContainerExtension.Registry.RegistryClient.InvalidateTagsCache();
    }

    public async Task<IList<ImagesListResponse>> ListImagesAsync(CancellationToken ct = default)
    {
        lock (_cacheLock)
        {
            if (_cachedImages != null && Environment.TickCount64 < _cacheExpiration)
            {
                return _cachedImages;
            }
        }

        await _listImagesSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock (_cacheLock)
            {
                if (_cachedImages != null && Environment.TickCount64 < _cacheExpiration)
                {
                    return _cachedImages;
                }
            }

            var images = await _client.Images.ListImagesAsync(
              new ImagesListParameters { All = false }, ct).ConfigureAwait(false);
            lock (_cacheLock)
            {
                _cachedImages = images;
                _cacheExpiration = Environment.TickCount64 + 2_000;
            }
            return images;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ContainerTelemetry.TrackError("DockerImageManager", "ListImagesAsync failed", ex);
            lock (_cacheLock)
            {
                if (_cachedImages != null)
                {
                    return _cachedImages;
                }
            }
            return Array.Empty<ImagesListResponse>();
        }
        finally
        {
            _listImagesSemaphore.Release();
        }
    }

    public async Task RemoveImageAsync(string imageId, CancellationToken ct = default)
    {
        using var activity = ImageActivitySource.StartActivity("DockerImageManager.RemoveImage");
        activity?.SetTag("image.id", imageId);
        if (string.IsNullOrWhiteSpace(imageId))
        {
            throw new ArgumentException("Image ID cannot be null or whitespace.", nameof(imageId));
        }
        ct.ThrowIfCancellationRequested();
        try
        {
            await _client.Images.DeleteImageAsync(
              imageId, new ImageDeleteParameters { Force = false }, ct).ConfigureAwait(false);
        }
        catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict || ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            ContainerTelemetry.TrackError("DockerImageManager", $"Conflict or not found during deletion of image '{imageId.ShortId()}'", ex);
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
        {
            ContainerTelemetry.TrackError("DockerImageManager", $"Failed to delete image '{imageId.ShortId()}'", ex);
            throw;
        }
        finally
        {
            InvalidateCache();
        }
    }

    /// <summary>
    /// The images among <paramref name="used"/> that Update Tool Images can pull again, each with the platform it has
    /// here: those that are on this machine and come from a registry under a name that can move. The build-only
    /// toolchain image is on none, and a digest always names the same image.
    /// </summary>
    internal async Task<IReadOnlyList<(string Image, string? Platform)>> FindUpdatableAsync(IEnumerable<string> used, CancellationToken ct)
    {
        var found = new List<(string Image, string? Platform)>();
        foreach (var image in used.Select(ImagePull.Reference).Distinct(StringComparer.Ordinal))
        {
            if (ContainerExtensionModule.IsBuildOnlyImage(image) || image.Contains('@', StringComparison.Ordinal))
            {
                continue;
            }
            try
            {
                var local = await _client.Images.InspectImageAsync(image, ct).ConfigureAwait(false);
                var parts = new[] { local.Os, local.Architecture, local.Variant }.Where(part => !string.IsNullOrEmpty(part));
                found.Add((image, string.IsNullOrEmpty(local.Architecture) ? null : string.Join('/', parts)));
            }
            catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // Not on this machine: the first run that needs it pulls it.
            }
        }
        return found;
    }

    /// <summary>Pulls each image again for its platform, and says how many came and which failed.</summary>
    internal async Task<(int Pulled, IReadOnlyList<string> Failed)> UpdateAsync(
        IReadOnlyList<(string Image, string? Platform)> images, Action<string>? progress, CancellationToken ct)
    {
        using var activity = ImageActivitySource.StartActivity("DockerImageManager.UpdateImages");
        if (!CheckFreeDiskSpace(1024 * 1024 * 1024, out var spaceError))
        {
            throw new DockerExecutionException($"Nothing was pulled. {spaceError}");
        }

        var failed = new List<string>();
        try
        {
            foreach (var (image, platform) in images)
            {
                progress?.Invoke($"Pulling {image}...");
                try
                {
                    await ImagePull.PullAsync(_client, image, platform, null, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
                {
                    ContainerTelemetry.TrackError("DockerImageManager", $"The update of '{image}' failed", ex);
                    failed.Add(image);
                }
            }
        }
        finally
        {
            InvalidateCache();
        }
        return (images.Count - failed.Count, failed);
    }

    public async Task<int> PruneDanglingImagesAsync(CancellationToken ct = default)
    {
        await PruneSemaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var response = await _client.Images.PruneImagesAsync(
              new ImagesPruneParameters { Filters = DanglingFilters }, ct).ConfigureAwait(false);

            InvalidateCache();
            return response.ImagesDeleted?.Count ?? 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ContainerTelemetry.TrackError("DockerImageManager", "Dangling image prune failed", ex);
            return 0;
        }
        finally
        {
            PruneSemaphore.Release();
        }
    }

    // An image is "unused"/reclaimable when it carries no real repository tag — an untagged or dangling
    // <none> image. The /images/json list endpoint leaves per-image container counts unpopulated (-1), so
    // this tag-based test is the reliable signal shared by the reclaimable-size metric and the unused-image
    // count (which previously read the always-(-1) Containers field and so always reported zero).
    internal static bool IsUnusedImage(ImagesListResponse image)
        => image.RepoTags is null || image.RepoTags.Count == 0 || image.RepoTags.All(t => t != null && t.Contains("<none>", StringComparison.Ordinal));

    public static (int imageCount, long totalSizeBytes, long reclaimableBytes) ComputeDiskUsage(IList<ImagesListResponse>? images, CancellationToken ct = default)
    {
        if (images == null || images.Count == 0)
        {
            return (0, 0, 0);
        }

        if (images.Count == 1)
        {
            var single = images[0];
            if (single == null || string.IsNullOrEmpty(single.ID))
            {
                return (0, 0, 0);
            }
            long rec = IsUnusedImage(single) ? single.Size : 0;
            return (1, single.Size, rec);
        }

        var seenIds = new HashSet<string>(images.Count, StringComparer.Ordinal);
        int count = 0;
        long total = 0;
        long reclaimable = 0;

        foreach (var i in images)
        {
            ct.ThrowIfCancellationRequested();
            if (i == null || string.IsNullOrEmpty(i.ID) || !seenIds.Add(i.ID))
            {
                continue;
            }

            count++;
            unchecked
            {
                total += i.Size;
            }

            if (IsUnusedImage(i))
            {
                unchecked
                {
                    reclaimable += i.Size;
                }
            }
        }

        return (count, total, reclaimable);
    }
}
