# Contributing

Contributions are welcome. This document describes how to build, test, and submit changes.

## Branch model

- `main` is the release branch; `dev` is the integration branch. Open pull requests against `dev`.
- Keep changes focused; unrelated cleanups belong in separate pull requests.

## Release flow

1. Move the pin of the toolchain image to the newest OSS CAD Suite release, in a commit of its own that
   reaches `dev` before the release commit or with it: `RELEASE_TAG`, `RELEASE_DATE` and
   `OSS_CAD_SUITE_SHA256` in `docker/oss-cad-suite/Dockerfile`, with the SHA-256 that GitHub reports as
   the digest of the `linux-x64` asset. Build the image and run its tools before the commit.
   `docs/articles/limitations.md` lists the program names of OneWare Studio that the image does not carry,
   compared with one release of the suite and one of OneWare Studio: compare the newest and name both
   there.
2. Branch `release/x.y.z` from `dev` and add one commit, `chore(release): x.y.z`. It sets the version in
   `src/ContainerExtension/ContainerExtension.csproj`, `oneware-extension.json` and `CITATION.cff`, sets
   the release date in `CITATION.cff`, adds a new entry to the version list of `oneware-extension.json`
   that names the minimum OneWare Studio version, and adds the `CHANGELOG.md` section. The version list
   runs oldest first and newest last, so the new entry goes at the end. The `OneWare.Essentials` floor in
   `Directory.Packages.props` is checked at every release: it stays unless the release needs a newer
   API, and the new entry's `minStudioVersion` follows it (`1.0.45.0` today). Merge the commit into
   `dev` by pull request.
3. Open a pull request from `dev` to `main` titled `Release x.y.z` and merge it with a merge commit.
4. Publish a GitHub release tagged `x.y.z` on the merge commit on `main`, once its checks have passed,
   with release notes for users written from the release's `CHANGELOG.md` section. Publishing runs
   `.github/workflows/publish.yml`, which builds the release archive and its SBOM, attests the archive's
   build provenance, attaches the archive, `compatibility.txt` and the SBOM to the release, and leaves
   the release notes unchanged.
5. Leave `dev` where it is. The merge commit on `main` has the same content as `dev`, so `dev` is one
   commit behind `main` and lacks nothing; changes reach `dev` only by pull request.
6. To archive the release at Zenodo, upload the source archive of its tag there by hand as a new version
   of the existing record, since the repository is not linked to Zenodo:

   ```bash
   git archive --format=zip --prefix=FEntwumS.ContainerExtension-x.y.z/ -o FEntwumS.ContainerExtension-x.y.z.zip x.y.z
   ```

   Nothing in the repository changes afterwards: `CITATION.cff` and the readmes name only the DOI that
   leads to the newest version.

## Dependabot security updates

Dependabot opens its version updates against `dev`, as `.github/dependabot.yml` sets. Its security updates
always target the default branch of the repository, which is `dev` as well, so both are merged the same
way. Because `dependabot.yml` sets `target-branch`, its `ignore` entries do not apply to security updates:
one of a package the OneWare host provides (`OneWare.Essentials`, `Avalonia`, `Avalonia.Themes.Fluent`,
`System.IO.Pipelines`, `Microsoft.Extensions.DependencyInjection`) is checked against the version the
targeted host bundles before it is merged.

## Prerequisites

- .NET SDK 10 (see `global.json` for the pinned version).
- A container engine (Docker, Podman, OrbStack, or Colima) for the gated E2E tests.

## Build and test

```bash
dotnet format OneWare.ContainerExtension.slnx --verify-no-changes
dotnet build  OneWare.ContainerExtension.slnx -warnaserror -c Release
dotnet test   OneWare.ContainerExtension.slnx -c Release
```

The build treats warnings as errors and runs the full analyzer set (`AnalysisMode=All`). A change must
build cleanly; do not widen the `NoWarn` set in `Directory.Build.props` without a written justification.

Container E2E tests (`tests/ContainerExtension.UnitTests`, marked `[FactIfNoCI]`) are skipped in CI;
[Running the container tests](#running-the-container-tests) lists what they need locally. Mutation testing
is available via `dotnet stryker` (configured through `dotnet-tools.json`).

## Local test

1. Install the .NET SDK that `global.json` pins, 10.0.405 today. The pin has `rollForward: disable`, so
   with any other SDK patch release the build fails before it starts.
2. Build `dev` the way the release does:

   ```bash
   git switch dev && git pull
   dotnet build src/ContainerExtension/ContainerExtension.csproj -c Release -o publish -warnaserror -p:RestoreLockedMode=true
   ```

3. Close OneWare Studio and copy the contents of `publish/` into the plugin folder
   `OneWareStudio/Packages/Plugins/ContainerExtension` in the home folder: `~/OneWareStudio/...` on macOS
   and Linux, `%USERPROFILE%\OneWareStudio\...` on Windows. When `ONEWARE_DIR` is set, the folder is
   `$ONEWARE_DIR/Packages/Plugins/ContainerExtension` instead. Then start OneWare Studio again.
4. Run the tests without the container tests, as CI does:

   ```bash
   GITHUB_ACTIONS=true dotnet test OneWare.ContainerExtension.slnx -c Release
   ```

   With `GITHUB_ACTIONS=true` the tests marked `[FactIfNoCI]` are skipped, so no container engine and no
   fixtures are needed.

## Running the container tests

The container tests start real containers and are skipped in CI. Locally they need four things:

1. A running container engine (Docker, Podman, OrbStack, or Colima).
2. The project's toolchain image `fentwums/oss-cad-suite:latest`. It is not published to any registry: build it with
   Build Local Image in the Container Dashboard or with `docker/build_oss_cad_suite.sh`. The `hdlc/*`
   images some tests use are pulled on their first run.
3. The HDL fixtures, which live in `evaluation/integration/` of the
   [thesis repository](https://github.com/mtorun0x7cd/thesis-fentwums-container-extension). Copy that folder
   to a place outside this repository and point `CONTAINER_EXTENSION_LOCAL_TESTS` at the copy.
4. The intermediate files of the place-and-route tests (`*.json`, `*.asc`, `*.config`). Run `run_all.sh`
   once in the copy; it builds them with the toolchain image. Use a copy, since `run_all.sh` writes into the
   fixture folders.

```bash
export CONTAINER_EXTENSION_LOCAL_TESTS=/path/to/the/copy
dotnet test OneWare.ContainerExtension.slnx -c Release
```

Without the fixtures, the tests that need them fail instead of being skipped.

On a Mac with an Apple chip, pull the `hdlc/*` images of the tests before the first run. They are published
for `linux/amd64` alone, so a pull that names no platform can find no build for the Mac's own processor, and
the tests that use the image then fail:

```bash
for image in formal:latest ghdl:yosys iverilog:latest nextpnr:latest verilator:latest; do
  docker pull --platform linux/amd64 "hdlc/$image"
done
```

## Code style

- Follow the existing idiom; `dotnet format` and the in-build analyzers are authoritative.
- Comments explain *why*, not *what*. No banner/divider comments, no narration of the adjacent code.
- Prefer source-generated JSON and regex, and keep the plugin assembly AOT-compatible. The one exception is
  the reflection on Docker.DotNet's private `_streamOpener` field in `DaemonEndpointValidator`, which the
  public API cannot replace (section 5.3.1 of the Master's thesis cited in the README); add no further
  reflection.

## Commit messages

Use the Conventional Commits style in the imperative mood (`fix:`, `feat:`, `docs:`, `chore:`, `test:`,
`security:`). Keep the subject terse and factual.

## Security

Do not file vulnerabilities as public issues. Follow the private process in
[.github/SECURITY.md](.github/SECURITY.md).
