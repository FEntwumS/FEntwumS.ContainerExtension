# Changelog

All notable changes to the OneWare Container Extension are documented here.
This format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Tests

- New tests cover a line of each stream of a tool that the engine sends in turns and cuts inside a character of more than one byte: a run and the log window give both lines as the tool wrote them.

## [1.2.11] - 2026-12-31

Fixes faults of tool runs and of the Container Dashboard. One of them could let a formal check with Yosys pass that has to fail: the extension took a name of the design for a path and rewrote it. The first three entries below say which checks have to run again, and what holds on Windows, where arguments are still read as in release 1.2.10. On Linux and macOS, a name in an argument now reaches the tool as it is written, apart from the names of libraries and units of GHDL, and a path outside the project is noticed in more places than before and fails the run with an error that names it. The toolchain image is built from OSS CAD Suite 2026-12-30; an image that is already there need not be built again. OneWare Studio 1.0.45 or later is still required.

### Changed

- On Linux and macOS, a backslash in an argument reaches the tool as it is, as in a native run. Previously, every backslash became a slash, so the Yosys pattern `t:\$mul` arrived as `t:/$mul`, and a check such as `select -assert-none t:\$mul` passed on a design with a multiplier. A Windows path such as `rtl\top.v` in an argument is therefore no path on Linux and macOS anymore.
- On Linux and macOS, a relative path in an argument reaches the tool as it is written. Previously, one through a symbolic link in the project became the absolute path that the link leads to, also where the word was no path: with a link `cpu` to `ip/cpu`, the Yosys check `select -assert-none cpu/t:$dlatch` arrived with `/workspace/ip/cpu/t:$dlatch`, which matches nothing, so it passed on a module `cpu` with a latch. Releases 1.0.0 to 1.1.0 rewrote every name with a slash this way, such as `top/u1`, with or without a link. A Yosys command that arrived with such a name did nothing: a `select` with `-assert-none`, `-assert-count 0` or `-assert-max 0` passed, and so did a proof after a `chformal -assume -remove top/*` that removed no assumption. A result that rests on one says nothing, and the check has to run again. Its log shows the changed name in the line `Running command`. A relative path to a file, or to a new one with an extension, now fails the run with an error that names it when it lies behind a link that the container cannot follow, that is one with an absolute target or one that leaves the project and comes back: give the link a relative target inside the project, or pass the absolute path.
- On Windows, arguments are read as in release 1.2.10; none of the changes to arguments in this list applies there. A limit of every release remains: a check that names something with a backslash, such as `top/\u_core`, or a module that is called like a symbolic link or a junction can pass where it has to fail. Older releases had two more on Windows. Releases 1.0.0 to 1.1.0 rewrote every name with a slash there as well, such as `top/u1`. Releases 1.0.0 to 1.2.1 took a pattern with one letter and a colon, such as `t:$mul`, `w:clk` or `top/t:$mul`, for a path on a drive and replaced it without an error: `t:$mul` arrived as `/workspace/invalid_escaped_path`, so `select -assert-none t:$mul` passed on a design with a multiplier. Since 1.2.2, a pattern that reads as a path outside the project fails the run with an error that names it. One that reads as a path inside the project can still pass, such as `top/c:u1` when the current folder of OneWare Studio lies in the project on drive `C:`. This follows from the code of these releases and was not tried on Windows. Run each of these checks from a file, with `yosys -s <file>`; a script in a file reaches Yosys as it is, in every release.
- The toolchain image is built from the OSS CAD Suite release 2026-12-30, which Build Local Image offers as `Pinned 2026-12-30 (recommended)`, instead of 2026-12-29; the tarball is checked against the SHA-256 that GitHub reports for that release asset. An image that is already there keeps working and need not be built again for this release.
- The build-time analyzer Meziantou.Analyzer is updated from 3.0.366 to 3.0.367. It does not ship with the extension.

### Fixed

- The open Container Dashboard follows a change of the color scheme. Previously, its cards kept the background of the old scheme while most of their texts took the color of the new one, so both were dark or both light until the dashboard was opened again.
- Every text to which the Container Dashboard gives its color, in its banner, its dialogs and the log window too, has a contrast of at least 4.5:1 in the dark and in the light scheme, as WCAG 2.2 asks for text of this size. Previously, section titles, column heads and the buttons **Save Settings** and **Build** had less than 3:1 in the light scheme. The colors are those of the host's theme, made darker or lighter as far as needed; the public property `UIBuilderHelpers.OnAccentColor` is now `OnFillColor`. The hints in the empty search box and in the log filter have this contrast as well; the theme shows them in half the opacity of other text, with 3.16:1 in the light scheme.
- A container that ends at once after **Start** in the Container Dashboard can be used again: its buttons work and its status is the new one. Previously, the row stayed locked at "Starting...", **Logs** and **Remove** included, until the list was searched or sorted. The same holds for an image that **Remove** leaves in the list, such as one with a second tag.
- The image list of the Container Dashboard shows a changed tag, and an image that takes the place of one of the same size, with the next refresh. Previously, it was drawn again only when the number of the images or their total size had changed.
- A search in the Container Dashboard while the engine does not answer filters the Execution History alone. Previously, it brought back the containers and images of the last answer, a container that ran then as running and with a **Stop** button.
- The title of the Container Dashboard says "Offline / API Error" while the engine does not answer. Previously, the title without this note replaced it at once.
- **Save Logs** in the log window of a container writes every line the window has, whatever its filter shows, and its tooltip names the limit of 2,500 lines. Previously, it wrote the lines that passed the filter alone while the tooltip promised the full log. The window also asks the engine for the last 2,500 lines instead of 500.
- An empty Execution History names the log level that keeps it empty, and where to change it. Previously, it asked to run a tool even after a successful run, which the default level `Errors Only` does not record, nor does `Off`.
- An entry of the Execution History that release 1.2.10 or earlier wrote has no **Pin** anymore. Up to 1.2.9, the log held the ID of the image on this machine as its digest, so the copied reference named an image that no registry knows. The log now has the key `image_digest` instead of `digest`.
- A progress display that goes back to the start of its line, such as that of a programmer, shows each step at once, as in a native run, and so does the log window. Previously, a carriage return without a line feed ended no line, so all steps came together when the tool ended the line. A line of more than 8 MiB is passed on in parts instead of being dropped.
- The output that is still on its way when a tool has ended is read to its end. Previously, a run dropped what came later than 5 s after the end of the tool and still counted as successful. When the engine does not end the output, a warning now says that the last lines can be missing.
- A rootless engine that answers its first question late is treated as rootless from the next run after its answer on. Previously, no run asked again for a minute, and until then a tool could not write into the project. A run still does not wait for an engine that does not answer this question.
- A working directory that is a relative symbolic link behind another link is mounted where the system finds it. Previously, the link was read from the spelling of its path, so a run could mount a folder above the project, or fail with an error that the folder lies outside it.
- On Linux and macOS, more paths in the arguments of a tool are mapped into the container, and fail the run when they lie outside the project. Previously, the tool got them as paths of the host, which name nothing in the container, and one outside went unnoticed. These are:
  - every path after the first in an argument that begins with an absolute path or whose first `=` stands before one, such as the script `read_verilog -DFILE=<path> <path>`, or `SRCS=<path> <path>` for make,
  - every path of a script after an apostrophe, such as that of the constant `8'hff`, of a folder named `bob's` or of a comment,
  - a path in quotes in an argument without a space, as in `-DFILE="<path>"`, a path in escaped quotes, as in `-DFILE=\"<path>\"`, and every path after the first in a list of quoted ones,
  - a path after a second `=`, as in `--vopt=cst=<path>`, after an option behind one, as in `GHDLFLAGS=-P<path>`, after the `@` of a response file, and in a script also after `-o`,
  - a path of the project directly after another option letter, as in `-I<path>`, in a plusarg such as `+incdir+<path>+<path>`, in a list with colons, after a bracket and after a redirection.
- Two limits remain. A path outside the project still reaches the tool unnoticed where it is in doubt, that is in the places of the last point, in a comment and between quotes after other words, such as the second path of `SRCS="a.v <path>"`. There it can be one of the image, as in `-I/usr/share/verilator/include`, or belong to a message; in a comment, it failed the run previously. And a path that is part of a longer word stays as it is, also one of the project, as in `file://<path>`, `obj<path>` or `-isystem<path>`.
- On Linux and macOS, a path in an argument ends where its word ends, and the words that follow it stay as they are. Previously, `SRCS=<project>/a.v rtl/../b.v` arrived as `SRCS=/workspace/b.v`, without the first file, `VPATH=<project>/rtl:rtl/../lib` lost its first folder, `OUT=<project> V=1` failed the run, `http://` in a later word lost a slash, and so did a path at its end, which `-DDIR=<project>/data/` needs. A relative path that follows an absolute one is now checked like any other.
- On Linux and macOS, a slash without a name behind it, as in `-DSEP=/` or `1 / 2`, is no path. Previously, it failed the run as a path outside the project. `/dev/stdout` and `/dev/stderr` pass as `/dev/null` does.
- On Linux and macOS, the path of the project itself may hold a space without quotes in a script. Previously, it was cut at the space in most scripts, and the run failed.
- On Linux and macOS, a generic such as `-gSRC=rtl/a.vhd` keeps its value with `ghdl -r` and the like. Previously, it arrived as `a`, like a file name that stands for its unit. The same happened to an argument that ends in `.vhd` of any tool below a folder with `ghdl` in its name, such as a script for Yosys in `/opt/ghdl-tools`.
- On Linux and macOS, the missing folder of an output is also created when the path stands directly after `-o` or holds a space. Previously, the tool did not find the folder, and the run made folders with wrong names, which it removed again afterwards.

### Documentation

- The getting-started guide says that the Execution History shows a successful run only from the log level `Info` on. Previously, it sent every reader there after the first run.

### Tests

- New tests check that an argument keeps its backslashes on Linux and macOS and that on Windows it arrives as release 1.2.10 delivered it.
- A new table holds 309 commands as people write them for Yosys, GHDL, Icarus Verilog, Verilator, nextpnr, SymbiYosys and make. Tests check that each arrives as it is but for the paths of the project, also in a project with a space in its name, and that a path outside in the place of each fails the run or, where it is in doubt, stays. Another table holds the ten lines of the rule by which a word is read.
- New tests check the contrast of the colors of the Container Dashboard. The dashboard itself was checked with Avalonia's headless platform, before and after a change of the scheme.
- New tests check that a changed tag of an image makes the Container Dashboard draw its list again.
- New tests check what **Save Logs** writes and how many lines the log window asks for.
- New tests check the sentence of an empty Execution History at every log level.
- New tests check that an entry of release 1.2.9 has no reference to pin and that a recorded digest is read back.
- New tests check that the output of a tool is split into lines as .NET splits it for a tool on the host.
- New tests cover output that arrives long after the end of a tool and output that the engine never ends.
- New tests cover a relative link behind another link as the working directory, and a run after an answer of the engine that came too late.

## [1.2.10] - 2026-12-29

Fixes faults of tool runs, of image pulls and of the Container Dashboard, such as a simulation with Verilator that did not start, a call of GHDL that counted as successful without being run, a changed Custom Daemon Socket that applied only after a restart, and an update of the toolchain that removed images of other projects. A run whose `.env` file or working directory leads out of its project now fails with an error that names it. The toolchain image is built from OSS CAD Suite 2026-12-29 with the current packages of Ubuntu; an image that is already there stays as it is until it is built again with Build Local Image. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built from the OSS CAD Suite release 2026-12-29, which Build Local Image offers as `Pinned 2026-12-29 (recommended)`, instead of 2026-12-21; the tarball is checked against the SHA-256 that GitHub reports for that release asset. The image takes 3.59 GB. Small designs were built with it for iCE40, ECP5, Gowin and GateMate, simulated with Icarus Verilog, Verilator and GHDL, and proven with SymbiYosys.
- A build of the toolchain image with a new pin installs the packages of Ubuntu again. Previously, a machine that had built the image before took them from the build cache in their old state.
- The `.env` file of the working directory follows the rule of a path argument: it is read when it lies inside the mounted folder, symbolic links resolved. Otherwise the run fails with an error that names the file.
- The working directory of a run follows the same rule: with symbolic links resolved, it lies inside the project folder it is named in. Otherwise the run fails with an error that names both.
- The bind check refuses a folder that contains a critical host path as well, such as `/`, `/usr` or `/var`, or on a Mac the home folder when `/var/run/docker.sock` leads into it. Such a folder was never mounted as a project; now a run fails too when its working directory is one.
- The quick action **Update All Images** is called **Update Tool Images** and pulls the images that the tools of OneWare Studio run in, each for the platform it has, after it has listed them and you have confirmed. Previously, it pulled every tagged image of the machine again, those of other programs included, for the platform of the setting **Image Platform**, and asked nobody.
- The release package contains the license texts of the libraries it ships, Docker.DotNet and Newtonsoft.Json, in the folder `licenses`. The build takes them from the packages of the libraries and fails when one has none.
- CI builds the final stage of the toolchain image without the build cache, so every run installs and scans the packages that Ubuntu serves at that time. Previously, the stage came from the cache while its lines stayed the same, and the scan reported vulnerabilities whose fix was already published.
- The build-time analyzer Meziantou.Analyzer is updated from 3.0.359 to 3.0.366. It does not ship with the extension.

### Fixed

- With a rootless engine, such as rootless Podman, a tool can write into the project from the first run on. Previously, until the Container Dashboard had been opened, a run used the user and group IDs of the host, and a rootless engine does not let a container with those IDs write there. A **CPU Cores Limit** above the number of processors the engine has is now also lowered to that number from the first run on.
- `ghdl -m`, `-e` and `-r` always run and report GHDL's own output and exit code, as a native run does. Previously, a call whose library held no unit yet was not run at all and counted as successful. A project whose `GHDL_Libraries` names a library without any source file can therefore stop at that library now; take it off the list.
- A pull for the platform of the setting **Image Platform** that the registry refuses is tried again without a platform, whichever way the daemon reports the refusal. Previously, a refusal inside an answer that had already begun ended the pull. An error line now names the platform and the reason.
- When a pull under the policy `always` fails and an older image is there, an error line names the reason and the local image that the run uses. Previously, only the log level `Verbose` showed a failed pull, and not every one.
- A changed **Custom Daemon Socket** applies to the next run, to the next command that the Container Dashboard runs in the terminal and to its next refresh. Previously, it applied after a restart of OneWare Studio alone. When nothing answers at the new address, the run fails and does not go to the engine used before.
- The commands that the Container Dashboard runs in the terminal, such as **Pull Image**, **Build Local Image** and **Prune System**, go to the engine that the runs use, and a pull asks for the platform of the setting **Image Platform**. Podman takes no named pipe, so on Windows its commands stay with its default connection. Previously, the CLI chose the engine by its own context, so an image could be pulled or built where no run found it, and a pull took the platform of the machine.
- The Execution History records the digest by which the registry of the image knows it, so the reference that **Pin** copies can be pulled on every machine. Previously, it recorded the ID of the image on this machine, which in Docker's classic image store is not the digest at the registry. An image without such a digest is recorded with `local:` before its ID. Its entries have no **Pin** anymore, nor have those of the locally built toolchain image and of runs on the host. Docker's containerd image store gives an image built on this machine a digest as well, so there such an image keeps a **Pin** that no registry knows.
- **Pin** on a run whose image was already named with a digest copies a reference with one digest. Previously, it added a second one, which makes no valid reference.
- When the `.env` file of the working directory cannot be read, an error line names the file and says that the run goes on without its variables. Previously, only the error log did.
- When no container engine is found on Linux or macOS, the Container Dashboard and the notification at the start say so. Previously, the dashboard named Docker as installed but not running. Both also say that a tool that runs in a container fails until an engine answers, or that tools run on this machine when **Allow Native Fallback** is on.
- The hint of the setting **Container Runtime Path** says that an empty field means `docker` from the `PATH`. Previously, it promised to find Podman as well.
- A simulation with Verilator starts in the container. Previously, the container got the file name of the built model alone, `simulation`, and did not find it. A program that lies in the project is now started from there, unless it is named like a tool.
- A container engine that takes a request and does not answer it, or that stops while a tool runs, is named in the error of the run. Previously, the first was reported as a cancellation without an error, the second as a `NullReferenceException` or "The requested failed, see inner exception for details."
- A run that has to pull its image first says so in the output window when the pull starts and when it has ended, at every log level. Previously, only the level `Verbose` showed it, and the run looked as if the tool hung. When the Execution Timeout ends a pull, the error names the pull.
- When the engine reports that a process of a run was killed for lack of memory, the line with the exit code says so and names the Memory Limit in force. Previously, it was "exited with code 137" alone.
- Rancher Desktop without administrative access (`~/.rd/docker.sock`) and a Podman machine on macOS without `podman-mac-helper` are found without a **Custom Daemon Socket**. They are looked for last, so another engine found before is still the one used. When `/var/run/docker.sock` leads to Rancher Desktop, the dashboard names it. Previously, it named Docker and offered to open Docker Desktop. This has not been tried with a real Rancher Desktop or Podman machine.
- **Pull Image**, **Check for Updates & Pull** and **Build Local Image** have 3 hours to finish. Previously, a pull was interrupted after 5 minutes and a build after 20, which is too short for a slow connection.
- The Container Dashboard says how a pull with **Pull Image** and a build with **Build Local Image** have ended: that they are complete, that they timed out or which exit code they had. Previously, the line "Pulling ..." disappeared after 6 seconds, and only a build with **Build & Set Default** named its failure.
- OneWare Studio stays responsive while the log window of a container is open. Previously, the window set its whole text again several times a second, so from some hundred lines on the interface stuttered, and with a tool that prints a lot it stopped answering.
- The log window follows new lines only while its end is in view. Previously, new lines took a reader who had scrolled up back to the end.
- The Container Dashboard puts the focus into its search box when it opens, and not later. Previously, it did so once the registry of the default image had answered, up to 15 seconds later, so what was typed in the editor went into the search box. Until then, it did not refresh itself either.
- A changed **Dashboard Refresh** applies as soon as the settings are saved in the dashboard. Previously, it applied only when the dashboard was opened again.
- **Check for Updates & Pull** removes only the image that its pull replaces, and keeps it when it has another tag, a container or no digest of its registry, which an image built on this machine lacks in Docker's classic image store. Previously, it removed every image from the engine that had neither a tag nor a container, those of other projects included.

### Documentation

- The README says that the image fixes the versions of the tools, instead of promising identical behavior on every machine.
- The limitations guide and the troubleshooting guide say that a run does not use the login of `docker login`, and how to pull an image of a private registry before the run. Previously, they said that such a pull works.
- The contributing guide names every `hdlc/*` image of the container tests that is published for `linux/amd64` alone.
- The limitations guide says that an engine on another machine does not see the project folder, and the configuration guide what the setting **Bypass Named Pipe Security Check** leaves in place.
- The configuration guide says which program of a project a run starts from the project, that the pull of an image counts towards the Execution Timeout, and that the output window announces such a pull at every log level. The troubleshooting of the telemetry guide and the engine table of the README name the two new sockets.
- The getting-started guide says that the dashboard reports the end of a build, and that a build or a pull is stopped after 3 hours.
- `CITATION.cff` names only the DOI that leads to the newest version, and the README, the store readme and the start page of the documentation say that selected releases are archived at Zenodo. Previously, the file also named the DOI and the Software Heritage identifier of a single release, so the source archive of 1.2.9 carries those of 1.2.8.
- The security policy says that a report is confirmed as soon as it has been read. Previously, it named a time of 48 hours.
- The release flow of the contributing guide names the limitations guide, which lists program names compared with a release of the OSS CAD Suite, and the archive at Zenodo.

### Tests

- New tests cover the program of a project that a run starts, an engine that does not answer or stops, the notices about a pull, a run that is short of memory and the search for the two new sockets, against a stand-in for the engine.
- New tests cover the report of a pull or a build, the text of the log window, the interval of the dashboard and the choice of the image that an update replaces. The windows themselves were checked with Avalonia's headless platform.
- New tests cover the retries of the registry client: a registry that fails for the moment is asked again, at most twice and each time with the same request, and one that refuses is asked once.

## [1.2.9] - 2026-12-22

Fixes faults of runs and of the Container Dashboard, such as an image without a tag that downloaded every tag of its repository, a path below a folder with an `=` in its name that no tool found, and an Execution History that stayed empty once its log was larger than 32 KiB. The toolchain image can be built on Apple Silicon again, takes 3.53 GB instead of 6.34 GB and is built from OSS CAD Suite 2026-12-21; an image that is already there stays as it is until it is built again with Build Local Image. The release also removes code that the extension did not use, updates the build-time analyzer Meziantou.Analyzer and brings the guides in line with the code. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built from the OSS CAD Suite release 2026-12-21, which Build Local Image offers as `Pinned 2026-12-21 (recommended)`, instead of 2026-12-18; the tarball is checked against the SHA-256 that GitHub reports for that release asset. The image was built, and small designs ran in it through synthesis, place and route and packing for iCE40, ECP5, Gowin and GateMate, through simulation with Icarus Verilog and Verilator, and through analysis, elaboration and synthesis with GHDL.
- The toolchain image takes 3.53 GB instead of 6.34 GB, measured with the same OSS CAD Suite release. The step that makes the toolchain read-only stored every file a second time in a layer of its own; it now runs before the files are copied into the image. The toolchain in the image is read-only as before.
- The toolchain image has no health check anymore. Nothing read its result, and it started `yosys -V` in the container of every run that lasted longer than 5 s, and again every 30 s.
- CI builds and scans the toolchain image for `dev` only, and no longer a second time when the same content reaches `main`.
- The build-time analyzer Meziantou.Analyzer is updated from 3.0.358 to 3.0.359. It does not ship with the extension.
- The source archives of a release contain `docs/`, `tests/` and `.github/`. Previously, they were left out, so links of the README led nowhere in such an archive and the solution could not be built from it. The release package is not affected.
- The extension is still built against OneWare.Essentials 1.0.45. OneWare Studio 1.0.48, the newest release, changes nothing that the extension uses.

### Fixed

- The toolchain image can be built on a Mac with Apple Silicon again. Previously, the build ended with "Cannot open: Function not implemented" while the archive of the toolchain was extracted, since the `tar` of the Ubuntu base image uses a system call that the emulation of x86-64 programs there does not have. This was seen with OrbStack on the base images of the releases 1.2.4 to 1.2.8.
- An image without a tag is pulled as its `latest` tag alone, as `docker pull` does. Previously, the daemon was asked for the image without a tag and downloaded every tag of it.
- The Toolchain Environment box of the Container Dashboard shows the image that runs use, and a selection that was saved in the settings is shown there as well. Previously, it could show another version than the one set.
- The Execution History shows the runs of a log file larger than 32 KiB. Previously, it showed none of them.
- The Execution History shows runs whose command is longer than 64 KiB, such as one with a long Yosys script. Previously, such a run was missing, and a trim of the log damaged its entry.
- At the log level `Errors Only`, the default, the Execution History shows no share of successful runs, since that level records none of them. Previously, nine successful runs and a failed one showed as "1 runs | 0% success".
- The log window of a container lists every line once. Previously, the lines from before the window was opened were listed twice as soon as a new one arrived.
- **Copy Docker Run** on an entry of the Execution History copies the command of that run. Previously, of two runs at the same time, the one that started first could be entered with the command of the other.
- A command that is refused before its run starts, such as one with `&&` in an argument, reports the reason as an error line. Previously, the run failed silently, since OneWare Studio does not show the returned text.
- When an image is not published for the processor of the machine, such as `hdlc/formal` on a Mac with an Apple chip, the error names the setting that helps, **Image Platform**. Previously, it was the engine's "no matching manifest for linux/arm64/v8" alone.
- With the pull policy `never`, nothing is pulled when OneWare Studio starts. Previously, a missing default image from a registry was pulled at the start under every policy.
- `ghdl --synth` and `ghdl -c` receive the source files they are given, as in `ghdl --synth a.vhd b.vhd -e top`. Previously, the files were rewritten to the names of units, and `--synth` failed because it found no such files.
- A run no longer depends on the Container Runtime Path, which only the copied commands and the dashboard's terminal commands use. Previously, a path with a character that these commands refuse, such as an apostrophe, was accepted in the settings and then made every run fail. Such a run now has no command in the Execution History.
- A run leaves no empty folder behind for an argument with a slash that names no output, such as the object `top/u1/reg_q` in a Yosys script, the plusarg `+incdir+rtl/inc` or a missing source file. It still creates the missing folder of every path in its arguments, since most tools write only into folders that exist, and now removes those that are still empty when it has ended. The limitations guide names the cases in which such a folder stays.
- An absolute path below a folder with an `=` in its name, such as `/home/me/clk=50MHz/top.v`, is mapped into the container. Previously, it was split at the `=`, so the tool did not find the file or the run was refused.
- A tool that ends before the run has asked for its exit code no longer fails with "No such container", which happened over a slow connection to the daemon. The run now removes its container itself on every connection, as it did on the Windows named pipe, instead of leaving that to the daemon. Like the daemon, it removes the anonymous volumes with the container. After a crash of OneWare Studio, a container that ends later stays until the next start, which removes it, now also when the Container Name Prefix is empty.
- The Container Dashboard lists the tags of an image from a registry with a port, such as `localhost:5000/tool`. Previously, such a registry was never asked.
- The quick actions **All to Docker**, **All to Native** and **Copy Docker Run** can be used while the daemon is offline. Previously, all quick actions were disabled then, although **All to Native** is needed just then, and each tool had to be set to native by hand.
- The settings form of the Container Dashboard says that the timestamps go before the extension's own messages. Previously, it said that they go before the output of a tool in the log windows.

### Removed

- Code that the extension did not use: the methods `GetDiskUsageSummaryAsync`, `InspectContainerAsync` and `GetContainerLogsAsync`, a lock that was only taken for reading, the parameter `isDebug` of `ContainerTelemetry.LogExecution`, and two fields of the registry token.
- The `oss-cad-suite-build` submodule in `docker/oss-cad-suite` and its entry in `.gitmodules` are removed. No build read from it: the toolchain image is built from the OSS CAD Suite release tarball that the Dockerfile downloads and checks against its SHA-256, so a clone no longer needs `--recurse-submodules`.

### Documentation

- The README and the store readme have an author section, and the description in the extension list is shorter.
- The README, the store readme and `CITATION.cff` carry the DOI of the extension at Zenodo, and `CITATION.cff` the Software Heritage identifier of release 1.2.8 and the author's ORCID iD.
- The configuration guide says how the values of a `.env` file are read: where a `#` begins a comment, what quotes do, and that backticks and command substitutions such as `$(date)` are removed. It also says for which arguments a run creates folders, which `ghdl` calls keep their source files, and what happens under a runtime path that the copied commands refuse.
- The limitations guide lists the programs that OneWare Studio offers by names the toolchain image does not carry: `nextpnr-machxo2`, `nextpnr-gowin` and `gmupack`. It also says when a folder that a run creates for an output can be seen or stays empty.
- The getting-started guide and the README of `docker/` give the download and the size of the toolchain image, and the getting-started guide lists all quick actions.
- The release flow of the contributing guide begins with the pin of the toolchain image, and the guide says that Dependabot's security updates target `dev`, the default branch. It also names the images that the container tests need on a Mac with an Apple chip.

### Tests

- New tests cover the fixes of runs, settings, the history and the registry client. Those of the log window and of the quick actions need a window and were checked with Avalonia's headless platform instead, and the toolchain image was checked by building it. The stand-in daemon of the tests reads the body of a request and can create, run and remove containers with their anonymous volumes.
- Eight container tests that expect a tool to refuse its input run in an image that has the tool and check its message. Previously, their image did not have it, so they passed whatever the tool would have said.

## [1.2.8] - 2026-12-19

Shows every memory value of the Container Dashboard in KiB, MiB and GiB with a decimal point, like the image and disk sizes, and has CI analyze the GitHub Actions workflows with CodeQL and scan the default branch every week. It also removes code that the extension did not use, updates the build-time analyzer Meziantou.Analyzer, names GitHub's private vulnerability reporting form in the security policy, describes a local test of `dev` in the contributing guide, and corrects the documentation where it no longer matched the code. How the extension runs a tool does not change. OneWare Studio 1.0.45 or later is still required.

A note on the 1.0.x versions: versions 1.0.4 to 1.0.6 were neither tagged nor released. Versions 1.0.7 and 1.0.8 were tagged but not released: they were tagged while the project file still said 1.0.6, and the release workflow took the release's version from the project file, so it built no release for them. Release 1.0.9 fixed the workflow and is the first release after 1.0.3.

### Changed

- The Container Dashboard shows total memory, container RAM and the peak memory of the run history in KiB, MiB and GiB with a decimal point, like the image and disk sizes. Previously, memory values were shown in KB, MB and GB with the decimal separator of the current culture, although they were computed in units of 1024 as well.
- CI runs a second CodeQL analysis over the GitHub Actions workflows, and a weekly scheduled run of the workflow applies new CodeQL queries to the default branch.
- The build-time analyzer Meziantou.Analyzer is updated from 3.0.357 to 3.0.358. It does not ship with the extension.

### Removed

- Code that the extension did not use: `GitHubReleaseClient.GetLatestReleaseTagAsync`, whose only caller was a test that called the live GitHub API and was skipped in CI, the members `DockerConnectionProvider.IsConnected`, `DockerToolConsole.CurrentLevelRank` and `UIBuilderHelpers.SmallFontSize`, two Avalonia settings of the project file that applied to no file, and a skipped test helper that printed the tool types of an installed OneWare Studio.

### Documentation

- `SECURITY.md` names GitHub's private vulnerability reporting form beside the mail address, and the security link of the issue templates opens that form instead of the policy page.
- The contributing guide says how Dependabot's security updates, which always target `main`, reach `dev`, and describes a local test of `dev`: the SDK that `global.json` pins, a build like the release's, the plugin folder on macOS, Linux and Windows, and the tests without a container engine. The README and the getting-started guide link to it for a build from source.
- The README, the package description and the getting-started guide no longer advise restarting OneWare Studio after the install; no supported version needs that restart. The README and the getting-started guide summarize the workspace mount and link to Workspace Access in the configuration guide for the full rules.
- The README's project icon has an alt text that describes the image.
- The documentation, the issue and pull request templates and the past changelog entries are revised for American spelling and consistent terms. Statements that no longer matched the code are corrected: the telemetry guide says that runs through the native fallback are recorded too, the guides give the memory limit and the telemetry size caps in MiB, the Apple Silicon note names Rosetta 2 and QEMU as the emulators, the per-tool image example is a valid image reference, and the getting-started guide links to the contributing guide's local test instead of its own build steps.

## [1.2.7] - 2026-12-18

Builds the toolchain image from OSS CAD Suite 2026-12-18, builds the extension with the .NET SDK 10.0.405 of the security release .NET 10.0.16, keeps the release notes of a GitHub release when the publish workflow attaches the release files, and lets Dependabot propose new .NET SDK releases. It also updates the build-time analyzers, the CodeQL action and the mutation testing tool, names Docker, Podman and the OSS CAD Suite in the README and the citation file, and checks the extension against the newest OneWare Studio. How the extension runs a tool does not change. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built from the OSS CAD Suite release 2026-12-18, which Build Local Image offers as `Pinned 2026-12-18 (recommended)`, instead of 2026-11-28; the tarball is checked against the SHA-256 that GitHub reports for that release asset. The `oss-cad-suite-build` submodule points at the commit of that release, seven commits after the one of 2026-11-28. According to the upstream build rules, `nextpnr-machxo2` is now part of `nextpnr-himbaechel` and no longer a program of its own, SymbiYosys's `super_prove` runs on Python 3, and the Python 2 library is no longer shipped; the tarball itself was not opened for this release.
- The extension is built with the .NET SDK 10.0.405, the SDK of .NET 10.0.16, a security release of 2026-12-08, instead of 10.0.404; `global.json` still disables roll-forward. The SDK brings in `Microsoft.NET.ILLink.Tasks` 10.0.16 instead of 10.0.15, and the extension's lock file follows it.
- The build-time analyzer Meziantou.Analyzer is updated from 3.0.355 to 3.0.357. It does not ship with the extension.
- CI uses the CodeQL action v4.39.7 instead of v4.39.6, with the CodeQL bundle 2.27.7. That release of the action addresses the advisory GHSA-r4rr-x8p7-qv2x.
- The mutation testing tool `dotnet-stryker` is updated from 4.14.2 to 5.2.0. The breaking changes of 5.0.0 concern MSTest projects and solution configurations; the tests here use xunit.v3.
- Dependabot proposes new patch and minor releases of the .NET SDK pinned in `global.json`, daily and against `dev`. A new major SDK is not proposed, since the extension targets the .NET version OneWare Studio runs on.
- The opening paragraph of the README names Docker, Podman and the OSS CAD Suite, and `CITATION.cff` carries the keywords `podman`, `oss-cad-suite`, `vhdl` and `verilog`.
- The extension is still built against OneWare.Essentials 1.0.45. OneWare Studio 1.0.48 is the newest release and OneWare.Essentials 1.0.47 the newest package; of the interfaces the extension uses, only `ISettingsService` has changed since 1.0.45, gaining the member `SaveValues`. The extension calls that interface but does not implement it, and it builds without warnings against OneWare.Essentials 1.0.47.

### Fixed

- The release notes of a GitHub release stay after the publish workflow has attached the release files. The workflow runs when a release is published and updates that release; it sent an empty body with the update, which replaced notes written at publication. It now leaves the body alone. Run against a stand-in of the GitHub API, the release action of the workflow sent an empty body before the fix and none after it. Releases carry notes for users from this release on, and the release flow of the contributing guide says so.

### Tests

- The four test doubles of `ISettingsService` carry the member `SaveValues`, so the tests build against OneWare.Essentials 1.0.47 as well as against 1.0.45. Previously, they did not compile against 1.0.47.

## [1.2.6] - 2026-12-15

Records a run of the native fallback that was cancelled or could not start in the Execution History, tries every allowed address of a registry before its tag lookup fails, treats the name Podman gives a local build of the toolchain image as the build-only image, and keeps the named-pipe tests within the socket path limit of macOS. It also builds the toolchain image on the digest that `ubuntu:26.04` named on 2026-12-15, updates the build-time analyzers, the test SDK and the CodeQL action, and stops CI from cloning the toolchain submodule and from setting up QEMU for the image build. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built on the digest that `ubuntu:26.04` named on 2026-12-15 (`a8417de`), instead of `2431ef4`.
- The build-time analyzers are updated: Meziantou.Analyzer from 3.0.344 to 3.0.355 and Microsoft.CodeAnalysis.NetAnalyzers from 11.0.100 to 11.0.101. The test package Microsoft.NET.Test.Sdk is updated from 18.12.1 to 18.13.0. None of them ships with the extension.
- CI uses the CodeQL action v4.39.6 instead of v4.39.5.
- The build and test, CodeQL and image jobs of CI no longer clone the `oss-cad-suite-build` submodule, which none of them reads; the publish job already did without it. In the logs of one CI run the clone took 0.9 to 2.7 seconds per job.
- The image job of CI no longer sets up QEMU. It builds for `linux/amd64` only, on an x86-64 runner, and the QEMU step pulled `tonistiigi/binfmt` by its `latest` tag and ran it with `--privileged`. The image job of CI built and scanned the image without it before this release was made.
- The comment on the weekly run of the image workflow says that it scans the image of the pinned release with the newest vulnerability database. Previously, it said that the run scans the daily upstream releases.

### Fixed

- A run of the native fallback that is cancelled, or whose executable cannot be started, is recorded in the Execution History, as a container run is: a cancelled run as cancelled, and a run that could not start, with exit code -1 and its error. Previously, only a run whose process ended by itself was recorded. A run ended by the Execution Timeout ends through the same cancellation and is recorded as cancelled; this follows from the code and was not run.
- The registry client tries the allowed addresses of a registry in the order the resolver returns them and fails only when none answers. Previously, it tried the first allowed address only, so a registry whose first address was unreachable, such as an IPv6 address on a network without IPv6 routing, failed the tag lookup although its next address would have answered. Addresses the address gate refuses are still never dialed.
- Update All Images no longer tries to pull the toolchain image when Podman built it. Podman names a local build without a registry `localhost/fentwums/oss-cad-suite`, which the check of the build-only image did not know; it does now, and a run and the command that **Copy Docker Run** copies use the same check, so they treat a Default Container Image of that name as build-only too. A name with a registry port, such as `localhost:5000/fentwums/oss-cad-suite`, is a registry and is pulled as before. The name is taken from the documentation of `podman build`; the tests cover the check itself, and nothing was run against Podman.

### Tests

- New tests cancel a run of the native fallback and start a file that is not a program through it and read the history entry of each, connect to a listener that serves 127.0.0.1 only through the address list `::1`, `127.0.0.1`, and check the Docker and the Podman name of the build-only image for a pull and for Update All Images. Each failed before its fix.
- The tests that connect to a named pipe nobody serves give the pipe a name of eight hex digits instead of 32. On macOS, .NET puts such a pipe at the temp folder plus `CoreFxPipe_` plus the name and refuses a path over 104 characters, so with a `TMPDIR` of 53 characters four of these tests failed with an `ArgumentOutOfRangeException`.

## [1.2.5] - 2026-12-09

Ends a run that is cancelled during the container daemon check as a cancellation instead of starting the tool on the host, keeps the copied `docker run` command for the build-only toolchain image from trying a registry pull, reports a port range it cannot read, shows a CPU limit with a half core as set, reads the owner of a container socket afresh at every connection, and says in the settings and the documentation what Image Pull Policy and Image Platform do for the build-only image. It also builds the toolchain image on the current digest of its Ubuntu base image and updates the build-time analyzers and the test packages. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built on the current digest of its Ubuntu base image.
- The build-time analyzers are updated: Meziantou.Analyzer from 3.0.342 to 3.0.344 and SonarAnalyzer.CSharp from 10.37 to 10.38. The test packages are updated: xunit.v3 from 4.0.3 to 4.0.4, xunit.runner.visualstudio from 4.0.1 to 4.0.2 and Microsoft.NET.Test.Sdk from 18.12.0 to 18.12.1. None of them ships with the extension.

### Fixed

- A run cancelled while the extension checks the container daemon ends as a cancellation. Previously, the cancelled check was read as an offline daemon: with Allow Native Fallback on, the tool was started on the host after the cancellation, and without it the run reported a connection error instead of the cancellation.
- The `docker run` command that **Copy Docker Run** copies puts `--pull=never` after `run` when the image is the build-only toolchain image `fentwums/oss-cad-suite`. Previously, it left the pull to the runtime, so on a machine where that image had not been built it tried a registry pull, which fails because the image is not published to any registry; now it ends with "No such image". The copied command for this image needs Docker 20.10 or later, or Podman. Commands for every other image are unchanged.
- A `-p` port range in Extra Container Labels with a part that is not a number, such as `80a-90:80-90`, is reported as "ignoring invalid port-range mapping" and publishes nothing. Previously, it was dropped without a message. Each number of a range is read as digits, with spaces or tabs around it allowed as before, so a quoted `"8000 - 8002:8000 - 8002"` publishes the same ports as before. A number with a plus sign, such as `+80-+90:80-90`, is now refused with the same message; previously, it was accepted.
- The Active Configuration panel of the dashboard shows the CPU Cores Limit as set, such as `0.5 cores` or `2.5 cores`. Previously, it showed whole cores and rounded a half to the even number, so 0.5 read `0 cores` and 2.5 read `2 cores`; the container always ran with the value as set.
- The owner of a candidate container socket is read afresh at every connection attempt. Previously, the first answer was kept until OneWare Studio was restarted, so a socket skipped for a foreign owner stayed skipped after it was replaced or handed to the user. A connection attempt cancelled during that check no longer records a failed check in the error log of the extension.

### Tests

- New tests cancel a run during the daemon check of a Unix and a TCP endpoint with Allow Native Fallback on, take port ranges with a letter, a sign or spaces around their numbers through the container parameters, check the copied command of the build-only image and of a registry image for a POSIX shell and for PowerShell, read the CPU summary for 0.5, 1.5, 2 and 2.5 cores under en-US and de-DE, and check that the owner lookup sees a file created after the first lookup and ends on a cancelled token.

### Documentation

- The Image Pull Policy and Image Platform settings carry a description, and the dashboard, the README, the configuration guide and the troubleshooting guide say that the build-only default image is never pulled and is built once with Build Local Image. The dashboard said that Image Platform applies when running containers; a run sends it with a pull only, and the command that **Copy Docker Run** builds before the first run of a session carries it as `--platform`, for every image.

## [1.2.4] - 2026-11-28

Quotes the Container Runtime Path for the shell of the host, so that a Windows path such as `C:\Program Files\Docker\Docker\resources\bin\docker.exe` is no longer refused and a path with a space no longer breaks the copied `docker run` command, reads that path and checks it afresh at every use, builds the toolchain image from OSS CAD Suite 2026-11-28 and on the current digest of its Ubuntu 26.04 base image, updates the build-time analyzers and the GitHub Actions of CI and the publish workflow, and completes the release flow of the contributing guide. OneWare Studio 1.0.45 or later is still required.

### Changed

- The toolchain image is built from the OSS CAD Suite release 2026-11-28, which Build Local Image offers as `Pinned 2026-11-28 (recommended)`, instead of 2026-11-14; the tarball is checked against the SHA-256 that GitHub reports for that release asset. The `oss-cad-suite-build` submodule points at the commit of that release, three commits after the one of 2026-11-14.
- The toolchain image is built on the current digest of its Ubuntu base image; the digest is a rebuild of Ubuntu 26.04, so the Ubuntu release of the image does not change.
- The build-time analyzers are updated: Meziantou.Analyzer from 3.0.339 to 3.0.342 and SonarAnalyzer.CSharp from 10.36 to 10.37. None of them ships with the extension, and the build still has no warnings.
- The GitHub Action `github/codeql-action` is updated from v4.39.3 to v4.39.5 in CI, with the CodeQL bundle 2.27.6, and `anchore/sbom-action` from v0.24.3 to v0.24.4 in the publish workflow.
- The extension is still built against OneWare.Essentials 1.0.45. Of the interfaces of OneWare Studio that the extension uses, 1.0.47 and 1.0.48 change only `ISettingsService`, which gains the member `SaveValues`; the extension calls that interface but does not implement it, and it builds without warnings against OneWare.Essentials 1.0.47.

### Fixed

- A Container Runtime Path with a backslash or parentheses, such as `C:\Program Files\Docker\Docker\resources\bin\docker.exe`, is accepted. Previously, such a path was refused as holding disallowed characters, as the new tests show for the paths of Docker Desktop and Podman on Windows. Judging by the code, and not tried in OneWare Studio, the refusal failed the dashboard's terminal commands and a run as well, since a run builds the command that **Copy Docker Run** copies before it creates the container. A path with any other character that a shell would interpret, such as `;`, `$` or a quote, is still refused.
- The dashboard's terminal commands, Build Local Image among them, quote the Container Runtime Path and every argument for the shell of the host, as **Copy Docker Run** does, and put the call operator `&` before a quoted path for PowerShell. Previously, a path with a space was put in double quotes, which the copied command then quoted once more, so the command began with a word that begins and ends with a quote; according to the rules of PowerShell, a quoted path at the start of a terminal command is a string, not a command. On Windows, where OneWare Studio opens Windows PowerShell 5.1 as its terminal, these commands follow from the code and were not run. The tests run the quoted form of a Build Local Image command through sh and through PowerShell 7 on macOS; the pull, image prune, run hello-world, info and system prune commands were not run.
- A changed Container Runtime Path applies to the next terminal command and the next copied command. Previously, the path read first stayed in use until OneWare Studio was restarted.
- The check of the Container Runtime Path setting looks at the file and the `PATH` each time. Previously, it kept its first verdict for every path it had checked, so a path stayed refused after the runtime was installed there, or accepted after it was removed, until OneWare Studio was restarted.

### Tests

- New tests take the paths of Docker Desktop and Podman on Windows and of Rancher Desktop on macOS through the setting into the copied command for a POSIX shell and for PowerShell, check that paths with characters that a shell would interpret are still refused, start a stand-in runtime in a folder whose name holds a space through sh and through PowerShell 7 with the words of a Build Local Image command (two tests that skip themselves on Windows), and check that a changed runtime path and a runtime installed or removed after the first check are seen.

### Documentation

- The configuration guide says how the Container Runtime Path is quoted for the shell of the host, that this quoting is checked by tests on macOS and not by a run on Windows, which paths it takes and that a changed path applies to the next command.
- The contributing guide adds the last step of a release, moving `dev` forward to the merge commit on `main`, and says that the release is published on that merge commit once its checks have passed; the docker README says that the Docker build workflow builds and scans the pinned tag for every push and pull request into `main` or `dev` that changes `docker/` or the workflow, and weekly.

## [1.2.3] - 2026-11-14

Builds the extension with the .NET SDK 10.0.404, the SDK of the security release .NET 10.0.15, builds the toolchain image from OSS CAD Suite 2026-11-14 and on the current digest of its Ubuntu 26.04 base image, updates the build-time analyzers, the test packages and the GitHub Actions of CI and the publish workflow, and lets the build and CodeQL jobs of CI start without waiting for the format job. How the extension runs a tool does not change. OneWare Studio 1.0.45 or later is still required.

### Changed

- The extension is built with the .NET SDK 10.0.404, the SDK of .NET 10.0.15, a security release of 2026-11-10, instead of 10.0.301; `global.json` still disables roll-forward, so a locked restore cannot drift. The SDK brings in `Microsoft.NET.ILLink.Tasks` 10.0.15 instead of 10.0.9, and the extension's lock file follows it.
- The toolchain image is built from the OSS CAD Suite release 2026-11-14, which Build Local Image offers as `Pinned 2026-11-14 (recommended)`, instead of 2026-11-08; the tarball is checked against the SHA-256 that GitHub reports for that release asset. The `oss-cad-suite-build` submodule does not move, since the upstream tags of both releases name the same commit.
- The toolchain image is built on the current digest of its Ubuntu base image, which Dependabot has moved twice since 1.2.2; each digest is a rebuild of Ubuntu 26.04, so the Ubuntu release of the image does not change.
- The build-time analyzers are updated: Meziantou.Analyzer from 3.0.303 to 3.0.339, Microsoft.CodeAnalysis.NetAnalyzers from 10.0.402 to 11.0.100, the analyzers released with .NET 11, and SonarAnalyzer.CSharp from 10.35 to 10.36. None of them ships with the extension, and the build still has no warnings.
- The test packages are updated: xunit.v3 from 4.0.2 to 4.0.3 and Microsoft.NET.Test.Sdk from 18.11.0 to 18.12.0.
- The GitHub Action `actions/setup-dotnet` is updated from v6.0.0 to v6.1.0 in CI and in the publish workflow, and `github/codeql-action` from v4.39.1 to v4.39.3.
- The build and test jobs and the CodeQL job of CI start together with the format job instead of after it; the format job still has to pass. Previously, every run waited for the format check before it built anything.

### Documentation

- The README states in a sentence of its own that an argument whose path leads through a symbolic link comes back as the container path it resolves to; previously, that case continued the sentence about how many levels the check climbs.

## [1.2.2] - 2026-11-09

Mounts the project, the folder with its `.fpgaproj` file, read-only at `/workspace` and starts a tool in its working directory there, which alone stays writable for a tool that may write, fails a run on a path outside the project instead of passing on a placeholder, keeps the top-level `.git` of that writable folder read-only, checks the size of a tool's arguments and environment in bytes instead of a fixed 2048 characters, runs the container as root of its user namespace when a Linux or macOS host uses a rootless runtime, so a tool that may write can write to its working directory, and builds the toolchain image from OSS CAD Suite 2026-11-08. Its manifest now lists the versions oldest first, so that OneWare Studio installs the newest release it supports when no version is named. OneWare Studio 1.0.45 or later is still required.

### Changed

- A run whose working directory lies below the project root, the nearest folder above it that holds a `.fpgaproj` file, mounts that project root read-only at `/workspace` and starts the tool in its working directory there, such as `/workspace/build/netlist`; for a tool that may write, the working directory is bound a second time, writable, at that place, so a tool reads the whole project and writes only where 1.2.1 let it write. An absolute path inside the project maps to its place below `/workspace`, and a relative path stays relative to the working directory, so a tool started in a build folder reaches the sources in a folder beside it. The working directory alone is mounted at `/workspace`, writable for a tool that may write and read-only for every other tool, as before, when it holds the project file itself, when no project file lies in it or a folder above it, and when the folder with the project file is a file system root, or is or contains the user's home folder, a shared temporary folder or a folder the bind check blocks, as `/usr` contains `/usr/bin`. When the working directory lies below the project root, `/workspace` names the project root and no longer the working directory, so a script or argument that wrote to `/workspace` for its working directory must use a relative path or the working directory's place in the container instead. At the log level Info the run log names the project root when it mounts one above the working directory, and says that it is mounted read-only and, for a tool that may write, that the working directory alone is mounted writable. The `.env` file is still read from the tool's working directory and not from the project root, and the command that **Copy Docker Run** copies after a run shows the new binds and working directory. Previously, a run mounted only the working directory, so a tool started below the project root could not reach a file elsewhere in the project.
- For a tool that may write, the top-level `.git` of its working directory, a folder or the `.git` file of a git worktree or submodule, is bound a second time, read-only, at its place in the container, such as `/workspace/.git` or `/workspace/build/netlist/.git`, so the tool cannot write `.git/config` or a hook there and have the next git command on the host run what it wrote; the copied command shows this bind. A `.git` that is a symbolic link, or another reparse point such as a junction on Windows, is not bound, since a bind would put the place it leads to into the container. The `.git` of the read-only project root gets no bind: the tool cannot write it, and a symbolic link there is followed inside the container and reaches nothing of the host. Only that one path is bound: as before, a tool that may write can change anything else in its working directory, including a `.git` there that is a symbolic link or that the tool creates where there was none, and the metadata folder that a `.git` file names and the metadata of a repository nested deeper stay writable when they lie in the working directory. Previously, the `.git` of the working directory was as writable as the rest of it.
- After the bind check has rewritten every bind source with its symbolic links resolved, a run fails when a bind no longer names exactly the folder it was made for: the project root at `/workspace`, read-only when the working directory lies below it, the working directory at its place in the container, or the `.git` of the working directory, read-only. The error says that the project changed while the run was prepared, as when another run that may write in the same project replaced a folder or a `.git` with a symbolic link meanwhile, even one to another place inside the project. The check runs when the run is built and once more after the image is made available, right before the container is created; a short window between that last check and the mount by the engine remains.
- The toolchain image is built from the OSS CAD Suite release 2026-11-08, which Build Local Image offers as `Pinned 2026-11-08 (recommended)`, instead of 2026-07-15; the tarball is checked against the SHA-256 that GitHub reports for that release asset, and the `oss-cad-suite-build` submodule points at the commit of that release. The pin moves to the newest release of OSS CAD Suite with every release of the extension.
- The Docker build workflow tags the toolchain image with the release that `ARG RELEASE_TAG` in the Dockerfile pins, and fails when it finds no dated release there. Previously, the workflow carried the release date in the tag itself, so every move of the pin needed an edit there as well.
- The publish workflow fails before it builds anything unless it runs for a published release or from a tag, and unless that tag has the form `MAJOR.MINOR.PATCH` without a prefix, as every release tag of the repository has. Previously, a manual run from a branch named the release bundle after the branch, and the release step created a release and a tag of that name from the default branch while the assets came from the branch the run was started on. A manual run from an existing release tag still publishes that release again.
- The .NET and the Docker build workflows let a newer run cancel a running one only on pull requests; on `main` and `dev`, and for scheduled and manual runs, a running check finishes. Previously, two merges in quick succession cancelled the checks of the first merge commit, and the weekly container scan, which shares its group with the pushes to the default branch, could be cancelled the same way.
- Dependabot checks the NuGet packages, the GitHub Actions and the Ubuntu base image of the toolchain image daily instead of weekly on Monday, and excludes every dependency from the cooldown of three days that it otherwise applies, so a new version can be proposed on the first daily run after its release; the cooldown does not apply to security updates.
- The GitHub Action `github/codeql-action` is updated from v4.39.0 to v4.39.1.

### Fixed

- A path argument that the container cannot reach, because it lies outside the mounted folder, leads out of it through a symbolic link or cannot be resolved, fails the run before the image is pulled, with one error that names every such path and the mounted folder. Previously, such a path was silently replaced by `/workspace/invalid_escaped_path`, and the tool read from or wrote to that placeholder instead. Which arguments count as paths does not change: a path that stands on its own, the value after `=` of an option such as `--input=<path>` or `-DFOO=<path>`, a path attached to `-P`, a path attached to `-o` that is rooted or starts with `~/` or `~\`, and a path in an argument that a space, a comma or a semicolon splits, such as the script after `-p`. A path on its own or after `=` counts only when it holds a `/` or `\`, is rooted, starts with `~/` or `~\` or is the value after `--workdir=`, so a value such as `x.json` or a bare `..` reaches the tool unchecked. Any other path attached directly to an option, such as `-obuild/out.json`, `-I/abs/include` or `+incdir+/abs/include`, is not mapped; when it holds a `/` or `\`, the whole argument is checked as a path in the working directory, its option letters read as its first folder, so it fails the run only when that path leaves the mounted folder, and a `..` right after the option letters leaves only the folder they form. A value that holds `://`, such as a URL, is not checked unless it is rooted or starts with `~/` or `~\` and stands on its own, after `=` or attached to `-P` or `-o`. The value of the GHDL option `--work` or `-work`, and for `ghdl` with one of `-m`, `-e`, `-r`, `--synth`, `--elab` or `--run` an argument that ends in `.vhd` or `.vhdl`, are rewritten into a library or unit name instead of being checked.
- A run whose project root or working directory has a colon in its path, as given or with its symbolic links resolved, fails at once, before the image is pulled, since a bind is written as `source:target:mode` and cannot carry a colon in a path. On Windows the colon of the drive letter, such as `C:`, passes, even after a device prefix such as `\\?\`; on Linux and macOS every colon counts. The error names the folder, and the place it resolves to when that differs, and says to rename the folder or move it to a path without a colon. Previously, the colon split the bind, and the run failed later with a message that did not name the cause.
- A run creates the missing folders of the paths in its arguments only after the checks of its arguments, its environment and its binds have passed. Previously, it created them while it read the arguments, so a run that a later check rejected left empty folders in the project. Such a folder is created only in the tool's working directory, the one folder a tool that may write can write to, as before, and now also for a path that OneWare already mapped into the container, such as `-o /workspace/build/netlist/synth/top.json` for a tool that starts in `/workspace/build/netlist`; previously, the folder of such a path was never created, so a tool that does not create the folder itself could not write its output there.
- A run checks the arguments of the container and its environment in bytes instead of a fixed 2048 characters: 131072 bytes for one argument or environment string, the limit that `execve` sets in the container, and 1 MiB for all of them together, half of what Linux allows at the default stack limit, counted in UTF-8 with the terminating NUL of each string, after path mapping. A run over a limit fails before the container is created, with an error that names the limit and the length it found; for an argument or the total it suggests passing a long script as a file, for yosys with `-s <file>`, and an environment string is named by its key alone. Previously, a run failed for any argument longer than 2048 characters, a limit that neither Docker nor Linux sets, so the yosys script of a larger design could not run in a container.
- On a Linux or macOS host with a rootless runtime, such as rootless Docker or rootless Podman, the container runs as root (`--user 0:0`) inside the runtime's user namespace, which maps root to the host user who runs the runtime, so a tool that may write can write to its working directory in the container and the files it writes belong to that user; that root holds no capabilities, since every container drops them all. On those hosts the template that **Copy Docker Run** copies before the first run sets the same user once a connection check has found a rootless runtime. On a Windows host `--user` is still left out, so the image's default user applies. Previously, a run on a rootless runtime left out `--user`, so the image's default user applied, `oneware` in the toolchain image, and with that image a tool could not write to a project folder that only its owner may write.
- `oneware-extension.json` lists the versions oldest first, so that an install or update that names no version, such as a quick install, a configuration profile without a version or the command line of OneWare Studio 1.0.47, picks the newest release that the Studio supports. Previously, the list ran newest first, and since OneWare Studio takes the last entry that it supports, such an install would pick the oldest release, 1.0.0, and an update from the command line, run when a newer release was available, would replace the installed release with it.

### Tests

- New tests check the container arguments against the `execve` limits: a script of 4000 characters, an argument at and just over the byte limit, a multibyte argument under the limit in characters but over it in bytes, an oversize environment string, and totals over the limit from the arguments alone and with the environment.
- New tests cover the project mount: a working directory below the project root, a relative path into a sibling folder, a run without a project file, a project file in and above the home and temporary folders and above a blocked folder, the read-only project root with only the working directory writable for a tool that may write, paths outside the project and through a symbolic link that leads out, the path forms that are checked and the ones passed on unchecked, a quoted list of paths in one placeholder, a run that fails before its image is looked up, a project on the host inside a folder named `/workspace`, the read-only `.git` bind of the writable folder and `.git` links that lead inside the project, outside it, to a missing target or in a loop, none of which is bound, binds that no longer name the folder they were made for, including when the working directory is replaced with a link while the image is made available, after which no container is created, the `.env` file, the output folders of a rejected and of a prepared run inside and outside the working directory, the copied command, the Info line, and the case of paths on Windows, macOS and Linux. The path containment tests expect a failed run where they expected the placeholder.
- New tests check that a project folder or working directory whose path contains a colon fails the run, with and without a project file, including when the working directory is reached through a symbolic link to such a folder, and that the check lets the colon of a drive letter pass on Windows only, even after a device prefix such as `\\?\`, and refuses every colon on Linux and macOS.
- New tests check the container user on rootful and rootless runtimes, how a rootless runtime is recognized from the security options the daemon reports, and the user that the copied template sets for each.
- A new test fails when the versions in `oneware-extension.json` do not ascend by SemVer precedence, and a second one pins that comparison to the examples of the SemVer 2.0.0 specification.

### Documentation

- The README and the configuration, getting-started and limitations guides say that a run mounts the project read-only, with only the tool's working directory writable for a tool that may write, that a path argument that the extension recognizes as a path fails the run when it lies outside the mounted folder, that a path on its own or after `=` counts only when it holds a `/` or `\`, is rooted, starts with `~/` or `~\` or follows `--workdir=`, so that a bare `..` reaches the tool unchecked, that a value that holds `://`, such as a URL, can reach the tool unchecked, and that a path attached directly to an option without `=`, other than the forms after `-P` and `-o` that are recognized, is checked only when it holds a `/` or `\` and only as a whole, its option letters read as its first folder; all but the limitations guide say where the tool starts. The README and the configuration guide also give the full rule, with the GHDL library and unit names that are rewritten instead of checked and the `~` that the extension does not expand, and say which paths pass through unchanged, what `/workspace` names when the working directory lies below the project root, what the read-only `.git` bind covers and what it leaves writable, that a run fails when a bind no longer names exactly the folder it was made for while a short window before the engine mounts the binds remains, and that the folders of output paths are created only in the working directory; the configuration guide adds that the `.env` file is read from the tool's working directory and how a path below `/workspace` is read, so that a project on the host inside a folder named `/workspace` works only for its own paths. The limitations guide adds that a folder with a colon in its path cannot be mounted, and why.
- The limitations guide states the limits on the size of the arguments and the environment, why the check of their total is not exact, and that a long yosys script can be passed as a file.
- The security policy lists 1.2.x as the supported line and the earlier lines as not supported, where it listed 1.0.x before; it says that fixes, security fixes included, ship in the next patch release of the current minor line without backports, and that Verified means the release archive carries SLSA build provenance, which `gh attestation verify` checks.
- The contributing guide describes how a release reaches `main`: a `release/x.y.z` branch from `dev` with one `chore(release): x.y.z` commit, which adds the new version at the end of the version list in `oneware-extension.json`, merged into `dev` by pull request; a pull request from `dev` to `main` titled `Release x.y.z`, merged with a merge commit; and the GitHub release whose publication runs the publish workflow. It also says that the OneWare.Essentials floor in `Directory.Packages.props` is checked at every release and stays unless the release needs a newer API, and that the `minStudioVersion` of the new entry follows it.
- The README, the index, `Extension.md` and the security policy say that a container on a rootless runtime runs as root, which the runtime maps to the host user who started it; the README, `Extension.md` and the security policy add that it holds no capabilities, and the security policy now also names the image's default user on Windows hosts.

## [1.2.1] - 2026-10-23

Makes **Copy Docker Run** start the container the run started, quoted for the shell of the host,
builds against OneWare.Essentials 1.0.45, and corrects the guides where the code contradicts them.
OneWare Studio 1.0.45 or later is now required.

### Changed

- The extension is built against OneWare.Essentials 1.0.45 instead of 1.0.40, so OneWare Studio 1.0.45 or later is required; the manifest entry of 1.2.1 carries minStudioVersion 1.0.45.0, and older hosts are not offered it. The transitive dependencies of Essentials move with it, and MediatR and Microsoft.IdentityModel leave the graph.
- The build-time analyzers Meziantou.Analyzer (3.0.294 to 3.0.303) and Microsoft.CodeAnalysis.NetAnalyzers (10.0.401 to 10.0.402), the test packages xunit.v3 (4.0.1 to 4.0.2), xunit.runner.visualstudio (4.0.0 to 4.0.1) and Microsoft.NET.Test.Sdk (18.10.1 to 18.11.0), and the GitHub Action `github/codeql-action` (v4.38.2 to v4.39.0) are updated.
- The description of Extra Container Labels, in the settings and in the dashboard's settings dialog, says that `-p host:container` publishes a port, on `127.0.0.1` unless the mapping names an address.

### Fixed

- The command that **Copy Docker Run** copies quotes every word for the shell of the host: a POSIX shell (sh, bash, zsh) on macOS and Linux, PowerShell 7.3 or later on Windows. Previously, an argument was put in double quotes, where the shell still expanded `$HOME_FILE.v` to `.v` and ran a command in backticks, and a bind had its backslashes turned into slashes and broke on a quote. In PowerShell, the one word that no quoting passes on, `--%`, is passed as `@('--%')`.
- The copied command carries what the run sets: `--cap-drop ALL`, `--security-opt no-new-privileges:true`, `--pids-limit 4096`, the published ports as `-p`, the exposed ports as `--expose`, and the labels, except the extension's own label, so the cleanup at the next start does not remove a container started from the copy. The template copied before the first run of a session reads Extra Container Labels as a run does, so `-p 8080:80` publishes the port instead of becoming `--label -p --label 8080:80`.

### Tests

- New tests quote words that a shell would change, among them `$HOME_FILE.v`, a backtick, quotes, spaces, an empty argument and non-ASCII text, for both shells, and read them back through sh, bash, zsh and pwsh where these are installed; they build a run and check that its copied command carries the hardening flags, the ports and the labels without the extension's own, and that the logged command leads back to the exact one.

### Documentation

- The architecture guide names every class of `Services/Docker`, and its lifecycle follows the order of a run.
- The limitations guide says that a run mounts the project at `/workspace` and maps its path arguments there, that the toolchain image is built locally and not published to any registry, and that the two deferred refactors were made in 1.0.13 and 1.0.14; it adds that the measurements and the evaluation hold for the extension as the thesis studied it, at commit `5fa2f5f`.
- The telemetry guide says what the copied command holds and for which shell; its entry format shows the current `docker_run`, adds `error_msg`, and says that `oom` is written only when true and `peak_mem` and `max_cpu` are left out when unknown.
- The configuration guide names Show Timestamps in Logs and the size cap that also limits `Unlimited` retention; the README no longer calls the mount check an allow list or the registry client HTTPS-only and no longer promises the same working directory; `docker/` says that the image is built for `linux/amd64` on any host and which 26 images `pull_all_images.sh` pulls; `Extension.md` and the index name Windows hosts among the runs without `--user`.

## [1.2.0] - 2026-10-10

Removes the Allow Privileged Containers setting, since no container ever started privileged, decides
by the tool's names whether a run may write to the project and lets `docker.workspace` set that
access, binds a project on a removable drive under `/run/media` on Linux, checks image references
against Docker's grammar, and publishes exactly the ports a port range names. OneWare Studio 1.0.40
or later is still required.

### Added

- `docker.workspace` sets a tool's access to the project, `rw` or `ro` in upper or lower case, in the same places as `docker.image`: for a single run with `WithStrategyConfiguration("docker.workspace", ...)`, or for a tool in the strategy configuration its plugin declares in its `ToolContext`, with OneWare Studio's stored override on top. The value of the call comes first, and any other value fails the run with a message that names its source.

### Changed

- Whether a run mounts the project writable is decided by two names, the file name of the tool's executable and the tool's name in OneWare Studio, both in lower case and without `.exe`; when one names a read-only tool and the other a writing one, read-only wins. The programmers and `gtkwave` stay read-only. Every tool whose name starts with `yosys`, `nextpnr-`, `sby`, `mcy`, `ghdl`, `iverilog` or `verilator` or ends in `pack` gets the project writable, and so do the tools that can write through a flag or a file argument of their own, such as `icepll` with `-f`; any other tool gets it writable only with an output flag the extension recognizes, as before. Previously, the extension searched the whole path of the executable for parts of tool names, so every tool of a toolchain that OneWare Studio installed, except the programmers and `gtkwave`, got the project writable, since that path runs through a folder named `Packages`, and so did every tool under a home folder such as `/home/jpackard`. The configuration guide lists every name.

### Removed

- The setting Allow Privileged Containers, with its field in the dashboard's settings dialog and its row in Active Configuration. No container ever started privileged: when off, as it is by default, the setting failed every run whose tool arguments or Extra Container Labels contained the text `--privileged`, even a run on a file named `x--privileged.v`, and when on, it lifted that check and nothing else. Every container keeps its hardening; OneWare Studio keeps the old key in a saved settings file, and nothing reads it.

### Fixed

- On Linux, a project on a removable drive under `/run/media/`, where udisks2 mounts it, may be bound; the check compares the canonical path, so no symlink or `..` leads out. Previously, the check of bind mounts blocked `/var/run` and with it its target `/run`, and so every path under `/run/media/`. `/run` itself stays blocked by name, with its sockets, among them the Docker socket and `/run/user/<uid>/docker.sock` of rootless Docker.
- Image references are checked against the grammar of `distribution/reference`: upper case only in the registry host, path components of lower-case letters and digits joined by a dot, an underscore, two underscores or dashes, a tag of at most 128 characters that starts with a letter, a digit or an underscore, a repository path of at most 255 characters, counted as the daemon normalizes the name, and a digest in lower-case hex. Previously, the check ignored case and took any run of letters, digits, dots, dashes and underscores, so such a reference passed the settings and failed only when the run pulled it. Three limits stay stricter than Docker's: no IPv6 host in brackets, a port of at most five digits, and only a sha256 digest.
- A port range given with `-p` in the Extra Container Labels publishes at most 1024 ports, counted as the difference of its ends plus one; previously, a range capped at 1024 published 1025. A mapping whose host and container ranges differ in length is ignored, with a warning in the run log at the log level Verbose, like a range whose ends lie outside the port numbers; previously, both ranges were silently cut to the shorter one.

### Tests

- New tests run a tool with `--privileged` in its argument against a stand-in daemon, check Active Configuration for a privileged mode, decide the workspace access by both names and by `docker.workspace`, bind paths under `/run` on every Unix system, check image references against the grammar and its length rule, and count the ports of a range.

### Documentation

- The configuration guide describes the workspace access in a section of its own and no longer lists Allow Privileged Containers; the security policy, the README and the limitations guide drop the setting, and the index and the getting-started guide count 18 settings.
- The README names `/run` among the blocked mounts and says that on Linux a project on a removable drive under `/run/media/` may be bound.

## [1.1.6] - 2026-10-09

Tells a Windows named pipe that nobody serves from an untrusted one and says to start the runtime,
builds the connection to the daemon anew when startup left it without a working connection, keeps
the container on the named pipe when Auto-Remove Containers is off, finds the Linux sockets of
Docker Desktop and rootless Docker, and reads an IPv6 loopback daemon address as this machine.
OneWare Studio 1.0.40 or later is still required.

### Fixed

- On Windows, with Bypass Named Pipe Security Check off, a Docker named pipe that nobody serves, as when Docker Desktop is not running, stops the connection with a message to start Docker Desktop, or the runtime that should serve the pipe. Previously, the check failed such a pipe like one that an untrusted process serves, and the message reported an insecure named pipe and pointed to the bypass. An untrusted server keeps that message, now the same at startup and before a run, and a cancellation by the caller no longer reads as an untrusted server; which servers the check trusts is unchanged.
- With Bypass Named Pipe Security Check on, as it is by default, a run whose connection attempt to a named pipe that nobody serves gives up adds a hint to start Docker Desktop, or the runtime that should serve the pipe. Previously, it said no more than `TimeoutException: The operation has timed out.`
- Before a run, a ping and a refresh of the dashboard, the extension builds its connection to the daemon anew when it has none or no daemon answered its version request at startup; it takes the new connection where there was none, or when a daemon answered it. Previously, the connection from startup stayed for the whole session: without one, as on Windows with the named pipe check on and Docker Desktop not yet running, every run failed until OneWare Studio was restarted, and with the fallback API version and the socket path the probe had guessed, a daemon started later at another path, or one older than that version, was never reached. A ping without a connection, or one that runs out of its time while the connection is built anew, now reads as no daemon, so the startup check keeps trying.
- When no API version comes back from the daemon, the client falls back to 1.44 in both cases, no answer and an answer without a version; previously, for no answer it used 1.45, which a daemon of API 1.44 rejects as too new.
- On the Windows named pipe, a run keeps its container at the end when Auto-Remove Containers is off, as on a socket. Previously, it removed the container at the end in every case: on the pipe the run streams its output through the logs endpoint, so Auto-Remove is off at the daemon and the run removes the container itself.
- On Linux, without a socket set, the probe also tries `~/.docker/desktop/docker.sock` of Docker Desktop for Linux and `/run/user/<uid>/docker.sock` of rootless Docker, after the system-wide socket and before the other runtimes, with the same owner check and liveness probe as every other candidate. Previously, both needed `DOCKER_HOST` or the Custom Daemon Socket setting, which bypass the probe and its check of the socket's owner.
- A loopback daemon address such as `http://[::1]:2375` on IPv6 counts as this machine: plain HTTP to it stays HTTP, and it draws no warning about a remote daemon. Previously, the IPv6 loopback did not match, since `Uri.Host` keeps its brackets, so HTTP to it was raised to HTTPS, the TLS handshake with the daemon failed, and the extension stayed offline.

### Tests

- New tests cover the three results of the named-pipe check and their messages, the hint after a connection attempt that gives up, with a run of a tool against a pipe that nobody serves, the fallback API version, a connection built anew before a run and before a ping against a stand-in daemon that starts later, the decision to remove a container at the end of a run, the Linux socket candidates and the loopback check.

### Documentation

- The troubleshooting section of the telemetry guide names how a run on Windows without Docker Desktop fails, with the named pipe check on and with the bypass.
- The getting-started guide says that a daemon started only after OneWare Studio is reached by the next run or refresh of the dashboard, without a restart.
- The README names the Linux sockets of Docker Desktop and rootless Docker in its table of supported runtimes.

## [1.1.5] - 2026-10-08

Gives up after 100 ms on a Windows named pipe that nobody serves, accepts Docker's own four-slash
address of that pipe, removes at startup only the stopped containers it created itself, stops reading
a registry or GitHub answer at its size cap, attaches the SBOM to a release once, and corrects several
statements of the documentation. OneWare Studio 1.0.40 or later is still required.

### Fixed

- On Windows, connecting to the Docker named pipe gives up after 100 ms, the default of Docker.DotNet, whose pipe opener the extension replaces with its own. Previously, the extension's opener waited without a limit, so a request to a pipe that nobody serves, as when Docker Desktop is not running, waited until it timed out, after 100 s by default. The API version negotiation now treats that timeout like a refused connection, as a daemon that does not answer, and no longer records it as an error.
- `npipe:////./pipe/docker_engine`, Docker's own default address of the Windows pipe, with four slashes, is accepted in `DOCKER_HOST` and in the Custom Daemon Socket setting. Previously, Docker.DotNet rejected the four slashes, so the Docker client was not created and the extension had no connection.
- At startup the extension removes only the stopped containers it created itself, and only with Auto-Remove Containers on. Every container it creates now carries the label `io.github.fentwums.container-extension=true`, set after the Extra Container Labels so that none of them can change it, and the startup sweep takes only containers with that label whose name starts with the Container Name Prefix. Previously, it force-removed every exited, dead or created container whose name started with the prefix, even with Auto-Remove Containers off and even when another tool had created it. Containers of earlier versions carry no label and are left alone.
- The registry and GitHub clients stop reading an answer at their cap of 8 MiB. Previously, the whole answer was read into memory, decompressed, before the cap was checked, so a small compressed answer that decompresses to a huge size was held in memory in full before it was refused.

### Changed

- The publish workflow attaches the SBOM to a release once, as `sbom.spdx.json`. Previously, the SBOM action attached it a second time under its artifact name, as on 1.1.2 and 1.1.3; for 1.1.4 that second attachment failed and stopped the workflow before the release step, so the release assets came from a run started by hand.

### Tests

- New tests cover the connect limit of the named-pipe opener and how its timeout is read, the four-slash pipe address, the startup sweep with its Auto-Remove check and its label filter, the label on every created container whatever the Extra Container Labels say, and the capped read; a Docker test checks that the sweep removes the extension's container and leaves one without the label.

### Documentation

- The configuration guide and the getting-started guide place the settings of each tool, its execution strategy and its container image, under Binary Management > Execution Strategy; the configuration guide put them under Container Engine.
- The configuration guide says what Container Runtime Path does: empty, it means `docker` from the `PATH`, and only the dashboard's terminal commands and the copied `docker run` commands use it, while runs reach the daemon through its socket or pipe. Previously, it said the path was detected automatically.
- The README says that on Windows hosts, as on rootless runtimes, `--user` is left out and the image's default user applies, and that the paths a tool is given are mapped into the container, instead of promising an unmodified tool.
- The configuration and limitations guides say that Image Platform applies to pulls only; the limitations guide adds that the commands reconstructed from a run carry no `--platform`, and the example command in the telemetry guide no longer shows one.
- The configuration and telemetry guides describe the startup sweep and the label, and the commands for finding the extension's containers by hand filter by the label.

## [1.1.4] - 2026-10-08

Never pulls the locally built toolchain image from a registry, builds the pinned toolchain image under
the default image's name and asks for it before the first containerized run, mounts the project
writable for SymbiYosys, keeps the labels of the README's execution model diagram whole at every zoom,
and corrects several statements of the documentation. OneWare Studio 1.0.40 or later is still required.

### Fixed

- The toolchain image `fentwums/oss-cad-suite`, which is built locally and not published to any registry, is never pulled, whatever the pull policy. Previously, a run whose copy was missing, and the pre-pull at every start, asked Docker Hub for it and failed, and under the pull policy `always` a run asked for it even when a locally built copy was there. A run whose copy is missing now fails with the hint to build it with Build Local Image.
- Build Local Image builds the pinned version as `fentwums/oss-cad-suite:latest`, the image the Default Toolchain Image names out of the box, so Build alone lets a fresh host run its tools. Previously, it built `fentwums/oss-cad-suite:local`, and the first run kept failing with the hint to build the image until Build & Set Default was used. A dated release is still built as `fentwums/oss-cad-suite:local`.
- SymbiYosys gets the project mounted writable, so `sby` can create its work directory. Previously, the mount was read-only unless the path to `sby` happened to match the name of another tool, and `sby -f Blink.sby` failed with "Read-only file system".

### Changed

- The toolchain image is built on a new digest of the Ubuntu base image, and Dependabot applies its default labels to its pull requests.

### Tests

- New tests cover the pull decision for the build-only image, a run whose build-only image is missing and the pre-pull of one, and the writable mount for `sby`; the SymbiYosys Docker tests call `sby` by its own name.

### Documentation

- The README's diagram of the execution model breaks its labels itself, so GitHub no longer cuts them off in Safari at page zooms such as 85% and 115%, and it names all six sources of the image in their order.
- The package description, the README and the getting-started guide ask to build the toolchain image once before the first containerized run, and the guide no longer says that the extension pulls it.
- The configuration and telemetry guides say which runs the telemetry records at each log level, what Allow Privileged Containers does, and that `ONEWARE_DOCKER_IMAGE` takes effect in the environment of OneWare Studio rather than in a `.env` file. The package description says that the native fallback is opt-in and how containers are cleaned up.

## [1.1.3] - 2026-10-07

Creates the per-tool image setting of a tool registered after startup as soon as the tool registers,
keeps the per-tool image fields below the strategy choices in the settings, cites the published
thesis, and asks for a restart after an install only on OneWare Studio before 1.0.43. OneWare Studio
1.0.40 or later is still required.

### Fixed

- A tool registered after startup, by a plugin initialized later or installed at runtime through the package manager, gets its per-tool image setting as soon as it registers. Previously, a check every five seconds created it up to five seconds late, and missed a tool that took the place of a removed one within those five seconds until the next change or a restart. The extension now listens to the change notifications of OneWare Studio's tool collection; the check is gone, and with it the warning shown when it failed.
- In Extras > Settings > Binary Management > Execution Strategy, the per-tool image fields stay below all strategy choices. Previously, a tool registered after startup added its strategy choice and its image field at the bottom, below the other image fields, and mixed the two lists.

### Changed

- The build-time analyzer Meziantou.Analyzer is updated from 3.0.290 to 3.0.294, and the GitHub Actions `github/codeql-action` and `anchore/sbom-action` to v4.38.2 and v0.24.3.

### Tests

- New tests cover the registration notifications: a tool registered later, one that takes the place of a removed one, moving, removing and clearing tools, and the end of the subscription; and that each missing per-tool image setting is registered once and sorts after the strategy choices.

### Documentation

- The README, the documentation index and the package description give the year the Master's thesis was published and its DOI, and `CITATION.cff` lists the thesis under references with DOI, URN, publication date and license, while the citation file still asks to cite the software. The links to the author's website are gone, and the affiliation names Technische Hochschule Köln, as the thesis reference does.
- The contributing guide keeps the plugin assembly AOT-compatible and names the one reflection it needs, on Docker.DotNet's private stream opener in `DaemonEndpointValidator`, instead of asking for an assembly free of reflection.
- The README, the package description and the getting-started guide ask for the restart after an install only on OneWare Studio before 1.0.43, which shows the Container Dashboard's tab and menu entry right after the install.

## [1.1.2] - 2026-10-05

Treats the container runtime as unavailable, instead of failing every run, when the startup fails
after the Docker connection is made, and corrects a warning about tools registered after startup.
OneWare Studio 1.0.40 or later is still required.

### Fixed

- If arming the cleanup of containers on exit fails after the daemon connection is made, for example because registering the Ctrl-C handler throws, the extension treats the runtime as unavailable, as when no daemon can be reached, so the native fallback can engage and a message names the problem. Previously, every later run failed with that exception.
- When the background check for tools registered after startup stops, its warning no longer says that such tools will not run in containers until OneWare Studio is restarted. They can; only their per-tool image setting is missing until then.

### Tests

- A new test makes arming the container cleanup fail and expects no exception and the runtime unavailable.
- The summary of the endpoint validator tests no longer names suites that do not exist as covering the trust checks on a daemon's named pipe and socket.

## [1.1.1] - 2026-10-05

Fixes the Container Dashboard multiplying in a saved layout when its menu entry was used, and makes
a tool's messages under the Docker strategy name files the way the caller passed them instead of by
their path inside the container. OneWare Studio 1.0.40 or later is still required.

### Fixed

- The Container Dashboard is restored from a saved layout as the instance the extension registers, so View > Tool Windows > Container Dashboard no longer adds a second dashboard beside a restored one. A layout that already holds several dashboards fails to load once, and OneWare Studio falls back to its default layout, which holds one.
- A relative path that stays inside the working directory reaches the tool as passed instead of as an absolute path under `/workspace`, so a tool message names a file as under the native strategy, `Warn_tb.v:6:` rather than `/workspace/Warn_tb.v:6:`. Absolute paths keep their mapping under `/workspace`.

### Tests

- The end-to-end tests show the output of a run when an assertion on it fails, and two of them check the runs that prepare their last one.
- The symlink mapping test can fail: it catches only a failure to create the link, reports itself as skipped in that case, and expects the container path of the link's target.
- New tests cover restoring the dashboard from a saved layout and the mapping of relative paths, including a Docker test in which a tool warning names its source as passed.

### Documentation

- The README, the getting-started guide and the package description ask for one restart of OneWare Studio after an install through the package manager, so that the dashboard's tab and menu entry appear. They name the package manager as OneWare Studio shows it, Extras > Extensions, and the guide gives the manifest link to add under Custom Package Sources when the search finds nothing.

## [1.1.0] - 2026-10-02

Adapts the extension to the tool-execution strategy interface that OneWare Studio introduced in 1.0.40,
lets a plugin choose its tool's container image through the strategy configuration, and makes a Docker
run report to OneWare Studio the way the native strategy does. OneWare Studio 1.0.40 or later is
required. Releases up to 1.0.14 implement the earlier interface and fail to load on 1.0.40 or later,
although the package manager still lists them there; on such a host, install 1.1.0.

### Added

- A plugin can set the container image of its tool with the `docker.image` strategy configuration key, and a caller can override it for a single run. A run's image is resolved in this order: the `ONEWARE_DOCKER_IMAGE` environment variable, the per-call `docker.image`, the tool's per-tool image setting, the plugin's `docker.image`, the Default Toolchain Image, and the fallback image. An invalid per-call or plugin value fails the run and names its source, and the run log states the resolved image and where it came from.
- Each foreground run shows a status entry with its elapsed time and a cancel action, and writes its command line and its exit code or cancellation to the output window, as the native strategy does.

### Changed

- The Docker strategy implements the tool-execution strategy interface of OneWare.Essentials 1.0.40, including background runs (`StartProcess`, `StopProcess`, `IsProcessRunning`), and registers once for all tools, including tools registered later, instead of adding itself to each tool's strategy selector.
- The OneWare.Essentials pin is advanced from 1.0.22 to 1.0.40, the first version with these interface members, and the Avalonia pins from 11.3.17 to 11.3.22, the floor that version sets. The manifest entry of this release carries `minStudioVersion` 1.0.40.0, so older hosts neither select it for installation nor offer it as an update, and refuse it as incompatible when it is chosen by hand.
- The placeholder of each per-tool image field names what an empty field means: the plugin's `docker.image` if it sets one, otherwise the Default Toolchain Image.
- The build-time analyzers are updated: SonarAnalyzer.CSharp from 10.29 to 10.35, Meziantou.Analyzer from 3.0.122 to 3.0.290 and Microsoft.CodeAnalysis.NetAnalyzers from 10.0.301 to 10.0.401, and the code follows their new findings: explicit cancellation tokens in the execution core, explicit cancellation opt-outs in the dashboard views, and no null-forgiving operators where the compiler already proves a value non-null.
- The GitHub Actions of CI and the release workflow are updated to their current releases, and the `oss-cad-suite` Dockerfile moves to the current `ubuntu` base image digest.

### Removed

- The built-in per-tool images. They never took effect in OneWare Studio, where the Default Toolchain Image is always set, but showed in every per-tool image field as a suggestion.

### Fixed

- Without output or error handlers, a foreground run's output and errors now reach the output window instead of being dropped. Error output without an error handler fails the run, and so does a handler that rejects a line, as with the native strategy. A cancelled run is reported once.
- `vvp` gets the project mounted writable, so an Icarus Verilog simulation can write its waveform dump.
- A cancellation during the Docker socket check, before the container starts, is reported as a cancellation instead of a connection failure, and a timeout is reported only when the timeout fired.
- A refused image pull no longer suggests a Docker socket permission problem, and a run whose locally built toolchain image is missing points to Build Local Image.
- The extension icon renders in the OneWare package manager: its shadow is drawn with SVG 1.1 filter steps, which the package manager's SVG renderer supports, and the package description no longer embeds the icon, which it cannot display.

### Tests

- xunit.v3 is updated from 3.2.2 to 4.0.1, xunit.runner.visualstudio from 3.1.5 to 4.0.0, and Microsoft.NET.Test.Sdk from 18.7.0 to 18.10.1.
- New tests cover where a run's image comes from, background runs, the failure hints, and how a run reports its output, status and cancellation, including a cancellation before the container starts. Tests that passed a relative working directory, which the Docker strategy rejects before any container starts, now pass an absolute one; the weak-process property test checks the container's output, so it fails again if it stops reaching Docker.
- The Docker tests call `vvp` by its own name, as OneWare Studio does, and the test for a missing simulation file runs `vvp` in an image that has it, so it fails on the missing file and not on a missing executable.

### Documentation

- The documentation states the minimum OneWare Studio version and describes the `docker.image` strategy configuration and how a run reports to OneWare Studio; `CONTRIBUTING.md` describes what the container tests need to run.

## [1.0.14] - 2026-08-20

An internal maintainability pass over 1.0.13. The monolithic `DockerExecutionStrategy` is decomposed
into focused, independently testable collaborators. Container execution, telemetry, and security-gate
behavior are unchanged: method bodies were preserved and only their dependencies retargeted.

### Changed

- `DockerExecutionStrategy` is refactored from a single ~3,300-line class into a coordinator that composes dedicated collaborators, each owning one concern: bind-mount validation and canonicalization (`BindValidator`), `docker run` command rendering with environment-value masking (`DockerRunCommandFormatter`), daemon endpoint verification, namely named-pipe trust and Unix socket probing (`DaemonEndpointValidator`), dangling-container reaping on exit/Ctrl-C/dispose (`ContainerReaper`), daemon bootstrap and API-version negotiation (`DockerConnectionFactory`), the container run loop (`ContainerRunner`), host-native fallback execution (`NativeFallbackExecutor`), and level-gated tool-console logging/output handling (`DockerToolConsole`). The public surface, container-execution semantics, and all security gates are unchanged.

### Tests

- Per-collaborator unit tests accompany the extracted `BindValidator`, `DockerRunCommandFormatter`, and `DaemonEndpointValidator`, moved from reflection-based access to direct calls; `DockerRunCommandFormatter` gains explicit coverage of environment-value masking. A new daemon-backed smoke test runs a real container end-to-end through `ExecuteAsync` using a small cached image and no toolchain fixtures, providing a fast regression anchor for the execution engine.

## [1.0.13] - 2026-07-15

A follow-up hardening and maintenance pass over 1.0.12: the remaining low-severity items from the
post-release audit, dependency pin advances, and dashboard and telemetry polish. The container
execution and evaluation-path semantics are unchanged.

### Security

- The symlink-following path canonicalizer that backs the mount-blocking, telemetry-directory, and host-to-container mount-mapping containment gates existed as three byte-identical private copies; it is consolidated into a single authoritative helper so a future change to the containment logic cannot leave one gate behind.
- The asynchronous error-channel writer now re-checks the telemetry opt-out under the write lock, closing a window in which an error entry queued before opt-out could be written into a log the purge had already truncated.
- The `KEY=value` secret scrub now fails closed (the affected field is redacted) when its match times out rather than returning the unscrubbed input; the pattern carries a lookbehind and a backreference and so can time out on a pathological input.
- The GitHub release client is hardened to match the registry client: automatic redirects and proxy use are disabled, every JSON response is read through an 8 MB cap, and the negotiated protocol is floored at TLS 1.2/1.3.

### Fixed

- The OOM-killed flag was overwritten to false by the late resource-statistics merge (the sampler never observes the kill), so a container terminated by the OOM killer was reported and logged as a clean exit; the post-inspect correction is now preserved.
- The dashboard's Active Configuration panel omitted the privileged-mode toggle, hiding the only setting that permits `--privileged` and leaving its warning branch unreachable; it is now listed.
- A floating SDK against the pinned SDK-injected linker package caused the locked restore to fail in CI; the SDK is now pinned exactly so locked restore cannot drift.

### Changed

- The pinned `oss-cad-suite` toolchain image is advanced to the 2026-07-15 release (Dockerfile build arguments, the fail-closed SHA-256, the CI image tag, the build-dialog label, and the submodule pointer), and the in-app build-local-image dialog recommends it.
- The OneWare host-shared `OneWare.Essentials` pin is advanced from 1.0.19 to 1.0.22, the newest published version that does not exceed the current OneWare Studio 1.0.23 host, so the plugin loader accepts it. It still targets Avalonia 11.3.17, so no host-shared transitive dependency changes.
- The build-time analyzer SonarAnalyzer.CSharp is updated from 10.28 to 10.29.
- The Extra Container Labels help text is corrected to the space-separated format the parser accepts (it had advertised a comma-separated form that mis-parses); the over-75% resource-allocation advisory is now surfaced on save with a confirm step rather than computed and discarded; the telemetry export and clear file I/O is moved off the UI thread; and the documented dashboard section name is aligned with the UI ("Execution History").

### Tests

- A deterministic regression test covers the error-channel opt-out re-check, and the quality-verification tests join the telemetry serialization collection to remove a latent parallel-run flake.

## [1.0.12] - 2026-07-09

A post-release security and correctness hardening pass over the 1.0.11 baseline. The changes
below are confined to security, error, and edge-case paths; the container execution, telemetry,
and CLI-parity semantics on the measured evaluation path are unchanged.

### Security

- A registry-supplied image tag was interpolated verbatim into a command typed at OneWare's interactive terminal (a real shell), so a hostile or compromised registry could inject shell metacharacters through the tag list of any non-default image. The OCI/Docker tag grammar is now enforced at the source across all three registry fetch paths, and the composed image reference is re-validated at both terminal pull sinks as defense in depth.
- The GitHub asset digest was validated only for length before being interpolated unquoted into the build command at the interactive terminal; the SHA-256 hex charset is now enforced at the source and the build-argument values are quoted. The owner/uid probes (`stat`, `id`) and the system-open helpers (`open`, `xdg-open`) ran as bare names resolved against `$PATH` (Sonar S4036), so a writable directory earlier on `PATH` could shadow them; each now resolves to a trusted absolute path (`/usr/bin` then `/bin`), degrading cleanly on non-FHS layouts rather than falling back to `PATH`.
- Two SSRF-gate bypasses on the registry client are closed. The `SocketsHttpHandler` installed a connect-time address gate but did not set `UseProxy=false`, so a configured proxy would `CONNECT`-tunnel the request and the gate would vet only the proxy address; proxy use is now disabled so the gate always sees the real destination. The disallowed-address test collapsed only IPv4-mapped IPv6, so NAT64 (`64:ff9b::/96`) and deprecated IPv4-compatible (`::a.b.c.d`) forms embedding a blocked IPv4 (for example `169.254.169.254`) slipped through unblocked; the embedded IPv4 is now extracted and re-tested against every range.
- Windows named-pipe daemon trust is hardened. The pipe server is classified as untrusted, current-user, or elevated rather than a bare boolean: SYSTEM and Administrators are trusted outright, while a current-user server is trusted only if its process name matches a known runtime, so an arbitrarily named same-user squatter is refused. The server identity is verified on the same handle that carries traffic (closing a verify-versus-use TOCTOU), and a drifted impersonation-cap reflection target now emits telemetry instead of silently dialing the pipe without the cap. Rootless runtimes and the trust-bypass setting keep legitimate setups working. Windows-only path: verified by reasoning and compilation; a live-token smoke test is recommended before relying on the gate.
- `TrackError` applied only the path/host scrub to exception messages, context, and stack traces, so a secret embedded in an exception (for example `password=...`) could reach the error log in the clear; those free-text fields are now routed through the secret scrubber first, matching `LogExecution`. The registry secret-scrub gated redaction on the literal `token=` while its pattern also matched a whitespace separator, so whitespace-separated tokens bypassed scrubbing; the gate is now the bare word `token`. Registry tag and token responses were fully deserialized before the 20-tag cap applied, letting a hostile registry force unbounded allocation; every response body is now buffered through an 8 MB-capped reader before parsing.

### Fixed

- The telemetry opt-out purge is now race-safe: truncation reports whether it actually completed and the "purged" latch is set only on that confirmation (a failed purge retries on a later observation rather than leaving prior data un-erased), `LogExecution` re-checks opt-out under the write lock, and the error-log trim runs under the same mutex and write lock as the execution log so its `File.Replace` cannot resurrect purged lines or race a cross-process append.
- When the daemon is offline and native fallback engages, the `finally` block still logged a container entry with the never-updated exit code -1 and, under retention `None`, wiped the real host-native entry the fallback had just written. The fallback is now flagged and the container telemetry and summary are skipped on that path.
- Container teardown races are closed. `DockerContainerManager.Dispose` disposed its semaphores unconditionally, faulting in-flight operations (and a second `Dispose`) with `ObjectDisposedException`; `Dispose` is now idempotent and reference-count aware, and every release path tolerates a racing teardown. A container created in the window between `CreateContainerAsync` returning and its ID being tracked was invisible to the exit reaper and could orphan; its unique name is now pre-registered so stop/remove can reach it before the ID is known. The `/system/df` disk probe's timeout `OperationCanceledException` escaped its fallback catch instead of degrading; it is now caught unless the caller's own token is signaled.
- A recycled container-row action panel carried a stale disabled state onto a live row (Avalonia propagates a disabled parent to its children, leaving the buttons inert); the panel is reset to enabled when it is reacquired. The "unused images" KPI counted images with `Containers == 0`, but the list endpoint leaves that field at -1 so the count was always zero; untagged and dangling images are now counted via a shared helper, matching the reclaimable-size metric.
- A malformed telemetry tail line on the hot dashboard-stats poll (~250 ms) persisted an error entry on every poll; it is now traced with `Debug.WriteLine` like the sibling read path.
- Interleaved stdout/stderr log frames were decoded with one shared UTF-8 decoder, corrupting a multibyte character split across a frame boundary; per-stream decoders are now keyed on the frame target. A caller cancellation during log retrieval was swallowed into an error string plus spurious telemetry; it now propagates. The live-log stream accumulated carriage-return-only output (progress bars) without bound because it flushed only on a newline; the pending buffer is now capped. The free-disk check measured the host volume, but on macOS and Windows the daemon runs in a VM whose image store is unrelated, so it spuriously aborted pulls; it is now skipped off Linux, leaving genuine out-of-space errors to the daemon. A status-carrying `HttpRequestException` (a GitHub 4xx/5xx) was reported as "network connection failed"; it is now reported as a server-side error.
- `ExecuteAsync` validated the executable and arguments before its execution try block and threw `ArgumentException` on rejection, escaping the documented `(success, output)` contract; it now returns `(false, message)`. The CPU-threshold validation advertised a maximum of `max(32, host cores)` while the capacity check enforced the host core count, so the stated bound was wrong and the 32-core ceiling was dead; the host core count is now reported as the bound.
- A theme toggle repainted from a cache holding a null system-info snapshot, falsely reporting "system information temporarily unavailable" while the daemon was online; the last non-null snapshot is now cached and reused. The Save Logs button was re-enabled only on the cancel and error paths, so a successful save left it permanently disabled. First-appearance focus used a flag reset by the attach cycle, so every dock/undock re-stole focus to the search box; the flag is now set once and never reset on detach. A visibility subscription created after two awaits leaked the view when a detach raced the initial load; it is now skipped when the control has since detached, and any prior subscription is disposed first. The exit reaper stopped tracked containers sequentially with a 2 s budget each, blocking the caller (`Dispose` may run on the UI thread) for up to 2 s × N; they are now stopped concurrently under a single shared 2 s budget.

### Changed

- The file-wide `VSTHRD002`/`VSTHRD105`/`VSTHRD110` suppression over the 3300-line `DockerExecutionStrategy`, which had hidden the synchronous-over-asynchronous reaper defect fixed above, is narrowed to a single scoped disable at the one intentional teardown block, so the whole-file blind spot is gone. The remaining legitimate file-wide pragmas (`MA0004`/`MA0006`/`S108` in the Avalonia view files, `MA0051` in the argument/mount builders) now carry why-comments. The centralized `NoWarn` set is unchanged.
- Dependency maintenance: the build-time analyzers Meziantou.Analyzer (3.0.117 to 3.0.122) and SonarAnalyzer.CSharp (10.27 to 10.28) are updated; the SHA-pinned CI actions (`setup-qemu-action`, `setup-buildx-action`, `build-push-action`, `github/codeql-action`) are bumped to current releases; and the `oss-cad-suite` image's Ubuntu base is refreshed to the current digest. The pinned toolchain release and every OneWare host-shared runtime dependency (Avalonia, OneWare.Essentials 1.0.19, System.IO.Pipelines 10.0.0) are unchanged.

### Tests

- A fixture-free integration harness drives `DockerExecutionStrategy` through the real container lifecycle against a trivial public image (create, start, attach and stream, wait, exit code, auto-remove), covering the teardown, `(success, output)` contract, log streaming with UTF-8 decode, and one-entry-per-run telemetry paths that the unit tests only mock. It is gated behind `[FactIfNoCI]` (it needs a daemon and Docker Hub) and was verified locally against OrbStack with no leaked containers.

## [1.0.11] - 2026-07-02

### Security

- The workspace-containment scan that pre-creates a tool's output directories on the host now canonicalizes each candidate through the same symlink-resolving routine used for bind mounts before the boundary test, and gates `Directory.CreateDirectory` on the canonical path. Previously, an intermediate symlink in an untrusted project (for example a checked-in `out` link pointing outside the workspace) was left unresolved by the pre-creation scan, so directory creation could follow it and create a directory outside the mounted workspace. The impact was bounded to empty-directory creation, but it broke the workspace-containment invariant.

### Fixed

- The marketplace manifest advertised five versions (1.0.4-1.0.8) that were never published as releases, so selecting one in the OneWare Package Manager produced a hard, silent download failure. Only versions with a published artifact are now advertised.
- The dashboard search filter mutated the cached telemetry snapshot in place, so after a filter had been applied the history view, trend sparklines, and resource aggregates continued to show only the filtered subset until the next reload. The cached snapshot is now returned as a copy.
- Native-fallback execution accumulated tool output without the 32 MB cap enforced on the container path, so a host tool emitting an unbounded stream could exhaust IDE memory; both native-path output handlers now honor the same cap.
- On the Windows named-pipe path the daemon-side auto-remove override added in 1.0.10 was also recorded as the shutdown reaper's removal decision, so a named-pipe container still tracked at teardown was stopped but not removed. The reaper now uses the user's configured auto-remove intent, restoring parity with the socket path.

### Changed

- The offline image-cache helper (`docker/pull_all_images.sh`) derives the Ubuntu base digest from the Dockerfile `FROM` line rather than a hard-coded copy, so a base-image bump can no longer leave the pre-pull cache pointing at a stale digest.

### Documentation

- `CITATION.cff` records the current release version and date.

## [1.0.10] - 2026-07-02

### Fixed

- Containerized execution over the Windows named pipe (`npipe://`, the Docker Desktop default endpoint) failed with `NotSupportedException: "Cannot shutdown write on this transport"` before the container could run. Docker.DotNet's `AttachContainerAsync` requires a write-closable transport to half-close the hijacked stream, which the named-pipe stream does not provide, so every tool invocation threw. When the daemon endpoint is a named pipe the strategy now streams the container's stdout/stderr through the non-hijacked logs-follow endpoint (`GetContainerLogsAsync` with `Follow`), which carries the same multiplexed framing without the write-close requirement; auto-remove is disabled on that path so a fast-exiting container is not reaped before its output drains, and the container is force-removed explicitly afterwards. Socket transports (Unix domain socket, TCP) are unchanged. Verified on Windows 11 with Docker Desktop over the named pipe across the full FPGA toolchain workload set.

## [1.0.9] - 2026-07-01

### Fixed

- The registry client enforces the SSRF address gate at connection time: it resolves the target host and dials the vetted IP directly, refusing any loopback, private, CGNAT, or link-local address. This closes a bearer-token realm-follow vector (a hostile registry naming an internal host in its `WWW-Authenticate` challenge) and the DNS-rebinding window between the pre-flight check and the socket connect. Explicit loopback registries remain reachable.

### Changed

- The release workflow derives the release tag, artifact filename, and attestation subject from the published Git tag rather than the project `<Version>`, so the SBOM and build-provenance attestation always attach to the correct release. The project `<Version>` is bumped to 1.0.9.
- Corrected the 1.0.7 entry's description of the container-scan gate to match the workflow: Trivy gates on fixable CRITICAL (fixable HIGH is surfaced but not gated), and the toolchain checksum is pinned as a Dockerfile `ARG` default rather than passed as a workflow build argument.

### Tests

- Telemetry error-log tests wait for the asynchronous error channel to drain via a bounded poll instead of a fixed sleep, removing a latent flake on loaded CI runners.

## [1.0.8] - 2026-06-30

### Changed

- Bumped the SHA-pinned CI actions to current releases (`actions/checkout` v7, `actions/cache` v6, `docker/setup-qemu-action` v4, `docker/setup-buildx-action` v4, `docker/build-push-action` v7, `aquasecurity/trivy-action`), clearing the Node 20 runner deprecation. Build infrastructure only; the extension artifact is unchanged from 1.0.7.

## [1.0.7] - 2026-06-30

### Fixed

- Native-fallback output capture appended to a `StringBuilder` from the concurrent stdout/stderr handlers without the lock used on the container path, risking corrupted output; both appends and the final read are now synchronized.
- The container cancellation flag was written from the cancellation-callback thread and read on the main path without a memory barrier, so the read could observe a stale value; it is now accessed via `Volatile`.
- `RegistryClient` tag lookups returned the cached `List` by reference, letting a caller mutate shared cache state; callers now receive a copy.
- An exception thrown in the dashboard visibility observer could escape the Rx `OnNext` and tear down the dispatcher; the observer body, including the timer calls, is now fully guarded.
- The host bind allow-list now enforces both the raw and canonical form of each blocked path, so a failed canonicalization cannot weaken the gate.
- An empty or non-absolute tool working directory is now rejected with an actionable error instead of being resolved against the plugin's process directory, which previously produced a broken bind mount.
- A unit test hardcoded an iCloud Downloads path; because the builder pre-creates the mapped working directory on the host, every test run materialized that folder. The test now uses a temporary directory.
- The diagnostics dashboard falsely reported "Daemon offline" when the runtime's `/info` endpoint failed (observed on OrbStack) even though containerized execution and the liveness ping succeeded; a `null` `/info` is now distinguished from an unreachable daemon and rendered as a degraded-online state. A follow-on case where the Containers section stayed stuck on the offline placeholder after the daemon returned with zero containers (an empty-list fingerprint colliding with the offline reset value) is also fixed.
- Workspace path containment now collapses `.`/`..` in container-space paths and re-checks containment, closing a `/workspace/../etc/passwd` traversal that previously passed through to the container argv unmodified.
- Rootless Podman/Docker: every tool-output write failed with `EACCES` because `--user` pinned the host uid into the container; `--user` is now omitted when `/info` reports a rootless runtime (rootful runtimes are unchanged).
- The SSRF allow-list now normalizes IPv4-mapped IPv6 and rejects the unspecified/wildcard address; telemetry scrubbing now redacts compressed and link-local IPv6 addresses.
- The fallback socket-selection loops no longer return a socket whose owner the live-probe deliberately skipped; the attach stream is disposed only after the read task drains; and a dispose race in the execution prologue no longer escapes unhandled.
- "Open Desktop" opened (or failed to find) Docker Desktop under OrbStack/Colima/Podman because the runtime was labeled by the socket path rather than its resolved symlink target; it now identifies the real runtime. "Open Log" now opens the `.jsonl` telemetry log in the default text editor instead of failing silently.
- Commands injected into the integrated terminal (prune, hello-world, engine info, image pulls, local build) are prefixed with a line-reset so leftover input on the prompt can no longer corrupt them (e.g. `vdocker image prune`).
- Status-banner messages no longer vanish almost immediately after rapid actions: dismissal is keyed to a monotonic token rather than the message text, errors linger longer, and a manual close cancels pending timers. Running containers' uptime/CPU/RAM cells now refresh in place between structural changes.
- "Reset to Defaults" in the dashboard settings restored Verbose logging and 100-entry retention; it now restores the privacy-by-default values (Errors Only / 25).

### Changed

- Re-enabled the `CA1001` and `CA1849` analyzers (and fixed the code they flagged: the two Docker managers now implement `IDisposable`; a cancellation registration is disposed asynchronously). Every remaining `NoWarn` entry now carries a written justification.
- Restructured CI into separate `format`, `build-test`, and `codeql` jobs; added a Linux/Windows/macOS build-and-test matrix; CodeQL is now gating; reconciled the toolchain image tag across the build script, Dockerfile, and workflow.
- Moved the integration fixtures and smoke runners from the repository root into `tests/integration`; the cross-platform evaluation, smoke runner, and E2E fixture lookup follow the new path.
- All tools now default to the project's full-flow `fentwums/oss-cad-suite` image, a single image covering synthesis, place-and-route, packing, and simulation across the supported device families, replacing the per-tool `hdlc/*` defaults, several of which referenced a non-existent `hdlc/impl` image. The image is build-only (not published to a registry); Pull, Check-for-Updates, and the registry-tag display now state this and direct the user to Build Local Image.
- The dashboard copy actions place the exact, runnable `docker run` command on the clipboard for the current session (real paths and environment values), while the on-disk telemetry log remains scrubbed.
- Build Local Image now surfaces the pinned release version (read live from the Dockerfile), widens the release picker from ~20 to ~100 entries, and adds a "Build & Set Default" action that promotes the freshly built image to the default image only after the build exits successfully.
- Re-enabled the AOT/single-file analyzers (removed the blanket suppressions, with a justified per-site suppression where the plugin is loaded as a loose assembly file); the Trivy image scan now fails the docker-build workflow on fixable CRITICAL findings (fixable HIGH is surfaced in the scan output but not gated) and emits its report as JSON, and the toolchain tarball checksum is pinned once as a Dockerfile `ARG` default rather than duplicated as a workflow build argument.
- "Update All Images" now reports which images failed, not just the count; the dashboard search-box shortcut hint is platform-correct (`Cmd+F` on macOS).

### Removed

- The unused `neorv32` and `picorv32` submodules, the tracked `.vscode` directory, and stale broken benchmark result files.
- Extracted the evaluation apparatus to the thesis repository: the `ContainerBenchmarkHarness` console driver, the Python benchmarking suite (`benchmark.py`, `run_evaluation.py`, `aggregate.py`) with its tracked results, the shell integration tests and HDL fixtures, and the eight FPGA example projects. The plugin, its unit tests (including the gated container E2E suite), the Docker build inputs, and the DocFX site remain.
- Relocated the `evaluation.md` and `amd64-native-baseline-protocol.md` articles to the thesis, as evaluation methodology is research output rather than extension usage.

### Added

- `CONTRIBUTING.md`, `CODE_OF_CONDUCT.md`, and per-directory `README` files under `src`, `tests`, and `docker`.
- Unit tests for the registry SSRF guards, release-tag validation, image disk-usage aggregation, container-name validation, settings fallback, and the resource-threshold advisory branch.
- Unit tests for container-space path-traversal containment and compressed/link-local IPv6 telemetry scrubbing.

## [1.0.6] - 2026-06-27

### Added

- **oss-cad-suite version picker**: *Build Local Image* now offers a dropdown of releases fetched from GitHub (newest first) alongside the repository-pinned build, instead of a fixed pinned/latest choice. Selecting a dated release fetches that tarball's GitHub-published SHA-256 and passes it to the build, so any version stays integrity-checked.

### Security

- **Registry loopback gate**: The cleartext-HTTP / loopback decision now matches the host exactly (after stripping the port) and via `IPAddress.IsLoopback`, instead of a prefix match that treated `127.0.0.1.evil.com` as loopback and contacted it over plaintext.
- **Registry SSRF gate**: Registry hostnames that resolve to loopback, RFC1918, link-local, CGNAT, or IPv6 ULA addresses are now rejected for non-public registries; the previously discarded DNS resolution is now an enforced check.

### Privacy

- **Telemetry field consistency**: The telemetry `ErrorMessage` and `Image` fields are now scrubbed on the same path as the docker-run command, so `KEY=value` secrets and internal registry hostnames/IPs cannot leak through one field while being redacted in another.
- **Activity tags**: OpenTelemetry `Activity` tags record only the leaf tool name and honor the telemetry opt-out, instead of emitting the raw executable host path (which embeds the username) to any listener regardless of opt-out.
- **Telemetry at rest**: Telemetry and error-log files are created `0600` atomically (closing the umask-default window) and are EFS-encrypted on Windows even when created after the first verification.

### Fixed

- **Local image build on Apple Silicon**: The local build is forced to `linux/amd64` (matching the build script and GHDL support) and uses the per-version checksum, so both the pinned and selected builds no longer fail on arm64 hosts from an arch/checksum mismatch.
- **Pull-failure detection**: `PrePullImageAsync`, the on-demand image pull, and *Update All Images* now detect in-band registry pull failures (streamed over HTTP 200) and surface the real reason instead of reporting success.
- **Copy Docker Run**: The sample command emits valid `--memory`/`--memory-swap` values (no thousands separator that the daemon rejects).
- **Null-tool guard**: `RunContainerAsync` no longer throws a `NullReferenceException` when both `Executable` and `ToolName` are null.
- **Cancellation handle**: When the per-invocation sentinel process fails to start, the run is cancelled so killing the returned handle still tears down the container.
- **Telemetry lock lifecycle**: Workspace re-init no longer disposes the telemetry lock out from under an in-flight background writer.
- **Port mapping**: A single (non-range) `-p` mapping in Extra Flags is now validated for numeric, in-range endpoints like the range form.
- **Late-tool wiring**: The strategy-injection poller survives a transient per-tick fault instead of dying silently for the session, and notifies once if it stops.
- **GitHub 404**: A missing release endpoint is reported distinctly from a connectivity failure.

### Changed

- **Bypass Named Pipe Security Check** now defaults to on; the Windows-only check produces false positives on common non-default daemon setups (WSL2 relays, rootless/remote engines). Uncheck it on a hardened Windows host to re-enable the impersonation guard.
- **Open Desktop** launches the correct macOS bundle (`Docker.app`, not the display name "Docker Desktop") and reports a failure to the user instead of silently doing nothing.
- **No-silent-failures pass**: daemon-unreachable, telemetry export, active-image change, and *Update All Images* partial failures now always surface a success or error to the user.
- **Dashboard layout**: Environment Info labels align with the Active Configuration fields; KPI card spacing is symmetric; the redundant settings-path footer line was removed (the *Configure Settings…* button opens the same panel).

### Removed

- **Dead code**: `VerifyNamedPipeSafe`, `ValidateSocketPath`, `GetContainerStateAsync`, `CreateMoreText`, the duplicate `CreateSparkline` overload, and the unused `OSArchitecture` field.
- **Source cleanup**: Internal tracker tags (`(F##)`/`(ui-##)`/`(vt-##)`/`(int-##)`/`(Fix 107)`) and a brace-narration comment were stripped from the source.

### Documentation

- Added `examples/`: eight graded, container-verified GateMate FPGA example projects (VHDL and Verilog) with a coverage index; an `examples/.gitignore` prevents the externally-provided reference projects from being committed.
- Refreshed the project icon (accessibility metadata, consistent container shading) and documented the new *Bypass Named Pipe* default.

## [1.0.5] - 2026-06-26

### Security

- **Registry token-endpoint validation**: The generic Docker V2 registry client now requires the `WWW-Authenticate` `realm` to be an absolute HTTPS URL and forwards the stored Docker credential only to a token endpoint on the *same host* as the registry, closing an SSRF / credential-exfiltration vector via a malicious authentication challenge.
- **Supply-chain integrity**: The oss-cad-suite tarball download in the container image is now verified against a pinned SHA-256 (`sha256sum -c`); the build fails closed on a mismatch.
- **Telemetry redaction hardening**: The error-telemetry `Action` field is now scrubbed (it previously persisted verbatim host paths and usernames); inline URI basic-auth credentials (`scheme://user:pass@`) are stripped; the persisted equivalent docker-run command masks every `-e` value, so secrets under non-obvious key names cannot leak; and Windows home paths are collapsed even after backslash normalization.
- **Telemetry at rest**: Exported telemetry is restricted to the owner (0600) on POSIX rather than inheriting a world-readable umask, and the cross-process telemetry mutex no longer embeds the raw OS username in a `Global\` kernel object (a non-reversible hash is used instead).

### Fixed

- **Dispose-time container cleanup**: `DockerExecutionStrategy.Dispose()` no longer no-ops its dangling-container cleanup; previously the static cleanup client was nulled by the CAS before the cleanup read it, leaving tracked containers running on plugin unload/reload. Cleanup now runs against the captured client explicitly.
- **Trailing tool output loss**: On a normal container exit the attach stream is now drained to EOF instead of being cancelled immediately, and the UTF-8 stream decoders are flushed at EOF, so the final lines of tool output are no longer dropped.
- **Environment variable truncation**: The 500-variable cap now truncates only the bulk `.env` contribution; host-provided `EnvironmentVariables` and the `HOME` fallback are always preserved and retain their precedence, with a warning emitted when truncation occurs.
- **Native-fallback telemetry retention**: `Unlimited` telemetry retention is no longer silently capped at 100 entries on the native-fallback execution path.
- **Dangling container on failure**: A container that never reaches a clean auto-removing exit (start/attach/wait failure) is now force-removed.
- **Connection-provider dispose race**: `PingAsync` and `GetSystemInfoAsync` no longer surface an `ObjectDisposedException` when the provider is disposed concurrently while acquiring or releasing the connection gate.
- **Unbounded output capture**: The aggregated output string returned to the host is now capped (the live stream is still forwarded to the tool console in full), so a runaway or hostile container cannot exhaust IDE memory.
- **Telemetry trim data loss**: The trim routine no longer truncates the live telemetry file in place as a fallback; on a failed atomic replace the file is left intact, so a disk-full during trim can no longer discard the entire history.
- **OOM telemetry**: An OOM-kill is now recorded even when no resource-stats sample was captured for a very short-lived container.
- **Registry challenge ReDoS**: The `WWW-Authenticate` challenge parser is now linear-time (`NonBacktracking`), removing a backtracking-blowup vector on an attacker-controlled registry header.
- **Port-range expansion**: A malformed `-p` range in Extra Flags (for example `0-2000000000`) is now validated against `[0, 65535]` and clamped, preventing a near-unbounded loop during container creation.
- **Dashboard memory slider**: The in-dashboard quick-settings memory slider also steps in 512 MB increments, matching the host setting and the validator floor.
- **Memory limit slider**: The Memory Limit slider now steps in 512 MB increments so every selectable value satisfies the validator's 512 MB floor (the previous 256 MB step allowed a 256 MB selection that the validator then rejected).
- **CPU limit slider**: The CPU Cores slider now steps in 0.5-core increments, matching the documented fractional-core support and the validator's 0.1-core floor.
- **Release-tag validation**: The oss-cad-suite release-tag check now rejects structurally valid but impossible dates (for example `2024-13-45`).
- **StartWeakProcess**: The placeholder process is disposed if its `Start()` fails before a replacement is created.

### Changed

- **Dashboard theming**: The diagnostics dashboard now resolves its colors from OneWare's theme brushes (`ThemeForegroundBrush`, `ThemeAccentBrush`, `ErrorBrush`, `ThemeControlLowBrush`, `ThemeBorderLowBrush`, `NotificationCard*BackgroundBrush`) instead of WinUI/UWP keys the host does not define. The dashboard now renders correctly in both light and dark themes and repaints on theme change without a Docker daemon re-query.
- **Dashboard accessibility & UX**: Interactive controls now expose `AutomationProperties` names for screen readers; the advertised Ctrl+F search shortcut is functional (plus F5/Ctrl+R refresh, Ctrl+, settings, Escape clears filter); destructive actions (container/image removal) require confirmation; status is conveyed with non-color redundancy; emoji used as iconography were removed in favor of vector icons and text.
- **Dashboard internals**: The ~420-line settings dialog was extracted into a dedicated partial; duplicated dialog chrome, container-action, and sub-card builders were factored into shared helpers; the theme-variant and per-refresh timer subscriptions are now properly torn down on detach, and a blocking `File.Exists` was moved off the UI thread.
- **Tool-injection polling**: The post-startup tool-injection poll interval was relaxed from 1 s to 5 s, eliminating a per-second scan of every tool's settings for the plugin lifetime.
- **Comment and output cleanup**: Removed all emoji from console, log, and benchmark output and from documentation, and replaced self-referential, tutorial-toned, and superlative comments (and the "Step N:" SDK-log numbering) with terse technical phrasing.

### Removed

- **Dead code**: Removed three orphaned commented-out blocks (~313 lines) in `DockerExecutionStrategy`: superseded synchronous named-pipe verification, Unix-socket liveness, and UID/GID resolution helpers.

### Documentation

- Corrected `architecture.md` (removed the nonexistent `DockerButtonView`/`DockerDiagnosticsWindow`, fixed the settings count and docking description) and documented the previously undocumented `Allow Privileged Containers`, `Bypass Named Pipe Security Check`, and `Allow Native Fallback` settings; corrected the Memory/CPU slider facts in the configuration guide.

## [1.0.4] - 2026-06-20

### Added

- **Dynamic Native Execution Fallback**: Implemented automatic fallback to local host binaries on environment `PATH` when the Docker daemon connection is offline (controlled via the new `Allow Native Fallback` setting).
- **Log Level Telemetry Filtering**: Added configurable log levels (`Off`, `Errors Only`, `Verbose`) to filter execution telemetry records and reduce disk logging bloat.

### Refactored

- **Isolated Settings in Benchmark Harness**: Replaced global static dictionaries in `MockSettingsService` with isolated instance-level dictionaries to prevent cross-test state pollution.
- **Enriched XML Comments**: Added complete triple-slash XML documentation comments across the benchmark harness classes (`Program`, `MockSettingsService`, `TestCommandArgument`) to support zero-warning DocFX site compilation.

## [1.0.3] - 2026-06-12

### Added

- **Sanitized Environment Values**: Sanitizes env values in `.env` files to prevent nested command injection (strips backticks and `$()` command substitutions).
- **fpgaproj-based GHDL Library Mapping**: Custom GHDL library mappings from `.fpgaproj` configuration files are now parsed and respected in `--work` arguments.
- **Deduplicated Disk Usage**: Integrated a raw socket HTTP client fallback querying the Docker daemon's `/system/df` endpoint to report accurate copy-on-write disk usage instead of raw summation.
- **Fractional CPU Cores Support**: The CPU limit slider in the settings now supports snapping and saving in `0.5` fractional core steps (e.g., 1.5 cores).

### Fixed

- **Settings Dialog UI & DPI Polish**: Redesigned settings dialog layout with a dynamic resizable Grid (header, scroll area, error label, footer) and auto-size margins/heights to prevent clipping on High-DPI screens. Displays dialog modally via `ShowDialog(parent)`.
- **Auto-Hiding Validation Errors**: Hooked text-changed and value-changed events recursively on input controls to hide stale validation labels immediately as the user edits fields.
- **Parallel Image Pull Optimization**: Refactored the sequential update loop to fetch image updates in parallel (bounded by `PullSemaphore` limit 2).
- **Win32 Named Pipe Trust Validation**: Hardened Windows Named Pipe process trust validation to fail closed on Win32 API errors.
- **Exit Teardown Robustness**: Replaced ThreadPool-based asynchronous calls in the process exit handler with a fast synchronous cleanup task to prevent hangs and orphan containers during IDE exit.

## [1.0.2] - 2026-06-12

### Added

- **Temporary Status Banner Integration**: Integrated start, stop, restart, remove, and logs loading states for containers directly into the dashboard temporary status banner.
- **Docker Daemon Connection Notifications**: Tracks and displays notification banners when the daemon goes offline or comes back online, with change-detection guardrails to prevent spam.

### Fixed

- **Container Extension Correctness (10 Bugs)**: Resolved infinite loop at EOF in telemetry, thread-safety deadlocks in file owner queries, indefinite caching of faulted connection state, regex credentials leakage scrubbing, restored ViewModels DI service location fallback, and unobserved log-streaming exceptions.
- **Offline Startup & Socket Probing**: Throws correct exceptions when the daemon is offline on load to activate the dashboard offline state. Probes candidates in reverse order and prefers matching existing user-space socket directories (e.g., OrbStack or Colima) over `/var/run/docker.sock` to reconnect after a closed daemon is restarted.

## [1.0.1] - 2026-06-12

### Added

- **Workflow & Dependabot Bumps**: Pinned GitHub action runners to Ubuntu 24.04 and bumped all action versions (checkout@v6, setup-dotnet@v5, cache@v5, codeql@v4, release-action@v1.21.0) to their latest secure major releases.
- **Dependency Upgrades**: Upgraded core .NET dependencies including `Microsoft.Extensions.DependencyInjection` (to `10.0.9`), `System.IO.Pipelines` (to `10.0.0`), and code quality analyzers (`SonarAnalyzer.CSharp` to `10.27`, `Meziantou.Analyzer` to `3.0`, `Microsoft.CodeAnalysis.NetAnalyzers` to `10.0`).
- **DocFX API Documentation**: Resolved DocFX relative project path mapping warnings, added API index landing page, and cleared all documentation compilation warnings.

## [1.0.0] - 2026-06-12

### Added

- **Hybrid Strategy Pattern**: Transparent switching between native and Docker-based FPGA tool execution.
- **Multi-Runtime Support**: Auto-detection of Docker, Podman, Colima, and OrbStack via socket probing.
- **Execution Telemetry**: JSON Lines logger with cross-process Mutex.
- **UID/GID Injection**: Prevents root-owned output files on Linux.
- **Sparkline Trends**: Visualized CPU and RAM usage trends directly in the `DockerDiagnosticsView` history panel.
- **Project Structure**: Consolidated documentation into `docs/` and standardized tests under `tests/`.
- **Telemetry Processing**: Background asynchronous task architecture to keep the UI responsive.
- **UI Layout Optimization**: State-caching fingerprint mechanism to eliminate UI layout thrashing when telemetry updates occur.
- **Docker Wrapper Resiliency**: Strengthened Docker service exception handling to prevent runtime panics from being masked.
- **Code Commentary Refactoring**: Cleansed code and unit tests of redundant or non-standard comment markings.
- **GHDL Elaboration Compatibility**: Stripping file paths to unit names for make (`-m`), elaborate (`-e`), and run (`-r`) options.
- **GHDL Work Library Argument Resolution**: Extracting directory basename for separate and equals work library arguments (e.g., `--work=ghdl`).
- **Yosys Compound Command Execution**: Recursively stripping outer quotes from compound command scripts passed to `-p` before mapping and tokenizing.
- **gmpack Write Permission Denials**: Read-write workspace binds for synthesis, simulation, and packing tools (e.g., `gmpack`, `icepack`) while maintaining read-only sandboxing for programmer tools.
- **Orphan Container Cleanup**: Kills dangling containers on IDE crash (Interlocked guard).
- **Deadlock Resolution**: Added cross-process locking in `ContainerTelemetry` to prevent deadlocks during concurrent logging.
- **Detachment Race Conditions**: Handle view-model detachment races in `DockerDiagnosticsView`.
- **Regex Memory Thrashing**: Regex-based setting validators use `RegexOptions.Compiled` for optimized execution.
- **Supply Chain Security**: Enabled NuGet Auditing (`all`/`low`), deterministic builds, and continuous integration constraints in MSBuild properties.
- **SLSA Provenance**: Configured automated SBOM generation and OIDC artifact build-attestations during the release workflow.
- **Container Hardening**: Integrated `tini` for PID 1 Zombie Reaping, enforced non-root execution (`USER oneware`), stripped suid/sgid bits, and upgraded base to `ubuntu:24.04`.
- **Static Analysis**: Integrated GitHub CodeQL SAST scanning for the C# codebase and `Trivy` for the Dockerfiles.

### Fixed

- **Container Permissions**: Defaulted container environment `HOME=/tmp` to resolve write permission failures in layout tools (like nextpnr) when running under custom host UIDs.
- **Concurrency & Re-entrancy**: Resolved a setting version write collision and unawaited file deserialization race condition in the Netlist Viewer's `StorageService`.
- **UI Diagnostics & VM Restoration**: Added global service location fallbacks to support ViewModel lifecycle recovery after workspace layout restoration.
- **Logs Streaming & Disposal**: Fixed lifecycle leakage of container log `CancellationTokenSource` and suppressed unobserved `ObjectDisposedException`/`OperationCanceledException` on view detachment.
- **Diagnostics Log Cleanup**: Removed verbose `[DashboardDebug]` console traces from view initialization.
- **Sensitive Credentials Scrubbing**: Upgraded regex pattern matching in `RegistryClient` to support space-separated authentication headers and base64 payloads.
- **Non-Gregorian Locales**: Standardized container naming timestamps to `CultureInfo.InvariantCulture` to prevent Eastern Arabic digit failures.
- **Resource Threshold Checks**: Added support for `ulong` settings validation in custom threshold checks.
