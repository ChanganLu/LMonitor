using System.Globalization;
using System.Text.RegularExpressions;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>
/// CPU 解析：
///  - 两次 /proc/stat 采样求差（mode: stat，默认命令模板）；
///  - top 文本保守解析（mode: text，配置 command 匹配 top 时）；
///  - mpstat 平均行。
/// </summary>
public static class CpuParser
{
    private static readonly Regex TopIdle = new(@"([\d.]+)\s*id", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<MetricSnapshot> Parse(ParseRequest request, string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var cores = ParseCores(lines);

        var statLines = lines.Where(IsCpuStatLine).Take(2).ToList();
        if (statLines.Count == 2)
        {
            if (TryDelta(statLines[0], statLines[1], out var percent, out var detail))
            {
                return new[]
                {
                    MetricSnapshot.Ok(request.Instance.Key, percent, request.Source, detail: detail, ts: request.Timestamp)
                        with { Cores = cores },
                };
            }
            return ParserRegistry.Unsupported(request.Instance, "两次 /proc/stat 采样无变化，无法计算 CPU 使用率");
        }

        if (lines.Any(l => l.Contains("Cpu(s)", StringComparison.OrdinalIgnoreCase)))
        {
            var line = lines.First(l => l.Contains("Cpu(s)", StringComparison.OrdinalIgnoreCase));
            var m = TopIdle.Match(line);
            if (m.Success && ParserRegistry.TryDouble(m.Groups[1].Value) is { } idle)
            {
                var percent = Math.Clamp(100 - idle, 0, 100);
                return new[]
                {
                    MetricSnapshot.Ok(request.Instance.Key, percent, request.Source, detail: "mode: text", ts: request.Timestamp)
                        with { Cores = cores },
                };
            }
            return ParserRegistry.Unsupported(request.Instance, "top 输出中找不到 idle 字段");
        }

        // mpstat: 形如 "Average:     all    0.11    0.00 ... 99.50"
        var mpstat = lines.FirstOrDefault(l => l.Contains("Average:", StringComparison.OrdinalIgnoreCase) && l.Contains("all", StringComparison.OrdinalIgnoreCase))
                     ?? lines.FirstOrDefault(l => l.TrimStart().StartsWith("all", StringComparison.OrdinalIgnoreCase));
        if (mpstat != null)
        {
            var tokens = mpstat.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var numbers = tokens.Skip(2).Select(ParserRegistry.TryDouble).Where(v => v.HasValue).Select(v => v!.Value).ToList();
            if (numbers.Count > 0)
            {
                var idle = numbers[^1];
                return new[]
                {
                    MetricSnapshot.Ok(request.Instance.Key, Math.Clamp(100 - idle, 0, 100), request.Source, detail: "mode: mpstat", ts: request.Timestamp)
                        with { Cores = cores },
                };
            }
        }

        return ParserRegistry.Unsupported(request.Instance,
            "无法识别的 CPU 输出（支持两次 /proc/stat、top、mpstat）");
    }

    private static int? ParseCores(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("MONITOR_CORES=", StringComparison.Ordinal)) continue;
            if (int.TryParse(trimmed["MONITOR_CORES=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cores) && cores > 0)
            {
                return cores;
            }
        }
        return null;
    }

    private static bool IsCpuStatLine(string line) =>
        line.StartsWith("cpu ", StringComparison.Ordinal) || line.StartsWith("cpu\t", StringComparison.Ordinal);

    private static bool TryDelta(string first, string second, out double percent, out string detail)
    {
        var a = ParseStat(first);
        var b = ParseStat(second);
        percent = 0;
        detail = "";
        if (a == null || b == null) return false;

        double total = 0, idle = 0;
        for (var i = 0; i < 8; i++)
        {
            total += b[i] - a[i];
            if (i == 3 || i == 4) idle += b[i] - a[i]; // idle + iowait
        }
        if (total <= 0) return false;
        percent = Math.Clamp(100.0 * (total - idle) / total, 0, 100);
        detail = $"mode: stat · Δtotal={total.ToString("0", CultureInfo.InvariantCulture)} ticks";
        return true;
    }

    private static double[]? ParseStat(string line)
    {
        var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 5) return null;
        var values = new double[8];
        for (var i = 0; i < 8; i++)
        {
            if (i + 1 >= tokens.Length) break;
            if (!double.TryParse(tokens[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])) return null;
        }
        return values;
    }
}
