using LMonitor.Collectors;
using LMonitor.Core.Config;
using LMonitor.Core.Metrics;
using LMonitor.Parsers;
using Xunit;

namespace LMonitor.Tests;

public class ParserTests
{
    private static MetricInstance Inst(MetricType type, string selector = "", string? vendor = null, params string[] paths) => new()
    {
        Key = new InstanceKey("s1", type, selector),
        IsLocal = false,
        IntervalSeconds = 10,
        DisplayMode = DisplayMode.Line,
        HistoryCapacity = 300,
        Vendor = vendor ?? "nvidia",
        Paths = paths,
        ServerLabel = "s1",
    };

    private static ParseRequest Req(MetricInstance inst, string output) =>
        new(inst, "cmd", output, 0, null, CollectSource.Ssh, DateTimeOffset.Now);

    [Fact]
    public void Cpu_TwoProcStatLines_ComputesDelta()
    {
        var inst = Inst(MetricType.Cpu);
        var output = "cpu  100 0 100 800 0 0 0 0 0 0\ncpu  150 0 120 830 0 0 0 0 0 0";
        var snaps = ParserRegistry.Parse(Req(inst, output));
        var snap = Assert.Single(snaps);
        Assert.Equal(MetricStatus.Ok, snap.Status);
        // busy delta = 50+20 = 70, idle delta = 30, total = 100
        Assert.Equal(70, snap.Percent);
    }

    [Fact]
    public void Cpu_TopText_IsSupported()
    {
        var inst = Inst(MetricType.Cpu);
        var output = "%Cpu(s):  5.0 us,  3.0 sy,  0.0 ni, 90.0 id,  2.0 wa,  0.0 hi,  0.0 si,  0.0 st";
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal(MetricStatus.Ok, snap.Status);
        Assert.Equal(10, snap.Percent!.Value, 3);
        Assert.Contains("text", snap.Detail);
    }

    [Fact]
    public void Cpu_UnknownOutput_IsUnsupported_NotError()
    {
        var inst = Inst(MetricType.Cpu);
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, "hello world")));
        Assert.Equal(MetricStatus.Unsupported, snap.Status);
    }

    [Fact]
    public void Mem_FreeM_IsParsed()
    {
        var inst = Inst(MetricType.Mem);
        var output = "               total        used        free      shared  buff/cache   available\nMem:            3910         509        2223           5        1437        3401\nSwap:              0           0           0";
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal(MetricStatus.Ok, snap.Status);
        Assert.Equal(509.0 / 3910 * 100, snap.Percent!.Value, 1);
        Assert.Equal(3910L * 1024 * 1024, snap.Total);
    }

    [Fact]
    public void Mem_MemInfo_IsParsed()
    {
        var inst = Inst(MetricType.Mem);
        var output = "MemTotal:       16384000 kB\nMemFree:         2000000 kB\nMemAvailable:    8000000 kB\nBuffers:          100000 kB";
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal((16384000.0 - 8000000) / 16384000 * 100, snap.Percent!.Value, 1);
    }

    [Fact]
    public void Disk_DfB1M_MapsPaths_ByLongestMount()
    {
        var inst = Inst(MetricType.Disk, "/", paths: new[] { "/", "/mnt/data" });
        var output = "Filesystem     1M-blocks     Used Available Use% Mounted on\n" +
                     "/dev/sda1          78422    38922     39502  50% /\n" +
                     "/dev/sdb1         180625    37033    143592  21% /mnt/data";
        var snaps = ParserRegistry.Parse(Req(inst, output));
        Assert.Equal(2, snaps.Count);
        var data = snaps.Single(s => s.Key.Selector == "/mnt/data");
        Assert.Equal(MetricStatus.Ok, data.Status);
        Assert.Equal(20.5, data.Percent!.Value, 1);
        Assert.Equal(180625L * 1024 * 1024, data.Total);
    }

    [Fact]
    public void Disk_MissingPath_IsErrorWithClearMessage()
    {
        var inst = Inst(MetricType.Disk, "/other", paths: new[] { "/other" });
        var output = "Filesystem     1M-blocks     Used Available Use% Mounted on\n/dev/sdb1 180625 37033 143592 21% /mnt/data";
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal(MetricStatus.Error, snap.Status);
        Assert.Contains("找不到路径", snap.Error);
    }

    [Fact]
    public void Gpu_NvidiaCsv_ParsesAllCards_AndHonoursDisplayFilterOnlyAtUiLayer()
    {
        var inst = Inst(MetricType.Gpu, "0", "nvidia");
        var output = "0, NVIDIA GeForce RTX 3090, 100, 23534, 24576, 61, 345.08\n" +
                     "1, NVIDIA GeForce RTX 3090, 0, 12, 24576, 27, [N/A]";
        var snaps = ParserRegistry.Parse(Req(inst, output));
        Assert.Equal(2, snaps.Count);
        Assert.Equal(new[] { "0", "1" }, snaps.Select(s => s.Key.Selector));
        Assert.Equal(100, snaps[0].Percent);
        Assert.Equal(0, snaps[1].Percent);
        Assert.Contains("MiB", snaps[0].Detail);
    }

    [Fact]
    public void Gpu_RocmJson_Parses()
    {
        var inst = Inst(MetricType.Gpu, "0", "amd");
        var output = """
        {
          "card0": {
            "GPU use (%)": "37",
            "VRAM Total Memory (B)": "8589934592",
            "VRAM Total Used Memory (B)": "2147483648",
            "Temperature (Sensor edge) (C)": "45.0",
            "Average Graphics Package Power (W)": "72.0"
          }
        }
        """;
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal(MetricStatus.Ok, snap.Status);
        Assert.Equal(37, snap.Percent);
        Assert.Equal(8589934592, snap.Total);
    }

    [Fact]
    public void Gpu_DeviceUnavailable_IsErrorWithType()
    {
        var inst = Inst(MetricType.Gpu, "0", "nvidia");
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, "No devices were found")));
        Assert.Equal(MetricStatus.Error, snap.Status);
        Assert.Contains("DeviceUnavailable", snap.Error);
    }

    [Fact]
    public void Gpu_NvmlDriverMismatch_IsSpecificError()
    {
        var inst = Inst(MetricType.Gpu, "0", "nvidia");
        var output = "Failed to initialize NVML: Driver/library version mismatch\nNVML library version: 595.112";
        var snap = Assert.Single(ParserRegistry.Parse(Req(inst, output)));
        Assert.Equal(MetricStatus.Error, snap.Status);
        Assert.Contains("DriverMismatch", snap.Error);
        Assert.Contains("595.112", snap.Error);
    }

    [Fact]
    public void NonZeroExit_IsError()
    {
        var inst = Inst(MetricType.Disk, "/", paths: new[] { "/" });
        var req = new ParseRequest(inst, "df -B1M /", "", 1, "df: /: No such file or directory", CollectSource.Ssh, DateTimeOffset.Now);
        var snap = Assert.Single(ParserRegistry.Parse(req));
        Assert.Equal(MetricStatus.Error, snap.Status);
        Assert.Contains("No such file", snap.Error);
    }

    [Fact]
    public void SshBatch_BuildsOneScript_AndSplitsSections()
    {
        var cpu = Inst(MetricType.Cpu);
        var disk = Inst(MetricType.Disk, "/", paths: new[] { "/", "/mnt/data" });
        var batch = SshBatch.Build(new[] { cpu, disk }, "test");
        Assert.Equal(2, batch.Sections.Count);
        Assert.Contains("__SEP_test_0__", batch.Script);
        Assert.Contains("df -B1M", batch.Script);
        // 模拟远端输出
        var raw = "\n__SEP_test_0__\ncpu  1 2 3 4 5 6 7 8\ncpu  2 2 3 8 5 6 7 8\n__RC_test_0__=0\n" +
                  "\n__SEP_test_1__\nFilesystem 1M-blocks Used Available Use% Mounted on\n/dev/sda1 100 40 60 40% /\n__RC_test_1__=0\n";
        var sections = batch.Split(raw);
        Assert.Equal(2, sections.Count);
        Assert.Equal(0, sections[0].ExitCode);
        Assert.Contains("cpu  1 2 3 4", sections[0].Output);
        Assert.Contains("/dev/sda1", sections[1].Output);
    }
}
