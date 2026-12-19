# Contributing

Contributions are welcome. This document describes how to build, test, and submit changes.

## Branch model

- `main` is the released branch; `dev` is the integration branch. Open pull requests against `dev`.
- Keep changes focused; unrelated cleanups belong in separate pull requests.

## Release flow

1. Branch `release/x.y.z` from `dev` and add one commit, `chore(release): x.y.z`. It sets the version in
   `src/ContainerExtension/ContainerExtension.csproj`, `oneware-extension.json` (together with a new
   entry in its version list that names the minimum OneWare Studio version; the new entry goes at the
   end of the list, which runs oldest first and newest last) and `CITATION.cff` (together with the
   release date), and adds the `CHANGELOG.md` section. The `OneWare.Essentials` floor in
   `Directory.Packages.props` is checked at every release: it stays unless the release needs a newer
   API, and the new entry's `minStudioVersion` follows it (`1.0.45.0` today). Merge the commit into
   `dev` by pull request.
2. Open a pull request from `dev` to `main` titled `Release x.y.z` and merge it with a merge commit.
3. Publish a GitHub release tagged `x.y.z` on the merge commit on `main`, once its checks have passed,
   with release notes for users written from the release's `CHANGELOG.md` section. Publishing runs
   `.github/workflows/publish.yml`, which builds the release archive and its SBOM, attests the archive's
   build provenance and attaches the archive, `compatibility.txt` and the SBOM to the release, and leaves
   the release notes as they are.
4. Leave `dev` where it is. The merge commit on `main` has the same content as `dev`, so `dev` is one
   commit behind `main` and lacks nothing; changes reach `dev` only by pull request, and the next
   release's pull request from `dev` to `main` carries the merge commit along.

## Dependabot security updates

Dependabot opens its version updates against `dev`, as `.github/dependabot.yml` sets. Its security updates
always target the default branch `main`, so they are never merged there: their change is made again on a
branch into `dev`. Because `dependabot.yml` sets `target-branch`, its `ignore` entries do not apply to
security updates either. A security update of a package the OneWare host provides (`OneWare.Essentials`,
`Avalonia`, `Avalonia.Themes.Fluent`, `System.IO.Pipelines`, `Microsoft.Extensions.DependencyInjection`)
is checked against the version the targeted host bundles before it is made.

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
build clean; do not widen the `NoWarn` set in `Directory.Build.props` without a written justification.

Container E2E tests (`tests/ContainerExtension.UnitTests`, marked `[FactIfNoCI]`) are skipped under CI;
[Running the container tests](#running-the-container-tests) lists what they need locally. Mutation testing
is available via `dotnet stryker` (configured through `dotnet-tools.json`).

## Local test

1. Install the .NET SDK that `global.json` pins, 10.0.405 today. The pin has `rollForward: disable`, so
   another patch release fails before the build starts.
2. Build `dev` the way the release does:

   ```bash
   git switch dev && git pull
   dotnet build src/ContainerExtension/ContainerExtension.csproj -c Release -o publish -warnaserror -p:RestoreLockedMode=true
   ```

3. Close OneWare Studio and copy the contents of `publish/` into the plugin folder
   `OneWareStudio/Packages/Plugins/ContainerExtension` in the home folder: `~/OneWareStudio/...` on macOS
   and Linux, `%USERPROFILE%\OneWareStudio\...` on Windows. When `ONEWARE_DIR` is set, the folder lies
   under it instead. Then start OneWare Studio again.
4. Run the tests without the container tests, as CI does:

   ```bash
   GITHUB_ACTIONS=true dotnet test OneWare.ContainerExtension.slnx -c Release
   ```

   With `GITHUB_ACTIONS=true` the tests marked `[FactIfNoCI]` are skipped, so no container engine and no
   fixtures are needed.

## Running the container tests

The container tests start real containers and are skipped under CI. Locally they need four things:

1. A running container engine (Docker, Podman, OrbStack, or Colima).
2. The project's toolchain image `fentwums/oss-cad-suite:latest`. It is on no registry: build it with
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

## Code style

- Follow the existing idiom; `dotnet format` and the in-build analyzers are authoritative.
- Comments explain *why*, not *what*. No banner/divider comments, no narration of the adjacent code.
- Prefer source-generated JSON and regex, and keep the plugin assembly AOT-compatible. The one exception is
  the reflection on Docker.DotNet's private `_streamOpener` field in `DaemonEndpointValidator`, which the
  public API cannot replace (section 5.3.1 of the Master's thesis cited in the README); add no further
  reflection.

## Commit messages

Use conventional-commit style in the imperative mood (`fix:`, `feat:`, `docs:`, `chore:`, `test:`,
`security:`). Keep the subject terse and factual.

## Security

Do not file vulnerabilities as public issues. Follow the private process in
[.github/SECURITY.md](.github/SECURITY.md).
