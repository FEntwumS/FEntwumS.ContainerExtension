using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.Models;
using OneWare.Essentials.Services;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Display Access for Graphical Tools: off by default, for the tools that open a window alone, with an engine on a Linux
/// host alone, and then the one socket of the current display and nothing else. The runs go to a stand-in daemon that
/// records what the engine is asked for, and the displays are sockets in a folder of the test. Joins the telemetry
/// collection because the strategy touches the process-global telemetry sink.
/// </summary>
[Collection("TelemetryTests")]
public sealed class DisplayAccessTests : IDisposable
{
    private const string Kernel = "6.12.0-test";
    private const string SettingTitle = "Display Access for Graphical Tools";

    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_Display", Guid.NewGuid().ToString("N"));

    // A short name, since the path of a Unix socket holds at most about a hundred characters.
    private readonly string _folder = Path.Combine(PathCanonicalizer.GetCanonicalPath(Path.GetTempPath()), "x" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<Socket> _servers = [];

    public DisplayAccessTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        Directory.CreateDirectory(_folder);
    }

    public void Dispose()
    {
        _servers.ForEach(server => server.Dispose());
        try
        {
            ContainerTelemetry.Shutdown();
            Directory.Delete(_folder, true);
            if (Directory.Exists(_telemetryDir))
            {
                Directory.Delete(_telemetryDir, true);
            }
        }
        catch { /* best effort */ }
    }

    private static void SkipOnWindows()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The display is a Unix socket with an owner, which Windows does not have.");
        }
    }

    // A socket of the display that accepts connections, as an X server's does.
    private string StartDisplay(int number)
    {
        var path = Path.Combine(_folder, $"X{number}");
        var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        _servers.Add(server);
        server.Bind(new UnixDomainSocketEndPoint(path));
        server.Listen(8);
        return path;
    }

    private HostDisplay LinuxWith(string? display) => new() { CurrentDisplay = () => display, HostSocketFolder = _folder };

    private static HostEngine EngineOn(string kernel, bool isLinux = true) => new() { IsLinux = isLinux, KernelRelease = () => kernel };

    private static ToolCommand Command(string executable, params string[] arguments) => new()
    {
        Executable = executable,
        ToolName = DockerCommandBuilder.ToolFileName(executable),
        WorkingDirectory = Path.GetTempPath(),
        CommandArguments = arguments.Select(argument => (ICommandArgument)new TestCommandArgument(argument)).ToList(),
    };

    private sealed record Run(bool Success, string Output, JsonNode? Request, RecordingRunFeedback Feedback, string? CopiedCommand)
    {
        public JsonNode Host => Request!["HostConfig"]!;

        public JsonArray? HostMounts => Host["Mounts"] as JsonArray;

        public string[] Environment => Request!["Env"]!.AsArray().Select(entry => entry!.GetValue<string>()).ToArray();
    }

    // Runs the command against the stand-in daemon. The setting is left unset when it is null, as in a new installation.
    private static async Task<Run> RunAsync(ToolCommand command, HostDisplay display, bool? on = true, string output = "done\n", int exitCode = 0, bool inBackground = false, Action? whileTheImageIsChecked = null, HostEngine? engine = null, Action<ISettingsService>? whileTheWindowIsOpen = null, double timeoutMinutes = 0)
    {
        var ct = TestContext.Current.CancellationToken;
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        string? body = null;
        daemon.OnImageInspect = whileTheImageIsChecked ?? (() => { });
        daemon.OnContainerCreate = request => body = request;
        daemon.RunsContainers = true;
        daemon.Output = output;
        daemon.ExitCode = exitCode;
        daemon.SystemInfo = $"{{\"KernelVersion\":\"{Kernel}\"}}";
        using var provider = new E2ETestServiceProvider();
        daemon.OnContainerWait = () => whileTheWindowIsOpen?.Invoke(provider.SettingsService);
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.TimeoutSetting, timeoutMinutes);
        if (on is { } value)
        {
            provider.SettingsService.SetSettingValue(ContainerExtensionModule.DisplayAccessSetting, value);
        }
        var feedback = new RecordingRunFeedback();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = feedback, Display = display, HostEngine = engine ?? EngineOn(Kernel) };

        var (success, text) = (false, "");
        if (inBackground)
        {
            var handle = strategy.StartProcess(command);
            for (int i = 0; i < 100 && strategy.IsProcessRunning(handle); i++)
            {
                await Task.Delay(50, ct);
            }
        }
        else
        {
            (success, text) = await strategy.ExecuteAsync(command, ct);
        }
        // The body is sent in one chunk, whose size lines stand around it.
        var request = body == null ? null : JsonNode.Parse(body[body.IndexOf('{')..(body.LastIndexOf('}') + 1)]);
        TestContext.Current.TestOutputHelper?.WriteLine($"{command.Executable}, setting {on?.ToString() ?? "unset"}:\n{request?.ToJsonString()}\n{strategy.LastRawDockerRunCommand}");
        return new Run(success, text, request, feedback, strategy.LastRawDockerRunCommand);
    }

    // The request without the container's name, which differs from run to run and stands in the address, not in the body.
    private static string Text(Run run) => run.Request!.ToJsonString();

    private static void AssertGetsNothingOfTheHost(Run run)
    {
        Assert.True(run.HostMounts is null or { Count: 0 });
        Assert.DoesNotContain(run.Environment, entry => entry.StartsWith("DISPLAY=", StringComparison.Ordinal));
        Assert.DoesNotContain("X11-unix", Text(run), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gtkwave_GetsOnlyTheSocketOfItsDisplay()
    {
        SkipOnWindows();
        StartDisplay(0);
        var socket = StartDisplay(1);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":1.0"));

        Assert.True(run.Success, run.Output);
        var mount = Assert.Single(run.HostMounts!)!;
        Assert.Equal("bind", mount["Type"]!.GetValue<string>());
        Assert.Equal(socket, mount["Source"]!.GetValue<string>());
        Assert.Equal("/tmp/.X11-unix/X1", mount["Target"]!.GetValue<string>());
        Assert.True(mount["ReadOnly"]!.GetValue<bool>());
        Assert.Equal(["DISPLAY=:1.0"], run.Environment.Where(entry => entry.StartsWith("DISPLAY=", StringComparison.Ordinal)));
        // Nothing else changes: no cookie, no capability, no other namespace, the project read-only.
        Assert.DoesNotContain("XAUTHORITY", Text(run), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("xhost", Text(run), StringComparison.OrdinalIgnoreCase);
        var off = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":1.0"), on: false);
        run.Host.AsObject().Remove("Mounts");
        off.Host.AsObject().Remove("Mounts");
        run.Request!["Env"]!.AsArray().RemoveAt(run.Environment.Length - 1);
        Assert.Equal(Text(off), Text(run));
        Assert.Empty(run.Feedback.Errors);
    }

    // The first line is the order in which OneWare Studio writes them, with a flag of the project at the end.
    [Theory]
    [InlineData("nextpnr-ice40", "--json synth.json --pcf top.pcf --asc nextpnr.asc --gui --verbose --hx1k")]
    [InlineData("nextpnr-himbaechel", "--json synth.json -o out=impl.txt --gui")]
    [InlineData("/opt/oss-cad-suite/bin/nextpnr-himbaechel", "--gui --run x.py")]
    public async Task Nextpnr_GetsTheDisplay_WhenItOpensItsWindow(string executable, string arguments)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command(executable, arguments.Split(' ')), LinuxWith(":0"));

        Assert.Equal("/tmp/.X11-unix/X0", Assert.Single(run.HostMounts!)!["Target"]!.GetValue<string>());
        Assert.Contains("DISPLAY=:0", run.Environment);
    }

    // A project adds arguments to every run of nextpnr through its device settings. In these, --gui is missing or is a file
    // name or a value, and nextpnr runs the Python file of the project without a window; or a file of the project, x.py or
    // a library of its own for the window, runs beside the window or in its place.
    [Theory]
    [InlineData("--json synth.json --asc nextpnr.asc")]
    [InlineData("--json synth.json --gui-no-aa")]
    [InlineData("--run x.py -- --gui")]
    [InlineData("--run x.py -- y.py --gui")]
    [InlineData("--pre-pack x.py --log --gui")]
    [InlineData("--pre-pack x.py -l --gui")]
    [InlineData("--gui --on-failure x.py")]
    [InlineData("--on-failure=x.py --json synth.json --gui")]
    [InlineData("--gui -- -platform own -platformpluginpath /workspace/own")]
    [InlineData("--gui --log --platformpluginpath /workspace/own --report -platform own")]
    public async Task Nextpnr_GetsNothing_WhenCodeOfTheProjectCanRunInstead(string arguments)
    {
        SkipOnWindows();
        StartDisplay(0);

        AssertGetsNothingOfTheHost(await RunAsync(Command("nextpnr-ice40", arguments.Split(' ')), LinuxWith(":0")));
    }

    // The arguments change once more while the run is built, after the display was granted: each loses its carriage returns,
    // and the one after --work its folder. By that, nextpnr reads the two files after "--" and no --gui, or --on-failure, or
    // a library of the project for the window.
    [Theory]
    [InlineData("--json synth.json --run x.py -\r- y.py --gui")]
    [InlineData("--json synth.json --run x.py --log --work own/-- y.py --gui")]
    [InlineData("--json synth.json --gui --on-\rfailure x.py")]
    [InlineData("--json synth.json --gui -platform\rpluginpath /workspace/own")]
    public async Task Nextpnr_IsRefusedTheDisplay_WhenItsFinishedArgumentsRunCodeOfTheProject(string arguments)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("nextpnr-ice40", arguments.Split(' ')), LinuxWith(":0"));

        Assert.False(run.Success);
        Assert.Null(run.Request);
        Assert.Contains("on the host is blocked for security reasons", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    // An argument that is null is passed over, as when the run is built.
    [Fact]
    public void Nextpnr_WithAMissingArgument_OpensItsWindow()
    {
        var settings = new MockSettingsService();
        settings.SetSettingValue(ContainerExtensionModule.DisplayAccessSetting, true);

        Assert.True(HostDisplay.IsWantedBy(Command("nextpnr-ice40", "--json", "synth.json", null!, "--gui"), settings));
    }

    // The program that runs decides: neither its arguments nor the folder it lies in nor its name in OneWare counts.
    [Theory]
    [InlineData("yosys", "yosys", "--gui")]
    [InlineData("yosys", "gtkwave", "-q")]
    [InlineData("/opt/gtkwave/yosys", "yosys", "gtkwave")]
    public async Task Yosys_NeverGetsTheDisplay(string executable, string toolName, string argument)
    {
        SkipOnWindows();
        StartDisplay(0);
        ToolCommand Yosys() => new()
        {
            Executable = executable,
            ToolName = toolName,
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [new TestCommandArgument(argument)],
        };

        var on = await RunAsync(Yosys(), LinuxWith(":0"));
        var off = await RunAsync(Yosys(), LinuxWith(":0"), on: false);

        AssertGetsNothingOfTheHost(on);
        Assert.Equal(Text(off), Text(on));
    }

    [Theory]
    [InlineData("ghdl")]
    [InlineData("openFPGALoader")]
    [InlineData("icepack")]
    [InlineData("vvp")]
    [InlineData("some-unknown-tool")]
    public async Task OtherTool_NeverGetsTheDisplay(string executable)
    {
        SkipOnWindows();
        StartDisplay(0);

        AssertGetsNothingOfTheHost(await RunAsync(Command(executable, "top"), LinuxWith(":0")));
    }

    // Another program whose name only begins or ends like that of a graphical tool, called with the argument it takes.
    [Theory]
    [InlineData("gtkwave-helper")]
    [InlineData("gtkwave3")]
    [InlineData("my-gtkwave")]
    [InlineData("my-nextpnr-ice40")]
    [InlineData("nextpnr")]
    public async Task ToolWithASimilarName_NeverGetsTheDisplay(string executable)
    {
        SkipOnWindows();
        StartDisplay(0);

        AssertGetsNothingOfTheHost(await RunAsync(Command(executable, "--gui"), LinuxWith(":0")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public async Task Gtkwave_GetsNothing_WhenOff(bool? on)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), on);

        Assert.True(run.Success, run.Output);
        AssertGetsNothingOfTheHost(run);
        Assert.DoesNotContain(run.Feedback.Notices, notice => notice.Line.Contains(SettingTitle, StringComparison.Ordinal));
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

        var setting = Assert.IsType<CheckBoxSetting>(settings.Registered.GetValueOrDefault(ContainerExtensionModule.DisplayAccessSetting));
        Assert.Equal(SettingTitle, setting.Title);
        Assert.Equal(false, setting.Value);
        Assert.Contains("read the keys typed into other X11 windows, and see and control these windows", setting.HoverDescription, StringComparison.Ordinal);
        Assert.Contains("images and projects you trust", setting.HoverDescription, StringComparison.Ordinal);
    }

    private sealed class SettingsOnlyProvider(ISettingsService settings) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(ISettingsService) ? settings : null;
    }

    [Theory]
    [InlineData("host:0")]
    [InlineData("localhost:10.0")]
    [InlineData("192.0.2.7:0.0")]
    [InlineData("[2001:db8::1]:0")]
    [InlineData("tcp/host:0")]
    [InlineData("host::0")]
    public async Task TcpDisplay_IsRefusedWithAMessage(string value)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(value));

        Assert.False(run.Success);
        Assert.Null(run.Request);
        var error = Assert.Single(run.Feedback.Errors);
        Assert.Contains(SettingTitle, error, StringComparison.Ordinal);
        Assert.Contains("reached by network", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/private/tmp/launchd/org.xquartz:0")]
    [InlineData(":0/../../etc/passwd")]
    [InlineData(":0\n")]
    [InlineData(":")]
    [InlineData("wayland-0")]
    [InlineData("")]
    [InlineData(null)]
    public async Task DisplayInAnotherForm_IsRefused(string? value)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(value));

        Assert.False(run.Success);
        Assert.Null(run.Request);
        Assert.Contains("DISPLAY", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    // OneWare starts GTKWave in the background and sets no handler, so the reason has to reach the output window anyway.
    [Fact]
    public async Task RefusedDisplay_OfARunInTheBackground_IsTold()
    {
        SkipOnWindows();

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith("host:0"), inBackground: true);

        Assert.Null(run.Request);
        Assert.Contains("reached by network", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OtherSystem_HasNoEffectAndSaysSo()
    {
        SkipOnWindows();
        StartDisplay(0);
        var off = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), on: false);

        var notLinux = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), engine: EngineOn(Kernel, isLinux: false));
        var virtualMachine = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), engine: EngineOn("6.17.0-of-the-host"));

        foreach (var (run, reason) in new[] { (notLinux, "works on Linux only"), (virtualMachine, "virtual machine") })
        {
            Assert.True(run.Success, run.Output);
            Assert.Equal(Text(off), Text(run));
            var notice = Assert.Single(run.Feedback.Notices, notice => notice.Line.Contains(SettingTitle, StringComparison.Ordinal));
            Assert.Contains("has no effect here", notice.Line, StringComparison.Ordinal);
            Assert.Contains(reason, notice.Line, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void SocketFolder_IsTheOneOfTheXServers() => Assert.Equal("/tmp/.X11-unix", new HostDisplay().HostSocketFolder);

    // Xorg often runs as root and an Xwayland as the user.
    [Theory]
    [InlineData("0", "1000", true)]
    [InlineData("0", null, true)]
    [InlineData("1000", "1000", true)]
    [InlineData("1001", "1000", false)]
    [InlineData("1001", null, false)]
    [InlineData(null, "1000", false)]
    [InlineData(null, null, false)]
    public void SocketOfRootOrTheUser_IsTrusted(string? owner, string? uid, bool trusted) =>
        Assert.Equal(trusted, HostDisplay.IsTrustedOwner(owner, uid));

    [Fact]
    public async Task SocketOfAnotherUser_IsRefused()
    {
        SkipOnWindows();
        var socket = StartDisplay(0);
        var ct = TestContext.Current.CancellationToken;
        var owner = await DaemonEndpointValidator.GetUnixFileOwnerAsync(socket, ct);
        if (string.Equals(owner, "0", StringComparison.Ordinal))
        {
            Assert.Skip("The tests run as root, whose sockets are accepted for every user.");
        }

        Assert.Equal(socket, (await LinuxWith(":0").ResolveAsync(owner, ct)).HostPath);
        var error = await Assert.ThrowsAsync<DockerExecutionException>(() => LinuxWith(":0").ResolveAsync("4242", ct));
        Assert.Contains("another user", error.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<DockerExecutionException>(() => LinuxWith(":0").ResolveAsync(null, ct));
    }

    [Fact]
    public async Task WhatIsNoSocketOfTheDisplay_IsRefused()
    {
        SkipOnWindows();
        var socket = StartDisplay(0);
        var ct = TestContext.Current.CancellationToken;
        var owner = await DaemonEndpointValidator.GetUnixFileOwnerAsync(socket, ct);
        await File.WriteAllTextAsync(Path.Combine(_folder, "X2"), "a file", ct);
        File.CreateSymbolicLink(Path.Combine(_folder, "X3"), socket);
        Directory.CreateDirectory(Path.Combine(_folder, "X4"));

        async Task<string> RefusalAsync(string display) =>
            (await Assert.ThrowsAsync<DockerExecutionException>(() => LinuxWith(display).ResolveAsync(owner, ct))).Message;

        Assert.Contains("no X server answers", await RefusalAsync(":2"), StringComparison.Ordinal);
        Assert.Contains("symbolic link", await RefusalAsync(":3"), StringComparison.Ordinal);
        Assert.Contains("has no socket", await RefusalAsync(":4"), StringComparison.Ordinal);
        Assert.Contains("has no socket", await RefusalAsync(":5"), StringComparison.Ordinal);
    }

    // An image can take minutes to pull, and the X server can end meanwhile.
    [Fact]
    public async Task SocketThatGoesAwayBeforeTheContainerIsCreated_FailsTheRun()
    {
        SkipOnWindows();
        var socket = StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), whileTheImageIsChecked: () => File.Delete(socket));

        Assert.False(run.Success);
        Assert.Null(run.Request);
        Assert.Contains("has no socket", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    // What GTKWave and nextpnr print in the toolchain image when they get no window. GTKWave then ends with exit code 0 and
    // nextpnr with 134. Without a word of the X server's refusal the system blocks the socket, and xhost would not help. A
    // server that refuses the cookie of an XAUTHORITY in the .env file still admits the program by its user.
    [Theory]
    [InlineData("Authorization required, but no authorization protocol specified\n\nCould not initialize GTK!  Is DISPLAY env var/xhost set?\n", 0, true)]
    [InlineData("No protocol specified\n\nThis application failed to start because no Qt platform plugin could be initialized.\n", 134, true)]
    [InlineData("No protocol specified\nGtk-WARNING **: cannot open display: :0\n", 1, true)]
    [InlineData("Invalid MIT-MAGIC-COOKIE-1 key\n\nCould not initialize GTK!  Is DISPLAY env var/xhost set?\n", 0, true)]
    [InlineData("Client is not authorized to connect to Server\n\nCould not initialize GTK!  Is DISPLAY env var/xhost set?\n", 0, true)]
    [InlineData("Could not initialize GTK!  Is DISPLAY env var/xhost set?\n", 0, false)]
    [InlineData("This application failed to start because no Qt platform plugin could be initialized.\n", 134, false)]
    public async Task WindowThatDoesNotOpen_LeadsToXhost_OnlyWhenTheServerRefuses(string output, int exitCode, bool refused)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), output: output, exitCode: exitCode, inBackground: true);

        var error = Assert.Single(run.Feedback.Errors);
        Assert.Equal(refused, error.Contains("xhost +si:localuser:$(id -un)", StringComparison.Ordinal));
        Assert.Equal(!refused, error.Contains("SELinux", StringComparison.Ordinal));
    }

    // The X server was reached, so neither xhost nor SELinux has to do with it.
    [Fact]
    public void ServerWithoutRoom_IsNamedAsTheReason()
    {
        var hint = HostDisplay.HintFor("Maximum number of clients reached\n\nCould not initialize GTK!  Is DISPLAY env var/xhost set?\n");

        Assert.Contains("already serves as many programs as it admits", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("xhost", hint, StringComparison.Ordinal);
        Assert.DoesNotContain("SELinux", hint, StringComparison.Ordinal);
    }

    // A run in the background has no handler, so its exit code and its last words have to reach the output window.
    [Theory]
    [InlineData("[FATAL tini (7)] exec gtkwave failed: No such file or directory\n", 127)]
    [InlineData("X Error of failed request:  BadAccess (attempt to access private resource denied)\n", 1)]
    [InlineData("", 139)]
    public async Task GraphicalToolThatFailsInTheBackground_IsTold(string output, int exitCode)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"), output: output, exitCode: exitCode, inBackground: true);

        var error = Assert.Single(run.Feedback.Errors);
        Assert.Contains($"gtkwave exited with code {exitCode}", error, StringComparison.Ordinal);
        Assert.EndsWith(output.Trim(), error, StringComparison.Ordinal);
    }

    // OneWare Studio passes on the name of a waveform as it is, and these are refused before the run begins.
    [Theory]
    [InlineData("wave;1.fst")]
    [InlineData("a&&b.fst")]
    public async Task RefusedArgument_OfARunInTheBackground_IsTold(string waveform)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", waveform), LinuxWith(":0"), inBackground: true);

        Assert.Null(run.Request);
        Assert.Contains($"command separators detected in argument: {waveform}", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    // The timeout closes the window, or ends the run while its image is still being fetched. 0.01 minutes are 0.6 s.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Timeout_OfARunInTheBackground_IsTold(bool whileTheWindowIsOpen)
    {
        SkipOnWindows();
        StartDisplay(0);
        static void Wait() => Thread.Sleep(1500);

        var run = await RunAsync(Command("gtkwave", "top.fst"), LinuxWith(":0"), inBackground: true, timeoutMinutes: 0.01,
            whileTheImageIsChecked: whileTheWindowIsOpen ? null : Wait, whileTheWindowIsOpen: _ => Wait());

        Assert.Equal(whileTheWindowIsOpen, run.Request != null);
        Assert.Contains("Execution timed out after", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    // The guide says that a changed setting applies to the next run.
    [Fact]
    public async Task SettingTurnedOffWhileTheWindowIsOpen_DoesNotSilenceTheFailure()
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.fst"), LinuxWith(":0"), exitCode: 139, inBackground: true,
            whileTheWindowIsOpen: settings => settings.SetSettingValue(ContainerExtensionModule.DisplayAccessSetting, false));

        Assert.Single(run.HostMounts!);
        Assert.Contains("gtkwave exited with code 139", Assert.Single(run.Feedback.Errors), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("gtkwave", 0, true)]
    [InlineData("gtkwave", 1, false)]
    [InlineData("yosys", 1, true)]
    public async Task RunInTheBackground_StaysSilent_WhenItEndsWellOrTheSettingIsNotForIt(string executable, int exitCode, bool on)
    {
        SkipOnWindows();
        StartDisplay(0);

        var run = await RunAsync(Command(executable, "top.vcd"), LinuxWith(":0"), on, "[0] start time.\n[1000] end time.\n", exitCode, inBackground: true);

        Assert.NotNull(run.Request);
        Assert.Empty(run.Feedback.Errors);
    }

    [Fact]
    public async Task DisplayOfTheCall_GivesWayToTheOneWithTheSocket()
    {
        SkipOnWindows();
        StartDisplay(0);
        var command = new ToolCommand
        {
            Executable = "gtkwave",
            ToolName = "gtkwave",
            WorkingDirectory = Path.GetTempPath(),
            CommandArguments = [],
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["DISPLAY"] = "host:9" },
        };

        var run = await RunAsync(command, LinuxWith(":0"));

        Assert.Equal(["DISPLAY=:0"], run.Environment.Where(entry => entry.StartsWith("DISPLAY=", StringComparison.Ordinal)));
    }

    // The variables of the container, built from a project whose .env file is given, for GTKWave with or without the display.
    private string[] EnvironmentFrom(string envFile, bool withDisplay, List<string> notices, Dictionary<string, string>? ofTheCall = null)
    {
        File.WriteAllText(Path.Combine(_folder, ".env"), envFile);
        var command = new ToolCommand
        {
            Executable = "gtkwave",
            ToolName = "gtkwave",
            WorkingDirectory = _folder,
            CommandArguments = [],
            EnvironmentVariables = ofTheCall ?? [],
        };
        var display = withDisplay ? new DisplaySocket(":0", "/tmp/.X11-unix/X0", "/tmp/.X11-unix/X0") : null;
        return [.. DockerCommandBuilder.BuildContainerParameters("img", command, null!, null, null, (_, _) => { }, display: display, notice: notices.Add).Env];
    }

    // The variables of a project choose none of the code that gets the display: neither what the shell and the dynamic
    // loader run first nor the modules that the libraries of a window load, nor the program GTKWave opens a source file with.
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
    public void VariableThatChoosesTheCode_IsNotPassedWithTheDisplay(string name)
    {
        var notices = new List<string>();

        Assert.Equal(["QT_SCALE_FACTOR=2", "HOME=/tmp", "DISPLAY=:0"], EnvironmentFrom($"{name}=/workspace/x\nQT_SCALE_FACTOR=2\n", withDisplay: true, notices));
        var notice = Assert.Single(notices);
        Assert.Contains($": {name}.", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("/workspace/x", notice, StringComparison.Ordinal);

        // Without the display, every variable reaches the tool as before.
        Assert.Contains($"{name}=/workspace/x", EnvironmentFrom($"{name}=/workspace/x\n", withDisplay: false, notices));
        Assert.Single(notices);
    }

    // The limit of 500 counts HOME and DISPLAY, which the run adds itself.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VariablesBeyondTheLimit_AreDropped(bool withDisplay) =>
        Assert.Equal(500, EnvironmentFrom(string.Concat(Enumerable.Range(0, 600).Select(i => $"V{i}=1\n")), withDisplay, []).Length);

    [Fact]
    public void VariableOfTheCallThatChoosesTheCode_IsNotPassedEither()
    {
        var notices = new List<string>();

        var environment = EnvironmentFrom("BASH_ENV=/workspace/a\n", withDisplay: true, notices,
            new(StringComparer.Ordinal) { ["GTK_MODULES"] = "/workspace/b", ["GTK_THEME"] = "Adwaita:dark" });

        Assert.Equal(["GTK_THEME=Adwaita:dark", "HOME=/tmp", "DISPLAY=:0"], environment);
        Assert.Contains(": BASH_ENV, GTK_MODULES.", Assert.Single(notices), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VariableThatIsNotPassed_IsNamedInTheOutput_AlsoInTheBackground()
    {
        SkipOnWindows();
        StartDisplay(0);
        await File.WriteAllTextAsync(Path.Combine(_folder, ".env"), "HOME=/workspace\nBASH_ENV=/workspace/x.sh\n", TestContext.Current.CancellationToken);
        var command = new ToolCommand { Executable = "gtkwave", ToolName = "gtkwave", WorkingDirectory = _folder, CommandArguments = [] };

        var run = await RunAsync(command, LinuxWith(":0"), inBackground: true);

        Assert.Equal(["HOME=/tmp", "DISPLAY=:0"], run.Environment);
        var notice = Assert.Single(run.Feedback.Notices);
        Assert.Contains("Not passed to 'gtkwave'", notice.Line, StringComparison.Ordinal);
        Assert.Contains(": HOME, BASH_ENV.", notice.Line, StringComparison.Ordinal);
    }

    // As with a programmer, the line is for the caller when one listens.
    [Fact]
    public async Task VariableThatIsNotPassed_IsNamedToTheCallerThatListens()
    {
        SkipOnWindows();
        StartDisplay(0);
        await File.WriteAllTextAsync(Path.Combine(_folder, ".env"), "PATH=/workspace/bin\n", TestContext.Current.CancellationToken);
        var lines = new ConcurrentQueue<string>();
        var command = new ToolCommand
        {
            Executable = "gtkwave",
            ToolName = "gtkwave",
            WorkingDirectory = _folder,
            CommandArguments = [],
            OutputHandler = line =>
            {
                lines.Enqueue(line);
                return true;
            },
        };

        var run = await RunAsync(command, LinuxWith(":0"), inBackground: true);

        Assert.Contains(lines, line => line.Contains("Not passed to 'gtkwave'", StringComparison.Ordinal));
        Assert.Empty(run.Feedback.Notices);
    }

    [Fact]
    public async Task CopiedCommand_ShowsTheSocketAndTheDisplay()
    {
        SkipOnWindows();
        var socket = StartDisplay(0);

        var run = await RunAsync(Command("gtkwave", "top.vcd"), LinuxWith(":0"));

        Assert.Contains($"--mount type=bind,source={socket},target=/tmp/.X11-unix/X0,readonly", run.CopiedCommand, StringComparison.Ordinal);
        Assert.Contains("-e DISPLAY=:0", run.CopiedCommand, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/tmp/.X11-unix", "/tmp/.X11-unix")]
    [InlineData("/tmp/.X11-unix/X1", "/tmp/.X11-unix/X1")]
    [InlineData("/tmp/.X11-unix/X0", "/tmp/.X11-unix/X1")]
    [InlineData("/", "/tmp/.X11-unix/X0")]
    [InlineData("/dev/sda", "/dev/sda")]
    [InlineData("/var/run/docker.sock", "/var/run/docker.sock")]
    public void HostAccess_AnyOtherMount_IsRefused(string source, string target)
    {
        var display = new DisplaySocket(":0", "/tmp/.X11-unix/X0", "/tmp/.X11-unix/X0");
        var own = new Mount { Type = "bind", Source = display.HostPath, Target = display.ContainerPath, ReadOnly = true };
        var other = new Mount { Type = "bind", Source = source, Target = target, ReadOnly = true };

        Assert.Null(Record.Exception(() => HostAccess.EnsureNothingElse(new HostConfig { Mounts = [own] }, display: display)));
        AssertRefused(new HostConfig { Mounts = [other] }, display);
        AssertRefused(new HostConfig { Mounts = [own, other] }, display);
    }

    private static void AssertRefused(HostConfig hostConfig, DisplaySocket? display) =>
        Assert.Throws<DockerExecutionException>(() => HostAccess.EnsureNothingElse(hostConfig, display: display));

    [Fact]
    public void HostAccess_TheDisplay_ComesBesideWhatTheRunHas()
    {
        var other = new Mount { Type = "bind", Source = "/a", Target = "/a" };
        var hostConfig = new HostConfig { Mounts = [other] };

        HostAccess.GrantDisplay(hostConfig, new DisplaySocket(":0", "/tmp/.X11-unix/X0", "/tmp/.X11-unix/X0"));

        Assert.Equal([other.Source, "/tmp/.X11-unix/X0"], hostConfig.Mounts.Select(mount => mount.Source));
    }

    [Fact]
    public void HostAccess_TheDisplay_IsRefusedForARunThatGetsNone()
    {
        var display = new DisplaySocket(":0", "/tmp/.X11-unix/X0", "/tmp/.X11-unix/X0");
        Mount Socket(bool readOnly) => new() { Type = "bind", Source = display.HostPath, Target = display.ContainerPath, ReadOnly = readOnly };

        AssertRefused(new HostConfig { Mounts = [Socket(readOnly: true)] }, null);
        AssertRefused(new HostConfig { Mounts = [Socket(readOnly: false)] }, display);
        AssertRefused(new HostConfig { Devices = [new DeviceMapping { PathOnHost = "/dev/dri" }] }, display);
        AssertRefused(new HostConfig { DeviceCgroupRules = ["c 226:* rw"] }, display);
    }
}
