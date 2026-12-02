using System.IO;
using System.Runtime.InteropServices;

namespace LMonitor.Cli;

/// <summary>
/// WinExe 程序不会自动附着父控制台。CLI 模式尝试 AttachConsole(ATTACH_PARENT_PROCESS)，
/// 但绝不重新打开 stdout/stderr：重定向（管道/文件）时继承的句柄必须保留，
/// 否则脚本消费 --once 输出会失败。
/// </summary>
public static class ConsoleSupport
{
    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    private static bool _attached;

    public static void AttachToParent()
    {
        if (_attached) return;
        _attached = true;
        try
        {
            if (!Console.IsOutputRedirected) AttachConsole(AttachParentProcess);
        }
        catch
        {
            // 没有父控制台时忽略
        }
    }
}
