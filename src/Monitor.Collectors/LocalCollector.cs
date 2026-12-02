using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using LMonitor.Parsers;

namespace LMonitor.Collectors;

/// <summary>
/// 本地采集器：LibreHardwareMonitorLib（CPU/GPU 传感器）+ PerformanceCounter + DriveInfo + GlobalMemoryStatusEx。
/// 无管理员权限时降级到 PerformanceCounter + DriveInfo，并在 UI 显示“受限模式”。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LocalCollector : ILocalSampler, IDisposable
{
    private readonly ILogSink _log;
    private readonly object _gate = new();
    private Computer? _lhm;
    private bool _lhmOpened;
    private bool _lhmFailed;
    private PerformanceCounter? _cpuCounter;
    private bool _cpuCounterFailed;
    private DateTimeOffset _lastCpuSampleAt = DateTimeOffset.MinValue;

    public LocalCollector(ILogSink log)
    {
        _log = log;
        IsElevated = CheckElevated();
        TryInitLhm();
        TryInitPerfCounter();
        ModeDescription = (IsElevated && _lhmOpened)
            ? "完整模式（LibreHardwareMonitor）"
            : "受限模式（PerformanceCounter + DriveInfo，GPU 传感器可能不可用）";
        RestrictedMode = !(IsElevated && _lhmOpened);
        _log.Info("Local", $"{ModeDescription}；管理员权限={IsElevated}");
    }

    public bool RestrictedMode { get; }
    public string ModeDescription { get; }
    public bool IsElevated { get; }
    public bool LhmAvailable => _lhmOpened && !_lhmFailed;

    private static bool CheckElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    private void TryInitLhm()
    {
        try
        {
            _lhm = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true,
                IsMemoryEnabled = true,
                IsStorageEnabled = false,
                IsMotherboardEnabled = false,
                IsControllerEnabled = false,
            };
            _lhm.Open();
            _lhmOpened = true;
        }
        catch (Exception ex)
        {
            _lhmFailed = true;
            _log.Warn("Local", $"LibreHardwareMonitor 初始化失败: {ex.Message}");
        }
    }

    private void TryInitPerfCounter()
    {
        try
        {
            _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", readOnly: true);
            _cpuCounter.NextValue();
            _lastCpuSampleAt = DateTimeOffset.Now;
        }
        catch (Exception ex)
        {
            _cpuCounterFailed = true;
            _log.Warn("Local", $"PerformanceCounter 不可用: {ex.Message}");
        }
    }

    public Task<IReadOnlyList<MetricSnapshot>> CollectAsync(IReadOnlyList<MetricInstance> instances, CancellationToken ct)
        => Task.Run(() => Collect(instances), ct);

    private IReadOnlyList<MetricSnapshot> Collect(IReadOnlyList<MetricInstance> instances)
    {
        var now = DateTimeOffset.Now;
        var results = new List<MetricSnapshot>();

        List<GpuInfo>? gpus = null;

        foreach (var inst in instances)
        {
            switch (inst.Type)
            {
                case MetricType.Cpu:
                    results.Add(CollectCpu(inst, now));
                    break;
                case MetricType.Mem:
                    results.Add(CollectMem(inst, now));
                    break;
                case MetricType.Disk:
                    results.AddRange(CollectDisk(inst, now));
                    break;
                case MetricType.Gpu:
                    gpus ??= CollectGpus(now);
                    if (gpus.Count == 0)
                    {
                        results.Add(MetricSnapshot.Unsupported(inst.Key, "未检测到本地 GPU（LibreHardwareMonitor / nvidia-smi 均无结果）", CollectSource.Local));
                    }
                    else
                    {
                        foreach (var gpu in gpus)
                        {
                            results.Add(MetricSnapshot.Ok(
                                new InstanceKey("local", MetricType.Gpu, gpu.Index.ToString(CultureInfo.InvariantCulture)),
                                gpu.Percent, CollectSource.Local, gpu.UsedBytes, gpu.TotalBytes, gpu.Detail, now) with
                            {
                                MemoryPercent = gpu.MemoryPercent,
                                TemperatureC = gpu.TemperatureC,
                            });
                        }
                    }
                    break;
            }
        }
        return results;
    }

    private MetricSnapshot CollectCpu(MetricInstance inst, DateTimeOffset now)
    {
        double? percent = null;

        // 1) LibreHardwareMonitor CPU Total load
        if (LhmAvailable)
        {
            try
            {
                lock (_gate)
                {
                    foreach (var hw in _lhm!.Hardware.Where(h => h.HardwareType == HardwareType.Cpu))
                    {
                        hw.Update();
                        var load = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load &&
                                                                  s.Name.Equals("CPU Total", StringComparison.OrdinalIgnoreCase));
                        if (load?.Value is { } v)
                        {
                            percent = Math.Clamp(v, 0, 100);
                            break;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _lhmFailed = true;
                _log.Warn("Local", $"LibreHardwareMonitor CPU 采样失败，降级: {ex.Message}");
            }
        }

        // 2) PerformanceCounter 降级
        if (percent == null && !_cpuCounterFailed && _cpuCounter != null)
        {
            try
            {
                percent = Math.Clamp(_cpuCounter.NextValue(), 0, 100);
                _lastCpuSampleAt = now;
            }
            catch (Exception ex)
            {
                _cpuCounterFailed = true;
                _log.Warn("Local", $"PerformanceCounter CPU 采样失败: {ex.Message}");
            }
        }

        if (percent == null)
        {
            return MetricSnapshot.Failed(inst.Key, "本地 CPU 采样不可用", CollectSource.Local);
        }
        var detail = $"{Environment.ProcessorCount} 逻辑核";
        return MetricSnapshot.Ok(inst.Key, percent.Value, CollectSource.Local, detail: detail, ts: now) with
        {
            Cores = Environment.ProcessorCount,
        };
    }

    private MetricSnapshot CollectMem(MetricInstance inst, DateTimeOffset now)
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref status) || status.ullTotalPhys == 0)
        {
            return MetricSnapshot.Failed(inst.Key, "GlobalMemoryStatusEx 调用失败", CollectSource.Local);
        }
        var total = status.ullTotalPhys;
        var used = total - status.ullAvailPhys;
        var percent = Math.Clamp((double)used / total * 100, 0, 100);
        var detail = $"{ParserRegistry.Fmt(used / 1024.0 / 1024 / 1024)} / {ParserRegistry.Fmt(total / 1024.0 / 1024 / 1024)} GiB";
        return MetricSnapshot.Ok(inst.Key, percent, CollectSource.Local, used, total, detail, now);
    }

    private List<MetricSnapshot> CollectDisk(MetricInstance inst, DateTimeOffset now)
    {
        var results = new List<MetricSnapshot>();
        var paths = inst.Paths.Count > 0 ? inst.Paths : new[] { inst.Selector };
        foreach (var path in paths)
        {
            var key = new InstanceKey("local", MetricType.Disk, path);
            try
            {
                var root = Path.GetPathRoot(Environment.ExpandEnvironmentVariables(path));
                if (string.IsNullOrEmpty(root))
                {
                    results.Add(MetricSnapshot.Failed(key, $"无法解析盘符: {path}", CollectSource.Local));
                    continue;
                }
                var drive = new DriveInfo(root);
                if (!drive.IsReady || drive.TotalSize == 0)
                {
                    results.Add(MetricSnapshot.Failed(key, $"驱动器未就绪: {root}", CollectSource.Local));
                    continue;
                }
                var total = drive.TotalSize;
                var free = drive.TotalFreeSpace;
                var used = total - free;
                var percent = Math.Clamp((double)used / total * 100, 0, 100);
                var detail = $"剩余 {ParserRegistry.Fmt(free / 1024.0 / 1024 / 1024)} GiB / 共 {ParserRegistry.Fmt(total / 1024.0 / 1024 / 1024)} GiB";
                results.Add(MetricSnapshot.Ok(key, percent, CollectSource.Local, used, total, detail, now) with
                {
                    FreeBytes = free,
                });
            }
            catch (Exception ex)
            {
                results.Add(MetricSnapshot.Failed(key, ex.Message, CollectSource.Local));
            }
        }
        return results;
    }

    private List<GpuInfo> CollectGpus(DateTimeOffset now)
    {
        var gpus = new List<GpuInfo>();

        if (LhmAvailable)
        {
            try
            {
                lock (_gate)
                {
                    var index = 0;
                    foreach (var hw in _lhm!.Hardware.Where(h => h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel))
                    {
                        hw.Update();
                        double? load = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Load &&
                                                                      (s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase) ||
                                                                       s.Name.Contains("D3D", StringComparison.OrdinalIgnoreCase)))?.Value;
                        var usedMb = hw.Sensors.FirstOrDefault(s => s.Name.Contains("GPU Memory Used", StringComparison.OrdinalIgnoreCase))?.Value;
                        var totalMb = hw.Sensors.FirstOrDefault(s => s.Name.Contains("GPU Memory Total", StringComparison.OrdinalIgnoreCase))?.Value;
                        var temp = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Temperature &&
                                                                  s.Name.Contains("GPU", StringComparison.OrdinalIgnoreCase))?.Value;
                        var power = hw.Sensors.FirstOrDefault(s => s.SensorType == SensorType.Power)?.Value;

                        var used = usedMb.HasValue ? usedMb.Value * 1024 * 1024 : (double?)null;
                        var total = totalMb.HasValue ? totalMb.Value * 1024 * 1024 : (double?)null;
                        var percent = load ?? (used.HasValue && total is > 0 ? used.Value / total.Value * 100 : (double?)null);
                        if (percent == null) continue;
                        var memoryPercent = used.HasValue && total is > 0 ? used.Value / total.Value * 100 : (double?)null;

                        var detailParts = new List<string> { hw.Name };
                        if (usedMb.HasValue && totalMb.HasValue)
                            detailParts.Add($"{ParserRegistry.Fmt(usedMb.Value, "0")} / {ParserRegistry.Fmt(totalMb.Value, "0")} MiB");
                        if (temp.HasValue) detailParts.Add($"{ParserRegistry.Fmt(temp.Value, "0")}°C");
                        if (power.HasValue) detailParts.Add($"{ParserRegistry.Fmt(power.Value, "0")} W");

                        gpus.Add(new GpuInfo(index++, Math.Clamp(percent.Value, 0, 100), used, total,
                            string.Join(" · ", detailParts), memoryPercent, temp));
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Warn("Local", $"LibreHardwareMonitor GPU 采样失败: {ex.Message}");
            }
        }

        if (gpus.Count == 0)
        {
            gpus.AddRange(TryNvidiaSmi(now));
        }
        return gpus;
    }

    /// <summary>降级：调用本机 nvidia-smi（如存在），复用远端 GPU Parser。</summary>
    private List<GpuInfo> TryNvidiaSmi(DateTimeOffset now)
    {
        try
        {
            var psi = new ProcessStartInfo("nvidia-smi", "--query-gpu=index,name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(psi);
            if (process == null) return new List<GpuInfo>();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(4000))
            {
                try { process.Kill(); } catch { }
                return new List<GpuInfo>();
            }
            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(output)) return new List<GpuInfo>();

            var synthetic = new MetricInstance
            {
                Key = new InstanceKey("local", MetricType.Gpu, "0"),
                IsLocal = true,
                IntervalSeconds = 2,
                Vendor = "nvidia",
            };
            var snapshots = ParserRegistry.Parse(new ParseRequest(synthetic,
                "nvidia-smi --query-gpu=...", output, 0, null, CollectSource.Local, now));
            return snapshots
                .Where(s => s.Status == MetricStatus.Ok && s.Percent.HasValue)
                .Select(s => new GpuInfo(int.Parse(s.Key.Selector, CultureInfo.InvariantCulture), s.Percent!.Value,
                    s.Used, s.Total, s.Detail ?? "", s.MemoryPercent, s.TemperatureC))
                .ToList();
        }
        catch
        {
            return new List<GpuInfo>();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { _lhm?.Close(); } catch { }
        }
        try { _cpuCounter?.Dispose(); } catch { }
    }

    private sealed record GpuInfo(int Index, double Percent, double? UsedBytes, double? TotalBytes, string Detail,
        double? MemoryPercent = null, double? TemperatureC = null);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
