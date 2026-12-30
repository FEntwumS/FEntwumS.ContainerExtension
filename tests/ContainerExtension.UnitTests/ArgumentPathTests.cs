using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// The forms in which a path stands in an argument, each with its cases in the table below:
/// <list type="number">
/// <item>A path alone, a blank, a comma, a semicolon and a <c>=</c> in its name included.</item>
/// <item>A path after an option: after <c>=</c>, after <c>-P</c> or <c>-o</c>, after the <c>@</c> of a response file.</item>
/// <item>A list of paths or of options with paths, as make takes in <c>SRCS=</c>.</item>
/// <item>A script of one or more commands, on one line or on several; a blank ends a word there.</item>
/// <item>The options of 2 inside a script.</item>
/// <item>Quotes around a path, a value or the whole argument, escaped or nested as well; a blank inside belongs to the path.</item>
/// <item>A quote inside a word, which is none: <c>8'hff</c>, <c>bob's</c>.</item>
/// <item>A comment, from a <c>#</c> at the start of a word to the end of the line.</item>
/// <item>A text in quotes, such as a message or a command of its own: it may name any path.</item>
/// <item>What is no path: a URL, a name such as <c>top/u1</c>, a library of GHDL.</item>
/// </list>
/// </summary>
[Collection("TelemetryTests")]
public sealed class ArgumentPathTests : IDisposable
{
    private readonly string _parent = Path.Combine(Path.GetTempPath(), "ap_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _project;
    private readonly string _outside;

    public ArgumentPathTests()
    {
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_parent, "telemetry"));
        _project = Path.Combine(_parent, "project");
        _outside = Path.Combine(_parent, "outside");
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

    // {P} is the project folder: its path on the host goes in, /workspace has to come out, and nothing else changes.
    public static TheoryData<string, string> Paths => new()
    {
        // 1. A path alone.
        { "yosys", "{P}" },
        { "yosys", "{P}/rtl/top.v" },
        { "yosys", "{P}/my files/top.v" },
        { "yosys", "{P}/a, b; c = d - Copy/top.v" },
        // 2. A path after an option.
        { "ghdl", "--workdir={P}/build" },
        { "ghdl", "-P{P}/my files/lib" },
        { "ghdl", "@{P}/files.rsp" },
        { "iverilog", "-DFILE={P}/my files/init.hex" },
        { "iverilog", "-o{P}/my files/top.vvp" },
        { "verilator", "+define+FILE={P}/init.hex" },
        { "nextpnr-himbaechel", "--vopt=cst={P}/top.cst" },
        // 3. A list.
        { "yosys", "{P}/a.v {P}/b.v" },
        { "make", "SRCS={P}/a.v {P}/b.v" },
        { "make", "SRCS={P}/my files/a.v {P}/my files/b.v\n{P}/c.v" },
        { "make", "SRCS={P}/a.v ../project/b.v" },
        { "make", "FLAGS=-DA={P}/a.hex -DB={P}/b.hex -o{P}/top.vvp @{P}/files.rsp" },
        { "ghdl", "-gFILES={P}/a.hex;{P}/b.hex,{P}/c.hex" },
        // 4. A script.
        { "yosys", "read_verilog {P}/a.v {P}/b.v; synth; write_json {P}/out.json" },
        { "yosys", "read_verilog {P}/a.v\nsynth\r\nwrite_json\t{P}/out.json" },
        { "openocd", "program {P}/top.bit verify reset exit" },
        // 5. The options inside a script.
        { "yosys", "read_verilog -DFILE={P}/init.hex {P}/top.v; synth" },
        { "yosys", "read_verilog -DFILE={P}/init.hex rtl/top.v; write_json {P}/out.json" },
        { "yosys", "read_verilog -DFILE={P} top.v" },
        { "ghdl", "ghdl --workdir={P}/build -P{P}/lib {P}/a.vhd -e top" },
        { "iverilog", "iverilog -o{P}/top.vvp @{P}/files.rsp {P}/a.v" },
        // 6. Quotes.
        { "yosys", "\"{P}/my files/top.v\"" },
        { "ghdl", "-P\"{P}/my files/lib\"" },
        { "iverilog", "-o\"{P}/my files/top.vvp\"" },
        { "iverilog", "-DFILE=\"{P}/bob's files/init.hex\"" },
        { "iverilog", "-DFILE=\"{P}/init.hex\"" },
        { "iverilog", "-DFILE='\"{P}/init.hex\"'" },
        { "iverilog", "-DFILE=\\\"{P}/bob's files/init.hex\\\"" },
        { "iverilog", "-DFILE=\"\\\"{P}/bob's files/init.hex\\\"\"" },
        { "iverilog", "-DFILE=\"{P}/bob's files/init.hex\",COPY=\"{P}/init.hex\"" },
        { "yosys", "\"{P}/a.v\" \"{P}/my files/b.v\"" },
        { "yosys", "read_verilog \"{P}/my files/a.v\" '{P}/b.v'; write_json {P}/out.json" },
        { "yosys", "read_verilog \"-DFILE={P}/my files/init.hex\" {P}/top.v" },
        { "yosys", "read_verilog -DFILE=\"{P}/my files/init.hex\" -I \"{P}/inc\" {P}/top.v" },
        { "yosys", "read_verilog -DFILE='\"{P}/my files/init.hex\"' {P}/top.v" },
        { "yosys", "\"read_verilog  {P}/a.v; write_json {P}/out.json\"" },
        { "yosys", "'\"read_verilog {P}/a.v; write_json {P}/out.json\"'" },
        { "yosys", "read_verilog -DFILE=\\\"{P}/bob's files/init.hex\\\" {P}/top.v" },
        { "yosys", "read_verilog -DFILE=\\\"{P}/clk=50/init.hex\\\" {P}/top.v" },
        // 7. A quote inside a word.
        { "yosys", "setattr -mod -set width 8'hff top; write_json {P}/out.json" },
        { "yosys", "read_verilog {P}/bob's/a.v; write_json {P}/out.json" },
        // 8. A comment.
        { "yosys", "read_verilog {P}/a.v # don't flatten\nwrite_json {P}/out.json" },
        { "yosys", "read_verilog {P}/a.v # taken from /etc/hosts; see ../../notes.txt" },
        // 9. A text in quotes.
        { "sh", "yosys -p \"read_verilog {P}/a.v; write_json {P}/out.json\"" },
        { "yosys", "log \"the list is /etc/hosts\"; write_json {P}/out.json" },
        { "iverilog", "-DFORMAT=\"%d / %d\"" },
        // 10. No path.
        { "make", "URL=http://host/get?file=/etc/hosts" },
        { "yosys", "select -assert-none top/u1/* %ci*; write_json {P}/out.json" },
    };

    // The places in the table where a path outside the project fails the run: every {P} but those in a text.
    public static TheoryData<string, string> PathsThatCount =>
        [.. Paths.Where(row => row.Data.Item2.Contains("{P}", StringComparison.Ordinal) && !string.Equals(row.Data.Item1, "sh", StringComparison.Ordinal)).Select(row => row.Data)];

    private string Delivered(string executable, string argument)
    {
        if (OperatingSystem.IsWindows() && argument.Contains("\\\"", StringComparison.Ordinal))
        {
            Assert.Skip("On Windows a backslash separates folders, also in front of a quote.");
        }
        var command = new ToolCommand
        {
            Executable = executable,
            ToolName = executable,
            WorkingDirectory = _project,
            CommandArguments = [new TestCommandArgument(argument)],
        };
        return DockerCommandBuilder.BuildContainerParameters("img:latest", command, null, null, null, (_, _) => { }).Cmd[1];
    }

    private string OnTheHost(string argument) => argument.Replace("{P}", _project, StringComparison.Ordinal);

    [Theory]
    [MemberData(nameof(Paths))]
    public void EveryPathOfTheProject_IsMapped_AndNothingElseChanges(string executable, string argument) =>
        Assert.Equal(argument.Replace("{P}", "/workspace", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal), Delivered(executable, OnTheHost(argument)));

    [Theory]
    [MemberData(nameof(PathsThatCount))]
    public void EveryPathOutsideTheProject_FailsTheRun(string executable, string argument)
    {
        for (var place = argument.IndexOf("{P}", StringComparison.Ordinal); place >= 0; place = argument.IndexOf("{P}", place + 1, StringComparison.Ordinal))
        {
            var withOnePathOutside = OnTheHost(argument[..place]) + _outside + OnTheHost(argument[(place + 3)..]);

            var error = Assert.Throws<DockerExecutionException>(() => Delivered(executable, withOnePathOutside));

            Assert.Contains(" 1 path(s) ", error.Message, StringComparison.Ordinal);
            Assert.Contains(_outside, error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("-DFILE=\"../init.hex\"")]
    [InlineData("read_verilog {P}/a.v ../init.hex")]
    [InlineData("SRCS={P}/rtl/a.v ../../init.hex")]
    public void ARelativePath_DoesNotLeadOutOfTheProject(string argument)
    {
        var error = Assert.Throws<DockerExecutionException>(() => Delivered("yosys", OnTheHost(argument)));

        Assert.Contains("/init.hex'.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--work=\"{P}/lib\"", "--work=\"lib\"")]
    [InlineData("--work={P}/my files/lib", "--work=lib")]
    [InlineData("ghdl -a --work={P}/lib {P}/a.vhd", "ghdl -a --work=lib /workspace/a.vhd")]
    public void ALibraryOfGhdl_IsNamedAndNotMapped(string argument, string expected) =>
        Assert.Equal(expected, Delivered("ghdl", OnTheHost(argument)));

    // The folder of an output exists before the tool starts, wherever its path stands in the argument.
    [Theory]
    [InlineData("{P}/my files/top.json", "my files")]
    [InlineData("-o{P}/out/top.vvp", "out")]
    [InlineData("-DA=out/a.vcd,B=wave/b.vcd", "out", "wave")]
    [InlineData("write_json {P}/out/a.json;write_blif wave/a.blif\nstat", "out", "wave")]
    [InlineData("write_json \"{P}/my files/a.json\"; write_blif 'wave/a.blif'", "my files", "wave")]
    [InlineData("'write_json out/a.json; write_blif wave/a.blif'", "out", "wave")]
    public void TheFolderOfEveryPath_IsCreated(string argument, params string[] folders)
    {
        Delivered("yosys", OnTheHost(argument));

        Assert.Equal(folders, Directory.EnumerateDirectories(_project, "*", SearchOption.AllDirectories).Select(folder => Path.GetRelativePath(_project, folder)).Order(StringComparer.Ordinal));
    }
}
