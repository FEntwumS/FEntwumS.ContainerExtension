using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// Most tools write only into folders that exist, so a run creates the missing folder of a path in its arguments. An
/// argument with a slash that is no path must leave nothing in the project.
/// </summary>
public sealed class OutputFolderTests : IDisposable
{
    private readonly string _workingDir = Path.Combine(Path.GetTempPath(), $"output_folders_{Guid.NewGuid():N}");

    public OutputFolderTests() => Directory.CreateDirectory(_workingDir);

    public void Dispose() => Directory.Delete(_workingDir, true);

    [Theory]
    [InlineData("yosys", "-p", "select top/u1/reg_q; select -add top/u2/*")]
    [InlineData("iverilog", "+incdir+rtl/inc", "top.v")]
    [InlineData("iverilog", "-DURL=http://a.b/c/d.html", "top.v")]
    [InlineData("verilator", "--trace-depth", "1/2")]
    public void ArgumentsThatNameNoOutput_LeaveTheProjectAsItIs(string tool, params string[] arguments)
    {
        Assert.Empty(FoldersCreatedBy(tool, arguments));
    }

    [Theory]
    [InlineData("netlist", "yosys", "-p", "synth_ice40; write_json netlist/top.json")]
    [InlineData("netlist", "yosys", "-p", "synth_ice40 -json netlist/top.json; stat")]
    [InlineData("bitstream", "icepack", "top.asc", "bitstream/top.bin")]
    [InlineData("route", "nextpnr-ice40", "--json", "top.json", "--asc", "route/top.asc")]
    [InlineData("sim", "iverilog", "-o", "sim/top", "top.v")]
    [InlineData("obj", "verilator", "--cc", "top.v", "--Mdir", "obj/top")]
    [InlineData("lib", "ghdl", "-a", "--workdir=lib/work", "top.vhd")]
    [InlineData("wave", "vvp", "top.vvp", "+dump=wave/top.vcd")]
    [InlineData("reports", "yosys", "-l", "reports/synthesis", "-q")]
    public void FolderOfAnOutput_IsCreated(string folder, string tool, params string[] arguments)
    {
        Assert.Equal([folder], FoldersCreatedBy(tool, arguments));
    }

    private string[] FoldersCreatedBy(string tool, string[] arguments)
    {
        var command = new ToolCommand
        {
            Executable = tool,
            ToolName = tool,
            WorkingDirectory = _workingDir,
            CommandArguments = arguments.Select(a => (ICommandArgument)new E2ETestCommandArgument(a)).ToList()
        };
        DockerCommandBuilder.BuildContainerParameters("img:latest", command, null, null, null, (_, _) => { });
        return Directory.GetDirectories(_workingDir).Select(path => Path.GetFileName(path)).ToArray();
    }
}
