# docker

Build inputs for the hardened toolchain image the plugin uses by default when a tool is routed to the Docker
strategy (`fentwums/oss-cad-suite`). The image is build-only — produce it locally via *Build Local Image*; it
is not published to a registry. A build downloads about 690 MB of OSS CAD Suite and some Ubuntu packages; the image takes about
3.5 GB on disk, and the build cache of the engine comes on top.

| Path | Description |
| --- | --- |
| `oss-cad-suite/Dockerfile` | Builds the image from a pinned [oss-cad-suite](https://github.com/YosysHQ/oss-cad-suite-build) release. The release tag, date, and a SHA-256 of the downloaded archive are `ARG`s, so the toolchain release is pinned and its download is integrity-checked (fail-closed). The apt layer tracks rolling security updates, so a rebuild is not bit-identical; image identity is anchored on the built image's digest. Adds `tini` as PID 1 and a non-root `oneware` user. |
| `build_oss_cad_suite.sh` | Builds the image for `linux/amd64` on any host, since the upstream ARM64 release carries no GHDL, and runs a Trivy scan. `--no-cache` forces a clean rebuild. |
| `pull_all_images.sh` | Pulls 26 images for offline use: 25 upstream `hdlc/*` toolchain images, of which the plugin names only its fallback `hdlc/ghdl:yosys`, and the digest-pinned Ubuntu base of the `Dockerfile`. |

The release tag is single-sourced in the `Dockerfile` `ARG`s, which `build_oss_cad_suite.sh` reads; the CI
workflow (`.github/workflows/docker-build.yml`) builds and scans the same tag for every push and pull
request into `dev` that changes `docker/` or the workflow, and weekly on a schedule.
