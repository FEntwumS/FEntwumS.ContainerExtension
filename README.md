# OneWare Container Extension

[![Build](https://github.com/FEntwumS/FEntwumS.ContainerExtension/actions/workflows/dotnet.yml/badge.svg)](https://github.com/FEntwumS/FEntwumS.ContainerExtension/actions/workflows/dotnet.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](License.md)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
[![DOI](https://zenodo.org/badge/DOI/10.5281/zenodo.25451628.svg)](https://doi.org/10.5281/zenodo.25451628)

A [OneWare Studio](https://github.com/one-ware/OneWare) extension that runs the open-source FPGA toolchains
of the [OSS CAD Suite](https://github.com/YosysHQ/oss-cad-suite-build) (GHDL, Yosys, nextpnr, gmpack, Icarus,
Verilator, SymbiYosys) inside Docker or Podman containers without changing the user's workflow.
It implements OneWare Studio's tool-execution strategy interface, mounts the project into a container,
runs the tool there with its path arguments mapped into the container, and streams the output back to
the IDE. No toolchain has to be installed on the host: the tools run in a container whose image fixes their
versions.

Developed as part of the Master's thesis *Design and Implementation of a Modular Architecture for the
Transparent Integration of Containerized Execution Environments for Heterogeneous Open-Source Binaries in
OneWare Studio* by Mert Torun at TH Köln (2026), openly available at
[https://doi.org/10.57683/EPUB-3597](https://doi.org/10.57683/EPUB-3597). The code has changed since the
thesis was submitted.

![Project icon: a container ship on blue water carrying stacks of colored shipping containers and a dark tile with the letter E](Icon.svg)

## Installation

- **From OneWare Studio:** open Extras > Extensions, search for "Container Extension", and install;
  the Container Dashboard's tab and menu entry appear right after the install. If the search finds
  nothing, add the extension's manifest as a package source first; the
  [getting-started guide](docs/articles/getting-started.md) gives the link. The plugin ships as a managed
  `net10.0` assembly; OneWare provides the runtime.
- **Side-load a local build:** build the plugin and copy it into OneWare Studio's plugin folder
  (`~/OneWareStudio/Packages/Plugins/` on Linux and macOS). [Local test](CONTRIBUTING.md#local-test)
  gives the steps, the folder on Windows included.

OneWare Studio 1.0.45 or later is required; the plugin is built against OneWare.Essentials 1.0.45 and
implements the tool-execution strategy interface that OneWare introduced in 1.0.40. A running container
engine (Docker, Podman, OrbStack, or Colima) is required for containerized execution. By default, containerized runs use the toolchain image
`fentwums/oss-cad-suite:latest`, which is not published to any registry: build it once with Build Local Image in the
Container Dashboard, or with [`docker/build_oss_cad_suite.sh`](docker/build_oss_cad_suite.sh).

## Repository layout

Each of `src/`, `tests/` and `docker/` has its own README with the details; this table is the overview.

| Path | Contents |
| --- | --- |
| [`src/`](src/README.md) | The plugin assemblies. `ContainerExtension` is the core: `IToolExecutionStrategy`/`DockerExecutionStrategy`, the registry client, settings, telemetry, and the Avalonia Container Dashboard (`net10.0`, `IsAotCompatible`, source-generated JSON and regex). |
| [`tests/`](tests/README.md) | `ContainerExtension.UnitTests` (xUnit: validators, command building, path mapping, telemetry, registry parsing, SSRF guards, plus gated container E2E). |
| [`docker/`](docker/README.md) | Build inputs for the hardened `fentwums/oss-cad-suite` toolchain image: the digest-pinned `Dockerfile`, `build_oss_cad_suite.sh`, and `pull_all_images.sh`. |
| [`docs/`](docs/articles) | DocFX site sources: prose guides under `articles/` and the generated API reference. See [Documentation](#documentation) to build and view the HTML. |

The runtime design (the execution-strategy integration, the container lifecycle, the hybrid fallback) is summarized under
[Execution model](#execution-model) and detailed in [docs/articles/architecture.md](docs/articles/architecture.md).

## Execution model

The plugin coordinates execution through a hybrid strategy:

```mermaid
---
config:
  flowchart:
    wrappingWidth: 400
---
flowchart TD
    A[OneWare runs an FPGA tool] -->|dispatches to the selected<br/>IToolExecutionStrategy| B[DockerExecutionStrategy]
    B --> C{Container engine<br/>reachable?}
    C -->|yes| D[Resolve image<br/>env var → per-call → per-tool →<br/>plugin → default → built-in fallback]
    D --> E[Map project into /workspace<br/>host UID/GID via --user,<br/>root on a rootless runtime,<br/>image user on Windows<br/>cap-drop ALL, no-new-privileges<br/>PID cap]
    E --> F[Run the tool<br/>in the container<br/>tini as PID 1]
    C -->|no, native fallback enabled| G[Run the tool<br/>from the host PATH]
    C -->|no, fallback disabled| H[Fail: daemon<br/>unreachable]
    F --> I[Stream stdout/stderr to the IDE<br/>with the tool's exit code]
    G --> I
    I --> J[Record JSON Lines telemetry<br/>at the configured level]
```

- **Containerized (opt-in per tool):** each tool's *Execution Strategy* setting defaults to native; selecting
  the Docker strategy routes that tool through a container, which runs the toolchain image (built once with
  Build Local Image; other images are pulled as the Image Pull Policy says). On a rootful runtime the container
  process runs as the host UID/GID via `--user`, so output files are not root-owned. On a rootless
  runtime the container runs as root (`--user 0:0`), which the runtime's user namespace maps to the host
  user who started it, so output files belong to that user. On Windows hosts `--user` is left out and the
  image's default user applies, `oneware` in the toolchain image. `tini` runs as PID 1 to reap children and
  forward signals.
- **Native fallback:** if the daemon is unreachable and `Allow Native Fallback` is enabled, the tool is
  located on the host `PATH` and run natively so work is not blocked.
- **Telemetry:** execution records are written as JSON Lines with a configurable level (`Off`,
  `Errors Only`, `Info`, `Verbose`) and retention. See [docs/articles/telemetry.md](docs/articles/telemetry.md).

## Security

- Containers run as the host UID/GID via `--user`. On a rootless runtime they run as root (`--user 0:0`),
  which the runtime's user namespace maps to the host user who started it, so output files belong to that
  user; this root holds no capabilities. On Windows hosts the image's default user applies (`oneware` in
  the toolchain image). `tini` runs as PID 1. Every container
  drops all capabilities (`--cap-drop=ALL`), forbids privilege escalation
  (`--security-opt no-new-privileges`), and caps the task count as a fork-bomb backstop.
- A run inside a project mounts the project folder, the folder that holds the `.fpgaproj` file,
  read-only at `/workspace`, and the tool starts in its working directory below `/workspace`. A tool
  writes only where release 1.2.1 let it write, in its working directory, which is bound a second
  time, writable, for a tool that writes; a top-level `.git` there is bound once more, read-only.
  When the working directory lies below the project folder, `/workspace` names the project folder,
  not the working directory as in release 1.2.1. If a path argument that the extension recognizes as a
  path lies outside the mounted folder, the run fails before the image is pulled.
  [Workspace Access](docs/articles/configuration.md#workspace-access) gives the full rules: which
  folders are never mounted as a project, which arguments count as paths, and how `~`, URLs and GHDL
  library names are handled. This behavior is pinned by an adversarial path-containment test corpus
  that runs in CI.
- A mount deny list rejects binds of critical host paths (`/etc`, `/proc`, `/sys`, `/run`, the Docker
  socket, …) and of folders that contain one, such as `/usr`; on Linux a project on a removable drive
  under `/run/media/`, where udisks2 mounts it, may be bound.
- The registry client uses HTTPS, and plain HTTP only for a registry named as `localhost` or a loopback
  address; it scopes forwarded credentials to the matching host and rejects any other host name that
  resolves to a loopback or internal address (SSRF defense).
- Supply chain: `NuGetAudit`, an SBOM and OIDC build attestations on releases, and CodeQL plus Trivy
  scans in CI. The runtime image pins its base by digest and verifies the toolchain tarball against a
  committed SHA-256 (fail-closed); image integrity is anchored on these committed digests and the
  per-run recorded image digest. Provenance is TLS-trusted, not yet cosign-signed.

## Supported container runtimes

| Runtime | Endpoint | Notes |
| --- | --- | --- |
| Docker | `/var/run/docker.sock`, `~/.docker/run/docker.sock`; on Linux also `~/.docker/desktop/docker.sock` (Docker Desktop) and `/run/user/{uid}/docker.sock` (rootless) | Probed first |
| Podman | `/run/user/{uid}/podman/podman.sock`, podman-machine; on macOS also `$TMPDIR/podman/podman-machine-default-api.sock`, where the default machine listens without `podman-mac-helper` | Rootless. The socket under `$TMPDIR` is probed last and has not been tried with a real Podman machine |
| OrbStack / Colima | per-runtime sockets | Probed via a priority list |
| Rancher Desktop | `~/.rd/docker.sock`, its socket without administrative access | Probed after the others above; not tried with a real Rancher Desktop |
| Custom | `Custom Daemon Socket` setting | Overrides probing |

On Windows the daemon is reached over the named pipe; the connection path is validated before use.

## Building and testing

```bash
git clone https://github.com/FEntwumS/FEntwumS.ContainerExtension.git
cd FEntwumS.ContainerExtension

dotnet format OneWare.ContainerExtension.slnx --verify-no-changes
dotnet build  OneWare.ContainerExtension.slnx -warnaserror -c Release
dotnet test   OneWare.ContainerExtension.slnx -c Release
```

The container E2E tests are skipped in CI (Docker Hub rate limits and image-pull flakiness). What they
need to run locally is listed under [Running the container tests](CONTRIBUTING.md#running-the-container-tests).

## Documentation

Prose guides live under [docs/articles](docs/articles): getting started, configuration, architecture,
telemetry, and limitations. The full site bundles those guides with an API reference
generated from the source by [DocFX](https://dotnet.github.io/docfx/):

```bash
dotnet tool install -g docfx     # once
docfx docs/docfx.json --serve    # build and serve at http://localhost:8080
```

`docfx docs/docfx.json` (omitting `--serve`) regenerates the API metadata and produces the static HTML under
`docs/_site/`. The bare `docfx build` subcommand skips metadata generation, so run the full command above for
a complete site with the API reference.

## Citation

If you use this software, cite it via [CITATION.cff](CITATION.cff). Selected releases are archived at Zenodo under
[https://doi.org/10.5281/zenodo.25451628](https://doi.org/10.5281/zenodo.25451628), a DOI that resolves to the newest
version.

## Author

**Mert Torun, M.Sc.**\
[mtorun0x7cd](https://github.com/mtorun0x7cd) · [mtorun0x7cd.com](https://mtorun0x7cd.com)

## License

[MIT](License.md) © 2025–2026 Mert Torun
