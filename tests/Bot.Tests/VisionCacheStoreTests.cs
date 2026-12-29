using Bot.Core.Memory;
using Bot.Core.Vision;
using Xunit;

namespace Bot.Tests;

/// <summary>识图缓存的落库、预览文件、命中计数、TTL/条数/容量清理与查询。</summary>
public sealed class VisionCacheStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.FromHours(8));

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Root = Path.Combine(AppContext.BaseDirectory, "testdata", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Db = new Db(Path.Combine(Root, "bot.db"));
            Db.Initialize();
            Store = new VisionCacheStore(Db, Path.Combine(Root, "vision-cache"));
        }

        public string Root { get; }

        public Db Db { get; }

        public VisionCacheStore Store { get; }

        public void Dispose()
        {
            Db.Dispose();
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // 忽略临时目录清理失败
            }
        }
    }

    private static VisionCacheEntry Entry(string id, DateTimeOffset createdAt, string summary = "一张测试图片",
        string profile = "deepseek-flash|low|30|v1-test", int byteSize = 12)
    {
        var sha = (id + new string('0', 64))[..64];
        var md5 = (id + new string('1', 32))[..32];
        return new VisionCacheEntry(
            ImageFingerprint.BuildCacheKey(sha, profile),
            sha,
            md5,
            profile,
            "deepseek",
            "deepseek-flash",
            "low",
            30,
            "v1-test",
            summary,
            summary.Length,
            "image/png",
            1,
            1,
            byteSize,
            100,
            20,
            300,
            createdAt.ToUnixTimeSeconds());
    }

    [Fact]
    public void Save_get_hit_and_delete_keep_preview_file_in_sync()
    {
        using var f = new Fixture();
        var entry = Entry("a", Now, byteSize: 12);

        var row = f.Store.Save(entry, new byte[12], "png");

        Assert.NotNull(row.PreviewFile);
        var path = Path.Combine(f.Store.DirectoryPath, row.PreviewFile!);
        Assert.True(File.Exists(path));
        Assert.NotNull(f.Store.Get(entry.Sha256, entry.Profile));
        Assert.True(f.Store.Has(entry.Sha256, entry.Profile));

        var preview = f.Store.ReadPreview(entry.CacheKey);
        Assert.NotNull(preview);
        Assert.Equal(12, preview!.Value.Bytes.Length);
        Assert.Equal("image/png", preview.Value.ContentType);

        Assert.True(f.Store.RecordHit(entry.CacheKey, Now.AddMinutes(5).ToUnixTimeSeconds()));
        var hit = f.Store.GetByKey(entry.CacheKey)!;
        Assert.Equal(1, hit.HitCount);
        Assert.Equal(Now.AddMinutes(5).ToUnixTimeSeconds(), hit.LastHitAt);

        Assert.True(f.Store.Delete(entry.CacheKey));
        Assert.Null(f.Store.GetByKey(entry.CacheKey));
        Assert.False(File.Exists(path));
        Assert.False(f.Store.Delete(entry.CacheKey));
    }

    [Fact]
    public void Save_without_preview_bytes_stores_summary_only()
    {
        using var f = new Fixture();
        var entry = Entry("a", Now);

        var row = f.Store.Save(entry, null, "png");

        Assert.Null(row.PreviewFile);
        Assert.Null(f.Store.ReadPreview(entry.CacheKey));
        Assert.Equal(0, f.Store.Stats(Now).ImageBytes);
        Assert.Equal(1, f.Store.Stats(Now).Entries);
    }

    [Fact]
    public void Upsert_same_key_resets_hits_and_replaces_preview()
    {
        using var f = new Fixture();
        var entry = Entry("a", Now);
        f.Store.Save(entry, new byte[12], "png");
        f.Store.RecordHit(entry.CacheKey, Now.ToUnixTimeSeconds());

        var updated = entry with { Summary = "新的摘要", CreatedAt = Now.AddHours(1).ToUnixTimeSeconds(), ByteSize = 30 };
        var row = f.Store.Save(updated, new byte[30], "png");

        Assert.Equal("新的摘要", row.Summary);
        Assert.Equal(0, row.HitCount);
        Assert.Equal(30, row.ByteSize);
        Assert.Null(row.LastHitAt);
        Assert.Equal(1, f.Store.CountCache(null, null));
        Assert.Single(Directory.GetFiles(f.Store.DirectoryPath));
    }

    [Fact]
    public void Cleanup_expired_removes_row_and_preview_file()
    {
        using var f = new Fixture();
        var oldEntry = Entry("old", Now.AddDays(-40));
        var newEntry = Entry("new", Now.AddDays(-1));
        var oldRow = f.Store.Save(oldEntry, new byte[12], "png");
        var newRow = f.Store.Save(newEntry, new byte[12], "png");

        var removed = f.Store.Cleanup(ttlDays: 30, maxEntries: 100, maxMb: 100, Now);

        Assert.Equal(1, removed);
        Assert.Null(f.Store.GetByKey(oldEntry.CacheKey));
        Assert.NotNull(f.Store.GetByKey(newEntry.CacheKey));
        Assert.False(File.Exists(Path.Combine(f.Store.DirectoryPath, oldRow.PreviewFile!)));
        Assert.True(File.Exists(Path.Combine(f.Store.DirectoryPath, newRow.PreviewFile!)));
    }

    [Fact]
    public void Cleanup_ttl_zero_never_expires()
    {
        using var f = new Fixture();
        var oldEntry = Entry("old", Now.AddDays(-400));
        f.Store.Save(oldEntry, new byte[12], "png");

        var removed = f.Store.Cleanup(ttlDays: 0, maxEntries: 100, maxMb: 100, Now);

        Assert.Equal(0, removed);
        Assert.NotNull(f.Store.GetByKey(oldEntry.CacheKey));
    }

    [Fact]
    public void Cleanup_max_entries_evicts_least_recently_used()
    {
        using var f = new Fixture();
        var oldest = Entry("a", Now.AddDays(-3));
        var middle = Entry("b", Now.AddDays(-2));
        var newest = Entry("c", Now.AddDays(-1));
        f.Store.Save(oldest, new byte[12], "png");
        f.Store.Save(middle, new byte[12], "png");
        f.Store.Save(newest, new byte[12], "png");
        // 最旧的刚被命中过，应比“中间那条”更晚淘汰。
        f.Store.RecordHit(oldest.CacheKey, Now.ToUnixTimeSeconds());

        var removed = f.Store.Cleanup(ttlDays: 0, maxEntries: 2, maxMb: 100, Now);

        Assert.Equal(1, removed);
        Assert.NotNull(f.Store.GetByKey(oldest.CacheKey));
        Assert.Null(f.Store.GetByKey(middle.CacheKey));
        Assert.NotNull(f.Store.GetByKey(newest.CacheKey));
    }

    [Fact]
    public void Cleanup_max_mb_evicts_oldest_preview_files_until_under_limit()
    {
        using var f = new Fixture();
        var a = Entry("a", Now.AddDays(-3), byteSize: 400_000);
        var b = Entry("b", Now.AddDays(-2), byteSize: 400_000);
        var c = Entry("c", Now.AddDays(-1), byteSize: 400_000);
        f.Store.Save(a, new byte[400_000], "png");
        f.Store.Save(b, new byte[400_000], "png");
        f.Store.Save(c, new byte[400_000], "png");

        var removed = f.Store.Cleanup(ttlDays: 0, maxEntries: 100, maxMb: 1, Now);

        Assert.Equal(1, removed);
        Assert.Null(f.Store.GetByKey(a.CacheKey));
        Assert.NotNull(f.Store.GetByKey(b.CacheKey));
        Assert.NotNull(f.Store.GetByKey(c.CacheKey));
        Assert.Equal(2, Directory.GetFiles(f.Store.DirectoryPath).Length);
    }

    [Fact]
    public void ClearAll_removes_rows_previews_and_stray_files()
    {
        using var f = new Fixture();
        f.Store.Save(Entry("a", Now), new byte[12], "png");
        f.Store.Save(Entry("b", Now), new byte[12], "png");
        File.WriteAllBytes(Path.Combine(f.Store.DirectoryPath, "orphan.png"), new byte[3]);

        var removed = f.Store.ClearAll();

        Assert.Equal(2, removed);
        Assert.Equal(0, f.Store.CountCache(null, null));
        Assert.Empty(Directory.GetFiles(f.Store.DirectoryPath));
    }

    [Fact]
    public void Search_profile_sort_and_pagination_work()
    {
        using var f = new Fixture();
        var a = Entry("a", Now.AddDays(-3), summary: "一只橘猫", profile: "p1");
        var b = Entry("b", Now.AddDays(-2), summary: "100% 狗狗", profile: "p2");
        var c = Entry("c", Now.AddDays(-1), summary: "风景照", profile: "p1");
        f.Store.Save(a, new byte[12], "png");
        f.Store.Save(b, new byte[12], "png");
        f.Store.Save(c, new byte[12], "png");
        f.Store.RecordHit(a.CacheKey, Now.ToUnixTimeSeconds());
        f.Store.RecordHit(a.CacheKey, Now.AddMinutes(1).ToUnixTimeSeconds());
        f.Store.RecordHit(b.CacheKey, Now.ToUnixTimeSeconds());

        Assert.Equal(1, f.Store.CountCache("橘猫", null));
        Assert.Equal(1, f.Store.CountCache("100%", null)); // % 按字面量匹配，不是通配符
        Assert.Equal(2, f.Store.CountCache(null, "p1"));
        Assert.Equal(1, f.Store.CountCache("a" + new string('0', 11), null)); // 命中 sha256 前缀

        var byHits = f.Store.ListCache(null, null, "hits", 0, 10);
        Assert.Equal(new[] { a.CacheKey, b.CacheKey, c.CacheKey }, byHits.Select(r => r.CacheKey).ToArray());

        var page = f.Store.ListCache(null, null, "recent", 1, 2);
        Assert.Equal(2, page.Count);
        Assert.Equal(b.CacheKey, page[0].CacheKey);
        Assert.Equal(c.CacheKey, page[1].CacheKey);

        var profiles = f.Store.ListProfiles();
        Assert.Equal(2, profiles.Count);
        Assert.Equal("p1", profiles[0].Profile);
        Assert.Equal(2, profiles[0].Count);
    }

    [Fact]
    public void Stats_and_calls_since_count_only_actual_calls()
    {
        using var f = new Fixture();
        f.Store.Log(new VisionLogEntry("chat", new string('a', 64), "key", "p", "hit", false, 0, 0, 300, "摘要", null,
            Now.AddHours(-1).ToUnixTimeSeconds()));
        f.Store.Log(new VisionLogEntry("chat", new string('b', 64), "key", "p", "ok", true, 220, 25, 900, "摘要", null,
            Now.AddHours(-2).ToUnixTimeSeconds()));

        Assert.Equal(1, f.Store.CallsSince(Now.AddDays(-1)));
        var stats = f.Store.Stats(Now);
        Assert.Equal(2, stats.LogRows);
        Assert.Equal(1, stats.CallsToday);
        Assert.Equal(220, stats.PromptTokensToday);
        Assert.Equal(25, stats.CompletionTokensToday);

        var log = f.Store.ListLog(0, 10);
        Assert.Equal("ok", log[0].Result);
        Assert.True(log[0].Called);
        Assert.Equal("hit", log[1].Result);
        Assert.False(log[1].Called);
    }

    [Fact]
    public void Log_is_capped_to_max_rows()
    {
        using var f = new Fixture();
        var sha = new string('a', 64);
        for (var i = 0; i < VisionCacheStore.MaxLogRows + 3; i++)
        {
            f.Store.Log(new VisionLogEntry("chat", sha, "key", "p", "hit", false, 0, 0, null, "摘要", null,
                Now.ToUnixTimeSeconds() + i));
        }

        Assert.Equal(VisionCacheStore.MaxLogRows, f.Store.CountLog());
    }
}
