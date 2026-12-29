using System.Text.Json.Nodes;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Text;
using Bot.QQ;
using Xunit;

namespace Bot.Tests;

public sealed class UnifiedMemoryTests
{
    private sealed class Fixture : IAsyncDisposable
    {
        public Fixture()
        {
            Dir = Path.Combine(AppContext.BaseDirectory, "testdata", "merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            LocalPath = Path.Combine(Dir, "local.db");
            OtherPath = Path.Combine(Dir, "other.db");

            Db = new Db(LocalPath);
            Db.Initialize();
            var settings = new AppSettings { Preset = Presets.Balanced, Parameters = JsonNode.Parse(Harness.DefaultParameters)!.AsObject() };
            settings.Llm.ApiKey = "test-key";
            Config = new ConfigService(settings, "snowluma");
            Op = new MemoryOpLog(Db);
            Identity = new IdentityService(Db, Config, Clock, Op);
            Events = new EventStore(Db, Clock, Op);
            Retrieval = new RetrievalService(Events, new BigramTokenizer());
            Sessions = new SessionManager(Db, Clock);
            Wal = new WalStore(Db);
            Logs = new RequestLogStore(Db);
            Estimator = new TokenEstimator();
            Adapter = new MockChatAdapter();
            Model = new FakeChatModel();

            using (var other = new Db(OtherPath))
            {
                other.Initialize();
                var otherIdentity = new IdentityService(other, Config, Clock, new MemoryOpLog(other));
                var otherEvents = new EventStore(other, Clock, new MemoryOpLog(other));
                var jay = otherIdentity.EnsurePerson(OtherUser, null, "阿杰");
                otherIdentity.TryApplyName(jay.PersonId, "阿杰", "manual");
                other.ExecuteForTest(
                    "UPDATE person SET personality='最近常加班', evaluation='靠谱', memory_text='在准备考试', msg_count=4, importance=4 WHERE name='阿杰'");
                OtherPersonId = jay.PersonId;
                otherEvents.Add(new EventDraft("昨天", 200, OtherChat, "阿杰在准备考试", new[] { "阿杰", "考试" }, new[] { jay.PersonId }), "b1", "test");
                other.ExecuteForTest("UPDATE person SET msg_count=4 WHERE person_id=" + jay.PersonId);
            }

            OtherDb = new Db(OtherPath, readOnly: true);
            View = new UnifiedMemoryView(Db, Identity, Events, Retrieval, Config, Clock, OtherDb, true);
            Applier = new SummaryApplier(Db, Identity, Events, Op, Clock);
            Stickers = new StickerStore(Db, Path.Combine(Dir, "stickers"));
            Runtime = new ChatRuntime(Db, Clock, Config, Identity, Events, Retrieval, new PromptAssembler(Estimator),
                Sessions, Logs, Wal, Applier, Estimator, Adapter, new ModelProvider(factory: _ => Model),
                stickers: Stickers, memoryView: View);
        }

        public string Dir { get; }
        public string LocalPath { get; }
        public string OtherPath { get; }
        public Db Db { get; }
        public Db OtherDb { get; }
        public FakeClock Clock { get; } = new();
        public ConfigService Config { get; }
        public MemoryOpLog Op { get; }
        public IdentityService Identity { get; }
        public EventStore Events { get; }
        public RetrievalService Retrieval { get; }
        public SessionManager Sessions { get; }
        public WalStore Wal { get; }
        public RequestLogStore Logs { get; }
        public TokenEstimator Estimator { get; }
        public MockChatAdapter Adapter { get; }
        public FakeChatModel Model { get; }
        public UnifiedMemoryView View { get; }
        public SummaryApplier Applier { get; }
        public StickerStore Stickers { get; }
        public ChatRuntime Runtime { get; }
        public int OtherPersonId { get; }
        public const string LocalChat = "111";
        public const string OtherChat = "222";
        public const string LocalUser = "1001";
        public const string OtherUser = "2001";

        public PersonRow SeedLocalJay()
        {
            var jay = Identity.EnsurePerson(LocalUser, LocalUser, "阿杰");
            Identity.TryApplyName(jay.PersonId, "阿杰", "manual");
            Db.Exec("UPDATE person SET personality='细心', evaluation='熟人', memory_text='喜欢周五约火锅', msg_count=3, importance=2 WHERE person_id=@id", ("@id", jay.PersonId));
            return Identity.GetPerson(jay.PersonId)!;
        }

        public async ValueTask DisposeAsync()
        {
            await Runtime.DisposeAsync();
            await Adapter.DisposeAsync();
            View.Dispose();
            Db.Dispose();
            try { Directory.Delete(Dir, true); } catch { }
        }
    }

    [Fact]
    public void Same_name_is_merged_without_source_label_and_differences_are_kept()
    {
        using var scope = new SyncFixture();
        var local = scope.SeedLocal();
        var page = scope.View.MergedPersons();
        var jay = Assert.Single(page);

        Assert.Equal(local.PersonId, jay.Person.PersonId);
        Assert.Equal("细心；最近常加班", jay.Person.Personality);
        Assert.Equal("熟人；靠谱", jay.Person.Evaluation);
        Assert.Equal("喜欢周五约火锅；在准备考试", jay.Person.MemoryText);
        Assert.Equal(7, jay.Person.MsgCount);
        Assert.Equal(4, jay.Person.Importance);
        Assert.DoesNotContain("官方", jay.Person.MemoryText);
        Assert.DoesNotContain("SnowLuma", jay.Person.MemoryText);
    }

    [Fact]
    public void Cross_source_events_join_by_person_but_unrelated_and_unnamed_do_not()
    {
        using var scope = new SyncFixture();
        var local = scope.SeedLocal();
        scope.LocalEvents.Add(new EventDraft("今天", 300, Fixture.LocalChat, "阿杰约大家吃火锅", new[] { "火锅" }, new[] { local.PersonId }), "b", "test");
        var merged = scope.View.MergedEvents();
        Assert.Contains(merged, e => e.Event.Detail == "阿杰约大家吃火锅");
        Assert.Contains(merged, e => e.Event.Detail == "阿杰在准备考试");
        Assert.DoesNotContain(merged, e => e.Event.Detail == "另一群无关事件");
        Assert.All(merged.Where(e => e.Event.Detail == "阿杰在准备考试"), e =>
            Assert.DoesNotContain("SnowLuma", e.Event.Detail));

        // UI 不再暴露两套自增 ID；否则同名合并后 E001/P001 会撞号。
        var apiShape = merged.Select(e => (e.Event.TimeText, e.Event.Detail)).ToArray();
        Assert.Equal(apiShape.Length, apiShape.Distinct().Count());
    }

    [Fact]
    public async Task Runtime_reads_merged_profile_and_events_but_summary_prefix_stays_current_only()
    {
        await using var scope = new Fixture();
        var local = scope.SeedLocalJay();
        scope.Events.Add(new EventDraft("今天", 300, Fixture.LocalChat, "阿杰约大家吃火锅", new[] { "火锅" }, new[] { local.PersonId }), "b", "test");

        await scope.Runtime.EnqueueAsync(new IncomingMessage
        {
            ChatId = Fixture.LocalChat, Kind = ChatKind.Group, OpenId = Fixture.LocalUser,
            UnionOpenId = Fixture.LocalUser, Content = "在吗", MentionsBot = true,
            MessageId = "m1", Timestamp = scope.Clock.UtcNow,
        });
        scope.Clock.Advance(5);
        await scope.Runtime.TickAsync();

        var chatPrefix = scope.Model.Requests.Single().Messages[0].Content;
        Assert.Contains("最近常加班", chatPrefix);
        Assert.Contains("在准备考试", chatPrefix);
        Assert.Contains("阿杰在准备考试", chatPrefix);
        Assert.DoesNotContain("官方 QQ", chatPrefix);
        Assert.DoesNotContain("SnowLuma", chatPrefix);

        // 另一库正常聊天不写入任何东西。
        Assert.Equal(1, scope.OtherDb.ScalarLong("SELECT COUNT(*) FROM event"));
        Assert.Equal(0, scope.OtherDb.ScalarLong("SELECT COUNT(*) FROM session"));

        scope.Model.Reply = _ => "NONE";
        await scope.Runtime.ForceRotateAsync(Fixture.LocalChat);
        var summaryRequest = scope.Model.Requests.Last();
        var summaryPrefix = summaryRequest.Messages[0].Content;
        Assert.Contains("细心", summaryPrefix);
        Assert.Contains("喜欢周五约火锅", summaryPrefix);
        Assert.DoesNotContain("最近常加班", summaryPrefix);
        Assert.DoesNotContain("在准备考试", summaryPrefix);
        Assert.DoesNotContain("阿杰在准备考试", summaryPrefix);
    }

    [Fact]
    public void Forget_and_rename_manage_both_same_name_records()
    {
        using var scope = new SyncFixture();
        var local = scope.SeedLocal();
        var renamed = scope.Identity.TryApplyName(local.PersonId, "小杰", "manual");
        Assert.True(renamed.Ok);
        Assert.Equal("小杰", scope.Other.ScalarString("SELECT name FROM person WHERE person_id=@id", ("@id", scope.OtherPersonId)));
        Assert.Contains("小杰", scope.Other.ScalarString("SELECT detail FROM event WHERE event_id=1")!);

        Assert.Equal(2, scope.View.Forget(local.PersonId));
        Assert.Equal(0, scope.Db.ScalarLong("SELECT COUNT(*) FROM person"));
        Assert.Equal(0, scope.Other.ScalarLong("SELECT COUNT(*) FROM person WHERE name='小杰'"));
    }

    [Fact]
    public void Exact_duplicate_event_is_folded_while_different_wording_remains()
    {
        using var scope = new SyncFixture();
        var local = scope.SeedLocal();
        scope.LocalEvents.Add(new EventDraft("昨天", 200, Fixture.LocalChat, "阿杰在准备考试", new[] { "考试" }, new[] { local.PersonId }), "b", "test");
        scope.LocalEvents.Add(new EventDraft("昨天", 200, Fixture.LocalChat, "阿杰今天去考试", new[] { "考试" }, new[] { local.PersonId }), "b", "test");
        var merged = scope.View.MergedEvents();
        Assert.Equal(1, merged.Count(e => e.Event.Detail == "阿杰在准备考试"));
        Assert.Equal(1, merged.Count(e => e.Event.Detail == "阿杰今天去考试"));
    }
}

/// <summary>同步测试的轻量双库夹具（不启动运行时）。</summary>
internal sealed class SyncFixture : IDisposable
{
    public SyncFixture()
    {
        Dir = Path.Combine(AppContext.BaseDirectory, "testdata", "merge-sync-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Dir);
        LocalPath = Path.Combine(Dir, "local.db");
        OtherPath = Path.Combine(Dir, "other.db");
        Db = new Db(LocalPath);
        Db.Initialize();
        Other = new Db(OtherPath);
        Other.Initialize();
        var settings = new AppSettings { Preset = Presets.Balanced, Parameters = JsonNode.Parse(Harness.DefaultParameters)!.AsObject() };
        Config = new ConfigService(settings, "snowluma");
        Op = new MemoryOpLog(Db);
        Identity = new IdentityService(Db, Config, Clock, Op);
        LocalEvents = new EventStore(Db, Clock, Op);
        Retrieval = new RetrievalService(LocalEvents, new BigramTokenizer());
        var otherIdentity = new IdentityService(Other, Config, Clock, new MemoryOpLog(Other));
        var otherEvents = new EventStore(Other, Clock, new MemoryOpLog(Other));
        var jay = otherIdentity.EnsurePerson("2001", null, "阿杰");
        otherIdentity.TryApplyName(jay.PersonId, "阿杰", "manual");
        OtherPersonId = jay.PersonId;
        Other.Exec("UPDATE person SET personality='最近常加班', evaluation='靠谱', memory_text='在准备考试', msg_count=4, importance=4 WHERE person_id=@id", ("@id", jay.PersonId));
        otherEvents.Add(new EventDraft("昨天", 200, "222", "阿杰在准备考试", new[] { "阿杰", "考试" }, new[] { jay.PersonId }), "b", "test");
        var stranger = otherIdentity.EnsurePerson("2002", null, "");
        otherEvents.Add(new EventDraft("昨天", 200, "333", "另一群无关事件", new[] { "无关" }, new[] { stranger.PersonId }), "b", "test");
        var otherRead = new Db(OtherPath, true);
        View = new UnifiedMemoryView(Db, Identity, LocalEvents, Retrieval, Config, Clock, otherRead, true);
    }

    public string Dir { get; }
    public string LocalPath { get; }
    public string OtherPath { get; }
    public Db Db { get; }
    public Db Other { get; }
    public FakeClock Clock { get; } = new();
    public ConfigService Config { get; }
    public MemoryOpLog Op { get; }
    public IdentityService Identity { get; }
    public EventStore LocalEvents { get; }
    public RetrievalService Retrieval { get; }
    public UnifiedMemoryView View { get; }
    public int OtherPersonId { get; }

    public PersonRow SeedLocal()
    {
        var jay = Identity.EnsurePerson("1001", null, "阿杰");
        Identity.TryApplyName(jay.PersonId, "阿杰", "manual");
        Db.Exec("UPDATE person SET personality='细心', evaluation='熟人', memory_text='喜欢周五约火锅', msg_count=3, importance=2 WHERE person_id=@id", ("@id", jay.PersonId));
        return Identity.GetPerson(jay.PersonId)!;
    }

    public void Dispose()
    {
        View.Dispose();
        Db.Dispose();
        Other.Dispose();
        try { Directory.Delete(Dir, true); } catch { }
    }
}

internal static class TestDbExtensions
{
    public static int ExecuteForTest(this Db db, string sql) => db.Exec(sql);
}
