using System.Text.Json;
using LMonitor.Core.Config;
using LMonitor.Core.Localization;
using Xunit;

namespace LMonitor.Tests;

public class LocalizationTests
{
    [Fact]
    public void English_TranslatesChromeAndFormattedStatus()
    {
        try
        {
            LanguageManager.SetLanguage(LanguageManager.English);
            Assert.Equal("Pause monitoring", LanguageManager.T("暂停监控"));
            Assert.Equal("OK 3 · Errors 1 · Blocked 0 · Unsupported 0",
                LanguageManager.F("正常 {0} · 错误 {1} · 阻塞 {2} · 不支持 {3}", 3, 1, 0, 0));
            Assert.Equal("Updated 12s ago", LanguageManager.F("更新于 {0} 前", "12s"));
            Assert.Equal("Errors 8: DriverMismatch: Failed to initialize NVML",
                LanguageManager.F("错误 {0}: {1}", 8, "DriverMismatch: Failed to initialize NVML"));
        }
        finally
        {
            LanguageManager.SetLanguage(LanguageManager.Chinese);
        }
    }

    [Fact]
    public void SwitchingBackToChinese_RestoresStaticLabels()
    {
        try
        {
            LanguageManager.SetLanguage(LanguageManager.English);
            Assert.Equal("Configuration", LanguageManager.TranslateToCurrent("配置编辑"));
            LanguageManager.SetLanguage(LanguageManager.Chinese);
            Assert.Equal("配置编辑", LanguageManager.TranslateToCurrent("Configuration"));
            Assert.Equal("本地", LanguageManager.TranslateToCurrent("Local"));
            Assert.Equal("本机", LanguageManager.TranslateToCurrent("Local machine"));
        }
        finally
        {
            LanguageManager.SetLanguage(LanguageManager.Chinese);
        }
    }

    [Fact]
    public void AppLanguage_DefaultsToChinese_AndRoundTrips()
    {
        var config = new MonitorConfig { App = new AppSettings() };
        Assert.Equal("zh", config.App.Language);

        config.App.Language = "en";
        var json = JsonSerializer.Serialize(config, ConfigJson.Options);
        Assert.Contains("\"language\": \"en\"", json);

        var loaded = JsonSerializer.Deserialize<MonitorConfig>(json, ConfigJson.Options);
        Assert.Equal("en", loaded!.App!.Language);
    }
}
