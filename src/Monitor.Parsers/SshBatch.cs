using System.Text;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

public enum BatchKind
{
    Cpu,
    Mem,
    Disk,
    Gpu,
    Custom,
}

public sealed record BatchSection(
    string Token,
    MetricInstance Instance,
    BatchKind Kind,
    string Command,
    IReadOnlyList<string> Paths);

/// <summary>
/// 把一台主机（或 Agent 本机）上所有到期实例合并成“一次” shell 脚本。
/// 每个 section 用唯一分隔符切分输出，并记录退出码。
/// SSH 采集和 Linux Agent 共用这套批量/解析逻辑，保证两条通道语义一致。
/// </summary>
public sealed class SshBatch
{
    public required string Script { get; init; }
    public required IReadOnlyList<BatchSection> Sections { get; init; }

    public static SshBatch Build(IReadOnlyList<MetricInstance> instances, string? nonce = null)
    {
        var id = nonce ?? Guid.NewGuid().ToString("N")[..10];
        var sections = new List<BatchSection>();
        var seenKind = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.Append("export LC_ALL=C; export LANG=C;\n");

        foreach (var inst in instances)
        {
            string key;
            switch (inst.Type)
            {
                case MetricType.Cpu when inst.Command == null:
                    key = "cpu";
                    break;
                case MetricType.Mem when inst.Command == null:
                    key = "mem";
                    break;
                case MetricType.Disk when inst.Command == null:
                    key = "disk";
                    break;
                case MetricType.Gpu when inst.Command == null:
                    key = "gpu:" + inst.Vendor;
                    break;
                default:
                    key = "custom:" + inst.Key;
                    break;
            }
            if (!seenKind.Add(key)) continue;

            if (inst.Type == MetricType.Disk && inst.Command == null)
            {
                // 合并所有磁盘指标的路径到一个 df 命令
                var allPaths = new List<string>();
                foreach (var di in instances.Where(i => i.Type == MetricType.Disk && i.Command == null))
                {
                    foreach (var p in di.Paths.Count > 0 ? di.Paths : new[] { di.Selector })
                    {
                        if (!allPaths.Contains(p)) allPaths.Add(p);
                    }
                }
                sections.Add(new BatchSection(id + "_" + sections.Count, inst, BatchKind.Disk,
                    LinuxCommands.Disk(allPaths, inst), allPaths));
                continue;
            }

            var (kind, command) = inst.Type switch
            {
                MetricType.Cpu => (inst.Command != null ? BatchKind.Custom : BatchKind.Cpu,
                    inst.Command ?? LinuxCommands.Cpu(inst)),
                MetricType.Mem => (inst.Command != null ? BatchKind.Custom : BatchKind.Mem,
                    inst.Command ?? LinuxCommands.Mem(inst)),
                MetricType.Gpu => (inst.Command != null ? BatchKind.Custom : BatchKind.Gpu,
                    inst.Command ?? LinuxCommands.Gpu(inst)),
                MetricType.Disk => (BatchKind.Custom, inst.Command ?? "true"),
                _ => (BatchKind.Custom, "true"),
            };
            sections.Add(new BatchSection(id + "_" + sections.Count, inst, kind, command, inst.Paths));
        }

        var index = 0;
        foreach (var section in sections)
        {
            sb.Append("printf '\\n__SEP_").Append(section.Token).Append("__\\n'\n");
            sb.Append("(\n").Append(section.Command).Append("\n) 2>&1\n");
            sb.Append("__mon_rc_").Append(index).Append("=$?\n");
            sb.Append("printf '\\n__RC_").Append(section.Token).Append("__=%s\\n' \"$__mon_rc_").Append(index).Append("\"\n");
            index++;
        }
        return new SshBatch { Script = sb.ToString(), Sections = sections };
    }

    public sealed record SectionOutput(string Token, string Output, int ExitCode);

    /// <summary>按 token 还原各 section 的输出与退出码。</summary>
    public List<SectionOutput> Split(string rawOutput)
    {
        var results = new List<SectionOutput>();
        foreach (var section in Sections)
        {
            var sepToken = $"__SEP_{section.Token}__";
            var rcPrefix = $"__RC_{section.Token}__=";
            var lines = rawOutput.Replace("\r\n", "\n").Split('\n');
            var start = Array.FindIndex(lines, l => l.Trim() == sepToken);
            if (start < 0)
            {
                results.Add(new SectionOutput(section.Token, "", -1));
                continue;
            }
            var end = -1;
            for (var i = start + 1; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith(rcPrefix, StringComparison.Ordinal))
                {
                    end = i;
                    break;
                }
            }
            if (end < 0)
            {
                results.Add(new SectionOutput(section.Token, string.Join("\n", lines.Skip(start + 1)), 0));
                continue;
            }
            var rcText = lines[end].Trim()[rcPrefix.Length..].Trim();
            int.TryParse(rcText, out var rc);
            results.Add(new SectionOutput(section.Token, string.Join("\n", lines.Skip(start + 1).Take(end - start - 1)), rc));
        }
        return results;
    }
}
