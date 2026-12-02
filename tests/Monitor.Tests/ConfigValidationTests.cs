using LMonitor.Core.Config;
using LMonitor.Core.Metrics;
using LMonitor.Core.Runtime;
using Xunit;

namespace LMonitor.Tests;

public class ConfigValidationTests
{
    private static ConfigLoadResult Load(string json) => ConfigValidator.ValidateAndExpand(ConfigLoader.Parse(json));

    private static string Server(string metrics, string agent = "\"agent\": { \"enabled\": true },") => $$"""
    {
      "servers": [
        { "id": "s1", "host": "10.0.0.5", "user": "monitor", "enabled": true,
          "auth": { "mode": "key", "keyPath": "~/.ssh/id_ed25519" },
          {{agent}}
          "metrics": [ {{metrics}} ] }
      ]
    }
    """;

    [Fact]
    public void IntervalBelow10_WithAgentDisabled_IsForcedEnabled_AndWarned()
    {
        var result = Load(Server("""{ "type": "gpu", "interval": 2, "gpuIndices": [0] }""", "\"agent\": { \"enabled\": false },"));
        var server = result.Config.Servers.Single();
        Assert.True(server.Agent!.Enabled);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.AgentForcedByInterval && d.Level == DiagnosticLevel.Warning);
        Assert.Single(result.Instances);
    }

    [Fact]
    public void IntervalBelow10_WithoutAgentBlock_AddsAgentAndWarns()
    {
        var result = Load(Server("""{ "type": "cpu", "interval": 2 }""", ""));
        var server = result.Config.Servers.Single();
        Assert.NotNull(server.Agent);
        Assert.True(server.Agent!.Enabled);
        Assert.Equal("~/.monitor-agent", server.Agent.Path);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.AgentForcedByInterval);
    }

    [Fact]
    public void IntervalAtLeast10_DoesNotForceAgent()
    {
        var result = Load(Server("""{ "type": "cpu", "interval": 10 }""", "\"agent\": { \"enabled\": false },"));
        Assert.False(result.Config.Servers.Single().Agent!.Enabled);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCode.AgentForcedByInterval);
    }

    [Fact]
    public void LocalHighFrequency_DoesNotForceAgent()
    {
        var result = Load("""{ "local": { "enabled": true, "metrics": [ { "type": "cpu", "interval": 2 } ] } }""");
        Assert.Single(result.Instances);
        Assert.True(result.Instances[0].IsLocal);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == DiagnosticCode.AgentForcedByInterval);
    }

    [Fact]
    public void SinglePath_IsWrappedAndWarned()
    {
        var result = Load(Server("""{ "type": "disk", "interval": 60, "path": "/data" }"""));
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.SingleValuePathWrapped);
        var inst = Assert.Single(result.Instances);
        Assert.Equal("/data", inst.Selector);
    }

    [Fact]
    public void SingleGpuIndex_IsWrappedAndWarned()
    {
        var result = Load(Server("""{ "type": "gpu", "interval": 2, "gpuIndex": 3 }"""));
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.SingleValueGpuIndexWrapped);
        var inst = Assert.Single(result.Instances);
        Assert.Equal("3", inst.Selector);
    }

    [Fact]
    public void DiskPaths_ExpandToInstances_PerPath()
    {
        var result = Load(Server("""{ "type": "disk", "interval": 60, "paths": ["/", "/data"] }"""));
        Assert.Equal(2, result.Instances.Count);
        Assert.Equal(new[] { "/", "/data" }, result.Instances.Select(i => i.Selector));
    }

    [Fact]
    public void GpuIndices_AreDisplayFilter_ButSeededForCollection()
    {
        var result = Load(Server("""{ "type": "gpu", "interval": 2, "gpuIndices": [0, 2] }"""));
        Assert.Equal(2, result.Instances.Count);
        Assert.All(result.Instances, i => Assert.Equal(MetricType.Gpu, i.Type));

        var noIndices = Load(Server("""{ "type": "gpu", "interval": 2 }"""));
        var inst = Assert.Single(noIndices.Instances);
        Assert.Equal("0", inst.Selector);
        Assert.Empty(inst.GpuIndices); // 空 = 显示全部
    }

    [Fact]
    public void ServerDisabled_Cascades()
    {
        var result = Load("""
        {
          "servers": [
            { "id": "s1", "host": "10.0.0.5", "user": "monitor", "enabled": false,
              "auth": { "mode": "key", "keyPath": "x" },
              "metrics": [ { "type": "cpu", "interval": 10 } ] }
          ]
        }
        """);
        Assert.Empty(result.Instances);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.ServerDisabled);
    }

    [Fact]
    public void MetricDisabled_ProducesNoInstance()
    {
        var result = Load(Server("""{ "type": "cpu", "enabled": false, "interval": 10 }"""));
        Assert.Empty(result.Instances);
    }

    [Fact]
    public void UnknownMetricType_IsError_AndSkipped()
    {
        var result = Load(Server("""{ "type": "bogus", "interval": 10 }"""));
        Assert.Empty(result.Instances);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.UnknownMetricType && d.Level == DiagnosticLevel.Error);
    }

    [Fact]
    public void DefaultDisplayModes_AreInferred()
    {
        var result = Load("""
        {
          "local": { "enabled": true, "metrics": [
            { "type": "cpu" }, { "type": "mem" }, { "type": "disk", "paths": ["C:\\"] }, { "type": "gpu" }
          ] }
        }
        """);
        Assert.Equal(DisplayMode.Line, result.Instances.Single(i => i.Type == MetricType.Cpu).DisplayMode);
        Assert.Equal(DisplayMode.Line, result.Instances.Single(i => i.Type == MetricType.Mem).DisplayMode);
        Assert.Equal(DisplayMode.Ring, result.Instances.Single(i => i.Type == MetricType.Disk).DisplayMode);
        Assert.Equal(DisplayMode.Line, result.Instances.Single(i => i.Type == MetricType.Gpu).DisplayMode);
    }

    [Fact]
    public void HiddenDisplayMode_StillProducesInstance()
    {
        var result = Load(Server("""{ "type": "cpu", "interval": 10, "displayMode": "hidden" }"""));
        var inst = Assert.Single(result.Instances);
        Assert.Equal(DisplayMode.Hidden, inst.DisplayMode);
        Assert.Equal(ConfigDefaults.CompactHistoryPoints, inst.HistoryCapacity); // 历史缓冲不得为 0
    }

    [Fact]
    public void DuplicateServerIds_AreErrors()
    {
        var result = Load("""
        {
          "servers": [
            { "id": "dup", "host": "a", "user": "u", "auth": { "mode": "prompt" }, "metrics": [ { "type": "cpu", "interval": 10 } ] },
            { "id": "dup", "host": "b", "user": "u", "auth": { "mode": "prompt" }, "metrics": [ { "type": "cpu", "interval": 10 } ] }
          ]
        }
        """);
        Assert.Single(result.Diagnostics, d => d.Code == DiagnosticCode.DuplicateServerId);
        Assert.Single(result.Instances);
    }

    [Fact]
    public void ServerIdLocal_IsRejected()
    {
        var result = Load("""
        { "servers": [ { "id": "local", "host": "a", "user": "u", "auth": { "mode": "prompt" }, "metrics": [ { "type": "cpu", "interval": 10 } ] } ] }
        """);
        Assert.Empty(result.Instances);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.InvalidServerId);
    }

    [Fact]
    public void Thresholds_SwapWhenWarnAboveCritical()
    {
        var result = Load(Server("""{ "type": "cpu", "interval": 10, "warn": 95, "critical": 80 }"""));
        var inst = Assert.Single(result.Instances);
        Assert.Equal(80, inst.Warn);
        Assert.Equal(95, inst.Critical);
    }

    [Fact]
    public void DefaultConfig_SeedsWithoutErrors_AndForcesAgentForHighFrequency()
    {
        var cfg = DefaultConfigFactory.CreateConfig();
        var result = ConfigValidator.ValidateAndExpand(cfg);
        Assert.Null(result.LoadError);
        Assert.DoesNotContain(result.Diagnostics, d => d.Level == DiagnosticLevel.Error);
        Assert.NotEmpty(result.Instances);
        Assert.All(result.Config.Servers.Where(s => s.Enabled), s => Assert.True(s.Agent?.Enabled));
    }

    [Fact]
    public void InstanceKeys_AreUnique()
    {
        var result = ConfigValidator.ValidateAndExpand(DefaultConfigFactory.CreateConfig());
        var keys = result.Instances.Select(i => i.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Theory]
    [InlineData("gpu:0", "gpu", "0")]
    [InlineData("cpu", "cpu", "")]
    [InlineData("disk:/data", "disk", "/data")]
    [InlineData("clab|gpu|1", "gpu", "1")]
    public void InstanceKey_ParsesShorthands(string text, string type, string selector)
    {
        Assert.True(InstanceKey.TryParse(text, out var key));
        Assert.Equal(type, key.TypeName);
        Assert.Equal(selector, key.Selector);
    }

    [Fact]
    public void MeasureAndBar_AreParsed()
    {
        var gpu = Load(Server("""{ "type": "gpu", "interval": 10, "displayMode": "bar", "measure": "temperature", "gpuIndices": [0] }"""));
        var gpuInst = Assert.Single(gpu.Instances);
        Assert.Equal(DisplayMode.Bar, gpuInst.DisplayMode);
        Assert.Equal("temperature", gpuInst.Measure);

        var disk = Load(Server("""{ "type": "disk", "interval": 60, "displayMode": "bar", "measure": "free", "paths": ["/"] }"""));
        var diskInst = Assert.Single(disk.Instances);
        Assert.Equal(DisplayMode.Bar, diskInst.DisplayMode);
        Assert.Equal("free", diskInst.Measure);
    }

    [Fact]
    public void InvalidMeasure_FallsBackWithWarning()
    {
        var result = Load(Server("""{ "type": "gpu", "interval": 10, "measure": "bogus", "gpuIndices": [0] }"""));
        Assert.Equal("utilization", Assert.Single(result.Instances).Measure);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.InvalidDisplayMode);
    }

    [Fact]
    public void GpuTrackGroups_AreParsedOntoInstances()
    {
        var result = Load(Server("""
            { "type": "gpu", "interval": 10, "gpuIndices": [0, 1, 2, 3, 4, 5, 6, 7],
              "trackGroups": "[0, 1, 2, 3], [4, 5, 6, 7]" }
            """));
        Assert.Equal(8, result.Instances.Count);
        Assert.All(result.Instances, instance =>
        {
            Assert.Equal(2, instance.TrackGroups.Count);
            Assert.Equal(new[] { 0, 1, 2, 3 }, instance.TrackGroups[0].Indices);
            Assert.Equal(new[] { 4, 5, 6, 7 }, instance.TrackGroups[1].Indices);
        });
    }

    [Fact]
    public void InvalidGpuTrackGroups_AreIgnoredWithWarning()
    {
        var result = Load(Server("""{ "type": "gpu", "interval": 10, "gpuIndices": [0], "trackGroups": "[0, x]" }"""));
        Assert.Empty(Assert.Single(result.Instances).TrackGroups);
        Assert.Contains(result.Diagnostics, d => d.Code == DiagnosticCode.InvalidTrackGroups);
    }
}
