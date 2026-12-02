using System.Reflection;
using LMonitor.Core.Config;

namespace LMonitor.Collectors;

/// <summary>定位 linux-x64 的 monitor-agent 二进制：服务器/应用配置 → 侧车目录 → 内嵌资源。</summary>
public static class AgentBinaryLocator
{
    public const string EmbeddedResourceName = "LMonitor.agent.linux-x64";

    public static string CachedAgentPath =>
        Path.Combine(ConfigStore.DefaultDirectory, "agents", "linux-x64", "monitor-agent");

    public static string? Resolve(string? serverOverride, string? appOverride)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(serverOverride)) candidates.Add(PathExpander.Expand(serverOverride));
        if (!string.IsNullOrWhiteSpace(appOverride)) candidates.Add(PathExpander.Expand(appOverride));
        var env = Environment.GetEnvironmentVariable("LMONITOR_AGENT_BINARY");
        if (!string.IsNullOrWhiteSpace(env)) candidates.Add(PathExpander.Expand(env));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "agents", "linux-x64", "monitor-agent"));

        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate) && new FileInfo(candidate).Length > 1024) return Path.GetFullPath(candidate);
            }
            catch
            {
                // 忽略不可访问的路径
            }
        }

        var extracted = TryExtractEmbedded();
        if (extracted != null) return extracted;
        try
        {
            if (File.Exists(CachedAgentPath) && new FileInfo(CachedAgentPath).Length > 1024) return CachedAgentPath;
        }
        catch
        {
            // 忽略
        }
        return null;
    }

    private static readonly object ExtractLock = new();

    private static string? TryExtractEmbedded()
    {
        try
        {
            lock (ExtractLock)
            {
                var assembly = Assembly.GetEntryAssembly();
                if (assembly == null) return null;
                using var stream = assembly.GetManifestResourceStream(EmbeddedResourceName);
                if (stream == null) return null;

                // 多个服务器并发部署时只解压一次；缓存尺寸与内嵌版本一致即复用
                if (File.Exists(CachedAgentPath) && new FileInfo(CachedAgentPath).Length == stream.Length)
                {
                    return CachedAgentPath;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(CachedAgentPath)!);
                var temp = CachedAgentPath + ".tmp";
                using (var file = File.Create(temp))
                {
                    stream.CopyTo(file);
                }
                var length = new FileInfo(temp).Length;
                if (length < 1024)
                {
                    try { File.Delete(temp); } catch { }
                    return null;
                }
                File.Move(temp, CachedAgentPath, overwrite: true);
                return CachedAgentPath;
            }
        }
        catch
        {
            return null;
        }
    }

    public static string? ResolveForServer(ServerConfig server, AppSettings? app) =>
        Resolve(server.Agent?.BinaryPath, app?.AgentBinaryPath);
}
