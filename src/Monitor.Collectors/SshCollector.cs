using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using LMonitor.Parsers;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace LMonitor.Collectors;

/// <summary>
/// SSH 批量采集器。
///  - 每台主机复用一个 SshClient（空闲不主动断开，降低握手频率）；
///  - 一次 ExecuteAsync 只执行一条远端脚本（batchPerHost）；
///  - 使用 SSH.NET（不依赖系统 ssh.exe）。ControlMaster 在 SSH.NET 中不支持，
///    配置项保留但会被忽略并记录日志。
/// </summary>
public sealed class SshCollector : IRemoteBatchExecutor, IAsyncDisposable
{
    private sealed class HostSession
    {
        public required SshClient Client { get; init; }
        public DateTimeOffset LastUsed { get; set; }
        public string? Fingerprint { get; set; }
    }

    private readonly SshSettings _settings;
    private readonly ILogSink _log;
    private readonly SshConnectionFactory _factory;
    private readonly ConcurrentDictionary<string, HostSession> _sessions = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _hostLocks = new();

    public SshCollector(SshSettings settings, ICredentialProvider credentials, ILogSink log)
    {
        _settings = settings;
        _log = log;
        _factory = new SshConnectionFactory(settings, credentials, log);
        if (settings.UseControlMaster)
        {
            log.Warn("Ssh", "SSH.NET 不支持 ControlMaster，useControlMaster 配置已忽略（每主机复用同一连接以降低握手频率）");
        }
    }

    public async Task<BatchOutcome> ExecuteAsync(ServerConfig server, IReadOnlyList<MetricInstance> instances, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var batch = SshBatch.Build(instances);
        try
        {
            var output = await RunScriptAsync(server, batch.Script, _settings.CommandTimeoutSeconds, ct).ConfigureAwait(false);
            var sections = batch.Split(output);
            var snapshots = ParseSections(batch, sections, instances, CollectSource.Ssh);
            return new BatchOutcome
            {
                TransportOk = true,
                Snapshots = snapshots,
                Duration = sw.Elapsed,
                RawOutput = output,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log.Warn("Ssh", $"{server.Id}: {ex.GetType().Name}: {ex.Message}");
            await DropSessionAsync(server.Id).ConfigureAwait(false);
            return new BatchOutcome
            {
                TransportOk = false,
                Error = $"{ex.GetType().Name}: {ex.Message}",
                Duration = sw.Elapsed,
            };
        }
    }

    public async Task<ProbeOutcome> ProbeAsync(ServerConfig server, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var output = await RunScriptAsync(server, LinuxCommands.Probe, 25, ct).ConfigureAwait(false);
            return new ProbeOutcome(true, output.Trim(), null, sw.Elapsed);
        }
        catch (Exception ex)
        {
            return new ProbeOutcome(false, "", $"{ex.GetType().Name}: {ex.Message}", sw.Elapsed);
        }
    }

    private static List<MetricSnapshot> ParseSections(
        SshBatch batch, List<SshBatch.SectionOutput> sections,
        IReadOnlyList<MetricInstance> instances, CollectSource source)
    {
        var now = DateTimeOffset.Now;
        var snapshots = new List<MetricSnapshot>();
        for (var i = 0; i < batch.Sections.Count; i++)
        {
            var section = batch.Sections[i];
            var output = i < sections.Count ? sections[i] : null;
            if (output == null || output.ExitCode == -1)
            {
                snapshots.Add(MetricSnapshot.Failed(section.Instance.Key, "SSH 输出缺失（命令未执行或被中断）", source));
                continue;
            }
            var request = new ParseRequest(section.Instance, section.Command, output.Output, output.ExitCode, output.Output, source, now);
            var parsed = ParserRegistry.Parse(request);
            if (section.Kind == BatchKind.Disk)
            {
                // 磁盘 section 使用合并后的 paths；若实例自身 paths 是子集，也一并覆盖
                foreach (var path in section.Paths)
                {
                    if (!parsed.Any(p => p.Key.Type == MetricType.Disk && p.Key.Selector == path))
                    {
                        snapshots.Add(MetricSnapshot.Failed(new InstanceKey(section.Instance.ServerId, MetricType.Disk, path),
                            "df 输出中缺少该路径", source));
                    }
                }
            }
            snapshots.AddRange(parsed);
        }

        // GPU 命令失败时，Parser 通常只能返回一个请求实例的 key；将错误覆盖到同一批次的全部 GPU 实例。
        if (instances.Any(i => i.Type == MetricType.Gpu) &&
            !snapshots.Any(s => s.Key.Type == MetricType.Gpu && s.Status == MetricStatus.Ok))
        {
            var error = snapshots.FirstOrDefault(s => s.Key.Type == MetricType.Gpu && s.Status != MetricStatus.Ok)?.Error;
            if (error != null)
            {
                var have = snapshots.Where(s => s.Key.Type == MetricType.Gpu).Select(s => s.Key).ToHashSet();
                foreach (var instance in instances.Where(i => i.Type == MetricType.Gpu && !have.Contains(i.Key)))
                {
                    snapshots.Add(MetricSnapshot.Failed(instance.Key, error, source));
                }
            }
        }
        return snapshots;
    }

    private async Task<string> RunScriptAsync(ServerConfig server, string script, int timeoutSeconds, CancellationToken ct)
    {
        var hostLock = _hostLocks.GetOrAdd(server.Id, _ => new SemaphoreSlim(1, 1));
        await hostLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var client = await GetClientAsync(server, ct).ConfigureAwait(false);
            using var command = client.CreateCommand(script);
            command.CommandTimeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds));
            await command.ExecuteAsync(ct).ConfigureAwait(false);
            var output = command.Result ?? "";
            if (!string.IsNullOrEmpty(command.Error))
            {
                _log.Debug("Ssh", $"{server.Id} stderr: {command.Error.Trim()}");
            }
            return output;
        }
        finally
        {
            hostLock.Release();
        }
    }

    private async Task<SshClient> GetClientAsync(ServerConfig server, CancellationToken ct)
    {
        if (_sessions.TryGetValue(server.Id, out var existing) && existing.Client.IsConnected)
        {
            existing.LastUsed = DateTimeOffset.Now;
            return existing.Client;
        }

        if (existing != null)
        {
            try { existing.Client.Dispose(); } catch { }
            _sessions.TryRemove(server.Id, out _);
        }

        var client = await Task.Run(() => _factory.Connect(server), ct).ConfigureAwait(false);
        _sessions[server.Id] = new HostSession { Client = client, LastUsed = DateTimeOffset.Now };
        return client;
    }

    public Task ReleaseAsync(string serverId) => DropSessionAsync(serverId);

    private Task DropSessionAsync(string serverId)
    {
        if (_sessions.TryRemove(serverId, out var session))
        {
            try { session.Client.Dispose(); } catch { }
        }
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        foreach (var pair in _sessions)
        {
            try { pair.Value.Client.Dispose(); } catch { }
        }
        _sessions.Clear();
        return ValueTask.CompletedTask;
    }
}
