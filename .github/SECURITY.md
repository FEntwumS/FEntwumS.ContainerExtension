# Security Policy

## Supported Versions

| Version | Supported | Verified |
| ------- | --------- | -------- |
| 1.2.x   | Yes       | Yes      |
| < 1.2   | No        | Yes      |

Fixes, security fixes included, ship in the next patch release of the current minor line; earlier lines receive no backports, so upgrade to the latest release. Verified means the release archive carries SLSA build provenance, which `gh attestation verify ContainerExtension_<version>_all.zip -R FEntwumS/FEntwumS.ContainerExtension` checks.

## Secure Infrastructure

This project executes user-specified FPGA toolchains inside Docker or Podman containers. Its security measures:

- **SLSA build provenance (L2)** for the published release archive (the release zip is the attestation subject).
- **Deterministic builds**, so that binary outputs can be verified and reproduced.
- **Unprivileged container execution**: on rootful runtimes the tool runs as the host user's UID and GID; on rootless runtimes it runs as root inside the user namespace, which the runtime maps to the unprivileged host user who started it; on Windows hosts the image's default user applies. All capabilities are dropped either way.
- **Static analysis** enforced through GitHub CodeQL and Trivy.

## Reporting a Vulnerability

If you discover a security vulnerability, please report it privately instead of opening a public issue: through [GitHub's private vulnerability reporting](https://github.com/FEntwumS/FEntwumS.ContainerExtension/security/advisories/new), or by emailing **<info@mtorun0x7cd.com>**.

You should receive an acknowledgement within **48 hours**. Critical issues affecting container isolation or credential exposure are fixed first, in a patch release.

## Scope & Threat Model

Security-relevant areas in scope include:

- **Container escape**: Any bypass of the container sandbox boundary through extension mounts or configuration.
- **Credential leakage**: Exposure of host environment variables, SSH keys, or socket paths through telemetry or logs.
- **Path traversal**: Workspace mount injection that accesses files outside the active project directory.
- **Zombie process exhaustion**: Unreaped child processes exhausting the host's PID limit.

Three settings deliberately relax the isolation boundary. They are disabled by default, and a bypass reached through them is not a vulnerability:

- **Allow Native Fallback**: Runs the tool directly on the host when no container engine is reachable, bypassing container isolation by design.
- **USB Access for Programmers**: Gives openFPGALoader, iceprog, openocd, dfu-util, fujprog and ujprog the USB bus of the machine the engine runs on, so they can read and write every USB device there that the user may open, not the board alone. openocd also runs configuration scripts of the project, which can start other programs with the same access.
- **Display Access for Graphical Tools**: On Linux, passes the current X11 display to GTKWave and to nextpnr with `--gui`. A program with access to X11 can read the keys typed into other X11 windows, and see and control these windows. Variables of the project's `.env` file that decide which code runs, such as `LD_PRELOAD`, `GTK_MODULES` or `HOME`, are not passed to such a run. A GTKWave save file of the project can still start programs, which then have the same access. The window of nextpnr also runs Python modules of the project folder, such as `rlcompleter.py`, with that access.

Issues related to host-side Docker daemon misconfiguration (e.g., exposing unauthenticated TCP sockets) or zero-day vulnerabilities in the EDA tools themselves (e.g., buffer overflows in `yosys`) are outside the scope of this project, unless they enable a container escape.
