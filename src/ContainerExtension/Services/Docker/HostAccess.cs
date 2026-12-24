using Docker.DotNet.Models;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// What a run may get of the host besides the project. There is one kind, the USB bus, which a programmer gets while
/// the setting USB Access for Programmers is on; <see cref="EnsureNothingElse"/> refuses any other device or mount. The
/// container stays unprivileged and without capabilities.
/// </summary>
internal static class HostAccess
{
    internal const string UsbBus = "/dev/bus/usb";

    // Reading and writing, but no mknod, for the character devices of major 189, which the kernel gives the nodes of
    // the USB devices (USB_DEVICE_MAJOR in include/linux/usb.h).
    internal const string UsbDeviceRule = "c 189:* rw";

    private const string RootGroup = "0";

    /// <summary>
    /// Adds the USB bus to the request. The folder is mounted rather than each device handed over, since a board that
    /// reconnects while it is programmed comes back as a new node, and a mounted node keeps the owner, the group and
    /// the access list that the host's udev rules gave it. A mount of the type bind fails when the folder is missing,
    /// where a bind in the form source:target would create it.
    /// </summary>
    internal static void GrantUsbBus(HostConfig hostConfig, bool isRootless, IReadOnlyList<string> groups)
    {
        hostConfig.Mounts = new List<Mount> { new() { Type = "bind", Source = UsbBus, Target = UsbBus } };
        if (isRootless)
        {
            // A rootless engine sets no device rules, and Podman refuses a run that names one. Its container runs as
            // the host user, whose other groups do not exist inside.
            return;
        }
        hostConfig.DeviceCgroupRules = new List<string> { UsbDeviceRule };
        if (groups.Count > 0)
        {
            hostConfig.GroupAdd = groups.ToList();
        }
    }

    /// <summary>
    /// The groups through which a run opens the nodes. The container has the uid and the primary group of the host user
    /// alone, but on Linux a udev rule often gives a board to a group such as plugdev, so the user's other groups go
    /// along. Elsewhere the engine runs in a virtual machine, where no udev rule of the user applies and the nodes
    /// belong to root, in OrbStack with the mode 0660, so the run joins the group root.
    /// </summary>
    internal static IReadOnlyList<string> UsbGroups(bool hostIsLinux, IReadOnlyList<string>? hostGroups) =>
        hostIsLinux ? hostGroups ?? [] : [RootGroup];

    /// <summary>
    /// Throws <see cref="DockerExecutionException"/> when the request asks for a device, a device rule or a mount other
    /// than the USB bus, or for the USB bus although the run gets none.
    /// </summary>
    internal static void EnsureNothingElse(HostConfig hostConfig, bool usbBus)
    {
        var refused = (hostConfig.Mounts ?? []).Where(mount => !usbBus || !IsUsbBus(mount)).Select(mount => mount.Source)
            .Concat((hostConfig.DeviceCgroupRules ?? []).Where(rule => !usbBus || !string.Equals(rule, UsbDeviceRule, StringComparison.Ordinal)))
            .Concat((hostConfig.Devices ?? []).Select(device => device.PathOnHost))
            .ToList();
        if (refused.Count > 0)
        {
            throw new DockerExecutionException($"Access of a container to '{refused[0]}' on the host is blocked for security reasons.");
        }
    }

    /// <summary>
    /// Fails a run that gets the USB bus when this machine has none, before an image is pulled for it. An engine that
    /// runs elsewhere, such as in a virtual machine, answers for its own folder when the container is created.
    /// </summary>
    internal static void EnsureUsbBusExists(HostConfig hostConfig, bool engineRunsHere, Func<string, bool> folderExists)
    {
        if (engineRunsHere && (hostConfig.Mounts ?? []).Any(IsUsbBus) && !folderExists(UsbBus))
        {
            throw new DockerExecutionException($"USB Access for Programmers is on, but this machine has no {UsbBus}.");
        }
    }

    private static bool IsUsbBus(Mount mount) =>
        string.Equals(mount.Type, "bind", StringComparison.Ordinal) &&
        string.Equals(mount.Source, UsbBus, StringComparison.Ordinal) &&
        string.Equals(mount.Target, UsbBus, StringComparison.Ordinal);
}
