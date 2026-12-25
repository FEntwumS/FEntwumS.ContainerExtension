using System.Text.RegularExpressions;
using Docker.DotNet.Models;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// Tells a container engine on this machine from one elsewhere, for everything that only the kernel of this machine can
/// hand to a container, such as a socket or a device. The address alone does not tell: Docker Desktop, whose engine runs
/// in a virtual machine, serves a Unix socket on Linux as well, and a tunnel gives an engine far away a local address.
/// The properties are what this class reads of the machine; tests replace them.
/// </summary>
internal sealed partial class HostEngine
{
    internal const string KernelReleaseFile = "/proc/sys/kernel/osrelease";
    internal const string HostNameFile = "/proc/sys/kernel/hostname";

    internal bool IsLinux { get; init; } = OperatingSystem.IsLinux();

    internal Func<string> KernelRelease { get; init; } = static () => File.ReadAllText(KernelReleaseFile);

    // Not Environment.MachineName, which ends at the first dot, while an engine reports the whole name.
    internal Func<string> HostName { get; init; } = static () => File.ReadAllText(HostNameFile);

    // The start of a kernel release that has two numbers and not three, as in 6.12-1-amd64.
    [GeneratedRegex(@"\A(?<numbers>[0-9]+\.[0-9]+)(?!\.?[0-9])", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex TwoNumbers();

    /// <summary>
    /// Why the engine at <paramref name="engine"/> cannot hand a container what lives in the kernel of this machine, or
    /// null when it runs on that kernel. The kernel release in the engine's answer <paramref name="info"/> tells, and the
    /// host name in it, since another machine can run the same release.
    /// </summary>
    internal string? ReasonElsewhere(Uri? engine, SystemInfoResponse? info)
    {
        if (!IsLinux)
        {
            return "it works on Linux only";
        }
        if (engine == null || !(string.Equals(engine.Scheme, "unix", StringComparison.OrdinalIgnoreCase) || engine.IsLoopback))
        {
            return "the container engine runs on another machine";
        }
        if (string.IsNullOrWhiteSpace(info?.KernelVersion))
        {
            return "the container engine did not say which kernel it runs on";
        }
        if (!string.Equals(WithThreeNumbers(info.KernelVersion), WithThreeNumbers(KernelRelease()), StringComparison.Ordinal))
        {
            return "the container engine runs in a virtual machine, as Docker Desktop does";
        }
        return string.IsNullOrWhiteSpace(info.Name) || string.Equals(info.Name.Trim(), HostName().Trim(), StringComparison.OrdinalIgnoreCase)
            ? null
            : $"the container engine runs on another machine, '{info.Name.Trim()}'";
    }

    // Docker always reports three numbers, 6.12-1-amd64 as 6.12.0-1-amd64, while Podman and the kernel leave it as it is.
    private static string WithThreeNumbers(string release) => TwoNumbers().Replace(release.Trim(), "${numbers}.0");
}
