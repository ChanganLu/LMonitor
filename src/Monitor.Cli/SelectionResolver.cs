using System.Globalization;
using LMonitor.Core.Config;
using LMonitor.Core.Metrics;

namespace LMonitor.Cli;

public sealed record SelectionResult(List<MetricInstance> Instances, List<string> Errors);

/// <summary>
/// CLI 指标选择：支持实例键（serverId|type|selector）与 type:selector 简写。
/// 例如 --host 3090 --metrics gpu:0,gpu:1,disk:/data；--local --metrics cpu,mem。
/// </summary>
public static class SelectionResolver
{
    public static SelectionResult Resolve(IReadOnlyList<MetricInstance> all, string? host, bool local, string? metricsText)
    {
        var errors = new List<string>();
        if (!string.IsNullOrWhiteSpace(host) && host.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            local = true;
            host = null;
        }

        var scope = all.Where(i => i.Enabled).ToList();
        if (!string.IsNullOrWhiteSpace(host))
        {
            scope = scope.Where(i => i.ServerId.Equals(host, StringComparison.OrdinalIgnoreCase)).ToList();
            if (scope.Count == 0)
            {
                errors.Add($"服务器 '{host}' 不存在或没有启用的指标");
                return new SelectionResult(new List<MetricInstance>(), errors);
            }
        }
        else if (local)
        {
            scope = scope.Where(i => i.IsLocal).ToList();
            if (scope.Count == 0)
            {
                errors.Add("本地没有启用的指标（local.enabled / metrics）");
                return new SelectionResult(new List<MetricInstance>(), errors);
            }
        }

        if (string.IsNullOrWhiteSpace(metricsText))
        {
            return new SelectionResult(scope, errors);
        }

        var selected = new List<MetricInstance>();
        foreach (var raw in metricsText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = raw.Trim();
            if (token.Length == 0) continue;
            if (!InstanceKey.TryParse(token, out var key))
            {
                errors.Add($"无法解析指标 '{raw}'（支持 type、type:selector、serverId|type|selector）");
                continue;
            }

            List<MetricInstance> matches;
            if (!string.IsNullOrEmpty(key.ServerId))
            {
                matches = all.Where(i => i.Key == key).ToList();
            }
            else
            {
                matches = scope.Where(i => i.Type == key.Type &&
                                           (key.Selector.Length == 0 || string.Equals(i.Selector, key.Selector, StringComparison.Ordinal)))
                               .ToList();
                if (matches.Count == 0)
                {
                    var template = scope.FirstOrDefault(i => i.Type == key.Type) ?? scope.FirstOrDefault();
                    if (template != null)
                    {
                        // 未配置的 selector：用同类型实例作为模板临时采集（例如 gpu:5）
                        matches.Add(template.ForRequest(key.Type, key.Selector));
                    }
                }
            }

            if (matches.Count == 0)
            {
                errors.Add($"没有匹配的指标: {raw}");
                continue;
            }
            foreach (var m in matches)
            {
                if (!selected.Any(s => s.Key == m.Key)) selected.Add(m);
            }
        }

        return new SelectionResult(selected, errors);
    }

    public static string StatusText(MetricStatus status) => status switch
    {
        MetricStatus.Ok => "ok",
        MetricStatus.Error => "error",
        MetricStatus.Unsupported => "unsupported",
        MetricStatus.Blocked => "blocked",
        _ => "waiting",
    };

    public static string ValueText(MetricSnapshot snapshot)
    {
        if (snapshot.Status != MetricStatus.Ok || snapshot.Percent == null) return "-";
        return snapshot.Percent.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%";
    }
}
