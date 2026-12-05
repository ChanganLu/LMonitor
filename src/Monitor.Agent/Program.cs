using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Grpc.Core;
using LMonitor.Core.Config;
using LMonitor.Core.Metrics;
using LMonitor.Parsers;

namespace LMonitor.Agent;

public sealed class AgentConfig
{
    public string ServerId { get; set; } = "";
    public string HubUrl { get; set; } = "";
    public string Token { get; set; } = "";
    public string CertSha256 { get; set; } = "";
    public int HeartbeatTimeoutSeconds { get; set; } = 30;
    public List<AgentMetric> Metrics { get; set; } = new();
}

public sealed class AgentMetric
{
    public string Key { get; set; } = "";
    public string Type { get; set; } = "";
    public string Selector { get; set; } = "";
    public int IntervalMs { get; set; } = 2000;
    public string? Vendor { get; set; }
    public List<string>? Paths { get; set; }
    public string? Command { get; set; }
}

[JsonSerializable(typeof(AgentConfig))]
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
public partial class AgentJsonContext : JsonSerializerContext
{
}

public static class Program
{
    private const string Version = "0.9.0";

    public static async Task<int> Main(string[] args)
    {
        string? configPath = null;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--config":
                case "-c":
                    if (i + 1 < args.Length) configPath = args[++i];
                    break;
                case "--version":
                    Console.WriteLine($"monitor-agent {Version} ({RuntimeInformation.OSDescription}/{RuntimeInformation.ProcessArchitecture})");
                    return 0;
                case "--help":
                case "-h":
                    Console.WriteLine("monitor-agent --config <agent.json>\n单向数据面上报：Hello / MetricFrame / Heartbeat。无入站命令通道。");
                    return 0;
            }
        }

        if (configPath == null)
        {
            Console.Error.WriteLine("monitor-agent: 缺少 --config <agent.json>");
            return 2;
        }

        AgentConfig? config;
        try
        {
            var json = File.ReadAllText(configPath);
            config = JsonSerializer.Deserialize(json, AgentJsonContext.Default.AgentConfig);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"monitor-agent: 配置读取失败: {ex.Message}");
            return 2;
        }
        if (config == null || string.IsNullOrWhiteSpace(config.HubUrl) || string.IsNullOrWhiteSpace(config.ServerId))
        {
            Console.Error.WriteLine("monitor-agent: 配置不完整（需要 serverId / hubUrl）");
            return 2;
        }

        Console.WriteLine($"monitor-agent {Version} 启动: server={config.ServerId} hub={config.HubUrl} metrics={config.Metrics.Count}");

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        var runner = new AgentRunner(config);
        return await runner.RunAsync(cts.Token).ConfigureAwait(false);
    }
}

/// <summary>
/// 采样 + gRPC 上报。采样复用 SSH 通道相同的 shell 模板与 Parser（保证两通道语义一致）。
/// 心跳超时（heartbeatTimeoutSeconds 内没有任何成功上报）时自行退出，避免孤儿进程。
/// </summary>
internal sealed class AgentRunner
{
    private readonly AgentConfig _config;
    private readonly List<AgentMetricState> _metrics = new();
    private readonly TimeSpan _heartbeatTimeout;

    public AgentRunner(AgentConfig config)
    {
        _config = config;
        _heartbeatTimeout = TimeSpan.FromSeconds(Math.Clamp(config.HeartbeatTimeoutSeconds, 5, 600));
        foreach (var metric in config.Metrics)
        {
            var state = AgentMetricState.Create(metric, config.ServerId);
            if (state != null) _metrics.Add(state);
        }
    }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        DateTimeOffset lastContact = DateTimeOffset.MinValue;
        var attempt = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var result = await RunSessionAsync(ct, () => lastContact = DateTimeOffset.Now).ConfigureAwait(false);
                if (result == SessionResult.ShutdownRequested) return 0;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return 0;
            }
            catch (Exception ex)
            {
                attempt++;
                Console.Error.WriteLine($"[agent] 连接失败({attempt}): {ex.GetType().Name}: {ex.Message}");
            }

            if (lastContact != DateTimeOffset.MinValue && DateTimeOffset.Now - lastContact > _heartbeatTimeout)
            {
                Console.Error.WriteLine($"[agent] 心跳超时 {_heartbeatTimeout.TotalSeconds:0}s（最后联系 {lastContact:HH:mm:ss}），自行退出");
                return 4;
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 + attempt, 10)), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return 0;
            }
        }
        return 0;
    }

    private enum SessionResult
    {
        Closed,
        ShutdownRequested,
    }

    private async Task<SessionResult> RunSessionAsync(CancellationToken ct, Action contact)
    {
        using var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
            {
                if (cert == null || string.IsNullOrWhiteSpace(_config.CertSha256)) return false;
                var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(cert.GetRawCertData()));
                return string.Equals(hash, _config.CertSha256.Trim(), StringComparison.Ordinal);
            },
        };
        using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_config.HubUrl, new Grpc.Net.Client.GrpcChannelOptions
        {
            HttpHandler = handler,
        });
        var client = new LMonitor.Protocol.AgentHub.AgentHubClient(channel);
        using var call = client.Connect(cancellationToken: ct);

        await call.RequestStream.WriteAsync(new LMonitor.Protocol.AgentMessage
        {
            Hello = new LMonitor.Protocol.Hello
            {
                Token = _config.Token,
                ServerId = _config.ServerId,
                AgentVersion = "0.9.0",
                Hostname = Environment.MachineName,
                Pid = Environment.ProcessId,
            },
        }, ct).ConfigureAwait(false);
        contact();

        var ackTcs = new TaskCompletionSource<LMonitor.Protocol.HelloAck>(TaskCreationOptions.RunContinuationsAsynchronously);
        var shutdownTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var message in call.ResponseStream.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    switch (message.PayloadCase)
                    {
                        case LMonitor.Protocol.HubMessage.PayloadOneofCase.Ack:
                            ackTcs.TrySetResult(message.Ack);
                            break;
                        case LMonitor.Protocol.HubMessage.PayloadOneofCase.Shutdown:
                            shutdownTcs.TrySetResult();
                            break;
                    }
                }
            }
            catch
            {
                // 流断开由写失败/读取结束统一处理
            }
            finally
            {
                ackTcs.TrySetCanceled();
                shutdownTcs.TrySetCanceled();
            }
        }, CancellationToken.None);

        LMonitor.Protocol.HelloAck ack;
        try
        {
            ack = await ackTcs.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"等待 HelloAck 失败: {ex.Message}");
        }
        if (!ack.Ok)
        {
            throw new InvalidOperationException($"Hub 拒绝连接: {ack.Message}");
        }
        Console.WriteLine($"[agent] 已连接 Hub（心跳超时 {ack.HeartbeatTimeoutSeconds}s）");
        contact();

        // 初始采样
        foreach (var m in _metrics) m.NextDue = DateTimeOffset.MinValue;

        var heartbeatEvery = TimeSpan.FromSeconds(5);
        var nextHeartbeat = DateTimeOffset.Now + heartbeatEvery;
        var sequence = 0L;

        while (!ct.IsCancellationRequested)
        {
            if (shutdownTcs.Task.IsCompleted)
            {
                Console.WriteLine("[agent] 收到 Hub Shutdown，退出");
                return SessionResult.ShutdownRequested;
            }

            var now = DateTimeOffset.Now;
            var due = _metrics.Where(m => now >= m.NextDue).ToList();
            if (due.Count > 0)
            {
                foreach (var m in due) m.NextDue = now.Add(m.Interval);
                var frame = CollectFrame(due, ++sequence, now);
                if (frame != null)
                {
                    await call.RequestStream.WriteAsync(frame, ct).ConfigureAwait(false);
                    contact();
                }
            }

            if (now >= nextHeartbeat)
            {
                await call.RequestStream.WriteAsync(new LMonitor.Protocol.AgentMessage
                {
                    Heartbeat = new LMonitor.Protocol.Heartbeat { UnixMs = now.ToUnixTimeMilliseconds() },
                }, ct).ConfigureAwait(false);
                nextHeartbeat = now + heartbeatEvery;
                contact();
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
        }
        return SessionResult.Closed;
    }

    private LMonitor.Protocol.AgentMessage? CollectFrame(List<AgentMetricState> due, long sequence, DateTimeOffset now)
    {
        try
        {
            var batch = SshBatch.Build(due.Select(d => d.Instance).ToList());
            var output = Shell.Run(batch.Script, 15000);
            var sections = batch.Split(output);
            var samples = new List<LMonitor.Protocol.Sample>();
            var sampleKeys = new HashSet<InstanceKey>();
            var gpuStates = _metrics.Where(m => m.Instance.Type == MetricType.Gpu).ToList();
            var gpuOk = false;
            string? gpuError = null;

            for (var i = 0; i < batch.Sections.Count && i < sections.Count; i++)
            {
                var section = batch.Sections[i];
                var sectionOutput = sections[i];
                var request = new ParseRequest(section.Instance, section.Command, sectionOutput.Output,
                    sectionOutput.ExitCode, sectionOutput.Output, CollectSource.Agent, now);
                var parsed = ParserRegistry.Parse(request);
                if (section.Instance.Type == MetricType.Gpu)
                {
                    if (parsed.Any(s => s.Status == MetricStatus.Ok)) gpuOk = true;
                    gpuError ??= parsed.FirstOrDefault(s => s.Status != MetricStatus.Ok)?.Error;
                }
                foreach (var snapshot in parsed)
                {
                    samples.Add(ToSample(snapshot, section.Instance));
                    sampleKeys.Add(snapshot.Key);
                }
            }

            // GPU 命令失败时（例如 NVML driver/library mismatch），Parser 只能拿到一个请求实例的 key；
            // 把同一服务器的所有 GPU 实例都标记为相同 Error，避免其余 GPU 静默等待并触发 Demo 回退。
            if (gpuStates.Count > 0 && !gpuOk && gpuError != null)
            {
                foreach (var state in gpuStates)
                {
                    if (!sampleKeys.Add(state.Instance.Key)) continue;
                    var failed = MetricSnapshot.Failed(state.Instance.Key, gpuError, CollectSource.Agent) with
                    {
                        Timestamp = now,
                    };
                    samples.Add(ToSample(failed, state.Instance));
                }
            }

            if (samples.Count == 0) return null;
            var frame = new LMonitor.Protocol.MetricFrame
            {
                ServerId = _config.ServerId,
                UnixMs = now.ToUnixTimeMilliseconds(),
                Seq = sequence,
            };
            frame.Samples.AddRange(samples);
            return new LMonitor.Protocol.AgentMessage { Frame = frame };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[agent] 采样失败: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static LMonitor.Protocol.Sample ToSample(MetricSnapshot snapshot, MetricInstance instance)
    {
        var status = snapshot.Status switch
        {
            MetricStatus.Ok => 1,
            MetricStatus.Error => 2,
            MetricStatus.Unsupported => 3,
            MetricStatus.Blocked => 4,
            _ => 0,
        };
        var sample = new LMonitor.Protocol.Sample
        {
            Key = snapshot.Key.ToString(),
            Type = snapshot.Key.TypeName,
            Selector = snapshot.Key.Selector,
            Status = status,
            Detail = snapshot.Detail ?? "",
            Error = snapshot.Error ?? "",
            IntervalMs = (int)Math.Round(instance.IntervalSeconds * 1000),
        };
        if (snapshot.Percent.HasValue) sample.Percent = snapshot.Percent.Value;
        if (snapshot.Used.HasValue) sample.Used = snapshot.Used.Value;
        if (snapshot.Total.HasValue) sample.Total = snapshot.Total.Value;
        if (snapshot.MemoryPercent.HasValue) sample.MemoryPercent = snapshot.MemoryPercent.Value;
        if (snapshot.TemperatureC.HasValue) sample.Temperature = snapshot.TemperatureC.Value;
        if (snapshot.FreeBytes.HasValue) sample.FreeBytes = snapshot.FreeBytes.Value;
        if (snapshot.Cores.HasValue) sample.Cores = snapshot.Cores.Value;
        return sample;
    }

    private sealed class AgentMetricState
    {
        public required MetricInstance Instance { get; init; }
        public TimeSpan Interval { get; init; }
        public DateTimeOffset NextDue { get; set; }

        public static AgentMetricState? Create(AgentMetric metric, string serverId)
        {
            if (!InstanceKey.TryParse(metric.Key, out var key) || key.ServerId != serverId)
            {
                if (!InstanceKey.TryParseType(metric.Type, out var type)) return null;
                key = new InstanceKey(serverId, type, metric.Selector ?? "");
            }
            var interval = TimeSpan.FromMilliseconds(Math.Clamp(metric.IntervalMs, 500, 3600_000));
            return new AgentMetricState
            {
                Instance = new MetricInstance
                {
                    Key = key,
                    IsLocal = false,
                    ServerLabel = serverId,
                    IntervalSeconds = interval.TotalSeconds,
                    DisplayMode = DisplayMode.Line,
                    HistoryCapacity = 60,
                    Vendor = string.IsNullOrWhiteSpace(metric.Vendor) ? "auto" : metric.Vendor!,
                    Paths = metric.Paths != null ? (IReadOnlyList<string>)metric.Paths : Array.Empty<string>(),
                    Command = string.IsNullOrWhiteSpace(metric.Command) ? null : metric.Command,
                    DisplayName = key.Type.ToConfigName(),
                },
                Interval = interval,
                NextDue = DateTimeOffset.MinValue,
            };
        }
    }
}

/// <summary>执行 shell 脚本（/bin/sh -c），输出合并 stdout/stderr。</summary>
internal static class Shell
{
    public static string Run(string script, int timeoutMs)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("/bin/sh")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-c");
        psi.ArgumentList.Add(script);
        using var process = System.Diagnostics.Process.Start(psi) ?? throw new InvalidOperationException("/bin/sh 启动失败");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(true); } catch { }
            return stdout + "\n" + stderr + "\n[agent] 命令超时";
        }
        return stdout + stderr;
    }
}
