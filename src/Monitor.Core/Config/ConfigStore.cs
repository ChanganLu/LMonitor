using System.Text;
using System.Text.Json;
using LMonitor.Core.Metrics;

namespace LMonitor.Core.Config;

[Flags]
public enum ConfigFileKind
{
    None = 0,
    Config = 1,
    FloatingBall = 2,
    Both = Config | FloatingBall,
}

/// <summary>
/// config.json / floating-ball.json 的定位、原子保存与热重载监听。
/// 两个文件都变更时合并为一次 Both 事件（400ms 去抖）。
/// </summary>
public sealed class ConfigStore : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer? _debounce;
    private readonly object _gate = new();
    private ConfigFileKind? _pending;
    private bool _disposed;

    public string ConfigPath { get; }
    public string FloatingBallPath { get; }
    public string Directory { get; }
    public int HistoryPoints { get; }

    public event Action<ConfigFileKind>? FilesChanged;

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LMonitor");

    public ConfigStore(string? configPath = null, int historyPoints = ConfigDefaults.LineHistoryPoints)
    {
        HistoryPoints = historyPoints;
        var defaultDir = DefaultDirectory;
        ConfigPath = configPath != null
            ? Path.GetFullPath(PathExpander.Expand(configPath))
            : Path.Combine(defaultDir, "config.json");
        Directory = Path.GetDirectoryName(ConfigPath) ?? defaultDir;
        FloatingBallPath = Path.Combine(Directory, "floating-ball.json");
        System.IO.Directory.CreateDirectory(Directory);

        _debounce = new System.Threading.Timer(_ => FlushPending(), null, Timeout.Infinite, Timeout.Infinite);
        try
        {
            _watcher = new FileSystemWatcher(Directory)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
                EnableRaisingEvents = false,
            };
            _watcher.Changed += OnFsEvent;
            _watcher.Created += OnFsEvent;
            _watcher.Renamed += OnFsEvent;
            _watcher.Deleted += OnFsEvent;
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            _watcher = null;
        }
    }

    private void OnFsEvent(object sender, FileSystemEventArgs e)
    {
        var name = Path.GetFileName(e.FullPath);
        var kind = name.Equals("config.json", StringComparison.OrdinalIgnoreCase) ? ConfigFileKind.Config
            : name.Equals("floating-ball.json", StringComparison.OrdinalIgnoreCase) ? ConfigFileKind.FloatingBall
            : (ConfigFileKind)(-1);
        if ((int)kind < 0) return;
        lock (_gate) _pending = _pending is null ? kind : (_pending.Value | kind);
        _debounce?.Change(400, Timeout.Infinite);
    }

    private void FlushPending()
    {
        ConfigFileKind? kind;
        lock (_gate)
        {
            kind = _pending;
            _pending = null;
        }
        if (kind is null) return;
        try { FilesChanged?.Invoke(kind.Value); } catch { }
    }

    public ConfigLoadResult Load()
    {
        var result = ConfigLoader.LoadFile(ConfigPath, HistoryPoints);
        return result;
    }

    public FloatingBallConfig LoadFloatingBall(out string? error)
    {
        error = null;
        if (!File.Exists(FloatingBallPath))
        {
            return FloatingBallConfig.CreateDefault();
        }
        try
        {
            var json = File.ReadAllText(FloatingBallPath, Encoding.UTF8);
            var cfg = JsonSerializer.Deserialize<FloatingBallConfig>(json, ConfigJson.Options);
            if (cfg == null) throw new JsonException("floating-ball.json 内容为空");
            if (cfg.Items == null) cfg.Items = new List<BallItem>();
            return cfg;
        }
        catch (Exception ex)
        {
            error = $"floating-ball.json 解析失败: {ex.Message}";
            return FloatingBallConfig.CreateDefault();
        }
    }

    public void Save(MonitorConfig config)
    {
        AtomicWrite(ConfigPath, ConfigLoader.Serialize(config));
    }

    public void SaveFloatingBall(FloatingBallConfig config)
    {
        AtomicWrite(FloatingBallPath, JsonSerializer.Serialize(config, ConfigJson.Options));
    }

    public static void AtomicWrite(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        if (File.Exists(path))
            File.Replace(tmp, path, null);
        else
            File.Move(tmp, path);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_watcher != null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Changed -= OnFsEvent;
            _watcher.Created -= OnFsEvent;
            _watcher.Renamed -= OnFsEvent;
            _watcher.Deleted -= OnFsEvent;
            _watcher.Dispose();
        }
        _debounce?.Dispose();
    }
}
