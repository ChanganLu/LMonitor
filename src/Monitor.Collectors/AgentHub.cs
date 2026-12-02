using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LMonitor.Collectors;

/// <summary>
/// 进程内 gRPC Hub（Kestrel + TLS 自签名证书 + 指纹固定）。
/// Agent 可通过直连（若网络允许）或 SSH 反向隧道（127.0.0.1）接入。
/// </summary>
public sealed class AgentHub : IAsyncDisposable
{
    private WebApplication? _app;

    public AgentRegistry Registry { get; } = new();
    public X509Certificate2? Certificate { get; private set; }
    public string Fingerprint { get; private set; } = "";
    public int Port { get; private set; }
    public bool Running => _app != null;

    public string DirectIp { get; private set; } = "127.0.0.1";

    public static string CertificatePath =>
        Path.Combine(ConfigStore.DefaultDirectory, "hub", "hub.pfx");

    public async Task StartAsync(int preferredPort, string? listenAddress, ILogSink log, CancellationToken ct)
    {
        if (_app != null) return;
        Certificate = LoadOrCreateCertificate(out var created);
        Fingerprint = Convert.ToBase64String(SHA256.HashData(Certificate.RawData));
        DirectIp = ResolveLocalIp();
        log.Info("Agent", $"Hub 证书 {(created ? "已生成" : "已加载")}: {CertificatePath}（SHA256 {Fingerprint}）");

        var firstError = "";
        for (var port = Math.Clamp(preferredPort, 1024, 65535); port < Math.Clamp(preferredPort, 1024, 65535) + 20; port++)
        {
            WebApplication? app = null;
            try
            {
                var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
                {
                    ApplicationName = "LMonitor.AgentHub",
                    EnvironmentName = "Production",
                    ContentRootPath = AppContext.BaseDirectory,
                });
                builder.Logging.ClearProviders();
                builder.Services.AddGrpc(options =>
                {
                    options.MaxReceiveMessageSize = 4 * 1024 * 1024;
                });
                builder.Services.AddSingleton(Registry);
                builder.Services.AddSingleton(log);
                var cert = Certificate;
                builder.WebHost.ConfigureKestrel(options =>
                {
                    options.ListenAnyIP(port, listen =>
                    {
                        listen.Protocols = HttpProtocols.Http1AndHttp2;
                        listen.UseHttps(cert);
                    });
                });
                app = builder.Build();
                app.MapGrpcService<AgentHubService>();
                await app.StartAsync(ct).ConfigureAwait(false);
                _app = app;
                Port = port;
                log.Info("Agent", $"Agent Hub 已监听 https://0.0.0.0:{port}（直连地址 https://{DirectIp}:{port}）");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                firstError = ex.Message;
                if (app != null)
                {
                    try { await app.DisposeAsync().ConfigureAwait(false); } catch { }
                }
                log.Warn("Agent", $"Agent Hub 端口 {port} 启动失败: {ex.Message}");
            }
        }
        throw new InvalidOperationException($"无法启动 Agent Hub: {firstError}");
    }

    public string BuildDirectUrl(int port) => $"https://{DirectIp}:{port}";

    private static X509Certificate2 LoadOrCreateCertificate(out bool created)
    {
        created = false;
        try
        {
            if (File.Exists(CertificatePath))
            {
                var existing = new X509Certificate2(CertificatePath);
                if (existing.HasPrivateKey && existing.NotAfter > DateTime.Now.AddDays(30))
                {
                    return existing;
                }
            }
        }
        catch
        {
            // 证书损坏则重新生成
        }

        var dir = Path.GetDirectoryName(CertificatePath)!;
        Directory.CreateDirectory(dir);
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=LMonitor AgentHub", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        san.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(san.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(10));
        var pfx = generated.Export(X509ContentType.Pfx);
        File.WriteAllBytes(CertificatePath, pfx);
        created = true;
        return X509CertificateLoaderCompat.Load(pfx);
    }

    private static string ResolveLocalIp()
    {
        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(address))
                {
                    return address.ToString();
                }
            }
        }
        catch
        {
            // 回退到回环地址
        }
        return "127.0.0.1";
    }

    public async ValueTask DisposeAsync()
    {
        if (_app == null) return;
        try
        {
            using var stopCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _app.StopAsync(stopCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 退出时忽略
        }
        try { await _app.DisposeAsync().ConfigureAwait(false); } catch { }
        _app = null;
        try { Certificate?.Dispose(); } catch { }
        Certificate = null;
    }
}

internal static class X509CertificateLoaderCompat
{
    public static X509Certificate2 Load(byte[] pfx)
    {
        return new X509Certificate2(pfx, (string?)null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.PersistKeySet);
    }
}
