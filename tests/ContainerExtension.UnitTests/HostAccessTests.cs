using System.Diagnostics;
using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.Models;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What a run gets of the host besides the project: the USB bus, for the programmers alone and only while USB Access
/// for Programmers is on, and no other device or mount. Joins the telemetry collection because the strategy tests
/// construct a <see cref="DockerExecutionStrategy"/>, whose background initialization touches the process-global
/// telemetry sink.
/// </summary>
[Collection("TelemetryTests")]
public sealed class HostAccessTests : IDisposable
{
    private const string UsbBus = "/dev/bus/usb";
    private const string UsbRule = "c 189:* rw";
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_HostAccess", Guid.NewGuid().ToString("N"));

    public HostAccessTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
    }

    public void Dispose()
    {
        try
        {
            ContainerTelemetry.Shutdown();
            if (Directory.Exists(_telemetryDir))
            {
                Directory.Delete(_telemetryDir, true);
            }
        }
        catch { /* best effort */ }
    }

    private static ToolCommand Command(string executable, string? toolName = null) => new()
    {
        Executable = executable,
        ToolName = toolName ?? DockerCommandBuilder.ToolFileName(executable),
        WorkingDirectory = Path.GetTempPath(),
        CommandArguments = [new TestCommandArgument("-b"), new TestCommandArgument("icebreaker")]
    };

    private static MockSettingsService UsbAccess(bool on)
    {
        var settings = new MockSettingsService();
        settings.SetSettingValue(ContainerExtensionModule.UsbAccessSetting, on);
        return settings;
    }

    private static CreateContainerParameters Request(ToolCommand command, MockSettingsService settings, bool isRootless = false) =>
        DockerCommandBuilder.BuildContainerParameters("img", command, settings, "1000", "1000", (_, _) => { },
            isRootless: isRootless, hostGroups: ["46", "998"]);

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
    [InlineData("black-iceprog")]
    [InlineData("iceprogduino")]
    [InlineData("icesprog")]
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
    [InlineData("/opt/openFPGALoader/yosys", null)]
    [InlineData("yosys", "openFPGALoader")]
    public void OtherTool_NeverGetsTheUsbBus(string executable, string? toolName)
    {
        AssertGetsNothingOfTheHost(Request(Command(executable, toolName), UsbAccess(on: true)));
    }

    [Fact]
    public void RootlessEngine_GetsTheMountWithoutTheDeviceRule()
    {
        var request = Request(Command("openFPGALoader"), UsbAccess(on: true), isRootless: true);

        Assert.Equal(UsbBus, Assert.Single(request.HostConfig.Mounts ?? []).Source);
        Assert.Empty(request.HostConfig.DeviceCgroupRules ?? []);
        Assert.Empty(request.HostConfig.GroupAdd ?? []);
    }

    [Fact]
    public void UsbNodes_AreOpenedWithTheGroupsOfTheUser_OrOfTheVirtualMachine()
    {
        Assert.Equal(["46", "998"], HostAccess.UsbGroups(hostIsLinux: true, ["46", "998"]));
        Assert.Empty(HostAccess.UsbGroups(hostIsLinux: true, null));
        Assert.Equal(["0"], HostAccess.UsbGroups(hostIsLinux: false, ["46", "998"]));

        var request = Request(Command("openFPGALoader"), UsbAccess(on: true));
        Assert.Equal(OperatingSystem.IsLinux() ? ["46", "998"] : ["0"], request.HostConfig.GroupAdd ?? []);
    }

    [Fact]
    public async Task SupplementaryGroups_AreThoseOfTheUser()
    {
        var groups = DaemonEndpointValidator.SupplementaryGroups();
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
    [InlineData("b 8:* rw")]
    [InlineData("a *:* rwm")]
    [InlineData("c 1:1 rw")]
    [InlineData("c 189:* rwm")]
    public void HostAccess_AnyOtherDeviceRule_IsRefused(string rule)
    {
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(
            new HostConfig { Mounts = [MountOf(UsbBus)], DeviceCgroupRules = [UsbRule, rule] }, usbBus: true));
    }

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

    [Fact]
    public void MissingUsbBus_FailsTheRunThatGetsIt_WhereTheEngineRunsHere()
    {
        var programmer = Request(Command("openFPGALoader"), UsbAccess(on: true)).HostConfig;
        var yosys = Request(Command("yosys"), UsbAccess(on: true)).HostConfig;

        var error = Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureUsbBusExists(programmer, engineRunsHere: true, _ => false));
        Assert.Contains("USB Access for Programmers is on", error.Message, StringComparison.Ordinal);
        Assert.Contains(UsbBus, error.Message, StringComparison.Ordinal);
        Assert.Null(Record.Exception(() => HostAccess.EnsureUsbBusExists(programmer, engineRunsHere: true, folder => folder == UsbBus)));
        Assert.Null(Record.Exception(() => HostAccess.EnsureUsbBusExists(programmer, engineRunsHere: false, _ => false)));
        Assert.Null(Record.Exception(() => HostAccess.EnsureUsbBusExists(yosys, engineRunsHere: true, _ => false)));
    }

    // The run's own message and that of an engine, here of Docker, whose machine has no such folder.
    [Theory]
    [InlineData("USB Access for Programmers is on, but this machine has no /dev/bus/usb.")]
    [InlineData("invalid mount config for type \"bind\": bind source path does not exist: /dev/bus/usb")]
    public void FailureHints_MissingUsbBus_NamesTheSettingAndWhatToAttach(string message)
    {
        var hints = DockerExecutionStrategy.FailureHints(new DockerExecutionException(message), "img");

        Assert.Contains("turn off USB Access for Programmers in the settings", hints, StringComparison.Ordinal);
        Assert.Contains("OrbStack", hints, StringComparison.Ordinal);
        Assert.Contains("usbipd", hints, StringComparison.Ordinal);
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
        var settings = new RecordingSettingsService();
        var (optedOut, logLevel) = (ContainerTelemetry.TelemetryOptedOutChecker, ContainerTelemetry.LogLevelChecker);
        try
        {
            // The provider knows the settings service alone, so the module registers its settings and stops there.
            using var module = new ContainerExtensionModule();
            module.Initialize(new SettingsOnlyProvider(settings));
        }
        finally
        {
            (ContainerTelemetry.TelemetryOptedOutChecker, ContainerTelemetry.LogLevelChecker) = (optedOut, logLevel);
        }

        var setting = Assert.IsType<CheckBoxSetting>(settings.Registered[ContainerExtensionModule.UsbAccessSetting]);
        Assert.Equal("USB Access for Programmers", setting.Title);
        Assert.Equal(false, setting.Value);
    }

    private sealed class SettingsOnlyProvider(ISettingsService settings) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ISettingsService) ? settings : null;
    }

    // The request as the engine receives it, written to the test output.
    [Theory]
    [InlineData("openFPGALoader", true, true)]
    [InlineData("openFPGALoader", false, false)]
    [InlineData("yosys", true, false)]
    [InlineData("yosys", false, false)]
    public async Task EngineRequest_NamesTheUsbBus_ForAProgrammerAloneAndOnlyWhenOn(string tool, bool on, bool expected)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        var request = "";
        daemon.OnImageInspect = () => { };
        daemon.OnContainerCreate = body => request = body;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.UsbAccessSetting, on);
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        await strategy.ExecuteAsync(Command(tool), TestContext.Current.CancellationToken);

        TestContext.Current.TestOutputHelper?.WriteLine($"{tool}, USB Access for Programmers {(on ? "on" : "off")}:\n{request}\n{strategy.LastRawDockerRunCommand}");
        Assert.Contains($"\"{tool}\"", request, StringComparison.Ordinal);
        Assert.Contains("\"CapDrop\":[\"ALL\"]", request, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Privileged\":true", request, StringComparison.Ordinal);
        Assert.Equal(expected, request.Contains($"\"Source\":\"{UsbBus}\"", StringComparison.Ordinal));
        Assert.Equal(expected, request.Contains($"\"DeviceCgroupRules\":[\"{UsbRule}\"]", StringComparison.Ordinal));
        Assert.Equal(expected, request.Contains(UsbBus, StringComparison.Ordinal));
    }
}
