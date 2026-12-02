using System.Security.Cryptography;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Runtime;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace LMonitor.Collectors;

/// <summary>统一的 SSH 连接/认证构造（key / prompt / dpapi），供采集、Agent 部署与隧道共用。</summary>
public sealed class SshConnectionFactory
{
    private readonly SshSettings _settings;
    private readonly ICredentialProvider _credentials;
    private readonly ILogSink _log;

    public SshConnectionFactory(SshSettings settings, ICredentialProvider credentials, ILogSink log)
    {
        _settings = settings;
        _credentials = credentials;
        _log = log;
    }

    public ConnectionInfo Build(ServerConfig server)
    {
        var user = string.IsNullOrWhiteSpace(server.User) ? "root" : server.User!;
        var port = server.Port is > 0 ? server.Port!.Value : 22;
        var auth = server.Auth ?? new AuthConfig();
        var mode = (auth.Mode ?? "key").ToLowerInvariant();

        AuthenticationMethod method;
        if (mode is "prompt" or "dpapi")
        {
            var password = _credentials.GetPasswordAsync(server, CancellationToken.None).GetAwaiter().GetResult();
            if (string.IsNullOrEmpty(password))
            {
                throw new InvalidOperationException($"服务器 {server.Id} 需要密码，但未取得凭据（auth.mode={mode}）");
            }
            method = new PasswordAuthenticationMethod(user, password);
        }
        else
        {
            var keyPath = PathExpander.Expand(auth.KeyPath);
            if (!File.Exists(keyPath))
            {
                throw new FileNotFoundException($"私钥不存在: {keyPath}");
            }
            PrivateKeyFile key;
            try
            {
                key = new PrivateKeyFile(keyPath);
            }
            catch (SshPassPhraseNullOrEmptyException)
            {
                var passphrase = _credentials.GetKeyPassphraseAsync(server, CancellationToken.None).GetAwaiter().GetResult();
                if (string.IsNullOrEmpty(passphrase))
                    throw new InvalidOperationException($"私钥 {keyPath} 已加密，但未提供 passphrase");
                key = new PrivateKeyFile(keyPath, passphrase);
            }
            method = new PrivateKeyAuthenticationMethod(user, key);
        }

        return new ConnectionInfo(server.Host, port, user, method)
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(2, _settings.ConnectTimeoutSeconds)),
        };
    }

    public SshClient Connect(ServerConfig server)
    {
        var client = new SshClient(Build(server));
        var reported = false;
        client.HostKeyReceived += (_, e) =>
        {
            if (reported) return;
            reported = true;
            var fingerprint = "SHA256:" + Convert.ToBase64String(SHA256.HashData(e.HostKey)).TrimEnd('=');
            _log.Info("Ssh", $"{server.Id} 主机密钥指纹 {fingerprint}（首次连接）");
        };
        client.Connect();
        _log.Info("Ssh", $"{server.Id}: 已建立 SSH 连接 {server.User}@{server.Host}:{server.Port ?? 22}");
        return client;
    }

    public SftpClient CreateSftp(ServerConfig server)
    {
        var sftp = new SftpClient(Build(server));
        sftp.Connect();
        return sftp;
    }
}
