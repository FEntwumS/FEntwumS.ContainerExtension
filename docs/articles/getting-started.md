# Getting Started

Installation, configuration, and a first containerized build with the Container Extension for OneWare Studio.

## Prerequisites

- [OneWare Studio](https://one-ware.com/) 1.0.45 or later
- A container runtime:
  - [Docker Desktop](https://www.docker.com/products/docker-desktop/) (recommended)
  - [Podman](https://podman.io/)
  - [Colima](https://github.com/abiosoft/colima) (macOS)
  - [OrbStack](https://orbstack.dev/) (macOS)

## Installation

### From Source

To build the extension from source and install it into OneWare Studio, follow the contributing guide,
under [Local test](https://github.com/FEntwumS/FEntwumS.ContainerExtension/blob/main/CONTRIBUTING.md#local-test).
Its steps build the extension the way the release does and name the plugin folder on macOS, Linux and
Windows.

### From the OneWare Package Manager

1. Open OneWare Studio and choose **Extras > Extensions**.
2. Search for **Container Extension** and click **Install**.
3. The Container Dashboard's tab and menu entry appear right after the install.

If the search finds nothing, first add the manifest link
`https://raw.githubusercontent.com/FEntwumS/FEntwumS.ContainerExtension/main/oneware-extension.json` to
**Custom Package Sources** under **Settings > Package Manager > Sources**.

## First Run

1. **Launch OneWare Studio**: The plugin loads automatically
2. **Health Check**: On startup, the extension verifies Docker daemon connectivity in the background. If the daemon starts only after OneWare Studio, the next run or refresh of the dashboard connects to it, without a restart
3. **Open the Dashboard**: Choose **View > Tool Windows > Container Dashboard** (or run the *Container Dashboard* command). It opens as a right-pinned dockable panel with a whale icon
4. **Verify Connection**: The dashboard shows daemon health, Docker version, and OS info

## Your First Containerized Build

1. Open an FPGA project in OneWare Studio (e.g., a VHDL project)
2. Build the toolchain image once: in the Container Dashboard, choose **Build Local Image**, keep the pinned
   version and click **Build**. The build runs in OneWare's terminal and produces
   `fentwums/oss-cad-suite:latest`, the default image for all tools; it is not published to any registry, so it cannot be pulled.
   The build downloads about 690 MB, and the image takes about 3.6 GB on disk; the build cache of the engine comes on top.
   A line in the dashboard says when the build is complete or has failed; a build or a pull that takes longer than 3 hours is stopped
3. Under **Extras > Settings > Binary Management > Execution Strategy**, switch the tool from `NativeExecutionStrategy` to `DockerExecutionStrategy` (OneWare lists the raw strategy keys)
4. Run the tool (e.g., GHDL Analyze). The extension will:
   - Pull the tool's image if it comes from a registry and is not cached yet
   - Mount your project directory, the folder with the `.fpgaproj` file, read-only at `/workspace` and
     start the tool in its working directory there. As in release 1.2.1, only that working directory is
     writable, and only for a tool that writes. If a path argument that the extension recognizes as a
     path lies outside the mounted folder, the run fails with an error that names it.
     [Workspace Access](configuration.md#workspace-access) gives the full rules
   - Execute the tool inside the container
   - Stream output back to the IDE
5. The Container Dashboard's **Execution History** section lists the runs that failed or were cancelled. To
   see successful runs there as well, choose **Configure Settings...** in the dashboard and set **Log Level** to
   `Info` before the run; the default level, `Errors Only`, does not record them

## Dashboard Features

The Container Dashboard provides:

| Section | Description |
| ------- | ----------- |
| **Quick Actions** | One-click buttons that switch all tools to Docker or back to native, copy the `docker run` command, pull, build and prune images, and test the engine. Those that need the daemon are disabled while it is offline |
| **Connection Status** | Daemon health, Docker version, OS, CPU/RAM info |
| **Containers** | Live container list with stop/remove/view-logs buttons |
| **Images & Disk** | Cached images with sizes, reclaimable space indicator |
| **Active Configuration** | Snapshot of the active Container Engine settings, all but Custom Daemon Socket |
| **Execution History** | Up to 50 telemetry entries with timing and exit codes |

## Next Steps

- [Configuration Guide](configuration.md): Fine-tune all 18 settings
- [Telemetry & Troubleshooting](telemetry.md): Debug execution issues
- [Architecture Overview](architecture.md): Understand the internal design
