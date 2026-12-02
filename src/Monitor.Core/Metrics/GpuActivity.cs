using System.Globalization;
using System.Text.RegularExpressions;

namespace LMonitor.Core.Metrics;

/// <summary>
/// GPU 活跃度判断。大模型推理/训练常见“轮流工作”：同一时刻只有一张卡利用率很高，
/// 其它卡 0% 利用率但显存仍被占用；因此仅看利用率会把它们误判为空闲。
/// 空闲 = 利用率低于 10% 且显存占用不超过 20 MiB（gdm/驱动常占 4 MiB，不算用户占用）。
/// </summary>
public static class GpuActivity
{
    public const double UtilizationIdleBelowPercent = 10.0;
    public const long MemoryIdleAtMostBytes = 20L * 1024 * 1024;

    public static bool IsIdle(MetricSnapshot? snapshot)
    {
        if (snapshot is not { Status: MetricStatus.Ok }) return false;
        // 利用率未知时保守地视为活跃，避免误报“可用”。
        if (snapshot.Percent is not { } utilization || utilization >= UtilizationIdleBelowPercent) return false;

        if (snapshot.Used is { } used) return used <= MemoryIdleAtMostBytes;
        // 少数采集器不提供 Used，退化为显存百分比（20 MiB 在 8 GiB 卡上约 0.25%）。
        if (snapshot.MemoryPercent is { } memoryPercent) return memoryPercent <= 0.5;
        return true;
    }

    public static string MemoryUsedText(MetricSnapshot? snapshot)
    {
        if (snapshot?.Used is not { } used) return "显存未知";
        return $"{used / 1024d / 1024:0} MiB";
    }
}

/// <summary>GPU 跟踪组：一组 GPU 索引，用于“全部空闲一段时间后提醒可用”。</summary>
public sealed record GpuTrackGroup(IReadOnlyList<int> Indices)
{
    public string Label => "[" + string.Join(", ", Indices) + "]";
}

/// <summary>
/// 解析 GPU 跟踪组字符串：
///   "[0, 1, 2, 3], [4, 5, 6, 7]"
///   "0,1,2,3; 4,5,6,7"
///   "0-3, 4-7"
///   "[[0,1,2,3], [4,5,6,7]]"（JSON 风格也可）
/// 空字符串表示不跟踪。
/// </summary>
public static class GpuTrackGroupParser
{
    private static readonly Regex BracketGroup = new(@"\[([^\]]*)\]", RegexOptions.Compiled);

    public static IReadOnlyList<GpuTrackGroup> Parse(string? raw, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<GpuTrackGroup>();

        var trimmed = raw.Trim();
        // JSON 风格 [[0,1],[2,3]]：去掉最外层括号后按普通分组解析。
        if (trimmed.StartsWith("[[", StringComparison.Ordinal) && trimmed.EndsWith("]]", StringComparison.Ordinal))
        {
            return Parse(trimmed[1..^1], out error);
        }

        var groups = new List<GpuTrackGroup>();
        var matches = BracketGroup.Matches(raw);
        if (matches.Count > 0)
        {
            var leftover = BracketGroup.Replace(raw, " ");
            if (leftover.Any(ch => char.IsDigit(ch) || ch == '-'))
            {
                error = "跟踪组格式无法识别（括号外不应包含索引；示例 [0,1,2,3], [4,5,6,7]）";
                return Array.Empty<GpuTrackGroup>();
            }
            foreach (var match in matches.Cast<Match>()) AddGroup(groups, match.Groups[1].Value, out error);
        }
        else
        {
            // 没有括号：分号分隔多组；只有一组逗号列表时也接受。
            foreach (var part in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                AddGroup(groups, part, out error);
                if (error != null) return Array.Empty<GpuTrackGroup>();
            }
        }

        if (error != null) return Array.Empty<GpuTrackGroup>();
        if (groups.Count == 0)
        {
            error = "跟踪组为空";
            return Array.Empty<GpuTrackGroup>();
        }
        return groups
            .GroupBy(g => string.Join(",", g.Indices))
            .Select(g => g.First())
            .ToList();
    }

    private static void AddGroup(List<GpuTrackGroup> groups, string content, out string? error)
    {
        error = null;
        var indices = new SortedSet<int>();
        foreach (var token in content.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.Contains('-'))
            {
                var parts = token.Split('-', StringSplitOptions.TrimEntries);
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var from) ||
                    !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var to) ||
                    from < 0 || to < from)
                {
                    error = $"跟踪组范围 '{token}' 无法识别";
                    return;
                }
                for (var i = from; i <= to; i++) indices.Add(i);
            }
            else
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) || index < 0)
                {
                    error = $"跟踪组索引 '{token}' 无法识别（必须是非负整数）";
                    return;
                }
                indices.Add(index);
            }
        }
        if (indices.Count == 0)
        {
            error = "跟踪组不能为空";
            return;
        }
        if (indices.Count > 64)
        {
            error = "单个跟踪组最多 64 张 GPU";
            return;
        }
        groups.Add(new GpuTrackGroup(indices.ToList()));
    }
}
