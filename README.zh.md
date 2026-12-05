# LMonitor — Windows 多服务器资源监控

**简体中文** | [English](README.md)

C# / .NET 8 + WPF 的 Windows 桌面监控程序：探测并持续跟踪 Linux 服务器与本地 Windows 计算机的 CPU、内存、GPU/显存、磁盘占用。

[![CI](https://github.com/ChanganLu/LMonitor/actions/workflows/ci.yml/badge.svg)](https://github.com/ChanganLu/LMonitor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

- **低频指标（interval >= 10s）**：SSH 批量采集（每台主机一次会话，SSH.NET）。
- **高频指标（interval < 10s）**：由部署到服务器上的轻量 Linux Agent 通过 gRPC 推送；**绝不回落到高频 SSH**。
- **三种形态**：命令行单次检测（JSON）、主窗口持续跟踪、桌面悬浮球轮播。
- **中 / 英文界面**：主窗口可即时切换语言，配置编辑页也可切换；设置持久化到 `app.language`。
- 服务器与指标用 `config.json` 配置，悬浮球用独立的 `floating-ball.json` 配置；修改后热重载，无需重启。

本仓库已完成 M1–M7，并在两台测试服务器（地址与凭据已脱敏）上做了端到端验证。
验收证据见 [`docs/ACCEPTANCE.md`](docs/ACCEPTANCE.md)。

---

## 1. 快速开始

### 下载 Windows x64

从 [GitHub Releases](https://github.com/ChanganLu/LMonitor/releases) 下载：

- `LMonitor-<version>-win-x64.exe`：自包含单文件，约 192.8 MiB，无需安装 .NET（推荐）；
- `LMonitor-<version>-win-x64-framework-dependent.zip`：约 14.3 MiB 压缩包（解压后 exe 32.8 MiB），需要 .NET 8 Desktop Runtime x64；
- `LMonitor-<version>-win-x64-folder.zip`：约 87.3 MiB 压缩包（解压约 198.7 MiB），自包含文件夹版本，便于调试/替换 DLL；
- `SHA256SUMS.txt`：下载校验。

构建产物构成、体积原因和跨平台规划见 [`docs/RELEASE.md`](docs/RELEASE.md)。

### 运行（已打包）

```powershell
.\dist\Monitor.exe                # 主窗口 + 托盘 + 悬浮球（按 floating-ball.json）
.\dist\Monitor.exe --ball         # 只启动悬浮球
.\dist\Monitor.exe --once --host example-cpu --metrics cpu,mem,disk:/    # 单次检测（JSON）
```

`dist\Monitor.exe` 是自包含单文件（含 .NET 运行时与内嵌 linux-x64 Agent），无需安装 .NET。
首次启动会在 `%LOCALAPPDATA%\LMonitor\` 生成：

```
config.json            # 默认包含本机 + 两台示例服务器（192.0.2.x，请按需修改）
floating-ball.json
logs\monitor-*.log     # 文件日志（UI 日志面板的持久化副本）
hub\hub.pfx            # Agent Hub 自签名 TLS 证书（自动生成）
credentials\<id>.bin   # 仅 auth.mode=dpapi 时存在（DPAPI 加密，无明文）
agents\linux-x64\monitor-agent  # 从内嵌资源解压的 Agent（可手工覆盖）
```

> 默认配置中的服务器地址是 RFC 5737 文档地址，不指向真实机器；请用「配置编辑」或直接编辑
> `%LOCALAPPDATA%\LMonitor\config.json` 替换为你的主机、用户和私钥路径。

### 从源码构建

```powershell
.\scripts\build.ps1                 # 构建 Agent（trim）+ 发布 dist\Monitor.exe（自包含单文件）
.\scripts\release.ps1 -Version 0.9.1 # 生成三种 Windows x64 Release 资产 + SHA256SUMS
.\scripts\build-agent.ps1 -Mode trimmed
dotnet build Monitor.sln
dotnet test tests\Monitor.Tests\Monitor.Tests.csproj
```

`scripts\build-agent.ps1` 的 `-Mode`：

| Mode | 产物 | 说明 |
|---|---|---|
| `trimmed`（默认） | ~16.7 MiB | 跨平台裁剪的单文件 Agent，Windows 上交叉发布，已实测可用 |
| `selfcontained` | ~68 MiB | 不裁剪，最保守 |
| `aot` | ~12 MiB | NativeAOT，**必须在 Linux 构建机执行**（.NET 8 不支持 cross-OS AOT） |

`scripts\build.ps1` 会先构建 Agent 到 `artifacts\agent\linux-x64`，再发布 `dist\Monitor.exe`
（约 192.8 MiB，内含 16.7 MiB 的 Agent 二进制）。发布时通过 `Monitor.Cli.csproj` 的
`EmbeddedResource` 条件项把 Agent 嵌入单文件 exe。`scripts\release.ps1` 会额外生成
自包含单文件、框架依赖单文件和自包含文件夹三种资产，详见 [`docs/RELEASE.md`](docs/RELEASE.md)。

---

## 2. 项目结构

```
Monitor.sln
├─ src/Monitor.Core          // 配置模型/校验/实例展开、调度器、快照与环形缓冲、告警、日志
├─ src/Monitor.Parsers       // CPU/内存/磁盘/GPU Parser、Linux 命令模板、SSH/Agent 共用批量脚本
├─ src/Monitor.Collectors    // LocalCollector(LibreHardwareMonitor)、SshCollector、AgentHub、AgentManager
├─ src/Monitor.Agent         // Linux 单文件 Agent（gRPC 客户端，单向上报）
├─ src/Monitor.Ui            // WPF 主窗口、悬浮球、托盘、配置编辑、Toast
├─ src/Monitor.Cli           // Monitor.exe 入口（CLI + GUI 宿主）
├─ src/Protos/monitor.proto  // Agent 协议（Hello/Frame/Heartbeat）
├─ tests/Monitor.Tests       // xUnit：配置契约、Parser、调度、历史缓冲、悬浮球解析、热重载
├─ scripts/                  // build.ps1 / release.ps1 / build-agent.ps1 / run-tests.ps1
├─ samples/                  // 配置样例
├─ docs/ACCEPTANCE.md        // 8 条验收标准的实测证据
└─ artifacts/                // 测试截图与实测日志片段（本地）
```

---

## 3. 核心契约（改动前必读）

### 3.1 实例键

配置层与运行层分离：`config.json` 里的每一条 `metric` 是**模板**，加载时展开为若干
`MetricInstance`。实例唯一键为：

```
(serverId, metricType, selector)
字符串形式：serverId|type|selector   （selector 为空时省略，如 clab|cpu）
本地计算机 serverId 固定为 "local"，服务器 id 不允许叫 "local"。
```

- 磁盘：每个 `paths` 元素一个实例，selector 为路径。
- GPU：每个显示的索引一个实例，selector 为索引字符串（`"0"`）；采集永远查询全部 GPU。
- CPU/内存：selector 为空。

调度、快照、悬浮球、CLI 一律用实例键引用，**不用配置数组下标**。

### 3.2 三条正交的语义轴

| 字段 | 管什么 | 不影响什么 |
|---|---|---|
| `enabled` | 是否采集 | 被禁用则不采集也不显示 |
| `displayMode` | 主窗口如何渲染（line/ring/bar/hidden） | 不影响是否采集 |
| `measure` | GPU 取值维度（utilization/memory/temperature）或磁盘取值维度（usage/free） | 不影响采集；主窗口分组卡片/悬浮球可切换 |
| `floating-ball.json` 的 `items` | 悬浮球展示什么 | 不影响主窗口与采集 |

一个指标可以 `enabled: true` + `displayMode: "hidden"` + 被悬浮球引用：它只出现在悬浮球
（与 CLI 输出）中，主窗口不显示。代码与测试（`BallItem_HiddenMetric_IsValid`）都覆盖了这一点。

服务器级 `enabled: false` 会级联禁用其下所有指标（不展开实例、不采集、不显示）。

### 3.3 GPU 采集全部、显示按索引过滤

GPU 命令永远查询全部 GPU（`nvidia-smi` 不带 `-i`，`rocm-smi --json` 全量），
`gpuIndices` 只决定主窗口与默认悬浮球轮播包含哪些 GPU。因此：

- CLI `--once --metrics gpu:5` 只输出 `gpu:5` 一条，但底层只执行一次全量 GPU 采集；
- 切换显示范围不需要重新采集，所有 GPU 的历史缓冲都在 `SnapshotStore` 里持续累积；
- `gpuIndices` 为空 = 显示全部 GPU（加载器会生成一个种子实例用于调度，UI 自动纳入发现到的其它索引）。

磁盘的 `paths` 是采集目标（无法枚举未知挂载点），采集到的路径都可显示；要隐藏某条可用
`displayMode` 或悬浮球精确引用控制。

### 3.4 所有 displayMode 都维护历史

`line`、`ring`、`bar`、`hidden` **一律维护定长环形历史缓冲**：

- `line`：300 点（`app.historyPoints` 可调）；
- `ring`/`bar`/`hidden`：最多 60 点，但**不得为 0**；
- 热重载切换 displayMode 只调整容量（`MetricHistory.Resize`），**不重建、不清空**；
- 从 ring 改成 line 后立即能画出已积累的历史曲线（验收 3，见 `artifacts/switch-before.png` / `switch-after.png`）。
- `measure`（GPU 温度/显存、磁盘剩余空间）只改变取值维度，使用同一份历史缓冲。

### 3.5 高频强制 Agent

**任何 `interval < 10s` 的服务器指标，若所属服务器 `agent.enabled != true`，配置加载时无效**：

1. `agent` 存在但 `enabled: false` → 自动改为 `true` 并记 warning；
2. 完全未配置 `agent` → 自动补全 `agent.enabled: true` 并记 warning；
3. Agent 部署失败（不可写 / noexec / 网络不可达）→ 该指标 `Blocked`，主窗口显示
   “需 Agent 但部署失败”，**绝不回落高频 SSH**。

规则在 `ConfigValidator` 与 `Scheduler.ApplyInstances` 两处实现，防止热重载绕过。
SSH 批量采集只服务 `interval >= 10s` 的指标。

### 3.6 GPU 跟踪组与可用性提醒

GPU 指标可以配置一个或多个**跟踪组**（`trackGroups`），格式示例：

```json
"trackGroups": "[0, 1, 2, 3], [4, 5, 6, 7]"
```

也接受 `0-3; 4-7`、`[[0,1,2,3],[4,5,6,7]]`；空字符串表示不跟踪。

- 判断“GPU 空闲”时**同时看利用率和显存**：利用率 `< 10%` 且已用显存 `<= 20 MiB` 才算空闲。
  20 MiB 阈值用于排除 gdm/驱动等系统占用（常见 4 MiB），避免 0% 利用率但显存被大模型占满的卡被误判。
- 组内所有 GPU 连续空闲 **5 分钟**后提醒一次；之后在同一段连续空闲期内，于 **15 分钟、1 小时、
  2 小时、6 小时**各提醒一次，之后每 **6 小时**提醒一次（这些时间点都从开始空闲时计时）。
- 任意一张卡恢复工作、快照缺失或超过 2 分钟未更新 → 计时清零，下次重新从 5 分钟开始。
- Demo 数据不会触发提醒；提醒通过应用内 Toast 发出（成功为绿色），标题为 `GPU 可用`。
- 组里的索引必须在实际 GPU 实例/历史中存在（`gpuIndices` 为空时也会从发现到的 GPU 历史补齐）。

### 3.7 GPU 采集失败分类

GPU 服务器上常见的 `nvidia-smi` 失败会显示为 **Error**，并在状态文本中带具体类型：

| 类型前缀 | 典型原因 |
|---|---|
| `DriverMismatch` | `Failed to initialize NVML: Driver/library version mismatch`，内核驱动与用户态 NVML 库版本不一致 |
| `DeviceUnavailable` | 容器未透传 GPU、GPU 被占用/掉卡、无法与驱动通信 |
| `CommandFailed` | 非零退出码、权限不足、命令不存在 |
| `ParseError` | 命令成功但输出格式无法解析 |
| `NoOutput` | 命令没有任何输出 |

这是被监控服务器自身的驱动/环境问题，不是 Agent 或 Parser 的 Bug；Agent 会把错误扩展到同一服务器的
所有 GPU 实例，主窗口显示红色错误而不是 Demo 数据。

---

## 4. 配置文件参考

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
      "label": "可选显示名",
      "host": "192.0.2.100",              // 示例地址；请替换为你的服务器
      "user": "monitor",
      "port": 22,
      "enabled": true,
      "auth": { "mode": "key", "keyPath": "~/.ssh/id_ed25519" },
      "agent": {
        "enabled": true,
        "path": "~/.monitor-agent",        // 缺省 ~/.monitor-agent
        "transport": "grpc",               // 仅 grpc；websocket 预留
        "heartbeatTimeoutSeconds": 30,
        "connect": "auto",                 // auto | direct | tunnel；auto 优先 SSH 反向隧道
        "binaryPath": null                 // 可选：覆盖该服务器的 Agent 二进制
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

#### 指标字段

`app.language` 取 `zh`（中文，默认）或 `en`（English）；主窗口顶部和配置编辑页的“应用”页都可以即时切换，
保存后热重载并持久化。命令行日志/错误详情中的技术文本可能保留原始语言。

| 字段 | 说明 | 缺省 |
|---|---|---|
| `type` | `cpu` / `mem` / `disk` / `gpu` | 必填 |
| `enabled` | 是否采集（不影响 displayMode/悬浮球） | `true` |
| `displayMode` | `line` / `ring` / `bar` / `hidden` | cpu/gpu/mem = `line`，disk = `ring` |
| `measure` | GPU：`utilization` / `memory` / `temperature`；磁盘：`usage` / `free` | GPU `utilization`，磁盘 `usage` |
| `trackGroups` | GPU 跟踪组，如 `"[0,1,2,3], [4,5,6,7]"`；组内全部空闲后提醒 | 空 = 不跟踪 |
| `interval` | 秒；服务器指标 `< 10` 必须启用 Agent | cpu/gpu 2、mem 5、disk 60 |
| `paths` | 磁盘采集目标（列表） | 磁盘必填 |
| `path` | 旧配置单值路径，加载时包装为列表并 warning | - |
| `gpuIndices` | GPU **显示过滤器**（不影响全量采集） | 空 = 显示全部 |
| `gpuIndex` | 旧配置单值索引，包装并 warning | - |
| `vendor` | `nvidia` / `amd` / `auto` / `none` | 远端 `nvidia`，本地 `auto` |
| `command` | 自定义命令；Parser 不认识时状态为 `Unsupported` | - |
| `name` | 自定义显示名 | - |
| `warn` / `critical` | 百分比阈值（作用于主百分比值），触发应用内 Toast + 卡片变色 | - |

#### 校验与自动修复

`ConfigValidator.ValidateAndExpand` 会：

- 解析 `~/.ssh/config` 别名（`HostName`/`User`/`Port`/`IdentityFile`）；
- 未知类型 / 缺少 host / 重复 server id / 空磁盘 paths → **Error**（该服务器/指标被跳过，配置编辑页拒绝保存）；
- 单值 `path`/`gpuIndex`、非法 displayMode、warn >= critical、interval 过小等 → **Warning** 并自动修复；
- `interval < 10s` 强制启用 Agent → 自动修复 + **Warning**；
- `agent.path` 的语法在加载时校验，可写/noexec 在部署时由 SSH 实测判定。

#### 认证

`auth.mode`：

- `key`：读取 `keyPath`（或 SSH config 的 `IdentityFile` / `~/.ssh/id_ed25519|id_rsa`），支持加密私钥（启动时询问 passphrase，仅内存）；
- `prompt`：启动时用 PasswordBox 询问一次，仅内存持有；
- `dpapi`：从 `%LOCALAPPDATA%\LMonitor\credentials\<serverId>.bin` 读取 DPAPI(CurrentUser) 加密的密码；
  可用 `Monitor.exe --set-password <serverId>` 生成。

**配置文件里禁止出现明文密码**（程序没有 `password` 字段）。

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

矩形悬浮球宽度由 `position.width` 决定，高度自动为 `width / 4`（约 4:1）。条目宽度固定，
条目内子项按数量平分宽度。

- `kind: metric`：**类型单选**（`type`）+ **服务器多选**（`serverIds`）；
- `kind: server`：**服务器单选**（`serverId`）+ **类型多选**（`types`，空 = 全部启用指标）；
- `gpuMeasure`：`utilization` / `memory` / `temperature`；`diskMeasure`：`usage` / `free`；
- `gpuSelectors` / `diskSelectors`：GPU 索引或磁盘路径过滤（空 = 全部）；
- **子项 = 分组**：同一服务器的多张 GPU 合并为**一张多线折线图**（不同颜色，不再一排独立小图）；
  多个磁盘合并为**一张多柱柱状图**；CPU/内存各一个子项；
- 单实例沿用主窗口 `displayMode`：`line` 折线、`bar` 柱状、`ring`/`hidden` 圆环（hidden 仅隐藏主窗口）；
- **子项（分组）超过 4 个时强制 GPU 折线、磁盘柱状**，避免多服务器条目挤在一起看不清；
- 悬浮球折线只保留最近 **50** 个点，短历史会拉伸 x 轴占满整张图；
- 条目左上角显示 kind（`指标 · GPU利用率` / `服务器 · 3090`），子项底部**只显示顶部没有的信息**：
  - `kind=metric`（顶部是指标）：底部显示服务器 + 摘要，如 `3090 | 空闲 3 / 8`、
    `clab | 48 逻辑核`、`3090 | 共剩余 900.5 GiB`、`local | 剩余 98.2 GiB`；
  - `kind=server`（顶部是服务器）：底部显示指标 + 摘要，如 `GPU利用率 | 空闲 3 / 8`、
    `磁盘剩余空间 | 共剩余 900.5 GiB`、`CPU | 48 逻辑核`、`内存 | 剩余 98.2 GiB`；
  - 分组较多的拥挤条目改为两行：服务器/指标身份 + 摘要。
- items 为空 = 每个服务器一个默认条目（该服务器全部启用指标）。
- 旧版 `{ kind, serverId, type, selector }` 会自动迁移：`serverId` → `serverIds`，
  GPU 索引/磁盘路径 → `gpuSelectors`/`diskSelectors`。
- 引用失效 → 灰色占位“配置已失效”（原因在 Tooltip），右键菜单“清理失效项”可移除。
- 数据未到达 → “等待数据”。
- 拖动位置会自动写回 `floating-ball.json`；右键菜单/托盘可锁定位置、切换鼠标穿透、隐藏。
- 悬浮球/托盘右键菜单也套用主题菜单样式；浅色主题下文字为深色，避免浅底浅字。

---

## 5. 采集通道

### 5.1 Scheduler

- 每个实例独立计时；每 250ms tick 一次，按 server 聚合到期实例。
- SSH 通道：每台主机每轮只执行**一条**合并脚本（`SshBatch`），用唯一分隔符切分并记录每个 section 的退出码。
- Agent 通道：interval < 10s 的实例只从 Hub 最新帧读取并发布，绝不发 SSH。
- SSH 失败退避 2s → 10s → 30s → 60s 封顶；主机状态显示“上次成功采集于 N 秒前”。
- 失败期间若 Agent 有缓存，会显示 Agent 缓存并标注“SSH 失败”，避免 UI 空白。
- 热重载：`FileSystemWatcher`（400ms 去抖）→ 重新校验 → `ApplyInstances` 按实例键增量对齐
  （新增启动、删除停止、修改 interval 重置计时；displayMode 只调容量）。

### 5.2 SSH 批量采集

- 使用 SSH.NET（`Renci.SshNet`），不依赖系统 `ssh.exe`；每台主机复用同一个 SshClient。
- 批量脚本模板：

```sh
export LC_ALL=C
printf '\n__SEP_<token>__\n'
( <命令> ) 2>&1
__mon_rc_0=$?
printf '\n__RC_<token>__=%s\n' "$__mon_rc_0"
```

- 命令：
  - CPU：远端两次 `grep '^cpu ' /proc/stat`（间隔 0.25s），Parser 求差；
  - 内存：`free -m`；
  - 磁盘：`df -B1M <paths...>`；
  - GPU：`nvidia-smi --query-gpu=index,name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits`
    或 `rocm-smi --json`（`vendor: auto` 时 nvidia 失败回退 rocm）。
- 数值解析一律 `CultureInfo.InvariantCulture`。
- 命令退出码非 0 → `Error`（附 stderr 摘要）；
- GPU 的 `nvidia-smi`/NVML 失败会细分为 `DriverMismatch`（驱动/库版本不一致）、`DeviceUnavailable`、
  `CommandFailed`、`ParseError`、`NoOutput`，主窗口显示红色 **Error** 和具体类型；不会回退到 Demo 数据；
  Agent/SSH 通道会把同一错误传播到该服务器的全部 GPU 实例，避免其它 GPU 长期停在 Waiting。
- Parser 不认识输出格式 → 自定义命令实例为 `Unsupported`（UI 黄色，CLI `SKIPPED` 语义）；
  标准 GPU 采集失败则按上面的 Error 分类，不误报为 Unsupported、不崩溃。
- `useControlMaster` 在 SSH.NET 中不支持：配置项保留但会被忽略并记日志（连接复用已降低握手频率）。

### 5.3 LocalCollector

- 首选 `LibreHardwareMonitorLib`（CPU/GPU 传感器）；
- 无管理员权限或 LHM 不可用时降级到 `PerformanceCounter` + `DriveInfo` + `GlobalMemoryStatusEx`，
  UI 显示“受限模式”；GPU 进一步降级为调用本机 `nvidia-smi`（若存在）。
- 本地 GPU 的 `gpuIndices` 同样是显示过滤器：采集全部，UI 只渲染指定索引。

### 5.4 Agent（M6）

- **协议**：`src/Protos/monitor.proto`，gRPC 双向流：
  Agent → Hub 发送 `Hello` / `MetricFrame` / `Heartbeat`；Hub 只回 `HelloAck`，**没有入站命令通道**。
- **安全**：Hub 自签名 TLS 证书（10 年，持久化 `hub\hub.pfx`），Agent 用部署时
  传入的 SHA256 指纹做固定校验；部署 token 每次部署轮换，Hub 校验 token↔serverId。
- **部署流程**（SSH.NET + SFTP）：
  1. `mkdir -p <path>/bin <path>/state`、可写检查；
  2. `findmnt` 检查 `noexec` + 实际执行探针脚本（双保险）→ 失败则 `DeployFailed: noexec`；
  3. 停旧进程（pid 文件 + pkill）→ 上传新二进制（先 `.new` 再 `mv`，避免 text file busy）→ chmod 700；
  4. 写入 `state/agent.json`（serverId/hubUrl/token/证书指纹/心跳超时/指标与间隔）；
  5. `nohup ./bin/monitor-agent --config state/agent.json >> state/agent.log 2>&1 &`，pid 写 `state/agent.pid`；
  6. 等待 Hub 收到连接（默认 20s），失败读取 `state/agent.log` 尾部并报 `DeployFailed`。
- **连接方式**：
  - `auto`（默认）：建立 SSH 反向隧道，Agent 连 `https://127.0.0.1:<隧道端口>`，Hub 看到来自 127.0.0.1；
  - `direct`：直连 `https://<本机 LAN IP>:17301`；
  - `tunnel`：只走反向隧道。
  `auto` 在隧道失败时尝试直连。
- **心跳**：Agent 每 5s 发 Heartbeat/Frame；超过 `heartbeatTimeoutSeconds` 没有任何成功上报 →
  Agent 自行退出（防止 Hub 消失后的孤儿进程，已实测）；Hub 侧心跳超时 → UI 显示 `Stopped`。
- **降级**：Agent 通道断开时，`interval >= 10s` 的指标继续走 SSH；`interval < 10s` 的指标保持
  `Blocked`（“需 Agent”），不会偷偷高频 SSH。
- **卸载**：UI 配置编辑页“卸载 Agent”或 `--agent-uninstall <server>`，停止进程并删除
  `bin/`、`state/` 整个部署目录。
- **非 root**：Agent 以普通用户运行，只读 `/proc`、`free`、`df`、`nvidia-smi`/`rocm-smi`。

---

## 6. 界面

### 主窗口

- 按服务器分组展示；卡片顺序固定 **GPU → 磁盘 → CPU → 内存**；
- 同一服务器的多张 GPU / 多个磁盘在 `line` 模式下合并为一张**分组折线图**（不同颜色区分，
  线末端同色标注 `GPU 0/1/…`，自动纵向防重叠；旁边显示 `GPU [0,1,2,3] | 空闲 3 / 4`）；
- `bar` 模式同样合并为一张**分组柱状图**（每卡/每盘一列、按序列颜色区分）；
- GPU 卡片下拉切换 **GPU 利用率 / 显存利用率 / GPU 温度**；磁盘卡片切换 **占用率 / 剩余空间**；
- CPU 卡片显示逻辑核数（`nproc`）；`ring` 模式逐实例画圆环，`hidden` 不渲染；
- 卡片显示来源标签（LOCAL/SSH/AGENT/DEMO）、状态、数值、详情、更新时间；
- 阈值颜色：绿 / 黄（warn）/ 红（critical）；Error 红、Unsupported 黄、Blocked 紫、Waiting 灰；
- 服务器标题栏显示 `user@host:port`、Agent 状态（含 DeployFailed 原因）、SSH 上次成功时间，
  悬停 Tooltip 展示 Agent 连接目标/二进制路径/远端路径/心跳/最后错误；
- 底部日志面板：分级着色、只看警告/错误、折叠；日志同时写入 `logs\monitor-*.log`；
- Demo 横幅、暂停/继续、配置编辑、悬浮球开关、**中 / 英文切换**、**深色/浅色主题切换**、退出；
  语言写入 `app.language`，主题写入 `app.theme`；
- 切换语言后主窗口、卡片、悬浮球、托盘菜单、配置编辑和 Toast 立即更新，无需重启。

### 悬浮球

独立无边框置顶 Window（`WindowStyle=None`、`AllowsTransparency=True`、`Topmost=True`、`ShowInTaskbar=False`）。
矩形宽高比约 4:1；条目内子项按数量平分宽度；同一服务器的多 GPU 在一张图内用多条彩色折线合并展示，
多个磁盘合并为多柱柱状图。超过 4 个分组时强制 GPU 折线、磁盘柱状。
`DragMove` 拖动、80–100ms 淡入淡出、悬停暂停、单击切下一项、位置持久化；主题切换即时生效。
右键菜单：锁定位置 / 下一项 / 鼠标穿透 / 清理失效项 / 隐藏。
托盘菜单也可切换锁定与穿透（穿透开启后鼠标无法右键悬浮球）。

### 配置编辑页（M5）

- 本地/服务器/悬浮球/SSH/应用/JSON 预览 六个页签；
- 服务器增删改、指标增删改（type/enabled/displayMode/bar/interval/paths/gpuIndices/trackGroups/vendor/measure/command/warn/critical）；
- 悬浮球条目编辑：kind 单选（metric/server）、serverIds/types 勾选、GPU/磁盘 measure 与 id/path 过滤、宽度；
- 应用页可切换 dark/light 主题，以及中文 / English 界面语言；
- 保存前跑 `ConfigValidator`：Error 阻止保存；Warning（含 interval<10 自动启用 Agent、无效悬浮球引用）
  弹窗确认；自动修复结果会持久化；
- 保存后由 FileSystemWatcher 触发热重载，无需重启；
- “测试连接”执行 `echo ok; uname; nproc; nvidia-smi -L; df; free` 并显示完整输出；
- “部署 / 升级 Agent”“卸载 Agent”按钮。

### 托盘 / 单实例 / 开机自启

- H.NotifyIcon 托盘：单击显示主窗口；菜单含显示主窗口、悬浮球（含锁定/穿透）、暂停监控、配置编辑、
  开机自启（HKCU Run）、退出；告警时使用唯一一个应用内 Toast（绿色成功 / 黄色警告 / 红色严重），
  不再同时调用系统托盘通知，避免重复弹窗；Toast 固定在右下角并带关闭按钮。
- 单实例 Mutex + 命名事件：第二次启动激活已有窗口（已实测第二次进程退出码 0）。
- 开机自启写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值为 `"<exe>" --ui`。

### Demo 模式

- `app.demoMode: true` 或 CLI `--ui --demo`：**暂停真实采集/Agent 部署**，全部指标用生成数据驱动，
  横幅提示“演示模式”；`app.autoDemoFallback` 在 15 秒无真实数据时逐实例回退为演示值（真实数据到达后停止）。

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

- `--metrics` 接受 `cpu`、`mem`、`gpu:0`、`disk:/data` 或完整实例键 `serverId|type|selector`；
  未配置的 selector 会用同类型实例模板临时采集（如 `gpu:5`）。
- `--once` 输出 JSON：`key/serverId/type/selector/status/value/unit/used/total/detail/source/error/timestamp`；
  `status` 为 `ok | error | unsupported | blocked | waiting`。
- 退出码：`0` 至少一个 ok；`2` 全部非 ok；`1` 配置/参数错误。
- `--once` 对 interval<10s 的指标也允许**一次** SSH（单次检测不是高频轮询；持续跟踪仍强制 Agent）。
- `--demo` 不连接任何服务器，输出生成数据。

示例（实测）：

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
      "detail": "剩余 38.3 GiB / 共 76.4 GiB",
      "source": "ssh",
      "error": null,
      "timestamp": "2026-11-30T04:22:06.9953175+08:00"
    }
  ]
}
```

---

## 8. 测试

```powershell
dotnet test tests\Monitor.Tests\Monitor.Tests.csproj
```

70 个单元测试覆盖：

- 配置：interval<10 强制 Agent（含完全缺省 agent 块）、单值 path/gpuIndex 兼容、服务器禁用级联、
  指标禁用不展开、默认 displayMode、阈值交换、GPU 种子/显示过滤、重复 server id、保留字 local、
  `displayMode: bar` 与 GPU/磁盘 `measure` 解析、`trackGroups` 解析与非法值告警；
- Parser：两次 /proc/stat、top 文本、`free -m`、`/proc/meminfo`、`df -B1M` 路径匹配、
  nvidia-smi CSV、rocm-smi JSON、未知输出 → `Unsupported`、非零退出 → `Error`、批量分隔符切分；
- 调度：高频无 Agent → `Blocked` 且零 SSH、Agent 活跃 → 只用 Agent、低频单次批量、SSH 退避不立即重试、
  displayMode 热切换不清历史、实例增删热重载、本地采集不走 SSH；
- 历史/悬浮球：环形容量、Resize 保留数据、hidden 仍积累历史、hidden 可被悬浮球引用、失效引用占位；
  新版 kind=metric/server 多选解析、旧条目迁移、同服务器多 GPU 合并为一张多线图/多磁盘合并多柱图、
  分组 >4 强制折线/柱状、顶部 kind 与底部信息的互补前缀、摘要文字；
- GPU 跟踪：利用率+显存空闲判定（4 MiB gdm 容忍、20 MiB 阈值）、trackGroups 各种格式解析、
  5/15 分钟提醒与单卡恢复重置、Demo 不提醒；
- GPU 错误分类：NVML 驱动/库版本不一致、设备不可用、命令失败、解析失败、空输出 → 对应 Error 前缀；
- 本地化：英文界面、格式化状态文本、切回中文，以及 `app.language` 的 JSON 往返；
- 热重载：`ConfigStore` 的 FileSystemWatcher 双文件事件与原子写入。

真实服务器实测见 [`docs/ACCEPTANCE.md`](docs/ACCEPTANCE.md)。

界面截图（`artifacts/screenshots/`）：`main-dark.png`（主窗口深色，GPU 分组折线）、
`main-bar2.png`（GPU 分组柱状）、`main-light3.png`（浅色主题）、`ball-gpu-merged.png`（8 GPU 合并为一张多线图）、
`ball-clab-groups.png`（服务器条目 CPU/内存/磁盘分组）、`ball-disk-merged.png`（多磁盘合并柱状）、
`config-ball.png`（悬浮球条目编辑）。

---

## 9. 验收标准对照

| # | 标准 | 结论 | 证据 |
|---|---|---|---|
| 1 | `--once --host <测试机> --metrics cpu,gpu:0,disk:/data` 输出正确 JSON，GPU 索引只影响输出条目 | 通过 | clab/3090 实测；`gpu:5` 输出仅 1 条 |
| 2 | 高频 GPU(2s)+低频磁盘(60s) 时 SSH 频率不超过磁盘节奏，GPU 走 Agent | 通过 | Agent 日志帧 2s、SSH 批量日志间隔 60s |
| 3 | ring → line 后立即显示完整历史曲线、无空白 | 通过 | `artifacts/switch-before/after.png`，日志“缓冲未清空” |
| 4 | interval<10s 且 Agent 未启用时强制启用或 Blocked，绝不高频 SSH | 通过 | 校验单测 + noexec UI（Blocked + SSH 仅磁盘） |
| 5 | 悬浮球引用 hidden 指标：悬浮球显示、主窗口不显示 | 通过 | `artifacts/hidden-main.png` / `hidden-ball1.png` |
| 6 | noexec 分区：UI 报 `DeployFailed: noexec`；低频 SSH 正常；高频 Blocked | 通过 | `artifacts/noexec.png`、CLI `--agent-deploy` |
| 7 | 配置编辑页修改 interval 保存后热重载，无需重启 | 通过 | UI 自动化保存 interval 2→3；日志显示热重载 |
| 8 | Parser 不认识格式：CLI `unsupported`、UI `Unsupported`，不崩溃不误报 | 通过 | CLI 输出 unsupported；`artifacts/switch-before.png` |

---

## 10. 已知限制 / 现实约束

- **SSH.NET 不支持 ControlMaster**：`useControlMaster` 仅保留配置位，已记录 warning；通过复用同一 SshClient
  降低握手频率。
- **Agent 连接使用 SSH 反向隧道**：这是为了穿透家庭/办公 NAT 与只开放 22 端口的服务器；隧道是一条
  长连接 SSH 会话（不是高频新建会话），不影响“SSH 会话频率不超过磁盘节奏”的验收。
- **WebSocket 传输未实现**：`agent.transport` 仅 `grpc`，其它值会 warning 并回退 grpc。
- **NativeAOT 需要 Linux 构建机**：Windows 上 `dotnet publish -p:PublishAot=true` 会报
  “Cross-OS native compilation is not supported”；默认交付 trimmed 单文件。
- **本地 GPU**：无管理员权限时 LHM 可能拿不到温度/功耗；已降级到 `nvidia-smi`（如存在）。
  AMD 本地 GPU 的内存/负载来自 LHM（实测 AMD RX 580 可用）。
- **DPAPI 凭据**：仅 Windows；`--set-password` 写用户级加密文件，不写配置。
- **单文件体积**：`dist\Monitor.exe` ≈192.8 MiB（自包含 WPF + 内嵌 16.7 MiB Agent）。
- **CLI `--agent-deploy` 与 UI 同时运行**：CLI 会启动自己的 Hub（端口占用时自动 +1），并抢占该服务器的
  反向隧道；CLI 退出后 Agent 会因心跳超时退出。请优先使用 UI 配置编辑页的“部署/升级 Agent”按钮，
  或在 UI 未运行时执行 CLI 部署。
- **测试服务器资源**：3090/4090 为共享 GPU 服务器，本次只做了只读探测与用户目录内 Agent；
  未修改他人目录、未使用 sudo、未安装系统包。clab 的 `/run/lock` 被临时用于 noexec 验证（探针脚本
  已删除；`/run/lock/lmon-agent` 仅在部署失败流程中创建了空目录）。

---

## 11. 故障排查

| 现象 | 排查 |
|---|---|
| Agent `DeployFailed: noexec` | `findmnt -no OPTIONS -T <path>` 查看挂载选项；换到可执行目录（如 `~/.monitor-agent`） |
| `BinaryMissing` | 运行 `scripts\build-agent.ps1`；或 `app.agentBinaryPath` 指向 linux-x64 二进制 |
| Agent 连不上（Stopped） | 检查 `~/.monitor-agent/state/agent.log`、Hub 端口 17301、SSH 隧道、证书指纹是否被重建 |
| SSH 失败 | 检查 keyPath/passphrase、known_hosts 变更、防火墙；UI Tooltip 与日志有 stderr 摘要 |
| 高频指标 Blocked | Agent 未就绪/部署失败；按设计**不会**回退 SSH；修复 Agent 或把 interval 调到 >=10s |
| 悬浮球位置/穿透异常 | 托盘菜单“悬浮球鼠标穿透/锁定悬浮球位置”可复位；必要时删除 `floating-ball.json` 重新生成 |
| Windows 性能计数器不可用 | 自动降级为 LHM/受限模式；日志会说明 |

---

## 12. 安全说明

- 配置文件不含明文密码；`prompt` 只存内存，`dpapi` 用 Windows DPAPI(CurrentUser)。
- SSH 主机密钥指纹首次连接写日志（便于核对），未实现严格 known_hosts 阻断。
- Agent 只读采样、单向上报、无入站命令通道；Hub token 与 TLS 指纹双重校验。
- 反向隧道只绑定服务器的 `127.0.0.1`，不暴露到公网。
