using System.Text;
using System.Text.Json;

namespace LMonitor.Core.Config;

public static class ConfigLoader
{
    public static MonitorConfig Parse(string json) =>
        JsonSerializer.Deserialize<MonitorConfig>(json, ConfigJson.Options) ?? new MonitorConfig();

    public static string Serialize(MonitorConfig config) =>
        JsonSerializer.Serialize(config, ConfigJson.Options);

    /// <summary>加载并校验配置；文件不存在时返回带 error 的结果（调用方可选择生成默认配置）。</summary>
    public static ConfigLoadResult LoadFile(string path, int historyPoints = ConfigDefaults.LineHistoryPoints)
    {
        if (!File.Exists(path))
        {
            return new ConfigLoadResult
            {
                Config = new MonitorConfig(),
                LoadError = $"配置文件不存在: {path}",
            };
        }

        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var cfg = Parse(json);
            var result = ConfigValidator.ValidateAndExpand(cfg, historyPoints, Path.GetDirectoryName(Path.GetFullPath(path)));
            return result;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ConfigLoadResult
            {
                Config = new MonitorConfig(),
                LoadError = $"配置解析失败 ({path}): {ex.Message}",
            };
        }
    }
}
