# Program a Board from the Container

A programmer such as `openFPGALoader` writes the finished bitstream to a board over USB. A container gets no device of the host, so by default this step runs natively: the programmer keeps the `NativeExecutionStrategy` and needs an installation on the host, while the other tools run in containers. With the setting **USB Access for Programmers** on, the programmer runs in the container as well.

> [!NOTE]
> The access is checked up to the USB bus: with OrbStack, an unprivileged container opens the device nodes for reading and writing. No board has been programmed this way yet.

## What the Setting Gives

The setting is under **Extras > Settings > Binary Management > Container Engine** and is off by default. While it is on, a run of `openFPGALoader`, `iceprog`, `openocd`, `dfu-util`, `ujprog` or `fujprog` gets the folder `/dev/bus/usb` of the machine the engine runs on. The file name of the program decides, and every other tool gets nothing.

OneWare Studio itself (1.0.48) starts only `openFPGALoader`; the other five get the access when another extension starts them. The toolchain image contains `fujprog` but no `ujprog`, which needs an image of its own.

This is the whole USB bus of that machine, not the board alone, so a programmer can open every USB device there that you may open yourself. The container stays unprivileged and without capabilities, and it gets the project read-only as before. A changed setting applies to the next run.

A project does not choose the program that gets the access: variables that decide which code runs, such as `PATH`, `LD_PRELOAD` or `BASH_ENV` in its `.env` file, are not passed on to such a run, and the output window names those left out. The exception is `openocd`: it runs any configuration script it finds in the project, not only `openocd.cfg`, and such a script can start other programs. Leave the setting off for a project you do not trust.

## Linux

1. Give your user access to the board with the udev rules of the programmer. openFPGALoader describes its own under [Udev rules](https://trabucayre.github.io/openFPGALoader/guide/install.html#udev-rules). A container gets your user and your groups, so a rule for a group such as `plugdev` works once you are a member and have logged in again; OneWare Studio has to be started after that. A rootless engine passes no groups: there the rule has to give the board to your user, as `TAG+="uaccess"` does in the file `70-openfpgaloader.rules`.
2. Turn on **USB Access for Programmers**.
3. Under **Binary Management > Execution Strategy**, switch `openFPGALoader` to `DockerExecutionStrategy`.
4. Plug in the board and program it from OneWare Studio.

On a system with SELinux, such as Fedora, the policy can deny the access. Podman names the command that allows containers to use devices: `sudo setsebool -P container_use_devices=true`.

## macOS with OrbStack

OrbStack passes USB devices to containers from release 2.2.0 on ([USB devices](https://docs.orbstack.dev/features/usb)). Docker Desktop has no direct way ([FAQ](https://docs.docker.com/desktop/troubleshoot-and-support/faqs/general/)).

1. Find the board with `orb usb list` and attach it with `orb usb attach <id>`, or use the **Devices** tab of OrbStack. Also attach a board that OrbStack shares as a serial port already: a programmer needs the USB device itself. macOS cannot use the board until `orb usb detach <id>`.
2. Continue with steps 2 to 4 of Linux.

## Windows with usbipd

> [!IMPORTANT]
> These steps follow the documentation of [WSL](https://learn.microsoft.com/windows/wsl/connect-usb) and usbipd-win. They have not been tested with this extension.

1. Install usbipd-win: `winget install --interactive --exact dorssel.usbipd-win`.
2. In a PowerShell with administrator rights, find the board with `usbipd list` and share it once with `usbipd bind --busid <busid>`.
3. With a WSL window open, attach it: `usbipd attach --wsl --busid <busid>`. Windows cannot use the board until `usbipd detach --busid <busid>`. The Linux kernel lets root alone open the new device node (mode 0600); only a running udev in the WSL distribution, whose [rules](https://github.com/dorssel/usbipd-win/wiki/WSL-support#udev) have to be in place before you attach the board, opens it to the group root (0664), which the container joins.
4. Continue with steps 2 to 4 of Linux. The engine has to run in WSL 2, as Docker Desktop does with its WSL 2 backend.

## When It Fails

| Message | Meaning |
| ------- | ------- |
| `There is no USB bus where the container engine runs` | The machine or the virtual machine of the engine has no `/dev/bus/usb`. Attach the board there first |
| `unable to open ftdi device: -3 (device not found)` | The programmer found no matching device. The board is not attached where the engine runs, it needs its own `-b` or `-c` option, or **USB Access for Programmers** is off. A rootful Podman in a virtual machine or on another machine ends here too when it has no USB bus, since it creates an empty `/dev/bus/usb` |
| `unable to open ftdi device: -4 (usb_open() failed)` | The board is there, but your user may not open it. Check the udev rules and your groups |

To check the access without OneWare Studio, run the programmer in a terminal the way the extension does. Put the options of your system in the place of `OPTIONS`:

```bash
docker run --rm --cap-drop ALL --security-opt no-new-privileges:true OPTIONS --mount 'type=bind,source=/dev/bus/usb,target=/dev/bus/usb' -e HOME=/tmp fentwums/oss-cad-suite:latest openFPGALoader --detect
```

| System | `OPTIONS` |
| ------ | --------- |
| Linux | `--user $(id -u):$(id -g) $(printf -- '--group-add %s ' $(id -G)) --device-cgroup-rule 'c 189:* rw'` |
| Linux with a rootless engine, such as Podman without `sudo` | `--user 0:0` |
| macOS and Windows | `--group-add 0 --device-cgroup-rule 'c 189:* rw'` |

After a run in OneWare Studio, **Copy Docker Run** in the Container Dashboard copies the exact command of that run.

[Limitations](limitations.md#usb-access) lists what the setting does not cover.
