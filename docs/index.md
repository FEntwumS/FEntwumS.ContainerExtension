# OneWare Container Extension

A **OneWare Studio** plugin that enables transparent, containerized execution of FPGA toolchains.

Developed as part of the Master's thesis *Design and Implementation of a Modular Architecture for the Transparent Integration of Containerized Execution Environments for Heterogeneous Open-Source Binaries in OneWare Studio* by **Mert Torun** at TH Köln (2026), openly available at [https://doi.org/10.57683/EPUB-3597](https://doi.org/10.57683/EPUB-3597).

Releases are archived at Zenodo under [https://doi.org/10.5281/zenodo.25451628](https://doi.org/10.5281/zenodo.25451628), a DOI that resolves to the newest version.

## Documentation

- [Getting Started](articles/getting-started.md): Installation, first run, first containerized build
- [Configuration Guide](articles/configuration.md): All settings explained
- [Program a Board from the Container](articles/program-a-board.md): USB access for programmers on Linux, macOS and Windows
- [Graphical Tools on Linux](articles/graphical-tools.md): Windows of GTKWave and nextpnr from the container, by X11
- [Telemetry & Troubleshooting](articles/telemetry.md): Debug execution issues, data protection
- [Architecture Overview](articles/architecture.md): Internal design and component diagram
- [Limitations and Threats to Validity](articles/limitations.md): Scope, known limits, emulation overhead
- [API Reference](api/index.md): Auto-generated from XML doc comments

## Capabilities

| Feature | Description |
| ------- | ----------- |
| Transparent Docker Execution | FPGA tools run inside containers, enabled per tool via the Execution Strategy setting, with no change to the tool-invocation UI |
| Multi-Runtime Support | Auto-detects Docker, Podman, Colima, and OrbStack |
| Execution Telemetry | JSON Lines log with stats, export, and retention |
| Dockable Container Dashboard | Live daemon status, containers, images, disk usage |
| Multi-Architecture | Platform override for Apple Silicon |
| UID/GID Injection | Runs the container as the host UID/GID, so output files are not root-owned. On a rootless runtime it runs as root, which the runtime maps to the host user who started it, so output files belong to that user; on Windows hosts the image's default user applies |
| Copy Docker Run | Copies the `docker run` command of a run, to reproduce it outside the IDE |

## Quick Links

- [GitHub Repository](https://github.com/FEntwumS/FEntwumS.ContainerExtension)
- [MIT License](https://github.com/FEntwumS/FEntwumS.ContainerExtension/blob/main/License.md)
