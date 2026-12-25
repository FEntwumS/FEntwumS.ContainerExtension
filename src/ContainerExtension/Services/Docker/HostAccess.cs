using Docker.DotNet.Models;

namespace ContainerExtension.Services.Docker;

/// <summary>
/// What a run may get of the host besides the project. There are two kinds: the USB bus, which a programmer gets while
/// the setting USB Access for Programmers is on, and the socket of the current X11 display, which a graphical tool gets
/// while the setting Display Access for Graphical Tools is on. <see cref="EnsureNothingElse"/> refuses any other device
/// or mount. The container stays unprivileged and without capabilities, and <see cref="RemoveCodeVariables"/> keeps the
/// variables of a project from choosing the program that gets the access.
/// </summary>
internal static class HostAccess
{
    internal const string UsbBus = "/dev/bus/usb";

    // Reading and writing, but no mknod, for the character devices of major 189, which the kernel gives the nodes of
    // the USB devices (USB_DEVICE_MAJOR in include/linux/usb.h).
    internal const string UsbDeviceRule = "c 189:* rw";

    // The variables that decide which code runs, in place of the tool or before it.
    private static readonly string[] CodeVariables =
    [
        // Where the shell looks for a program, what it runs first, and where the C library looks for its modules.
        "PATH", "CDPATH", "ENV", "PS4", "SHELLOPTS", "GCONV_PATH",
        // Where GTK with its image and file libraries, Qt and Tk look for the modules they load.
        "GTK_MODULES", "GTK2_MODULES", "GTK3_MODULES", "GTK_PATH", "GTK_EXE_PREFIX", "GTK_IM_MODULE_FILE", "GTK2_RC_FILES",
        "GDK_PIXBUF_MODULE_FILE", "GDK_PIXBUF_MODULEDIR", "GIO_MODULE_DIR", "GIO_EXTRA_MODULES",
        "QT_PLUGIN_PATH", "QT_QPA_PLATFORM_PLUGIN_PATH", "QML_IMPORT_PATH", "QML2_IMPORT_PATH", "TK_LIBRARY",
        // Where the loaders of OpenGL look for a driver.
        "LIBGL_DRIVERS_PATH", "LIBGL_DRIVERS_DIR", "GBM_BACKENDS_PATH", "__EGL_VENDOR_LIBRARY_DIRS", "__EGL_VENDOR_LIBRARY_FILENAMES", "__GLX_VENDOR_LIBRARY_NAME",
        // The bus that GTK and Qt connect to when they open a display. Its address can name a program to start.
        "AT_SPI_BUS_ADDRESS",
        // The folders in which GTK finds further modules, its image library programs to start, and openocd its scripts.
        "HOME", "XDG_CONFIG_HOME", "XDG_CONFIG_DIRS", "XDG_DATA_HOME", "XDG_DATA_DIRS",
        // The program with which GTKWave opens a source file.
        "GTKWAVE_EDITOR",
    ];

    // The dynamic loader, bash with its exported functions, the interpreters of wrapper scripts, the loaders of OpenGL,
    // for each screen, and of Vulkan, and D-Bus, like the bus above. QEMU, which runs an image for another processor,
    // gives the program the variables that QEMU_SET_ENV lists and loads what QEMU_LD_PREFIX names.
    private static readonly string[] CodeVariablePrefixes = ["LD_", "BASH", "PYTHON", "PERL", "TCL", "__GLX_FORCE_VENDOR_LIBRARY_", "VK_", "DBUS_", "QEMU_"];

    /// <summary>
    /// Adds the USB bus to the request. The folder is mounted rather than each device handed over, since a board that
    /// reconnects while it is programmed comes back as a new node, and a mounted node keeps the owner, the group and
    /// the access list that the host's udev rules gave it. Docker fails a mount of the type bind when the folder is
    /// missing, where it would create the folder for a bind in the form source:target. Podman creates it for both, if it
    /// may, and the programmer then finds an empty bus.
    /// </summary>
    internal static void GrantUsbBus(HostConfig hostConfig, bool isRootless, IReadOnlyList<string> groups)
    {
        hostConfig.Mounts = [.. hostConfig.Mounts ?? [], new Mount { Type = "bind", Source = UsbBus, Target = UsbBus }];
        if (isRootless)
        {
            // A rootless engine sets no device rules, and Podman refuses a run that names one. Its container runs as
            // the host user, whose other groups do not exist inside.
            return;
        }
        hostConfig.DeviceCgroupRules = [.. hostConfig.DeviceCgroupRules ?? [], UsbDeviceRule];
        if (groups.Count > 0)
        {
            hostConfig.GroupAdd = [.. hostConfig.GroupAdd ?? [], .. groups];
        }
    }

    /// <summary>
    /// Adds the display's socket to the request, read-only, which keeps a program from replacing the socket and not from
    /// connecting to it. Docker fails a mount of the type bind when the socket is missing, where it would create a folder
    /// in its place for a bind in the form source:target, and no X server could start on that display again. Podman
    /// creates the folder for both; the check of the socket right before the container is created keeps that moment short.
    /// </summary>
    internal static void GrantDisplay(HostConfig hostConfig, DisplaySocket display)
    {
        hostConfig.Mounts ??= new List<Mount>();
        hostConfig.Mounts.Add(new() { Type = "bind", Source = display.HostPath, Target = display.ContainerPath, ReadOnly = true });
    }

    /// <summary>
    /// Removes from the variables of a run with host access those that decide which code runs, and returns their names.
    /// The project's <c>.env</c> file could otherwise put a program of the project in the place of the tool.
    /// </summary>
    internal static IReadOnlyList<string> RemoveCodeVariables(List<string> environment)
    {
        var removed = environment.Select(NameOf).Where(DecidesWhichCodeRuns).Distinct(StringComparer.Ordinal).ToList();
        environment.RemoveAll(variable => DecidesWhichCodeRuns(NameOf(variable)));
        return removed;
    }

    private static string NameOf(string variable) => variable.Split('=', 2)[0];

    private static bool DecidesWhichCodeRuns(string name) =>
        CodeVariables.Contains(name, StringComparer.Ordinal) ||
        Array.Exists(CodeVariablePrefixes, prefix => name.StartsWith(prefix, StringComparison.Ordinal));

    /// <summary>
    /// Throws <see cref="DockerExecutionException"/> when the request asks for a device, a device rule, the volumes of
    /// another container, a privileged container or a mount other than the USB bus or the socket of
    /// <paramref name="display"/>, or for one of these two although the run does not get it.
    /// </summary>
    internal static void EnsureNothingElse(HostConfig hostConfig, bool usbBus = false, DisplaySocket? display = null)
    {
        var refused = (hostConfig.Mounts ?? []).Where(mount => !(usbBus && IsUsbBus(mount)) && !IsSocketOf(display, mount)).Select(mount => mount.Source)
            .Concat((hostConfig.DeviceCgroupRules ?? []).Where(rule => !usbBus || !string.Equals(rule, UsbDeviceRule, StringComparison.Ordinal)))
            .Concat((hostConfig.Devices ?? []).Select(device => device.PathOnHost))
            .Concat((hostConfig.DeviceRequests ?? []).Select(_ => "devices that the engine picks"))
            .Concat(hostConfig.VolumesFrom ?? [])
            .Concat(hostConfig.Privileged ? ["every device"] : [])
            .ToList();
        if (refused.Count > 0)
        {
            throw new DockerExecutionException($"Access of a container to '{refused[0]}' on the host is blocked for security reasons.");
        }
    }

    /// <summary>
    /// Fails a run that gets the USB bus when this machine has none, before an image is pulled for it. Only for an engine
    /// on this machine: any other answers for its own folder when the container is created.
    /// </summary>
    internal static void EnsureUsbBusExists(UsbHost host)
    {
        if (!host.FolderExists(UsbBus))
        {
            throw new DockerExecutionException($"USB Access for Programmers is on, but {UsbBus} does not exist on this machine.");
        }
    }

    /// <summary>
    /// Whether a failure says that the USB bus is missing: the message of <see cref="EnsureUsbBusExists"/>, or that of
    /// Docker or Podman about the source of a mount. Any other failure can name the folder too.
    /// </summary>
    internal static bool IsUsbBusMissing(string message) =>
        message.Contains($"{UsbBus} does not exist", StringComparison.Ordinal) ||
        message.Contains($"does not exist: {UsbBus}", StringComparison.Ordinal) ||
        message.Contains($"{UsbBus}: no such file or directory", StringComparison.Ordinal) ||
        message.Contains($"mountpoint for volume {UsbBus}", StringComparison.Ordinal);

    private static bool IsUsbBus(Mount mount) =>
        string.Equals(mount.Type, "bind", StringComparison.Ordinal) &&
        string.Equals(mount.Source, UsbBus, StringComparison.Ordinal) &&
        string.Equals(mount.Target, UsbBus, StringComparison.Ordinal);

    private static bool IsSocketOf(DisplaySocket? display, Mount mount) =>
        display != null && mount.ReadOnly &&
        string.Equals(mount.Type, "bind", StringComparison.Ordinal) &&
        string.Equals(mount.Source, display.HostPath, StringComparison.Ordinal) &&
        string.Equals(mount.Target, display.ContainerPath, StringComparison.Ordinal);
}
