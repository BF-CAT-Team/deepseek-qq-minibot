using System.Text.Json.Nodes;
using Bot.Core.Config;
using Xunit;

namespace Bot.Tests;

public sealed class ConnectionConfigTests
{
    [Fact]
    public void Legacy_qq_adapter_is_migrated_but_new_selection_wins()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "cfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "settings.json");
        try
        {
            var legacy = new AppSettings();
            legacy.Qq.Adapter = "qq";
            legacy.Connection.Type = string.Empty;
            SettingsStore.Save(file, legacy);

            var loaded = SettingsStore.Load(file, out var error);
            Assert.Null(error);
            Assert.Equal("qq", loaded.Connection.Type);

            loaded.Connection.Type = "snowluma";
            loaded.Qq.Adapter = "qq";
            SettingsStore.Save(file, loaded);
            Assert.Equal("snowluma", SettingsStore.Load(file, out _).Connection.Type);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Cross_source_merge_is_on_by_default()
    {
        Assert.True(new AppSettings().CrossSourceMemory.Enabled);
        Assert.Equal(120, new AppSettings().SnowLuma.MaxEventAgeSeconds);
    }

    [Fact]
    public void SnowLuma_chat_overrides_do_not_read_qq_raw_chat_key()
    {
        var settings = new AppSettings();
        settings.Parameters = new JsonObject();
        settings.Chats["123456"] = new ChatSettings { Paused = true };
        var qq = new ConfigService(settings, "qq");
        var snow = new ConfigService(settings, "snowluma");
        Assert.True(qq.IsPaused("123456"));
        Assert.False(snow.IsPaused("123456"));

        snow.UpdateChat("123456", chat => chat.Paused = true);
        Assert.True(snow.IsPaused("123456"));
        Assert.True(settings.Chats.ContainsKey("snowluma:123456"));
        Assert.True(qq.IsPaused("123456"));
    }
}
