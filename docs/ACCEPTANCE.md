# 验收记录（真实环境）

日期：2026-11-30  
主机：Windows 10 19045（18 核 / 64 GiB，无管理员权限运行）  
运行时：.NET SDK 11.0.100，目标 `net8.0` / `net8.0-windows`，运行时 .NET 8.0.34  
测试服务器（地址与凭据已脱敏；原验收在真实环境完成）：
- **clab**：`198.51.100.10`，用户 `monitor-a`，密钥 `~/.ssh/id_ed25519`（Ubuntu，4 核 / 4 GiB，无 GPU）
- **3090**：`203.0.113.20`，用户 `monitor-b`，密钥 `~/.ssh/id_ed25519`（8× RTX 3090，128 GiB）
- 5090/4090 未用于本次验证（5090 此前探测为连接超时）。

构建产物：`dist\Monitor.exe`（自包含单文件，约 192.7 MiB，内含 16.7 MiB trimmed linux-x64 Agent）。
单元测试：`dotnet test tests\Monitor.Tests\Monitor.Tests.csproj` → **66 passed / 0 failed**。

截图位于 `artifacts/`（本记录中引用的文件均为实测截图）：`final-main2.png`（主窗口，clab/3090 数据）、
`final-main-gpu.png`（3090 GPU 卡片，AGENT 来源）、`final-ball.png`（悬浮球）、`final-editor.png`（配置编辑）、
`switch-before.png` / `switch-after.png`（ring→line）、`hidden-main.png` / `hidden-ball1/2.png`（hidden 与失效引用）、
`noexec.png`（noexec 降级）、`demo4.png`（演示模式）、`toast-screen10.png`（阈值告警）。

---

## 1. CLI 单次检测与 GPU 索引过滤

命令：

```powershell
dist\Monitor.exe --config %LOCALAPPDATA%\LMonitor\config.json --once `
  --host gpu-3090 --metrics gpu:5
```

实测结果（节选）：

```json
{
  "items": [
    {
      "key": "gpu-3090|gpu|5",
      "serverId": "gpu-3090",
      "type": "gpu",
      "selector": "5",
      "status": "ok",
      "value": 0,
      "used": 23108517888,
      "total": 25769803776,
      "detail": "NVIDIA GeForce RTX 3090 · 22038 / 24576 MiB · 47°C · 19 W",
      "source": "ssh"
    }
  ]
}
```

- 输出条目只有请求的 `gpu:5` 一条；
- 底层 GPU 命令不含 `-i` 过滤，一次采集返回全部 8 张卡，Parser 为每张卡建立实例键；
- 另测 `--config ... --once --host clab --metrics cpu,mem,disk:/,disk:/mnt/data` 四项均 `ok`：

```
clab|cpu            cpu    ok  0.98%
clab|mem            mem    ok 12.94%  (0.5 / 3.8 GiB)
clab|disk|/         disk   ok 49.56%  (剩余 38.5 / 共 76.4 GiB)
clab|disk|/mnt/data disk   ok 20.94%  (剩余 130.2 / 共 176.1 GiB)
```

结论：**通过**。

---

## 2. 高频 Agent + 低频 SSH 的频率验证

默认配置：

- 3090：GPU `interval: 2`（走 Agent），磁盘 `interval: 60`（走 SSH）；
- clab：CPU/MEM `interval: 5`（走 Agent），磁盘 `interval: 60`（走 SSH）。

Agent 部署日志（实测）：

```
04:28:32 Agent: gpu-3090: 开始部署 Agent（path=~/.monitor-agent）
04:28:34 Agent: gpu-3090: 二进制已上传 → /home/monitor/.monitor-agent/bin/monitor-agent
04:28:34 Agent: gpu-3090: SSH 反向隧道 127.0.0.1:23242 → Hub:17301
04:28:36 Agent: gpu-3090: Agent 已连接（zkti v0.9.0 pid=1258563 ...）
04:28:37 Agent: gpu-3090: Agent 部署成功（SSH 反向隧道，endpoint=https://127.0.0.1:23242）
04:28:32 Agent: clab: 开始部署 Agent（path=~/.monitor-agent）
04:28:34 Agent: clab: 二进制已上传 → /home/monitor/.monitor-agent/bin/monitor-agent
04:28:35 Agent: clab: SSH 反向隧道 127.0.0.1:29001 → Hub:17301
04:28:36 Agent: clab: Agent 已连接（vm v0.9.0 pid=12638 ...）
04:28:37 Agent: clab: Agent 部署成功（SSH 反向隧道，endpoint=https://127.0.0.1:29001）
```

SSH 批量完成日志（每台主机，连续 6 分钟，节选）：

```
04:29:32.481 [DEBUG] Ssh: clab: SSH 批量完成 2 项，耗时 9ms
04:30:32.608 [DEBUG] Ssh: clab: SSH 批量完成 2 项，耗时 12ms
04:31:32.683 [DEBUG] Ssh: clab: SSH 批量完成 2 项，耗时 12ms
04:32:32.912 [DEBUG] Ssh: clab: SSH 批量完成 2 项，耗时 12ms
04:33:33.138 [DEBUG] Ssh: clab: SSH 批量完成 2 项，耗时 9ms
```

- SSH 批量间隔 ≈ 60s，与磁盘 `interval: 60` 一致；
- `2s` GPU、`5s` CPU/MEM 只出现在 Agent 帧（UI 卡片来源标签为 `AGENT`，见 `artifacts/final-main.png`）；
- 两台主机的 SSH 会话被复用（同一 SshClient），没有每次采集重新握手。

结论：**通过**（SSH 会话频率不超过磁盘节奏，高频走 Agent）。

---

## 3. ring → line 历史缓冲

测试配置：本地 CPU `displayMode: ring`、`interval: 2`，运行约 50 秒积累历史。

- 修改为 `displayMode: line` 后（FileSystemWatcher 热重载），日志：

```
04:06:29.404 [INFO ] Config: 检测到 config.json 变更，热重载中…
04:06:29.410 [INFO ] Scheduler: 配置热重载：实例 5 个（新增 0、删除 0、修改 1），缓冲未清空
```

- 截图 `artifacts/switch-before.png`（环形，4.7%）与 `artifacts/switch-after.png`（切换后立刻出现完整历史折线，7.4%）；
- 相关单测：`Resize_PreservesHistory_WhenSwitchingRingToLine`、`HiddenInstances_StillAccumulateHistory`。

结论：**通过**。

---

## 4. interval < 10s 的 Agent 强制规则

配置加载（单测 `IntervalBelow10_WithoutAgentBlock_AddsAgentAndWarns` /
`IntervalBelow10_WithAgentDisabled_IsForcedEnabled_AndWarned`）：

- 未配置 `agent` 块：自动补全 `agent.enabled: true`、`path: "~/.monitor-agent"`，记 warning
  “interval < 10s 已强制启用 Agent”；
- `agent.enabled: false`：自动改为 true 并 warning；
- 本地指标 `interval: 2` 不受此规则影响（不强制 Agent，已验证）。

运行期（noexec 服务器）：CPU `interval: 5` 的卡片显示 `Blocked`：

```
Agent 但部署失败: noexec: noexec 或不可执行: /run/lock/lmon-agent
MONITOR_OPTS=rw,nosuid,nodev,noexec,relatime,size=5120k,inode64
bash: line 1: /run/lock/lmon-agent/state/.probe.sh: Permission denied
MONITOR_PROBE_RC=126
```

并且该主机没有产生任何 5s 级 SSH 批量（只有 60s 磁盘批量的日志）。  
单测 `HighFrequencyWithoutAgent_IsBlocked_AndNeverUsesSsh` 也断言 SSH 调用次数为 0。

结论：**通过**。

---

## 5. hidden 指标只出现在悬浮球

测试配置（`artifacts/acceptance-hidden/`）：

- 本地 `mem`：`enabled: true`、`displayMode: hidden`、`interval: 5`；
- `floating-ball.json` items：`local|mem`（合法引用）与 `local|gpu|5`（不存在的失效引用）。

实测截图：

- `artifacts/hidden-main.png`：主窗口只有 CPU 与 C:\ 磁盘卡片，**没有内存卡片**；
- `artifacts/hidden-ball1.png`：悬浮球显示 `内存 44%` 圆环与 `local` 来源；
- `artifacts/hidden-ball2.png`：轮播到失效项，显示灰色占位 **“配置已失效”**（原因在 Tooltip）。

单测：`BallItem_HiddenMetric_IsValid`、`BallItem_MissingInstance_IsInvalid`。

结论：**通过**。

---

## 6. noexec 部署失败与降级

服务器：clab，`agent.path = /run/lock/lmon-agent`（`findmnt` 显示该挂载为 `noexec`）。

CLI：

```powershell
Monitor.exe --config %TEMP%\noexec-config.json --agent-deploy clab
```

输出：

```json
{
  "serverId": "clab",
  "state": "deployfailed",
  "detail": "noexec: noexec 或不可执行: /run/lock/lmon-agent\nMONITOR_OPTS=rw,nosuid,nodev,noexec,relatime,size=5120k,inode64\nbash: line 1: /run/lock/lmon-agent/state/.probe.sh: Permission denied\nMONITOR_PROBE_RC=126",
  "binaryPath": "C:\\Users\\you\\AppData\\Local\\LMonitor\\agents\\linux-x64\\monitor-agent",
  "remotePath": "/run/lock/lmon-agent"
}
```

UI（`artifacts/noexec.png`）：

- 服务器标题：`Agent: DeployFailed: noexec: noexec 或不可执行: /run/lock/lmon-agent ...`；
- CPU/MEM（`interval: 5`）：`Blocked`（紫色，“Agent 不可用”）；
- 磁盘 `/`、`/mnt/data`（`interval: 60`）：SSH 正常，分别 50.0% / 20.9%；
- 同时 `--once --host clab --metrics disk:/` 仍返回 `ok`（source=ssh）。

结论：**通过**。

---

## 7. 配置编辑保存 → 热重载（不重启）

通过 UI Automation 打开配置编辑页，把本地 CPU `interval` 从 2 改为 3，点击“保存并热重载”：

```
04:33:40.817 [INFO ] Config: 配置已保存，触发热重载
04:33:41.220 [INFO ] Config: 检测到 config.json 变更，热重载中…
04:33:41.225 [INFO ] Scheduler: 配置热重载：实例 14 个（新增 0、删除 0、修改 1），缓冲未清空
```

配置文件落盘为 `interval: 3`；进程 PID 未变化；主窗口卡片子标题立即显示 `3s · line`。  
另外用外部编辑 `config.json` 验证了 `interval` 修改、`displayMode` 修改（修改 2 个实例）与
Agent 部署配置变化的增量重载（Agent 自动重新部署并保留历史缓冲）。

结论：**通过**。

---

## 8. Unsupported 不崩溃、不误报为 Error

CLI（自定义 GPU 命令 `echo hello`）：

```json
{
  "items": [
    {
      "key": "clab|gpu|0",
      "status": "unsupported",
      "error": "无法识别的 GPU 输出（支持 nvidia-smi CSV / rocm-smi --json）"
    }
  ]
}
```

并输出：

```
SKIPPED: unsupported command for metric 'clab|gpu|0' (无法识别的 GPU 输出...)
```

UI（自定义磁盘命令 `echo hello`，见 `artifacts/switch-before.png`）：

- 卡片黄色边框、状态 `Unsupported: df 输出无法识别（期望 df -B1M 的列格式）`；
- 不崩溃、不显示为 Error（红色）。

结论：**通过**。

---

## 9. UI 改版（分组图表 / 柱状 / 主题 / 矩形悬浮球）

本地配置（`%LOCALAPPDATA%\LMonitor\config.json`）3090 配置 8 张 GPU、clab 配置 2 个磁盘，
以 `--demo` 启动做视觉验证（真实采集逻辑未改）。

主窗口：

- 3090 的 8 张 GPU 合并为一张折线图：8 种颜色、线末端 `GPU 0..7` 同色标签自动避让，
  总结文字 `GPU [0, 1, 2, 3, 4, 5, 6, 7] | 空闲 0 / 8`（`artifacts/screenshots/main-scroll2.png`）；
- 将 `displayMode` 临时改为 `bar`：同一卡片渲染 8 根彩色柱（`main-bar2.png`）；
- 磁盘卡片下拉切换占用率/剩余空间；CPU 卡片显示 `36 逻辑核`；
- 卡片顺序 GPU → 磁盘 → CPU → 内存；
- 深色/浅色主题：`main-light3.png`，主题写入 `app.theme`，主窗口/悬浮球/日志/标题栏同步切换；
- GPU 下拉切换利用率/显存/温度，磁盘切换占用率/剩余空间。

悬浮球：

- `position.width=480` → 窗口 480×120，宽高比 4:1；
- `kind=metric` GPU（3090 的 8 张卡）：**合并为一张 8 线折线图**，顶部是指标，底部显示服务器：
  `3090 | 空闲 0 / 8`（`ball-gpu-merged.png`），不再是一排 8 个独立小图；
- `kind=server` clab（cpu/mem/disk，diskMeasure=free）：3 个分组——CPU 折线、内存折线、
  2 个磁盘合并的多柱图；顶部是服务器，底部显示指标：`CPU | 36 逻辑核`、`内存 | 剩余 … GiB`、
  `磁盘剩余空间 | 共剩余 … GiB`（`ball-clab-groups.png`）；
- `kind=metric` 磁盘（free）：2 个磁盘合并为一张多柱图，摘要
  `3090 | 共剩余 … GiB`（`ball-disk-merged.png`）；
- 主题切换后悬浮球即时重绘；旧版 `{serverId,type,selector}` 条目自动迁移（单测覆盖）。

单测：`dotnet test tests\Monitor.Tests\Monitor.Tests.csproj` → **66 passed / 0 failed**。

结论：**通过**。

---

## 10. GPU 空闲判定 / 跟踪组提醒 / 菜单可读性

- **GPU 空闲判定**：利用率 <10% 且显存 <=20 MiB；4 MiB 的 gdm/驱动占用视为空闲。
  单测 `Idle_RequiresLowUtilizationAndLowMemory` 覆盖 4 MiB、64 MiB、42% 利用率三种情况。
- **跟踪组**：配置 `trackGroups`（如 `"[0, 1, 2, 3], [4, 5, 6, 7]"`），全部 GPU 空闲 5 分钟后提醒，
  之后 15 分钟、1 小时、2 小时、6 小时提醒，之后每 6 小时；单张卡恢复工作即重置。
  单测 `Tracker_AlertsAtFiveThenFifteenMinutes_AndResetsWhenOneGpuBusy` 用模拟时钟验证 5/15 分钟与重置，
  `Tracker_SkipsDemoSnapshots` 验证 Demo 不提醒；未等待真实 5 分钟。
- **右键菜单**：浅色主题下悬浮球/托盘右键菜单此前为浅底浅字；新增主题 ContextMenu/MenuItem 模板，
  截图 `ball-context-light2.png`（文字为深色，可读）。
- 单测：`dotnet test tests\Monitor.Tests\Monitor.Tests.csproj` → **66 passed / 0 failed**。

结论：**通过**。

---

## 附加实测

| 项目 | 结果 |
|---|---|
| Agent 心跳超时自终止 | 关闭 Hub 进程后 45 秒内，两台服务器上的 `monitor-agent` 进程均退出（无孤儿进程） |
| Agent 升级 | 修改 clab CPU interval 5→6 后热重载：旧进程 12638 断开（累计 17 帧）→ 上传 → 新进程 12994 启动并连接，缓冲保留 |
| Agent 卸载 | `--agent-uninstall clab` 返回 `stopped/已卸载`，`/home/monitor/.monitor-agent` 不存在 |
| Agent 非 root | 两台测试机均以普通用户运行 Agent，未使用 sudo |
| 单实例 | 第二次启动 `dist\Monitor.exe` 退出码 0，进程数仍为 1，已有窗口被激活 |
| 阈值告警 | 本地磁盘阈值 1%/2% 触发：Windows Toast（H.NotifyIcon）+ 自定义 Toast + 卡片变红，日志 `Alert: local · C:\ 达到 64.2%（阈值 2%）`，见 `artifacts/toast-screen10.png` |
| 打包 | `scripts\build.ps1` → `dist\Monitor.exe` 192.7 MiB；CLI `--list` / `--once` 正常；内嵌 16.7 MiB Agent 并发部署 2 台服务器成功 |
| Demo 模式 | `app.demoMode: true` 时暂停真实采集，卡片来源为 `DEMO`，横幅提示“演示模式”（`artifacts/demo4.png`） |
| 本地采集 | 无管理员权限：受限模式（PerformanceCounter + DriveInfo），本地 AMD RX 580 仍由 LHM 提供 GPU 负载/显存/温度/功耗 |
| 悬浮球服务器组 | `artifacts/final-ball.png`：clab 的 CPU/MEM/磁盘迷你环组 |

---

## 测试资源说明

- 所有远端操作均为只读探测与用户目录内 Agent 部署；未修改他人目录、未安装系统包、未使用 sudo。
- noexec 验证使用 clab 的 `/run/lock`（world-writable、noexec）；部署器在检测到 noexec 后即中止，
  未上传 Agent；探针脚本与临时目录 `/run/lock/lmon-agent` 已删除。
- 3090 上部署目录为 `/home/monitor/.monitor-agent`，clab 上为 `/home/monitor/.monitor-agent`；
  验证结束后停止应用，两个 Agent 均在心跳超时后自行退出（`ps` 无残留进程）。
