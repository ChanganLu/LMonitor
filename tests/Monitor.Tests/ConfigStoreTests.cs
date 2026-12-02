using LMonitor.Core.Config;
using Xunit;

namespace LMonitor.Tests;

public class ConfigStoreTests
{
    [Fact]
    public async Task Watcher_Fires_On_Save_And_External_Write()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lmonitor-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");
        File.WriteAllText(path, "{\"app\":{\"historyPoints\":300}}");
        try
        {
            using var store = new ConfigStore(path);
            var kinds = new List<ConfigFileKind>();
            var tcs = new TaskCompletionSource<ConfigFileKind>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.FilesChanged += kind =>
            {
                lock (kinds) kinds.Add(kind);
                tcs.TrySetResult(kind);
            };

            store.Save(DefaultConfigFactory.CreateConfig());
            var first = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((first & ConfigFileKind.Config) != 0, $"first={first}; all={string.Join(",", kinds)}");

            var tcs2 = new TaskCompletionSource<ConfigFileKind>(TaskCreationOptions.RunContinuationsAsynchronously);
            store.FilesChanged += kind => tcs2.TrySetResult(kind);
            File.WriteAllText(path, "{\"app\":{\"historyPoints\":120}}");
            var second = await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True((second & ConfigFileKind.Config) != 0);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AtomicWrite_Replaces_File()
    {
        var dir = Path.Combine(Path.GetTempPath(), "lmonitor-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "floating-ball.json");
        try
        {
            ConfigStore.AtomicWrite(path, "{}");
            ConfigStore.AtomicWrite(path, "{\"enabled\":false}");
            Assert.Contains("false", File.ReadAllText(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
