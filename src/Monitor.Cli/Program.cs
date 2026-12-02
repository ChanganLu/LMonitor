using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Logging;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using LMonitor.Ui;

namespace LMonitor.Cli;

public sealed record CliArgs(
    bool Once,
    string? Host,
    bool Local,
    string? Metrics,
    string? ConfigPath,
    bool Ui,
    bool Ball,
    bool Demo,
    string? TestConnect,
    bool List,
    string Format,
    bool Verbose,
    string? SetPassword,
    string? AgentDeploy,
    string? AgentUninstall);

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var root = BuildRootCommand();
            return root.Parse(args).Invoke();
        }
        catch (Exception ex)
        {
            try
            {
                Console.Error.WriteLine("Monitor: 未处理异常: " + ex);
            }
            catch
            {
                // 无控制台时忽略
            }
            return 1;
        }
    }

    private static RootCommand BuildRootCommand()
    {
        var once = new Option<bool>("--once") { Description = "单次采集并输出结果（JSON 便于脚本消费）" };
        var host = new Option<string?>("--host") { Description = "服务器 id（config.json 中的 servers[].id）" };
        var local = new Option<bool>("--local") { Description = "只采集本地计算机" };
        var metrics = new Option<string?>("--metrics") { Description = "指标列表，如 cpu,mem,gpu:0,disk:/data 或 serverId|type|selector" };
        var config = new Option<string?>("--config") { Description = "config.json 路径（默认 %LOCALAPPDATA%\\LMonitor\\config.json）" };
        var ui = new Option<bool>("--ui") { Description = "启动主窗口" };
        var ball = new Option<bool>("--ball") { Description = "只启动悬浮球" };
        var demo = new Option<bool>("--demo") { Description = "演示模式（生成数据，不连接真实服务器）" };
        var testConnect = new Option<string?>("--test-connect") { Description = "对指定服务器执行一次轻量 SSH 测试（echo ok + nvidia-smi -L）" };
        var list = new Option<bool>("--list") { Description = "列出配置展开后的指标实例" };
        var format = new Option<string>("--format") { Description = "输出格式：json（默认）或 table", DefaultValueFactory = _ => "json" };
        var verbose = new Option<bool>("--verbose") { Description = "输出详细日志到 stderr" };
        var setPassword = new Option<string?>("--set-password") { Description = "用 DPAPI 保存指定服务器的密码（auth.mode=dpapi 时使用）" };
        var agentDeploy = new Option<string?>("--agent-deploy") { Description = "部署 Agent 到指定服务器" };
        var agentUninstall = new Option<string?>("--agent-uninstall") { Description = "卸载指定服务器上的 Agent" };

        var root = new RootCommand("LMonitor — Windows 多服务器资源监控（SSH 批量采集 + Agent 高频推送）");
        root.Add(once);
        root.Add(host);
        root.Add(local);
        root.Add(metrics);
        root.Add(config);
        root.Add(ui);
        root.Add(ball);
        root.Add(demo);
        root.Add(testConnect);
        root.Add(list);
        root.Add(format);
        root.Add(verbose);
        root.Add(setPassword);
        root.Add(agentDeploy);
        root.Add(agentUninstall);

        root.SetAction(parse => Execute(new CliArgs(
            Once: parse.GetValue(once),
            Host: parse.GetValue(host),
            Local: parse.GetValue(local),
            Metrics: parse.GetValue(metrics),
            ConfigPath: parse.GetValue(config),
            Ui: parse.GetValue(ui),
            Ball: parse.GetValue(ball),
            Demo: parse.GetValue(demo),
            TestConnect: parse.GetValue(testConnect),
            List: parse.GetValue(list),
            Format: (parse.GetValue(format) ?? "json").ToLowerInvariant(),
            Verbose: parse.GetValue(verbose),
            SetPassword: parse.GetValue(setPassword),
            AgentDeploy: parse.GetValue(agentDeploy),
            AgentUninstall: parse.GetValue(agentUninstall))));
        return root;
    }

    private static int Execute(CliArgs args)
    {
        var noAction = !args.Once && !args.List && args.TestConnect == null && args.SetPassword == null
                       && args.AgentDeploy == null && args.AgentUninstall == null;
        var uiMode = args.Ui || args.Ball || noAction;
        if (uiMode)
        {
            return RunUi(args);
        }

        ConsoleSupport.AttachToParent();
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
        }
        catch
        {
            // 重定向或非控制台环境下忽略
        }
        return RunCliAsync(args).GetAwaiter().GetResult();
    }

    private static int RunUi(CliArgs args)
    {
        var options = new UiHostOptions
        {
            ConfigPath = args.ConfigPath,
            BallOnly = args.Ball && !args.Ui,
            DemoMode = args.Demo,
            Verbose = args.Verbose,
        };
        return UiHost.Run(options);
    }

    private static async Task<int> RunCliAsync(CliArgs args)
    {
        var log = new LogHub();
        if (args.Verbose)
        {
            log.EntryAdded += entry =>
            {
                if (entry.Level >= LogLevel.Debug) Console.Error.WriteLine(entry.Format());
            };
        }
        var credentials = new ConsoleCredentialProvider();
        var agentMode = args.AgentDeploy != null || args.AgentUninstall != null;

        if (args.SetPassword != null)
        {
            var password = PromptPassword($"服务器 {args.SetPassword} 的密码: ");
            if (string.IsNullOrEmpty(password))
            {
                Console.Error.WriteLine("未输入密码");
                return 1;
            }
            if (!ConsoleCredentialProvider.Save(args.SetPassword, password)) return 1;
            Console.WriteLine($"已用 DPAPI(CurrentUser) 加密保存 {args.SetPassword} 的密码；请把该服务器的 auth.mode 设为 dpapi。");
            return 0;
        }

        await using var runtime = new AppRuntime(new AppRuntimeOptions
        {
            ConfigPath = args.ConfigPath,
            Log = log,
            Credentials = credentials,
            SeedDefaultConfig = false,
            EnableAgent = agentMode,
            AutoDeployAgents = false,
            StartScheduler = false,
        });

        var loaded = runtime.Load(startScheduler: false);
        if (loaded.LoadError != null)
        {
            Console.Error.WriteLine($"加载配置失败: {loaded.LoadError}");
            return 1;
        }

        if (args.List)
        {
            return ListInstances(runtime, args);
        }

        if (args.TestConnect != null)
        {
            return await TestConnectAsync(runtime, args.TestConnect).ConfigureAwait(false);
        }

        if (args.AgentDeploy != null || args.AgentUninstall != null)
        {
            return await AgentActionAsync(runtime, args).ConfigureAwait(false);
        }

        var selection = SelectionResolver.Resolve(runtime.Instances, args.Host, args.Local, args.Metrics);
        foreach (var error in selection.Errors) Console.Error.WriteLine("选择指标失败: " + error);
        if (selection.Instances.Count == 0)
        {
            Console.Error.WriteLine("没有可采集的指标实例");
            return 1;
        }

        List<MetricSnapshot> items;
        if (args.Demo)
        {
            items = selection.Instances.Select(i => DemoData.Generate(i, DateTimeOffset.Now)).ToList();
        }
        else
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var snapshots = await runtime.CollectOnceAsync(selection.Instances, cts.Token).ConfigureAwait(false);
            items = new List<MetricSnapshot>();
            foreach (var inst in selection.Instances)
            {
                var snap = snapshots.FirstOrDefault(s => s.Key == inst.Key);
                items.Add(snap ?? MetricSnapshot.Failed(inst.Key, "未返回数据", CollectSource.None));
            }
        }

        if (args.Format == "table")
        {
            PrintTable(items);
        }
        else
        {
            PrintJson(items, runtime.Store.ConfigPath);
        }

        // 验收约定：Parser 不认识的格式在 CLI 中输出 SKIPPED，而不是 ERR
        foreach (var item in items.Where(i => i.Status == MetricStatus.Unsupported))
        {
            Console.Error.WriteLine($"SKIPPED: unsupported command for metric '{item.Key}' ({item.Error})");
        }

        return items.Any(i => i.Status == MetricStatus.Ok) ? 0 : 2;
    }

    private static async Task<int> AgentActionAsync(AppRuntime runtime, CliArgs args)
    {
        if (args.AgentDeploy != null)
        {
            Console.Error.WriteLine($"正在部署 Agent 到 {args.AgentDeploy} …");
            var status = await runtime.DeployAgentAsync(args.AgentDeploy, CancellationToken.None).ConfigureAwait(false);
            PrintAgentStatus(status);
            return status.State == AgentState.Active ? 0 : 1;
        }

        Console.Error.WriteLine($"正在卸载 {args.AgentUninstall} 上的 Agent …");
        var uninstall = await runtime.UninstallAgentAsync(args.AgentUninstall!, CancellationToken.None).ConfigureAwait(false);
        PrintAgentStatus(uninstall);
        return uninstall.State == AgentState.DeployFailed ? 1 : 0;
    }

    private static void PrintAgentStatus(AgentStatus status)
    {
        var payload = new
        {
            serverId = status.ServerId,
            state = status.State.ToString().ToLowerInvariant(),
            detail = status.Detail,
            endpoint = status.Endpoint,
            binaryPath = status.BinaryPath,
            remotePath = status.RemotePath,
            lastHeartbeat = status.LastHeartbeat?.ToString("o", CultureInfo.InvariantCulture),
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, ConfigJson.Options));
    }

    private static int ListInstances(AppRuntime runtime, CliArgs args)
    {
        var instances = SelectionResolver.Resolve(runtime.Instances, args.Host, args.Local, args.Metrics);
        foreach (var error in instances.Errors) Console.Error.WriteLine(error);
        Console.WriteLine($"{"KEY",-40} {"TYPE",-5} {"INTERVAL",8} {"MODE",7} {"AGENT",5}  NAME");
        foreach (var inst in instances.Instances.OrderBy(i => i.ServerId).ThenBy(i => i.Type).ThenBy(i => i.Selector))
        {
            Console.WriteLine($"{inst.Key.ToString(),-40} {inst.Type.ToConfigName(),-5} {inst.IntervalSeconds.ToString("0.##", CultureInfo.InvariantCulture) + "s",8} {inst.DisplayMode.ToString().ToLowerInvariant(),7} {(inst.RequiresAgent ? "yes" : "-"),5}  {inst.DisplayName}");
        }
        return 0;
    }

    private static async Task<int> TestConnectAsync(AppRuntime runtime, string serverId)
    {
        var server = runtime.Config?.Config.Servers.FirstOrDefault(s => s.Id.Equals(serverId, StringComparison.OrdinalIgnoreCase));
        if (server == null)
        {
            Console.Error.WriteLine($"服务器 '{serverId}' 不存在");
            return 1;
        }
        Console.Error.WriteLine($"正在测试 {server.Id} ({server.User}@{server.Host}:{server.Port ?? 22}) …");
        var result = await runtime.ProbeAsync(server, CancellationToken.None).ConfigureAwait(false);
        if (result.Ok)
        {
            Console.WriteLine(result.Output);
            Console.Error.WriteLine($"连接成功，耗时 {result.Duration.TotalMilliseconds:0} ms");
            return 0;
        }
        Console.Error.WriteLine($"连接失败: {result.Error}");
        return 1;
    }

    private static string? PromptPassword(string prompt)
    {
        if (Console.IsInputRedirected || !Environment.UserInteractive)
        {
            return Console.In.ReadLine();
        }
        Console.Error.Write(prompt);
        var sb = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.Error.WriteLine();
                return sb.ToString();
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (sb.Length > 0) sb.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
        }
    }

    private static void PrintJson(IReadOnlyList<MetricSnapshot> items, string configPath)
    {
        var payload = new
        {
            generatedAt = DateTimeOffset.Now.ToString("o", CultureInfo.InvariantCulture),
            configPath,
            items = items.Select(s => new
            {
                key = s.Key.ToString(),
                serverId = s.Key.ServerId,
                type = s.Key.TypeName,
                selector = s.Key.Selector,
                status = SelectionResolver.StatusText(s.Status),
                value = s.Percent,
                unit = "%",
                used = s.Used,
                total = s.Total,
                detail = s.Detail,
                source = s.Source.ToString().ToLowerInvariant(),
                error = s.Error,
                timestamp = s.Timestamp.ToString("o", CultureInfo.InvariantCulture),
            }).ToList(),
        };
        Console.WriteLine(JsonSerializer.Serialize(payload, ConfigJson.Options));
    }

    private static void PrintTable(IReadOnlyList<MetricSnapshot> items)
    {
        Console.WriteLine($"{"KEY",-40} {"STATUS",-12} {"VALUE",8} {"SOURCE",6}  DETAIL");
        foreach (var s in items)
        {
            var detail = s.Error ?? s.Detail ?? "";
            if (detail.Length > 90) detail = detail[..90] + "…";
            var status = s.Status == MetricStatus.Unsupported ? "SKIPPED" : SelectionResolver.StatusText(s.Status);
            Console.WriteLine($"{s.Key.ToString(),-40} {status,-12} {SelectionResolver.ValueText(s),8} {s.Source.ToDisplayTag(),6}  {detail}");
        }
    }
}
