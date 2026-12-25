# Limitations and Threats to Validity

The central contribution of this work is the transparent-integration architecture: the
`IToolExecutionStrategy` hybrid (`DockerExecutionStrategy`) that OneWare Studio dispatches its
FPGA-tool execution to, running the invocation in an isolated container with the project (the folder
that holds its `.fpgaproj` file) mounted read-only at `/workspace`, with only the tool's working directory
writable for a tool that writes and its path arguments mapped there, and passing the tool's output
and exit code back as a native run would. Overhead and reproducibility measurements are
supporting evidence for that architecture, not the object of study. This document records the known
boundaries of the implementation and the corresponding threats to the validity of the evaluation, so
that measured numbers are read against the conditions that produced them. The measurements and the
evaluation hold for the extension as the thesis studied it: the thesis repository pins it at commit
`5fa2f5f`, one commit after release 1.0.10, and its evaluation records name the states the measurements
ran on; the code has changed since.

The limitations below are properties of the upstream toolchain images, the public board packages, or
deliberate security boundaries, not defects of the integration mechanism. The architecture is
agnostic to which binary it dispatches; the constraints describe which binaries are *available* and
under *what conditions* they run.

## Image architecture and GHDL on arm64

The reference image `fentwums/oss-cad-suite` is built locally, for `linux/amd64` only, and is not published
to any registry. Upstream
`oss-cad-suite` arm64 releases omit GHDL, and GHDL is a required front end for the VHDL path
(`ghdl --synth` precedes Yosys, and `ghdl` drives VHDL simulation). To keep a single image that
satisfies the full VHDL and Verilog matrix across all device families, the image is built for amd64
only. On an Apple Silicon (arm64) host the amd64 image therefore runs under emulation by the container
runtime (Rosetta 2 if the runtime uses it, as OrbStack does and Docker Desktop does when its Rosetta
setting is on, otherwise QEMU), which is slower than native.

The integration layer accommodates this through the **Image Platform** setting
(`ContainerExtensionModule.PlatformSetting`, default `auto`), which applies to pulls. When set, it is
attached to `ImagesCreateParameters.Platform`, and the pull retries without an explicit platform if
the platform-pinned pull fails, falling back to the host architecture. A container is created without
a platform of its own, from the image as it was pulled. Of the copied `docker run` commands, only the
one that **Copy Docker Run** builds from the settings before the first run of a session carries
`--platform`; the commands reconstructed from a run do not. The configuration guide documents setting
**Image Platform** to `linux/amd64` on Apple Silicon for exactly this reason.

Impact on the evaluation: any overhead measured on an arm64 host that runs the amd64 image is
dominated by instruction-level emulation, which is an artifact of the image-distribution situation,
not of the architecture's integration or container-lifecycle code. Emulated arm64 results must not
be compared directly against native amd64 results, and must not be attributed to the integration
layer. They are reported separately and read as an upper bound under emulation.

## Registry credential forwarding is scoped to the registry host

When the dashboard's image browser queries a private registry over the Distribution v2 API, it may
forward the local Docker credential read from `~/.docker/config.json`. This forwarding is restricted
to the exact registry host. In `RegistryClient.GetDockerAuthHeader`, the stored `auths` entry is
matched against the registry host after stripping the scheme and trailing slash, with Docker Hub
aliases (`docker.io`, `hub.docker.com`) treated as equivalent. When a registry answers a tags request
with a `401` Bearer challenge, the credential is attached to the token endpoint only if the
challenge's `realm` host equals the registry host (`realmHostIsRegistry` in
`FetchGenericV2TagsAsync`); the realm must additionally be an absolute HTTPS URL. The rationale is in
the source: a malicious or compromised registry could otherwise name an arbitrary `realm` host in its
`WWW-Authenticate` challenge and exfiltrate the stored credential.

A consequence by design is that split-auth private registries, where the token service lives on a
different host than the registry endpoint, are not supported for credential forwarding. The image
browser falls back to unauthenticated access for such registries. This is a security boundary,
not a deficiency: pulling and running a fully qualified private image through the execution strategy
itself is unaffected, since that path delegates to the configured engine and its native credential
store.

## A folder with a colon in its path cannot be mounted

A project folder or working directory whose path contains a colon, other than that of a Windows
drive letter such as `C:\`, cannot be mounted, because Docker's bind syntax `source:target:mode`
uses the colon as its separator. On Linux and macOS every colon counts. The run fails at once,
before the image is pulled, with an error that names the folder and, where a symbolic link leads to
a path with a colon, the place it resolves to. Rename the folder or move it to a path without a
colon.

## Program names of OneWare Studio that the image does not carry

OneWare Studio offers some programs of the OSS CAD Suite by names that the suite no longer or never
had. Such a call fails in the container, as it does with a native installation of the same suite.
Compared with OneWare Studio 1.0.48 and OSS CAD Suite 2026-12-21, these are:

- `nextpnr-machxo2` and `nextpnr-gowin`, two choices of the **NextPnr Tool** setting. Both device
  families are part of `nextpnr-himbaechel`, which is a choice of the same setting; it takes the device
  with `--device` and its other options in a form of its own.
- `gmupack`, a tool with an execution strategy of its own. The program is called `gmunpack`.

## Windows of graphical tools

**Display Access for Graphical Tools** passes the current X11 display to GTKWave, and to nextpnr with
`--gui`, and to nothing else; [Graphical Tools on Linux](graphical-tools.md) describes its use. Its limits:

- It works only on Linux and only with an engine that runs on the machine itself. Windows and macOS are not
  covered, nor is Docker Desktop for Linux, whose engine runs in a virtual machine. There the tool keeps
  its native execution strategy.
- The setting removes the separation between the tool and your other X11 windows: any program with access
  to X11 can read the keys typed into them, and see and control them. X11 knows a narrower access, an
  untrusted cookie, but only an X server built with the SECURITY extension offers it, and the setting does
  not use it.
- A GTKWave save file of the project can still start programs, which then have the same access.
  The window of nextpnr also runs Python modules of the project folder, such as `rlcompleter.py`,
  with that access.
- Under Wayland the window opens through XWayland. A session without XWayland has no display to pass on.
- No login cookie is passed on. An X server that admits programs by cookie alone has to be told once to
  admit your user, as the guide describes.
- A display that is reached by network is refused, including one that `ssh -X` forwards.
- The container gets no access to the graphics card and shares no memory with the X server, so a view may
  draw more slowly than natively.
- On a system with SELinux, such as Fedora, the policy can deny a container the socket of the display. The
  extension does not relax the policy, and `xhost` does not change it; the guide says how to find out.
- With **Network Mode** set to `host`, which is not the default, a container shares the abstract Unix
  sockets of the host. An X server that listens on such a socket too can then be reached by every tool,
  with this setting on or off, if it admits your user.
- No window has been opened on a Linux desktop this way yet. In the toolchain image, both programs reach
  a stand-in for an X server through the mounted socket.

## Folders that a run creates for its outputs

Most tools write only into folders that exist, so a run creates the missing folder of every path its
arguments name, and removes those that are still empty when it has ended. Which path names an output
cannot be told from the arguments alone, which has two effects:

- While a run lasts, the working directory can hold an empty folder for a name that is no output, such
  as `top/u1` for the design object in `yosys -p "select top/u1/reg_q"`. When OneWare Studio ends
  before the run does, it stays.
- The folder in the value of a macro, a parameter or a generic, as in `iverilog -DDUMP=wave/top.vcd` or
  `verilator -GDUMP="wave/top.vcd"`, stays after the run even when it is empty, since the simulation
  built with it writes there only in a later run. A value that is an expression, such as `-DSUM=a/b`,
  therefore leaves an empty folder `a`; one of digits alone, such as `-DRATIO=1/2.5`, does not.

## USB access

**USB Access for Programmers** gives a programmer the USB device nodes under `/dev/bus/usb` and nothing
else; [Program a Board from the Container](program-a-board.md) describes its use. Its limits:

- It covers the whole USB bus of the machine the engine runs on, not a single device. What the
  programmer can open there is decided by the permissions of the device nodes on a Linux host, and by
  what is attached to the virtual machine elsewhere.
- Serial ports (`/dev/ttyUSB*`, `/dev/ttyACM*`) and HID devices (`/dev/hidraw*`) are not passed on. The
  programmers that need one, `iceprogduino` and `black-iceprog` a serial port and `icesprog` a HID device,
  therefore get nothing and have to stay on the native strategy. The same holds for `openocd` with an
  adapter it reaches as a HID device.
- A project's `.env` file cannot put another program in the place of the programmer, since the variables
  that decide which code runs are left out. `openocd` runs the configuration scripts of the project,
  though, and these can start programs that then have the access as well.
- On macOS only OrbStack passes USB devices to containers directly. Docker Desktop for Linux runs its
  engine in a virtual machine as well, which does not see the devices of the host.
- A rootless engine does not pass the user's groups on, so there a udev rule has to give the device to
  the user, not to a group.
- No board has been programmed this way yet. With OrbStack 2.2.5, an unprivileged container opened the
  device nodes of the bus for reading and writing; Linux and Windows hosts have not been tested. On
  Windows it is not known whether a container may open the nodes: the kernel gives them to root alone, and
  only a running udev in the WSL distribution opens them to a group.

## The container E2E suite is gated out of CI

The end-to-end suite in `tests/ContainerExtension.UnitTests/DockerExecutionE2ETests.cs` exercises the
real container path: it pulls images, starts containers, and asserts on streamed output. These tests
are timing-sensitive: they depend on registry latency, image-pull throughput, and daemon
responsiveness under load, and are therefore unreliable on a shared, resource-constrained CI runner.
The `FactIfNoCI` attribute skips them when `GITHUB_ACTIONS == "true"`, with the recorded reason
"Skipped in GitHub Actions to prevent Docker Hub rate limits and image pulling flakiness." The
remainder of the suite (parameter assembly, path mapping, shell escaping, bind validation, telemetry
scrubbing) runs in CI unconditionally. What a local run needs is listed in the contributing guide, under
[Running the container tests](https://github.com/FEntwumS/FEntwumS.ContainerExtension/blob/main/CONTRIBUTING.md#running-the-container-tests).

Impact on the evaluation: container-level behavior is validated locally against a built
`fentwums/oss-cad-suite` image rather than on every push. CI guarantees the deterministic,
host-only portions of the strategy; it does not certify end-to-end container execution. Reported
end-to-end results come from controlled local runs, not from the CI matrix.

## Argument and environment size

The container receives the tool's arguments as an argument vector, which its `execve` checks against
the Linux limits. The extension checks them before it creates the container, the total against a
stricter cap of its own, on the arguments after path mapping, counted in UTF-8 bytes with the
terminating NUL of each string:

- One argument or environment string may take at most 131072 bytes, `MAX_ARG_STRLEN`, which is
  32 pages (`include/uapi/linux/binfmts.h`) on the 4 KiB pages of an amd64 host.
- All arguments and environment strings together may take at most 1 MiB. Linux allows a quarter of
  the stack limit, 2 MiB at the default of 8 MiB (`execve(2)`), and counts against it the pointer
  arrays of the arguments and the environment, one pointer of 8 bytes per string on a 64-bit host,
  and the variables that the image and the runtime add, which the extension does not see. The
  extension keeps half of the default quarter as room for these, and this room is ample for a command of a
  few long arguments. The check is not exact, though: a command close to the cap can pass it and
  still fail inside the container with `E2BIG`, when it consists of very many short strings or when
  the container's stack limit is lower; at a stack limit of 4 MiB the quarter equals the 1 MiB cap.

A run over either limit fails with an error that names the limit and the length it found. A tool
whose script grows with the design, such as a yosys script given with `-p`, can take the script as
a file instead (`yosys -s <file>`), which also avoids the limit of 32767 characters on a native
command line on Windows.

## Scope and non-goals

This artifact is an *execution-integration layer*. Its responsibility is to run tool execution
transparently in a container, mediating connection, image resolution, volume mounting,
resource limits, I/O streaming, and telemetry. The following are explicit non-goals:

- **Tool distribution.** The extension does not build, version, or vendor the FPGA toolchain. It
  consumes whatever image is resolved through the hierarchy (`ONEWARE_DOCKER_IMAGE`, the call's
  `docker.image`, per-tool override, the plugin's `docker.image`, default image, hardcoded fallback
  `hdlc/ghdl:yosys`). The capabilities of a given run are the capabilities of the resolved image.
- **A formal security proof of the host daemon.** The implementation hardens the *client* boundary:
  named-pipe server-process trust verification on Windows, socket-owner checks on Unix,
  critical-path bind blocking, workspace path containment that fails a run on a path argument it
  recognizes as a path outside the mounted folder (a path on its own or after `=` counts only when it
  holds a `/` or `\`, is rooted, starts with `~/` or `~\` or follows `--workdir=`, so a bare `..`
  reaches the tool unchecked, and a value that holds `://`, such as a URL, can reach the tool
  unchecked; a path attached directly to an option, without `=` and other than a path after `-P` or a
  rooted, `~/` or `~\` path after `-o`, such as `-I/abs/include`, is checked only when it holds a `/`
  or `\` and only as a whole, its option letters read as its first folder, so a `..` right after them
  can lead the tool up to two levels further up than the check sees;
  [Workspace Access](configuration.md#workspace-access) gives the full rule), unprivileged containers
  only (`--cap-drop=ALL`, `--security-opt no-new-privileges`, a PID-count cap), SSRF gating on
  registry hosts, and telemetry credential scrubbing. It does not, and cannot, prove the host
  container daemon trustworthy. A compromised or misconfigured daemon is outside the trust model. The
  native-fallback path is opt-in and explicitly documented as bypassing container isolation.

These boundaries delimit what the evaluation claims: it measures the cost and reproducibility of
*transparent integration and containerized dispatch*, not the security of the underlying engine or
the provenance of the toolchain image.

## Threats to validity

**Emulation overhead (construct validity).** As above, overhead on an arm64 host running the amd64
image conflates the cost of the integration layer with the cost of CPU emulation. To avoid mistaking
an emulation artifact for an architectural cost, emulated and native results are kept distinct, the
host architecture and image digest are captured per run, and cross-machine claims are restricted to
matching-architecture comparisons.

**Per-machine variance (internal validity).** Single-shot timings on a loaded developer machine are
noisy. The benchmark driver used in the thesis evaluation controls this with warmup runs,
CV-adaptive repetition (sampling continues until the relative standard deviation falls below a target
or a cap is reached), 95% Student-t confidence intervals on every mean, and 2-sigma outlier flagging.
Native-versus-container comparisons use Welch's unpaired t-test, with an interleaved paired mode that
alternates execution backends per iteration so that drift in machine state affects both arms equally.
Residual variance from background load on the host is not eliminated, only bounded and reported. The
CV-adaptive scheme bounds each mean's confidence-interval width rather than the between-group test's
statistical power; the low observed coefficients of variation (typically below 6%) imply high realized
power for the reported effect sizes. Where a concrete measured value belongs, it is drawn from the thesis evaluation results rather than stated here.

**Workload selection (external validity).** The example suite is a coverage matrix, not a
representative sample of production designs. It is constructed to drive every back-end tool the
extension containerizes across the GateMate, iCE40, and ECP5 families and both source languages: three
synthesis back ends (`synth_gatemate`, `synth_ice40`, `synth_ecp5`), three routers (`nextpnr-himbaechel`,
`nextpnr-ice40`, `nextpnr-ecp5`), three packers (`gmpack`, `icepack`, `ecppack`), and both simulation
front ends (`ghdl`, `iverilog`). The *quantitative* overhead matrix, however, is the iCE40,
ECP5, and Icarus Verilog subset measured in the thesis evaluation; GateMate and GHDL synthesis/simulation
are exercised functionally but are not part of the
measured benchmark, which the evaluation tables reflect.
The designs are small interface examples with synthetic pin assignments, not pin-locked reference
designs, so absolute runtimes are short and the relative weight of fixed per-invocation container
overhead is correspondingly larger than it would be for long-running industrial syntheses. The
measured overhead is therefore a conservative (upper-bound) estimate of the steady-state cost on
larger designs, where the fixed container setup amortizes over a longer tool execution.

## Refactors after the evaluation

The two internal refactors the thesis deferred past the evaluation have since been made: release 1.0.13
consolidated the path-canonicalization helper, duplicated across the telemetry, strategy, and command-builder
layers, into `PathCanonicalizer`, and release 1.0.14 split `DockerExecutionStrategy` into a coordinator and
dedicated collaborators, which the [architecture guide](architecture.md) describes. Both came after the
measurements, so the measured subject is the code before them.
