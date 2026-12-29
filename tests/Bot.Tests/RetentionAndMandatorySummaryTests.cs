using Bot.Core.Config;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Text;
using Xunit;

namespace Bot.Tests;

/// <summary>事件保留类型/归档，以及总结对心情与专属记忆的强制决策。</summary>
public sealed class RetentionAndMandatorySummaryTests
{
    private static bool IsSummaryAttempt(ChatCompletionRequest request) =>
        request.Messages[^1].Content.Contains("【任务】", StringComparison.Ordinal)
        || request.Messages[^1].Content.Contains("格式或必填项不合格", StringComparison.Ordinal);

    [Fact]
    public void Parser_reads_event_kind_and_rejects_unknown_kind()
    {
        var important = SummaryParser.Parse(
            "NEW_EVENT|阿杰|周五|本群|火锅|约好周五一起吃火锅|important");
        Assert.Single(important.Ops);
        Assert.Equal(7, important.Ops[0].Fields.Count);
        Assert.True(EventKinds.TryParse(important.Ops[0].Fields[6], out var kind));
        Assert.Equal(EventKinds.Important, kind);

        // 旧 6 段式仍可解析（未写类型按琐事）；新写法类型不合法则拒绝该行。
        var legacy = SummaryParser.Parse("NEW_EVENT|阿杰|昨天|本群|火锅|随便吃了火锅");
        Assert.Single(legacy.Ops);
        var bad = SummaryParser.Parse("NEW_EVENT|阿杰|昨天|本群|火锅|详情|不存在的类型");
        Assert.Empty(bad.Ops);
        Assert.Equal(1, bad.RejectedLines);
    }

    [Fact]
    public async Task Archive_ignores_last_used_for_trivia_and_protects_important_and_pinned()
    {
        await using var h = new Harness();
        var start = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(8));
        h.Clock.UtcNow = start;
        var trivia = h.Events.Add(new EventDraft("昨天", null, Harness.ChatId, "随手吐槽的琐事",
            new[] { "吐槽" }, Array.Empty<int>(), EventKind: EventKinds.Trivia), "b1", "test");
        var important = h.Events.Add(new EventDraft("今天", null, Harness.ChatId, "答应下个月的约定",
            new[] { "约定" }, Array.Empty<int>(), EventKind: EventKinds.Important), "b2", "test");
        var pinned = h.Events.Add(new EventDraft("今天", null, Harness.ChatId, "置顶的琐事",
            new[] { "置顶" }, Array.Empty<int>(), Pinned: true, EventKind: EventKinds.Trivia), "b3", "test");

        // 第 20 天仍被注入使用：琐事仍应在创建满 31 天后归档，不能被使用时间续命。
        h.Clock.UtcNow = start.AddDays(20);
        h.Events.TouchInjected(new[] { trivia, important, pinned });

        h.Clock.UtcNow = start.AddDays(32);
        var archived = h.Events.ArchiveStale(31);
        Assert.Equal(1, archived);
        Assert.Equal("archived", h.Events.GetById(trivia)!.Status);
        Assert.Equal("active", h.Events.GetById(important)!.Status);
        Assert.Equal("active", h.Events.GetById(pinned)!.Status);

        h.Clock.UtcNow = start.AddDays(32 + 366);
        var purged = h.Events.PurgeArchived(365);
        Assert.Equal(1, purged);
        Assert.Null(h.Events.GetById(trivia));
        Assert.NotNull(h.Events.GetById(important));
        Assert.NotNull(h.Events.GetById(pinned));
    }

    [Fact]
    public async Task Reclassifying_event_revives_archived_and_important_keeps_it_active()
    {
        await using var h = new Harness();
        var start = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(8));
        h.Clock.UtcNow = start;
        var id = h.Events.Add(new EventDraft("昨天", null, Harness.ChatId, "一条琐事",
            new[] { "琐事" }, Array.Empty<int>()), "b1", "test");
        h.Clock.UtcNow = start.AddDays(32);
        Assert.Equal(1, h.Events.ArchiveStale(31));

        Assert.True(h.Events.SetKind(id, EventKinds.Important));
        var revived = h.Events.GetById(id)!;
        Assert.Equal(EventKinds.Important, revived.EventKind);
        Assert.Equal("active", revived.Status);
        Assert.Null(revived.ArchivedAt);

        Assert.True(h.Events.SetKind(id, EventKinds.Trivia));
        Assert.Equal("active", h.Events.GetById(id)!.Status); // 改回琐事不绕过定时任务立即归档
        Assert.Equal(1, h.Events.ArchiveStale(31));
        Assert.Equal("archived", h.Events.GetById(id)!.Status);
    }

    [Fact]
    public async Task Daily_archive_job_catches_up_and_runs_at_most_once_per_day()
    {
        await using var h = new Harness();
        h.Clock.UtcNow = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.FromHours(8));
        var trivia = h.Events.Add(new EventDraft("昨天", null, Harness.ChatId, "会被归档的旧琐事",
            new[] { "旧事" }, Array.Empty<int>()), "b1", "test");
        var important = h.Events.Add(new EventDraft("今天", null, Harness.ChatId, "重要事项保留",
            new[] { "重要" }, Array.Empty<int>(), EventKind: EventKinds.Important), "b2", "test");

        // 10 月 1 日没有 Tick 到，11 月 2 日凌晨扫描时刻之后第一次 Tick 必须补跑。
        h.Clock.UtcNow = new DateTimeOffset(2026, 11, 2, 4, 1, 0, TimeSpan.FromHours(8));
        await h.Runtime.TickAsync();
        Assert.Equal("archived", h.Events.GetById(trivia)!.Status);
        Assert.Equal("active", h.Events.GetById(important)!.Status);
        Assert.Equal("2026-11-02", h.Db.ScalarString("SELECT value FROM schema_meta WHERE key='event_archive_last_day'"));

        // 同一天即使手动恢复，也不会再跑第二次；第二天到期才重新归档。
        h.Events.Revive(new[] { trivia });
        await h.Runtime.TickAsync();
        Assert.Equal("active", h.Events.GetById(trivia)!.Status);
        h.Clock.UtcNow = new DateTimeOffset(2026, 11, 3, 4, 1, 0, TimeSpan.FromHours(8));
        await h.Runtime.TickAsync();
        Assert.Equal("archived", h.Events.GetById(trivia)!.Status);
    }

    [Fact]
    public void Legacy_event_table_is_migrated_with_all_rows_as_trivia()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "event-migrate-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "bot.db");
        try
        {
            using (var db = new Db(path))
            {
                db.Initialize();
                db.Exec("ALTER TABLE event DROP COLUMN event_kind");
                db.Exec(
                    """
                    INSERT INTO event(time_text, time_norm, location, location_label, detail, importance, pinned,
                                      status, content_hash, created_at)
                    VALUES('昨天', NULL, 'c1', '本群', '旧版本留下的事件', 3, 0, 'active', 'legacy-hash', 100)
                    """);
                Assert.False(db.HasColumn("event", "event_kind"));
            }

            using (var migrated = new Db(path))
            {
                migrated.Initialize();
                Assert.True(migrated.HasColumn("event", "event_kind"));
                Assert.Equal("trivia", migrated.ScalarString("SELECT event_kind FROM event WHERE content_hash='legacy-hash'"));
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Self_memory_limit_is_configurable_and_documented_in_instruction()
    {
        var template = SummaryParser.BuildTemplate(true, true, 640);
        Assert.Contains("≤640字", template);
        Assert.Contains("SELF_KEEP", template);
        Assert.Contains("个性", template);
        Assert.Contains("不能覆盖", template);
        Assert.DoesNotContain("≤300字", template);

        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path, """{"mind":{"selfMemoryLimit":9999}}""");
            var settings = SettingsStore.Load(path, out _);
            Assert.Equal(MindSettings.MaxSelfMemoryLimit, settings.Mind.SelfMemoryLimit);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Mind_store_uses_the_current_self_memory_limit()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "testdata", "mind-limit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var start = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.FromHours(8));
        try
        {
            using var db = new Db(Path.Combine(dir, "mind.db"));
            db.Initialize();
            var store = new MindStateStore(db);
            var longText = new string('记', 520);
            var accepted = store.Apply(new MindOps(false, null, null, true, true, longText,
                0, start, "b1", 640));
            Assert.Equal(1, accepted.Applied);
            Assert.Equal(longText, store.Read().SelfMemory);

            var rejected = store.Apply(new MindOps(false, null, null, true, true, new string('记', 400),
                1, start.AddMinutes(1), "b2", 300));
            Assert.Equal(0, rejected.Applied);
            Assert.Contains(rejected.Warnings, w => w.Contains("超过 300 字", StringComparison.Ordinal));
            Assert.Equal(longText, store.Read().SelfMemory);

            var cleared = store.Apply(new MindOps(false, null, null, true, true, string.Empty,
                1, start.AddMinutes(2), "b3", 300));
            Assert.Equal(0, cleared.Applied);
            Assert.Contains(cleared.Warnings, w => w.Contains("不能通过总结清空", StringComparison.Ordinal));
            Assert.Equal(longText, store.Read().SelfMemory);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Mandatory_state_decisions_accept_self_keep_and_report_missing_or_duplicates()
    {
        var keep = SummaryParser.Parse("MOOD|普通|1\nSELF_KEEP");
        Assert.DoesNotContain(keep.Ops, op => op.Kind == SummaryOpKind.SelfMemory);
        Assert.Contains(keep.Ops, op => op.Kind == SummaryOpKind.SelfKeep);
        Assert.Empty(SummaryParser.StateDecisionProblems(keep, true, true));

        var missing = SummaryParser.Parse("SELF_KEEP");
        Assert.Contains(SummaryParser.StateDecisionProblems(missing, true, true),
            p => p.Contains("MOOD", StringComparison.Ordinal));

        var clear = SummaryParser.Parse("MOOD|普通|1\nSELF|");
        Assert.DoesNotContain(clear.Ops, op => op.Kind == SummaryOpKind.SelfMemory);
        Assert.Equal(1, clear.RejectedLines);
        Assert.Contains(SummaryParser.StateDecisionProblems(clear, true, true),
            p => p.Contains("SELF", StringComparison.Ordinal));

        var duplicate = SummaryParser.Parse("MOOD|普通|1\nMOOD|开心|2\nSELF_KEEP\nSELF|另一个");
        var problems = SummaryParser.StateDecisionProblems(duplicate, true, true);
        Assert.Contains(problems, p => p.Contains("MOOD", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("SELF_KEEP", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Summary_retries_missing_state_and_self_keep_preserves_memory()
    {
        await using var h = new Harness();
        h.Mind.Apply(new MindOps(false, null, null, true, true, "原先的自我记忆",
            0, h.Clock.UtcNow, "seed"));
        var first = "NEW_EVENT|群友01|昨天|本群|火锅|约了周末吃火锅|trivia";
        h.Model.Reply = request =>
        {
            if (!IsSummaryAttempt(request))
            {
                return "好。";
            }

            return request.Messages[^1].Content.Contains("格式或必填项不合格", StringComparison.Ordinal)
                ? "MOOD|开心|2\nSELF_KEEP\n" + first
                : first;
        };

        await h.TurnAsync("明天吃火锅吗？");
        var sessionId = h.Runtime.Snapshot().Single().SessionId!;
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        Assert.Contains(h.Model.Requests, r => r.Messages[^1].Content.Contains("缺少必填的 MOOD", StringComparison.Ordinal));
        Assert.Equal("开心", h.Mind.Snapshot(h.Clock.UtcNow).Mood);
        Assert.Equal("原先的自我记忆", h.Mind.Snapshot(h.Clock.UtcNow).SelfMemory);
        Assert.Equal(1, h.Mind.Snapshot(h.Clock.UtcNow).SelfRevision);
        var stored = h.Events.LoadAll().Single();
        Assert.Equal(EventKinds.Trivia, stored.EventKind);

        var inspector = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator);
        var summary = inspector.Get(sessionId)!.Summary!;
        Assert.Equal(1, summary.Attempts);
        Assert.True(summary.ParseOk);
    }

    [Fact]
    public async Task After_retry_failure_memory_is_saved_but_missing_state_is_skipped_with_warning()
    {
        await using var h = new Harness();
        h.Model.Reply = request => IsSummaryAttempt(request)
            ? "NEW_EVENT|群友01|昨天|本群|火锅|约了周末吃火锅|trivia"
            : "好。";

        await h.TurnAsync("明天吃火锅吗？");
        var sessionId = h.Runtime.Snapshot().Single().SessionId!;
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        var stored = h.Events.LoadAll().Single();
        Assert.Equal(EventKinds.Trivia, stored.EventKind);
        var snapshot = h.Mind.Snapshot(h.Clock.UtcNow);
        Assert.Equal("普通", snapshot.Mood);
        Assert.Equal(string.Empty, snapshot.SelfMemory);

        var inspector = new SessionInspector(h.Db, h.Sessions, h.Logs, h.Estimator);
        var summary = inspector.Get(sessionId)!.Summary!;
        Assert.False(summary.ParseOk);
        Assert.Contains(summary.Warnings, w => w.Contains("必填状态", StringComparison.Ordinal));
        Assert.Equal(1, summary.Applied);
    }

    [Fact]
    public async Task Summary_cannot_clear_self_memory_even_if_model_outputs_empty_self()
    {
        await using var h = new Harness();
        h.Mind.Apply(new MindOps(false, null, null, true, true, "这段记忆不能被误删",
            0, h.Clock.UtcNow, "seed"));
        h.Model.Reply = request =>
        {
            if (!IsSummaryAttempt(request))
            {
                return "好。";
            }

            return request.Messages[^1].Content.Contains("格式或必填项不合格", StringComparison.Ordinal)
                ? "MOOD|普通|1\nSELF_KEEP"
                : "MOOD|普通|1\nSELF|";
        };

        await h.TurnAsync("随便聊聊");
        await h.Runtime.ForceRotateAsync(Harness.ChatId);

        Assert.Contains(h.Model.Requests, r => r.Messages[^1].Content.Contains("SELF_KEEP", StringComparison.Ordinal));
        var snapshot = h.Mind.Snapshot(h.Clock.UtcNow);
        Assert.Equal("这段记忆不能被误删", snapshot.SelfMemory);
        Assert.Equal(1, snapshot.SelfRevision);
    }
}
