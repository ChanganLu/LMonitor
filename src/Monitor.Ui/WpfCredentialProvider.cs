using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using LMonitor.Core.Config;
using LMonitor.Core.Localization;
using LMonitor.Core.Runtime;

namespace LMonitor.Ui;

/// <summary>
/// UI 凭据来源：
///  - prompt：启动时弹一次 PasswordBox，只保存在内存；
///  - dpapi：从 %LOCALAPPDATA%\LMonitor\credentials\&lt;serverId&gt;.bin 读取（DPAPI CurrentUser）。
/// 配置文件中不出现明文密码。
/// </summary>
public sealed class WpfCredentialProvider : ICredentialProvider
{
    private readonly Dictionary<string, string> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public Task<string?> GetPasswordAsync(ServerConfig server, CancellationToken ct)
    {
        if (server.Auth?.Mode == "dpapi")
        {
            var stored = TryReadDpapi(server.Id);
            if (stored != null) return Task.FromResult<string?>(stored);
        }

        lock (_gate)
        {
            if (_cache.TryGetValue(server.Id, out var cached)) return Task.FromResult<string?>(cached);
        }

        string? password = null;
        var app = Application.Current;
        if (app == null) return Task.FromResult<string?>(null);
        app.Dispatcher.Invoke(() =>
        {
            var dialog = new Views.PasswordDialog(LanguageManager.F("服务器 {0}\n{1}@{2}:{3}",
                server.Id, server.User, server.Host, server.Port ?? 22))
            {
                Owner = app.MainWindow,
            };
            password = dialog.ShowDialog() == true ? dialog.Password : null;
        });

        if (password == null) return Task.FromResult<string?>(null);
        lock (_gate) _cache[server.Id] = password;
        return Task.FromResult<string?>(password);
    }

    public Task<string?> GetKeyPassphraseAsync(ServerConfig server, CancellationToken ct)
    {
        string? passphrase = null;
        var app = Application.Current;
        if (app == null) return Task.FromResult<string?>(null);
        app.Dispatcher.Invoke(() =>
        {
            var dialog = new Views.PasswordDialog(LanguageManager.F("私钥 passphrase（{0}）", server.Id)) { Owner = app.MainWindow };
            passphrase = dialog.ShowDialog() == true ? dialog.Password : "";
        });
        return Task.FromResult(passphrase);
    }

    public static string? TryReadDpapi(string serverId)
    {
        try
        {
            var path = Path.Combine(ConfigStore.DefaultDirectory, "credentials", serverId + ".bin");
            if (!File.Exists(path)) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return null;
        }
    }

    public static bool SaveDpapi(string serverId, string password)
    {
        try
        {
            var dir = Path.Combine(ConfigStore.DefaultDirectory, "credentials");
            Directory.CreateDirectory(dir);
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(password), null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(Path.Combine(dir, serverId + ".bin"), data);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
