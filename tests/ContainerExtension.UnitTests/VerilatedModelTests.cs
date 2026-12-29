using ContainerExtension.Services.Docker;
using Docker.DotNet.Models;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The command a run gives the container when the executable is a program of the project itself, such as the model that
/// Verilator built, and when it is a program of the image, which a host path only names.
/// </summary>
public sealed class VerilatedModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("verilated-model-").FullName;
    private readonly string _project;

    public VerilatedModelTests()
    {
        _project = Path.Combine(_root, "project");
        Directory.CreateDirectory(_project);
        File.WriteAllText(Path.Combine(_project, "blink.fpgaproj"), "{}");
    }

    public void Dispose() => Directory.Delete(_root, true);

    // OneWare runs the model from its absolute path, as the tool verilator, in the project folder.
    [Theory]
    [InlineData("simulation")]
    [InlineData("simulation.exe")]
    public void Model_IsStartedWhereVerilatorBuiltIt(string file)
    {
        var model = ProjectFile("build", "sim", "verilator", "tb", file);

        var parameters = Build(model, "verilator", _project);

        Assert.Equal($"/workspace/build/sim/verilator/tb/{file}", parameters.Cmd[0]);
        // The name of the container and the write access go by the names they went by before.
        Assert.StartsWith("containerextension-simulation-", parameters.Name, StringComparison.Ordinal);
        Assert.Contains(parameters.HostConfig.Binds, bind => bind.EndsWith(":/workspace", StringComparison.Ordinal));
    }

    [Fact]
    public void Model_IsFoundFromAWorkingDirectoryBelowTheProjectFolder()
    {
        var model = ProjectFile("build", "sim", "verilator", "tb", "simulation");

        var parameters = Build(model, "verilator", Path.Combine(_project, "build", "sim"));

        Assert.Equal("/workspace/build/sim/verilator/tb/simulation", parameters.Cmd[0]);
        Assert.Equal("/workspace/build/sim", parameters.WorkingDir);
    }

    [Theory]
    [InlineData("/opt/homebrew/bin/verilator", "verilator", "verilator")]
    [InlineData(@"C:\oss-cad-suite\bin\yosys.exe", "yosys", "yosys")]
    [InlineData("vvp", "vvp", "vvp")]
    public void ToolOfTheHost_IsStartedByItsNameInTheImage(string executable, string toolName, string expected)
    {
        Assert.Equal(expected, Build(executable, toolName, _project).Cmd[0]);
    }

    // A toolchain can lie inside the project; its programs are built for the host, not for the container.
    [Theory]
    [InlineData("verilator_bin", "verilator", "verilator_bin")]
    [InlineData("nextpnr-ice40.exe", "nextpnr", "nextpnr-ice40")]
    [InlineData("icebram", "icebram", "icebram")]
    [InlineData("vvp", "simulator", "vvp")]
    [InlineData("gowin_pack", "packer", "gowin_pack")]
    [InlineData("openFPGALoader", "flash", "openFPGALoader")]
    [InlineData("openFPGALoader.exe", "flash", "openFPGALoader")]
    public void ToolBelowTheProjectFolder_IsStartedByItsNameInTheImage(string file, string toolName, string expected)
    {
        Assert.Equal(expected, Build(ProjectFile("tools", file), toolName, _project).Cmd[0]);
    }

    [Fact]
    public void ProgramThatDoesNotExist_KeepsItsName()
    {
        var missing = Path.Combine(_project, "build", "simulation");
        Directory.CreateDirectory(missing);

        // Neither a folder nor a missing file is a program.
        Assert.Equal("simulation", Build(missing, "verilator", _project).Cmd[0]);
        Assert.Equal("simulation2", Build(missing + "2", "verilator", _project).Cmd[0]);
    }

    [Fact]
    public void ProgramOutsideTheMountedFolder_KeepsItsName()
    {
        var outside = Path.Combine(_root, "simulation");
        File.WriteAllText(outside, "");

        Assert.Equal("simulation", Build(outside, "verilator", _project).Cmd[0]);
    }

    [Fact]
    public void LinkOutOfTheMountedFolder_KeepsItsName()
    {
        if (OperatingSystem.IsWindows())
            Assert.Skip("Creating a symbolic link needs a privilege on Windows.");

        var outside = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "simulation"), "");
        File.CreateSymbolicLink(Path.Combine(_project, "model"), Path.Combine(outside, "simulation"));
        Directory.CreateSymbolicLink(Path.Combine(_project, "linked"), outside);

        Assert.Equal("model", Build(Path.Combine(_project, "model"), "verilator", _project).Cmd[0]);
        Assert.Equal("simulation", Build(Path.Combine(_project, "linked", "simulation"), "verilator", _project).Cmd[0]);
    }

    private string ProjectFile(params string[] parts)
    {
        var path = Path.Combine([_project, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");
        return path;
    }

    private static CreateContainerParameters Build(string executable, string toolName, string workingDirectory) =>
        DockerCommandBuilder.BuildContainerParameters("img", new ToolCommand
        {
            Executable = executable,
            ToolName = toolName,
            WorkingDirectory = workingDirectory,
            CommandArguments = []
        }, null, "1000", "1000", (_, _) => { });
}
