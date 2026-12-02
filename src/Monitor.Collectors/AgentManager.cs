using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace LMonitor.Collectors;

/// <summary>
/// Agent 生命周期：Hub 启动、SSH 部署/升级/卸载、反向隧道、心跳状态。
/// 契约：
///  - Agent 只读 /proc、free、df、nvidia-smi/rocm-smi，非 root 运行，单向上报；
///  - 部署失败（不可写 / noexec / 网络不可达）→ DeployFailed，Scheduler 对 interval&lt;10s 的指标标记 Blocked，绝不回落高频 SSH；
///  - 升级时先停旧进程再覆盖（防 text file busy）。
/// </summary>
public sealed class AgentManager : IAgentGateway, IAsyncDisposable
{
    private sealed class DeployState
    {
        public AgentState State = AgentState.Pending;
        public string? Detail;
        public string? Endpoint;
        public string? RemotePath;
        public string? BinaryPath;
        public DateTimeOffset? LastAttempt;
        public string? ConfigHash;
        public ForwardedPortRemote? Tunnel;
        public SshClient? TunnelClient;
    }

    private sealed class DeployException : Exception
    {
        public DeployException(string code, string message) : base(message) => Code = code;
        public string Code { get; }
    }

    private readonly ILogSink _log;
    private readonly string? _appBinaryPath;
    private readonly SshConnectionFactory _factory;
    private readonly AgentHub _hub = new();
    private readonly ConcurrentDictionary<string, DeployState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ServerConfig> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private IReadOnlyList<MetricInstance> _instances = Array.Empty<MetricInstance>();
    private Task? _hubTask;
    private bool _disposed;

    public AgentManager(ILogSink log, ICredentialProvider credentials, SshSettings sshSettings, string? appBinaryPath)
    {
        _log = log;
        _appBinaryPath = appBinaryPath;
        _factory = new SshConnectionFactory(sshSettings, credentials, log);
    }

    public AgentRegistry Registry => _hub.Registry;
    public AgentHub Hub => _hub;
    public string? AppBinaryPath { get; set; }

    public async Task EnsureHubAsync(MonitorConfig config, CancellationToken ct)
    {
        lock (_gate)
        {
            _hubTask ??= _hub.StartAsync(config.App?.HubListenPort ?? 17301, config.App?.HubListenAddress, _log, ct);
        }
        await _hubTask.ConfigureAwait(false);
    }

    /// <summary>热重载入口：按服务器配置哈希决定是否重新部署；禁用/删除的服务器停止 Agent。</summary>
    public async Task UpdateAsync(MonitorConfig config, IReadOnlyList<MetricInstance> instances, CancellationToken ct)
    {
        _instances = instances;
        lock (_gate)
        {
            foreach (var server in config.Servers)
            {
                _servers[server.Id] = server;
            }
        }

        var agentServers = config.Servers
            .Where(s => s.Enabled && s.Agent?.Enabled == true)
            .ToList();

        if (agentServers.Count == 0) return;

        try
        {
            await EnsureHubAsync(config, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("Agent", $"Agent Hub 启动失败: {ex.Message}");
            foreach (var server in agentServers)
            {
                SetFailed(server.Id, "HubStartFailed", ex.Message);
            }
            return;
        }

        foreach (var server in agentServers)
        {
            var hash = ComputeHash(server);
            if (_states.TryGetValue(server.Id, out var state))
            {
                // 相同配置且已连接/部署中/部署失败（等待人工处理）时不再重复上传
                if (state.ConfigHash == hash && state.State is AgentState.Active or AgentState.Deploying or AgentState.DeployFailed)
                {
                    continue;
                }
            }
            _ = Task.Run(() => DeploySafeAsync(server, ct), CancellationToken.None);
        }

        foreach (var serverId in _states.Keys.ToList())
        {
            if (!agentServers.Any(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase)))
            {
                StopServer(serverId, removeFiles: false);
            }
        }
    }

    public async Task<AgentStatus> DeployAsync(ServerConfig server, CancellationToken ct)
    {
        if (server.Agent?.Enabled != true) return AgentStatus.Disabled(server.Id);
        lock (_gate) _servers[server.Id] = server;
        if (_hubTask == null)
        {
            // 未通过 UpdateAsync 初始化时，至少把 Hub 拉起来（CLI --agent-deploy）
            await EnsureHubAsync(new MonitorConfig { Servers = new List<ServerConfig> { server } }, ct).ConfigureAwait(false);
        }
        return await DeploySafeAsync(server, ct).ConfigureAwait(false);
    }

    private async Task<AgentStatus> DeploySafeAsync(ServerConfig server, CancellationToken ct)
    {
        var sem = _locks.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await DeployCoreAsync(server, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return GetStatus(server.Id);
        }
        catch (Exception ex)
        {
            return SetFailed(server.Id, "DeployError", ex.Message);
        }
        finally
        {
            sem.Release();
        }
    }

    private async Task<AgentStatus> DeployCoreAsync(ServerConfig server, CancellationToken ct)
    {
        var id = server.Id;
        var state = _states.GetOrAdd(id, _ => new DeployState());
        lock (state)
        {
            state.State = AgentState.Deploying;
            state.Detail = "检查部署环境…";
            state.LastAttempt = DateTimeOffset.Now;
            state.ConfigHash = ComputeHash(server);
        }
        _log.Info("Agent", $"{id}: 开始部署 Agent（path={server.Agent?.Path ?? "~/.monitor-agent"}）");

        var binary = AgentBinaryLocator.Resolve(server.Agent?.BinaryPath, AppBinaryPath ?? _appBinaryPath);
        if (binary == null)
        {
            return SetFailed(id, "BinaryMissing", "Agent 二进制缺失：请先运行 build-agent 或在 app.agentBinaryPath 指定 linux-x64 二进制");
        }
        state.BinaryPath = binary;

        var connectMode = (server.Agent?.Connect ?? "auto").ToLowerInvariant();
        var remotePath = "";
        string? tunnelUrl = null;
        string? directUrl = null;
        string endpoint = "";
        var token = _hub.Registry.IssueToken(id);

        try
        {
            await Task.Run(() =>
            {
                using var client = _factory.Connect(server);
                remotePath = ResolveRemotePath(client, server.Agent?.Path ?? "~/.monitor-agent");
                state.RemotePath = remotePath;
                VerifyRemotePath(client, remotePath);
                StopProcess(client, remotePath);
                UploadBinary(client, server, binary, remotePath);
                _log.Info("Agent", $"{id}: 二进制已上传 → {remotePath}/bin/monitor-agent");

                directUrl = _hub.BuildDirectUrl(_hub.Port);
                if (connectMode is "tunnel" or "auto")
                {
                    try
                    {
                        tunnelUrl = EnsureTunnel(server, state);
                    }
                    catch (Exception ex)
                    {
                        if (connectMode == "tunnel") throw;
                        _log.Warn("Agent", $"{id}: SSH 反向隧道建立失败，先尝试直连: {ex.Message}");
                    }
                }

                var url = connectMode == "direct" ? directUrl : tunnelUrl ?? directUrl;
                endpoint = url;
                WriteAgentConfig(client, server, remotePath, url, token);
                StartProcess(client, remotePath);
            }, ct).ConfigureAwait(false);

            var wait = connectMode == "auto" && tunnelUrl == null ? TimeSpan.FromSeconds(8) : TimeSpan.FromSeconds(20);
            var active = await WaitForActiveAsync(id, wait, ct).ConfigureAwait(false);

            if (!active && connectMode == "auto" && tunnelUrl == null)
            {
                lock (state) state.Detail = "直连失败，切换 SSH 反向隧道…";
                _log.Warn("Agent", $"{id}: 直连 Hub 失败，回退 SSH 反向隧道");
                await Task.Run(() =>
                {
                    using var client = _factory.Connect(server);
                    StopProcess(client, remotePath);
                    tunnelUrl = EnsureTunnel(server, state);
                    endpoint = tunnelUrl;
                    WriteAgentConfig(client, server, remotePath, tunnelUrl, token);
                    StartProcess(client, remotePath);
                }, ct).ConfigureAwait(false);

                active = await WaitForActiveAsync(id, TimeSpan.FromSeconds(20), ct).ConfigureAwait(false);
            }

            if (!active)
            {
                var tail = await Task.Run(() => TailLog(server, remotePath), ct).ConfigureAwait(false);
                return SetFailed(id, "NotConnected", "Agent 启动后未连接到 Hub。日志:\n" + tail, endpoint);
            }

            lock (state)
            {
                state.State = AgentState.Active;
                state.Endpoint = endpoint;
                state.Detail = tunnelUrl != null ? "SSH 反向隧道" : "直连";
            }
            _log.Info("Agent", $"{id}: Agent 部署成功（{state.Detail}，endpoint={endpoint}）");
            return GetStatus(id);
        }
        catch (DeployException ex)
        {
            return SetFailed(id, ex.Code, ex.Message, endpoint);
        }
        catch (SshException ex)
        {
            return SetFailed(id, "SshError", ex.Message, endpoint);
        }
        catch (Exception ex)
        {
            return SetFailed(id, "DeployError", $"{ex.GetType().Name}: {ex.Message}", endpoint);
        }
    }

    private void VerifyRemotePath(SshClient client, string remotePath)
    {
        var quoted = Quote(remotePath);
        var result = Run(client, $"mkdir -p {quoted}/bin {quoted}/state && test -w {quoted} && test -w {quoted}/state && echo MONITOR_WRITABLE", 20);
        if (!result.Output.Contains("MONITOR_WRITABLE", StringComparison.Ordinal))
        {
            throw new DeployException("not-writable", $"agent.path 不可写: {remotePath}\n{Trim(result.Output)}");
        }

        var probe = Run(client,
            $"p={quoted}; opts=$(findmnt -no OPTIONS -T \"$p\" 2>/dev/null || true); echo \"MONITOR_OPTS=$opts\"; " +
            $"printf '#!/bin/sh\\necho exec_ok\\n' > \"$p/state/.probe.sh\" && chmod 700 \"$p/state/.probe.sh\" && \"$p/state/.probe.sh\" 2>&1; echo \"MONITOR_PROBE_RC=$?\"; rm -f \"$p/state/.probe.sh\"", 20);
        var noexec = probe.Output.Contains("noexec", StringComparison.OrdinalIgnoreCase) ||
                     !probe.Output.Contains("exec_ok", StringComparison.Ordinal) ||
                     !probe.Output.Contains("MONITOR_PROBE_RC=0", StringComparison.Ordinal);
        if (noexec)
        {
            var optsLine = probe.Output.Split('\n').FirstOrDefault(l => l.Contains("MONITOR_OPTS")) ?? "OPTS=?";
            throw new DeployException("noexec", $"noexec 或不可执行: {remotePath}\n{optsLine}\n{Trim(probe.Output)}");
        }
    }

    private void UploadBinary(SshClient client, ServerConfig server, string localBinary, string remotePath)
    {
        byte[] bytes;
        using (var stream = File.OpenRead(localBinary))
        {
            bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
        }
        var remoteTemp = remotePath + "/bin/monitor-agent.new";
        Upload(client, server, bytes, remoteTemp);
        var result = Run(client, $"chmod 700 {Quote(remoteTemp)} && mv -f {Quote(remoteTemp)} {Quote(remotePath + "/bin/monitor-agent")} && echo MONITOR_UPLOADED", 60);
        if (!result.Output.Contains("MONITOR_UPLOADED", StringComparison.Ordinal))
        {
            throw new DeployException("upload-failed", "上传 Agent 二进制失败: " + Trim(result.Output));
        }
    }

    private void WriteAgentConfig(SshClient client, ServerConfig server, string remotePath, string hubUrl, string token)
    {
        var metrics = _instances
            .Where(i => i.Enabled && i.ServerId.Equals(server.Id, StringComparison.OrdinalIgnoreCase))
            .Select(i => new
            {
                key = i.Key.ToString(),
                type = i.Type.ToConfigName(),
                selector = i.Selector,
                intervalMs = (int)Math.Round(i.IntervalSeconds * 1000),
                vendor = i.Vendor,
                paths = i.Paths,
                command = i.Command,
            })
            .ToList();

        var config = new
        {
            serverId = server.Id,
            hubUrl,
            token,
            certSha256 = _hub.Fingerprint,
            heartbeatTimeoutSeconds = Math.Clamp(server.Agent?.HeartbeatTimeoutSeconds ?? 30, 5, 600),
            metrics,
        };
        var json = JsonSerializer.Serialize(config, ConfigJson.Options);
        var remoteTemp = remotePath + "/state/agent.json.new";
        Upload(client, server, Encoding.UTF8.GetBytes(json), remoteTemp);
        var result = Run(client, $"mv -f {Quote(remoteTemp)} {Quote(remotePath + "/state/agent.json")} && echo MONITOR_CONFIG_WRITTEN", 20);
        if (!result.Output.Contains("MONITOR_CONFIG_WRITTEN", StringComparison.Ordinal))
        {
            throw new DeployException("config-failed", "写入 Agent 配置失败: " + Trim(result.Output));
        }
    }

    private void Upload(SshClient client, ServerConfig server, byte[] bytes, string remoteFile)
    {
        using var sftp = _factory.CreateSftp(server);
        using var stream = new MemoryStream(bytes);
        sftp.UploadFile(stream, remoteFile, true);
    }

    private void StartProcess(SshClient client, string remotePath)
    {
        var p = Quote(remotePath);
        var script =
            $"cd {p}\n" +
            "nohup ./bin/monitor-agent --config state/agent.json >> state/agent.log 2>&1 &\n" +
            "echo $! > state/agent.pid\n" +
            "sleep 1.2\n" +
            "if kill -0 \"$(cat state/agent.pid)\" 2>/dev/null; then echo MONITOR_AGENT_STARTED; else echo MONITOR_AGENT_FAILED; tail -n 40 state/agent.log; fi";
        var result = Run(client, script, 30);
        if (!result.Output.Contains("MONITOR_AGENT_STARTED", StringComparison.Ordinal))
        {
            throw new DeployException("start-failed", "Agent 进程启动失败:\n" + Trim(result.Output));
        }
    }

    private void StopProcess(SshClient client, string remotePath)
    {
        var p = Quote(remotePath);
        var script =
            $"if [ -f {p}/state/agent.pid ]; then kill \"$(cat {p}/state/agent.pid)\" 2>/dev/null || true; fi\n" +
            $"pkill -f {Quote(remotePath + "/bin/monitor-agent")} 2>/dev/null || true\n" +
            "sleep 1\n" +
            $"if [ -f {p}/state/agent.pid ]; then kill -9 \"$(cat {p}/state/agent.pid)\" 2>/dev/null || true; fi\n" +
            "rm -f " + p + "/state/agent.pid\n" +
            "echo MONITOR_STOPPED";
        try
        {
            Run(client, script, 20);
        }
        catch (Exception ex)
        {
            _log.Warn("Agent", $"停止旧进程失败: {ex.Message}");
        }
    }

    private async Task<bool> WaitForActiveAsync(string serverId, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTimeOffset.Now + timeout;
        while (DateTimeOffset.Now < deadline)
        {
            ct.ThrowIfCancellationRequested();
            var status = GetStatus(serverId);
            if (status.State == AgentState.Active) return true;
            await Task.Delay(300, ct).ConfigureAwait(false);
        }
        return GetStatus(serverId).State == AgentState.Active;
    }

    private string EnsureTunnel(ServerConfig server, DeployState state)
    {
        CloseTunnel(state);
        Exception? last = null;
        var basePort = 18000 + (StableHash(server.Id) % 20000);
        for (var attempt = 0; attempt < 12; attempt++)
        {
            var candidate = basePort + attempt;
            SshClient? client = null;
            try
            {
                client = _factory.Connect(server);
                var forwarded = new ForwardedPortRemote("127.0.0.1", (uint)candidate, "127.0.0.1", (uint)_hub.Port);
                client.AddForwardedPort(forwarded);
                forwarded.Start();
                state.Tunnel = forwarded;
                state.TunnelClient = client;
                _log.Info("Agent", $"{server.Id}: SSH 反向隧道 127.0.0.1:{candidate} → Hub:{_hub.Port}");
                return $"https://127.0.0.1:{candidate}";
            }
            catch (Exception ex)
            {
                last = ex;
                try { client?.Dispose(); } catch { }
            }
        }
        throw new InvalidOperationException($"无法建立 SSH 反向隧道: {last?.Message}");
    }

    private void CloseTunnel(DeployState state)
    {
        try { state.Tunnel?.Stop(); } catch { }
        try { state.Tunnel?.Dispose(); } catch { }
        state.Tunnel = null;
        try { state.TunnelClient?.Dispose(); } catch { }
        state.TunnelClient = null;
    }

    private string ResolveRemotePath(SshClient client, string rawPath)
    {
        var path = rawPath.Trim().Trim('"', '\'');
        if (path.StartsWith('~'))
        {
            var home = Run(client, "echo $HOME", 10).Output.Trim();
            path = path == "~" ? home : home + path[1..];
        }
        if (!path.StartsWith('/'))
        {
            var home = Run(client, "echo $HOME", 10).Output.Trim();
            path = home + "/" + path;
        }
        return path.TrimEnd('/');
    }

    private string TailLog(ServerConfig server, string remotePath)
    {
        try
        {
            using var client = _factory.Connect(server);
            var tail = Run(client, $"tail -n 40 {Quote(remotePath + "/state/agent.log")} 2>&1", 15);
            return Trim(tail.Output, 1200);
        }
        catch (Exception ex)
        {
            return "读取日志失败: " + ex.Message;
        }
    }

    private AgentStatus SetFailed(string serverId, string code, string message, string? endpoint = null)
    {
        var state = _states.GetOrAdd(serverId, _ => new DeployState());
        lock (state)
        {
            state.State = AgentState.DeployFailed;
            state.Detail = $"{code}: {message}";
            state.Endpoint = endpoint ?? state.Endpoint;
        }
        _hub.Registry.SetError(serverId, state.Detail);
        _log.Error("Agent", $"{serverId}: DeployFailed: {state.Detail}");
        return GetStatus(serverId);
    }

    public AgentStatus GetStatus(string serverId)
    {
        _servers.TryGetValue(serverId, out var server);
        if (server?.Agent?.Enabled != true)
        {
            if (!_states.TryGetValue(serverId, out var onlyState)) return AgentStatus.Disabled(serverId);
            return new AgentStatus(serverId, onlyState.State, onlyState.Detail, onlyState.Endpoint, null, onlyState.BinaryPath, onlyState.RemotePath);
        }

        _states.TryGetValue(serverId, out var state);
        var session = _hub.Registry.GetSession(serverId);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(server.Agent?.HeartbeatTimeoutSeconds ?? 30, 5, 600));

        if (session != null)
        {
            var active = DateTimeOffset.Now - session.LastHeartbeat <= timeout;
            return new AgentStatus(serverId,
                active ? AgentState.Active : AgentState.Stopped,
                active ? state?.Detail ?? "Agent 已连接" : "心跳超时（最后心跳 " + session.LastHeartbeat.ToString("HH:mm:ss") + "）",
                state?.Endpoint,
                session.LastHeartbeat,
                state?.BinaryPath,
                state?.RemotePath);
        }

        var stateValue = state?.State ?? AgentState.Pending;
        var detail = state?.Detail;
        if (stateValue == AgentState.Active)
        {
            stateValue = AgentState.Stopped;
            detail = "Agent 连接已断开（等待重连）";
        }
        return new AgentStatus(serverId, stateValue, detail, state?.Endpoint, null, state?.BinaryPath, state?.RemotePath);
    }

    public bool TryGetLatest(string serverId, InstanceKey key, out MetricSnapshot snapshot) =>
        _hub.Registry.TryGetLatest(key, out snapshot);

    public IReadOnlyList<MetricSnapshot> GetLatestForServer(string serverId) =>
        _hub.Registry.GetLatestForServer(serverId);

    public async Task<AgentStatus> UninstallAsync(ServerConfig server, CancellationToken ct)
    {
        var id = server.Id;
        if (_states.TryGetValue(id, out var state)) CloseTunnel(state);
        _hub.Registry.ClearLatest(id);
        _hub.Registry.DropSession(id);
        try
        {
            await Task.Run(() =>
            {
                using var client = _factory.Connect(server);
                var path = ResolveRemotePath(client, server.Agent?.Path ?? "~/.monitor-agent");
                StopProcess(client, path);
                var result = Run(client, $"rm -rf {Quote(path)} && echo MONITOR_REMOVED", 30);
                if (!result.Output.Contains("MONITOR_REMOVED", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("删除部署目录失败: " + Trim(result.Output));
                }
            }, ct).ConfigureAwait(false);
            _states.TryRemove(id, out _);
            _log.Info("Agent", $"{id}: Agent 已卸载（bin/ state/ 已删除）");
            return new AgentStatus(id, AgentState.Stopped, "已卸载", null, null, null, null);
        }
        catch (Exception ex)
        {
            var status = SetFailed(id, "UninstallFailed", ex.Message);
            return status;
        }
    }

    /// <summary>停止 Agent 进程（配置禁用/删除时使用，不删除文件）。</summary>
    public void StopServer(string serverId, bool removeFiles)
    {
        if (_states.TryGetValue(serverId, out var state)) CloseTunnel(state);
        _hub.Registry.ClearLatest(serverId);
        _hub.Registry.DropSession(serverId);
        if (!_servers.TryGetValue(serverId, out var server)) return;
        try
        {
            using var client = _factory.Connect(server);
            var path = ResolveRemotePath(client, server.Agent?.Path ?? "~/.monitor-agent");
            StopProcess(client, path);
            if (removeFiles) Run(client, $"rm -rf {Quote(path)}", 30);
            _log.Info("Agent", $"{serverId}: Agent 已停止");
        }
        catch (Exception ex)
        {
            _log.Warn("Agent", $"{serverId}: 停止 Agent 失败: {ex.Message}");
        }
        if (state != null)
        {
            lock (state)
            {
                state.State = AgentState.Stopped;
                state.Detail = "已停止";
            }
        }
    }

    private string ComputeHash(ServerConfig server)
    {
        var agent = server.Agent;
        var instancePart = string.Join(";", _instances
            .Where(i => i.ServerId.Equals(server.Id, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Key.ToString())
            .Select(i => $"{i.Key}|{i.IntervalSeconds}|{i.Vendor}|{string.Join(",", i.Paths)}|{i.Command}"));
        var text = $"{server.Id}|{agent?.Path}|{agent?.Connect}|{agent?.HeartbeatTimeoutSeconds}|{agent?.BinaryPath}|{instancePart}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    private static int StableHash(string text)
    {
        uint hash = 2166136261;
        foreach (var c in text)
        {
            hash ^= c;
            hash *= 16777619;
        }
        return (int)(hash & 0x7FFFFFFF);
    }

    private static (int ExitCode, string Output) Run(SshClient client, string command, int timeoutSeconds = 25)
    {
        using var cmd = client.CreateCommand(command);
        cmd.CommandTimeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds));
        cmd.Execute();
        return (cmd.ExitStatus ?? -1, (cmd.Result ?? "") + (cmd.Error ?? ""));
    }

    private static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    private static string Trim(string text, int max = 800)
    {
        var value = text.Trim();
        return value.Length <= max ? value : value[..max] + "…";
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var state in _states.Values)
        {
            CloseTunnel(state);
        }
        await _hub.DisposeAsync().ConfigureAwait(false);
    }
}
