using System.Windows.Threading;

namespace LMonitor.Ui;

/// <summary>单实例：第二次启动通过命名事件激活已有窗口。</summary>
public sealed class ActivationListener : IDisposable
{
    private const string EventName = @"Local\LMonitor.Activate";
    private readonly EventWaitHandle _event;
    private readonly RegisteredWaitHandle _wait;

    public ActivationListener(Dispatcher dispatcher, Action onActivate)
    {
        _event = new EventWaitHandle(false, EventResetMode.AutoReset, EventName, out _);
        _wait = ThreadPool.RegisterWaitForSingleObject(_event,
            (_, _) => dispatcher.BeginInvoke(onActivate),
            null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public static void SignalExisting()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(EventName, out var handle))
            {
                using (handle) handle.Set();
            }
        }
        catch
        {
            // 已有实例未运行时忽略
        }
    }

    public void Dispose()
    {
        try { _wait.Unregister(null); } catch { }
        _event.Dispose();
    }
}
