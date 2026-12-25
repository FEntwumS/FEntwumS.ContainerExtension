# Graphical Tools on Linux

GTKWave, and nextpnr with `--gui`, open a window. A container gets no display of the host, so by default such a tool has to keep the `NativeExecutionStrategy` and needs an installation on the host, while the other tools run in containers. With the setting **Display Access for Graphical Tools** on, it runs in the container as well and opens its window on your desktop.

> [!NOTE]
> The access is checked up to the display's socket: in the toolchain image, GTKWave and nextpnr reach a stand-in for an X server through it, under the options of a run. No window has been opened on a Linux desktop this way yet.

## What the Setting Opens

> [!WARNING]
> X11 does not separate its programs from each other. Any program with access to X11 can read the keys you type into other X11 windows, passwords included, and can see and control these windows. While the setting is on, this holds for a graphical tool in its container as it does for one installed on the host. Turn it on only for images and projects you trust. A GTKWave save file can start programs, and these have the same access; the `.tbconf` file beside a waveform can name such a save file, so opening the waveform is enough. A `.gtkwaverc` file in the same folder can name the program with which GTKWave opens a source file. The window of nextpnr loads Python modules from the project folder, so a file `rlcompleter.py` there runs as soon as the window opens, with the same access.

The setting is under **Extras > Settings > Binary Management > Container Engine** and is off by default. While it is on, a run of `gtkwave`, or of a `nextpnr-*` that opens its window with `--gui`, gets two things: the variable `DISPLAY` with your current display, such as `:0`, and the one socket of that display, such as `/tmp/.X11-unix/X0`, mounted read-only. The file name of the program decides, and the setting gives every other tool nothing. A nextpnr whose arguments can run a file of the project gets nothing either: that is so when `--gui` stands after `--`, where it is a file name, or right after another option, whose value it can be, as in `--log --gui`, and with `--on-failure` or `-platformpluginpath`. When an argument becomes one of these only while the run is built, which drops a carriage return from it, the run is refused. A `DISPLAY` in your `.env` file still reaches every tool, but without the socket of the display. A run that gets the display gets no variable that decides which code runs, such as `PATH`, `LD_PRELOAD`, `GTK_MODULES`, `QT_PLUGIN_PATH` or `HOME`, whether it comes from the `.env` file or from the caller, and the output window names each one that was left out.

Before the run, the extension checks that the socket is reached through no symbolic link, belongs to root or to you, and that a server answers on it. It passes on neither the folder with the sockets of all displays nor a login cookie, and it does not call `xhost`. The container stays unprivileged and without capabilities. A changed setting applies to the next run.

## Open a Window

You need a Linux desktop session with X11, or with Wayland and XWayland, and a container engine that runs on the machine itself, such as Docker Engine or Podman. Docker Desktop for Linux runs its containers in a virtual machine that has no access to your display.

1. Turn on **Display Access for Graphical Tools**.
2. Under **Binary Management > Execution Strategy**, switch `gtkwave` or the nextpnr of your device to `DockerExecutionStrategy`.
3. Open a `.ghw`, `.fst` or `.lxt` file, for which OneWare Studio starts GTKWave, or choose **Open nextpnr GUI**. The menu entry **Open with GTKWave**, which a `.vcd` file needs, appears only when OneWare Studio also knows an installation of the OSS CAD Suite on the host.

GTKWave gets the project read-only, so it cannot store a save file there. An Execution Timeout also ends a tool whose window is still open.

## When No Window Opens

| Message | Meaning |
| ------- | ------- |
| `Display Access for Graphical Tools has no effect here` | OneWare Studio does not run on Linux, or the engine runs in a virtual machine or on another machine. When OneWare Studio itself runs in a container with a host name of its own, the engine outside counts as one on another machine. The tool runs as with the setting off, without a display |
| `the variable DISPLAY is not set` | OneWare Studio was started outside a desktop session, such as over `ssh` or by a service. Start it in a session with X11 or XWayland |
| `DISPLAY names no display of this machine` | The display is reached by network, such as `host:0`, or `localhost:10.0` in a session of `ssh -X`. Such a display is not passed on; start OneWare Studio in a session on the machine itself |
| `has no socket`, `belongs to another user`, `symbolic link` or `no X server answers` | The socket of the display fails the check before the run |
| `the X server does not admit it` | The X server was reached and refused the tool, with `Authorization required`, `No protocol specified` or, for a wrong cookie, `Invalid MIT-MAGIC-COOKIE-1 key`. See [Cannot Open Display](#cannot-open-display) |
| `already serves as many programs as it admits` | The X server was reached and has no room for another program. Close other windows and start the tool again |
| `the X server reported no refusal` | The output of the tool holds none of these words, so it most likely never reached the X server. See [The System Blocks the Socket](#the-system-blocks-the-socket) |
| `no Qt platform plugin could be initialized` alone, with the setting on | nextpnr got no display because of its arguments, to which the device settings of a project can add. [What the Setting Opens](#what-the-setting-opens) names those that keep it from the display |
| `gtkwave exited with code` and a number | The tool failed after its start, and the lines below the message are its last ones. With 127, the image does not contain the program |
| `command separators detected in argument` | The name of the file holds `;`, `&&`, `\|\|`, `$(` or a backtick, which the extension does not pass on to a graphical tool. Rename the file |
| `Execution timed out after` | The Execution Timeout ended the tool, whose window may still have been open |

Whatever keeps the window from opening, the tools themselves say only `Could not initialize GTK!  Is DISPLAY env var/xhost set?`, `cannot open display` or `no Qt platform plugin could be initialized`.

### Cannot Open Display

The container runs as your own user, so the X server only has to admit programs of that user. Some distributions set this at login. Otherwise run this in a terminal of your session and start the tool again:

```bash
xhost +si:localuser:$(id -un)
```

The X server then asks the kernel which user a program on this machine belongs to and admits yours, and nobody else. It holds until the X server ends; `xhost -si:localuser:$(id -un)` takes it back.

> [!CAUTION]
> Do not use `xhost +`, which many instructions name. It turns the access control off and opens your screen and your keyboard to everyone who can reach the X server. `xhost +local:` opens them to every user of the machine.

To check the access without OneWare Studio, run GTKWave in a terminal the way the extension does, in the folder of a waveform. The number in both paths is that of your display, which `echo $DISPLAY` prints. On a rootless engine, such as Podman without `sudo`, the extension uses `--user 0:0` instead, since root in such a container is your own user outside it:

```bash
docker run --rm --init --cap-drop ALL --security-opt no-new-privileges:true \
  --user $(id -u):$(id -g) -v "$(pwd)":/workspace:ro -w /workspace \
  --mount type=bind,source=/tmp/.X11-unix/X0,target=/tmp/.X11-unix/X0,readonly \
  -e DISPLAY=:0 -e HOME=/tmp \
  fentwums/oss-cad-suite:latest gtkwave top.vcd
```

After a run in OneWare Studio, **Copy Docker Run** in the Container Dashboard copies the exact command of that run.

### The System Blocks the Socket

On a system with SELinux, such as Fedora, the policy can keep a container from the socket of the display. The X server then never sees the tool, so `xhost` does not help. To find out, add `--security-opt label=disable` to the command above, which turns SELinux's separation off for this one container. If the window opens now, SELinux is the reason.

The extension has no setting for this and does not relax the policy. There the tool has to keep the `NativeExecutionStrategy`.

[Limitations](limitations.md#windows-of-graphical-tools) lists what the setting does not cover.
