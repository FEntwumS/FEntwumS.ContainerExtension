namespace ContainerExtension.Services.Docker;

/// <summary>
/// What a run with USB access has to know of the machine OneWare Studio runs on. A test passes a machine of its own.
/// </summary>
internal sealed record UsbHost(bool IsLinux, Func<IReadOnlyList<string>> UserGroups, Func<string, bool> FolderExists)
{
    private const string RootGroup = "0";

    internal static UsbHost Current { get; } = new(OperatingSystem.IsLinux(), DaemonEndpointValidator.SupplementaryGroups, Directory.Exists);

    /// <summary>
    /// The groups through which a run opens the device nodes. The container has the uid and the primary group of the
    /// host user alone, but on Linux a udev rule often gives a board to a group such as plugdev, so the user's other
    /// groups go along. Elsewhere the engine runs in a virtual machine, where no udev rule of the user applies and the
    /// nodes belong to root, in OrbStack with the mode 0660, so the run joins the group root.
    /// </summary>
    internal IReadOnlyList<string> NodeGroups() => IsLinux ? UserGroups() : [RootGroup];

    /// <summary>
    /// Whether the engine behind <paramref name="daemon"/> runs on this machine and finds no USB bus here. An engine
    /// that runs elsewhere, such as in a virtual machine, answers for its own folder when the container is created.
    /// </summary>
    internal bool LacksUsbBus(Uri? daemon) =>
        IsLinux && string.Equals(daemon?.Scheme, "unix", StringComparison.OrdinalIgnoreCase) && !FolderExists(HostAccess.UsbBus);
}
