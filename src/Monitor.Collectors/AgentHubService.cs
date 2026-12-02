using Grpc.Core;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Protocol;

namespace LMonitor.Collectors;

/// <summary>
/// gRPC Agent 接入点：单向数据面（Hello → MetricFrame/Heartbeat），无入站命令通道。
/// token 为部署时生成的一次性 token；TLS 证书由 Hub 自签名并由 Agent 固定指纹校验。
/// </summary>
public sealed class AgentHubService : LMonitor.Protocol.AgentHub.AgentHubBase
{
    private readonly AgentRegistry _registry;
    private readonly ILogSink _log;

    public AgentHubService(AgentRegistry registry, ILogSink log)
    {
        _registry = registry;
        _log = log;
    }

    public override async Task Connect(IAsyncStreamReader<AgentMessage> requestStream,
        IServerStreamWriter<HubMessage> responseStream, ServerCallContext context)
    {
        var ct = context.CancellationToken;
        try
        {
            if (!await requestStream.MoveNext(ct).ConfigureAwait(false))
            {
                return;
            }
            var first = requestStream.Current;
            if (first.PayloadCase != AgentMessage.PayloadOneofCase.Hello)
            {
                await responseStream.WriteAsync(new HubMessage
                {
                    Ack = new HelloAck { Ok = false, Message = "first message must be Hello" },
                }).ConfigureAwait(false);
                return;
            }

            var hello = first.Hello;
            if (!_registry.TryAuthorize(hello.ServerId, hello.Token))
            {
                _log.Warn("Agent", $"拒绝 Agent 连接: server={hello.ServerId} token 无效或已轮换 peer={context.Peer}");
                await responseStream.WriteAsync(new HubMessage
                {
                    Ack = new HelloAck { Ok = false, Message = "invalid token" },
                }).ConfigureAwait(false);
                return;
            }

            var session = _registry.Register(hello.ServerId, hello.Token, context.Peer, hello.Hostname, hello.AgentVersion, out var timeout);
            _log.Info("Agent", $"{hello.ServerId}: Agent 已连接（{hello.Hostname} v{hello.AgentVersion} pid={hello.Pid} peer={context.Peer}）");
            await responseStream.WriteAsync(new HubMessage
            {
                Ack = new HelloAck { Ok = true, Message = "ok", HeartbeatTimeoutSeconds = timeout },
            }).ConfigureAwait(false);

            try
            {
                while (await requestStream.MoveNext(ct).ConfigureAwait(false))
                {
                    var message = requestStream.Current;
                    switch (message.PayloadCase)
                    {
                        case AgentMessage.PayloadOneofCase.Frame:
                            ApplyFrame(message.Frame);
                            break;
                        case AgentMessage.PayloadOneofCase.Heartbeat:
                            _registry.RecordHeartbeat(hello.ServerId);
                            break;
                    }
                }
            }
            finally
            {
                _registry.Unregister(session);
                _log.Info("Agent", $"{hello.ServerId}: Agent 断开（累计 {session.Frames} 帧）");
            }
        }
        catch (OperationCanceledException)
        {
            // 正常取消
        }
        catch (Exception ex)
        {
            _log.Warn("Agent", $"Agent 连接异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void ApplyFrame(MetricFrame frame)
    {
        if (frame.Samples.Count == 0)
        {
            _registry.RecordHeartbeat(frame.ServerId);
            return;
        }
        var now = DateTimeOffset.Now;
        var list = new List<(InstanceKey, MetricSnapshot)>(frame.Samples.Count);
        foreach (var sample in frame.Samples)
        {
            if (!InstanceKey.TryParse(sample.Key, out var key))
            {
                if (!InstanceKey.TryParseType(sample.Type, out var type)) continue;
                key = new InstanceKey(frame.ServerId, type, sample.Selector);
            }
            var status = sample.Status switch
            {
                1 => MetricStatus.Ok,
                2 => MetricStatus.Error,
                3 => MetricStatus.Unsupported,
                4 => MetricStatus.Blocked,
                _ => MetricStatus.Waiting,
            };
            var snapshot = new MetricSnapshot
            {
                Key = key,
                Status = status,
                Percent = status == MetricStatus.Ok ? sample.Percent : null,
                Used = sample.Used > 0 ? sample.Used : null,
                Total = sample.Total > 0 ? sample.Total : null,
                MemoryPercent = sample.MemoryPercent > 0 ? sample.MemoryPercent : null,
                TemperatureC = sample.Temperature > 0 ? sample.Temperature : null,
                FreeBytes = sample.FreeBytes > 0 ? sample.FreeBytes : null,
                Cores = sample.Cores > 0 ? sample.Cores : null,
                Detail = string.IsNullOrEmpty(sample.Detail) ? null : sample.Detail,
                Error = string.IsNullOrEmpty(sample.Error) ? null : sample.Error,
                Source = CollectSource.Agent,
                Timestamp = now,
            };
            list.Add((key, snapshot));
        }
        if (list.Count > 0)
        {
            _registry.ApplyFrame(frame.ServerId, list);
        }
        else
        {
            _registry.RecordHeartbeat(frame.ServerId);
        }
    }
}
