using System.Collections.Concurrent;
using System.Security.Cryptography;
using LMonitor.Core.Metrics;

namespace LMonitor.Collectors;

/// <summary>Hub 侧的 Agent 注册表：一次性部署 token、活动会话、最新快照。</summary>
public sealed class AgentRegistry
{
    public sealed class AgentSession
    {
        public required string ServerId { get; init; }
        public required string Token { get; init; }
        public required string Peer { get; init; }
        public DateTimeOffset ConnectedAt { get; init; } = DateTimeOffset.Now;
        public DateTimeOffset LastHeartbeat { get; set; } = DateTimeOffset.Now;
        public long Frames { get; set; }
        public string? Hostname { get; init; }
        public string? AgentVersion { get; init; }
    }

    private readonly ConcurrentDictionary<string, string> _tokens = new();
    private readonly ConcurrentDictionary<string, AgentSession> _sessions = new();
    private readonly ConcurrentDictionary<InstanceKey, MetricSnapshot> _latest = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastFrame = new();
    private readonly ConcurrentDictionary<string, string> _lastError = new();
    private readonly object _gate = new();

    /// <summary>为某台服务器生成新的部署 token（每次部署/升级轮换）。</summary>
    public string IssueToken(string serverId)
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        lock (_gate)
        {
            foreach (var pair in _tokens.Where(p => p.Value == serverId).ToList())
            {
                _tokens.TryRemove(pair.Key, out _);
            }
            _tokens[token] = serverId;
        }
        return token;
    }

    public bool TryAuthorize(string serverId, string token) =>
        !string.IsNullOrEmpty(token) && _tokens.TryGetValue(token, out var owner) &&
        owner.Equals(serverId, StringComparison.Ordinal);

    public AgentSession Register(string serverId, string token, string peer, string? hostname, string? version, out int heartbeatTimeoutSeconds)
    {
        heartbeatTimeoutSeconds = 30;
        var session = new AgentSession
        {
            ServerId = serverId,
            Token = token,
            Peer = peer,
            Hostname = hostname,
            AgentVersion = version,
        };
        lock (_gate)
        {
            if (_sessions.TryRemove(serverId, out var old))
            {
                // 旧连接残留：仅记录，新连接覆盖
            }
            _sessions[serverId] = session;
        }
        return session;
    }

    public void Unregister(AgentSession session)
    {
        lock (_gate)
        {
            if (_sessions.TryGetValue(session.ServerId, out var current) && ReferenceEquals(current, session))
            {
                _sessions.TryRemove(session.ServerId, out _);
            }
        }
    }

    public void RecordHeartbeat(string serverId)
    {
        if (_sessions.TryGetValue(serverId, out var session)) session.LastHeartbeat = DateTimeOffset.Now;
    }

    public void DropSession(string serverId)
    {
        lock (_gate)
        {
            if (_sessions.TryRemove(serverId, out var s)) s.LastHeartbeat = DateTimeOffset.MinValue;
        }
    }

    public AgentSession? GetSession(string serverId) =>
        _sessions.TryGetValue(serverId, out var session) ? session : null;

    public void ApplyFrame(string serverId, IReadOnlyList<(InstanceKey Key, MetricSnapshot Snapshot)> snapshots)
    {
        var now = DateTimeOffset.Now;
        foreach (var (key, snapshot) in snapshots)
        {
            _latest[key] = snapshot;
        }
        _lastFrame[serverId] = now;
        RecordHeartbeat(serverId);
        if (_sessions.TryGetValue(serverId, out var session)) session.Frames++;
    }

    public bool TryGetLatest(InstanceKey key, out MetricSnapshot snapshot) => _latest.TryGetValue(key, out snapshot!);

    public IReadOnlyList<MetricSnapshot> GetLatestForServer(string serverId) =>
        _latest.Values.Where(v => v.Key.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase)).ToList();

    public DateTimeOffset? LastFrameAt(string serverId) =>
        _lastFrame.TryGetValue(serverId, out var time) ? time : null;

    public void SetError(string serverId, string? error)
    {
        if (string.IsNullOrEmpty(error)) _lastError.TryRemove(serverId, out _);
        else _lastError[serverId] = error;
    }

    public string? LastError(string serverId) =>
        _lastError.TryGetValue(serverId, out var error) ? error : null;

    public void ClearLatest(string serverId)
    {
        foreach (var key in _latest.Keys.Where(k => k.ServerId.Equals(serverId, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _latest.TryRemove(key, out _);
        }
    }
}
