using System.Globalization;
using Bot.Core.Abstractions;
using Bot.Core.Config;

namespace Bot.Core.Memory;

public sealed record MoodDefinition(string Name, string Guidance);

/// <summary>模型只能从固定的小集合里选心情，避免自由文本漂移或变成攻击性指令。</summary>
public static class MoodCatalog
{
    public const string Normal = "普通";
    public const string Happy = "开心";
    public const string Excited = "兴奋";
    public const string Tired = "疲惫";
    public const string Low = "低落";
    public const string Irritable = "烦躁";

    public static readonly IReadOnlyList<MoodDefinition> All = new[]
    {
        new MoodDefinition(Normal, "语气自然，保持平常的节奏。"),
        new MoodDefinition(Happy, "语气更轻松，愿意接梗，可以自然表达愉快。"),
        new MoodDefinition(Excited, "更积极、更愿意主动接话，但别刷屏。"),
        new MoodDefinition(Tired, "话少一点、节奏慢一点，少主动开新话题。"),
        new MoodDefinition(Low, "安静一些，少开玩笑，但不把情绪发泄给别人。"),
        new MoodDefinition(Irritable, "表达更直接、简短，但不刻薄、不迁怒，也不故意找茬。"),
    };

    public static string[] Names => All.Select(item => item.Name).ToArray();

    public static bool TryParse(string? text, out string mood)
    {
        var value = (text ?? string.Empty).Trim();
        var found = All.FirstOrDefault(item => string.Equals(item.Name, value, StringComparison.Ordinal));
        mood = found?.Name ?? Normal;
        return found is not null;
    }

    public static MoodDefinition Get(string? mood) =>
        All.FirstOrDefault(item => string.Equals(item.Name, mood, StringComparison.Ordinal)) ?? All[0];

    public static string IntensityLabel(double strength) => strength switch
    {
        >= 2.35 => "强",
        >= 1.35 => "中",
        _ => "轻",
    };
}

public sealed record MindStateRow(
    string Mood,
    double MoodStrength,
    DateTimeOffset? MoodAt);

/// <summary>某个时刻实际生效的心情快照；心情已经按时间衰减。</summary>
public sealed record MindSnapshot(
    string Mood,
    double MoodStrength,
    DateTimeOffset? MoodAt);

public sealed record PromptMindContext(
    bool MoodEnabled,
    string? Mood,
    string? Intensity,
    string? Guidance);

public static class MindPrompt
{
    public static PromptMindContext FromSnapshot(MindSnapshot snapshot, MindSettings settings) => new(
        settings.MoodEnabled,
        settings.MoodEnabled ? snapshot.Mood : null,
        settings.MoodEnabled && snapshot.Mood != MoodCatalog.Normal
            ? MoodCatalog.IntensityLabel(snapshot.MoodStrength)
            : null,
        settings.MoodEnabled ? MoodCatalog.Get(snapshot.Mood).Guidance : null);

    public static PromptMindContext Preview(MindSettings settings) => new(
        settings.MoodEnabled,
        settings.MoodEnabled ? "<当前心情>" : null,
        settings.MoodEnabled ? "<强度>" : null,
        settings.MoodEnabled ? "<仅影响语气与接话意愿>" : null);
}

public sealed record MindOps(
    bool MoodEnabled,
    string? Mood,
    int? MoodStrength,
    DateTimeOffset ObservedAt,
    string BatchId);

public sealed record MindApplyResult(
    int Applied,
    int Skipped,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> AppliedLines);

/// <summary>
/// 全局共享的心情。这里是一份独立的状态库（不按 chat_id 分区）；
/// 已被会话冻结的快照不会因为这里更新而改变，只有之后的会话重新读取。
/// </summary>
public sealed class MindStateStore
{
    public const double MoodHalfLifeHours = 3.0;
    public const double MoodMinimumStrength = 0.5;

    private readonly Db _db;
    private readonly object _gate = new();

    public MindStateStore(Db db)
    {
        _db = db;
        _db.Exec(
            """
            CREATE TABLE IF NOT EXISTS mind_state (
              id                INTEGER PRIMARY KEY CHECK (id = 1),
              mood              TEXT NOT NULL DEFAULT '普通',
              mood_strength     REAL NOT NULL DEFAULT 0,
              mood_at           INTEGER,
              updated_at        INTEGER NOT NULL DEFAULT 0
            );
            CREATE TABLE IF NOT EXISTS mind_history (
              id          INTEGER PRIMARY KEY AUTOINCREMENT,
              batch_id    TEXT NOT NULL,
              kind        TEXT NOT NULL,
              before_text TEXT,
              after_text  TEXT,
              source      TEXT NOT NULL,
              created_at  INTEGER NOT NULL
            );
            INSERT OR IGNORE INTO mind_state(id, updated_at) VALUES(1, 0);
            """);
        MigrateLegacySelfMemory();
    }

    /// <summary>旧版专属记忆已彻底移除：删掉遗留列和对应历史，保留心情状态与心情历史。</summary>
    private void MigrateLegacySelfMemory()
    {
        var migrated = false;
        foreach (var column in new[] { "self_memory", "self_updated_at", "self_revision" })
        {
            if (!_db.HasColumn("mind_state", column))
            {
                continue;
            }

            _db.Exec($"ALTER TABLE mind_state DROP COLUMN {column}");
            migrated = true;
        }

        var removedHistory = _db.Exec("DELETE FROM mind_history WHERE kind='self_memory'");
        if (migrated || removedHistory > 0)
        {
            try
            {
                _db.Exec("VACUUM");
            }
            catch
            {
                // VACUUM 只影响磁盘空间回收；逻辑删除已经完成，失败不应阻止启动。
            }
        }
    }

    public MindStateRow Read()
    {
        lock (_gate)
        {
            return ReadLocked();
        }
    }

    private MindStateRow ReadLocked()
    {
        var row = _db.QueryOne(
            """
            SELECT mood, mood_strength, mood_at
            FROM mind_state WHERE id=1
            """,
            reader => new MindStateRow(
                reader.GetString(0),
                reader.GetDouble(1),
                reader.IsDBNull(2) ? null : TimeUtil.FromUnix(reader.GetInt64(2))));
        return row ?? new MindStateRow(MoodCatalog.Normal, 0, null);
    }

    /// <summary>计算此刻生效的心情。</summary>
    public MindSnapshot Snapshot(DateTimeOffset now)
    {
        var row = Read();
        var (mood, strength) = EffectiveMood(row, now);
        return new MindSnapshot(mood, strength, row.MoodAt);
    }

    public static (string Mood, double Strength) EffectiveMood(MindStateRow row, DateTimeOffset now)
    {
        if (!MoodCatalog.TryParse(row.Mood, out var mood) || row.MoodAt is null || row.MoodStrength <= 0)
        {
            return (MoodCatalog.Normal, 0);
        }

        var elapsed = now - row.MoodAt.Value;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        var strength = row.MoodStrength * Math.Pow(0.5, elapsed.TotalHours / MoodHalfLifeHours);
        if (Math.Abs(strength - Math.Round(strength)) < 0.02)
        {
            strength = Math.Round(strength);
        }

        if (strength < MoodMinimumStrength)
        {
            return (MoodCatalog.Normal, 0);
        }

        return (mood, Math.Clamp(strength, 0, 3));
    }

    public MindApplyResult Apply(MindOps ops)
    {
        lock (_gate)
        {
            var current = ReadLocked();
            var warnings = new List<string>();
            var lines = new List<string>();
            var applied = 0;
            var skipped = 0;
            var mood = current.Mood;
            var strength = current.MoodStrength;
            var moodAt = current.MoodAt;
            var changed = false;

            if (ops.MoodEnabled && !string.IsNullOrWhiteSpace(ops.Mood))
            {
                if (!MoodCatalog.TryParse(ops.Mood, out var parsedMood))
                {
                    skipped++;
                    warnings.Add("MOOD 心情不在允许范围：" + ops.Mood);
                }
                else if (ops.MoodStrength is null or < 1 or > 3)
                {
                    skipped++;
                    warnings.Add("MOOD 强度必须是 1–3");
                }
                else if (current.MoodAt is not null && ops.ObservedAt < current.MoodAt.Value)
                {
                    skipped++;
                    warnings.Add("MOOD 是较旧的观察，保留更新的心情");
                }
                else
                {
                    mood = parsedMood;
                    strength = parsedMood == MoodCatalog.Normal ? 0 : ops.MoodStrength.Value;
                    moodAt = ops.ObservedAt;
                    changed = true;
                    applied++;
                    lines.Add($"MOOD|{mood}|{strength.ToString("0.#", CultureInfo.InvariantCulture)}");
                    AppendHistoryLocked(ops.BatchId, "mood",
                        $"{current.Mood}|{current.MoodStrength.ToString("0.#", CultureInfo.InvariantCulture)}",
                        $"{mood}|{strength.ToString("0.#", CultureInfo.InvariantCulture)}",
                        ops.ObservedAt);
                }
            }

            if (changed)
            {
                _db.Exec(
                    """
                    UPDATE mind_state
                    SET mood=@mood, mood_strength=@strength, mood_at=@moodAt, updated_at=@now
                    WHERE id=1
                    """,
                    ("@mood", mood),
                    ("@strength", strength),
                    ("@moodAt", moodAt is null ? null : TimeUtil.Unix(moodAt.Value)),
                    ("@now", TimeUtil.Unix(ops.ObservedAt)));
            }

            return new MindApplyResult(applied, skipped, warnings, lines);
        }
    }

    public void ClearMood(DateTimeOffset now)
    {
        lock (_gate)
        {
            var current = ReadLocked();
            _db.Exec(
                "UPDATE mind_state SET mood=@mood, mood_strength=0, mood_at=@at, updated_at=@now WHERE id=1",
                ("@mood", MoodCatalog.Normal),
                ("@at", TimeUtil.Unix(now)),
                ("@now", TimeUtil.Unix(now)));
            AppendHistoryLocked("manual", "mood",
                $"{current.Mood}|{current.MoodStrength.ToString("0.#", CultureInfo.InvariantCulture)}",
                MoodCatalog.Normal + "|0", now, "manual");
        }
    }

    private void AppendHistoryLocked(string batchId, string kind, string? before, string? after,
        DateTimeOffset now, string source = "summary")
    {
        _db.Exec(
            """
            INSERT INTO mind_history(batch_id, kind, before_text, after_text, source, created_at)
            VALUES(@b, @k, @before, @after, @src, @at)
            """,
            ("@b", batchId),
            ("@k", kind),
            ("@before", before),
            ("@after", after),
            ("@src", source),
            ("@at", TimeUtil.Unix(now)));
        _db.Exec(
            "DELETE FROM mind_history WHERE id NOT IN (SELECT id FROM mind_history ORDER BY id DESC LIMIT 500)");
    }
}
