using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// A backslash separates folders on Windows alone. On Linux and macOS it belongs to the argument, as it does when the
/// tool runs on the host: Yosys escapes a name with it, and a changed pattern can make a check pass that has to fail.
/// The quotes around a path, plain or escaped with a backslash, are no part of the path.
/// </summary>
[Collection("TelemetryTests")]
public sealed class BackslashArgumentTests : IDisposable
{
    private const string UnixOnly = "On Windows a backslash separates folders.";
    private const string WindowsOnly = "Only Windows reads a backslash as a separator and a letter with a colon as a drive.";

    private readonly string _parent = Path.Combine(Path.GetTempPath(), "bs_" + Guid.NewGuid().ToString("N"));
    private readonly string _project;

    public BackslashArgumentTests()
    {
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
    public void OnLinuxAndMacOs_AnArgumentKeepsItsBackslashes(string executable, string argument)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(UnixOnly);
        }

        Assert.Equal(argument, Delivered(executable, argument));
        Assert.DoesNotContain(FoldersOfTheProject(), name => name is not "rtl");
    }

    // The value of a macro that is a string in Verilog has its quotes escaped.
    [Fact]
    public void OnLinuxAndMacOs_TheFolderOfAPathInEscapedQuotesIsCreated()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(UnixOnly);
        }

        Delivered("iverilog", "-DDUMP=\\\"wave/top.vcd\\\"");

        Assert.Equal(["wave"], FoldersOfTheProject());
    }

    [Theory]
    [InlineData("-DFILE=\"{0}\"", "rtl")]
    [InlineData("-DFILE=\"{0}\"", "bob's files")]
    [InlineData("-DFILE='\"{0}\"'", "rtl")]
    [InlineData("-DFILE=\\\"{0}\\\"", "bob's files")]
    [InlineData("-DFILE=\"\\\"{0}\\\"\"", "bob's files")]
    [InlineData("-DFILE=\"{0}\",COPY=\"{0}\"", "bob's files")]
    [InlineData("read_verilog -DFILE=\"{0}\" top.v", "bob's files")]
    [InlineData("read_verilog -DFILE=\\\"{0}\\\" top.v", "rtl")]
    [InlineData("\"{0}\"", "rtl")]
    [InlineData("\"{0}\"", "my files")]
    [InlineData("-P\"{0}\"", "rtl")]
    [InlineData("-o\"{0}\"", "rtl")]
    public void APathInQuotes_IsMappedInsideThem_AndRefusedOutsideTheProject(string argument, string folder)
    {
        if (OperatingSystem.IsWindows() && argument.Contains('\\'))
        {
            Assert.Skip(UnixOnly);
        }
        string With(string path) => argument.Replace("{0}", path, StringComparison.Ordinal);
        var outside = Path.Combine(_parent, folder, "init.hex");

        Assert.Equal(With($"/workspace/{folder}/init.hex"), Delivered("iverilog", With(Path.Combine(_project, folder, "init.hex"))));
        var error = Assert.Throws<DockerExecutionException>(() => Delivered("iverilog", With(outside)));

        Assert.Contains($": '{outside}'.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARelativePathInQuotes_DoesNotLeadOutOfTheProject() =>
        Assert.Throws<DockerExecutionException>(() => Delivered("iverilog", "-DFILE=\"../init.hex\""));

    [Fact]
    public void OnLinuxAndMacOs_AFolderWithABackslashInItsNameIsFound()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(UnixOnly);
        }
        var folder = Directory.CreateDirectory(Path.Combine(_project, @"rtl\old")).FullName;

        Assert.Equal(@"/workspace/rtl\old/top.v", Delivered("yosys", Path.Combine(folder, "top.v")));
    }

    [Fact]
    public void OnLinuxAndMacOs_ALinkWithABackslashInItsNameDoesNotLeadOutOfTheProject()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip(UnixOnly);
        }
        var outside = Directory.CreateDirectory(Path.Combine(_parent, "outside")).FullName;
        Directory.CreateSymbolicLink(Path.Combine(_project, @"rtl\old"), outside);

        var error = Assert.Throws<DockerExecutionException>(() => Delivered("yosys", @"rtl\old/top.v"));

        Assert.Contains(@"rtl\old/top.v", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"rtl\top.v", "rtl/top.v")]
    [InlineData(@"--input=rtl\top.v", "--input=rtl/top.v")]
    [InlineData(@"read_verilog rtl\top.v; synth", "read_verilog rtl/top.v; synth")]
    [InlineData(@"select -assert-none top/\u_core", "select -assert-none top//u_core")]
    public void OnWindows_ABackslashSeparatesFolders(string argument, string expected)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip(WindowsOnly);
        }

        Assert.Equal(expected, Delivered("yosys", argument));
    }

    // Windows reads the letter and the colon of the pattern as a drive and the escaped name as a path from the root of one.
    [Theory]
    [InlineData(@"t:\$mul")]
    [InlineData("t:$mul")]
    [InlineData(@"\u_core")]
    public void OnWindows_ANameThatReadsAsAPathOutsideTheProjectFailsTheRun(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Skip(WindowsOnly);
        }

        var error = Assert.Throws<DockerExecutionException>(() => Delivered("yosys", "select -assert-none " + name));

        Assert.Contains($": '{name}'.", error.Message, StringComparison.Ordinal);
    }
}
