using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Text;
using Xunit;

namespace Bot.Tests;

/// <summary>立场模块、全局心情、成长记忆开关与提示词/总结预览。</summary>
public sealed class MindAndStanceTests
{
    private static bool IsSummary(ChatCompletionRequest request) =>
        request.Messages[^1].Content.Contains("【任务】", StringComparison.Ordinal);

    private static PromptAssembler Assembler() => new(new TokenEstimator());

    [Fact]
    public void Stance_presets_are_independent_and_can_be_disabled()
    {
        var cfg = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced, null, null));
        var persona = new PersonaSettings();
        var prefix = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);

        Assert.Contains("【立场】", prefix.Text);
        Assert.Contains("你有自己的判断", prefix.Text);
        Assert.DoesNotContain("保持友善，但友善不等于没有立场", prefix.Text);

        persona.StanceMode = StancePresets.Gentle;
        var gentle = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        Assert.Contains("保持友善，但友善不等于没有立场", gentle.Text);
        Assert.DoesNotContain("你有自己的判断", gentle.Text);

        persona.StanceMode = StancePresets.Direct;
        var direct = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        Assert.Contains("观点要明确，判断要独立", direct.Text);
        Assert.DoesNotContain("保持友善", direct.Text);

        persona.StanceMode = StancePresets.Custom;
        persona.StanceCustom = "只按自己确认过的事实说话。";
        var custom = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        Assert.Contains("只按自己确认过的事实说话。", custom.Text);
        Assert.DoesNotContain("观点要明确", custom.Text);

        persona.StanceEnabled = false;
        var disabled = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);
        Assert.DoesNotContain("【立场】", disabled.Text);
        Assert.DoesNotContain("只按自己确认过的事实说话", disabled.Text);
    }

    [Fact]
    public void Custom_rules_do_not_remove_the_stance_module()
    {
        var cfg = new EffectiveConfig(ConfigResolver.Resolve(Presets.Balanced, null, null));
        var persona = new PersonaSettings
        {
            Rules = "【规则】\n1. 自定义规则。",
            StanceMode = StancePresets.Direct,
        };
        var prefix = Assembler().BuildPrefix("c1", cfg, persona, ChatKind.Group,
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), null);

        Assert.Contains("1. 自定义规则。", prefix.Text);
        Assert.Contains("【立场】", prefix.Text);
        Assert.Contains("观点要明确，判断要独立", prefix.Text);
    }

    [Fact]
    public void Summary_template_lists_only_enabled_modules_and_never_old_self_memory()
    {
        var allOff = SummaryParser.BuildTemplate(false, false);
        Assert.Equal(SummaryParser.Template, allOff);
        Assert.DoesNotContain("MOOD|", allOff);
        Assert.DoesNotContain("GROW", allOff);
        Assert.DoesNotContain("SELF", allOff);

        var moodOnly = SummaryParser.BuildTemplate(true, false);
        Assert.Contains("MOOD|", moodOnly);
        Assert.DoesNotContain("GROW", moodOnly);
        Assert.DoesNotContain("SELF", moodOnly);

        var growthOnly = SummaryParser.BuildTemplate(false, true);
        Assert.DoesNotContain("MOOD|", growthOnly);
        Assert.Contains("GROW|", growthOnly);
        Assert.Contains("GROW_NEW|", growthOnly);
        Assert.DoesNotContain("SELF|", growthOnly);
        Assert.Contains("（可选）", growthOnly);

        var both = SummaryParser.BuildTemplate(true, true);
        Assert.Contains("MOOD|", both);
        Assert.Contains("GROW_NEW|", both);
        Assert.DoesNotContain("专属记忆", both);

        Assert.Equal(SummaryParser.Template,
            SummaryParser.BuildInstruction(false, new MindSnapshot("普通", 0, null), false, null));
    }

    [Fact]
    public void Mind_store_decays_mood_and_persists()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "mind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "mind.db");
        var start = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        try
        {
            using (var db = new Db(path))
            {
                db.Initialize();
                var store = new MindStateStore(db);
                var result = store.Apply(new MindOps(true, "烦躁", 3, start, "b1"));

                Assert.Equal(1, result.Applied);
                Assert.Empty(result.Warnings);

                var after3 = store.Snapshot(start.AddHours(3));
                Assert.Equal("烦躁", after3.Mood);
                Assert.Equal(1.5, after3.MoodStrength, 3);

                var after6 = store.Snapshot(start.AddHours(6));
                Assert.Equal("烦躁", after6.Mood);
                Assert.Equal(0.75, after6.MoodStrength, 3);

                var after9 = store.Snapshot(start.AddHours(9));
                Assert.Equal("普通", after9.Mood);
                Assert.Equal(0, after9.MoodStrength, 3);
            }

            using (var reopened = new Db(path))
            {
                var again = new MindStateStore(reopened);
                var snapshot = again.Snapshot(start.AddHours(1));
                Assert.Equal("烦躁", snapshot.Mood);
                Assert.False(reopened.HasColumn("mind_state", "self_memory"));
                Assert.False(reopened.HasColumn("mind_state", "self_updated_at"));
                Assert.False(reopened.HasColumn("mind_state", "self_revision"));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Mood_only_accepts_newer_observations()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "mind-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var start = new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
        try
        {
            using var db = new Db(Path.Combine(dir, "mind.db"));
            db.Initialize();
            var store = new MindStateStore(db);
            var first = store.Apply(new MindOps(true, "开心", 2, start, "b1"));
            Assert.Equal(1, first.Applied);

            var older = store.Apply(new MindOps(true, "疲惫", 3, start.AddMinutes(-1), "b2"));
            Assert.Equal(0, older.Applied);
            Assert.Equal("开心", store.Snapshot(start).Mood);

            var newer = store.Apply(new MindOps(true, "疲惫", 3, start.AddMinutes(1), "b3"));
            Assert.Equal(1, newer.Applied);
            Assert.Equal("疲惫", store.Snapshot(start.AddMinutes(1)).Mood);

            store.ClearMood(start.AddMinutes(2));
            var replay = store.Apply(new MindOps(true, "开心", 3, start.AddMinutes(1), "b4"));
            Assert.Equal(0, replay.Applied);
            Assert.Equal("普通", store.Snapshot(start.AddMinutes(2)).Mood);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Summary_updates_shared_mood_and_a_new_session_sees_it()
    {
        await using var h = new Harness();
        h.Model.Reply = request => IsSummary(request)
            ? "MOOD|开心|3"
            : "嗯，听着不错。";

        await h.TurnAsync("今天吃什么？");
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        var snapshot = h.Mind.Snapshot(h.Clock.UtcNow);
        Assert.Equal("开心", snapshot.Mood);
        Assert.Equal(3, snapshot.MoodStrength, 3);

        await h.TurnAsync("还在吗？");
        var request = h.Model.Requests.Last(r => !IsSummary(r)
                                                 && r.Messages[^1].Content.Contains("还在吗？", StringComparison.Ordinal));
        var system = request.Messages[0].Content;
        Assert.Contains("心情：开心（强）", system);
        Assert.Contains("【立场】", system);
        Assert.DoesNotContain("【专属记忆】", system);
    }

    [Fact]
    public async Task Global_mood_is_shared_but_active_sessions_keep_their_frozen_snapshot()
    {
        await using var h = new Harness();
        h.Model.Reply = request => IsSummary(request)
            ? "MOOD|兴奋|3"
            : "好。";

        await h.SendAsync("B 群先开场", chatId: "group-b");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        var bFirst = h.Logs.Recent("group-b", 20).First(r => r.Kind == "chat");

        await h.SendAsync("A 群开场", chatId: "group-a");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        await h.Runtime.ForceRotateAsync("group-a");

        Assert.Equal("兴奋", h.Mind.Snapshot(h.Clock.UtcNow).Mood);

        await h.SendAsync("B 群继续说", chatId: "group-b");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        var bSecondLog = h.Logs.Recent("group-b", 20).First(r => r.Kind == "chat");
        Assert.Equal(bFirst.PrefixHash, bSecondLog.PrefixHash);
        var bActive = h.Model.Requests.Last(r => !IsSummary(r)
                                                      && r.Messages[^1].Content.Contains("B 群继续说", StringComparison.Ordinal));
        Assert.DoesNotContain("心情：兴奋", bActive.Messages[0].Content);

        await h.Runtime.ForceRotateAsync("group-b");
        await h.SendAsync("B 群新会话", chatId: "group-b");
        h.Clock.Advance(5);
        await h.Runtime.TickAsync();
        var bNew = h.Model.Requests.Last(r => !IsSummary(r)
                                                 && r.Messages[^1].Content.Contains("B 群新会话", StringComparison.Ordinal));
        Assert.Contains("心情：兴奋（强）", bNew.Messages[0].Content);
    }

    [Fact]
    public async Task Disabled_modules_stay_out_of_prompts_summary_and_state()
    {
        await using var h = new Harness(tweakSettings: settings =>
        {
            settings.Mind.MoodEnabled = false;
            settings.Growth.Enabled = false;
            settings.Persona.StanceEnabled = false;
        });
        h.Model.Reply = request => IsSummary(request)
            ? "MOOD|开心|3"
            : "在。";

        await h.TurnAsync("在吗？");
        var chatSystem = h.Model.Requests.Last(r => !IsSummary(r)).Messages[0].Content;
        Assert.DoesNotContain("【立场】", chatSystem);
        Assert.DoesNotContain("【此刻】", chatSystem);
        Assert.DoesNotContain("【成长】", chatSystem);
        Assert.DoesNotContain("【专属记忆】", chatSystem);

        await h.Runtime.ForceRotateAsync(Harness.ChatId);
        var summary = h.Model.Requests.Last(IsSummary);
        Assert.Equal(SummaryParser.Template, summary.Messages[^1].Content);
        Assert.DoesNotContain("MOOD|", summary.Messages[^1].Content);
        Assert.DoesNotContain("GROW", summary.Messages[^1].Content);

        var snapshot = h.Mind.Snapshot(h.Clock.UtcNow);
        Assert.Equal("普通", snapshot.Mood);
    }

    [Fact]
    public async Task Disabling_modules_mid_session_rebuilds_summary_without_them()
    {
        await using var h = new Harness();
        h.Model.Reply = request => IsSummary(request)
            ? "MOOD|开心|3"
            : "在。";

        await h.TurnAsync("在吗？");
        h.Configure(settings =>
        {
            settings.Mind.MoodEnabled = false;
            settings.Growth.Enabled = false;
            settings.Persona.StanceEnabled = false;
        });
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        var summary = h.Model.Requests.Last(IsSummary);
        Assert.DoesNotContain("【立场】", summary.Messages[0].Content);
        Assert.DoesNotContain("【此刻】", summary.Messages[0].Content);
        Assert.DoesNotContain("【成长】", summary.Messages[0].Content);
        Assert.Equal(SummaryParser.Template, summary.Messages[^1].Content);
        Assert.Equal("普通", h.Mind.Snapshot(h.Clock.UtcNow).Mood);
    }

    [Fact]
    public async Task Failed_summary_does_not_change_mood()
    {
        await using var h = new Harness();
        h.Mind.Apply(new MindOps(true, "低落", 2, h.Clock.UtcNow, "seed"));

        await h.TurnAsync("在吗？");
        h.Model.FailWith = "E_NETWORK";
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        var snapshot = h.Mind.Snapshot(h.Clock.UtcNow);
        Assert.Equal("低落", snapshot.Mood);
    }

    [Fact]
    public void Prompt_framework_hides_disabled_modules()
    {
        var settings = new AppSettings { Preset = Presets.Balanced };
        settings.Mind.MoodEnabled = false;
        settings.Growth.Enabled = false;
        settings.Persona.StanceEnabled = false;
        var config = new ConfigService(settings);
        var estimator = new TokenEstimator();
        var framework = new PromptFrameworkService(config, new PromptAssembler(estimator), estimator).Build();

        Assert.DoesNotContain("【立场】", framework.ColdStart[0].Content);
        Assert.DoesNotContain("【此刻】", framework.ColdStart[0].Content);
        Assert.DoesNotContain("【成长】", framework.ColdStart[0].Content);
        Assert.DoesNotContain("【专属记忆】", framework.ColdStart[0].Content);
        Assert.Equal(SummaryParser.Template, framework.Summary[^1].Content);
    }

    [Fact]
    public async Task Summary_prompt_preview_uses_current_state_and_flags()
    {
        await using var h = new Harness();
        h.Mind.Apply(new MindOps(true, "开心", 3, h.Clock.UtcNow, "preview-seed"));
        var estimator = new TokenEstimator();
        var service = new PromptFrameworkService(h.Config, new PromptAssembler(estimator), estimator, h.Mind, h.Growth);
        var now = h.Clock.UtcNow.AddMinutes(1);

        var preview = service.BuildSummaryPrompt(now);
        Assert.Equal(
            SummaryParser.BuildInstruction(true, h.Mind.Snapshot(now), true,
                GrowthPrompt.RenderSummaryState(Array.Empty<GrowthTraitRow>(), string.Empty)),
            preview.Instruction);
        Assert.Contains("当前心情：开心（强）", preview.Instruction);
        Assert.Contains("当前成长列表（唯一权威版本", preview.Instruction);
        Assert.Contains("MOOD|", preview.Instruction);
        Assert.Contains("GROW_NEW|", preview.Instruction);
        Assert.DoesNotContain("SELF|", preview.Instruction);
        Assert.DoesNotContain("专属记忆", preview.Instruction);
        Assert.True(preview.GrowthEnabled);

        h.Configure(settings =>
        {
            settings.Mind.MoodEnabled = false;
            settings.Growth.Enabled = false;
        });
        var off = service.BuildSummaryPrompt(now);
        Assert.Equal(SummaryParser.Template, off.Instruction);
        Assert.DoesNotContain("MOOD|", off.Instruction);
        Assert.DoesNotContain("GROW", off.Instruction);
        Assert.False(off.GrowthEnabled);
    }

    [Fact]
    public void New_settings_default_modules_to_enabled_and_unknown_stance_falls_back()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path, """{"persona":{"rules":""}}""");
            var settings = SettingsStore.Load(path, out var error);
            Assert.Null(error);
            Assert.True(settings.Mind.MoodEnabled);
            Assert.True(settings.Growth.Enabled);
            Assert.True(settings.Persona.StanceEnabled);
            Assert.Equal(StancePresets.Balanced, settings.Persona.StanceMode);

            File.WriteAllText(path, """{"persona":{"stanceMode":"unknown"}}""");
            var unknown = SettingsStore.Load(path, out _);
            Assert.Equal(StancePresets.Balanced, unknown.Persona.StanceMode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Legacy_self_memory_settings_are_removed_when_loading()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path,
                """{"mind":{"moodEnabled":false,"selfMemoryEnabled":true,"selfMemoryLimit":500},"growth":{"enabled":false,"direction":" 多笑一点 "}}""");
            var settings = SettingsStore.Load(path, out var error);
            Assert.Null(error);
            Assert.False(settings.Mind.MoodEnabled);
            Assert.False(settings.Growth.Enabled);
            Assert.Equal("多笑一点", settings.Growth.Direction);

            var saved = File.ReadAllText(path);
            Assert.DoesNotContain("selfMemoryEnabled", saved);
            Assert.DoesNotContain("selfMemoryLimit", saved);
            Assert.Contains("\"moodEnabled\": false", saved);
            Assert.Contains("\"growth\"", saved);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Growth_tuning_settings_are_loaded_normalized_and_saved()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "settings-growth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path,
                """
                {"growth":{"enabled":true,"direction":" 更活泼 ","emergingSessions":3,"stableSessions":5,
                "maxActiveTraits":20,"maxStableTraits":5,"maxStableChars":500,"stableDecayDays":60,
                "activeDecayDays":40,"maxObservationsPerSummary":3,"maxTextChars":50,"maxQuoteChars":30}}
                """);
            var loaded = SettingsStore.Load(path, out var error);
            Assert.Null(error);
            Assert.Equal("更活泼", loaded.Growth.Direction);
            Assert.Equal(3, loaded.Growth.EmergingSessions);
            Assert.Equal(5, loaded.Growth.StableSessions);
            Assert.Equal(20, loaded.Growth.MaxActiveTraits);
            Assert.Equal(5, loaded.Growth.MaxStableTraits);
            Assert.Equal(500, loaded.Growth.MaxStableChars);
            Assert.Equal(60, loaded.Growth.StableDecayDays);
            Assert.Equal(40, loaded.Growth.ActiveDecayDays);
            Assert.Equal(3, loaded.Growth.MaxObservationsPerSummary);
            Assert.Equal(50, loaded.Growth.MaxTextChars);
            Assert.Equal(30, loaded.Growth.MaxQuoteChars);

            File.WriteAllText(path,
                """{"growth":{"emergingSessions":10,"stableSessions":5,"maxActiveTraits":2,"maxStableTraits":9,"maxStableChars":10,"maxTextChars":80,"maxQuoteChars":999,"stableDecayDays":0}}""");
            var clamped = SettingsStore.Load(path, out _);
            Assert.Equal(10, clamped.Growth.EmergingSessions);
            Assert.Equal(11, clamped.Growth.StableSessions);
            Assert.Equal(2, clamped.Growth.MaxActiveTraits);
            Assert.Equal(2, clamped.Growth.MaxStableTraits);
            Assert.Equal(80, clamped.Growth.MaxTextChars);
            Assert.Equal(80, clamped.Growth.MaxStableChars);
            Assert.Equal(60, clamped.Growth.MaxQuoteChars);
            Assert.Equal(1, clamped.Growth.StableDecayDays);
            Assert.Null(clamped.Growth.Validate());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
