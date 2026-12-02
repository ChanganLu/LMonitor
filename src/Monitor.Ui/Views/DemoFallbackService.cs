using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;

namespace LMonitor.Ui.Views;

/// <summary>
/// Demo 模式：配置不可达 / 首次启动时用生成值驱动 UI（app.demoMode 强制，或 app.autoDemoFallback 在 15s 无数据后回退）。
/// 真实数据到达后自动停止对应实例的演示值。
/// </summary>
public sealed class DemoFallbackService
{
    private readonly AppRuntime _runtime;
    private readonly ILogSink _log;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.Now;
    private bool _logged;

    public DemoFallbackService(AppRuntime runtime, ILogSink log, bool forced)
    {
        _runtime = runtime;
        _log = log;
        Forced = forced;
    }

    public bool Forced { get; }
    public bool Active { get; private set; }

    public void Tick(DateTimeOffset now)
    {
        var config = _runtime.Config?.Config;
        if (config == null) return;
        var demoSetting = config.App?.DemoMode == true;
        if (!Forced && !demoSetting && config.App?.AutoDemoFallback == false) return;

        var forcedNow = Forced || demoSetting;
        var active = false;
        foreach (var inst in _runtime.Instances)
        {
            var latest = _runtime.Snapshots.Latest(inst.Key);
            bool useDemo;
            if (forcedNow)
            {
                useDemo = latest == null || latest.Source != CollectSource.Demo ||
                          (now - latest.Timestamp).TotalSeconds >= Math.Max(inst.IntervalSeconds, 0.5);
            }
            else
            {
                var waited = (now - _startedAt).TotalSeconds > 15;
                useDemo = waited && (latest == null || latest.Status == MetricStatus.Waiting ||
                                     (latest.Source == CollectSource.Demo &&
                                      (now - latest.Timestamp).TotalSeconds >= Math.Max(inst.IntervalSeconds, 1)));
            }
            if (!useDemo) continue;
            _runtime.Snapshots.Add(DemoData.Generate(inst, now), inst.HistoryCapacity);
            active = true;
        }

        if (active && !_logged)
        {
            _logged = true;
            _log.Warn("Demo", forcedNow
                ? "演示模式已启用（生成数据，不代表真实服务器状态）"
                : "15 秒内没有收到真实数据，已自动回退为演示数据");
        }

        // 保持横幅稳定：只要仍有实例在展示 DEMO 数据，就视为演示模式生效中
        Active = active || _runtime.Instances.Any(i => _runtime.Snapshots.Latest(i.Key)?.Source == CollectSource.Demo);
    }
}
