using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Most tools write only into folders that exist, so a run creates the missing folder of every path its arguments name,
/// and takes back what is still empty when it has ended. The runs go to a stand-in daemon, but for one. They use the shared
/// telemetry log, so they run in the telemetry collection.
/// </summary>
[Collection("TelemetryTests")]
public sealed class OutputFolderTests : IDisposable
{
    private readonly string _base = Path.Combine(Path.GetTempPath(), $"output_folders_{Guid.NewGuid():N}");
    private readonly string _workingDir;

    public OutputFolderTests()
    {
        _workingDir = Path.Combine(_base, "project");
        Directory.CreateDirectory(_workingDir);
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_base, "telemetry"));
        ContainerTelemetry.LogLevelChecker = () => "Verbose";
        ContainerTelemetry.TelemetryOptedOutChecker = () => false;
    }

    public void Dispose()
    {
        try
        {
            ContainerTelemetry.Shutdown();
            Directory.Delete(_base, true);
        }
        catch { /* best-effort teardown */ }
    }

    [Theory]
    [InlineData("yosys", "-p", "select top/u1/reg_q; select -add top/u2/*")]
    [InlineData("yosys", "-p", "flatten; select top/u_core.cnt_q")]
    [InlineData("yosys", "-p", "opt_clean -purge top/u1; setattr -set keep 1 top/u2.cnt")]
    [InlineData("yosys", "-p", "read_verilog missing/deep/top.v")]
    [InlineData("iverilog", "+incdir+rtl/inc", "top.v")]
    [InlineData("iverilog", "-DURL=http://a.b/c/d.html", "top.v")]
    [InlineData("iverilog", "-DRATIO=1/2.5", "top.v")]
    [InlineData("iverilog", "-y", "vendor/cells", "top.v")]
    [InlineData("verilator", "--trace-depth", "1/2")]
    [InlineData("ghdl", "-a", "rtl/missing.vhd")]
    public async Task RunThatWritesNothing_LeavesTheProjectAsItIs(string tool, params string[] arguments)
    {
        var left = await RunAsync(tool, arguments, () => { });

        Assert.Empty(left);
    }

    [Theory]
    // An output whose name has no extension, first after the commands and options of Yosys.
    [InlineData("out/net", "yosys", "-p", "synth_ice40; write_json out/net")]
    [InlineData("build/top", "yosys", "-p", "synth_ice40; write_blif -attr build/top; stat")]
    [InlineData("logs/stat", "yosys", "-p", "tee -a logs/stat stat")]
    [InlineData("logs/stat", "yosys", "-p", "tee -q -o logs/stat stat")]
    [InlineData("out/net", "yosys", "-p", "synth_ice40 -json out/net")]
    [InlineData("reports/synthesis", "yosys", "-l", "reports/synthesis", "-q")]
    [InlineData("route/top", "nextpnr-ecp5", "--json", "top.json", "--textcfg", "route/top")]
    [InlineData("logs/annotated", "verilator_coverage", "--annotate", "logs/annotated", "coverage.dat")]
    [InlineData("bitstream/top", "icepack", "top.asc", "bitstream/top")]
    [InlineData("sim/top", "iverilog", "-o", "sim/top", "top.v")]
    [InlineData("obj/top", "verilator", "--cc", "top.v", "--Mdir", "obj/top")]
    [InlineData("lib/work", "ghdl", "-a", "--workdir=lib/work", "top.vhd")]
    [InlineData("wave/top", "ghdl", "-r", "top", "--wave=wave/top")]
    // An output whose name has one.
    [InlineData("netlist/top.json", "yosys", "-p", "synth_ice40; write_json netlist/top.json")]
    [InlineData("route/deep/top.asc", "nextpnr-ice40", "--json", "top.json", "--asc", "route/deep/top.asc")]
    [InlineData("wave/top.vcd", "vvp", "top.vvp", "+dump=wave/top.vcd")]
    public async Task FolderOfAnOutput_IsThereForTheToolAndStays(string output, string tool, params string[] arguments)
    {
        var left = await RunAsync(tool, arguments, () => File.WriteAllText(Path.Combine(_workingDir, output), "written"));

        Assert.Equal([output], left);
    }

    [Theory]
    [InlineData("iverilog", "-DDUMP=wave/top", "top.v")]
    [InlineData("iverilog", "-D", "DUMP=wave/top", "top.v")]
    [InlineData("iverilog", "-Ptop.DUMP=\"wave/top\"", "top.v")]
    [InlineData("verilator", "-GDUMP=\"wave/top\"", "top.v")]
    [InlineData("verilator", "+define+DUMP=wave/top", "top.v")]
    public async Task FolderInTheValueOfAMacroOrAParameter_StaysForTheSimulation(string tool, params string[] arguments)
    {
        var left = await RunAsync(tool, arguments, () => { });

        Assert.Equal(["wave"], left);
    }

    // The same with a real tool, whose files reach the folder through the mount of the container.
    [FactIfNoCI]
    public async Task FoldersOfARealRun_StayWhereItWroteAndGoWhereItDidNot()
    {
        using var provider = new E2ETestServiceProvider();
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        var command = new ToolCommand
        {
            Executable = "yosys",
            ToolName = "yosys",
            WorkingDirectory = _workingDir,
            CommandArguments = [new E2ETestCommandArgument("-p"), new E2ETestCommandArgument("log top/u1/reg_q; write_json out/net; tee -a logs/deep/stat stat")]
        };

        var (success, output) = await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);

        Assert.True(success, output);
        Assert.Equal(["logs/deep/stat", "out/net"], Entries());
    }

    [Fact]
    public async Task FolderThatWasThereBefore_Stays()
    {
        Directory.CreateDirectory(Path.Combine(_workingDir, "out"));

        var left = await RunAsync("yosys", ["-p", "write_json out/deep/net"], () => { });

        Assert.Equal(["out"], left);
    }

    [Fact]
    public void FolderOfTwoRuns_StaysUntilTheLastOfThemHasEnded()
    {
        var folder = PathCanonicalizer.GetCanonicalPath(Path.Combine(_workingDir, "out"));
        var first = new OutputFolders();
        var second = new OutputFolders();
        first.Create(Path.Combine(folder, "a"));
        second.Create(folder);

        first.Dispose();
        Assert.Equal(["out"], Entries());

        second.Dispose();
        Assert.Empty(Entries());
    }

    [Fact]
    public void FolderThatBecameASymbolicLink_IsNotFollowed()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating a symbolic link needs a privilege on Windows.");
        var outside = Directory.CreateDirectory(Path.Combine(_base, "outside", "deep")).Parent!.FullName;
        var folder = PathCanonicalizer.GetCanonicalPath(Path.Combine(_workingDir, "out"));
        using (var run = new OutputFolders())
        {
            run.Create(Path.Combine(folder, "deep"));
            Directory.Delete(folder, true);
            Directory.CreateSymbolicLink(folder, outside);
        }

        Assert.True(Directory.Exists(Path.Combine(outside, "deep")));
        Assert.True(Directory.Exists(folder));
    }

    // Runs the tool against a stand-in daemon and returns what is left in the working directory: every file, and every
    // folder with nothing in it. The action stands for the work of the tool.
    private async Task<string[]> RunAsync(string tool, string[] arguments, Action work)
    {
        var port = DockerDaemonDouble.FreePort();
        using var daemon = DockerDaemonDouble.Start(port, "1.47");
        daemon.OnImageInspect = () => { };
        daemon.RunsContainers = true;
        Exception? failure = null;
        daemon.OnContainerCreate = _ => failure = Record.Exception(work);
        using var provider = new E2ETestServiceProvider();
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.DaemonSocketSetting, $"http://127.0.0.1:{port}");
        provider.SettingsService.SetSettingValue(ContainerExtensionModule.PullPolicySetting, "never");
        using var strategy = new DockerExecutionStrategy(provider) { HostFeedback = new RecordingRunFeedback() };
        var command = new ToolCommand
        {
            Executable = tool,
            ToolName = tool,
            WorkingDirectory = _workingDir,
            CommandArguments = arguments.Select(a => (ICommandArgument)new E2ETestCommandArgument(a)).ToList()
        };

        var (success, output) = await strategy.ExecuteAsync(command, TestContext.Current.CancellationToken);

        Assert.True(success, output);
        Assert.Null(failure);
        return Entries();
    }

    private string[] Entries() => Directory.GetFileSystemEntries(_workingDir, "*", SearchOption.AllDirectories)
        .Where(path => File.Exists(path) || Directory.GetFileSystemEntries(path).Length == 0)
        .Select(path => Path.GetRelativePath(_workingDir, path).Replace('\\', '/'))
        .Order(StringComparer.Ordinal).ToArray();
}
