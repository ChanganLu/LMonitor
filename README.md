# LMonitor — Multi-server resource monitoring for Windows

**English** | [简体中文](README.zh.md)

A Windows desktop monitor built with C# / .NET 8 and WPF. It discovers and continuously tracks CPU, memory, GPU/VRAM, and disk usage on Linux servers and the local Windows machine.

[![CI](https://github.com/ChanganLu/LMonitor/actions/workflows/ci.yml/badge.svg)](https://github.com/ChanganLu/LMonitor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

- **Low-frequency metrics (`interval >= 10s`)**: batched SSH collection (one session per host, SSH.NET).
- **High-frequency metrics (`interval < 10s`)**: a lightweight Linux Agent deployed on the server pushes samples over gRPC; **never falls back to high-frequency SSH**.
- **Three surfaces**: one-shot CLI checks (JSON), the continuously updated main window, and a desktop floating-ball carousel.
- **Chinese / English UI**: switch instantly from the main window or the configuration editor; the choice is persisted as `app.language`.
- Servers and metrics live in `config.json`; the floating ball uses a separate `floating-ball.json`. Both hot-reload without restarting the process.

The repository implements M1–M7 and has been verified end-to-end against two test servers (addresses and credentials are sanitized).
Acceptance evidence is in [`docs/ACCEPTANCE.md`](docs/ACCEPTANCE.md).

---

## 1. Quick start

### Download Windows x64

Download from [GitHub Releases](https://github.com/ChanganLu/LMonitor/releases):

- `LMonitor-<version>-win-x64.exe`: self-contained single file, about 192.8 MiB, no .NET installation required (recommended);
- `LMonitor-<version>-win-x64-framework-dependent.zip`: about 14.0 MiB compressed (32.8 MiB exe when extracted); requires .NET 8 Desktop Runtime x64;
- `LMonitor-<version>-win-x64-folder.zip`: about 84.7 MiB compressed (198.7 MiB extracted), self-contained folder build for debugging or replacing DLLs;
- `SHA256SUMS.txt`: download verification.

See [`docs/RELEASE.md`](docs/RELEASE.md) for build composition, size rationale, and cross-platform plans.

### Run the packaged build

```powershell
.\dist\Monitor.exe                # main window + tray + floating ball (per floating-ball.json)
.\dist\Monitor.exe --ball         # floating ball only
.\dist\Monitor.exe --once --host example-cpu --metrics cpu,mem,disk:/    # one-shot JSON check
```

`dist\Monitor.exe` is a self-contained single file (including the .NET runtime and the embedded linux-x64 Agent), so no .NET installation is required.
On first launch it creates the following under `%LOCALAPPDATA%\LMonitor\`:

```
config.json            # local machine + two sample servers (192.0.2.x); edit as needed
floating-ball.json
logs\monitor-*.log     # file log (persistent copy of the UI log panel)
hub\hub.pfx            # Agent Hub self-signed TLS certificate (generated automatically)
credentials\<id>.bin   # only for auth.mode=dpapi (DPAPI-encrypted; no plaintext)
agents\linux-x64\monitor-agent  # Agent extracted from the embedded resource (may be overridden)
```

> The sample server addresses use RFC 5737 documentation ranges and do not point to real machines.
> Use the configuration editor (or edit `%LOCALAPPDATA%\LMonitor\config.json` directly) to replace them
> with your host, user, and private-key path.

### Build from source

```powershell
.\scripts\build.ps1                 # build trimmed Agent + publish dist\Monitor.exe (self-contained single file)
.\scripts\release.ps1 -Version 0.9.1 # produce three Windows x64 release assets + SHA256SUMS
.\scripts\build-agent.ps1 -Mode trimmed
dotnet build Monitor.sln
dotnet test tests\Monitor.Tests\Monitor.Tests.csproj
```

`scripts\build-agent.ps1` modes:

| Mode | Output | Notes |
|---|---|---|
| `trimmed` (default) | ~16.7 MiB | Cross-platform trimmed single-file Agent, cross-published on Windows; verified |
| `selfcontained` | ~68 MiB | Untrimmed, most conservative |
| `aot` | ~12 MiB | NativeAOT; **must run on a Linux build machine** (.NET 8 does not support cross-OS AOT) |

`scripts\build.ps1` first builds the Agent into `artifacts\agent\linux-x64`, then publishes `dist\Monitor.exe`
(about 192.8 MiB, including the 16.7 MiB Agent binary). The Agent is embedded through the conditional
`EmbeddedResource` item in `Monitor.Cli.csproj`. `scripts\release.ps1` additionally produces a self-contained
single file, a framework-dependent single file, and a self-contained folder build; see [`docs/RELEASE.md`](docs/RELEASE.md).

---

## 2. Project layout

```
Monitor.sln
├─ src/Monitor.Core          // config models/validation/instance expansion, scheduler, snapshots/ring buffers, alerts, logging, localization
├─ src/Monitor.Parsers       // CPU/memory/disk/GPU parsers, Linux command templates, shared SSH/Agent batch script
├─ src/Monitor.Collectors    // LocalCollector (LibreHardwareMonitor), SshCollector, AgentHub, AgentManager
├─ src/Monitor.Agent         // Linux single-file Agent (gRPC client, unidirectional reporting)
├─ src/Monitor.Ui            // WPF main window, floating ball, tray, configuration editor, Toast
├─ src/Monitor.Cli           // Monitor.exe entry point (CLI + GUI host)
├─ src/Protos/monitor.proto  // Agent protocol (Hello/Frame/Heartbeat)
├─ tests/Monitor.Tests       // xUnit: config contract, parsers, scheduling, history buffers, ball resolution, hot reload, localization
├─ scripts/                  // build.ps1 / release.ps1 / build-agent.ps1 / run-tests.ps1
├─ samples/                  // sample configurations
├─ docs/ACCEPTANCE.md        // measured evidence for the 8 acceptance criteria
└─ artifacts/                // test screenshots and captured logs (local)
```

---

## 3. Core contracts (read before changing behavior)

### 3.1 Instance key

The configuration and runtime layers are separate: each `metric` in `config.json` is a **template** that expands
into one or more `MetricInstance` values. The unique instance key is:

```
(serverId, metricType, selector)
String form: serverId|type|selector   (selector omitted when empty, e.g. clab|cpu)
The local machine always has serverId "local"; server ids may not be "local".
```

- Disk: one instance per `paths` entry; selector is the path.
- GPU: one instance per displayed index; selector is the index string (e.g. `"0"`); collection always queries all GPUs.
- CPU/memory: empty selector.

Scheduling, snapshots, the floating ball, and the CLI all reference the instance key, **never a configuration array index**.

### 3.2 Three orthogonal semantic axes

| Field | Controls | Does not affect |
|---|---|---|
| `enabled` | whether the metric is collected | disabled metrics are neither collected nor displayed |
| `displayMode` | how the main window renders it (line/ring/bar/hidden) | whether it is collected |
| `measure` | GPU dimension (utilization/memory/temperature) or disk dimension (usage/free) | collection; group cards and the ball can switch it |
| `items` in `floating-ball.json` | what the floating ball shows | the main window and collection |

A metric may be `enabled: true` + `displayMode: "hidden"` + referenced by the floating ball: it appears only in the
ball (and CLI output), not in the main window. Code and tests (`BallItem_HiddenMetric_IsValid`) cover this.

A server with `enabled: false` cascades to all its metrics (they are not expanded, collected, or displayed).

### 3.3 Collect all GPUs, display by index

GPU commands always query every GPU (`nvidia-smi` without `-i`; full `rocm-smi --json`).
`gpuIndices` only decides which GPUs the main window and the default ball carousel include. Therefore:

- CLI `--once --metrics gpu:5` outputs only `gpu:5`, while the underlying GPU command still runs once for all GPUs;
- Changing the display range requires no new collection; histories for every GPU keep accumulating in `SnapshotStore`;
- Empty `gpuIndices` = display all GPUs (the loader creates one seed instance for scheduling; the UI adds discovered indices automatically).

Disk `paths` are collection targets (unknown mounts cannot be enumerated); every collected path can be displayed.
Hide one with `displayMode` or by referencing a precise selector in the ball.

### 3.4 Every displayMode maintains history

`line`, `ring`, `bar`, and `hidden` all keep fixed-length ring history:

- `line`: 300 points (`app.historyPoints` is configurable);
- `ring`/`bar`/`hidden`: at most 60 points, but **never 0**;
- Switching displayMode during hot reload only resizes the buffer (`MetricHistory.Resize`); it **does not rebuild or clear** it;
- After switching ring → line, the accumulated curve is immediately visible (acceptance #3; `artifacts/switch-before.png` / `switch-after.png`);
- `measure` (GPU temperature/VRAM, disk free space) changes only the value dimension and uses the same history buffer.

### 3.5 High-frequency metrics require the Agent

**Any server metric with `interval < 10s` is invalid at load time unless its server has `agent.enabled == true`:**

1. `agent` exists but `enabled: false` → automatically set to `true` and a warning is recorded;
2. No `agent` block at all → `agent.enabled: true` is added and a warning is recorded;
3. Agent deployment fails (not writable / noexec / unreachable) → the metric becomes `Blocked`; the main window
   shows "Agent required but deployment failed"; **there is no high-frequency SSH fallback**.

The rule is enforced in both `ConfigValidator` and `Scheduler.ApplyInstances` so hot reload cannot bypass it.
SSH batching serves only metrics with `interval >= 10s`.

### 3.6 GPU track groups and availability alerts

A GPU metric may define one or more **track groups** (`trackGroups`), for example:

```json
"trackGroups": "[0, 1, 2, 3], [4, 5, 6, 7]"
```

`0-3; 4-7` and `[[0,1,2,3],[4,5,6,7]]` are also accepted; an empty string disables tracking.

- "GPU idle" considers **both utilization and VRAM**: utilization `< 10%` and used VRAM `<= 20 MiB`.
  The 20 MiB threshold tolerates gdm/driver allocations (commonly 4 MiB) so a 0%-utilization GPU with a large model
  resident is not misclassified as idle.
- When every GPU in a group has been idle continuously for **5 minutes**, an alert fires; during the same idle period
  it fires again at **15 minutes, 1 hour, 2 hours, and 6 hours**, then every **6 hours** (all measured from the start
  of the idle period).
- Any GPU resuming work, a missing snapshot, or a snapshot older than 2 minutes resets the timer; the next alert starts
  again at 5 minutes.
- Demo data never triggers alerts; alerts use the in-app Toast channel (success is green) and the title `GPU available`.
- Every index in a group must exist in the actual GPU instances/history (discovered GPU histories fill in when
  `gpuIndices` is empty).

### 3.7 GPU collection failure classification

Common `nvidia-smi` failures on GPU servers are shown as **Error** with a specific type prefix:

| Prefix | Typical cause |
|---|---|
| `DriverMismatch` | `Failed to initialize NVML: Driver/library version mismatch`; kernel driver and user-space NVML differ |
| `DeviceUnavailable` | GPU not passed through to a container, GPU lost/busy, cannot communicate with the driver |
| `CommandFailed` | Non-zero exit, permission denied, command not found |
| `ParseError` | Command succeeded but output cannot be parsed |
| `NoOutput` | Command produced no output |

This is a problem with the monitored server's driver/environment, not an Agent or parser bug. The Agent expands the
error to every GPU instance on that server, and the main window shows a red error instead of demo data.

---

## 4. Configuration reference

### 4.1 `config.json`

```jsonc
{
  "local": {
    "enabled": true,
    "metrics": [
      { "type": "cpu",  "enabled": true, "displayMode": "line", "interval": 2 },
      { "type": "mem",  "enabled": true, "displayMode": "line", "interval": 5 },
      { "type": "disk", "enabled": true, "displayMode": "ring", "paths": ["C:\\"], "interval": 60 },
      { "type": "gpu",  "enabled": true, "displayMode": "line", "gpuIndices": [0], "interval": 2 }
    ]
  },
  "servers": [
    {
      "id": "gpu-server",
      "label": "Optional display name",
      "host": "192.0.2.100",              // sample address; replace with your server
      "user": "monitor",
      "port": 22,
      "enabled": true,
      "auth": { "mode": "key", "keyPath": "~/.ssh/id_ed25519" },
      "agent": {
        "enabled": true,
        "path": "~/.monitor-agent",        // default ~/.monitor-agent
        "transport": "grpc",               // grpc only; websocket reserved
        "heartbeatTimeoutSeconds": 30,
        "connect": "auto",                 // auto | direct | tunnel; auto prefers an SSH reverse tunnel
        "binaryPath": null                 // optional: override the Agent binary for this server
      },
      "metrics": [
        { "type": "cpu",  "interval": 5,  "displayMode": "line" },
        { "type": "mem",  "interval": 5,  "displayMode": "line" },
        { "type": "gpu",  "interval": 2,  "displayMode": "line", "vendor": "nvidia", "gpuIndices": [0, 1], "measure": "utilization", "trackGroups": "[0, 1, 2, 3], [4, 5, 6, 7]" },
        { "type": "disk", "interval": 60, "displayMode": "bar", "paths": ["/", "/data"], "measure": "free" }
      ]
    }
  ],
  "ssh": { "batchPerHost": true, "useControlMaster": false, "connectTimeoutSeconds": 10, "commandTimeoutSeconds": 20 },
  "app": {
    "demoMode": false,
    "autoDemoFallback": true,
    "startWithWindows": false,
    "showBallOnStart": true,
    "historyPoints": 300,
    "hubListenPort": 17301,
    "agentBinaryPath": null,
    "theme": "dark",
    "language": "zh"
  }
}
```

#### Metric fields

| Field | Description | Default |
|---|---|---|
| `type` | `cpu` / `mem` / `disk` / `gpu` | required |
| `enabled` | collect or not (does not affect displayMode/ball) | `true` |
| `displayMode` | `line` / `ring` / `bar` / `hidden` | cpu/gpu/mem = `line`, disk = `ring` |
| `measure` | GPU: `utilization` / `memory` / `temperature`; disk: `usage` / `free` | GPU `utilization`, disk `usage` |
| `trackGroups` | GPU track groups such as `"[0,1,2,3], [4,5,6,7]"`; alert when the whole group is idle | empty = no tracking |
| `interval` | seconds; server metrics `< 10` require the Agent | cpu/gpu 2, mem 5, disk 60 |
| `paths` | disk collection targets (list) | required for disk |
| `path` | legacy single path; wrapped into a list with a warning | - |
| `gpuIndices` | GPU **display filter** (does not affect full collection) | empty = display all |
| `gpuIndex` | legacy single index; wrapped with a warning | - |
| `vendor` | `nvidia` / `amd` / `auto` / `none` | remote `nvidia`, local `auto` |
| `command` | custom command; unrecognized output becomes `Unsupported` | - |
| `name` | custom display name | - |
| `warn` / `critical` | percentage thresholds on the primary percentage; in-app Toast + card color | - |

#### Validation and automatic repair

`ConfigValidator.ValidateAndExpand`:

- resolves `~/.ssh/config` aliases (`HostName`/`User`/`Port`/`IdentityFile`);
- unknown type / missing host / duplicate server id / empty disk paths → **Error** (that server/metric is skipped; the configuration editor refuses to save);
- single-value `path`/`gpuIndex`, invalid displayMode, `warn >= critical`, too-small interval, etc. → **Warning** plus automatic repair;
- `interval < 10s` forces `agent.enabled: true` → automatic repair + **Warning**;
- validates `agent.path` syntax at load time; writability/noexec is determined by SSH during deployment.

#### Authentication

`auth.mode`:

- `key`: read `keyPath` (or SSH config `IdentityFile` / `~/.ssh/id_ed25519|id_rsa`); encrypted keys prompt for a passphrase at startup and keep it in memory only;
- `prompt`: ask once at startup with a PasswordBox; memory only;
- `dpapi`: read a DPAPI (CurrentUser) encrypted password from `%LOCALAPPDATA%\LMonitor\credentials\<serverId>.bin`;
  generate it with `Monitor.exe --set-password <serverId>`.

**Plain-text passwords are forbidden in configuration files** (there is no `password` field).

### 4.2 `floating-ball.json`

```json
{
  "enabled": true,
  "position": { "x": 27, "y": 677, "locked": false, "clickThrough": false, "width": 480 },
  "rotation": { "intervalSeconds": 5, "mode": "sequential", "pauseOnHover": true },
  "items": [
    { "kind": "server", "serverId": "gpu-server", "types": ["cpu", "mem", "gpu", "disk"], "gpuMeasure": "utilization", "diskMeasure": "free" },
    { "kind": "metric", "type": "gpu", "serverIds": ["gpu-server", "cpu-only"], "gpuMeasure": "memory" },
    { "kind": "metric", "type": "disk", "serverIds": ["gpu-server"], "diskMeasure": "free", "diskSelectors": ["/", "/data"] }
  ]
}
```

The rectangular ball width comes from `position.width`; height is `width / 4` (about 4:1). Entry width is fixed;
sub-items share it evenly.

- `kind: metric`: **one type** (`type`) + **multiple servers** (`serverIds`);
- `kind: server`: **one server** (`serverId`) + **multiple types** (`types`; empty = all enabled metrics);
- `gpuMeasure`: `utilization` / `memory` / `temperature`; `diskMeasure`: `usage` / `free`;
- `gpuSelectors` / `diskSelectors`: filter GPU indices or disk paths (empty = all);
- **A sub-item is a group**: multiple GPUs on one server merge into **one multi-line chart** (distinct colors instead of a row of tiny charts);
  multiple disks merge into **one multi-bar chart**; CPU and memory each get one sub-item;
- A single instance follows the main window `displayMode`: `line`, `bar`, or `ring`/`hidden` (hidden only affects the main window);
- **More than 4 sub-items (groups) force GPU line charts and disk bar charts** so multi-server entries remain readable;
- Ball line charts keep the latest **50** points; short histories stretch the x-axis across the chart;
- The top-left of an entry shows the kind (`Metric · GPU utilization` / `Server · 3090`). Sub-item captions show only information
  not already in the header:
  - `kind=metric` (header is the metric): show server + summary, e.g. `3090 | Idle 3 / 8`,
    `clab | 48 logical cores`, `3090 | 900.5 GiB free`, `local | 98.2 GiB free`;
  - `kind=server` (header is the server): show metric + summary, e.g. `GPU utilization | Idle 3 / 8`,
    `Disk free | 900.5 GiB free`, `CPU | 48 logical cores`, `Memory | 98.2 GiB free`;
  - crowded entries switch to two lines: identity + summary.
- Empty `items` = one default entry per server (`all enabled metrics`).
- Legacy `{ kind, serverId, type, selector }` entries migrate automatically: `serverId` → `serverIds`,
  GPU index/disk path → `gpuSelectors`/`diskSelectors`.
- Invalid references show a grey "Configuration is no longer valid" placeholder (reason in the tooltip); the context-menu
  "Remove invalid entries" action deletes them.
- Missing data shows "Waiting for data".
- Dragging the ball writes its position back to `floating-ball.json`; the context menu/tray can lock position, toggle
  click-through, or hide it.
- Ball and tray context menus follow the active theme, including readable foreground colors in the light theme.

---

## 5. Collection channels

### 5.1 Scheduler

- Each instance has its own timer; a 250 ms tick groups due instances by server.
- SSH channel: one **single combined** script per host per round (`SshBatch`), split by unique separators with each section's exit code recorded.
- Agent channel: instances with interval < 10s read only the latest Hub frame and never send SSH.
- SSH failure backoff: 2s → 10s → 30s → 60s (cap); host status shows "last successful collection N seconds ago".
- If Agent cache exists during an SSH failure, the cached Agent values are shown and marked "SSH failed", avoiding a blank UI.
- Hot reload: `FileSystemWatcher` (400 ms debounce) → revalidate → `ApplyInstances` aligns incrementally by instance key
  (start added, stop removed, reset timer on interval change; displayMode only resizes buffers).

### 5.2 SSH batch collection

- Uses SSH.NET (`Renci.SshNet`), not the system `ssh.exe`; reuses one SshClient per host.
- Batch script template:

```sh
export LC_ALL=C
printf '\n__SEP_<token>__\n'
( <command> ) 2>&1
__mon_rc_0=$?
printf '\n__RC_<token>__=%s\n' "$__mon_rc_0"
```

- Commands:
  - CPU: two remote `grep '^cpu ' /proc/stat` samples (250 ms apart); the parser computes the delta;
  - memory: `free -m`;
  - disk: `df -B1M <paths...>`;
  - GPU: `nvidia-smi --query-gpu=index,name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits`
    or `rocm-smi --json` (with `vendor: auto`, nvidia failure falls back to rocm).
- Numeric parsing always uses `CultureInfo.InvariantCulture`.
- Non-zero exit → `Error` (with a stderr summary).
- GPU `nvidia-smi`/NVML failures are classified as `DriverMismatch` (driver/library version mismatch), `DeviceUnavailable`,
  `CommandFailed`, `ParseError`, or `NoOutput`; the UI shows red **Error** with the specific type and does not fall back to demo data.
  The Agent/SSH path propagates the same error to every GPU instance on that server so the others do not remain in Waiting.
- Unrecognized output for a custom command → `Unsupported` (yellow UI; CLI `SKIPPED` semantics). Standard GPU collection
  failures use the Error classifications above and are never mislabeled Unsupported.
- `useControlMaster` is unsupported by SSH.NET: the option is retained but ignored with a log entry (connection reuse already
  reduces handshakes).

### 5.3 LocalCollector

- Prefers `LibreHardwareMonitorLib` (CPU/GPU sensors).
- Without administrator rights or when LHM is unavailable, falls back to `PerformanceCounter` + `DriveInfo` + `GlobalMemoryStatusEx`;
  the UI shows "Restricted mode". GPU further falls back to local `nvidia-smi` if present.
- Local GPU `gpuIndices` is also a display filter: collect all, render only selected indices.

### 5.4 Agent (M6)

- **Protocol**: `src/Protos/monitor.proto`, gRPC bidirectional stream:
  Agent → Hub sends `Hello` / `MetricFrame` / `Heartbeat`; Hub replies only `HelloAck`; **there is no inbound command channel**.
- **Security**: Hub self-signed TLS certificate (10 years, persisted as `hub\hub.pfx`); the Agent pins the SHA256 fingerprint passed
  at deployment. The deployment token rotates on every deployment; the Hub validates token ↔ serverId.
- **Deployment** (SSH.NET + SFTP):
  1. `mkdir -p <path>/bin <path>/state`, writability check;
  2. `findmnt` noexec check + an actual probe-script execution (double protection) → `DeployFailed: noexec` on failure;
  3. stop the old process (pid file + pkill) → upload the new binary (`.new` then `mv` to avoid text file busy) → chmod 700;
  4. write `state/agent.json` (serverId/hubUrl/token/certificate fingerprint/heartbeat timeout/metrics and intervals);
  5. `nohup ./bin/monitor-agent --config state/agent.json >> state/agent.log 2>&1 &`; write the pid to `state/agent.pid`;
  6. wait for the Hub connection (20s default); on failure read the tail of `state/agent.log` and report `DeployFailed`.
- **Connection modes**:
  - `auto` (default): establish an SSH reverse tunnel; the Agent connects to `https://127.0.0.1:<tunnel-port>` and the Hub sees 127.0.0.1;
  - `direct`: connect directly to `https://<local LAN IP>:17301`;
  - `tunnel`: reverse tunnel only.
  `auto` tries direct after a tunnel failure.
- **Heartbeat**: the Agent sends Heartbeat/Frame every 5s; if no successful report occurs for `heartbeatTimeoutSeconds`,
  the Agent exits (prevents orphan processes after the Hub disappears; verified). A Hub-side heartbeat timeout shows `Stopped` in the UI.
- **Degradation**: when the Agent channel disconnects, metrics with `interval >= 10s` continue over SSH; metrics with
  `interval < 10s` stay `Blocked` ("Agent required") and never silently use high-frequency SSH.
- **Uninstall**: the configuration editor's "Uninstall Agent" or `--agent-uninstall <server>` stops the process and removes
  the whole `bin/` and `state/` deployment directory.
- **Non-root**: the Agent runs as a normal user and only reads `/proc`, `free`, `df`, `nvidia-smi`/`rocm-smi`.

---

## 6. UI

### Main window

- Grouped by server; card order is fixed: **GPU → Disk → CPU → Memory**;
- On one server, multiple GPUs / disks in `line` mode merge into a **grouped line chart** (distinct colors; same-color
  labels `GPU 0/1/…` at line ends with automatic vertical overlap avoidance; header shows `GPU [0,1,2,3] | Idle 3 / 4`);
- `bar` mode similarly merges into a **grouped bar chart** (one column per GPU/disk, distinct series colors);
- GPU card dropdown switches **GPU utilization / VRAM usage / GPU temperature**; disk card switches **Usage / Free space**;
- CPU cards show logical core count (`nproc`); `ring` mode draws one ring per instance; `hidden` is not rendered;
- Cards show source badge (LOCAL/SSH/AGENT/DEMO), status, value, details, and update age;
- Threshold colors: green / yellow (warn) / red (critical); Error red, Unsupported yellow, Blocked purple, Waiting grey;
- Server header shows `user@host:port`, Agent state (including DeployFailed reason), and last SSH success; the tooltip shows
  Agent endpoint/binary path/remote path/heartbeat/last error;
- Bottom log panel: level colors, warnings/errors-only filter, collapse; logs are also written to `logs\monitor-*.log`;
- Demo banner, pause/resume, configuration editor, floating-ball toggle, **Chinese / English switch**, **dark/light theme**, exit;
  language is stored in `app.language`, theme in `app.theme`;
- Switching language immediately updates the main window, cards, floating ball, tray menu, configuration editor, and Toast;
  no restart is required.

### Floating ball

A separate borderless topmost Window (`WindowStyle=None`, `AllowsTransparency=True`, `Topmost=True`, `ShowInTaskbar=False`).
Aspect ratio about 4:1; sub-items share the entry width evenly; multiple GPUs on one server are drawn as multiple colored
lines in one chart, and multiple disks as a multi-bar chart. More than 4 groups force GPU line and disk bar charts.
Supports `DragMove`, 80–100 ms fades, pause-on-hover, click to advance, position persistence, and instant theme changes.
Context menu: Lock position / Next item / Click-through / Remove invalid entries / Hide.
The tray menu can also toggle lock and click-through (when click-through is on, the ball cannot receive right-clicks).

### Configuration editor (M5)

- Six tabs: Local / Servers / Floating ball / SSH / App / JSON preview;
- Add/delete/edit servers and metrics (type/enabled/displayMode/bar/interval/paths/gpuIndices/trackGroups/vendor/measure/command/warn/critical);
- Edit ball entries: kind (metric/server), serverIds/types checkboxes, GPU/disk measure and id/path filters, width;
- The App tab switches dark/light theme and Chinese/English UI language;
- Runs `ConfigValidator` before saving: Errors block saving; Warnings (including automatic Agent enablement for interval<10
  and invalid ball references) require confirmation; automatic fixes are persisted;
- Saving triggers FileSystemWatcher hot reload; no restart required;
- "Test connection" runs `echo ok; uname; nproc; nvidia-smi -L; df; free` and displays the full output;
- "Deploy / upgrade Agent" and "Uninstall Agent" buttons.

### Tray / single instance / startup

- H.NotifyIcon tray: left-click shows the main window; the menu contains Show main window, Floating ball (with lock/click-through),
  Pause monitoring, Configuration, Start with Windows (HKCU Run), Exit. Alerts use a **single in-app Toast**
  (green success / yellow warning / red critical); the native tray notification is not called concurrently, avoiding duplicate popups.
  The Toast is fixed at the bottom-right and has a close button.
- Single-instance Mutex + named event: a second launch activates the existing window (verified exit code 0 for the second process).
- Start with Windows writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` with value `"<exe>" --ui`.

### Demo mode

- `app.demoMode: true` or CLI `--ui --demo`: **pauses real collection/Agent deployment** and drives every metric with generated
  values; a banner indicates demo mode. `app.autoDemoFallback` falls back per-instance to demo values after 15 seconds without
  real data (and stops once real data arrives). A GPU Error snapshot is never replaced by demo data.

---

## 7. CLI

```
Monitor.exe --once [--host <serverId>] [--local] [--metrics <list>] [--format json|table] [--demo]
Monitor.exe --ui | --ball
Monitor.exe --list
Monitor.exe --test-connect <serverId>
Monitor.exe --agent-deploy <serverId>
Monitor.exe --agent-uninstall <serverId>
Monitor.exe --set-password <serverId>
Monitor.exe --config <path> --verbose
```

- `--metrics` accepts `cpu`, `mem`, `gpu:0`, `disk:/data`, or a full instance key `serverId|type|selector`; unconfigured
  selectors are collected on the fly using a same-type instance template (e.g. `gpu:5`).
- `--once` outputs JSON: `key/serverId/type/selector/status/value/unit/used/total/detail/source/error/timestamp`;
  `status` is `ok | error | unsupported | blocked | waiting`.
- Exit codes: `0` at least one ok; `2` all non-ok; `1` configuration/argument error.
- `--once` permits **one** SSH attempt for interval<10s metrics (a single check is not high-frequency polling; continuous
  tracking still requires the Agent).
- `--demo` connects to no servers and outputs generated data.

Example (measured):

```json
{
  "generatedAt": "2026-11-30T04:22:07.0353225+08:00",
  "configPath": "C:\\Users\\you\\AppData\\Local\\LMonitor\\config.json",
  "items": [
    {
      "key": "clab|disk|/",
      "serverId": "clab",
      "type": "disk",
      "selector": "/",
      "status": "ok",
      "value": 49.92,
      "unit": "%",
      "used": 40974155776,
      "total": 82086723584,
      "detail": "Free 38.3 GiB / 76.4 GiB total",
      "source": "ssh",
      "error": null,
      "timestamp": "2026-11-30T04:22:06.9953175+08:00"
    }
  ]
}
```

---

## 8. Tests

```powershell
dotnet test tests\Monitor.Tests\Monitor.Tests.csproj
```

70 unit tests cover:

- Configuration: interval<10 forcing the Agent (including a missing agent block), legacy single path/gpuIndex compatibility,
  server-disable cascade, disabled metrics not expanded, default displayMode, threshold swapping, GPU seed/display filtering,
  duplicate server id, reserved `local`, `displayMode: bar` and GPU/disk `measure` parsing, `trackGroups` parsing and invalid-value warnings;
- Parsers: two `/proc/stat` samples, top text, `free -m`, `/proc/meminfo`, `df -B1M` path matching, nvidia-smi CSV, rocm-smi JSON,
  unknown output → `Unsupported`, non-zero exit → `Error`, batch separator splitting;
- Scheduling: high-frequency without Agent → `Blocked` with zero SSH; active Agent → Agent only; low-frequency single batch;
  SSH backoff without immediate retry; displayMode hot switch preserves history; instance add/remove hot reload; local collection never uses SSH;
- History/ball: ring capacity, Resize preserving data, hidden still accumulates history, hidden can be ball-referenced, invalid-reference
  placeholder; new kind=metric/server multi-select parsing, legacy migration, same-server GPU merge into one multi-line chart /
  disk merge into one multi-bar chart, >4 groups forcing line/bar, complementary header/caption prefixes, summary text;
- GPU tracking: utilization+VRAM idle detection (4 MiB gdm tolerance, 20 MiB threshold), various trackGroups formats,
  5/15-minute alerts and reset on GPU recovery, demo never alerts;
- GPU error classification: NVML driver/library mismatch, device unavailable, command failure, parse failure, empty output;
- Localization: English UI, formatted status text, switching back to Chinese, and `app.language` JSON round-trip;
- Hot reload: `ConfigStore` FileSystemWatcher dual-file events and atomic writes.

Real-server evidence is in [`docs/ACCEPTANCE.md`](docs/ACCEPTANCE.md).

UI screenshots (`artifacts/screenshots/`): `main-dark.png` (dark main window with grouped GPU lines),
`main-bar2.png` (grouped GPU bars), `main-light3.png` (light theme), `ball-gpu-merged.png` (8 GPUs in one multi-line chart),
`ball-clab-groups.png` (server entry with CPU/memory/disk groups), `ball-disk-merged.png` (merged disk bars),
`config-ball.png` (ball entry editor).

---

## 9. Acceptance criteria

| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | `--once --host <test-host> --metrics cpu,gpu:0,disk:/data` outputs correct JSON; GPU index affects only output entries | Pass | measured on clab/3090; `gpu:5` returns one entry |
| 2 | High-frequency GPU (2s) + low-frequency disk (60s): SSH frequency does not exceed the disk cadence; GPU uses the Agent | Pass | Agent frames every 2s; SSH batch every 60s |
| 3 | After ring → line, the full history curve appears immediately with no blank area | Pass | `artifacts/switch-before.png` / `switch-after.png`; log says "history buffers kept" |
| 4 | interval<10s with Agent disabled is force-enabled or Blocked; never high-frequency SSH | Pass | validator unit tests + noexec UI (Blocked + disk-only SSH) |
| 5 | Ball references a hidden metric: ball shows it, main window does not | Pass | `artifacts/hidden-main.png` / `hidden-ball1.png` |
| 6 | noexec partition: UI reports `DeployFailed: noexec`; low-frequency SSH still works; high-frequency Blocked | Pass | `artifacts/noexec.png`, CLI `--agent-deploy` |
| 7 | Editing interval in the configuration editor saves and hot-reloads without restart | Pass | UI automation changed interval 2→3; log shows hot reload |
| 8 | Unrecognized parser output: CLI `unsupported`, UI `Unsupported`; no crash, no false Error | Pass | CLI output unsupported; `artifacts/switch-before.png` |

---

## 10. Known limitations / practical constraints

- **SSH.NET does not support ControlMaster**: `useControlMaster` is retained as a config slot and logs a warning; connection
  reuse within a single SshClient reduces handshakes.
- **Agent connections use an SSH reverse tunnel**: this penetrates home/office NAT and servers exposing only port 22. The tunnel
  is one long-lived SSH session (not a high-frequency new session) and does not violate the "SSH session frequency no higher
  than disk cadence" criterion.
- **WebSocket transport is not implemented**: `agent.transport` is `grpc` only; other values warn and fall back to grpc.
- **NativeAOT requires a Linux build machine**: on Windows, `dotnet publish -p:PublishAot=true` reports
  "Cross-OS native compilation is not supported"; the default deliverable is the trimmed single file.
- **Local GPU**: without administrator rights LHM may not expose temperature/power; it falls back to `nvidia-smi` if present.
  AMD local GPU memory/load comes from LHM (verified with an AMD RX 580).
- **DPAPI credentials**: Windows only; `--set-password` writes a user-scoped encrypted file, never the configuration.
- **Single-file size**: `dist\Monitor.exe` ≈192.8 MiB (self-contained WPF + embedded 16.7 MiB Agent).
- **CLI `--agent-deploy` while the UI is running**: the CLI starts its own Hub (port+1 if occupied) and takes over that server's
  reverse tunnel; after the CLI exits the Agent exits on heartbeat timeout. Prefer the UI configuration editor's
  "Deploy/upgrade Agent" button, or run the CLI deployment while the UI is not running.
- **Test servers**: the 3090/4090 machines are shared GPU servers; only read-only probing and a user-directory Agent were used.
  No other user directories were modified, no sudo was used, and no system packages were installed. On clab, `/run/lock` was
  temporarily used for noexec verification (the probe script was deleted; `/run/lock/lmon-agent` only created an empty directory
  during the failed-deployment path).

---

## 11. Troubleshooting

| Symptom | Check |
|---|---|
| Agent `DeployFailed: noexec` | `findmnt -no OPTIONS -T <path>`; choose an executable directory (e.g. `~/.monitor-agent`) |
| `BinaryMissing` | Run `scripts\build-agent.ps1`, or point `app.agentBinaryPath` at a linux-x64 binary |
| Agent cannot connect (`Stopped`) | Check `~/.monitor-agent/state/agent.log`, Hub port 17301, the SSH tunnel, and whether the certificate fingerprint was regenerated |
| SSH failure | Check keyPath/passphrase, known_hosts changes, firewall; the UI tooltip and logs include a stderr summary |
| High-frequency metrics Blocked | Agent not ready/deployment failed; by design there is **no SSH fallback**; fix the Agent or set interval >= 10s |
| Ball position/click-through wrong | Use the tray menu "Floating-ball click-through / Lock floating-ball position" to reset; deleting `floating-ball.json` regenerates it |
| Windows performance counters unavailable | Automatically falls back to LHM/restricted mode; the log explains why |
| GPU shows `DriverMismatch` | The monitored host's kernel driver and user-space NVML library versions differ; reboot after updating the NVIDIA driver, or fix the container's driver mounts |

---

## 12. Security

- Configuration files contain no plain-text passwords; `prompt` keeps values in memory only; `dpapi` uses Windows DPAPI (CurrentUser).
- SSH host-key fingerprints are logged on first connection (for verification); strict known_hosts blocking is not implemented.
- The Agent reads only, reports unidirectionally, and exposes no inbound command channel; the Hub validates both token and TLS fingerprint.
- The reverse tunnel binds only to the server's `127.0.0.1` and is not exposed to the public internet.
