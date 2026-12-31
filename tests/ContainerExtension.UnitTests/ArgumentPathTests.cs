using ContainerExtension.Services.Docker;
using OneWare.Essentials.ToolEngine;
using Xunit;

namespace ContainerExtension.UnitTests;

/// <summary>
/// What arrives in the container of the arguments of a tool on Linux and macOS, by the rule that stands in
/// <see cref="UnixArguments"/>: a word is changed only when it is sure to be a path of the project. A changed word
/// can make a check pass that has to fail, so the table holds commands as people write them, and each has to arrive as it
/// is but for the paths of the project. The tool starts in the folder build of the project. What Windows does stands in
/// <see cref="WindowsArgumentTests"/>.
/// </summary>
[Collection("TelemetryTests")]
public sealed class ArgumentPathTests : IDisposable
{
    // Resolved, since a macOS temporary folder lies behind a link and the project is mounted by the place it leads to.
    private readonly string _parent = Path.Combine(PathCanonicalizer.GetCanonicalPath(Path.GetTempPath()), "ap_" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string[] _projects;
    private readonly string _outside;

    public ArgumentPathTests()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has rules of its own.");
        }
        ContainerTelemetry.InitializeTestEnvironment(Path.Combine(_parent, "telemetry"));
        _projects = [Path.Combine(_parent, "project"), Path.Combine(_parent, "my project")];
        _outside = Path.Combine(_parent, "outside");
        foreach (var project in _projects)
        {
            Directory.CreateDirectory(Path.Combine(project, "build"));
            Directory.CreateDirectory(project + " copy");
            File.WriteAllText(Path.Combine(project, "p.fpgaproj"), "{}");
        }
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

    // {P} is the project folder: its path on the host goes in, /workspace comes out. {p} is the same at a place where
    // another path would stay, since it is in doubt. {X} is that path as a part of a longer name, which stays. {O} is a
    // folder outside the project, which fails the run, {o} one that is in doubt and stays. {!} stands in front of any other
    // word that fails the run. The words in doubt and a few that read as a path without being one, such as /a/, are the
    // limits that the guide names.
    public static TheoryData<string, string[]> Commands => new()
    {
        { "yosys", ["-p", "read_verilog {P}/rtl/a.v; synth_ice40 -top top; write_json {P}/out.json"] },
        { "yosys", ["-p", "read_verilog -formal \"{P}/my src/a b.v\"; prep -top top; sat -verify -prove-asserts"] },
        { "yosys", ["-p", "read_verilog -sv -DINIT=\"\\\"{P}/rom.hex\\\"\" {P}/a.v; prep"] },
        { "yosys", ["-p", "select -assert-none t:$assert; select -assert-count 1 top/a top/b"] },
        { "yosys", ["-p", "select -assert-none */t:$dff %ci*:+[A,B] w:* %d"] },
        { "yosys", ["-p", "techmap -map +/ice40/cells_map.v -map +/techmap.v; abc -lut 4"] },
        { "yosys", ["-p", "abc -script +strash;ifraig;scorr;dc2;dretime;strash;map,{D}"] },
        { "yosys", ["-p", "chparam -set PATTERN \"a;b # c / d\" top; prep"] },
        { "yosys", ["-p", "setattr -set note \"/ not a path\" top; prep"] },
        { "yosys", ["-p", "chparam -set MSG \"//\" top; prep -top top"] },
        { "yosys", ["-p", "log the ratio is 1/2; log a/../b; stat"] },
        { "yosys", ["-p", "read_verilog {P}/a.v {P}/b.v\nprep -top top # was {p}/old.v\nstat"] },
        { "yosys", ["-p", "tee -o {P}/build/stat.txt stat -top top; write_smt2 -wires {P}/build/top.smt2"] },
        { "yosys", ["-p", "select -set x top/\\u/u1.q; select -list @x"] },
        { "yosys", ["-p", "rename top/\\a/b \\a/c; prep"] },
        { "yosys", ["-p", "hierarchy -check -top \\top ; sim -clock clk -scope top/u1 -n 20"] },
        { "yosys", ["-p", "read_verilog a.v; read_verilog ../a.v; read_verilog ./rtl/a.v"] },
        { "yosys", ["-s", "{P}/synth.ys"] },
        { "yosys", ["-c", "{P}/synth.tcl", "--", "{P}/a.v", "top"] },
        { "yosys", ["-l", "{P}/build/yosys.log", "-q", "-p", "synth_ecp5 -json {P}/build/o.json", "{P}/a.v", "{P}/b.v"] },
        { "yosys", ["-p", "read_verilog \"{O}/x.v\"; prep"] },
        { "yosys", ["-p", "read_verilog {P}/a.v; read_verilog {O}/x.v; read_verilog {O}/y.v; prep"] },
        { "yosys", ["-p", "read_verilog {P}/a.v;read_verilog {O}/x.v"] },
        { "yosys", ["-p", "write_json {O}/new.json"] },
        { "yosys", ["-p", ""] },
        { "yosys", ["-p", "chparam -set S \"\" top; prep"] },
        { "yosys", ["-p", "read_verilog \"{P}/a;b.v\"; prep"] },
        { "yosys", ["-p", "read_verilog \"{P}/a#b.v\"; prep"] },
        { "yosys", ["-p", "read_verilog {P}/gr\u00F6\u00DFe.v; prep"] },
        { "yosys", ["-p", "plugin -i ghdl; ghdl --std=08 --workdir={P}/build {P}/a.vhd -e top; prep"] },
        { "yosys", ["-p", "read_verilog -I{p}/rtl/inc {P}/a.v; prep"] },
        { "yosys", ["-p", "read_verilog -I {P}/rtl/inc -DDEPTH=16 {P}/a.v"] },
        { "yosys", ["-p", "select -assert-none top/t:$_DFF_P_ ; select -assert-any {!}/top"] },
        { "yosys", ["-p", "setattr -set src \"a.v:3.1-4.2|/x/y.v:1\" top/w:q"] },
        { "yosys", ["-p", "chparam -set EXPR \"(a/b) && c\" -set W 8'hff top; prep"] },
        { "yosys", ["-p", "read_verilog -DSLASH=/ a.v; prep"] },
        { "yosys", ["-p", "chparam -set RE \"^/a/.*$\" top; prep"] },
        { "yosys", ["-p", "read_verilog   {P}/a.v  ;   prep\t-top  top  ; "] },
        { "yosys", ["-p", "chparam -set S \"say \\\"hi; there\\\" / now\" top; prep"] },
        { "yosys", ["-p", "chparam -set S 'x' top; select -assert-none w:it's/t:$dff"] },
        { "yosys", ["-p", "read_verilog {P}/x'y.v; read_verilog {P}/a.v; prep"] },
        { "yosys", ["-p", "read_verilog {P}/rtl/*.v; prep"] },
        { "yosys", ["-p", "read_verilog -lib {P}/rtl/a.v {P}/rtl/b.v; write_verilog -noattr {P}/build/n.v; write_blif {P}/build/n.blif"] },
        { "yosys", ["-p", "script {P}/synth.ys begin:end; exec -expect-return 0 -- test -f {P}/a.v"] },
        { "yosys", ["-p", "chparam -set MSG \"a  b\" top;; opt;;; stat"] },
        { "yosys", ["-p", "read_verilog \"{P}/my src/a b.v\" \"{P}/my src/c d.v\"; prep"] },
        { "yosys", ["-p", "read_verilog {P}/a.v; select -assert-none \"top/a b\""] },
        { "yosys", ["-p", "chparam -set A \"1 /2\" -set B \"3 / 4\" top; prep"] },
        { "yosys", ["-p", "chparam -set P \"~/x\" top; prep"] },
        { "yosys", ["-p", "sat -verify -prove-asserts -dump_vcd {P}/build/cex.vcd -seq 1 -set-init-zero top"] },
        { "yosys", ["-p", "sat -verify -prove top/ok 1'b1 -set top/en 1 -show top/a,top/b top"] },
        { "yosys", ["-p", "log \"rtl/../a.v\"; prep"] },
        { "yosys", ["-p", "read_verilog rtl/../a.v; prep"] },
        { "yosys", ["-p", "read_verilog\t{P}/a.v\r\nprep -top top\r\n"] },
        { "yosys", ["-p", "chparam -set INIT \"16'h0/8\" top"] },
        { "yosys", ["-p", "connect -set top/a { top/b[3:0] 4'b0 } ; select -assert-none top/c:*/x"] },
        { "yosys", ["-p", "read_verilog -formal {P}/a.v; chparam -set DEPTH 20 top; prep; sat -prove-asserts -verify -tempinduct -seq 1 top"] },
        { "yosys", ["-p", "read_liberty -lib {P}/lib/c.lib; dfflibmap -liberty {P}/lib/c.lib; abc -liberty {P}/lib/c.lib -D 1000 -constr {P}/c.constr"] },
        { "yosys", ["-p", "read_verilog {!}/usr/share/yosys/ice40/cells_sim.v; prep"] },
        { "yosys", ["-p", "tee -o /dev/null stat; stat"] },
        { "yosys", ["-p", "read_verilog {!}/tmp/x.v; prep"] },
        { "yosys", ["-p", "read_verilog {!}{P}2/a.v"] },
        { "yosys", ["-p", "read_verilog \"a.v\" \"{O}/x.v\"; prep"] },
        { "yosys", ["-p", "chparam -set A \"b\" top; read_verilog {O}/x.v"] },
        { "yosys", ["-p", "chparam -set A \"b;\" top; read_verilog {O}/x.v; log \"c\""] },
        { "yosys", ["-p", "log it's; read_verilog {O}/x.v; log it's fine"] },
        { "yosys", ["-p", "log the 'top; read_verilog {o}/x.v; log end' now"] },
        { "yosys", ["-p", "log the 'top; read_verilog {p}/a.v; log end' now"] },
        { "yosys", ["-p", "log 5\" wide; read_verilog {P}/a.v; log 6\" high"] },
        { "yosys", ["-p", "select -assert-none #1; read_verilog {p}/a.v"] },
        { "yosys", ["-p", "select w:#1; read_verilog {O}/x.v"] },
        { "yosys", ["-p", "read_verilog -DROM=\"{O}/rom.hex\" a.v"] },
        { "yosys", ["-p", "read_verilog -DROM=\"{P}/rom.hex\" a.v"] },
        { "yosys", ["-p", "tcl -x '{O}/x.tcl'"] },
        { "yosys", ["-p", "tcl {P}/a.tcl {{p}/a.v}"] },
        { "yosys", ["-p", "tee -a {P}/build/log.txt stat; tee -o{P}/build/x.txt stat; !cat {P}/a.v > {P}/build/b.txt"] },
        { "yosys", ["-p", "!cat {P}/a.v >{p}/build/b.txt"] },
        { "yosys", ["-p", "!cat a.v >{o}/b.txt"] },
        { "yosys", ["-p", "# don't touch\nread_verilog {P}/a.v # it's \"the\" top\nprep"] },
        { "yosys", ["-p", "read_verilog {P}/a.v; # {p}/b.v\nread_verilog {P}/b.v"] },
        { "yosys", ["-p", "# from {o}/x.v\nread_verilog a.v"] },
        { "yosys", ["-p", "read_verilog a.v # {o}/x.v\nread_verilog {O}/x.v"] },
        { "yosys", ["-p", "log #{o}/x.v ; read_verilog a.v"] },
        { "yosys", ["-p", "read_verilog -DA=\"a b\" -DB=\"{P}/rom.hex\" {P}/a.v; chparam -set E \"1 / 2\" top"] },
        { "yosys", ["-p", "read_verilog '{P}/a.v'"] },
        { "yosys", ["-p", "chparam -set N 8'd5 -set M 4'b1 top; read_verilog {P}/a.v; read_verilog {P}/b.v"] },
        { "yosys", ["-p", "chparam -set N 8'd5 -set M 4'b1 top; read_verilog {O}/x.v; read_verilog {P}/b.v"] },
        { "yosys", ["-p", "select -assert-none rtl/u1"] },
        { "yosys", ["-p", "read_verilog -DM=\"see {o}/x.v\" a.v"] },
        { "yosys", ["-p", "read_verilog \"a.v {o}/x.v\""] },
        { "yosys", ["-p", "read_verilog -DP=\"\\\"{O}/x.hex\\\"\" a.v"] },
        { "yosys", ["-p", "read_verilog -DP=\\\"{O}/x.hex\\\" a.v"] },
        { "yosys", ["\"-p\"", "\"read_verilog {O}/x.v\""] },
        { "yosys", ["-p", "'read_verilog a.v; read_verilog {O}/x.v'"] },
        { "yosys", ["-p", "log \"a\";read_verilog {O}/x.v"] },
        { "yosys", ["-p", "log \"a\"; read_verilog \"{O}/x.v\";stat"] },
        { "yosys", ["-p", "log \"open; read_verilog {O}/x.v"] },
        { "yosys", ["-p", "log \"open; read_verilog {o}/x.v; log \"b\""] },
        { "yosys", ["-p", "read_verilog ~/x.v"] },
        { "yosys", ["-p", "read_verilog a.v; prep; read_verilog -sv -DF={P}/rom.hex"] },
        { "yosys", ["-p", "read_verilog -DF={P}/rom.hex"] },
        { "yosys", ["{P}"] },
        { "yosys", ["{P}/rtl/top.v"] },
        { "yosys", ["{P}/my files/top.v"] },
        { "yosys", ["{P}/a, b; c = d - Copy/top.v"] },
        { "yosys", ["{P}/a.v {P}/b.v"] },
        { "yosys", ["read_verilog {P}/a.v {P}/b.v; synth; write_json {P}/out.json"] },
        { "yosys", ["read_verilog {P}/a.v\nsynth\r\nwrite_json\t{P}/out.json"] },
        { "yosys", ["read_verilog -DFILE={P}/init.hex {P}/top.v; synth"] },
        { "yosys", ["read_verilog -DFILE={P}/init.hex rtl/top.v; write_json {P}/out.json"] },
        { "yosys", ["read_verilog -DFILE={P} top.v"] },
        { "yosys", ["\"{P}/my files/top.v\""] },
        { "yosys", ["\"{P}/a.v\" \"{P}/my files/b.v\""] },
        { "yosys", ["read_verilog \"{P}/my files/a.v\" '{P}/b.v'; write_json {P}/out.json"] },
        { "yosys", ["read_verilog \"-DFILE={P}/my files/init.hex\" {P}/top.v"] },
        { "yosys", ["read_verilog -DFILE=\"{P}/my files/init.hex\" -I \"{P}/inc\" {P}/top.v"] },
        { "yosys", ["read_verilog -DFILE='\"{P}/my files/init.hex\"' {P}/top.v"] },
        { "yosys", ["\"read_verilog  {P}/a.v; write_json {P}/out.json\""] },
        { "yosys", ["'\"read_verilog {P}/a.v; write_json {P}/out.json\"'"] },
        { "yosys", ["read_verilog -DFILE=\\\"{P}/bob's files/init.hex\\\" {P}/top.v"] },
        { "yosys", ["read_verilog -DFILE=\\\"{P}/clk=50/init.hex\\\" {P}/top.v"] },
        { "yosys", ["setattr -mod -set width 8'hff top; write_json {P}/out.json"] },
        { "yosys", ["read_verilog {P}/bob's/a.v; write_json {P}/out.json"] },
        { "yosys", ["read_verilog {P}/a.v # don't flatten\nwrite_json {P}/out.json"] },
        { "yosys", ["read_verilog {P}/a.v # taken from /etc/hosts; see ../../notes.txt"] },
        { "yosys", ["log \"the list is /etc/hosts\"; write_json {P}/out.json"] },
        { "yosys", ["select -assert-none top/u1/* %ci*; write_json {P}/out.json"] },
        { "yosys", ["-p", "read_verilog {P}/a.v {!}../../init.hex"] },
        { "yosys", ["-p", "read_verilog {!}{P}.bak/a.v"] },
        { "yosys", ["-p", "select top/a:*/b={!}/etc/hosts"] },
        { "yosys", ["-p", "chparam -set A \"/\" -set B \"//\" -set C \"/ /\" -set D 1 / 2 top"] },
        { "yosys", ["-p", "tcl {P}/x.tcl {{p}} [{p}] {{p}/a.v} `{p}/b`"] },
        { "yosys", ["-p", "!{p}/run.sh; stat"] },
        { "yosys", ["{P}/"] },
        { "yosys", ["/workspace/rtl/", "/workspace/a.v rtl/../b.v"] },
        { "yosys", ["-p", "read_verilog \"{P}/a.v\"; log \"a / b /etc/hosts\"; stat"] },
        { "ghdl", ["-a", "--std=08", "--workdir={P}/build", "-P{P}/lib", "{P}/a.vhd"] },
        { "ghdl", ["-a", "--std=08", "--ieee=synopsys", "-fexplicit", "a.vhd"] },
        { "ghdl", ["-a", "{P}/gr\u00F6\u00DFe.vhd", "{P}/my src/a b.vhd"] },
        { "ghdl", ["-a", "-Wl,-L{p}/lib", "{P}/a.vhd"] },
        { "ghdl", ["-a", "@{O}/files"] },
        { "ghdl", ["--workdir={P}/build"] },
        { "ghdl", ["-P{P}/my files/lib"] },
        { "ghdl", ["@{P}/files.rsp"] },
        { "ghdl", ["-gFILES={P}/a.hex;{P}/b.hex,{P}/c.hex"] },
        { "ghdl", ["ghdl --workdir={P}/build -P{P}/lib {P}/a.vhd -e top"] },
        { "ghdl", ["-P\"{P}/my files/lib\""] },
        { "ghdl", ["-r", "tb", "--stop-time=1us", "-gSRC=x.vhd"] },
        { "ghdl", ["-r", "tb", "-gSRC=rtl/a.vhd"] },
        { "simtool", ["-r", "--std=08", "tb", "--wave={P}/build/tb.ghw", "--stop-time=100ns", "--assert-level=error"] },
        { "simtool", ["-r", "tb", "-gRATIO=1/2", "-gNAME=a/b c", "-gSEP=/", "-gEMPTY="] },
        { "simtool", ["-r", "tb", "-gFILE={P}/my src/in put.txt"] },
        { "simtool", ["-r", "tb", "-gFILE={O}/in.txt"] },
        { "simtool", ["-r", "tb", "-gMSG=say \"a / b\"; done # x"] },
        { "simtool", ["-r", "tb", "-gMSG=/ start"] },
        { "simtool", ["-r", "tb", "-gT=//"] },
        { "simtool", ["-r", "tb", "-gRE={!}/a/"] },
        { "iverilog", ["-g2012", "-o", "{P}/build/sim.vvp", "-I{p}/rtl/inc", "-I", "{P}/rtl", "-y", "{P}/rtl", "-Y.sv", "-s", "tb", "{P}/a.v"] },
        { "iverilog", ["-DROM=\"{P}/rom.hex\"", "{P}/a.v"] },
        { "iverilog", ["-DROM=\\\"{P}/rom.hex\\\"", "{P}/a.v"] },
        { "iverilog", ["-DMSG=\"a / b\"", "-DEMPTY=", "-DEMPTYS=\"\"", "-DHALF=1/2", "a.v"] },
        { "iverilog", ["-DCOMMENT=//", "a.v"] },
        { "iverilog", ["-Ptb.WIDTH=8", "a.v"] },
        { "iverilog", ["-Ptb.NAME=\"x/y z\"", "a.v"] },
        { "iverilog", ["-DNL=\"\\n/\\t\"", "-DBS=\\\\", "a.v"] },
        { "iverilog", ["-c", "{P}/files.f", "-f", "{P}/more.f"] },
        { "iverilog", ["-DROM=\"{O}/rom.hex\"", "a.v"] },
        { "iverilog", ["-DFMT=\"%d/%s;#\"", "a.v"] },
        { "iverilog", ["-DPATHSEP='/'", "a.v"] },
        { "iverilog", ["-tvvp", "-o{P}/build/sim.vvp", "-Mall={P}/build/deps", "{P}/a.v"] },
        { "iverilog", ["-DOP=a||b", "-DDIV=x / y", "-DP2=(1 << 3) / 2", "a.v"] },
        { "iverilog", ["-DDIV=(x) /(y)", "-DMUL=x {!}/y", "a.v"] },
        { "iverilog", ["{P}/a.v", "{P}/my src/a b.v", "{P}/gr\u00F6\u00DFe.v", "{P}/-dash.v", "{P}/a;b.v", "{P}/a#b.v", "{P}/x'y.v"] },
        { "iverilog", ["--", "-dash.v", "my src/a b.v", "gr\u00F6\u00DFe.v", "a;b.v", "a#b.v", "x'y.v"] },
        { "iverilog", ["a.v", "", "b.v"] },
        { "iverilog", ["a.v", " ", "b.v"] },
        { "iverilog", ["\"{O}/my x.v\""] },
        { "iverilog", ["{!}{P}/rtl/../../outside/x.v"] },
        { "iverilog", ["rtl\\a.v"] },
        { "iverilog", ["-o", "/dev/stdout", "/dev/null"] },
        { "iverilog", ["{P}"] },
        { "iverilog", ["{!}{P}2/a.v"] },
        { "iverilog", ["-DX={!}{P}2/a.v"] },
        { "iverilog", ["~/x.v"] },
        { "iverilog", ["-DA=~/x.v"] },
        { "iverilog", ["-DSEP=\"/\"", "a.v"] },
        { "iverilog", ["-DFILE={P}/my files/init.hex"] },
        { "iverilog", ["-o{P}/my files/top.vvp"] },
        { "iverilog", ["iverilog -o{P}/top.vvp @{P}/files.rsp {P}/a.v"] },
        { "iverilog", ["-o\"{P}/my files/top.vvp\""] },
        { "iverilog", ["-DFILE=\"{P}/bob's files/init.hex\""] },
        { "iverilog", ["-DFILE=\"{P}/init.hex\""] },
        { "iverilog", ["-DFILE='\"{P}/init.hex\"'"] },
        { "iverilog", ["-DFILE=\\\"{P}/bob's files/init.hex\\\""] },
        { "iverilog", ["-DFILE=\"\\\"{P}/bob's files/init.hex\\\"\""] },
        { "iverilog", ["-DFILE=\"{P}/bob's files/init.hex\",COPY=\"{P}/init.hex\""] },
        { "iverilog", ["-DFORMAT=\"%d / %d\""] },
        { "iverilog", ["-DDIR={P}/rtl/", "a.v"] },
        { "iverilog", ["-DFILE=\"{!}../../init.hex\""] },
        { "iverilog", ["{!}{P} copy/a.v"] },
        { "iverilog", ["{!}{P}.bak/a.v"] },
        { "iverilog", ["{!}{P}-old/a.v"] },
        { "iverilog", ["-DX=/dev/stdout", "/dev/stderr", "/usr/bin/env"] },
        { "iverilog", ["{!}/dev/ttyUSB0"] },
        { "iverilog", ["{!}/usr/bin/../../etc/x"] },
        { "vvp", ["-M", "{P}/lib", "-mvpi", "{P}/build/sim.vvp", "+ROM={P}/rom.hex", "+vcd"] },
        { "vvp", ["-M{p}/lib", "{P}/build/sim.vvp"] },
        { "vvp", ["sim.vvp", "+MSG=a / b; c", "+SEED=1/3", "+E="] },
        { "vvp", ["sim.vvp", "+RE={!}/x/"] },
        { "vvp", ["sim.vvp", "+ROM={O}/rom.hex"] },
        { "verilator", ["--cc", "--exe", "--build", "-Wall", "--Mdir", "{P}/build/obj_dir", "{P}/a.v", "{P}/sim.cpp"] },
        { "verilator", ["+incdir+{p}/rtl", "{P}/a.v"] },
        { "verilator", ["+incdir+{p}/rtl+{p}/rtl/inc", "{P}/a.v"] },
        { "verilator", ["-CFLAGS", "-I{p}/rtl/inc -O2 -DNAME=\\\"a/b\\\"", "--cc", "{P}/a.v"] },
        { "verilator", ["-LDFLAGS", "-L{p}/lib -lfoo", "--cc", "{P}/a.v"] },
        { "verilator", ["+define+A=1+B=2/3+C=\"x/y\"", "--cc", "a.v"] },
        { "verilator", ["+define+ROM=\"{P}/rom.hex\"", "--cc", "a.v"] },
        { "verilator", ["-GMSG=\"a / b\"", "-GRATIO=1/2", "-GS=\"\"", "+libext+.v+.sv", "--cc", "a.v"] },
        { "verilator", ["-f", "{P}/files.f", "-F", "{P}/more.f", "-y", "{P}/rtl", "--lint-only"] },
        { "verilator", ["+incdir+{o}/inc", "--cc", "a.v"] },
        { "verilator", ["-CFLAGS", "-I{o}/inc -O2", "--cc", "a.v"] },
        { "verilator", ["-CFLAGS", "-O2 -I{p}/rtl -I{o}/inc", "--cc", "a.v"] },
        { "verilator", ["-MAKEFLAGS", "-j 4 OPT=-O3", "--prefix", "Vtop", "-CFLAGS", "-std=c++20 -DX=1/2 -DDATE=\"1 / 2\"", "a.v"] },
        { "verilator", ["{P}/config.vlt", "--waiver-output", "{P}/build/waive.vlt", "-GFILE=\"{P}/rom.hex\"", "{P}/a.v"] },
        { "verilator", ["-CFLAGS", "\"-O2 -I{o}/inc\""] },
        { "verilator", ["-CFLAGS=\"-O2 -I{o}/inc\""] },
        { "verilator", ["-CFLAGS=\"-O2 -I{p}/inc\""] },
        { "verilator", ["--vopt", "-DA={P}/a.v", "-GX={P}/rom.hex", "-DB=-P{P}/lib"] },
        { "verilator", ["@{P}/files.f"] },
        { "verilator", ["+define+FILE={P}/init.hex"] },
        { "verilator", ["--Mdir", "{P}/build/obj/"] },
        { "verilator", ["+incdir+rtl/inc+{p}/inc"] },
        { "verilator", ["+define+A={P}/a.hex+B={P}/b.hex"] },
        { "verilator", ["+define+A=\"{P}/a.hex\"+B=\"{P}/b.hex\""] },
        { "nextpnr-ice40", ["--hx8k", "--package", "ct256", "--json", "{P}/build/o.json", "--pcf", "{P}/pins.pcf", "--asc", "{P}/build/o.asc", "--freq", "48"] },
        { "nextpnr-ecp5", ["--25k", "--lpf={P}/pins.lpf", "--json={P}/build/o.json", "--textcfg", "{P}/build/o.config", "--pre-pack", "{P}/clk.py", "-l", "{P}/build/pnr.log"] },
        { "nextpnr-ecp5", ["--top", "top", "--lpf", "{O}/pins.lpf"] },
        { "nextpnr-himbaechel", ["--device", "GW1NR-LV9QN88PC6/I5", "--vopt", "family=GW1N-9C", "--vopt", "cst={P}/pins.cst", "--json", "{P}/build/o.json"] },
        { "nextpnr-himbaechel", ["--vopt=cst={P}/top.cst"] },
        { "sby", ["-f", "{P}/proof.sby", "bmc", "prove"] },
        { "sby", ["-f", "-d", "{P}/build/out", "{P}/proof.sby"] },
        { "sby", ["--yosys", "yosys -m {P}/lib/ghdl.so", "-f", "{P}/proof.sby"] },
        { "sby", ["--prefix", "{!}../../out", "-f", "proof.sby"] },
        { "sby", ["-f", "{O}/proof.sby"] },
        { "make", ["-C", "{P}", "-f", "{P}/Makefile", "-j4", "TOP=top", "SRC={P}/a.v {P}/b.v"] },
        { "make", ["CFLAGS=-O2 -I{p}/rtl/inc -DX=1/2", "all"] },
        { "make", ["DATE=30/12/2026", "MSG=a / b # c; d", "URL=https://example.org/a/b", "Q=\"x / y\"", "E="] },
        { "make", ["SRC=a.v {O}/x.v", "all"] },
        { "make", ["--eval=SRC := {P}/a.v", "-I{p}/mk", "sim/run"] },
        { "make", ["FLAGS=--x='a b/c' --y=\"d e/f\"", "rtl/a.o"] },
        { "make", ["SUM=s/a/b/g", "RE=s|/x|/y|", "N=and/or"] },
        { "make", ["GLOB=/**/", "all"] },
        { "make", ["CMD=sh -c \"cat {o}/x.v\""] },
        { "make", ["CMD=sh -c \"cat {p}/a.v\""] },
        { "make", ["SRC={P}/a.v {O}/x.v"] },
        { "make", ["SRC=\"a.v {o}/x.v\""] },
        { "make", ["SRC='rtl/a.v {o}/x.v'"] },
        { "make", ["GHDLFLAGS=-P{P}/lib", "all"] },
        { "make", ["GHDLFLAGS=-P{P}/lib --std=08", "all"] },
        { "make", ["GHDLFLAGS=--std=08 -P{P}/lib", "all"] },
        { "make", ["GHDLFLAGS=-P{O}/lib --std=08", "all"] },
        { "make", ["GHDLFLAGS=-P{O}/lib", "all"] },
        { "make", ["OUT=-o{P}/sim.vvp -g2012", "all"] },
        { "make", ["GHDLFLAGS=-P{P}/lib -P{P}/lib2", "all"] },
        { "make", ["GHDLFLAGS=--std=08 --workdir={P}/build -P{P}/lib", "all"] },
        { "make", ["GHDLFLAGS=--workdir={P}/build -P{P}/lib", "all"] },
        { "make", ["GHDLFLAGS=--workdir={P}/build -P{O}/lib", "all"] },
        { "make", ["FILES={P}/a.v,{P}/b.v", "L={P}/a.v:{p}/b.v"] },
        { "make", ["VPATH={P}/rtl:{p}/lib", "all"] },
        { "make", ["VPATH={P}/rtl:{o}/lib", "all"] },
        { "make", ["VPATH=rtl:{o}/lib", "all"] },
        { "make", ["SRC=$(wildcard {P}/rtl/*.v)", "all"] },
        { "make", ["SRC=$(wildcard {O}/rtl/*.v)", "all"] },
        { "make", ["SRC={P}/a.v", "EXPR=\"1 / 2\"", "ALL={P}/a.v \"1 / 2\""] },
        { "make", ["SRCS={P}/a.v {P}/b.v"] },
        { "make", ["SRCS={P}/my files/a.v {P}/my files/b.v\n{P}/c.v"] },
        { "make", ["SRCS={P}/a.v ../project/b.v"] },
        { "make", ["FLAGS=-DA={P}/a.hex -DB={P}/b.hex -o{P}/top.vvp @{P}/files.rsp"] },
        { "make", ["URL=http://host/get?file=/etc/hosts"] },
        { "make", ["SRCS={P}/a.v rtl/../b.v"] },
        { "make", ["SRCS={P}/a.v -DU=http://h/x//y"] },
        { "make", ["SRCS={P}/a.v b/./c.v d//e.v"] },
        { "make", ["SRCS={P}/a.v {!}../../../b.v"] },
        { "make", ["VFLAGS=+incdir+{p}/rtl+{p}/rtl/inc"] },
        { "make", ["VFLAGS=-g2012 -I\"{p}/my src\" -y{p}/rtl"] },
        { "make", ["SRCS={P}/rtl/a.v {!}../../init.hex"] },
        { "make", ["OBJ=obj/c++{X}/a.o -oobj{X}/b.o obj{X}/c.o"] },
        { "make", ["U=file://{X}/a.v", "V=http://h{X}/a.v"] },
        { "make", ["VPATH={!}../../..:{p}/lib"] },
        { "make", ["F=-I{p}/inc -o wave/x.vvp"] },
        { "make", ["A=$(wildcard {P})", "C=({p})", "-I{p}"] },
        { "make", ["X=`{p}/run.sh`"] },
        { "make", ["X=`cat {P}/a.v`"] },
        { "sh", ["-c", "yosys -p 'read_verilog {p}/a.v; prep' && cat '{P}/my src/a b.v'"] },
        { "sh", ["-c", "yosys -p 'read_verilog {o}/a.v; prep'"] },
        { "sh", ["-c", "yosys -p 'read_verilog a.v {o}/a.v'"] },
        { "sh", ["-c", "iverilog 'a.v' '{O}/a.v'"] },
        { "sh", ["yosys -p \"read_verilog {p}/a.v; write_json {p}/out.json\""] },
        { "sh", ["-c", "cat <{p}/a.v 2>{p}/build/e.txt | tee ({p}/b.v)"] },
        { "openocd", ["program {P}/top.bit verify reset exit"] },
        { "make", ["GHDLFLAGS=-P{P} --std=08", "all"] },
        { "make", ["GHDLFLAGS=-P{P}/new -g2 -P{P}/lib", "all"] },
        { "make", ["SRCS={P}/a.v LOG=/dev/null V=1", "all"] },
        { "make", ["OUT={P} V=1", "X=/dev/null V=1", "VPATH={P}:rtl"] },
        { "make", ["VPATH={P}/rtl:rtl/../lib", "SRCS={P}/new rtl/../b.v"] },
        { "make", ["SRCS={P}/new {!}../../b.v", "all"] },
        { "make", ["URL={P}/new http://host//x", "all"] },
        { "verilator", ["+incdir+{p}/rtl+rtl/../inc+{p}/lib", "a.v"] },
        { "yosys", ["-p", "log \"{P} build\"; log \"/~ and /\\d+/\""] },
    };

    public static TheoryData<string, string[]> CommandsWithAPath =>
        [.. Commands.Where(row => row.Data.Item2.Any(argument => argument.Contains("{P}", StringComparison.Ordinal) || argument.Contains("{p}", StringComparison.Ordinal)) && !IsRefused(row.Data.Item2)).Select(row => row.Data)];

    private static bool IsRefused(IEnumerable<string> arguments) =>
        arguments.Any(argument => argument.Contains("{O}", StringComparison.Ordinal) || argument.Contains("{!}", StringComparison.Ordinal));

    private string OnTheHost(string argument, string project)
    {
        foreach (var (mark, folder) in new[] { ("{P}", project), ("{p}", project), ("{X}", project), ("{O}", _outside), ("{o}", _outside), ("{!}", "") })
        {
            argument = argument.Replace(mark, folder, StringComparison.Ordinal);
        }
        return argument;
    }

    private string InTheContainer(string argument, string project)
    {
        argument = OnTheHost(argument.Replace("{P}", "/workspace", StringComparison.Ordinal).Replace("{p}", "/workspace", StringComparison.Ordinal), project);
        return argument.Replace("\r", "", StringComparison.Ordinal);
    }

    private static string[] Delivered(string project, string tool, params string[] arguments)
    {
        var command = new ToolCommand
        {
            Executable = tool,
            ToolName = tool,
            WorkingDirectory = Path.Combine(project, "build"),
            CommandArguments = [.. arguments.Select(argument => new TestCommandArgument(argument))],
        };
        return [.. DockerCommandBuilder.BuildContainerParameters("img:latest", command, null, null, null, (_, _) => { }).Cmd.Skip(1)];
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void ACommand_ArrivesAsItIs_ButForThePathsOfTheProject(string tool, string[] arguments)
    {
        foreach (var project in _projects)
        {
            string[] given = [.. arguments.Select(argument => OnTheHost(argument, project))];
            if (IsRefused(arguments))
            {
                var error = Assert.Throws<DockerExecutionException>(() => Delivered(project, tool, given));

                foreach (var word in arguments.SelectMany(argument => argument.Split("{!}").Skip(1)))
                {
                    Assert.Contains($"'{OnTheHost(word, project).Split([' ', ';', ':', '"'])[0]}", error.Message, StringComparison.Ordinal);
                }
                Assert.Equal(arguments.Any(argument => argument.Contains("{O}", StringComparison.Ordinal)), error.Message.Contains(_outside, StringComparison.Ordinal));
                continue;
            }
            string[] expected = [.. arguments.Select(argument => InTheContainer(argument, project))];
            Assert.Equal(expected, Delivered(project, tool, given));

            // OneWare maps the value of a path placeholder before the run is built.
            var mount = DockerCommandBuilder.ResolveMount(Path.Combine(project, "build"));
            Assert.Equal(expected, Delivered(project, tool, [.. given.Select(argument => DockerCommandBuilder.MapPreparedPath(argument, mount))]));
        }
    }

    [Theory]
    [MemberData(nameof(CommandsWithAPath))]
    public void APathOutsideTheProject_FailsTheRun_OrStaysWhereItIsInDoubt(string tool, string[] arguments)
    {
        foreach (var project in _projects)
        {
            for (var at = 0; at < arguments.Length; at++)
            {
                for (var place = arguments[at].IndexOf("{P}", StringComparison.OrdinalIgnoreCase); place >= 0; place = arguments[at].IndexOf("{P}", place + 1, StringComparison.OrdinalIgnoreCase))
                {
                    string[] changed = [.. arguments];
                    changed[at] = $"{arguments[at][..place]}{{o}}{arguments[at][(place + 3)..]}";
                    string[] given = [.. changed.Select(argument => OnTheHost(argument, project))];
                    if (arguments[at][place + 1] == 'p')
                    {
                        Assert.Equal(changed.Select(argument => InTheContainer(argument, project)), Delivered(project, tool, given));
                        continue;
                    }

                    var error = Assert.Throws<DockerExecutionException>(() => Delivered(project, tool, given));

                    Assert.Contains(" 1 path(s) ", error.Message, StringComparison.Ordinal);
                    Assert.Contains(_outside, error.Message, StringComparison.Ordinal);
                }
            }
        }
    }

    // The ten lines of the rule, one after the other; without a second text, the run fails. In build, the link cpu leads to
    // ip/cpu, abs to the same folder by its absolute path, hop to abs, esc to that folder by way of the folder above the
    // project, and out to a folder outside, where the link into leads back into the project.
    [Theory]
    [InlineData("{P}/a.v", "/workspace/a.v")]
    [InlineData("{O}/into/a.v", "/workspace/build/ip/cpu/a.v")]
    [InlineData("read_verilog {P}/build/cpu/a.v {P}/build/hop/a.v", "read_verilog /workspace/build/ip/cpu/a.v /workspace/build/ip/cpu/a.v")]
    [InlineData("select -assert-none cpu/t:$dlatch", "select -assert-none cpu/t:$dlatch")]
    [InlineData("select -assert-none \"cpu/t:$dlatch\" ../build/cpu/u1 abs/u1", "select -assert-none \"cpu/t:$dlatch\" ../build/cpu/u1 abs/u1")]
    [InlineData("read_verilog cpu/a.v; write_json cpu/new.json", "read_verilog cpu/a.v; write_json cpu/new.json")]
    [InlineData("read_verilog {O}/a.v")]
    [InlineData("read_verilog ../../a.v")]
    [InlineData("read_verilog out/a.v")]
    [InlineData("write_json ../build/out/new.json")]
    [InlineData("read_verilog {P}/build/out/a.v")]
    [InlineData("read_verilog abs/a.v")]
    [InlineData("read_verilog hop/a.v")]
    [InlineData("read_verilog abs/*.v")]
    [InlineData("write_json abs/new.json")]
    [InlineData("read_verilog esc/a.v")]
    [InlineData("SRCS={P}/a.v abs/a.v")]
    [InlineData("SRCS={P}/a.v b.v out/a.v")]
    [InlineData("SRCS=\"abs/a.v b.v\"")]
    [InlineData("select -assert-none abs/t:$mul abs/w:u1.q abs/\\u1.q abs/*", "select -assert-none abs/t:$mul abs/w:u1.q abs/\\u1.q abs/*")]
    [InlineData("GHDLFLAGS=-P{P}/lib --std=08 -P\"{P}/lib\" -o{P}/x @{P}/list", "GHDLFLAGS=-P/workspace/lib --std=08 -P\"/workspace/lib\" -o/workspace/x @/workspace/list")]
    [InlineData("GHDLFLAGS=-P{O}/lib --std=08")]
    [InlineData("GHDLFLAGS=-P{P}/build/abs --std=08", "GHDLFLAGS=-P/workspace/build/ip/cpu --std=08")]
    [InlineData("GHDLFLAGS=-P{P}/build/out --std=08")]
    [InlineData("-I{P}/inc +incdir+{P}/a+{P}/b tcl {{P}/c} >{P}/d", "-I/workspace/inc +incdir+/workspace/a+/workspace/b tcl {/workspace/c} >/workspace/d")]
    [InlineData("read_verilog a.v # {P}/b.v", "read_verilog a.v # /workspace/b.v")]
    [InlineData("log \"see {P}/b.v\"", "log \"see /workspace/b.v\"")]
    [InlineData("-I{O}/inc +incdir+{O}/a tcl {{O}/c} >{O}/d; log \"see {O}/b.v\" # {O}/b.v", "-I{O}/inc +incdir+{O}/a tcl {{O}/c} >{O}/d; log \"see {O}/b.v\" # {O}/b.v")]
    [InlineData("read_verilog -DROM={P}/rom.hex,{P}/my.v;stat", "read_verilog -DROM=/workspace/rom.hex,/workspace/my.v;stat")]
    [InlineData("SRCS={P}/my files/a.v rtl/../b.v {P}/c.v", "SRCS=/workspace/my files/a.v rtl/../b.v /workspace/c.v")]
    [InlineData("VPATH={P}/build/abs:rtl/../lib", "VPATH=/workspace/build/ip/cpu:rtl/../lib")]
    [InlineData("chparam -set A 1 / 2 -set B \"/\" -set C http://host/etc/hosts top", "chparam -set A 1 / 2 -set B \"/\" -set C http://host/etc/hosts top")]
    public void ALineOfTheRule_Holds(string argument, string? delivered = null)
    {
        foreach (var project in _projects)
        {
            var build = Path.Combine(project, "build");
            var module = Directory.CreateDirectory(Path.Combine(build, "ip", "cpu")).FullName;
            Directory.CreateDirectory(_outside);
            File.WriteAllText(Path.Combine(module, "a.v"), "");
            File.WriteAllText(Path.Combine(_outside, "a.v"), "");
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(build, "cpu"), Path.Combine("ip", "cpu"));
                Directory.CreateSymbolicLink(Path.Combine(build, "abs"), module);
                Directory.CreateSymbolicLink(Path.Combine(build, "hop"), "abs");
                Directory.CreateSymbolicLink(Path.Combine(build, "esc"), Path.Combine("..", "..", Path.GetFileName(project), "build", "ip", "cpu"));
                Directory.CreateSymbolicLink(Path.Combine(build, "out"), _outside);
                if (project == _projects[0])
                {
                    Directory.CreateSymbolicLink(Path.Combine(_outside, "into"), module);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This host does not allow creating a symbolic link.");
            }

            var given = OnTheHost(argument, project);
            if (delivered == null)
            {
                Assert.Throws<DockerExecutionException>(() => Delivered(project, "yosys", given));
            }
            else if (project == _projects[0] || !argument.Contains("into", StringComparison.Ordinal))
            {
                Assert.Equal([InTheContainer(delivered, project)], Delivered(project, "yosys", given));
            }
        }
    }

    [Theory]
    [InlineData("--work=\"{P}/lib\"", "--work=\"lib\"")]
    [InlineData("--work={P}/my files/lib", "--work=lib")]
    [InlineData("ghdl -a --work={P}/lib {P}/a.vhd", "ghdl -a --work=lib /workspace/a.vhd")]
    public void ALibraryOfGhdl_IsNamedAndNotMapped(string argument, string expected) =>
        Assert.Equal([expected], Delivered(_projects[0], "ghdl", OnTheHost(argument, _projects[0])));

    // The folder of an output exists before the tool starts, wherever its path stands in the argument.
    [Theory]
    [InlineData("{P}/build/my files/top.json", "my files")]
    [InlineData("-o{P}/build/out/top.vvp", "out")]
    [InlineData("-DA=out/a.vcd,B=wave/b.vcd", "out", "wave")]
    [InlineData("-I{P}/inc -o wave/b.vvp", "wave")]
    [InlineData("SRCS={P}/a.v -o wave/b.vvp", "wave")]
    [InlineData("read_verilog +/ice40/cells_map.v; techmap -map +/techmap.v")]
    [InlineData("write_json {P}/build/out/a.json;write_blif wave/a.blif\nstat", "out", "wave")]
    [InlineData("write_json \"{P}/build/my files/a.json\"; write_blif 'wave/a.blif'", "my files", "wave")]
    [InlineData("'write_json out/a.json; write_blif wave/a.blif'", "out", "wave")]
    public void TheFolderOfEveryPath_IsCreated(string argument, params string[] folders)
    {
        Delivered(_projects[0], "yosys", OnTheHost(argument, _projects[0]));

        var build = Path.Combine(_projects[0], "build");
        Assert.Equal(folders, Directory.EnumerateDirectories(build, "*", SearchOption.AllDirectories).Select(folder => Path.GetRelativePath(build, folder)).Order(StringComparer.Ordinal));
    }
}
