# OneWare Container Extension

Runs FPGA toolchains inside containers from within OneWare Studio, without changing the user's workflow
or requiring a host toolchain install.

## Capabilities

- **Unprivileged execution:** on a rootful runtime the container process runs as the host user's UID/GID
  via `--user`, so container output is not root-owned. On a rootless runtime it runs as root inside the
  user namespace (`--user 0:0`), which the runtime maps to the unprivileged host user who started it, so
  the output belongs to that user. All capabilities are dropped either way. On Windows hosts, where
  `--user` is omitted, the image's default user applies, `oneware` in the toolchain image.
  `tini` runs as PID 1 to reap children and forward signals.
- **Hybrid execution:** runs GHDL, Yosys, nextpnr, gmpack, Icarus, Verilator, and SymbiYosys in a
  container, with path and script mapping; with Allow Native Fallback turned on, runs the host's own tool
  when the daemon is offline.
- **Multi-runtime detection:** detects Docker, Podman, Colima, and OrbStack, with retry.
- **Execution telemetry:** JSON Lines log with statistics, export, the image digest of each run, and a
  per-execution **Copy Docker Run** command.
- **Container Dashboard:** live container, image, and daemon status.
- **Orphan cleanup:** running containers are stopped when the IDE closes; stopped ones left behind,
  for instance by a crash, are removed at the next start.
- **Supply chain:** a digest-pinned base image, a checksum-verified toolchain archive, an SBOM and OIDC
  build attestations on releases, and CodeQL and Trivy scans in CI.

## Getting started

1. Install via Extras > Extensions in OneWare Studio.
2. Ensure a container engine (Docker, Podman, OrbStack, or Colima) is running.
3. Build the toolchain image once: open View > Tool Windows > Container Dashboard, choose Build Local
   Image and click Build. The image is not published to any registry, so it cannot be pulled.
4. Open Extras > Settings > Binary Management > Container Engine to configure the extension.
5. Under Binary Management > Execution Strategy, select `DockerExecutionStrategy` for each tool that
   should run in a container.

Developed by Mert Torun as part of a Master's thesis at TH Köln (2026), openly available at
[https://doi.org/10.57683/EPUB-3597](https://doi.org/10.57683/EPUB-3597).

Selected releases are archived at Zenodo under
[https://doi.org/10.5281/zenodo.25451628](https://doi.org/10.5281/zenodo.25451628), a DOI that resolves
to the newest version.

## Author

**Mert Torun, M.Sc.**  
[mtorun0x7cd](https://github.com/mtorun0x7cd) · [mtorun0x7cd.com](https://mtorun0x7cd.com)
