using System.Globalization;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Config;

/// <summary>
/// 配置校验 + 实例展开。这里是契约的落地点：
///  1. 实例唯一键 (serverId, type, selector)；
///  2. 三轴语义（enabled / displayMode / floating-ball items）互不影响；
///  3. interval &lt; 10s 的服务器指标必须启用 Agent（缺省/关闭都会自动补全并记 warning）；
///  4. GPU 的 gpuIndices 只是显示过滤器，采集永远全量（因此即使没有配置索引也会生成种子实例）。
///
/// 注意：Scheduler 在热重载时也会再次调用同样的规则（见 Scheduler.ApplyInstances），
/// 防止 FileSystemWatcher 绕过校验。
/// </summary>
public static class ConfigValidator
{
    public static ConfigLoadResult ValidateAndExpand(MonitorConfig config, int historyPoints = ConfigDefaults.LineHistoryPoints, string? configDir = null)
    {
        var result = new ConfigLoadResult { Config = config };
        config.App ??= new AppSettings();
        config.Ssh ??= new SshSettings();
        var linePoints = Clamp(config.App.HistoryPoints > 0 ? config.App.HistoryPoints : historyPoints, 10, 5000);
        config.App.HistoryPoints = linePoints;
        config.Ssh.ConnectTimeoutSeconds = Clamp(config.Ssh.ConnectTimeoutSeconds <= 0 ? 10 : config.Ssh.ConnectTimeoutSeconds, 1, 600);
        config.Ssh.CommandTimeoutSeconds = Clamp(config.Ssh.CommandTimeoutSeconds <= 0 ? 20 : config.Ssh.CommandTimeoutSeconds, 1, 3600);
        config.App.HubListenPort = Clamp(config.App.HubListenPort <= 0 ? 17301 : config.App.HubListenPort, 1, 65535);

        ExpandLocal(config, result, linePoints);
        ExpandServers(config, result, linePoints, configDir);

        if (result.Instances.Count == 0 && result.LoadError == null)
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.EmptyMetrics, "配置展开后没有任何启用的指标实例");
        }

        return result;
    }

    private static void ExpandLocal(MonitorConfig config, ConfigLoadResult result, int linePoints)
    {
        var local = config.Local;
        if (local == null)
        {
            result.Add(DiagnosticLevel.Info, DiagnosticCode.LocalDisabled, "未配置 local 段，本地计算机不采集");
            return;
        }
        if (!local.Enabled)
        {
            result.Add(DiagnosticLevel.Info, DiagnosticCode.LocalDisabled, "local.enabled=false，本地计算机不采集");
            return;
        }
        foreach (var mc in local.Metrics)
        {
            ExpandMetric(result, config, server: null, mc, isLocal: true, linePoints, configDir: null);
        }
    }

    private static void ExpandServers(MonitorConfig config, ConfigLoadResult result, int linePoints, string? configDir)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in config.Servers)
        {
            server.Id = (server.Id ?? "").Trim();
            if (server.Id.Length == 0)
            {
                result.Add(DiagnosticLevel.Error, DiagnosticCode.InvalidServerId, "服务器 id 不能为空，已跳过该服务器");
                continue;
            }
            if (server.Id.Equals("local", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(DiagnosticLevel.Error, DiagnosticCode.InvalidServerId, "服务器 id 不能使用保留名 'local'，已跳过", server.Id);
                continue;
            }
            if (!seenIds.Add(server.Id))
            {
                result.Add(DiagnosticLevel.Error, DiagnosticCode.DuplicateServerId, $"服务器 id '{server.Id}' 重复，已跳过后出现的定义", server.Id);
                continue;
            }
            if (!server.Enabled)
            {
                // 服务器级 false 级联禁用其下所有指标：不展开实例（不采集、不显示）。
                result.Add(DiagnosticLevel.Info, DiagnosticCode.ServerDisabled, $"服务器 '{server.Id}' 已禁用，其下指标级联禁用", server.Id);
                continue;
            }

            ResolveServerEndpoints(server, result, configDir);
            NormalizeAgent(server, result);

            // interval < 10s 规则：任何服务器指标都必须走 Agent。
            foreach (var mc in server.Metrics)
            {
                if (!InstanceKey.TryParseType(mc.Type, out var type) || type == MetricType.Unknown) continue;
                if (mc.Enabled == false) continue;
                var interval = NormalizeInterval(mc.Interval, type, result, server.Id, mc.Type, out _);
                if (interval >= ConfigDefaults.MinAgentIntervalSeconds) continue;

                var forced = ForceAgent(server, result);
                if (forced)
                {
                    result.Add(DiagnosticLevel.Warning, DiagnosticCode.AgentForcedByInterval,
                        $"interval < 10s 已强制启用 Agent：服务器 '{server.Id}' 的 {type.ToConfigName()} interval={interval.ToString("0.##", CultureInfo.InvariantCulture)}s",
                        server.Id, type.ToConfigName());
                }
                // 同一服务器只警告一次，避免多个高频指标刷屏
                break;
            }

            foreach (var mc in server.Metrics)
            {
                ExpandMetric(result, config, server, mc, isLocal: false, linePoints, configDir);
            }
        }
    }

    private static void ResolveServerEndpoints(ServerConfig server, ConfigLoadResult result, string? configDir)
    {
        server.Host = (server.Host ?? "").Trim();
        if (server.Host.Length == 0)
        {
            result.Add(DiagnosticLevel.Error, DiagnosticCode.MissingHost, $"服务器 '{server.Id}' 缺少 host，已跳过", server.Id);
            return;
        }

        var entry = SshConfigResolver.Resolve(server.Host);
        if (entry != null)
        {
            server.Host = entry.HostName;
            if (string.IsNullOrWhiteSpace(server.User) && entry.User != null) server.User = entry.User;
            if (server.Port is null or 0 && entry.Port.HasValue) server.Port = entry.Port;
            if (string.IsNullOrWhiteSpace(server.Auth?.KeyPath) && entry.IdentityFile != null)
            {
                server.Auth ??= new AuthConfig();
                server.Auth.KeyPath = entry.IdentityFile;
            }
            result.Add(DiagnosticLevel.Info, DiagnosticCode.Info, $"SSH 别名 '{entry.Alias}' 解析为 {entry.HostName}", server.Id);
        }

        if (string.IsNullOrWhiteSpace(server.User))
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.MissingUser, $"服务器 '{server.Id}' 未指定 user，连接可能失败", server.Id);
        }
        if (server.Port is null or 0) server.Port = 22;

        server.Auth ??= new AuthConfig();
        var mode = (server.Auth.Mode ?? "key").Trim().ToLowerInvariant();
        switch (mode)
        {
            case "key":
            case "prompt":
            case "dpapi":
                server.Auth.Mode = mode;
                break;
            default:
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidAuthMode,
                    $"服务器 '{server.Id}' 的 auth.mode='{server.Auth.Mode}' 无法识别，回退为 key", server.Id);
                server.Auth.Mode = "key";
                break;
        }

        if (server.Auth.Mode == "key")
        {
            var keyPath = server.Auth.KeyPath;
            if (string.IsNullOrWhiteSpace(keyPath))
            {
                keyPath = SshConfigResolver.FirstExistingKey();
                if (keyPath == null)
                {
                    result.Add(DiagnosticLevel.Warning, DiagnosticCode.KeyNotFound,
                        $"服务器 '{server.Id}' 未找到 SSH 私钥，将回退为启动时密码询问", server.Id);
                    server.Auth.Mode = "prompt";
                    return;
                }
                server.Auth.KeyPath = keyPath;
            }
            else
            {
                var expanded = PathExpander.Expand(keyPath);
                if (!File.Exists(expanded))
                {
                    result.Add(DiagnosticLevel.Warning, DiagnosticCode.KeyNotFound,
                        $"服务器 '{server.Id}' 的密钥不存在: {expanded}", server.Id);
                }
            }
        }
    }

    private static void NormalizeAgent(ServerConfig server, ConfigLoadResult result)
    {
        server.Agent ??= new AgentConfig();
        if (server.Agent.Enabled)
        {
            if (string.IsNullOrWhiteSpace(server.Agent.Path))
            {
                server.Agent.Path = "~/.monitor-agent";
                result.Add(DiagnosticLevel.Info, DiagnosticCode.AgentPathDefaulted,
                    $"服务器 '{server.Id}' 的 agent.path 缺省为 ~/.monitor-agent", server.Id);
            }
            var transport = (server.Agent.Transport ?? "grpc").Trim().ToLowerInvariant();
            if (transport != "grpc")
            {
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.AgentTransportUnsupported,
                    $"服务器 '{server.Id}' 的 agent.transport='{transport}' 暂不支持，使用 grpc", server.Id);
                transport = "grpc";
            }
            server.Agent.Transport = transport;
            server.Agent.HeartbeatTimeoutSeconds = Clamp(server.Agent.HeartbeatTimeoutSeconds <= 0 ? 30 : server.Agent.HeartbeatTimeoutSeconds, 5, 600);
            var connect = (server.Agent.Connect ?? "auto").Trim().ToLowerInvariant();
            if (connect is not ("auto" or "direct" or "tunnel"))
            {
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                    $"服务器 '{server.Id}' 的 agent.connect='{connect}' 无法识别，使用 auto", server.Id);
                connect = "auto";
            }
            server.Agent.Connect = connect;
        }
    }

    /// <summary>强制启用 Agent；返回是否发生了变更。</summary>
    private static bool ForceAgent(ServerConfig server, ConfigLoadResult result)
    {
        server.Agent ??= new AgentConfig();
        if (server.Agent.Enabled) return false;
        server.Agent.Enabled = true;
        if (string.IsNullOrWhiteSpace(server.Agent.Path)) server.Agent.Path = "~/.monitor-agent";
        return true;
    }

    private static void ExpandMetric(ConfigLoadResult result, MonitorConfig config, ServerConfig? server, MetricConfig mc,
        bool isLocal, int linePoints, string? configDir)
    {
        var serverId = server?.Id ?? "local";
        if (!InstanceKey.TryParseType(mc.Type, out var type) || type == MetricType.Unknown)
        {
            result.Add(DiagnosticLevel.Error, DiagnosticCode.UnknownMetricType,
                $"未知的指标类型 '{mc.Type}'（支持 cpu/mem/disk/gpu），已跳过", serverId, mc.Type);
            return;
        }

        if (mc.Enabled == false)
        {
            // 三轴语义：enabled=false 只表示“不采集”，因此不生成实例（既不采集也不显示）。
            return;
        }

        var interval = NormalizeInterval(mc.Interval, type, result, serverId, mc.Type, out var intervalSource);
        var displayMode = ParseDisplayMode(mc.DisplayMode, type, result, serverId, mc.Type);
        var capacity = ConfigDefaults.HistoryCapacity(displayMode, linePoints);
        var measure = NormalizeMeasure(mc.Measure, type, result, serverId, type);
        var trackGroups = ParseTrackGroups(mc.TrackGroups, type, result, serverId);
        var (warn, critical) = NormalizeThresholds(mc, result, serverId, type);
        var vendor = NormalizeVendor(mc.Vendor, type, isLocal, result, serverId);
        var command = string.IsNullOrWhiteSpace(mc.Command) ? null : mc.Command.Trim();

        if (command != null)
        {
            var supported = CommandShape.IsRecognized(type, command);
            if (!supported)
            {
                // 不认识的命令格式 → 实例仍然创建，运行期状态 Unsupported（不误报 Error）。
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.UnsupportedCommand,
                    $"无法识别 {type.ToConfigName()} 的自定义命令，运行时将标记为 Unsupported: {command}", serverId, type.ToConfigName());
            }
            else if (isLocal)
            {
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.UnsupportedCommand,
                    "本地指标不支持自定义命令，command 被忽略", serverId, type.ToConfigName());
                command = null;
            }
        }

        var paths = new List<string>();
        if (type == MetricType.Disk)
        {
            if (mc.Path != null && (mc.Paths == null || mc.Paths.Count == 0))
            {
                paths.Add(mc.Path);
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.SingleValuePathWrapped,
                    $"磁盘指标使用了单值 path，已包装为 paths 列表并记为 warning: {mc.Path}", serverId, "disk");
            }
            if (mc.Paths != null)
            {
                foreach (var p in mc.Paths)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    var v = p.Trim();
                    if (!paths.Contains(v)) paths.Add(v);
                }
            }
            if (paths.Count == 0)
            {
                result.Add(DiagnosticLevel.Error, DiagnosticCode.MissingDiskPaths,
                    "磁盘指标缺少 paths（采集目标），已跳过", serverId, "disk");
                return;
            }
        }
        else if (mc.Paths is { Count: > 0 } || mc.Path != null)
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                $"{type.ToConfigName()} 不支持 paths 字段，已忽略", serverId, type.ToConfigName());
        }

        var gpuIndices = new List<int>();
        var gpuDisplayFilter = new List<int>();
        if (type == MetricType.Gpu)
        {
            if (mc.GpuIndex.HasValue && (mc.GpuIndices == null || mc.GpuIndices.Count == 0))
            {
                gpuIndices.Add(mc.GpuIndex.Value);
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.SingleValueGpuIndexWrapped,
                    $"GPU 指标使用了单值 gpuIndex，已包装为 gpuIndices 列表并记为 warning: {mc.GpuIndex}", serverId, "gpu");
            }
            if (mc.GpuIndices != null)
            {
                foreach (var i in mc.GpuIndices)
                {
                    if (i < 0)
                    {
                        result.Add(DiagnosticLevel.Error, DiagnosticCode.DuplicateGpuIndex,
                            $"gpuIndices 含非法索引 {i}，已忽略该索引", serverId, "gpu");
                        continue;
                    }
                    if (!gpuIndices.Contains(i)) gpuIndices.Add(i);
                }
            }
            // 显示过滤器保留用户配置本身：空列表 = 显示全部 GPU。
            gpuDisplayFilter.AddRange(gpuIndices);
            if (gpuIndices.Count == 0)
            {
                // gpuIndices 为空表示“显示全部 GPU”；为了让调度器有采集入口，生成索引 0 的种子实例。
                gpuIndices.Add(0);
                result.Add(DiagnosticLevel.Info, DiagnosticCode.UnsupportedCommand,
                    "gpuIndices 未配置：采集并显示全部 GPU（种子实例 GPU 0）", serverId, "gpu");
            }
        }
        else if (mc.GpuIndex.HasValue || mc.GpuIndices is { Count: > 0 })
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                $"{type.ToConfigName()} 不支持 gpuIndices 字段，已忽略", serverId, type.ToConfigName());
        }

        var displayName = string.IsNullOrWhiteSpace(mc.Name) ? null : mc.Name.Trim();
        var host = server?.Host;
        var serverLabel = server?.Label ?? server?.Id;

        IEnumerable<(string selector, string name)> targets = type switch
        {
            MetricType.Cpu => new[] { ("", displayName ?? "CPU") },
            MetricType.Mem => new[] { ("", displayName ?? "内存") },
            MetricType.Disk => paths.Select(p => (p, displayName ?? p)),
            MetricType.Gpu => gpuIndices.Select(i => (i.ToString(CultureInfo.InvariantCulture), displayName ?? $"GPU {i}")),
            _ => Array.Empty<(string, string)>(),
        };

        foreach (var (selector, name) in targets)
        {
            var key = new InstanceKey(serverId, type, selector);
            if (result.Instances.Any(x => x.Key == key))
            {
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.DuplicateGpuIndex,
                    $"实例 {key} 重复，已跳过", serverId, selector);
                continue;
            }
            result.Instances.Add(new MetricInstance
            {
                Key = key,
                IsLocal = isLocal,
                ServerLabel = serverLabel,
                Host = host,
                ServerEnabled = server?.Enabled ?? true,
                Enabled = true,
                DisplayMode = displayMode,
                IntervalSeconds = interval,
                HistoryCapacity = capacity,
                Vendor = vendor,
                Command = command,
                Measure = measure,
                Paths = paths,
                GpuIndices = gpuDisplayFilter,
                TrackGroups = trackGroups,
                Warn = warn,
                Critical = critical,
                DisplayName = name,
            });
        }

        _ = intervalSource;
        _ = configDir;
    }

    public static double NormalizeInterval(double? raw, MetricType type, ConfigLoadResult result, string serverId, string typeText, out string source)
    {
        source = "config";
        var interval = raw ?? ConfigDefaults.DefaultInterval(type);
        if (raw is null) source = "default";
        if (double.IsNaN(interval) || double.IsInfinity(interval) || interval <= 0)
        {
            result.Add(DiagnosticLevel.Error, DiagnosticCode.InvalidInterval,
                $"{typeText} 的 interval={interval} 非法，使用默认 {ConfigDefaults.DefaultInterval(type)}s", serverId, typeText);
            interval = ConfigDefaults.DefaultInterval(type);
            source = "default";
        }
        if (interval < 0.5)
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.IntervalClamped,
                $"{typeText} 的 interval={interval}s 过小，已钳制为 0.5s", serverId, typeText);
            interval = 0.5;
        }
        return interval;
    }

    private static DisplayMode ParseDisplayMode(string? raw, MetricType type, ConfigLoadResult result, string serverId, string typeText)
    {
        if (string.IsNullOrWhiteSpace(raw)) return ConfigDefaults.DefaultDisplayMode(type);
        switch (raw.Trim().ToLowerInvariant())
        {
            case "line": return DisplayMode.Line;
            case "ring": return DisplayMode.Ring;
            case "bar": return DisplayMode.Bar;
            case "hidden": return DisplayMode.Hidden;
            default:
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                    $"displayMode='{raw}' 无法识别，使用默认 {ConfigDefaults.DefaultDisplayMode(type)}", serverId, typeText);
                return ConfigDefaults.DefaultDisplayMode(type);
        }
    }

    /// <summary>解析 GPU 跟踪组；非 GPU 指标忽略该字段。</summary>
    private static IReadOnlyList<GpuTrackGroup> ParseTrackGroups(
        string? raw, MetricType type, ConfigLoadResult result, string serverId)
    {
        if (type != MetricType.Gpu)
        {
            if (!string.IsNullOrWhiteSpace(raw))
            {
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidTrackGroups,
                    $"{type.ToConfigName()} 不支持 trackGroups 字段，已忽略", serverId, type.ToConfigName());
            }
            return Array.Empty<GpuTrackGroup>();
        }

        var groups = GpuTrackGroupParser.Parse(raw, out var error);
        if (error != null)
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidTrackGroups,
                $"trackGroups 无法解析，已忽略：{error}", serverId, "gpu");
            return Array.Empty<GpuTrackGroup>();
        }
        return groups;
    }

    /// <summary>取值维度：GPU 利用率/显存/温度；磁盘 占用率/剩余空间；CPU/内存忽略。</summary>
    private static string NormalizeMeasure(string? raw, MetricType type, ConfigLoadResult result, string serverId, MetricType typeText)
    {
        if (type == MetricType.Gpu)
        {
            var value = (raw ?? "utilization").Trim().ToLowerInvariant();
            switch (value)
            {
                case "utilization":
                case "util":
                case "gpu":
                    return "utilization";
                case "memory":
                case "vram":
                case "mem":
                    return "memory";
                case "temperature":
                case "temp":
                    return "temperature";
                default:
                    result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                        $"gpu.measure='{raw}' 无法识别（utilization/memory/temperature），使用 utilization", serverId, "gpu");
                    return "utilization";
            }
        }
        if (type == MetricType.Disk)
        {
            var value = (raw ?? "usage").Trim().ToLowerInvariant();
            switch (value)
            {
                case "usage":
                case "used":
                    return "usage";
                case "free":
                    return "free";
                default:
                    result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                        $"disk.measure='{raw}' 无法识别（usage/free），使用 usage", serverId, "disk");
                    return "usage";
            }
        }
        if (!string.IsNullOrWhiteSpace(raw))
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidDisplayMode,
                $"{typeText.ToConfigName()} 不支持 measure 字段，已忽略", serverId, typeText.ToConfigName());
        }
        return "usage";
    }

    private static (double? warn, double? critical) NormalizeThresholds(MetricConfig mc, ConfigLoadResult result, string serverId, MetricType type)
    {
        var warn = mc.Warn;
        var critical = mc.Critical;
        if (warn is { } w && (double.IsNaN(w) || w < 0 || w > 100))
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidThreshold, $"warn={w} 超出 0..100，已忽略", serverId, type.ToConfigName());
            warn = null;
        }
        if (critical is { } c && (double.IsNaN(c) || c < 0 || c > 100))
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidThreshold, $"critical={c} 超出 0..100，已忽略", serverId, type.ToConfigName());
            critical = null;
        }
        if (warn.HasValue && critical.HasValue && warn.Value >= critical.Value)
        {
            result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidThreshold,
                $"warn({warn}) >= critical({critical})，已交换", serverId, type.ToConfigName());
            (warn, critical) = (critical, warn);
        }
        return (warn, critical);
    }

    private static string NormalizeVendor(string? raw, MetricType type, bool isLocal, ConfigLoadResult result, string serverId)
    {
        if (type != MetricType.Gpu) return "auto";
        var v = (raw ?? (isLocal ? "auto" : "nvidia")).Trim().ToLowerInvariant();
        switch (v)
        {
            case "nvidia":
            case "amd":
            case "auto":
            case "none":
                return v;
            default:
                result.Add(DiagnosticLevel.Warning, DiagnosticCode.InvalidVendor,
                    $"gpu.vendor='{raw}' 无法识别（支持 nvidia/amd/auto/none），使用 auto", serverId, "gpu");
                return "auto";
        }
    }

    private static int Clamp(int value, int min, int max) => Math.Min(max, Math.Max(min, value));
}

/// <summary>粗略识别自定义命令是否属于已知形态；真正解析仍由 Parser 决定（未知 → Unsupported）。</summary>
public static class CommandShape
{
    public static bool IsRecognized(MetricType type, string command)
    {
        var cmd = command.ToLowerInvariant();
        return type switch
        {
            MetricType.Cpu => cmd.Contains("/proc/stat") || cmd.Contains("top ") || cmd.Contains("mpstat") || cmd.Contains("vmstat"),
            MetricType.Mem => cmd.Contains("free") || cmd.Contains("/proc/meminfo"),
            MetricType.Disk => cmd.Contains("df "),
            MetricType.Gpu => cmd.Contains("nvidia-smi") || cmd.Contains("rocm-smi"),
            _ => false,
        };
    }
}
