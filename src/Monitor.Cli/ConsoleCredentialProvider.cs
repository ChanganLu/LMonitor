using System.IO;
using System.Security.Cryptography;
using System.Text;
using LMonitor.Core.Config;
using LMonitor.Core.Runtime;

namespace LMonitor.Cli;

/// <summary>
/// CLI 凭据来源：
///  - prompt：交互式询问一次，只在内存中保存；
///  - dpapi：从 %LOCALAPPDATA%\LMonitor\credentials\&lt;serverId&gt;.bin 读取（DPAPI CurrentUser 加密）。
/// 禁止明文密码写入配置文件。
/// </summary>
public sealed class ConsoleCredentialProvider : ICredentialProvider
{
    private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);

    public async Task<string?> GetPasswordAsync(ServerConfig server, CancellationToken ct)
    {
        if (server.Auth?.Mode == "dpapi")
        {
            var stored = DpapiCredentialStore.TryRead(server.Id);
            if (stored != null) return stored;
            Console.Error.WriteLine($"[credential] 服务器 {server.Id}: 未找到 DPAPI 凭据，改为询问密码");
        }

        if (_cache.TryGetValue(server.Id, out var cached)) return cached;

        var password = ReadSecret($"服务器 {server.Id} ({server.User}@{server.Host}) 密码: ");
        if (password == null)
        {
            Console.Error.WriteLine($"[credential] 无法读取密码（stdin 已重定向），服务器 {server.Id} 将连接失败");
            return null;
        }
        _cache[server.Id] = password;
        return password;
    }

    public Task<string?> GetKeyPassphraseAsync(ServerConfig server, CancellationToken ct)
    {
        if (!_cache.TryGetValue("key:" + server.Id, out var passphrase))
        {
            passphrase = ReadSecret($"私钥 passphrase ({server.Id}): ") ?? "";
            _cache["key:" + server.Id] = passphrase;
        }
        return Task.FromResult<string?>(passphrase);
    }

    private static string? ReadSecret(string prompt)
    {
        if (!Environment.UserInteractive || Console.IsInputRedirected)
        {
            var line = Console.In.ReadLine();
            return line;
        }
        Console.Error.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                break;
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0) sb.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
        return sb.ToString();
    }

    /// <summary>用 DPAPI 保存密码（CLI --set-password）。</summary>
    public static bool Save(string serverId, string password)
    {
        try
        {
            var dir = Path.Combine(ConfigStore.DefaultDirectory, "credentials");
            Directory.CreateDirectory(dir);
            var bytes = Encoding.UTF8.GetBytes(password);
            var encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Path.Combine(dir, serverId + ".bin"), encrypted);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[credential] 保存失败: {ex.Message}");
            return false;
        }
    }
}

public static class DpapiCredentialStore
{
    public static string? TryRead(string serverId)
    {
        try
        {
            var path = Path.Combine(ConfigStore.DefaultDirectory, "credentials", serverId + ".bin");
            if (!File.Exists(path)) return null;
            var encrypted = File.ReadAllBytes(path);
            var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }
}
