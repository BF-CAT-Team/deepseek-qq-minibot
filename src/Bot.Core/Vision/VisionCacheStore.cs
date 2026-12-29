using Bot.Core.Memory;
using Microsoft.Data.Sqlite;

namespace Bot.Core.Vision;

/// <summary>vision_cache 的一行（识图摘要 + 指纹 + 预览文件信息）。</summary>
public sealed record VisionCacheRow(
    string CacheKey,
    string Sha256,
    string Md5,
    string Profile,
    string Engine,
    string Model,
    string Detail,
    int MaxChars,
    string PromptVersion,
    string Summary,
    int CharCount,
    string ContentType,
    int? Width,
    int? Height,
    int ByteSize,
    string? PreviewFile,
    long CreatedAt,
    long? LastHitAt,
    long HitCount,
    int? LastPromptTokens,
    int? LastCompletionTokens,
    int? LastLatencyMs);

/// <summary>新生成一条缓存时提交的内容。</summary>
public sealed record VisionCacheEntry(
    string CacheKey,
    string Sha256,
    string Md5,
    string Profile,
    string Engine,
    string Model,
    string Detail,
    int MaxChars,
    string PromptVersion,
    string Summary,
    int CharCount,
    string ContentType,
    int? Width,
    int? Height,
    int ByteSize,
    int PromptTokens,
    int CompletionTokens,
    int LatencyMs,
    long CreatedAt);

/// <summary>一次识图处理的记录（命中缓存 / 实际调用 / 失败 / 超时 / 屏蔽 / 上限等）。</summary>
public sealed record VisionLogEntry(
    string ChatId,
    string Sha256,
    string CacheKey,
    string Profile,
    string Result,
    bool Called,
    int PromptTokens,
    int CompletionTokens,
    int? LatencyMs,
    string SummaryExcerpt,
    string? Error,
    long CreatedAt);

public sealed record VisionLogRow(
    long Id,
    string ChatId,
    string Sha256,
    string CacheKey,
    string Profile,
    string Result,
    bool Called,
    int PromptTokens,
    int CompletionTokens,
    int? LatencyMs,
    string SummaryExcerpt,
    string? Error,
    long CreatedAt);

/// <summary>用量统计用：一条识图处理记录的最小字段集（模型信息从 profile 第一段读取）。</summary>
public sealed record VisionUsageRow(
    long CreatedAt,
    string Result,
    bool Called,
    int PromptTokens,
    int CompletionTokens,
    string Profile);

public sealed record VisionProfileCount(string Profile, int Count);

public sealed record VisionCacheStats(
    int Entries,
    long ImageBytes,
    long TotalHits,
    int LogRows,
    long CallsToday,
    long PromptTokensToday,
    long CompletionTokensToday,
    IReadOnlyList<VisionProfileCount> Profiles);

/// <summary>
/// DeepSeek 识图缓存：摘要与元数据存 SQLite（vision_cache / vision_log），预览图片落盘在专属目录。
/// <para>
/// 主键 cache_key = SHA-256(图片内容哈希 + "|" + 参数档位)，所以“同一张图 + 同一组参数”才命中；
/// 改模型 / detail / 字数 / 提示词会自然形成新档位，不会复用错误摘要。
/// 删除、过期、超限淘汰、清空都会同时删除对应的预览文件。
/// </para>
/// </summary>
public sealed class VisionCacheStore
{
    public const int MaxLogRows = 2000;

    private const string SelectColumns =
        "cache_key, sha256, md5, profile, engine, model, detail, max_chars, prompt_version, summary, " +
        "char_count, content_type, width, height, byte_size, preview_file, created_at, last_hit_at, " +
        "hit_count, last_prompt_tokens, last_completion_tokens, last_latency_ms";

    private readonly Db _db;
    private readonly string _directory;

    public VisionCacheStore(Db db, string directory)
    {
        _db = db;
        _directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(_directory);
    }

    /// <summary>预览图片目录的绝对路径（配置页排查用）。</summary>
    public string DirectoryPath => _directory;

    public VisionCacheRow? Get(string sha256, string profile) =>
        _db.QueryOne($"SELECT {SelectColumns} FROM vision_cache WHERE sha256=@sha AND profile=@profile ORDER BY created_at DESC LIMIT 1",
            MapRow, ("@sha", sha256), ("@profile", profile));

    public VisionCacheRow? GetByKey(string cacheKey) =>
        _db.QueryOne($"SELECT {SelectColumns} FROM vision_cache WHERE cache_key=@key", MapRow, ("@key", cacheKey));

    /// <summary>写入/覆盖一条缓存。imageBytes 非空且 storeImage=true 时落盘为预览文件（保留原图字节）。</summary>
    public VisionCacheRow Save(VisionCacheEntry entry, byte[]? imageBytes, string extension)
    {
        var existing = GetByKey(entry.CacheKey);
        string? previewFile = null;
        if (imageBytes is { Length: > 0 })
        {
            var safeExtension = SanitizeExtension(extension);
            var candidate = entry.CacheKey + "." + safeExtension;
            try
            {
                File.WriteAllBytes(ResolveFile(candidate)!, imageBytes);
                previewFile = candidate;
            }
            catch
            {
                previewFile = null;
            }
        }

        _db.Exec(
            """
            INSERT INTO vision_cache(cache_key, sha256, md5, profile, engine, model, detail, max_chars,
                                     prompt_version, summary, char_count, content_type, width, height,
                                     byte_size, preview_file, created_at, last_hit_at, hit_count,
                                     last_prompt_tokens, last_completion_tokens, last_latency_ms)
            VALUES(@key, @sha, @md5, @profile, @engine, @model, @detail, @maxchars, @pv, @summary,
                   @chars, @ct, @w, @h, @bytes, @file, @created, NULL, 0, @pt, @ctk, @lat)
            ON CONFLICT(cache_key) DO UPDATE SET
              sha256=excluded.sha256, md5=excluded.md5, profile=excluded.profile, engine=excluded.engine,
              model=excluded.model, detail=excluded.detail, max_chars=excluded.max_chars,
              prompt_version=excluded.prompt_version, summary=excluded.summary, char_count=excluded.char_count,
              content_type=excluded.content_type, width=excluded.width, height=excluded.height,
              byte_size=excluded.byte_size, preview_file=excluded.preview_file, created_at=excluded.created_at,
              last_hit_at=NULL, hit_count=0, last_prompt_tokens=excluded.last_prompt_tokens,
              last_completion_tokens=excluded.last_completion_tokens, last_latency_ms=excluded.last_latency_ms
            """,
            ("@key", entry.CacheKey),
            ("@sha", entry.Sha256),
            ("@md5", entry.Md5),
            ("@profile", entry.Profile),
            ("@engine", entry.Engine),
            ("@model", entry.Model),
            ("@detail", entry.Detail),
            ("@maxchars", entry.MaxChars),
            ("@pv", entry.PromptVersion),
            ("@summary", entry.Summary),
            ("@chars", entry.CharCount),
            ("@ct", entry.ContentType),
            ("@w", entry.Width),
            ("@h", entry.Height),
            ("@bytes", entry.ByteSize),
            ("@file", previewFile),
            ("@created", entry.CreatedAt),
            ("@pt", entry.PromptTokens),
            ("@ctk", entry.CompletionTokens),
            ("@lat", entry.LatencyMs));

        if (existing?.PreviewFile is { Length: > 0 } oldFile
            && !string.Equals(oldFile, previewFile, StringComparison.Ordinal))
        {
            DeleteFile(oldFile);
        }

        return GetByKey(entry.CacheKey)!;
    }

    /// <summary>记录一次命中：命中次数 +1，最近命中时间更新。</summary>
    public bool RecordHit(string cacheKey, long nowUnix)
    {
        return _db.Exec(
            "UPDATE vision_cache SET hit_count = hit_count + 1, last_hit_at = @now WHERE cache_key = @key",
            ("@now", nowUnix), ("@key", cacheKey)) > 0;
    }

    public bool Delete(string cacheKey)
    {
        var row = GetByKey(cacheKey);
        if (row is null)
        {
            return false;
        }

        _db.Exec("DELETE FROM vision_cache WHERE cache_key=@key", ("@key", cacheKey));
        if (!string.IsNullOrEmpty(row.PreviewFile))
        {
            DeleteFile(row.PreviewFile);
        }

        return true;
    }

    public int DeleteByKeys(IEnumerable<string> keys)
    {
        var removed = 0;
        foreach (var key in keys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal))
        {
            if (Delete(key))
            {
                removed++;
            }
        }

        return removed;
    }

    /// <summary>清空全部缓存（行 + 所有预览文件/遗留文件）。返回删除的缓存条数。</summary>
    public int ClearAll()
    {
        var count = (int)_db.ScalarLong("SELECT COUNT(*) FROM vision_cache");
        _db.Exec("DELETE FROM vision_cache");
        try
        {
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                    // 单个文件删不掉不影响清空其余
                }
            }
        }
        catch
        {
            // 目录不可读时忽略
        }

        return count;
    }

    /// <summary>
    /// 清理：先删除超过 TTL 未命中的条目，再按条数上限与预览文件总大小上限淘汰最久未使用的条目；
    /// 每次删除都同时删掉预览文件，最后顺带清掉目录里没有对应行的遗留文件。返回删除条数。
    /// </summary>
    public int Cleanup(int ttlDays, int maxEntries, int maxMb, DateTimeOffset now)
    {
        var removed = 0;

        if (ttlDays > 0)
        {
            var cutoff = now.AddDays(-ttlDays).ToUnixTimeSeconds();
            var expired = _db.Query(
                "SELECT cache_key FROM vision_cache WHERE COALESCE(last_hit_at, created_at) < @cutoff",
                reader => reader.GetString(0), ("@cutoff", cutoff));
            foreach (var key in expired)
            {
                if (Delete(key))
                {
                    removed++;
                }
            }
        }

        if (maxEntries > 0)
        {
            var excess = CountCache(null, null) - maxEntries;
            if (excess > 0)
            {
                var oldest = _db.Query(
                    "SELECT cache_key FROM vision_cache ORDER BY COALESCE(last_hit_at, created_at) ASC, created_at ASC LIMIT @n",
                    reader => reader.GetString(0), ("@n", excess));
                foreach (var key in oldest)
                {
                    if (Delete(key))
                    {
                        removed++;
                    }
                }
            }
        }

        if (maxMb > 0)
        {
            var limitBytes = (long)maxMb * 1024 * 1024;
            while (true)
            {
                var total = _db.ScalarLong("SELECT COALESCE(SUM(byte_size),0) FROM vision_cache WHERE preview_file IS NOT NULL");
                if (total <= limitBytes)
                {
                    break;
                }

                var oldest = _db.Query(
                    "SELECT cache_key FROM vision_cache WHERE preview_file IS NOT NULL ORDER BY COALESCE(last_hit_at, created_at) ASC, created_at ASC LIMIT 1",
                    reader => reader.GetString(0));
                if (oldest.Count == 0 || !Delete(oldest[0]))
                {
                    break;
                }

                removed++;
            }
        }

        SweepOrphanFiles();
        return removed;
    }

    public int CountCache(string? query, string? profile)
    {
        var args = new List<(string, object?)>();
        var where = BuildWhere(query, profile, args);
        return (int)_db.ScalarLong($"SELECT COUNT(*) FROM vision_cache{where}", args.ToArray());
    }

    public IReadOnlyList<VisionCacheRow> ListCache(string? query, string? profile, string? sort, int offset, int limit)
    {
        var args = new List<(string, object?)>();
        var where = BuildWhere(query, profile, args);
        var order = sort switch
        {
            "created" => "created_at DESC, cache_key",
            "hits" => "hit_count DESC, COALESCE(last_hit_at, created_at) DESC, cache_key",
            _ => "COALESCE(last_hit_at, created_at) DESC, cache_key",
        };
        args.Add(("@offset", Math.Max(0, offset)));
        args.Add(("@limit", Math.Clamp(limit, 1, 500)));
        return _db.Query(
            $"SELECT {SelectColumns} FROM vision_cache{where} ORDER BY {order} LIMIT @limit OFFSET @offset",
            MapRow, args.ToArray());
    }

    public IReadOnlyList<VisionProfileCount> ListProfiles() =>
        _db.Query("SELECT profile, COUNT(*) FROM vision_cache GROUP BY profile ORDER BY COUNT(*) DESC, profile",
            reader => new VisionProfileCount(reader.GetString(0), reader.GetInt32(1)));

    public VisionCacheStats Stats(DateTimeOffset now)
    {
        var dayStart = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset).ToUnixTimeSeconds();
        var entries = CountCache(null, null);
        var imageBytes = _db.ScalarLong("SELECT COALESCE(SUM(byte_size),0) FROM vision_cache WHERE preview_file IS NOT NULL");
        var totalHits = _db.ScalarLong("SELECT COALESCE(SUM(hit_count),0) FROM vision_cache");
        var logRows = CountLog();
        var callsToday = _db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE called=1 AND created_at>=@since", ("@since", dayStart));
        var promptToday = _db.ScalarLong("SELECT COALESCE(SUM(prompt_tokens),0) FROM vision_log WHERE created_at>=@since", ("@since", dayStart));
        var completionToday = _db.ScalarLong("SELECT COALESCE(SUM(completion_tokens),0) FROM vision_log WHERE created_at>=@since", ("@since", dayStart));
        return new VisionCacheStats(entries, imageBytes, totalHits, logRows, callsToday, promptToday, completionToday, ListProfiles());
    }

    /// <summary>某时刻以来真正调用过 API 的次数（用于每日调用上限）。</summary>
    public long CallsSince(DateTimeOffset since) =>
        _db.ScalarLong("SELECT COUNT(*) FROM vision_log WHERE called=1 AND created_at>=@since", ("@since", since.ToUnixTimeSeconds()));

    /// <summary>费用统计用：读出当前保留的识图日志（最多 MaxLogRows 条）。</summary>
    public IReadOnlyList<VisionUsageRow> ListUsageRows() =>
        _db.Query(
            """
            SELECT created_at, result, called, prompt_tokens, completion_tokens, profile
            FROM vision_log ORDER BY id
            """,
            reader => new VisionUsageRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt64(2) != 0,
                reader.GetInt32(3),
                reader.GetInt32(4),
                reader.GetString(5)));

    public void Log(VisionLogEntry entry)
    {
        _db.Exec(
            """
            INSERT INTO vision_log(chat_id, sha256, cache_key, profile, result, called,
                                   prompt_tokens, completion_tokens, latency_ms, summary_excerpt, error, created_at)
            VALUES(@chat, @sha, @key, @profile, @result, @called, @pt, @ct, @lat, @excerpt, @error, @now)
            """,
            ("@chat", entry.ChatId),
            ("@sha", entry.Sha256),
            ("@key", entry.CacheKey),
            ("@profile", entry.Profile),
            ("@result", entry.Result),
            ("@called", entry.Called ? 1 : 0),
            ("@pt", entry.PromptTokens),
            ("@ct", entry.CompletionTokens),
            ("@lat", entry.LatencyMs),
            ("@excerpt", entry.SummaryExcerpt),
            ("@error", entry.Error),
            ("@now", entry.CreatedAt));

        _db.Exec(
            "DELETE FROM vision_log WHERE id IN (SELECT id FROM vision_log ORDER BY id DESC LIMIT -1 OFFSET @max)",
            ("@max", MaxLogRows));
    }

    public int CountLog() => (int)_db.ScalarLong("SELECT COUNT(*) FROM vision_log");

    public IReadOnlyList<VisionLogRow> ListLog(int offset, int limit) =>
        _db.Query(
            """
            SELECT id, chat_id, sha256, cache_key, profile, result, called, prompt_tokens, completion_tokens,
                   latency_ms, summary_excerpt, error, created_at
            FROM vision_log ORDER BY id DESC LIMIT @limit OFFSET @offset
            """,
            reader => new VisionLogRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6) != 0,
                reader.GetInt32(7),
                reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9),
                reader.GetString(10),
                reader.IsDBNull(11) ? null : reader.GetString(11),
                reader.GetInt64(12)),
            ("@limit", Math.Clamp(limit, 1, 500)), ("@offset", Math.Max(0, offset)));

    /// <summary>读取预览文件；文件缺失/越界返回 null。</summary>
    public (byte[] Bytes, string ContentType)? ReadPreview(string cacheKey)
    {
        var row = GetByKey(cacheKey);
        if (row is null || string.IsNullOrEmpty(row.PreviewFile))
        {
            return null;
        }

        var path = ResolveFile(row.PreviewFile);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bytes = File.ReadAllBytes(path);
            var contentType = row.ContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                ? row.ContentType
                : "application/octet-stream";
            return (bytes, contentType);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>检查某张图片（给定参数档位）是否已有缓存。</summary>
    public bool Has(string sha256, string profile) => Get(sha256, profile) is not null;

    private static string BuildWhere(string? query, string? profile, List<(string, object?)> args)
    {
        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var escaped = query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            clauses.Add("(summary LIKE @q ESCAPE '\\' OR sha256 LIKE @q ESCAPE '\\' OR md5 LIKE @q ESCAPE '\\' OR profile LIKE @q ESCAPE '\\' OR cache_key LIKE @q ESCAPE '\\')");
            args.Add(("@q", "%" + escaped + "%"));
        }

        if (!string.IsNullOrWhiteSpace(profile))
        {
            clauses.Add("profile = @profile");
            args.Add(("@profile", profile));
        }

        return clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);
    }

    private void SweepOrphanFiles()
    {
        try
        {
            var referenced = _db.Query("SELECT preview_file FROM vision_cache WHERE preview_file IS NOT NULL",
                reader => reader.GetString(0)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                if (!referenced.Contains(Path.GetFileName(file)))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                        // 忽略单个文件删除失败
                    }
                }
            }
        }
        catch
        {
            // 目录不可读时忽略
        }
    }

    private string? ResolveFile(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || !string.Equals(fileName, Path.GetFileName(fileName), StringComparison.Ordinal))
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(_directory, fileName));
        var prefix = _directory.EndsWith(Path.DirectorySeparatorChar)
            ? _directory
            : _directory + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private void DeleteFile(string fileName)
    {
        var path = ResolveFile(fileName);
        if (path is null)
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 预览文件删除失败不影响缓存行删除
        }
    }

    private static string SanitizeExtension(string extension)
    {
        var cleaned = new string((extension ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return cleaned.Length is > 0 and <= 8 ? cleaned : "bin";
    }

    private static VisionCacheRow MapRow(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        reader.GetString(6),
        reader.GetInt32(7),
        reader.GetString(8),
        reader.GetString(9),
        reader.GetInt32(10),
        reader.GetString(11),
        reader.IsDBNull(12) ? null : reader.GetInt32(12),
        reader.IsDBNull(13) ? null : reader.GetInt32(13),
        reader.GetInt32(14),
        reader.IsDBNull(15) ? null : reader.GetString(15),
        reader.GetInt64(16),
        reader.IsDBNull(17) ? null : reader.GetInt64(17),
        reader.GetInt64(18),
        reader.IsDBNull(19) ? null : reader.GetInt32(19),
        reader.IsDBNull(20) ? null : reader.GetInt32(20),
        reader.IsDBNull(21) ? null : reader.GetInt32(21));
}
