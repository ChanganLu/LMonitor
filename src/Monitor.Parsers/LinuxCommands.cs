using LMonitor.Core.Config;
using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>
/// Linux 侧采集命令模板。
/// GPU 永远查询全部 GPU（不带 -i 过滤）；gpuIndices 只是显示过滤器。
/// CPU 默认命令在远端做两次 /proc/stat 采样，Parser 求差。
/// </summary>
public static class LinuxCommands
{
    public const string NvidiaSmiQuery =
        "nvidia-smi --query-gpu=index,name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits";

    public static string Cpu(MetricInstance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Command)) return instance.Command!;
        return "a=$(grep '^cpu ' /proc/stat); sleep 0.25; b=$(grep '^cpu ' /proc/stat); printf '%s\\n%s\\n' \"$a\" \"$b\"; printf 'MONITOR_CORES=%s\\n' \"$(nproc 2>/dev/null || getconf _NPROCESSORS_ONLN 2>/dev/null || echo 0)\"";
    }

    public static string Mem(MetricInstance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Command)) return instance.Command!;
        return "free -m";
    }

    public static string Disk(IReadOnlyList<string> paths, MetricInstance? instance = null)
    {
        if (!string.IsNullOrWhiteSpace(instance?.Command)) return instance!.Command!;
        return "df -B1M " + string.Join(" ", paths.Select(Quote)) + " 2>&1";
    }

    public static string Gpu(MetricInstance instance)
    {
        if (!string.IsNullOrWhiteSpace(instance.Command)) return instance.Command!;
        var nvidia = NvidiaSmiQuery + " 2>&1";
        var amd = "rocm-smi --json 2>&1";
        return instance.Vendor switch
        {
            "nvidia" => nvidia,
            "amd" => amd,
            "none" => "echo '__NO_GPU__'",
            _ => "(" + nvidia + ") || (" + amd + ")",
        };
    }

    public static string Probe => string.Join("; ",
        "echo ok",
        "uname -sr",
        "nproc",
        "nvidia-smi -L 2>/dev/null | head -3 || true",
        "rocm-smi --showproductname 2>/dev/null | head -3 || true",
        "df -B1M / /mnt/data 2>/dev/null | head -3 || true",
        "free -m | head -2 || true");

    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";

    public static string ExpandRemoteHome(string path)
    {
        // 远端路径保持 ~；SSH shell 会展开。
        var p = path.Trim();
        if (p.StartsWith('"') || p.StartsWith('\'')) p = p.Trim('"', '\'');
        return p;
    }
}
