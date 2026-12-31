# Telemetry & Troubleshooting

## Execution Telemetry

Tool executions, in a container or through the native fallback, are recorded as JSON Lines entries in
`~/.oneware/container_telemetry.jsonl`. The **Log Level** setting decides which: at the default
`Errors Only`, a run that fails, reports an error or is cancelled; at `Info` and `Verbose`, every run; at
`Off`, none.

### Entry Format

```json
{
  "ts": "2026-03-21T09:45:12.345Z",
  "image": "hdlc/ghdl:yosys",
  "image_digest": "sha256:abc123...",
  "tool": "ghdl",
  "duration_s": 4.23,
  "exit": 0,
  "docker_run": "docker run --rm --name containerextension-ghdl-094508123-1-1a2b3c4d --user 501:20 -v ~/project:/workspace -w /workspace --init --cap-drop ALL --security-opt no-new-privileges:true --pids-limit 4096 -e 'HOME=********' hdlc/ghdl:yosys ghdl -a test.vhd",
  "peak_mem": 536870912,
  "max_cpu": 89.2
}
```

| Field | Description |
| ----- | ----------- |
| `ts` | ISO 8601 UTC timestamp |
| `image` | Docker image used |
| `image_digest` | SHA-256 digest of the image at its registry, by which the same image can be pulled on every machine; for an image without one, such as one built on this machine in Docker's classic image store, `local:` and its ID, which this engine alone knows. Entries of release 1.2.10 and earlier have the key `digest` instead, which the extension no longer reads, since 1.2.9 and earlier wrote the ID of the image there |
| `tool` | Tool name (e.g., ghdl, yosys, nextpnr) |
| `duration_s` | Wall-clock execution time in seconds |
| `exit` | Container exit code (0 = success) |
| `cancelled` | Present and `true` if the user cancelled the execution |
| `docker_run` | Reconstructed CLI command for debugging |
| `peak_mem` | Peak container memory usage in bytes (absent if unavailable) |
| `max_cpu` | Maximum CPU usage percentage during execution (absent if unavailable) |
| `oom` | Present and `true` if the OOM killer stopped the container |
| `error_msg` | Present if the execution failed: its error message, redacted |

### Dashboard Telemetry

The Container Dashboard's **Execution History** section shows up to 50 entries with:

- Color-coded exit status (green = success, red = failure, yellow = cancelled)
- Execution timing
- The number of recorded runs, their average duration and, at the log levels `Info` and `Verbose`, the share of successful runs; `Errors Only` records none of these
- One-click **Copy Docker Run** for reproducing issues outside the IDE
- **Pin**, which copies the image of a run with its digest, a reference to exactly this image; an entry without a digest of its registry, of the locally built toolchain image or of a run on the host has none. Docker's containerd image store lists a digest for an image built on this machine too, so there such an image has **Pin** although no registry knows it

### Telemetry Management

- **Export**: Click **Export Telemetry** in the dashboard to save a copy
- **Clear**: Click **Clear Recents** to delete all entries
- **Retention**: Configure it with the **Telemetry Retention** setting (None/25/50/100/250/500/1000/Unlimited); a log over 10 MiB is cut to its newest 200 entries, one over 50 MiB to its newest 50, whatever the setting

## Troubleshooting

### Docker Daemon Not Detected

**Symptoms**: "Daemon not reachable" in the dashboard, red connection status.

On Windows, a run without Docker Desktop fails with `No process serves the Docker named pipe 'docker_engine'`. With **Bypass Named Pipe Security Check** on, as by default, it fails with `TimeoutException: The operation has timed out.` and a hint to start Docker Desktop.

**Solutions**:

1. Ensure Docker Desktop (or Podman/Colima/OrbStack) is **running**
2. Check the socket:

   ```bash
   # macOS/Linux
   ls -la /var/run/docker.sock

   # Or check Colima
   ls -la ~/.colima/default/docker.sock

   # Or check Rancher Desktop without administrative access
   ls -la ~/.rd/docker.sock

   # Or check a Podman machine on macOS without podman-mac-helper
   ls -la "$TMPDIR/podman/podman-machine-default-api.sock"
   ```

   The last two are found by the extension as well, which has not been tried with a real Rancher Desktop or Podman machine.

3. If using a custom socket, set it in the **Custom Daemon Socket** setting (e.g., `unix:///path/to/docker.sock`)

### Image Pull Fails

**Symptoms**: "Failed to pull image" error during tool execution, or a warning that a pull failed.

**Solutions**:

1. Check internet connectivity
2. Verify the image name is correct: `docker pull hdlc/ghdl:yosys`
3. A run does not use the login of `docker login`. For an image of a private registry, run `docker login`
   and then **Pull Image** in the Container Dashboard, which pulls the Default Toolchain Image, or
   `docker pull <image>` for the image of a single tool (see
   [Limitations](limitations.md#a-run-does-not-log-in-to-a-registry))
4. Try setting **Image Pull Policy** to `always` to force a fresh pull of a registry image; the build-only
   default image is never pulled, so rebuild it with Build Local Image instead

### Apple Silicon Compatibility

**Symptoms**: `exec format error` when running x86_64 tools on ARM64.

**Solutions**:

1. Set **Image Platform** to `linux/amd64` in settings
2. Ensure Rosetta 2 is installed: `softwareupdate --install-rosetta`
3. In Docker Desktop, enable "Use Rosetta for x86_64/amd64 emulation"

### Container Runs Out of Memory

**Symptoms**: Container killed with exit code 137 (OOM killer). When the engine reports the cause, the line with the exit code says that a process of the run was killed for lack of memory and names the **Memory Limit** in force.

**Solutions**:

1. Increase **Memory Limit** in settings, if one is set
2. Check Docker Desktop's resource allocation
3. Close other memory-intensive applications

### Reproducing Issues Outside the IDE

Use the **Copy Docker Run** feature:

1. Open the Container Dashboard
2. Find the failed execution in **Execution History**
3. Click the copy button to get the `docker run` command of that run
4. Paste and run it in your terminal for debugging

The command starts the container the run started: the same mounts, working directory, user, limits,
hardening flags (`--cap-drop ALL`, `--security-opt no-new-privileges:true`, `--pids-limit`), published
and exposed ports and labels, with every word quoted for the shell of the host, a POSIX shell (sh, bash,
zsh) on macOS and Linux and PowerShell 7.3 or later on Windows. It leaves out the extension's own label,
so the cleanup at the next start does not remove a container started from the copy. The copy of a run
from this session carries the real environment values; the history of an earlier session holds only the
command as the log keeps it, with `********` in place of each value and the redactions listed under
[Redaction before persistence](#redaction-before-persistence), such as `~` for the home directory, all
to be filled in before it runs. Before the first run of a session, **Copy Docker Run** in Quick Settings
copies a template built from the settings instead, with `<tool>` and `<args>` to fill in.

```bash
# Example copied command (macOS):
docker run --rm --name containerextension-ghdl-143012345-1-1a2b3c4d --user 501:20 \
  -v /path/to/project:/workspace -w /workspace --init \
  --cap-drop ALL --security-opt no-new-privileges:true --pids-limit 4096 \
  -e HOME=/tmp \
  hdlc/ghdl:yosys \
  ghdl -a --std=08 test.vhd
```

### Orphan Containers After IDE Crash

The extension automatically cleans up dangling containers when the IDE process exits (through an `AppDomain.ProcessExit` handler). After a crash, with **Auto-Remove Containers** on, it removes the stopped containers that remain at its next start. It removes only its own: every container it creates carries the label `io.github.fentwums.container-extension=true`, and the name must start with the **Container Name Prefix** unless that is empty. The anonymous volumes of a container are removed with it. To find or remove them by hand:

```bash
# List the extension's containers
docker ps -a --filter label=io.github.fentwums.container-extension=true

# Remove them
docker rm -f -v $(docker ps -aq --filter label=io.github.fentwums.container-extension=true)
```

Containers of versions before 1.1.5 carry no label; list them by the prefix with `docker ps -a --filter name=containerextension-`, which also matches containers of other tools whose name contains it.

## Data protection

### Recorded fields

An execution entry (`container_telemetry.jsonl`) carries the fields enumerated in
[Entry Format](#entry-format): timestamp, image reference, image digest, tool name,
duration, exit code, the cancellation flag, the reconstructed `docker run` command,
peak memory, maximum CPU, and the OOM flag; a redacted `error_msg` is appended when the
execution failed. Error entries (`container_errors.jsonl`) carry the originating
component, the action, the exception message, an optional stack trace (recorded only at
the `Verbose` log level), and an optional context string. None of these fields is
designed to hold credentials or identifiers; the free-text fields nonetheless pass
through the redaction pipeline below before they reach disk.

### Redaction before persistence

The `image`, `docker_run`, `error_msg`, and the error-log `act`, `ex_msg`, `stack`, and
`ctx` fields are scrubbed in `ContainerTelemetry.cs` prior to serialization. The
scrubbers, applied in composition by `ScrubSecrets` and `ScrubSensitiveInfo`, remove:

- `KEY=value` secret assignments: any token whose key matches `PASSWORD`, `PWD`,
  `CREDENTIALS`, `AUTH`, `PASS`, `TOKEN`, `SECRET`, or `KEY` has its value replaced with
  `***` (`SecretScrubRegex`);
- inline URI basic-auth credentials: `scheme://user:pass@host` collapses to
  `scheme://***:***@host` (`UriCredentialsRegex`), so tokens embedded in registry or
  daemon URLs never reach the log;
- home paths and the OS username: the user-profile path is rewritten to `~`
  (`ScrubHomePath`, covering both separator forms on Windows) and the account name is
  replaced with `***` at identifier boundaries (a 3-character floor, so a short or common
  account name cannot corrupt unrelated text);
- recognised cloud-provider access keys (`CloudKeyRegex`) and UNC shares
  (`UncShareRegex`);
- bare provider tokens and bearer credentials that a `KEY=value` match would miss: GitHub
  PAT/OAuth/installation tokens and Slack tokens (`ProviderTokenRegex`), JSON Web Tokens
  (`JwtRegex`), and PEM private-key blocks (`PemPrivateKeyRegex`);
- internal network identifiers: IPv4 and IPv6 literals and `.local`/`.lan` hostnames are
  replaced with `[REDACTED_NET_ADDR]` (`IpRedactRegex`).

The `Export Telemetry` action applies the same home-path rewrite to the exported copy, so
an exported file does not reintroduce the absolute profile path.

### Locality and retention control

Telemetry is local-only. It is written to `~/.oneware/` and is never transmitted off the
machine; the extension contains no network sink for these records. The user controls
retention through the `Telemetry Retention` setting: selecting `None` sets
`TelemetryOptedOutChecker`, after which `LogExecution` and `TrackError` return before
writing, and any prior on-disk history is **purged** immediately by a settings observer
when `None` is selected (and defensively again on the next read or export); opting out
stops collection and erases the existing history. `Export Telemetry` additionally requires an absolute destination. The numeric
values bound the retained history, and `Clear Recents` truncates both logs on demand. The
default level is privacy-conscious (`Errors Only`, retention `25`).

### At-rest protection

On POSIX systems the backing files are created atomically with mode `0600`
(`CreateAppendStreamOptions` sets `UnixCreateMode` to user read/write), closing the window
between creation under the default umask and a subsequent permission narrowing; the
directory is restricted to `0700` and exports are written `0600`. On Windows,
confidentiality is enforced through the Encrypting File System (`File.Encrypt`) applied to
each log on first materialization. Cross-process writes are serialized by a named mutex
whose identifier embeds a SHA-256 hash of the username rather than the cleartext name, so
the kernel-object name does not disclose the account to other sessions on a shared host.

### GDPR-relevant note

No personal data leaves the machine: collection is confined to the user's profile
directory, the redaction pipeline removes credentials, home paths, usernames, and internal
network addresses before persistence, and the records are never transmitted. The data
subject is the local user, who retains full control over collection (opt-out via
`Telemetry Retention = None`, which stops collection and erases any existing history) and
on-demand truncation (`Clear Recents`). The redaction pipeline's coverage across the secret
classes enumerated above is exercised by the unit test suite (`TelemetryScrubbingTests`).
