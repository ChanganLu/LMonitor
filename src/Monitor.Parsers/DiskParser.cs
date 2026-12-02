using System.Globalization;
using System.Text.RegularExpressions;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>磁盘解析：df -B1M &lt;paths...&gt;。按配置路径拆回实例。</summary>
public static class DiskParser
{
    private static readonly Regex Row = new(
        @"^(?<fs>\S+)\s+(?<total>[\d.]+)\s+(?<used>[\d.]+)\s+(?<avail>[\d.]+)\s+(?<pct>\d+)%\s+(?<mount>.+)$",
        RegexOptions.Compiled);

    private const double MiB = 1024.0 * 1024.0;

    public static IReadOnlyList<MetricSnapshot> Parse(ParseRequest request, string output)
    {
        var rows = new List<DiskRow>();
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Row.Match(line);
            if (!m.Success) continue;
            if (!double.TryParse(m.Groups["total"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var total)) continue;
            if (!double.TryParse(m.Groups["used"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var used)) continue;
            if (!double.TryParse(m.Groups["avail"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var avail)) continue;
            if (!int.TryParse(m.Groups["pct"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct)) pct = 0;
            rows.Add(new DiskRow(m.Groups["mount"].Value.Trim(), m.Groups["fs"].Value, total, used, avail, pct));
        }

        if (rows.Count == 0)
        {
            return ParserRegistry.Unsupported(request.Instance, "df 输出无法识别（期望 df -B1M 的列格式）");
        }

        var paths = request.Instance.Paths.Count > 0 ? request.Instance.Paths : new[] { request.Instance.Selector };
        var snapshots = new List<MetricSnapshot>();
        foreach (var path in paths)
        {
            var row = BestMatch(rows, path);
            if (row == null)
            {
                snapshots.Add(MetricSnapshot.Failed(new InstanceKey(request.Instance.ServerId, MetricType.Disk, path),
                    $"df 输出中找不到路径 {path}（发现: {string.Join(", ", rows.Select(r => r.Mount))}）", request.Source));
                continue;
            }
            var percent = row.TotalMiB > 0 ? Math.Clamp(row.UsedMiB / row.TotalMiB * 100, 0, 100) : row.UsePercent;
            var detail = $"剩余 {ParserRegistry.Fmt(row.AvailMiB / 1024)} GiB / 共 {ParserRegistry.Fmt(row.TotalMiB / 1024)} GiB";
            snapshots.Add(MetricSnapshot.Ok(
                new InstanceKey(request.Instance.ServerId, MetricType.Disk, path),
                percent,
                request.Source,
                row.UsedMiB * MiB,
                row.TotalMiB * MiB,
                detail,
                request.Timestamp) with
            {
                FreeBytes = row.AvailMiB * MiB,
            });
        }
        return snapshots;
    }

    private static DiskRow? BestMatch(List<DiskRow> rows, string path)
    {
        DiskRow? best = null;
        var bestLen = -1;
        foreach (var row in rows)
        {
            var mount = row.Mount;
            bool match;
            if (string.Equals(mount, path, StringComparison.Ordinal)) match = true;
            else if (mount == "/") match = true;
            else match = path.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal);
            if (match && mount.Length > bestLen)
            {
                best = row;
                bestLen = mount.Length;
            }
        }
        if (best == null && rows.Count == 1 && string.Equals(path, "/", StringComparison.Ordinal)) best = rows[0];
        return best;
    }

    private sealed record DiskRow(string Mount, string FileSystem, double TotalMiB, double UsedMiB, double AvailMiB, int UsePercent);
}
