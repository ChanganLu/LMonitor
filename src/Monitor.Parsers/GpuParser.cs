using System.Globalization;
using System.Text.Json;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>
/// GPU 解析：nvidia-smi CSV / rocm-smi --json。
/// 采集永远查询全部 GPU，gpuIndices 只是显示过滤器，因此这里会为返回的每张卡生成快照。
/// </summary>
public static class GpuParser
{
    private const double MiB = 1024.0 * 1024.0;

    public static IReadOnlyList<MetricSnapshot> Parse(ParseRequest request, string output)
    {
        var text = output.Trim();
        if (text.Length == 0)
        {
            return Failure(request);
        }

        if (text.StartsWith('{') || text.StartsWith('['))
        {
            var rocm = TryParseRocm(request, text);
            if (rocm != null) return rocm;
            return Failure(request, $"ParseError: unable to parse rocm-smi JSON: {Shorten(text)}");
        }

        if (text.Contains(','))
        {
            var nvidia = TryParseNvidia(request, text);
            if (nvidia.Count > 0) return nvidia;
        }

        return Failure(request);
    }

    /// <summary>GPU 采集失败统一为 Error；错误前缀包含 DriverMismatch/DeviceUnavailable/CommandFailed/ParseError。</summary>
    public static IReadOnlyList<MetricSnapshot> Failure(ParseRequest request, string? error = null)
    {
        var message = error ?? GpuErrorClassifier.Classify(request);
        return new[] { MetricSnapshot.Failed(request.Instance.Key, message, request.Source) };
    }

    private static string Shorten(string text) =>
        text.Length <= 300 ? text : text[..300] + "…";

    private static List<MetricSnapshot> TryParseNvidia(ParseRequest request, string output)
    {
        var results = new List<MetricSnapshot>();
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(',');
            if (parts.Length < 3) continue;
            if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)) continue;

            var name = parts.ElementAtOrDefault(1)?.Trim() ?? "";
            var util = ParserRegistry.TryDouble(parts.ElementAtOrDefault(2));
            var usedMib = ParserRegistry.TryDouble(parts.ElementAtOrDefault(3));
            var totalMib = ParserRegistry.TryDouble(parts.ElementAtOrDefault(4));
            var temp = ParserRegistry.TryDouble(parts.ElementAtOrDefault(5));
            var power = ParserRegistry.TryDouble(parts.ElementAtOrDefault(6));

            var memPercent = usedMib.HasValue && totalMib is > 0 ? usedMib.Value / totalMib.Value * 100 : (double?)null;
            var percent = util ?? memPercent ?? 0;
            var detailParts = new List<string> { name };
            if (usedMib.HasValue && totalMib.HasValue)
                detailParts.Add($"{ParserRegistry.Fmt(usedMib.Value, "0")} / {ParserRegistry.Fmt(totalMib.Value, "0")} MiB");
            if (temp.HasValue) detailParts.Add($"{ParserRegistry.Fmt(temp.Value, "0")}°C");
            if (power.HasValue) detailParts.Add($"{ParserRegistry.Fmt(power.Value, "0")} W");

            results.Add(MetricSnapshot.Ok(
                new InstanceKey(request.Instance.ServerId, MetricType.Gpu, index.ToString(CultureInfo.InvariantCulture)),
                percent, request.Source,
                usedMib.HasValue ? usedMib * MiB : null,
                totalMib.HasValue ? totalMib * MiB : null,
                string.Join(" · ", detailParts),
                request.Timestamp) with
            {
                MemoryPercent = memPercent,
                TemperatureC = temp,
            });
        }
        return results;
    }

    private static List<MetricSnapshot>? TryParseRocm(ParseRequest request, string output)
    {
        try
        {
            using var doc = JsonDocument.Parse(output);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var results = new List<MetricSnapshot>();
            foreach (var card in doc.RootElement.EnumerateObject())
            {
                if (!card.Name.StartsWith("card", StringComparison.OrdinalIgnoreCase) ||
                    !int.TryParse(card.Name[4..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                {
                    continue;
                }
                if (card.Value.ValueKind != JsonValueKind.Object) continue;
                var map = card.Value.EnumerateObject()
                    .Where(p => p.Value.ValueKind == JsonValueKind.String || p.Value.ValueKind == JsonValueKind.Number)
                    .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : p.Value.GetRawText(),
                        StringComparer.OrdinalIgnoreCase);

                double? Get(params string[] keys)
                {
                    foreach (var k in keys)
                    {
                        if (map.TryGetValue(k, out var v) && ParserRegistry.TryDouble(v) is { } d) return d;
                    }
                    return null;
                }

                var util = Get("GPU use (%)", "GPU use (Percent)", "GPU Utilization (%)");
                var usedBytes = Get("VRAM Total Used Memory (B)", "GPU memory use (B)");
                var totalBytes = Get("VRAM Total Memory (B)", "GPU memory total (B)");
                var temp = Get("Temperature (Sensor edge) (C)", "Temperature (Sensor junction) (C)", "Temperature (C)");
                var power = Get("Average Graphics Package Power (W)", "Power (W)");

                var memPercent = usedBytes.HasValue && totalBytes is > 0 ? usedBytes.Value / totalBytes.Value * 100 : (double?)null;
                var percent = util ?? memPercent ?? 0;
                var detailParts = new List<string> { card.Name };
                if (usedBytes.HasValue && totalBytes.HasValue)
                    detailParts.Add($"{ParserRegistry.Fmt(usedBytes.Value / MiB, "0")} / {ParserRegistry.Fmt(totalBytes.Value / MiB, "0")} MiB");
                if (temp.HasValue) detailParts.Add($"{ParserRegistry.Fmt(temp.Value, "0")}°C");
                if (power.HasValue) detailParts.Add($"{ParserRegistry.Fmt(power.Value, "0")} W");

                results.Add(MetricSnapshot.Ok(
                    new InstanceKey(request.Instance.ServerId, MetricType.Gpu, index.ToString(CultureInfo.InvariantCulture)),
                    percent, request.Source, usedBytes, totalBytes,
                    string.Join(" · ", detailParts), request.Timestamp) with
                {
                    MemoryPercent = memPercent,
                    TemperatureC = temp,
                });
            }
            return results.Count > 0 ? results : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
