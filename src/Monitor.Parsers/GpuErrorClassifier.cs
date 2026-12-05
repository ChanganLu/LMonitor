using LMonitor.Core.Metrics;

namespace LMonitor.Parsers;

/// <summary>GPU 采集失败的具体原因。Error 文本以类型前缀开头，便于 UI 过滤/本地化。</summary>
public static class GpuErrorClassifier
{
    public static string Classify(ParseRequest request)
    {
        var output = string.IsNullOrWhiteSpace(request.Output) ? request.ErrorOutput : request.Output;
        var text = (output ?? "").Trim();
        var lower = text.ToLowerInvariant();

        if (request.ExitCode != 0)
        {
            var detail = string.IsNullOrWhiteSpace(text)
                ? $"nvidia-smi/rocm-smi exited with code {request.ExitCode}"
                : text;
            return $"CommandFailed: {Trim(detail)} (exit {request.ExitCode})";
        }

        if (text.Length == 0)
        {
            return "NoOutput: GPU command returned no output (device or driver unavailable?)";
        }

        if (lower.Contains("driver/library version mismatch") ||
            lower.Contains("nvml library version") ||
            lower.Contains("failed to initialize nvml"))
        {
            return $"DriverMismatch: {Trim(text)}";
        }

        if (lower.Contains("couldn't communicate with the nvidia driver") ||
            lower.Contains("could not communicate with the nvidia driver") ||
            lower.Contains("no devices were found") ||
            lower.Contains("nvidia-smi has failed"))
        {
            return $"DeviceUnavailable: {Trim(text)}";
        }

        if (lower.Contains("command not found") ||
            lower.Contains("permission denied") ||
            lower.Contains("operation not permitted"))
        {
            return $"CommandFailed: {Trim(text)}";
        }

        return $"ParseError: unable to parse GPU output: {Trim(text)}";
    }

    private static string Trim(string text)
    {
        var value = text.Replace("\r", "").Trim();
        return value.Length <= 500 ? value : value[..500] + "…";
    }
}
