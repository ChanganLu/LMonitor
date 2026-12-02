using System.Globalization;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>内存解析：free -m（默认）/ free -b / /proc/meminfo。</summary>
public static class MemParser
{
    private const double MiB = 1024.0 * 1024.0;

    public static IReadOnlyList<MetricSnapshot> Parse(ParseRequest request, string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        var freeLine = lines.FirstOrDefault(l => l.StartsWith("Mem:", StringComparison.Ordinal))
                       ?? lines.FirstOrDefault(l => l.StartsWith("Mem：", StringComparison.Ordinal));
        if (freeLine != null)
        {
            var tokens = freeLine.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 3 &&
                ParserRegistry.TryDouble(tokens[1]) is { } total &&
                ParserRegistry.TryDouble(tokens[2]) is { } used &&
                total > 0)
            {
                // free 默认单位随输出而定；Linux 默认 -m。命令模板固定 -m。
                var totalBytes = total * MiB;
                var usedBytes = used * MiB;
                var percent = Math.Clamp(used / total * 100, 0, 100);
                var detail = $"{ParserRegistry.Fmt(used / 1024)} / {ParserRegistry.Fmt(total / 1024)} GiB";
                return new[] { MetricSnapshot.Ok(request.Instance.Key, percent, request.Source, usedBytes, totalBytes, detail, request.Timestamp) };
            }
            return ParserRegistry.Unsupported(request.Instance, "free 输出格式无法识别");
        }

        var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var rest = line[(idx + 1)..].Trim();
            var tokens = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length > 0 && ParserRegistry.TryDouble(tokens[0]) is { } kb) values[key] = kb; // kB
        }
        if (values.TryGetValue("MemTotal", out var totalKb) && totalKb > 0)
        {
            var available = values.TryGetValue("MemAvailable", out var av) ? av
                : values.TryGetValue("MemFree", out var free) ? free + (values.TryGetValue("Buffers", out var b) ? b : 0) : 0;
            var usedKb = Math.Max(0, totalKb - available);
            var percent = Math.Clamp(usedKb / totalKb * 100, 0, 100);
            var detail = $"{ParserRegistry.Fmt(usedKb / 1024 / 1024)} / {ParserRegistry.Fmt(totalKb / 1024 / 1024)} GiB";
            return new[] { MetricSnapshot.Ok(request.Instance.Key, percent, request.Source, usedKb * 1024, totalKb * 1024, detail, request.Timestamp) };
        }

        return ParserRegistry.Unsupported(request.Instance, "无法识别的内存输出（支持 free / /proc/meminfo）");
    }
}
