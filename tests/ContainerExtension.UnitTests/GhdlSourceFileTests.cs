using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// GHDL's commands <c>-m</c>, <c>-e</c> and <c>-r</c> take design units, for which a source file is rewritten to the
/// name of its unit. <c>--synth</c> and <c>-c</c> also take source files, before a <c>-e</c> or <c>-r</c> that names the
/// unit; those have to reach GHDL as they are. What GHDL makes of a call is its own to say. The runs may record an
/// error, so the class keeps telemetry in a folder of its own and shares the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class GhdlSourceFileTests : IDisposable
{
    private readonly string _telemetryDir = Path.Combine(Path.GetTempPath(), "OneWareTests_Ghdl", Guid.NewGuid().ToString("N"));
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"ghdl_sources_{Guid.NewGuid():N}");

    public GhdlSourceFileTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(_telemetryDir);
        Directory.CreateDirectory(_project);
        // The unit lies in a library of the project, so a command that takes units gets that library.
        File.WriteAllText(Path.Combine(_project, "test.fpgaproj"), """{ "GHDL-LIB_board": [ "rtl/top.vhd" ] }""");
    }

    public void Dispose()
    {
        ContainerTelemetry.Shutdown();
        Directory.Delete(_project, true);
        if (Directory.Exists(_telemetryDir))
        {
            Directory.Delete(_telemetryDir, true);
        }
    }

    [Theory]
    [InlineData("--synth --std=08 rtl/leaf.vhd rtl/top.vhd -e top")]
    [InlineData("synth --std=08 rtl/leaf.vhdl rtl/top.vhd -e top")]
    [InlineData("-c --std=08 rtl/leaf.vhd rtl/top.vhd -e top")]
    [InlineData("-c --std=08 rtl/leaf.vhd rtl/top.vhd -r top")]
    public void SourceFiles_ReachGhdlAsGiven(string arguments)
    {
        Assert.Equal($"ghdl {arguments}", ContainerCommand(arguments));
    }

    [Theory]
    [InlineData("-e rtl/top.vhd", "-e --work=board top")]
    [InlineData("-m --std=08 rtl/top.vhd", "-m --work=board --std=08 top")]
    [InlineData("-r top.vhd", "-r --work=board top")]
    [InlineData("--synth --std=08 top", "--synth --work=board --std=08 top")]
    public void Units_StillGetTheirNameAndLibrary(string arguments, string expected)
    {
        Assert.Equal($"ghdl {expected}", ContainerCommand(arguments));
    }

    [Theory]
    [InlineData("ghdl", "-r top -gSRC=rtl/leaf.vhd", "-r --work=board top -gSRC=rtl/leaf.vhd")]
    [InlineData("/opt/ghdl-tools/bin/yosys", "-m ghdl rtl/top.vhd", "-m ghdl rtl/top.vhd")]
    public void AGenericOrAnotherTool_KeepsItsArguments(string executable, string arguments, string expected)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows reads the arguments as release 1.2.10 did.");
        }

        Assert.Equal($"{Path.GetFileName(executable)} {expected}", ContainerCommand(arguments, executable));
    }

    [Theory]
    [InlineData("-m --work=board top", 1)]
    [InlineData("-e --work=board top", 1)]
    [InlineData("-r --work=board top", 1)]
    [InlineData("-m --work=board top", 0)]
    [InlineData("--synth --work=board rtl/leaf.vhd rtl/top.vhd -e top", 1)]
    public async Task EmptyLibrary_TheRunReportsTheResultOfGhdl(string arguments, int exitCode)
    {
        // What GHDL writes for a library without a unit: the version line alone.
        File.WriteAllText(Path.Combine(_project, "board-obj08.cf"), "v 4\n");
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.RunsContainers = true;
        daemon.ExitCode = exitCode;
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };

        var (success, output) = await strategy.ExecuteAsync(CommandOf(arguments), TestContext.Current.CancellationToken);

        Assert.Equal(exitCode == 0, success);
        Assert.Equal("done", output.Trim());
    }

    private string ContainerCommand(string arguments, string executable = "ghdl")
        => string.Join(' ', DockerCommandBuilder.BuildContainerParameters("img:latest", CommandOf(arguments, executable), null, null, null, (_, _) => { }).Cmd);

    private ToolCommand CommandOf(string arguments, string executable = "ghdl") => new()
    {
        Executable = executable,
        ToolName = Path.GetFileName(executable),
        WorkingDirectory = _project,
        CommandArguments = arguments.Split(' ').Select(a => (ICommandArgument)new E2ETestCommandArgument(a)).ToList()
    };
}
