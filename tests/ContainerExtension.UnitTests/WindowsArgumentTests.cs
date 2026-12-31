using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What arrives in the container of the arguments of a tool on Windows. It is what release 1.2.10 delivered, faults
/// included, since a change to it cannot be told right without a check on Windows: each line below was recorded from that
/// release. A line without a <c>\</c> holds on every system the tests run on.
/// </summary>
[Collection("TelemetryTests")]
public sealed class WindowsArgumentTests : IDisposable
{
    private readonly string _parent = Path.Combine(PathCanonicalizer.GetCanonicalPath(Path.GetTempPath()), "wa_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _project;
    private readonly string _build;

    public WindowsArgumentTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_parent, "telemetry"));
        _project = Path.Combine(_parent, "project");
        _build = Path.Combine(_project, "build");
        Directory.CreateDirectory(_build);
        File.WriteAllText(Path.Combine(_project, "p.fpgaproj"), "{}");
    }

    public void Dispose()
    {
        ContainerTelemetry.Shutdown();
        try
        {
            Directory.Delete(_parent, true);
        }
        catch (IOException) { /* best effort */ }
    }

    private static void SkipWhatOnlyWindowsReads(string argument)
    {
        if (argument.Contains('\\') && !OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows separates folders with a backslash.");
        }
    }

    private string OnTheHost(string argument) => argument.Replace("{P}", _project, StringComparison.Ordinal).Replace("{O}", _parent, StringComparison.Ordinal);

    [Theory]
    [InlineData("{P}/rtl/my files/a.v", "/workspace/rtl/my files/a.v")]
    [InlineData("{P}", "/workspace")]
    [InlineData("{P}/rtl/", "/workspace/rtl")]
    [InlineData(@"rtl\top.v", "rtl/top.v")]
    [InlineData(@"--input=rtl\top.v", "--input=rtl/top.v")]
    [InlineData(@"read_verilog rtl\top.v; synth", "read_verilog rtl/top.v; synth")]
    [InlineData(@"log top/\u_core", "log top//u_core")]
    [InlineData("-DFILE={P}/my files/a.hex", "-DFILE=/workspace/my files/a.hex")]
    [InlineData("-DFILE=\"{P}/a.hex\" -DN=1", "-DFILE=\"/workspace/a.hex\" -DN=1")]
    [InlineData("read_verilog -DFILE={P}/a.hex {P}/a.v", "read_verilog -DFILE=/workspace/a.hex {P}/a.v")]
    [InlineData("-P{P}/lib", "-P/workspace/lib")]
    [InlineData("-o{P}/x.vvp", "-o/workspace/x.vvp")]
    [InlineData("-I{P}/inc", "-I{P}/inc")]
    [InlineData("--work={P}/lib", "--work=lib")]
    [InlineData("/workspace/rtl/../a.v", "/workspace/a.v")]
    [InlineData("http://host/a", "http://host/a")]
    [InlineData("/usr/bin/env", "/usr/bin/env")]
    [InlineData("log 1; write_json out.json\r\n#a", "log 1; write_json out.json\n#a")]
    [InlineData("{P}/../x.v", null)]
    [InlineData(@"..\..\..\x.v", null)]
    [InlineData("SRC=a.v {O}/x.v", null)]
    [InlineData("chparam -set D 1 / 2 top", null)]
    public void AnArgument_ArrivesAsInRelease1_2_10(string argument, string? expected)
    {
        SkipWhatOnlyWindowsReads(argument);
        var outside = new List<string>();
        var delivered = WindowsArguments.Deliver(OnTheHost(argument), isWorkValue: false, isGhdlMakeOrElabOrRun: false, DockerCommandBuilder.ResolveMount(_build), path =>
        {
            outside.Add(path);
            return path;
        });

        Assert.Equal(expected == null, outside.Count > 0);
        if (expected != null)
        {
            Assert.Equal(OnTheHost(expected).Replace('\\', '/'), delivered);
        }
    }

    // Windows reads the letter and the colon of a pattern of Yosys as a drive, and an escaped name as a path from the root of
    // one.
    [Theory]
    [InlineData(@"t:\$mul")]
    [InlineData("t:$mul")]
    [InlineData(@"\u_core")]
    public void ANameThatReadsAsAPathOutsideTheProject_FailsTheRun(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip("Only Windows knows drives.");
        }
        var command = new ToolCommand { Executable = "yosys", ToolName = "yosys", WorkingDirectory = _build, CommandArguments = [new TestCommandArgument("select -assert-none " + name)] };

        var error = Assert.Throws<DockerExecutionException>(() => DockerCommandBuilder.BuildContainerParameters("img:latest", command, null, null, null, (_, _) => { }));

        Assert.Contains($": '{name}'.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{P}/build/out/top.json", "out")]
    [InlineData("-o wave/a.vcd", "wave")]
    [InlineData(@"wave\", "wave")]
    [InlineData("-I{P}/inc http://host/a +incdir+rtl/inc")]
    [InlineData("{O}/x/a.v")]
    public void TheFoldersOfAnArgument_AreThoseOfRelease1_2_10(string argument, params string[] folders)
    {
        SkipWhatOnlyWindowsReads(argument);

        var output = WindowsArguments.OutputFolders(OnTheHost(argument), isDefinition: false, DockerCommandBuilder.ResolveMount(_build));

        Assert.Equal(folders.Select(folder => Path.Combine(_build, folder)), output.Select(entry => entry.Folder));
    }
}
