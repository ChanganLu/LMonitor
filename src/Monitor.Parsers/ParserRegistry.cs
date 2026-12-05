using System.Globalization;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

public sealed record ParseRequest(
    MetricInstance Instance,
    string Command,
    string Output,
    int ExitCode,
    string? ErrorOutput,
    CollectSource Source,
    DateTimeOffset Timestamp);

/// <summary>
/// Parser 注册表：不认识输出格式时返回 Unsupported（不是 Error，不崩溃）。
/// 所有数值解析强制 InvariantCulture。
/// </summary>
public static class ParserRegistry
{
    public static IReadOnlyList<MetricSnapshot> Parse(ParseRequest request)
    {
        if (request.ExitCode != 0)
        {
            if (request.Instance.Type == MetricType.Gpu)
            {
                return GpuParser.Failure(request);
            }
            var message = string.IsNullOrWhiteSpace(request.ErrorOutput)
                ? $"命令退出码 {request.ExitCode}"
                : Trim(request.ErrorOutput);
            return new[] { MetricSnapshot.Failed(request.Instance.Key, message, request.Source) };
        }

        var output = request.Output ?? "";
        try
        {
            return request.Instance.Type switch
            {
                MetricType.Cpu => CpuParser.Parse(request, output),
                MetricType.Mem => MemParser.Parse(request, output),
                MetricType.Disk => DiskParser.Parse(request, output),
                MetricType.Gpu => GpuParser.Parse(request, output),
                _ => Unsupported(request.Instance, $"未知指标类型 {request.Instance.Type}"),
            };
        }
        catch (Exception ex)
        {
            if (request.Instance.Type == MetricType.Gpu)
            {
                return GpuParser.Failure(request, $"ParseError: GPU parser exception: {ex.Message}");
            }
            // 解析异常按 Unsupported 处理，避免把“格式不认识”误报为采集错误
            return Unsupported(request.Instance, $"解析失败: {ex.Message}");
        }
    }

    public static IReadOnlyList<MetricSnapshot> Unsupported(MetricInstance instance, string message) =>
        new[] { MetricSnapshot.Unsupported(instance.Key, message) };

    public static string Trim(string text, int max = 600)
    {
        var t = text.Trim().Replace("\r", "");
        return t.Length <= max ? t : t[..max] + "…";
    }

    public static double? TryDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (t is "[N/A]" or "N/A" or "[Not Supported]" or "[Not supported]" or "Unknown") return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    public static string Fmt(double value, string format = "0.0") =>
        value.ToString(format, CultureInfo.InvariantCulture);
}
