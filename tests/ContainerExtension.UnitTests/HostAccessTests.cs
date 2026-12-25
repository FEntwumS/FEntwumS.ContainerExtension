using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.Models;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What a run gets of the host besides the project: the USB bus, for the programmers alone and only while USB Access
/// for Programmers is on, and no other device or mount; and that the project does not choose the program that gets it.
/// Joins the telemetry collection because the strategy tests
/// construct a <see cref="DockerExecutionStrategy"/>, whose background initialization touches the process-global
/// telemetry sink.
/// </summary>
[Collection("TelemetryTests")]
public sealed class HostAccessTests : IDisposable
{
    private const string UsbBus = "/dev/bus/usb";
    private const string UsbRule = "c 189:* rw";
    private const string Kernel = "6.12.0-test";
    private static readonly string[] UserGroups = ["46", "998"];
    // A short name, since the path of a Unix socket holds at most about a hundred characters.
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "usb" + Guid.NewGuid().ToString("N")[..8]);

    public HostAccessTests()
    {
        Directory.CreateDirectory(_folder);
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_folder, "telemetry"));
    }

    public void Dispose()
    {
        try
        {
            ContainerTelemetry.Shutdown();
            Directory.Delete(_folder, true);
        }
        catch { /* best effort */ }
    }

    private ToolCommand Command(string executable, string? toolName = null, string argument = "icebreaker", Func<string, bool>? outputHandler = null, Func<string, bool>? errorHandler = null) => new()
    {
        Executable = executable,
        ToolName = toolName ?? DockerCommandBuilder.ToolFileName(executable),
        WorkingDirectory = _folder,
        CommandArguments = [new TestCommandArgument("-b"), new TestCommandArgument(argument)],
        OutputHandler = outputHandler,
        ErrorHandler = errorHandler,
    };

    private static MockSettingsService UsbAccess(bool on)
    {
        var settings = new MockSettingsService();
        settings.SetSettingValue(ContainerExtensionModule.UsbAccessSetting, on);
        return settings;
    }

    private static CreateContainerParameters Request(
        ToolCommand command, MockSettingsService settings, bool isRootless = false, Action<string>? notice = null) =>
        DockerCommandBuilder.BuildContainerParameters("img", command, settings, "1000", "1000", (_, _) => { },
            isRootless: isRootless, usbGroups: DockerCommandBuilder.GetsUsbBus(command.Executable!, settings) ? UserGroups : null, notice: notice);

    private static void AssertGetsNothingOfTheHost(CreateContainerParameters request)
    {
        Assert.Empty(request.HostConfig.Mounts ?? []);
        Assert.Empty(request.HostConfig.DeviceCgroupRules ?? []);
        Assert.Empty(request.HostConfig.Devices ?? []);
        Assert.Empty(request.HostConfig.GroupAdd ?? []);
        Assert.DoesNotContain(request.HostConfig.Binds, bind => bind.Contains(UsbBus, StringComparison.Ordinal));
    }

    private static Mount MountOf(string path) => new() { Type = "bind", Source = path, Target = path };

    [Theory]
    [InlineData("openFPGALoader")]
    [InlineData("iceprog")]
    [InlineData("openocd")]
    [InlineData("dfu-util")]
    [InlineData("ujprog")]
    [InlineData("fujprog")]
    [InlineData("/opt/oss-cad-suite/bin/openFPGALoader")]
    [InlineData(@"C:\oss-cad-suite\bin\openFPGALoader.exe")]
    public void Programmer_GetsTheUsbBus_WhenOn(string executable)
    {
        var request = Request(Command(executable), UsbAccess(on: true));

        var mount = Assert.Single(request.HostConfig.Mounts ?? []);
        Assert.Equal(("bind", UsbBus, UsbBus), (mount.Type, mount.Source, mount.Target));
        Assert.Equal([UsbRule], request.HostConfig.DeviceCgroupRules);
        Assert.Equal(UserGroups, request.HostConfig.GroupAdd);
        // The rest of the run is as without it: unprivileged, without capabilities, the project read-only.
        Assert.False(request.HostConfig.Privileged);
        Assert.Equal(["ALL"], request.HostConfig.CapDrop);
        Assert.Empty(request.HostConfig.CapAdd ?? []);
        Assert.Equal(["no-new-privileges:true"], request.HostConfig.SecurityOpt);
        Assert.All(request.HostConfig.Binds, bind => Assert.EndsWith(":ro", bind, StringComparison.Ordinal));
    }

    [Fact]
    public void Programmer_GetsNothing_WhenOff()
    {
        AssertGetsNothingOfTheHost(Request(Command("openFPGALoader"), UsbAccess(on: false)));
        // A host whose settings do not hold the key yet.
        AssertGetsNothingOfTheHost(Request(Command("openFPGALoader"), new MockSettingsService()));
    }

    [Fact]
    public void Yosys_NeverGetsTheUsbBus()
    {
        AssertGetsNothingOfTheHost(Request(Command("yosys"), UsbAccess(on: true)));
    }

    // The program that runs decides: neither the folder it lies in nor the name it has in OneWare counts.
    [Theory]
    [InlineData("gtkwave", null)]
    [InlineData("nextpnr-ice40", null)]
    [InlineData("icepack", null)]
    [InlineData("some-unknown-tool", null)]
    // A name that only contains that of a programmer.
    [InlineData("my-openfpgaloader", null)]
    [InlineData("openFPGALoader.sh", null)]
    [InlineData("openocd-wrapper", null)]
    [InlineData("/opt/openFPGALoader/yosys", null)]
    [InlineData("yosys", "openFPGALoader")]
    public void OtherTool_NeverGetsTheUsbBus(string executable, string? toolName)
    {
        AssertGetsNothingOfTheHost(Request(Command(executable, toolName), UsbAccess(on: true)));
    }

    // These open a serial port or a HID device, which the USB bus does not hold.
    [Theory]
    [InlineData("iceprogduino")]
    [InlineData("black-iceprog")]
    [InlineData("icesprog")]
    public void ProgrammerWithoutUsbDevice_GetsNothing_AndStaysReadOnly(string executable)
    {
        var request = Request(Command(executable), UsbAccess(on: true));

        AssertGetsNothingOfTheHost(request);
        Assert.All(request.HostConfig.Binds, bind => Assert.EndsWith(":ro", bind, StringComparison.Ordinal));
    }

    // With one of these, the project could have a program of its own run in the place of the tool that gets the access, or
    // before it: what the shell and the dynamic loader run first, the modules that the libraries of a window load, the
    // folders where openocd looks for scripts, and the program with which GTKWave opens a source file.
    [Theory]
    [InlineData("PATH")]
    [InlineData("CDPATH")]
    [InlineData("ENV")]
    [InlineData("PS4")]
    [InlineData("SHELLOPTS")]
    [InlineData("GCONV_PATH")]
    [InlineData("LD_PRELOAD")]
    [InlineData("LD_LIBRARY_PATH")]
    [InlineData("LD_AUDIT")]
    [InlineData("BASH_ENV")]
    [InlineData("BASHOPTS")]
    [InlineData("BASH_FUNC_dirname%%")]
    [InlineData("PYTHONPATH")]
    [InlineData("PERL5OPT")]
    [InlineData("TCLLIBPATH")]
    [InlineData("GTK_MODULES")]
    [InlineData("GTK2_MODULES")]
    [InlineData("GTK3_MODULES")]
    [InlineData("GTK_PATH")]
    [InlineData("GTK_EXE_PREFIX")]
    [InlineData("GTK_IM_MODULE_FILE")]
    [InlineData("GTK2_RC_FILES")]
    [InlineData("GDK_PIXBUF_MODULE_FILE")]
    [InlineData("GDK_PIXBUF_MODULEDIR")]
    [InlineData("GIO_MODULE_DIR")]
    [InlineData("GIO_EXTRA_MODULES")]
    [InlineData("QT_PLUGIN_PATH")]
    [InlineData("QT_QPA_PLATFORM_PLUGIN_PATH")]
    [InlineData("QML_IMPORT_PATH")]
    [InlineData("QML2_IMPORT_PATH")]
    [InlineData("TK_LIBRARY")]
    [InlineData("LIBGL_DRIVERS_PATH")]
    [InlineData("LIBGL_DRIVERS_DIR")]
    [InlineData("GBM_BACKENDS_PATH")]
    [InlineData("__EGL_VENDOR_LIBRARY_DIRS")]
    [InlineData("__EGL_VENDOR_LIBRARY_FILENAMES")]
    [InlineData("__GLX_VENDOR_LIBRARY_NAME")]
    [InlineData("__GLX_FORCE_VENDOR_LIBRARY_0")]
    [InlineData("VK_DRIVER_FILES")]
    [InlineData("VK_ADD_LAYER_PATH")]
    [InlineData("HOME")]
    [InlineData("XDG_CONFIG_HOME")]
    [InlineData("XDG_CONFIG_DIRS")]
    [InlineData("XDG_DATA_HOME")]
    [InlineData("XDG_DATA_DIRS")]
    [InlineData("GTKWAVE_EDITOR")]
    // GTK and Qt connect to these buses when they open a display, and unixexec:path=... names a program that libdbus starts.
    [InlineData("AT_SPI_BUS_ADDRESS")]
    [InlineData("DBUS_SESSION_BUS_ADDRESS")]
    // The emulator that runs an image for another processor gives the program the variables that QEMU_SET_ENV lists.
    [InlineData("QEMU_SET_ENV")]
    [InlineData("QEMU_LD_PREFIX")]
    public void VariableThatChoosesTheCode_IsRemoved(string name)
    {
        List<string> environment = ["LIBUSB_DEBUG=4", $"{name}=/workspace/x", "QT_SCALE_FACTOR=2"];

        Assert.Equal([name], HostAccess.RemoveCodeVariables(environment));
        Assert.Equal(["LIBUSB_DEBUG=4", "QT_SCALE_FACTOR=2"], environment);
    }

    [Fact]
    public void VariablesThatChooseTheCode_AreNotPassedToARunWithUsbAccess()
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), "BASH_ENV=/workspace/x\nLIBUSB_DEBUG=4\nHOME=/workspace\n");
        var notices = new List<string>();

        var programmer = Request(Command("openFPGALoader"), UsbAccess(on: true), notice: notices.Add);

        Assert.Equal(["LIBUSB_DEBUG=4", "HOME=/tmp"], programmer.Env);
        Assert.Contains("access to the USB bus: BASH_ENV, HOME.", Assert.Single(notices), StringComparison.Ordinal);
        Assert.DoesNotContain("/workspace", notices[0], StringComparison.Ordinal);

        // Without the access, every variable reaches the tool as before.
        string[] expected = ["BASH_ENV=/workspace/x", "LIBUSB_DEBUG=4", "HOME=/workspace"];
        Assert.Equal(expected, Request(Command("openFPGALoader"), UsbAccess(on: false), notice: notices.Add).Env);
        Assert.Equal(expected, Request(Command("yosys"), UsbAccess(on: true), notice: notices.Add).Env);
        Assert.Single(notices);
    }

    [Fact]
    public void VariableOfTheCallThatChoosesTheCode_IsNotPassedEither()
    {
        var command = new ToolCommand
        {
            Executable = "openFPGALoader",
            ToolName = "openFPGALoader",
            WorkingDirectory = _folder,
            CommandArguments = [],
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["LD_PRELOAD"] = "/workspace/x.so", ["LDFLAGS"] = "-lm" },
        };

        Assert.Equal(["LDFLAGS=-lm", "HOME=/tmp"], Request(command, UsbAccess(on: true)).Env);
    }

    [Fact]
    public void SecondGrant_KeepsWhatTheRunHas()
    {
        var hostConfig = new HostConfig { Mounts = [MountOf("/first")], DeviceCgroupRules = ["c 1:1 r"], GroupAdd = ["7"] };

        HostAccess.GrantUsbBus(hostConfig, isRootless: false, UserGroups);

        Assert.Equal(["/first", UsbBus], hostConfig.Mounts.Select(mount => mount.Source));
        Assert.Equal(["c 1:1 r", UsbRule], hostConfig.DeviceCgroupRules);
        Assert.Equal(["7", .. UserGroups], hostConfig.GroupAdd);
    }

    [Fact]
    public void RootlessEngine_GetsTheMountWithoutTheDeviceRule()
    {
        var request = Request(Command("openFPGALoader"), UsbAccess(on: true), isRootless: true);

        Assert.Equal(UsbBus, Assert.Single(request.HostConfig.Mounts ?? []).Source);
        Assert.Empty(request.HostConfig.DeviceCgroupRules ?? []);
        Assert.Empty(request.HostConfig.GroupAdd ?? []);
    }

    private static UsbHost Host(bool isLinux, bool hasUsbBus = true) => new(isLinux, () => UserGroups, folder => hasUsbBus && folder == UsbBus);

    [Fact]
    public void UsbNodes_AreOpenedWithTheGroupsOfTheUser_OrOfTheVirtualMachine()
    {
        Assert.Equal(UserGroups, Host(isLinux: true).NodeGroups());
        Assert.Equal(["0"], Host(isLinux: false).NodeGroups());
        Assert.Equal(OperatingSystem.IsLinux(), UsbHost.Current.IsLinux);
        Assert.True(UsbHost.Current.FolderExists(_folder));
        Assert.False(UsbHost.Current.FolderExists(Path.Combine(_folder, "missing")));
    }

    [Fact]
    public async Task SupplementaryGroups_AreThoseOfTheUser()
    {
        var groups = UsbHost.Current.UserGroups();
        if (OperatingSystem.IsWindows())
        {
            Assert.Empty(groups);
            return;
        }

        var all = await IdsAsync("-G");
        var primary = await IdsAsync("-g");
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(all.Except(primary).Order(StringComparer.Ordinal), groups.Order(StringComparer.Ordinal));
        }
        else
        {
            // macOS lists at most 16 groups of a process, while id asks the directory service for all of the user.
            Assert.NotEmpty(groups);
            Assert.Subset(all.Except(primary).ToHashSet(StringComparer.Ordinal), groups.ToHashSet(StringComparer.Ordinal));
        }
    }

    private static async Task<string[]> IdsAsync(string option)
    {
        using var id = Process.Start(new ProcessStartInfo("/usr/bin/id", option) { RedirectStandardOutput = true })!;
        var output = await id.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await id.WaitForExitAsync(TestContext.Current.CancellationToken);
        return output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void HostAccess_UsbBus_IsAccepted()
    {
        var request = new HostConfig { Mounts = [MountOf(UsbBus)], DeviceCgroupRules = [UsbRule] };

        Assert.Null(Record.Exception(() => HostAccess.EnsureNothingElse(request, usbBus: true)));
    }

    [Fact]
    public void HostAccess_UsbBus_IsRefusedForARunThatGetsNone()
    {
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Mounts = [MountOf(UsbBus)] }, usbBus: false));
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { DeviceCgroupRules = [UsbRule] }, usbBus: false));
    }

    [Theory]
    [InlineData("/dev/sda")]
    [InlineData("/dev")]
    [InlineData("/dev/mem")]
    [InlineData("/dev/bus")]
    [InlineData("/dev/bus/usb/../../sda")]
    [InlineData("/")]
    [InlineData("/var/run/docker.sock")]
    public void HostAccess_AnyOtherPath_IsRefused(string path)
    {
        var alone = Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Mounts = [MountOf(path)] }, usbBus: true));
        Assert.Contains($"'{path}'", alone.Message, StringComparison.Ordinal);
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Mounts = [MountOf(UsbBus), MountOf(path)] }, usbBus: true));
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Devices = [new DeviceMapping { PathOnHost = path }] }, usbBus: true));
        // Behind the container path of the USB bus as well.
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(
            new HostConfig { Mounts = [new Mount { Type = "bind", Source = path, Target = UsbBus }] }, usbBus: true));
    }

    [Theory]
    [InlineData("bind", "/workspace")]
    [InlineData("volume", UsbBus)]
    public void HostAccess_UsbBusMountedInAnotherWay_IsRefused(string type, string target) =>
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Mounts = [new Mount { Type = type, Source = UsbBus, Target = target }] }, usbBus: true));

    // The checks that a run passes last see the finished request.
    [Fact]
    public void FinishedRequest_WithAnythingElseOfTheHost_IsRefused()
    {
        var mount = DockerCommandBuilder.ResolveMount(_folder);
        var request = Request(Command("openFPGALoader"), UsbAccess(on: true)).HostConfig;

        Assert.Null(Record.Exception(() => DockerCommandBuilder.CheckRequest(request, mount, usbBus: true)));
        Assert.Throws<DockerExecutionException>(() => DockerCommandBuilder.CheckRequest(request, mount, usbBus: false));
        request.Mounts.Add(MountOf("/dev/sda"));
        Assert.Throws<DockerExecutionException>(() => DockerCommandBuilder.CheckRequest(request, mount, usbBus: true));
    }

    [Theory]
    [InlineData("b 8:* rw")]
    [InlineData("a *:* rwm")]
    [InlineData("c 1:1 rw")]
    [InlineData("c 189:* rwm")]
    public void HostAccess_AnyOtherDeviceRule_IsRefused(string rule)
    {
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(
            new HostConfig { Mounts = [MountOf(UsbBus)], DeviceCgroupRules = [UsbRule, rule] }, usbBus: true));
    }

    [Fact]
    public void HostAccess_DeviceThatTheEnginePicks_IsRefused() =>
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { DeviceRequests = [new DeviceRequest { Driver = "nvidia", Count = -1 }] }, usbBus: true));

    [Fact]
    public void HostAccess_VolumesOfAnotherContainer_AreRefused() => Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { VolumesFrom = ["another"] }, usbBus: true));

    [Fact]
    public void HostAccess_PrivilegedContainer_IsRefused() => Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(new HostConfig { Privileged = true }, usbBus: true));

    // The bind check knows no exception for the USB bus, which is no bind.
    [Theory]
    [InlineData("/dev/sda")]
    [InlineData("/dev")]
    [InlineData("/dev/mem")]
    [InlineData(UsbBus)]
    public void BindOfADevice_StaysRefused(string path)
    {
        Assert.Throws<DockerExecutionException>(() => BindValidator.ValidateBinds(new List<string> { $"{path}:{path}" }));
    }

    // The run's own message and those of Docker and Podman about the source of a mount.
    [Theory]
    [InlineData("USB Access for Programmers is on, but /dev/bus/usb does not exist on this machine.")]
    [InlineData("invalid mount config for type \"bind\": bind source path does not exist: /dev/bus/usb")]
    [InlineData("statfs /dev/bus/usb: no such file or directory")]
    [InlineData("make cli opts(): making volume mountpoint for volume /dev/bus/usb: mkdir /dev/bus: permission denied")]
    public void FailureHints_MissingUsbBus_NamesTheSettingAndWhatToAttach(string message)
    {
        var hints = DockerExecutionStrategy.FailureHints(new DockerExecutionException(message), "img");

        Assert.Contains("turn off USB Access for Programmers in the settings", hints, StringComparison.Ordinal);
        Assert.Contains("OrbStack", hints, StringComparison.Ordinal);
        Assert.Contains("usbipd", hints, StringComparison.Ordinal);
        Assert.DoesNotContain("'docker' group", hints, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("OCI permission denied: crun: cannot setup mount /dev/bus/usb: Permission denied")]
    [InlineData("error mounting \"/dev/bus/usb\" to rootfs at \"/dev/bus/usb\": operation not permitted")]
    [InlineData("The tool's arguments name 1 path(s) that the container cannot reach: '/dev/bus/usb/001/002'.")]
    public void FailureHints_OtherFailureThatNamesTheUsbBus_DoesNotCallItMissing(string message)
    {
        Assert.DoesNotContain("no USB bus", DockerExecutionStrategy.FailureHints(new DockerExecutionException(message), "img"), StringComparison.Ordinal);
    }

    [Fact]
    public void CopiedCommand_ShowsTheUsbBusOfAProgrammerAlone()
    {
        const string mount = $"--mount type=bind,source={UsbBus},target={UsbBus} --device-cgroup-rule '{UsbRule}' --group-add ";

        var programmer = DockerRunCommandFormatter.Reconstruct(Request(Command("openFPGALoader"), UsbAccess(on: true)), "docker", shell: CommandShell.Posix);
        var yosys = DockerRunCommandFormatter.Reconstruct(Request(Command("yosys"), UsbAccess(on: true)), "docker", shell: CommandShell.Posix);

        Assert.Contains(mount, programmer, StringComparison.Ordinal);
        Assert.DoesNotContain(UsbBus, yosys, StringComparison.Ordinal);
        Assert.DoesNotContain("--group-add", yosys, StringComparison.Ordinal);
    }

    [Fact]
    public void Setting_IsOffByDefault()
    {
        var setting = Assert.IsType<CheckBoxSetting>(RecordingSettingsService.OfTheModule().Registered[ContainerExtensionModule.UsbAccessSetting]);
        Assert.Equal("USB Access for Programmers", setting.Title);
        Assert.Equal(false, setting.Value);
        // The text names the programmers from the list that decides.
        Assert.StartsWith("Gives openFPGALoader, iceprog, openocd, dfu-util, ujprog, fujprog, and no other tool, the USB devices", setting.HoverDescription, StringComparison.Ordinal);
    }

    // A strategy whose engine is a stand-in, reached at the given address.
    private static DockerExecutionStrategy StrategyFor(E2ETestServiceProvider provider, string daemon, bool on, UsbHost? host = null)
    {
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, daemon);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.UsbAccessSetting, on);
        return new DockerExecutionStrategy(provider)
        {
            HostFeedback = new RecordingRunFeedback(),
            UsbHost = host ?? UsbHost.Current,
            HostEngine = new() { IsLinux = host?.IsLinux == true, KernelRelease = () => Kernel },
        };
    }

    // The request as the engine receives it, written to the test output.
    [Theory]
    [InlineData("openFPGALoader", "openFPGALoader", true, true)]
    // Without a path, the name of the tool is the program.
    [InlineData("", "openFPGALoader", true, true)]
    [InlineData("  ", "openFPGALoader", true, true)]
    [InlineData("openFPGALoader", "openFPGALoader", false, false)]
    [InlineData("yosys", "yosys", true, false)]
    [InlineData("yosys", "yosys", false, false)]
    public async Task EngineRequest_NamesTheUsbBus_ForAProgrammerAloneAndOnlyWhenOn(string executable, string tool, bool on, bool expected)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        var request = "";
        daemon.SystemInfo = "{}";
        daemon.OnImageInspect = () => { };
        daemon.OnContainerCreate = body => request = body;
        using var provider = new E2ETestServiceProvider();
        var groupsRead = 0;
        using var strategy = StrategyFor(provider, $"http://127.0.0.1:{port}", on, Host(isLinux: true) with { UserGroups = () => { groupsRead++; return UserGroups; } });

        await strategy.ExecuteAsync(Command(executable, tool), TestContext.Current.CancellationToken);

        TestContext.Current.TestOutputHelper?.WriteLine($"{tool}, USB Access for Programmers {(on ? "on" : "off")}:\n{request}\n{strategy.LastRawDockerRunCommand}");
        Assert.Contains($"\"{tool}\"", request, StringComparison.Ordinal);
        Assert.Contains("\"CapDrop\":[\"ALL\"]", request, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Privileged\":true", request, StringComparison.Ordinal);
        Assert.Equal(expected, request.Contains($"\"Source\":\"{UsbBus}\"", StringComparison.Ordinal));
        Assert.Equal(expected, request.Contains($"\"DeviceCgroupRules\":[\"{UsbRule}\"]", StringComparison.Ordinal));
        Assert.Equal(expected, request.Contains(UsbBus, StringComparison.Ordinal));
        // A run without the bus neither reads the user's groups nor asks the engine what it is.
        Assert.Equal(expected ? 1 : 0, groupsRead);
        Assert.Equal(expected, daemon.Paths.Any(path => path.EndsWith("/info", StringComparison.Ordinal)));
        Assert.Equal(on ? "On" : "Off", strategy.GetActiveSettingsSummary()[ContainerExtensionModule.SettingsKeyUsbAccess]);
    }

    // Only the engine knows that it is rootless, and nothing has asked it before the first run of a session.
    [Fact]
    public async Task RootlessEngine_GetsTheFolderAlone_InTheFirstRun()
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        var request = "";
        daemon.SystemInfo = "{\"SecurityOptions\":[\"name=seccomp,profile=default\",\"name=rootless\"]}";
        daemon.OnImageInspect = () => { };
        daemon.OnContainerCreate = body => request = body;
        using var provider = new E2ETestServiceProvider();
        using var strategy = StrategyFor(provider, $"http://127.0.0.1:{port}", on: true, Host(isLinux: true));

        await strategy.ExecuteAsync(Command("openFPGALoader"), TestContext.Current.CancellationToken);

        Assert.Contains($"\"Source\":\"{UsbBus}\"", request, StringComparison.Ordinal);
        Assert.DoesNotContain(UsbRule, request, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{UserGroups[0]}\"", request, StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains("\"User\":\"0:0\"", request, StringComparison.Ordinal);
        }
    }

    // Counted as one with root, a rootless engine would get the device rule, which it refuses.
    [Fact]
    public async Task EngineThatDoesNotSayWhetherItIsRootless_FailsTheRunWithAMessage_UntilItSaysSo()
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        using var provider = new E2ETestServiceProvider();
        using var strategy = StrategyFor(provider, $"http://127.0.0.1:{port}", on: true, Host(isLinux: true));
        async Task<(string Output, bool AsksForAContainer)> RunAsync()
        {
            var (_, output) = await strategy.ExecuteAsync(Command("openFPGALoader", argument: "-Dname=out/top.bin"), TestContext.Current.CancellationToken);
            return (output, daemon.Paths.Any(path => path.Contains("/containers/create", StringComparison.Ordinal)));
        }

        var unanswered = await RunAsync();
        Assert.Contains("did not say in time whether it is rootless", unanswered.Output, StringComparison.Ordinal);
        Assert.False(unanswered.AsksForAContainer);
        Assert.False(Directory.Exists(Path.Combine(_folder, "out")));

        daemon.SystemInfo = "{}";
        Assert.True((await RunAsync()).AsksForAContainer);
    }

    [Theory]
    [InlineData(true, "\"GroupAdd\":[\"46\",\"998\"]")]
    [InlineData(false, "\"GroupAdd\":[\"0\"]")]
    public async Task EngineRequest_CarriesTheGroupsOfTheHost_AndTheOutputNamesWhatIsLeftOut(bool isLinux, string groups)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        var request = "";
        daemon.SystemInfo = "{}";
        daemon.OnImageInspect = () => { };
        daemon.OnContainerCreate = body => request = body;
        await File.WriteAllTextAsync(Path.Combine(_folder, ".env"), "PATH=/workspace/bin\nBASH_ENV=/workspace/hook.sh\n", TestContext.Current.CancellationToken);
        using var provider = new E2ETestServiceProvider();
        using var strategy = StrategyFor(provider, $"http://127.0.0.1:{port}", on: true, Host(isLinux));

        await strategy.ExecuteAsync(Command("openFPGALoader"), TestContext.Current.CancellationToken);

        Assert.Contains(groups, request, StringComparison.Ordinal);
        Assert.Contains("\"Env\":[\"HOME=/tmp\"]", request, StringComparison.Ordinal);
        var notice = Assert.Single(((RecordingRunFeedback)strategy.HostFeedback).Output, line => line.Contains("Not passed", StringComparison.Ordinal));
        Assert.Contains("PATH, BASH_ENV.", notice, StringComparison.Ordinal);
    }

    // Like any other line of a run in the background, the one about the variables is for the caller, not for the host. A
    // caller that set the error handler alone gets it there.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BackgroundRun_NamesWhatIsLeftOutToItsCaller_AndWritesNothingToTheHost(bool hasOutputHandler)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.SystemInfo = "{}";
        daemon.OnImageInspect = () => { };
        await File.WriteAllTextAsync(Path.Combine(_folder, ".env"), "PATH=/workspace/bin\n", TestContext.Current.CancellationToken);
        using var provider = new E2ETestServiceProvider();
        using var strategy = StrategyFor(provider, $"http://127.0.0.1:{port}", on: true, Host(isLinux: true));
        var lines = new ConcurrentQueue<string>();
        bool Hear(string line)
        {
            lines.Enqueue(line);
            return true;
        }

        var handle = strategy.StartProcess(hasOutputHandler ? Command("openocd", outputHandler: Hear) : Command("openocd", errorHandler: Hear));
        while (strategy.IsProcessRunning(handle))
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Empty(((RecordingRunFeedback)strategy.HostFeedback).Notices);
        Assert.Contains(lines, line => line.Contains("Not passed to 'openocd'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("openFPGALoader", false, Kernel, true)]
    [InlineData("openFPGALoader", true, Kernel, false)]
    [InlineData("yosys", false, Kernel, false)]
    // Docker Desktop serves a Unix socket too, but its engine runs in a virtual machine and answers for its own folder.
    [InlineData("openFPGALoader", false, "6.10.14-linuxkit", false)]
    public async Task MissingUsbBus_FailsTheRunThatGetsIt_BeforeTheEngineIsAsked(string tool, bool hasUsbBus, string kernelOfTheEngine, bool fails)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The engine of this machine is behind a Unix socket, which it is not on Windows.");
        }
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.SystemInfo = $"{{\"KernelVersion\":\"{kernelOfTheEngine}\"}}";
        daemon.OnImageInspect = () => { };
        var path = Path.Combine(_folder, "d.sock");
        using var socket = new UnixSocketOfTheDaemon(path, port);
        using var provider = new E2ETestServiceProvider();
        using var strategy = StrategyFor(provider, $"unix://{path}", on: true, Host(isLinux: true, hasUsbBus));

        var (success, output) = await strategy.ExecuteAsync(Command(tool, argument: "-Dname=out/top.bin"), TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Equal(fails, output == $"USB Access for Programmers is on, but {UsbBus} does not exist on this machine.");
        Assert.Equal(!fails, daemon.Paths.Any(request => request.Contains("/containers/create", StringComparison.Ordinal)));
        // A refused run leaves no output folder; the folder in the value of a definition stays after any other.
        Assert.Equal(!fails, Directory.Exists(Path.Combine(_folder, "out")));
    }

    // Puts a Unix socket in front of the stand-in daemon, as the socket of an engine on this machine.
    private sealed class UnixSocketOfTheDaemon : IDisposable
    {
        private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly int _port;

        public UnixSocketOfTheDaemon(string path, int port)
        {
            _port = port;
            _socket.Bind(new UnixDomainSocketEndPoint(path));
            _socket.Listen();
            _ = AcceptAsync();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _ = ForwardAsync(await _socket.AcceptAsync());
                }
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                // The test is over.
            }
        }

        private async Task ForwardAsync(Socket connection)
        {
            try
            {
                await using var client = new NetworkStream(connection, ownsSocket: true);
                using var daemon = new TcpClient();
                await daemon.ConnectAsync(IPAddress.Loopback, _port);
                var stream = daemon.GetStream();
                await Task.WhenAny(client.CopyToAsync(stream), stream.CopyToAsync(client));
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                // One of the two sides is gone.
            }
        }

        public void Dispose() => _socket.Dispose();
    }
}
