using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// GHDL's commands <c>-m</c>, <c>-e</c> and <c>-r</c> take design units, for which a source file is rewritten to the
/// name of its unit. <c>--synth</c> and <c>-c</c> also take source files, before a <c>-e</c> or <c>-r</c> that names the
/// unit; those have to reach GHDL as they are.
/// </summary>
public sealed class GhdlSourceFileTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), $"ghdl_sources_{Guid.NewGuid():N}");

    public GhdlSourceFileTests()
    {
        Directory.CreateDirectory(_project);
        // The unit lies in a library of the project, so a command that takes units gets that library.
        File.WriteAllText(Path.Combine(_project, "test.fpgaproj"), """{ "GHDL-LIB_board": [ "rtl/top.vhd" ] }""");
    }

    public void Dispose() => Directory.Delete(_project, true);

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

    [Fact]
    public void SourceFiles_AreNotSkippedForAnEmptyLibrary()
    {
        // GHDL fills the library from the files it is given, so an empty one is no reason to skip the call.
        File.WriteAllBytes(Path.Combine(_project, "board-obj08.cf"), [0, 0, 0, 0]);

        Assert.False(DockerExecutionStrategy.IsTargetingEmptyGhdlLibrary(CommandOf("--synth --work=board rtl/leaf.vhd rtl/top.vhd -e top")));
        Assert.True(DockerExecutionStrategy.IsTargetingEmptyGhdlLibrary(CommandOf("-m --work=board top")));
    }

    private string ContainerCommand(string arguments)
        => string.Join(' ', DockerCommandBuilder.BuildContainerParameters("img:latest", CommandOf(arguments), null, null, null, (_, _) => { }).Cmd);

    private ToolCommand CommandOf(string arguments) => new()
    {
        Executable = "ghdl",
        ToolName = "ghdl",
        WorkingDirectory = _project,
        CommandArguments = arguments.Split(' ').Select(a => (ICommandArgument)new E2ETestCommandArgument(a)).ToList()
    };
}
