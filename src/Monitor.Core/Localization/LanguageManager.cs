using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace LMonitor.Core.Localization;

/// <summary>
/// In-process UI localization. UI strings are authored in Chinese; every visible label,
/// dialog, status and tooltip is looked up here. Switching language raises Changed so open
/// windows can re-apply their static labels and rebuild generated views without a restart.
/// </summary>
public static class LanguageManager
{
    public const string Chinese = "zh";
    public const string English = "en";

    private static readonly (string Zh, string En)[] Pairs =
    {
        // Main window / shared
        ("LMonitor · 多服务器资源监控", "LMonitor · Multi-server resource monitor"),
        ("LMonitor — 多服务器资源监控", "LMonitor — Multi-server resource monitor"),
        ("配置编辑 · LMonitor", "Configuration · LMonitor"),
        ("语言", "Language"),
        ("中文", "中文"),
        ("English", "English"),
        ("暂停监控", "Pause monitoring"),
        ("继续监控", "Resume monitoring"),
        ("配置编辑", "Configuration"),
        ("显示悬浮球", "Show floating ball"),
        ("隐藏悬浮球", "Hide floating ball"),
        ("显示主窗口", "Show main window"),
        ("浅色主题", "Light theme"),
        ("深色主题", "Dark theme"),
        ("退出", "Exit"),
        ("切换到浅色主题", "Switch to light theme"),
        ("切换到深色主题", "Switch to dark theme"),
        ("开机自启", "Start with Windows"),
        ("配置编辑…", "Configuration…"),
        ("运行日志", "Runtime log"),
        ("只看警告/错误", "Warnings/errors only"),
        ("清空", "Clear"),
        ("折叠日志", "Collapse log"),
        ("展开日志", "Expand log"),
        ("本机 (Windows)", "Local (Windows)"),
        ("本机", "Local machine"),
        ("正常", "OK"),
        ("错误", "Errors"),
        ("阻塞", "Blocked"),
        ("不支持", "Unsupported"),
        ("配置告警", "Config warnings"),
        ("已暂停", "Paused"),
        ("等待数据", "Waiting for data"),
        ("采集失败", "Collection failed"),
        ("需 Agent", "Agent required"),
        ("空闲", "Idle"),
        ("平均占用", "avg usage"),
        ("平均占用 {0}%", "avg usage {0}%"),
        ("共剩余", "total free"),
        ("共剩余 {0} GiB", "{0} GiB total free"),
        ("禁用", "Disabled"),
        ("剩余", "free"),
        ("已用", "used"),
        ("平均", "avg"),
        ("逻辑核", "logical cores"),
        ("逻辑核未知", "logical cores unknown"),
        ("磁盘", "Disk"),
        ("磁盘占用", "Disk usage"),
        ("磁盘剩余空间", "Disk free"),
        ("内存", "Memory"),
        ("GPU 利用率", "GPU utilization"),
        ("GPU利用率", "GPU utilization"),
        ("显存利用率", "VRAM usage"),
        ("GPU显存", "GPU VRAM"),
        ("GPU温度", "GPU temperature"),
        ("GPU 温度", "GPU temperature"),
        ("温度", "Temperature"),
        ("占用率", "Usage"),
        ("剩余空间", "Free space"),
        ("GPU 可用", "GPU available"),
        ("严重告警", "Critical alert"),
        ("告警", "Alert"),
        ("{0} · {1} 达到 {2}%（阈值 {3}%）", "{0} · {1} reached {2}% (threshold {3}%)"),
        ("{0} · GPU 组 {1} 已连续空闲 {2}，现在可用", "{0} · GPU group {1} has been idle for {2} and is now available"),
        ("{0} 分钟", "{0} min"),
        ("{0} 小时", "{0} h"),
        ("配置已失效", "Configuration is no longer valid"),
        ("未配置悬浮球条目", "No floating-ball entries configured"),
        ("指标 · {0}", "Metric · {0}"),
        ("服务器 · {0}", "Server · {0}"),
        ("指标 · ?", "Metric · ?"),
        ("服务器 · ?", "Server · ?"),
        ("指标类型 '{0}' 无法识别", "Unknown metric type '{0}'"),
        ("配置已失效：选中的服务器下没有启用的该类型指标（或 GPU/磁盘过滤条件不匹配）", "Configuration is no longer valid: the selected servers have no enabled metric of this type (or the GPU/disk filter does not match)"),
        ("配置已失效：该服务器没有选中的启用指标", "Configuration is no longer valid: this server has no selected enabled metrics"),
        ("未配置 serverId", "serverId is not configured"),
        ("服务器已禁用", "Server disabled"),
        ("服务器 '{0}' 不存在", "Server '{0}' does not exist"),
        ("单击切换下一项", "Click to switch to the next item"),
        ("拖动移动", "Drag to move"),
        ("右键菜单", "Right-click menu"),
        ("锁定位置", "Lock position"),
        ("锁定悬浮球位置", "Lock floating-ball position"),
        ("悬浮球鼠标穿透", "Floating-ball click-through"),
        ("下一项", "Next item"),
        ("鼠标穿透", "Click-through"),
        ("清理失效项", "Remove invalid entries"),
        ("全部", "all"),
        ("已连接", "Connected"),
        ("未连接", "Not connected"),
        ("部署中", "Deploying"),
        ("等待部署", "Waiting for deployment"),
        ("等待启用", "Waiting for enablement"),
        ("未初始化", "not initialized"),
        ("刚刚", "just now"),
        ("可用", "available"),
        ("完整模式（LibreHardwareMonitor）", "Full mode (LibreHardwareMonitor)"),
        ("不可用（降级到 PerformanceCounter + DriveInfo）", "unavailable (falling back to PerformanceCounter + DriveInfo)"),
        ("不支持的格式", "Unsupported format"),
        ("已阻塞", "Blocked"),
        ("Agent 不可用", "Agent unavailable"),
        ("不支持的输出格式", "Unsupported output format"),
        ("正在使用生成数据（app.demoMode / --demo），不会连接真实服务器", "Generated data in use (app.demoMode / --demo); real servers are not contacted"),
        ("演示模式：正在使用生成数据（app.demoMode / --demo），不会连接真实服务器", "Demo mode: generated data in use (app.demoMode / --demo); real servers are not contacted"),
        ("演示数据", "Demo data"),
        ("受限模式（PerformanceCounter + DriveInfo，GPU 传感器可能不可用）", "Restricted mode (PerformanceCounter + DriveInfo; GPU sensors may be unavailable)"),
        ("无真实数据，已自动回退为演示数据（配置不可达或首次启动）", "No real data; automatically fell back to demo data (config unreachable or first launch)"),
        ("演示模式已启用（生成数据，不代表真实服务器状态）", "Demo mode enabled (generated data, not real server state)"),
        ("15 秒内没有收到真实数据，已自动回退为演示数据", "No real data received in 15 s; fell back to demo data"),
        ("本地采集器未初始化", "Local collector is not initialized"),
        ("本地 CPU 采样不可用", "Local CPU sampling is unavailable"),
        ("GlobalMemoryStatusEx 调用失败", "GlobalMemoryStatusEx call failed"),
        ("无法解析盘符: {0}", "Cannot resolve drive letter: {0}"),
        ("驱动器未就绪: {0}", "Drive not ready: {0}"),
        ("SSH 输出缺失（命令未执行或被中断）", "SSH output missing (command not executed or interrupted)"),
        ("SSH 采集失败", "SSH collection failed"),
        ("配置未加载", "Configuration is not loaded"),
        ("服务器 '{0}' 已禁用", "Server '{0}' is disabled"),
        ("服务器 '{0}' 不存在", "Server '{0}' does not exist"),
        ("未检测到本地 GPU（LibreHardwareMonitor / nvidia-smi 均无结果）", "No local GPU detected (neither LibreHardwareMonitor nor nvidia-smi returned a result)"),
        ("Agent 二进制缺失：请先运行 build-agent 或在 app.agentBinaryPath 指定 linux-x64 二进制", "Agent binary is missing: run build-agent or set app.agentBinaryPath to a linux-x64 binary"),
        ("命令退出码 {0}", "Command exited with code {0}"),
        ("解析失败: {0}", "Parse failed: {0}"),
        ("采集模式: {0}\n管理员权限: {1}\nLibreHardwareMonitor: {2}", "Collection mode: {0}\nAdministrator: {1}\nLibreHardwareMonitor: {2}"),
        ("本机 · {0}", "Local machine · {0}"),
        ("正常 {0} · 错误 {1} · 阻塞 {2} · 不支持 {3}", "OK {0} · Errors {1} · Blocked {2} · Unsupported {3}"),
        (" · 配置告警 {0}", " · Config warnings {0}"),
        (" · 已暂停", " · Paused"),
        ("错误 {0}", "Errors {0}"),
        ("错误 {0}: {1}", "Errors {0}: {1}"),
        ("阻塞 {0}", "Blocked {0}"),
        ("不支持 {0}", "Unsupported {0}"),
        ("更新于刚刚", "Updated just now"),
        ("更新于 {0} 前", "Updated {0} ago"),
        ("{0} 逻辑核", "{0} logical cores"),
        ("剩余 {0} GiB", "{0} GiB free"),
        ("剩余 {0} GiB / 共 {1} GiB", "{0} GiB free / {1} GiB total"),
        ("已用 {0}%", "{0}% used"),
        ("平均 {0}%", "avg {0}%"),
        ("平均 {0}°C", "avg {0}°C"),
        ("空闲 {0} / {1}", "Idle {0} / {1}"),
        ("GPU [{0}] | 空闲 {1} / {2}", "GPU [{0}] | Idle {1} / {2}"),
        ("磁盘 [{0}] | 共剩余 {1} GiB", "Disk [{0}] | {1} GiB free"),
        ("磁盘 [{0}] | 平均占用 {1}%", "Disk [{0}] | avg usage {1}%"),
        ("来源: {0}\n状态: {1}", "Source: {0}\nStatus: {1}"),
        ("{0}\n{1}\n来源: {2}\n状态: {3}", "{0}\n{1}\nSource: {2}\nStatus: {3}"),
        ("配置已失效", "Configuration is no longer valid"),
        ("{0}\n{1}", "{0}\n{1}"),

        // Server header / Agent diagnostics
        ("服务器: {0}", "Server: {0}"),
        ("SSH: {0}", "SSH: {0}"),
        ("认证: {0}", "Auth: {0}"),
        ("Agent: 等待启用", "Agent: waiting for enablement"),
        ("Agent: -", "Agent: -"),
        ("Agent: 未初始化", "Agent: not initialized"),
        ("Agent: 已连接{0}", "Agent: connected{0}"),
        (" ({0}前心跳)", " (heartbeat {0} ago)"),
        ("Agent: 部署中…", "Agent: deploying…"),
        ("Agent: 等待部署", "Agent: waiting for deployment"),
        ("Agent: 未连接", "Agent: not connected"),
        ("Agent: DeployFailed: {0}", "Agent: DeployFailed: {0}"),
        ("Agent 状态: {0}", "Agent status: {0}"),
        ("Agent 详情: {0}", "Agent detail: {0}"),
        ("Agent 连接目标: {0}", "Agent endpoint: {0}"),
        ("Agent 二进制: {0}", "Agent binary: {0}"),
        ("Agent 远端路径: {0}", "Agent remote path: {0}"),
        ("最后心跳: {0}", "Last heartbeat: {0}"),
        ("错误: {0}", "Error: {0}"),
        ("最后错误: {0}", "Last error: {0}"),
        ("SSH 上次成功 {0}前", "SSH last succeeded {0} ago"),
        ("SSH 刚刚成功", "SSH just succeeded"),
        (" (刚刚有心跳)", " (heartbeat just now)"),
        (" ({0}前心跳)", " (heartbeat {0} ago)"),
        ("SSH 上次成功: {0}（{1}前）", "SSH last succeeded: {0} ({1} ago)"),
        ("SSH 尚未成功", "SSH has not succeeded yet"),
        ("连续失败: {0}", "Consecutive failures: {0}"),
        ("下次允许重试: {0}", "Next retry allowed: {0}"),

        // Config editor chrome
        ("本地", "Local"),
        ("服务器", "Servers"),
        ("悬浮球", "Floating ball"),
        ("SSH / 应用", "SSH / App"),
        ("JSON 预览", "JSON preview"),
        ("新增服务器", "Add server"),
        ("删除", "Delete"),
        ("测试连接", "Test connection"),
        ("刷新预览", "Refresh preview"),
        ("重新加载", "Reload"),
        ("取消", "Cancel"),
        ("保存并热重载", "Save and hot-reload"),
        ("关闭", "Close"),
        ("确定", "Confirm"),
        ("需要凭据", "Credentials required"),
        ("确认", "Confirm"),
        ("加载失败", "Load failed"),
        ("配置警告", "Configuration warnings"),
        ("部署 Agent", "Deploy Agent"),
        ("卸载 Agent", "Uninstall Agent"),
        ("部署 / 升级 Agent", "Deploy / upgrade Agent"),
        ("测试连接（echo ok + nvidia-smi -L）", "Test connection (echo ok + nvidia-smi -L)"),
        ("本地计算机", "Local computer"),
        ("启用本地采集", "Enable local collection"),
        ("本地 GPU 的 gpuIndices 同样是显示过滤器：采集全部 GPU，主窗口只渲染指定索引。", "Local gpuIndices is also a display filter: all GPUs are collected, and the main window renders only the selected indices."),
        ("指标（enabled / displayMode / interval 三独立语义）", "Metrics (independent enabled / displayMode / interval)"),
        ("添加本地指标", "Add local metric"),
        ("暂无服务器，点击“新增服务器”。", "No servers yet. Click “Add server”."),
        ("基本", "General"),
        ("启用（false 时级联禁用其下所有指标）", "Enabled (false disables all metrics under it)"),
        ("服务器 id", "Server id"),
        ("显示名（可选）", "Display name (optional)"),
        ("主机 / SSH 别名", "Host / SSH alias"),
        ("用户名", "User"),
        ("端口", "Port"),
        ("认证（禁止明文密码）", "Authentication (no plain-text passwords)"),
        ("模式", "Mode"),
        ("私钥路径（key 模式）", "Private key path (key mode)"),
        ("prompt：启动时用 PasswordBox 询问一次，仅内存持有；dpapi：从 %LOCALAPPDATA%\\LMonitor\\credentials 读取。", "prompt: ask once at startup with a PasswordBox; kept in memory only. dpapi: read from %LOCALAPPDATA%\\LMonitor\\credentials."),
        ("Agent（interval < 10s 的指标强制要求）", "Agent (required for metrics with interval < 10s)"),
        ("启用 Agent", "Enable Agent"),
        ("部署路径", "Deployment path"),
        ("心跳超时(秒)", "Heartbeat timeout (s)"),
        ("传输", "Transport"),
        ("连接方式", "Connection"),
        ("二进制覆盖路径", "Binary override path"),
        ("部署失败（不可写 / noexec / 网络不可达）时：interval >= 10s 的指标回落 SSH，interval < 10s 的指标 Blocked。", "If deployment fails (not writable / noexec / unreachable): metrics with interval >= 10s fall back to SSH; metrics with interval < 10s become Blocked."),
        ("指标", "Metric"),
        ("添加指标", "Add metric"),
        ("已暂停", "Paused"),
        ("启用悬浮球（启动时显示）", "Enable floating ball (show at startup)"),
        ("矩形悬浮球宽高比约 4:1。items 只决定悬浮球展示什么：displayMode=hidden 的指标也可以被引用；引用失效时显示灰色占位“配置已失效”。", "The rectangular floating ball has an aspect ratio near 4:1. Items choose what the ball shows; metrics with displayMode=hidden can still be referenced. Invalid references show a grey “Configuration is no longer valid” placeholder."),
        ("锁定位置", "Lock position"),
        ("鼠标穿透（从托盘菜单关闭）", "Click-through (disable from tray menu)"),
        ("宽度(px)", "Width (px)"),
        ("轮播间隔(秒)", "Rotation interval (s)"),
        ("悬停暂停", "Pause on hover"),
        ("轮播条目", "Rotation entries"),
        ("kind=metric：类型单选 + 服务器多选；kind=server：服务器单选 + 类型多选。GPU/磁盘可另行勾选 id/路径；子项超过 4 个时自动强制 GPU 折线、磁盘柱状。", "kind=metric: one type + multiple servers. kind=server: one server + multiple types. GPU/disk can additionally select ids/paths. More than 4 sub-items forces GPU line and disk bar charts."),
        ("空列表 = 默认每个服务器一个条目（全部启用指标）。", "Empty list = one default entry per server (all enabled metrics)."),
        ("添加指标条目", "Add metric entry"),
        ("添加服务器条目", "Add server entry"),
        ("已清理 {0} 个失效条目（保存后生效）", "Removed {0} invalid entries (effective after save)"),
        ("没有失效条目。", "No invalid entries."),
        ("清理失效项", "Remove invalid entries"),
        ("应用", "Application"),
        ("batchPerHost（每主机合并为一次批量执行）", "batchPerHost (combine into one batch per host)"),
        ("useControlMaster（SSH.NET 不支持，仅保留配置项）", "useControlMaster (not supported by SSH.NET; config only)"),
        ("连接超时(秒)", "Connect timeout (s)"),
        ("命令超时(秒)", "Command timeout (s)"),
        ("历史点数（line）", "History points (line)"),
        ("Agent Hub 端口", "Agent Hub port"),
        ("Agent 二进制路径（可选）", "Agent binary path (optional)"),
        ("演示模式（生成数据，不连接服务器）", "Demo mode (generated data, no servers)"),
        ("15 秒无真实数据时自动回退演示数据", "Fall back to demo data after 15 s without real data"),
        ("开机自启（注册表 HKCU Run）", "Start with Windows (HKCU Run)"),
        ("启动时显示悬浮球", "Show floating ball at startup"),
        ("主题（dark / light）", "Theme (dark / light)"),
        ("语言（中文 / English）", "Language (Chinese / English)"),
        ("保存后 FileSystemWatcher 触发热重载，无需重启进程。", "Saving triggers FileSystemWatcher hot reload; no restart required."),
        ("修改后点击“保存并热重载”。", "Edit, then click “Save and hot-reload”."),
        ("指标", "Metrics"),
        ("启用采集", "Collect"),
        ("类型", "Type"),
        ("间隔(秒)", "Interval (s)"),
        ("渲染", "Render"),
        ("显示度量", "Measure"),
        ("自定义名称", "Display name"),
        ("warn(%)", "warn (%)"),
        ("critical(%)", "critical (%)"),
        ("自定义命令（可选，未知格式 → Unsupported）", "Custom command (optional; unknown format → Unsupported)"),
        ("GPU 索引（显示过滤器）", "GPU indices (display filter)"),
        ("GPU 跟踪组（如 [0,1,2,3], [4,5,6,7]）", "GPU track groups (e.g. [0,1,2,3], [4,5,6,7])"),
        ("厂商", "Vendor"),
        ("磁盘路径（逗号分隔）", "Disk paths (comma-separated)"),
        ("(默认)", "(default)"),
        ("(默认 利用率)", "(default: utilization)"),
        ("(默认 占用率)", "(default: usage)"),
        ("GPU 度量", "GPU measure"),
        ("磁盘度量", "Disk measure"),
        ("GPU 索引（逗号分隔，空=全部）", "GPU indices (comma-separated, empty=all)"),
        ("磁盘路径（逗号分隔，空=全部）", "Disk paths (comma-separated, empty=all)"),
        ("类型：", "Types:"),
        ("服务器：", "Servers:"),
        ("删除该指标", "Delete this metric"),
        ("正在测试 {0} …", "Testing {0}…"),
        ("测试连接成功", "Connection test succeeded"),
        ("测试连接失败", "Connection test failed"),
        ("测试连接成功 · {0}", "Connection test succeeded · {0}"),
        ("测试连接失败 · {0}", "Connection test failed · {0}"),
        ("请先选择服务器", "Select a server first"),
        ("请先保存配置，再部署 Agent（Agent 部署读取已保存的服务器与指标配置）。", "Save the configuration before deploying the Agent (deployment reads the saved server and metric configuration)."),
        ("部署/升级 Agent 到 '{0}'？\n将上传 linux-x64 Agent 并用 SSH 反向隧道连接 Hub。", "Deploy/upgrade the Agent to '{0}'?\nThis uploads the linux-x64 Agent and connects the Hub through an SSH reverse tunnel."),
        ("正在部署 Agent 到 {0} …", "Deploying Agent to {0}…"),
        ("Agent 部署结果 · {0}", "Agent deployment result · {0}"),
        ("Agent 部署失败", "Agent deployment failed"),
        ("卸载 '{0}' 上的 Agent？\n将停止进程并删除远端 bin/ state/ 目录。", "Uninstall the Agent on '{0}'?\nThis stops the process and removes remote bin/ state/ directories."),
        ("正在卸载 {0} 上的 Agent …", "Uninstalling Agent on {0}…"),
        ("Agent 卸载失败", "Agent uninstall failed"),
        ("删除服务器 '{0}'？", "Delete server '{0}'?"),
        ("配置校验失败，无法保存", "Configuration validation failed; cannot save"),
        ("悬浮球条目 {0} 无效：{1}", "Floating-ball entry {0} is invalid: {1}"),
        ("保存前有以下警告（含自动修复）：\n\n{0}\n\n是否继续保存？", "The following warnings (including automatic fixes) were found before saving:\n\n{0}\n\nContinue saving?"),
        ("已保存，热重载生效中…", "Saved; hot reload is taking effect…"),
        ("保存失败: {0}", "Save failed: {0}"),
        ("放弃未保存的修改并重新加载？", "Discard unsaved changes and reload?"),
        ("已重新加载", "Reloaded"),
        ("预览失败: {0}", "Preview failed: {0}"),
        ("配置已保存，触发热重载", "Configuration saved; hot reload triggered"),
        ("配置文件加载失败:\n{0}\n\n路径: {1}", "Failed to load configuration:\n{0}\n\nPath: {1}"),
        ("LMonitor 启动失败:\n{0}", "LMonitor failed to start:\n{0}"),
        ("发生未处理异常（已记录日志）:\n{0}", "Unhandled exception (logged):\n{0}"),
        ("打开配置编辑失败: {0}", "Failed to open configuration editor: {0}"),

        // Floating ball
        ("LMonitor 悬浮球", "LMonitor floating ball"),
        ("悬浮球配置已热重载", "Floating-ball configuration hot-reloaded"),
        ("服务器 {0}\n{1}@{2}:{3}", "Server {0}\n{1}@{2}:{3}"),
        ("私钥 passphrase（{0}）", "Private-key passphrase ({0})"),
        ("单击切换下一项 · 拖动移动 · 右键菜单", "Click to switch item · drag to move · right-click menu"),

        // Log / settings
        ("配置已保存", "Configuration saved"),
        ("检测到 config.json 变更，热重载中…", "Detected config.json change; hot reloading…"),
        ("配置热重载：实例 {0} 个（新增 {1}、删除 {2}、修改 {3}），缓冲未清空", "Config hot reload: {0} instances (added {1}, deleted {2}, modified {3}); history buffers kept"),
        ("未配置：采集并显示全部 GPU（种子实例 GPU 0）", "not configured: collect and display all GPUs (seed instance GPU 0)"),
        ("监控已暂停", "Monitoring paused"),
        ("监控已恢复", "Monitoring resumed"),
        ("缓冲未清空", "history buffers kept"),
        ("配置热重载", "Configuration hot reload"),
        ("热重载中", "hot reloading"),
        ("检测到", "Detected"),
        ("未配置", "not configured"),
        ("种子实例", "seed instance"),
        ("采集并显示全部 GPU", "collect and display all GPUs"),
        ("新增", "added"),
        ("修改", "modified"),
        ("实例", "instances"),
        ("演示模式已启用：不进行真实 SSH/Agent 采集，界面由生成数据驱动", "Demo mode enabled: no real SSH/Agent collection; the UI is driven by generated data"),
        ("用户暂停监控", "User paused monitoring"),
        ("用户恢复监控", "User resumed monitoring"),
        ("已切换到浅色主题", "Switched to light theme"),
        ("已切换到深色主题", "Switched to dark theme"),
        ("保存主题设置失败: {0}", "Failed to save theme setting: {0}"),
        ("浮球配置已热重载", "Floating-ball configuration hot-reloaded"),
    };

    private static readonly Dictionary<string, string> ToEnglish = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> ToChinese = new(StringComparer.Ordinal);
    private static readonly (string Zh, string En)[] LogPhrases;

    static LanguageManager()
    {
        foreach (var (zh, en) in Pairs)
        {
            ToEnglish[zh] = en;
            if (!ToChinese.ContainsKey(en) || en == "中文") ToChinese[en] = zh;
        }
        LogPhrases = Pairs
            .Where(p => p.Zh.Length >= 2)
            .OrderByDescending(p => p.Zh.Length)
            .ToArray();
    }

    public static string Language { get; private set; } = Chinese;
    public static bool IsEnglish => Language.Equals(English, StringComparison.OrdinalIgnoreCase);
    public static event Action? Changed;

    public static void SetLanguage(string? language)
    {
        var value = string.Equals(language, English, StringComparison.OrdinalIgnoreCase) ? English : Chinese;
        if (value == Language) return;
        Language = value;
        try { Changed?.Invoke(); } catch { }
    }

    /// <summary>Exact translation; returns the input when no entry exists.</summary>
    public static string T(string chinese)
    {
        if (!IsEnglish || string.IsNullOrEmpty(chinese)) return chinese;
        return ToEnglish.TryGetValue(chinese, out var english) ? english : chinese;
    }

    /// <summary>Translate a template, then apply String.Format arguments.</summary>
    public static string F(string chinese, params object?[] args)
    {
        var template = T(chinese);
        try
        {
            return string.Format(template, args);
        }
        catch (FormatException)
        {
            return chinese;
        }
    }

    /// <summary>Exact translation in the current direction, used for existing static controls.</summary>
    public static string TranslateToCurrent(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return IsEnglish
            ? (ToEnglish.TryGetValue(text, out var en) ? en : text)
            : (ToChinese.TryGetValue(text, out var zh) ? zh : text);
    }

    /// <summary>
    /// Best-effort translation for details and error text produced by collectors. Exact UI strings
    /// and a few common formatted shapes are translated first; remaining known phrases are replaced
    /// while preserving addresses/paths/numbers.
    /// </summary>
    public static string TranslateDynamic(string text)
    {
        if (!IsEnglish || string.IsNullOrEmpty(text)) return text;
        if (ToEnglish.TryGetValue(text, out var exact)) return exact;

        var result = text;
        result = Regex.Replace(result, @"^(\d+) 逻辑核$", "$1 logical cores");
        result = Regex.Replace(result, @"^剩余\s*([\d.,]+)\s*GiB\s*/\s*共\s*([\d.,]+)\s*GiB$",
            "$1 GiB free / $2 GiB total");
        result = Regex.Replace(result, @"^剩余\s*([\d.,]+)\s*GiB$", "$1 GiB free");
        result = Regex.Replace(result, @"^共剩余\s*([\d.,]+)\s*GiB$", "$1 GiB total free");
        result = Regex.Replace(result, @"^平均占用\s*([\d.,]+)%$", "avg usage $1%");
        result = Regex.Replace(result, @"^已用\s*([\d.,]+)%$", "$1% used");
        result = Regex.Replace(result, @"^空闲\s*(\d+)\s*/\s*(\d+)$", "Idle $1 / $2");
        result = Regex.Replace(result, @"^无法解析盘符:\s*(.+)$", "Cannot resolve drive letter: $1");
        result = Regex.Replace(result, @"^驱动器未就绪:\s*(.+)$", "Drive not ready: $1");
        result = Regex.Replace(result, @"^服务器 '(.+)' 已禁用$", "Server '$1' is disabled");
        result = Regex.Replace(result, @"^服务器 '(.+)' 不存在$", "Server '$1' does not exist");
        result = Regex.Replace(result, @"^命令退出码\s*(\d+)$", "Command exited with code $1");
        result = Regex.Replace(result, @"^命令退出码\s*(\d+):\s*(.+)$", "Command exited with code $1: $2");
        result = Regex.Replace(result, @"^解析失败:\s*(.+)$", "Parse failed: $1");

        foreach (var (zh, en) in LogPhrases)
        {
            result = result.Replace(zh, en, StringComparison.Ordinal);
        }
        return result;
    }

    /// <summary>Best-effort translation for log lines (timestamps/sources remain intact).</summary>
    public static string TranslateLog(string text) => TranslateDynamic(text);
}
