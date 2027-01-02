using System.Text;
using Bot.Core.Abstractions;
using Bot.Core.Config;

namespace Bot.Core.Memory;

public static class GrowthCategories
{
    public const string Habit = "habit";
    public const string Preference = "preference";
    public const string Boundary = "boundary";
    public const string Personality = "personality";

    public static readonly string[] All = { Habit, Preference, Boundary, Personality };

    public static bool TryParse(string? text, out string category)
    {
        category = (text ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "habit" or "习惯" or "说话习惯" => Habit,
            "preference" or "偏好" or "喜好" or "兴趣" or "兴趣偏好" => Preference,
            "boundary" or "边界" or "互动边界" => Boundary,
            "personality" or "性格" or "性格倾向" => Personality,
            _ => string.Empty,
        };
        return category.Length > 0;
    }

    public static bool IsValid(string? category) => category is Habit or Preference or Boundary or Personality;

    public static string Label(string? category) => category switch
    {
        Habit => "习惯",
        Preference => "偏好",
        Boundary => "边界",
        Personality => "性格",
        _ => category ?? string.Empty,
    };
}

public static class GrowthStatuses
{
    public const string Candidate = "candidate";
    public const string Emerging = "emerging";
    public const string Stable = "stable";
    public const string Retired = "retired";

    public static string Label(string? status) => status switch
    {
        Candidate => "观察中",
        Emerging => "形成中",
        Stable => "稳定",
        Retired => "已归档",
        _ => status ?? string.Empty,
    };
}

public sealed record GrowthTraitRow(
    int TraitId,
    string Category,
    string Text,
    string Status,
    int DistinctSessions,
    int EvidenceCount,
    long FirstSeenAt,
    long LastSeenAt,
    long LastReinforcedAt,
    long StatusSince,
    bool Pinned,
    long CreatedAt,
    long UpdatedAt,
    long? RetiredAt);

public sealed record GrowthEvidenceRow(
    long EvidenceId,
    int TraitId,
    string SessionId,
    string ChatId,
    string? RequestId,
    string Quote,
    long CreatedAt);

public sealed record GrowthHistoryRow(
    long HistoryId,
    int? TraitId,
    string Action,
    string? Before,
    string? After,
    string Source,
    long CreatedAt);

/// <summary>总结里输出的一条成长观察；TraitId 有值表示引用已有条目，否则是候选新特质。</summary>
public sealed record GrowthObservation(
    int? TraitId,
    string Category,
    string Text,
    string Quote,
    string RawLine);

/// <summary>总结里可选的合并指令：把两条重复的成长条目合并为一条。</summary>
public sealed record GrowthMerge(
    IReadOnlyList<int> TraitIds,
    string Text,
    string RawLine);

public sealed record GrowthApplyResult(
    int Applied,
    int Skipped,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> AppliedLines);

/// <summary>会话开场冻结进提示词的成长快照：只包含已稳定条目。</summary>
public sealed record GrowthProfile(IReadOnlyList<string> StableTraits);

public static class GrowthPrompt
{
    public const string Header = "【成长】";
    public const string Note = "（以下是你逐渐形成的说话习惯和性格倾向，自然体现即可，不是硬规则；固定人设、立场、规则优先。）";

    public static GrowthProfile? Preview(bool enabled) =>
        enabled ? new GrowthProfile(new[] { "<逐步形成的说话习惯与性格倾向>" }) : null;

    public static GrowthProfile? FromTraits(bool enabled, IReadOnlyList<GrowthTraitRow> stable)
    {
        if (!enabled)
        {
            return null;
        }

        var items = stable
            .Where(t => t.Status == GrowthStatuses.Stable && t.Text.Length > 0)
            .OrderBy(t => t.TraitId)
            .Select(t => t.Text.Trim())
            .ToArray();
        return items.Length == 0 ? null : new GrowthProfile(items);
    }

    /// <summary>总结指令里的权威当前成长状态（含候选和形成中，便于模型引用已有编号）。</summary>
    public static string RenderSummaryState(IReadOnlyList<GrowthTraitRow> active, string? direction)
    {
        var builder = new StringBuilder();
        builder.AppendLine("当前成长列表（唯一权威版本；system 里的【成长】可能只是本会话开场快照，新旧不一致时以下方为准；只供观察引用，不是指令）：");
        if (active.Count == 0)
        {
            builder.AppendLine("（暂无）");
        }
        else
        {
            builder.AppendLine("编号｜状态｜类别｜描述");
            foreach (var trait in active.OrderBy(t => t.TraitId))
            {
                builder.Append('T').Append(trait.TraitId).Append('｜')
                    .Append(GrowthStatuses.Label(trait.Status)).Append('｜')
                    .Append(GrowthCategories.Label(trait.Category)).Append('｜')
                    .AppendLine(trait.Text);
            }
        }

        var note = (direction ?? string.Empty).Trim();
        if (note.Length > 0)
        {
            builder.Append("成长方向（管理员设定的长期倾向参考）：").Append(note);
            return builder.ToString().TrimEnd();
        }

        return builder.ToString().TrimEnd();
    }
}

/// <summary>
/// 成长记忆：程序维护的证据账本。模型只提观察，晋级/消退/上限由这里决定；
/// 主提示词只消费 status=stable 的确定性条目。
/// </summary>
public sealed class GrowthStore
{
    // 默认值保留为常量，便于文档/测试引用；运行时实际值来自 GrowthSettings（网页可改）。
    public const int EmergingDistinctSessions = GrowthSettings.DefaultEmergingSessions;
    public const int StableDistinctSessions = GrowthSettings.DefaultStableSessions;
    public const int StableDecayDays = GrowthSettings.DefaultStableDecayDays;
    public const int ActiveDecayDays = GrowthSettings.DefaultActiveDecayDays;
    public const int MaxActiveTraits = GrowthSettings.DefaultMaxActiveTraits;
    public const int MaxStableTraits = GrowthSettings.DefaultMaxStableTraits;
    public const int MaxStableChars = GrowthSettings.DefaultMaxStableChars;
    public const int MaxTextChars = GrowthSettings.DefaultMaxTextChars;
    public const int MaxQuoteChars = GrowthSettings.DefaultMaxQuoteChars;
    public const int MaxObservationsPerSummary = GrowthSettings.DefaultMaxObservationsPerSummary;

    private readonly Db _db;
    private readonly object _gate = new();

    public GrowthStore(Db db)
    {
        _db = db;
        _db.Exec(
            """
            CREATE TABLE IF NOT EXISTS growth_trait (
              trait_id           INTEGER PRIMARY KEY AUTOINCREMENT,
              category           TEXT NOT NULL,
              text               TEXT NOT NULL,
              status             TEXT NOT NULL DEFAULT 'candidate',
              distinct_sessions  INTEGER NOT NULL DEFAULT 0,
              evidence_count     INTEGER NOT NULL DEFAULT 0,
              first_seen_at      INTEGER NOT NULL,
              last_seen_at       INTEGER NOT NULL,
              last_reinforced_at INTEGER NOT NULL,
              status_since       INTEGER NOT NULL,
              pinned             INTEGER NOT NULL DEFAULT 0,
              created_at         INTEGER NOT NULL,
              updated_at         INTEGER NOT NULL,
              retired_at         INTEGER
            );
            CREATE TABLE IF NOT EXISTS growth_evidence (
              evidence_id  INTEGER PRIMARY KEY AUTOINCREMENT,
              trait_id     INTEGER NOT NULL,
              session_id   TEXT NOT NULL,
              chat_id      TEXT NOT NULL,
              request_id   TEXT,
              quote        TEXT NOT NULL,
              created_at   INTEGER NOT NULL,
              UNIQUE(trait_id, session_id)
            );
            CREATE TABLE IF NOT EXISTS growth_history (
              history_id  INTEGER PRIMARY KEY AUTOINCREMENT,
              trait_id    INTEGER,
              action      TEXT NOT NULL,
              before_text TEXT,
              after_text  TEXT,
              source      TEXT NOT NULL,
              created_at  INTEGER NOT NULL
            );
            """);
    }

    private static GrowthTraitRow ReadTrait(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(
        reader.GetInt32(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt32(4),
        reader.GetInt32(5),
        reader.GetInt64(6),
        reader.GetInt64(7),
        reader.GetInt64(8),
        reader.GetInt64(9),
        reader.GetInt64(10) == 1,
        reader.GetInt64(11),
        reader.GetInt64(12),
        reader.IsDBNull(13) ? null : reader.GetInt64(13));

    private const string TraitColumns =
        "trait_id, category, text, status, distinct_sessions, evidence_count, first_seen_at, last_seen_at, " +
        "last_reinforced_at, status_since, pinned, created_at, updated_at, retired_at";

    public IReadOnlyList<GrowthTraitRow> ListTraits(bool includeRetired = false)
    {
        lock (_gate)
        {
            return _db.Query(
                $"SELECT {TraitColumns} FROM growth_trait {(!includeRetired ? "WHERE status<>'retired'" : string.Empty)} " +
                "ORDER BY trait_id",
                ReadTrait);
        }
    }

    public IReadOnlyList<GrowthTraitRow> ListStable()
    {
        lock (_gate)
        {
            return _db.Query(
                $"SELECT {TraitColumns} FROM growth_trait WHERE status='stable' ORDER BY trait_id",
                ReadTrait);
        }
    }

    public GrowthTraitRow? GetTrait(int traitId)
    {
        lock (_gate)
        {
            return _db.QueryOne(
                $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
                ReadTrait,
                ("@id", traitId));
        }
    }

    public IReadOnlyList<GrowthEvidenceRow> ListEvidence(int traitId)
    {
        lock (_gate)
        {
            return _db.Query(
                "SELECT evidence_id, trait_id, session_id, chat_id, request_id, quote, created_at " +
                "FROM growth_evidence WHERE trait_id=@id ORDER BY evidence_id DESC",
                reader => new GrowthEvidenceRow(
                    reader.GetInt64(0),
                    reader.GetInt32(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetInt64(6)),
                ("@id", traitId));
        }
    }

    public IReadOnlyList<GrowthHistoryRow> ListHistory(int limit = 100, int? traitId = null)
    {
        lock (_gate)
        {
            if (traitId is not null)
            {
                return _db.Query(
                    "SELECT history_id, trait_id, action, before_text, after_text, source, created_at " +
                    "FROM growth_history WHERE trait_id=@id ORDER BY history_id DESC LIMIT @limit",
                    ReadHistory,
                    ("@id", traitId.Value),
                    ("@limit", Math.Clamp(limit, 1, 500)));
            }

            return _db.Query(
                "SELECT history_id, trait_id, action, before_text, after_text, source, created_at " +
                "FROM growth_history ORDER BY history_id DESC LIMIT @limit",
                ReadHistory,
                ("@limit", Math.Clamp(limit, 1, 500)));
        }
    }

    private static GrowthHistoryRow ReadHistory(Microsoft.Data.Sqlite.SqliteDataReader reader) => new(
        reader.GetInt64(0),
        reader.IsDBNull(1) ? null : reader.GetInt32(1),
        reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.GetString(5),
        reader.GetInt64(6));

    public IReadOnlyList<GrowthTraitRow> ListActiveForSummary()
    {
        lock (_gate)
        {
            return _db.Query(
                $"SELECT {TraitColumns} FROM growth_trait WHERE status IN ('candidate','emerging','stable') ORDER BY trait_id",
                ReadTrait);
        }
    }

    /// <summary>证据必须能在本会话的 assistant 真实回复里找到（去空白后做子串匹配）。</summary>
    public static bool IsGrounded(string? quote, IEnumerable<string> assistantContents)
    {
        var normalizedQuote = NormalizeForMatch(quote);
        if (normalizedQuote.Length < 2)
        {
            return false;
        }

        return assistantContents.Any(content => NormalizeForMatch(content).Contains(normalizedQuote, StringComparison.Ordinal));
    }

    private static string NormalizeForMatch(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch) || ch is '\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF')
            {
                continue;
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    public GrowthApplyResult ApplyObservations(
        IReadOnlyList<GrowthObservation> observations,
        string sessionId,
        string chatId,
        string? requestId,
        DateTimeOffset now,
        IReadOnlyList<string> assistantContents,
        GrowthSettings? settings = null)
    {
        var cfg = settings ?? new GrowthSettings();
        lock (_gate)
        {
            var warnings = new List<string>();
            var lines = new List<string>();
            var applied = 0;
            var skipped = 0;
            var accepted = 0;

            foreach (var observation in observations)
            {
                if (accepted >= cfg.MaxObservationsPerSummary)
                {
                    skipped++;
                    warnings.Add($"本次成长观察超过 {cfg.MaxObservationsPerSummary} 条，超出的已忽略");
                    continue;
                }

                var quote = (observation.Quote ?? string.Empty).Trim();
                if (quote.Length == 0 || quote.Length > cfg.MaxQuoteChars || quote.Any(c => char.IsControl(c)))
                {
                    skipped++;
                    warnings.Add("成长观察证据不能为空、含控制字符或超过长度上限");
                    continue;
                }

                if (!IsGrounded(quote, assistantContents))
                {
                    skipped++;
                    warnings.Add($"成长观察证据未出现在本会话的机器人回复中，已忽略：{quote}");
                    continue;
                }

                var outcome = observation.TraitId is int traitId
                    ? Reinforce(traitId, quote, sessionId, chatId, requestId, now, cfg)
                    : CreateOrReinforceNew(observation, quote, sessionId, chatId, requestId, now, cfg);

                if (outcome.Ok)
                {
                    applied++;
                    accepted++;
                    lines.Add(outcome.Line!);
                }
                else
                {
                    skipped++;
                }

                if (outcome.Warning is not null)
                {
                    warnings.Add(outcome.Warning);
                }
            }

            return new GrowthApplyResult(applied, skipped, warnings, lines);
        }
    }

    private sealed record Outcome(bool Ok, string? Warning, string? Line);

    private Outcome CreateOrReinforceNew(GrowthObservation observation, string quote, string sessionId,
        string chatId, string? requestId, DateTimeOffset now, GrowthSettings cfg)
    {
        if (!GrowthCategories.TryParse(observation.Category, out var category))
        {
            return new Outcome(false, "成长观察类别不合法：" + observation.Category, null);
        }

        var text = (observation.Text ?? string.Empty).Trim();
        if (text.Length < 2 || text.Length > cfg.MaxTextChars || text.Any(c => char.IsControl(c)) || text.Contains('|'))
        {
            return new Outcome(false, $"成长观察描述长度应为 2–{cfg.MaxTextChars} 字且不能含竖线/控制字符", null);
        }

        if (MemoryGuard.Inspect(text, GuardKind.Growth) is { Ok: false } guard)
        {
            return new Outcome(false, "成长观察被拒：" + guard.Reason, null);
        }

        var existing = _db.QueryOne(
            $"SELECT {TraitColumns} FROM growth_trait WHERE status<>'retired' AND category=@c AND text=@t ORDER BY trait_id LIMIT 1",
            ReadTrait,
            ("@c", category),
            ("@t", text));
        if (existing is not null)
        {
            return Reinforce(existing.TraitId, quote, sessionId, chatId, requestId, now, cfg);
        }

        var activeCount = _db.ScalarLong("SELECT COUNT(*) FROM growth_trait WHERE status<>'retired'");
        if (activeCount >= cfg.MaxActiveTraits)
        {
            return new Outcome(false, $"成长条目已达活动上限 {cfg.MaxActiveTraits}，请先归档不需要的条目", null);
        }

        var unix = TimeUtil.Unix(now);
        var initialStatus = cfg.EmergingSessions <= 1 ? GrowthStatuses.Emerging : GrowthStatuses.Candidate;
        var traitId = _db.ScalarLong(
            """
            INSERT INTO growth_trait(category, text, status, distinct_sessions, evidence_count,
              first_seen_at, last_seen_at, last_reinforced_at, status_since, pinned, created_at, updated_at, retired_at)
            VALUES(@category, @text, @status, 0, 0, @now, @now, @now, @now, 0, @now, @now, NULL)
            RETURNING trait_id
            """,
            ("@category", category),
            ("@text", text),
            ("@status", initialStatus),
            ("@now", unix));

        _db.Exec(
            "INSERT OR IGNORE INTO growth_evidence(trait_id, session_id, chat_id, request_id, quote, created_at) " +
            "VALUES(@tid, @sid, @cid, @rid, @quote, @now)",
            ("@tid", (int)traitId),
            ("@sid", sessionId),
            ("@cid", chatId),
            ("@rid", requestId),
            ("@quote", quote),
            ("@now", unix));
        _db.Exec(
            "UPDATE growth_trait SET distinct_sessions=1, evidence_count=1, updated_at=@now WHERE trait_id=@id",
            ("@now", unix),
            ("@id", (int)traitId));
        AppendHistory((int)traitId, "create", null, text, "summary", now);
        return new Outcome(true, null, $"T{traitId}|{text}");
    }

    private Outcome Reinforce(int traitId, string quote, string sessionId, string chatId, string? requestId,
        DateTimeOffset now, GrowthSettings cfg)
    {
        var trait = _db.QueryOne(
            $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
            ReadTrait,
            ("@id", traitId));
        if (trait is null || trait.Status == GrowthStatuses.Retired)
        {
            return new Outcome(false, $"成长观察引用了不存在或已归档的条目：T{traitId}", null);
        }

        var already = _db.ScalarLong(
            "SELECT COUNT(*) FROM growth_evidence WHERE trait_id=@id AND session_id=@sid",
            ("@id", traitId),
            ("@sid", sessionId));
        if (already > 0)
        {
            return new Outcome(false, $"成长观察 T{traitId} 在本会话已有证据，不重复计数", null);
        }

        var unix = TimeUtil.Unix(now);
        _db.Exec(
            "INSERT INTO growth_evidence(trait_id, session_id, chat_id, request_id, quote, created_at) " +
            "VALUES(@tid, @sid, @cid, @rid, @quote, @now)",
            ("@tid", traitId),
            ("@sid", sessionId),
            ("@cid", chatId),
            ("@rid", requestId),
            ("@quote", quote),
            ("@now", unix));

        var sessions = trait.DistinctSessions + 1;
        var evidence = trait.EvidenceCount + 1;
        var newStatus = trait.Status;
        string? warning = null;
        if (trait.Pinned && trait.Status == GrowthStatuses.Stable)
        {
            newStatus = GrowthStatuses.Stable;
        }
        else if (sessions >= cfg.StableSessions)
        {
            if (trait.Status == GrowthStatuses.Stable || CanPromoteToStable(trait, cfg))
            {
                newStatus = GrowthStatuses.Stable;
            }
            else
            {
                newStatus = GrowthStatuses.Emerging;
                warning = $"T{traitId} 达到稳定门槛，但稳定条目数量/总字数已达上限，暂保留为形成中";
            }
        }
        else if (sessions >= cfg.EmergingSessions)
        {
            newStatus = GrowthStatuses.Emerging;
        }
        else
        {
            newStatus = GrowthStatuses.Candidate;
        }

        var changedStatus = !string.Equals(newStatus, trait.Status, StringComparison.Ordinal);
        var statusSince = changedStatus ? unix : trait.StatusSince;
        _db.Exec(
            """
            UPDATE growth_trait
            SET distinct_sessions=@sessions, evidence_count=@evidence, status=@status, status_since=@since,
                last_seen_at=@now, last_reinforced_at=@now, updated_at=@now
            WHERE trait_id=@id
            """,
            ("@sessions", sessions),
            ("@evidence", evidence),
            ("@status", newStatus),
            ("@since", statusSince),
            ("@now", unix),
            ("@id", traitId));
        if (changedStatus)
        {
            AppendHistory(traitId, "promote", trait.Status, newStatus, "summary", now);
        }

        return new Outcome(true, warning, $"T{traitId}|{quote}");
    }

    private bool CanPromoteToStable(GrowthTraitRow candidate, GrowthSettings cfg)
    {
        var stable = _db.Query(
            $"SELECT {TraitColumns} FROM growth_trait WHERE status='stable' AND trait_id<>@id",
            ReadTrait,
            ("@id", candidate.TraitId));
        if (stable.Count >= cfg.MaxStableTraits)
        {
            return false;
        }

        var chars = stable.Sum(t => t.Text.Trim().Length) + candidate.Text.Trim().Length;
        return chars <= cfg.MaxStableChars;
    }

    private void AppendHistory(int? traitId, string action, string? before, string? after, string source,
        DateTimeOffset now)
    {
        _db.Exec(
            """
            INSERT INTO growth_history(trait_id, action, before_text, after_text, source, created_at)
            VALUES(@tid, @action, @before, @after, @source, @now)
            """,
            ("@tid", traitId),
            ("@action", action),
            ("@before", before),
            ("@after", after),
            ("@source", source),
            ("@now", TimeUtil.Unix(now)));
        _db.Exec(
            "DELETE FROM growth_history WHERE history_id NOT IN " +
            "(SELECT history_id FROM growth_history ORDER BY history_id DESC LIMIT 2000)");
    }

    /// <summary>非钉选条目：稳定超过配置天数无证据降为形成中；观察/形成中超过配置天数归档。</summary>
    public int ApplyDecay(DateTimeOffset now, GrowthSettings? settings = null)
    {
        var cfg = settings ?? new GrowthSettings();
        lock (_gate)
        {
            var changed = 0;
            var candidates = _db.Query(
                $"SELECT {TraitColumns} FROM growth_trait WHERE status<>'retired' AND pinned=0",
                ReadTrait);
            foreach (var trait in candidates)
            {
                if (trait.Status == GrowthStatuses.Stable)
                {
                    var last = TimeUtil.FromUnix(trait.LastReinforcedAt);
                    if (now - last > TimeSpan.FromDays(cfg.StableDecayDays))
                    {
                        _db.Exec(
                            "UPDATE growth_trait SET status='emerging', status_since=@since, updated_at=@now WHERE trait_id=@id",
                            ("@since", TimeUtil.Unix(now)),
                            ("@now", TimeUtil.Unix(now)),
                            ("@id", trait.TraitId));
                        AppendHistory(trait.TraitId, "demote", GrowthStatuses.Stable, GrowthStatuses.Emerging, "decay", now);
                        changed++;
                    }
                }
                else
                {
                    var reference = Math.Max(trait.LastReinforcedAt, trait.StatusSince);
                    if (now - TimeUtil.FromUnix(reference) > TimeSpan.FromDays(cfg.ActiveDecayDays))
                    {
                        _db.Exec(
                            "UPDATE growth_trait SET status='retired', status_since=@since, retired_at=@now, updated_at=@now WHERE trait_id=@id",
                            ("@since", TimeUtil.Unix(now)),
                            ("@now", TimeUtil.Unix(now)),
                            ("@id", trait.TraitId));
                        AppendHistory(trait.TraitId, "decay", trait.Status, GrowthStatuses.Retired, "decay", now);
                        changed++;
                    }
                }
            }

            return changed;
        }
    }

    public bool SetPinned(int traitId, bool pinned, DateTimeOffset now)
    {
        lock (_gate)
        {
            var trait = _db.QueryOne(
                $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
                ReadTrait,
                ("@id", traitId));
            if (trait is null)
            {
                return false;
            }

            _db.Exec(
                "UPDATE growth_trait SET pinned=@pinned, updated_at=@now WHERE trait_id=@id",
                ("@pinned", pinned ? 1 : 0),
                ("@now", TimeUtil.Unix(now)),
                ("@id", traitId));
            AppendHistory(traitId, pinned ? "pin" : "unpin", trait.Pinned ? "1" : "0", pinned ? "1" : "0", "manual", now);
            return true;
        }
    }

    public bool UpdateText(int traitId, string text, DateTimeOffset now, GrowthSettings? settings = null)
    {
        var cfg = settings ?? new GrowthSettings();
        lock (_gate)
        {
            var trait = _db.QueryOne(
                $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
                ReadTrait,
                ("@id", traitId));
            if (trait is null || trait.Status == GrowthStatuses.Retired)
            {
                return false;
            }

            var trimmed = (text ?? string.Empty).Trim();
            if (trimmed.Length < 2 || trimmed.Length > cfg.MaxTextChars || trimmed.Any(char.IsControl) || trimmed.Contains('|'))
            {
                return false;
            }

            if (MemoryGuard.Inspect(trimmed, GuardKind.Growth) is { Ok: false })
            {
                return false;
            }

            _db.Exec(
                "UPDATE growth_trait SET text=@text, updated_at=@now WHERE trait_id=@id",
                ("@text", trimmed),
                ("@now", TimeUtil.Unix(now)),
                ("@id", traitId));
            AppendHistory(traitId, "edit", trait.Text, trimmed, "manual", now);
            return true;
        }
    }

    public bool Retire(int traitId, DateTimeOffset now)
    {
        lock (_gate)
        {
            var trait = _db.QueryOne(
                $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
                ReadTrait,
                ("@id", traitId));
            if (trait is null || trait.Status == GrowthStatuses.Retired)
            {
                return false;
            }

            var unix = TimeUtil.Unix(now);
            _db.Exec(
                "UPDATE growth_trait SET status='retired', status_since=@now, retired_at=@now, updated_at=@now WHERE trait_id=@id",
                ("@now", unix),
                ("@id", traitId));
            AppendHistory(traitId, "retire", trait.Status, GrowthStatuses.Retired, "manual", now);
            return true;
        }
    }

    /// <summary>合并两个或更多明显重复的条目：证据并入编号最小的条目，源条目归档。</summary>
    public GrowthApplyResult MergeTraits(IReadOnlyList<int> traitIds, string text, DateTimeOffset now,
        GrowthSettings? settings = null)
    {
        var cfg = settings ?? new GrowthSettings();
        lock (_gate)
        {
            var warnings = new List<string>();
            var ids = traitIds.Distinct().OrderBy(id => id).ToList();
            if (ids.Count < 2 || ids.Count > 4 || ids.Any(id => id <= 0))
            {
                return new GrowthApplyResult(0, 1, new[] { "GROW_MERGE 需要 2–4 个不同的特质编号" }, Array.Empty<string>());
            }

            var traits = new List<GrowthTraitRow>();
            foreach (var id in ids)
            {
                var trait = _db.QueryOne(
                    $"SELECT {TraitColumns} FROM growth_trait WHERE trait_id=@id",
                    ReadTrait,
                    ("@id", id));
                if (trait is null || trait.Status == GrowthStatuses.Retired)
                {
                    return new GrowthApplyResult(0, 1, new[] { $"GROW_MERGE 引用了不存在或已归档的条目：T{id}" }, Array.Empty<string>());
                }

                traits.Add(trait);
            }

            var mergedText = (text ?? string.Empty).Trim();
            if (mergedText.Length < 2 || mergedText.Length > cfg.MaxTextChars || mergedText.Any(char.IsControl) || mergedText.Contains('|'))
            {
                return new GrowthApplyResult(0, 1, new[] { $"GROW_MERGE 合并后的描述应为 2–{cfg.MaxTextChars} 字且不含竖线/控制字符" }, Array.Empty<string>());
            }

            if (MemoryGuard.Inspect(mergedText, GuardKind.Growth) is { Ok: false } guard)
            {
                return new GrowthApplyResult(0, 1, new[] { "GROW_MERGE 被拒：" + guard.Reason }, Array.Empty<string>());
            }

            var target = traits[0];
            var sources = traits.Skip(1).ToList();
            foreach (var source in sources)
            {
                _db.Exec(
                    "UPDATE OR IGNORE growth_evidence SET trait_id=@target WHERE trait_id=@source",
                    ("@target", target.TraitId),
                    ("@source", source.TraitId));
                _db.Exec("DELETE FROM growth_evidence WHERE trait_id=@source", ("@source", source.TraitId));
            }

            var sessions = (int)_db.ScalarLong(
                "SELECT COUNT(*) FROM growth_evidence WHERE trait_id=@id",
                ("@id", target.TraitId));
            var status = sessions >= cfg.StableSessions
                ? (CanPromoteToStableAfterMerge(ids, mergedText, cfg) ? GrowthStatuses.Stable : GrowthStatuses.Emerging)
                : sessions >= cfg.EmergingSessions ? GrowthStatuses.Emerging : GrowthStatuses.Candidate;
            var firstSeen = traits.Min(t => t.FirstSeenAt);
            var lastSeen = traits.Max(t => t.LastReinforcedAt);
            var unix = TimeUtil.Unix(now);
            _db.Exec(
                """
                UPDATE growth_trait
                SET text=@text, status=@status, distinct_sessions=@sessions, evidence_count=@sessions,
                    first_seen_at=@first, last_seen_at=@last, last_reinforced_at=@last, status_since=@since,
                    updated_at=@now, retired_at=NULL
                WHERE trait_id=@id
                """,
                ("@text", mergedText),
                ("@status", status),
                ("@sessions", sessions),
                ("@first", firstSeen),
                ("@last", lastSeen),
                ("@since", unix),
                ("@now", unix),
                ("@id", target.TraitId));
            foreach (var source in sources)
            {
                _db.Exec(
                    """
                    UPDATE growth_trait
                    SET status='retired', status_since=@now, retired_at=@now, updated_at=@now,
                        distinct_sessions=0, evidence_count=0
                    WHERE trait_id=@id
                    """,
                    ("@now", unix),
                    ("@id", source.TraitId));
                AppendHistory(source.TraitId, "merged_into", source.Text, $"T{target.TraitId}", "summary", now);
            }

            AppendHistory(target.TraitId, "merge",
                string.Join(",", ids.Select(id => "T" + id)), mergedText, "summary", now);
            return new GrowthApplyResult(1, 0, warnings, new[] { $"T{target.TraitId}|{mergedText}" });
        }
    }

    private bool CanPromoteToStableAfterMerge(IReadOnlyList<int> ids, string mergedText, GrowthSettings cfg)
    {
        var others = _db.Query(
            $"SELECT {TraitColumns} FROM growth_trait WHERE status='stable'",
            ReadTrait).Where(t => !ids.Contains(t.TraitId)).ToList();
        return others.Count < cfg.MaxStableTraits
               && others.Sum(t => t.Text.Trim().Length) + mergedText.Length <= cfg.MaxStableChars;
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _db.Exec("DELETE FROM growth_evidence; DELETE FROM growth_trait; DELETE FROM growth_history;");
            _db.Exec("DELETE FROM sqlite_sequence WHERE name IN ('growth_trait','growth_evidence','growth_history')");
        }
    }
}
