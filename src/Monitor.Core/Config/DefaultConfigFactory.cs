using LMonitor.Core.Config;

namespace LMonitor.Core.Config;

/// <summary>
/// 首次启动时写入的默认配置：本机 + 两台示例服务器。
/// 主机使用 RFC 5737 文档地址（192.0.2.0/24），不会指向真实机器；请按需替换。
/// </summary>
public static class DefaultConfigFactory
{
    public const string DefaultConfigJsonText = """
{
  "local": {
    "enabled": true,
    "metrics": [
      { "type": "cpu", "enabled": true, "displayMode": "line", "interval": 2 },
      { "type": "mem", "enabled": true, "displayMode": "line", "interval": 5 },
      { "type": "disk", "enabled": true, "displayMode": "ring", "paths": ["C:\\"], "interval": 60 },
      { "type": "gpu", "enabled": true, "displayMode": "line", "gpuIndices": [0], "interval": 2 }
    ]
  },
  "servers": [
    {
      "id": "example-cpu",
      "label": "示例 CPU 服务器",
      "host": "192.0.2.10",
      "user": "monitor",
      "enabled": true,
      "auth": { "mode": "key", "keyPath": "~/.ssh/id_ed25519" },
      "agent": {
        "enabled": true,
        "path": "~/.monitor-agent",
        "transport": "grpc",
        "heartbeatTimeoutSeconds": 30,
        "connect": "auto"
      },
      "metrics": [
        { "type": "cpu", "enabled": true, "displayMode": "line", "interval": 5, "warn": 80, "critical": 95 },
        { "type": "mem", "enabled": true, "displayMode": "line", "interval": 5, "warn": 85, "critical": 95 },
        { "type": "disk", "enabled": true, "displayMode": "ring", "paths": ["/", "/mnt/data"], "interval": 60, "warn": 85, "critical": 95 }
      ]
    },
    {
      "id": "example-gpu",
      "label": "示例 GPU 服务器",
      "host": "192.0.2.20",
      "user": "monitor",
      "enabled": true,
      "auth": { "mode": "key", "keyPath": "~/.ssh/id_ed25519" },
      "agent": {
        "enabled": true,
        "path": "~/.monitor-agent",
        "transport": "grpc",
        "heartbeatTimeoutSeconds": 30,
        "connect": "auto"
      },
      "metrics": [
        { "type": "cpu", "enabled": true, "displayMode": "line", "interval": 5 },
        { "type": "mem", "enabled": true, "displayMode": "line", "interval": 5 },
        { "type": "gpu", "enabled": true, "displayMode": "line", "vendor": "nvidia", "gpuIndices": [], "interval": 2, "warn": 85, "critical": 95 },
        { "type": "disk", "enabled": true, "displayMode": "ring", "paths": ["/", "/data"], "interval": 60, "warn": 90, "critical": 97 }
      ]
    }
  ],
  "ssh": { "batchPerHost": true, "useControlMaster": false, "connectTimeoutSeconds": 10 },
  "app": { "demoMode": false, "autoDemoFallback": true, "startWithWindows": false, "showBallOnStart": true, "historyPoints": 300, "theme": "dark" }
}
""";

    public const string DefaultFloatingBallJsonText = """
{
  "enabled": true,
  "position": { "x": 27, "y": 677, "locked": false, "clickThrough": false, "width": 480 },
  "rotation": { "intervalSeconds": 5, "mode": "sequential", "pauseOnHover": true },
  "items": [
    { "kind": "server", "serverId": "example-cpu", "types": ["cpu", "mem", "disk"], "diskMeasure": "free" },
    { "kind": "metric", "type": "gpu", "serverIds": ["example-gpu"], "gpuMeasure": "utilization" },
    { "kind": "metric", "type": "disk", "serverIds": ["example-gpu"], "diskMeasure": "free" },
    { "kind": "metric", "type": "mem", "serverIds": ["example-gpu", "example-cpu"] }
  ]
}
""";

    public static MonitorConfig CreateConfig() => ConfigLoader.Parse(DefaultConfigJsonText);

    public static FloatingBallConfig CreateFloatingBall() =>
        System.Text.Json.JsonSerializer.Deserialize<FloatingBallConfig>(DefaultFloatingBallJsonText, ConfigJson.Options) ?? FloatingBallConfig.CreateDefault();

    /// <summary>确保配置目录存在并写入默认文件；已存在的不覆盖。</summary>
    public static void SeedIfMissing(ConfigStore store, out bool configCreated, out bool ballCreated)
    {
        configCreated = false;
        ballCreated = false;
        if (!File.Exists(store.ConfigPath))
        {
            ConfigStore.AtomicWrite(store.ConfigPath, DefaultConfigJsonText);
            configCreated = true;
        }
        if (!File.Exists(store.FloatingBallPath))
        {
            ConfigStore.AtomicWrite(store.FloatingBallPath, DefaultFloatingBallJsonText);
            ballCreated = true;
        }
    }
}
