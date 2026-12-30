using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// On Linux and macOS a backslash belongs to the argument, as it does when the tool runs on the host: Yosys escapes a name
/// with it, and a changed pattern can make a check pass that has to fail.
/// </summary>
[Collection("TelemetryTests")]
public sealed class BackslashArgumentTests : IDisposable
{
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "bs_" + Guid.NewGuid().ToString("N"));
    private readonly string _project;

    public BackslashArgumentTests()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("On Windows a backslash separates folders.");
        }
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_parent, "telemetry"));
        _project = Path.Combine(_parent, "project");
        Directory.CreateDirectory(_project);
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

    private string[] FoldersOfTheProject() =>
        [.. Directory.EnumerateDirectories(_project, "*", SearchOption.AllDirectories).Select(folder => Path.GetRelativePath(_project, folder))];

    private string Delivered(string executable, string argument)
    {
        var command = new ToolCommand
        {
            Executable = executable,
            ToolName = executable,
            WorkingDirectory = _project,
            CommandArguments = [new TestCommandArgument(argument)],
        };
        return DockerCommandBuilder.BuildContainerParameters("img:latest", command, null, null, null, (_, _) => { }).Cmd[1];
    }

    [Theory]
    [InlineData("yosys", @"read_verilog top.v; select -assert-none t:\$mul")]
    [InlineData("yosys", @"read_verilog top.v; hierarchy -top \top")]
    [InlineData("yosys", "chparam -set MSG \\\"hi\\\" top")]
    [InlineData("yosys", @"select -assert-count 1 \u_core/c:\clk")]
    [InlineData("iverilog", "-DFILE=\\\"init.hex\\\"")]
    [InlineData("iverilog", "-DFILE=\\\"rtl/init.hex\\\"")]
    [InlineData("ghdl", @"-gMSG=a\nb")]
    [InlineData("ghdl", @"--work=\lib\")]
    [InlineData("grep", @"^\s+cell")]
    [InlineData("grep", @"t:\$mul")]
    [InlineData("verilator", @"--waiver=\d+")]
    [InlineData("yosys", @"C:\project\top.v")]
    [InlineData("yosys", @"~\top.v")]
    [InlineData("yosys", @"wave\")]
    public void AnArgumentKeepsItsBackslashes(string executable, string argument)
    {
        Assert.Equal(argument, Delivered(executable, argument));
        Assert.DoesNotContain(FoldersOfTheProject(), name => name is not "rtl");
    }

    // The value of a macro that is a string in Verilog has its quotes escaped.
    [Fact]
    public void TheFolderOfAPathInEscapedQuotesIsCreated()
    {
        Delivered("iverilog", "-DDUMP=\\\"wave/top.vcd\\\"");

        Assert.Equal(["wave"], FoldersOfTheProject());
    }

    [Fact]
    public void AFolderWithABackslashInItsNameIsFound()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_project, @"rtl\old")).FullName;

        Assert.Equal(@"/workspace/rtl\old/top.v", Delivered("yosys", Path.Combine(folder, "top.v")));
    }

    [Fact]
    public void ALinkWithABackslashInItsNameDoesNotLeadOutOfTheProject()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_parent, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_project, @"rtl\old"), outside);

        var error = Assert.Throws<DockerExecutionException>(() => Delivered("yosys", @"rtl\old/top.v"));

        Assert.Contains(@"rtl\old/top.v", error.Message, StringComparison.Ordinal);
    }
}
