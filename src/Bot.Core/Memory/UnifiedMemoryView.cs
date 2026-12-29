using System.Text;
using Bot.Core.Config;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bot.Core.Memory;

/// <summary>逻辑人物在某个原始库中的位置。只在内部用于管理操作，不出现在提示词或记忆页。</summary>
public sealed record PersonMemoryRef(string Source, int PersonId, string OpenId);

public sealed record UnifiedPersonRecord(PersonRow Person, IReadOnlyList<PersonMemoryRef> Records);

public sealed record UnifiedEventRecord(EventRow Event, long LocalEventId, long OtherEventId);

/// <summary>
/// 两个原始库的同名人物合并视图。原始库仍分别保存、分别写入；这里只做读取时的规范化、
/// 人物字段合成和关联事件汇总。对象不落盘，也不修改另一库（明确的忘记操作除外）。
/// 另一库使用独立只读 Db；所有合并都在应用层做，不跨库 ATTACH/JOIN。
/// </summary>
public sealed class UnifiedMemoryView : IDisposable
{
    public const int VirtualPersonOffset = 1_000_000_000;
    public const long VirtualEventOffset = 1L << 40;

    private readonly Db _local;
    private readonly IdentityService _identity;
    private readonly EventStore _localEvents;
    private readonly RetrievalService _retrieval;
    private readonly ConfigService _config;
    private readonly IClock _clock;
    private readonly ILogger _log;
    private readonly Db? _other;
    private readonly EventStore? _otherEvents;
    private readonly string? _otherPath;
    private readonly object _writeGate = new();
    private volatile bool _enabled;
    private long _version;

    public UnifiedMemoryView(
        Db local,
        IdentityService identity,
        EventStore localEvents,
        RetrievalService retrieval,
        ConfigService config,
        IClock clock,
        Db? other = null,
        bool enabled = true,
        ILogger<UnifiedMemoryView>? log = null)
    {
        _local = local;
        _identity = identity;
        _localEvents = localEvents;
        _retrieval = retrieval;
        _config = config;
        _clock = clock;
        _other = other;
        _otherPath = other?.Path;
        _otherEvents = other is null ? null : new EventStore(other, clock, new MemoryOpLog(other));
        _enabled = enabled && other is not null;
        _log = log ?? NullLogger<UnifiedMemoryView>.Instance;
        _identity.NameChanged += OnLocalNameChanged;
    }

    public bool Enabled
    {
        get => _enabled && _other is not null;
        set
        {
            if (_enabled != value)
            {
                _enabled = value;
                Interlocked.Increment(ref _version);
            }
        }
    }

    public bool HasOther => _other is not null;

    public string? OtherDatabasePath => _otherPath;

    public string Fingerprint => $"merge={(_enabled && _other is not null ? 1 : 0)};v={Interlocked.Read(ref _version)}";

    /// <summary>NFKC + 去首尾空白 + 不区分大小写。用于跨库同名匹配和合并文本去重。</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        return name.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
    }

    private IReadOnlyList<PersonRow> OtherActivePersons() =>
        _other is null
            ? Array.Empty<PersonRow>()
            : _other.Query(
                $"SELECT {PersonSql.Columns} FROM person p WHERE p.status='active' ORDER BY p.person_id",
                PersonSql.Map);

    private static IReadOnlyList<PersonRow> MergeRows(IReadOnlyList<PersonRow> rows)
    {
        if (rows.Count == 0)
        {
            return Array.Empty<PersonRow>();
        }

        var primary = rows[0];
        string Join(Func<PersonRow, string> get)
        {
            var parts = rows.Select(get).Select(v => v.Trim()).Where(v => v.Length > 0)
                .Distinct(StringComparer.Ordinal).ToArray();
            return string.Join("；", parts);
        }

        var firstSeen = rows.Select(r => r.FirstSeenAt).Where(v => v.HasValue).Min();
        var createdAt = rows.Min(r => r.CreatedAt);
        var updatedAt = rows.Max(r => r.UpdatedAt);
        return new[]
        {
            primary with
            {
                Name = rows.Select(r => r.Name.Trim()).FirstOrDefault(v => v.Length > 0) ?? primary.Name,
                DisplayLabel = rows.Select(r => r.DisplayLabel.Trim()).FirstOrDefault(v => v.Length > 0) ?? primary.DisplayLabel,
                Personality = Join(r => r.Personality),
                Evaluation = Join(r => r.Evaluation),
                MemoryText = Join(r => r.MemoryText),
                Importance = rows.Max(r => r.Importance),
                Pinned = rows.Any(r => r.Pinned),
                MsgCount = rows.Sum(r => r.MsgCount),
                FirstSeenAt = firstSeen,
                CreatedAt = createdAt,
                UpdatedAt = updatedAt,
            }
        };
    }

    /// <summary>
    /// 运行时只合并当前库已经解析出的人：保留其 person_id/open_id 作为路由键，只把另一库同名者的
    /// 资料合成进来。不会凭空把只有另一库才有的号码塞给当前适配器用于发送。
    /// </summary>
    public IReadOnlyList<PersonRow> MergeForRuntime(IReadOnlyList<PersonRow> localRows)
    {
        if (!Enabled || localRows.Count == 0)
        {
            return localRows;
        }

        var otherByName = new Dictionary<string, PersonRow>(StringComparer.Ordinal);
        foreach (var row in OtherActivePersons())
        {
            var key = NormalizeName(row.Name);
            if (key.Length > 0)
            {
                otherByName.TryAdd(key, row);
            }
        }

        var result = new List<PersonRow>(localRows.Count);
        foreach (var local in localRows)
        {
            var key = NormalizeName(local.Name);
            if (key.Length > 0 && otherByName.TryGetValue(key, out var other))
            {
                result.Add(MergeRows(new[] { local, other })[0]);
            }
            else
            {
                result.Add(local);
            }
        }

        return result;
    }

    public IReadOnlyList<UnifiedPersonRecord> MergedPersons()
    {
        var groups = new Dictionary<string, List<(bool Local, PersonRow Row)>>(StringComparer.Ordinal);
        var unnamed = new List<UnifiedPersonRecord>();
        var locals = _identity.ListActive(100_000);

        void Add(bool local, PersonRow row)
        {
            var key = NormalizeName(row.Name);
            if (key.Length == 0)
            {
                if (local)
                {
                    unnamed.Add(new UnifiedPersonRecord(row,
                        new[] { new PersonMemoryRef("local", row.PersonId, row.OpenId) }));
                }
                return;
            }

            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<(bool, PersonRow)>();
                groups[key] = list;
            }

            list.Add((local, row));
        }

        foreach (var row in locals)
        {
            Add(true, row);
        }

        if (Enabled)
        {
            foreach (var row in OtherActivePersons())
            {
                Add(false, row);
            }
        }

        var result = new List<UnifiedPersonRecord>(groups.Count + unnamed.Count);
        foreach (var group in groups.Values)
        {
            var ordered = group.OrderByDescending(x => x.Local).Select(x => x.Row).ToArray();
            var primary = ordered[0];
            if (!group.Any(x => x.Local))
            {
                primary = primary with { PersonId = VirtualPersonOffset + primary.PersonId };
            }

            var merged = MergeRows(ordered)[0] with { PersonId = primary.PersonId };
            var refs = group.Select(x => new PersonMemoryRef(
                x.Local ? "local" : "other", x.Row.PersonId, x.Row.OpenId)).ToArray();
            result.Add(new UnifiedPersonRecord(merged, refs));
        }

        result.AddRange(unnamed);
        return result.OrderByDescending(x => x.Person.UpdatedAt).ThenBy(x => x.Person.PersonId).ToArray();
    }

    public (int Total, IReadOnlyList<UnifiedPersonRecord> Items) PagePersons(int offset, int limit)
    {
        var all = MergedPersons();
        return (all.Count, all.Skip(offset).Take(limit).ToArray());
    }

    private static string EventFingerprint(EventRow e)
    {
        var detail = string.Join(' ', e.Detail.Normalize(NormalizationForm.FormKC)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim().ToLowerInvariant();
        var time = e.TimeNorm?.ToString() ?? e.TimeText.Trim().ToLowerInvariant();
        return time + "\u001F" + detail;
    }

    private EventRow ToVirtualEvent(EventRow other, IReadOnlyDictionary<int, int> map)
    {
        var mapped = other.PersonIds.Where(map.ContainsKey).Select(id => map[id]).Distinct().ToArray();
        return other with
        {
            EventId = VirtualEventOffset + other.EventId,
            PersonIds = mapped,
        };
    }

    public IReadOnlyList<UnifiedEventRecord> MergedEvents(string? query = null)
    {
        var result = _localEvents.LoadAllForView()
            .Select(e => new UnifiedEventRecord(e, e.EventId, 0)).ToList();
        if (!Enabled || _otherEvents is null)
        {
            return Filter(result, query);
        }

        var localByName = new Dictionary<string, PersonRow>(StringComparer.Ordinal);
        foreach (var row in _identity.ListActive(100_000))
        {
            var key = NormalizeName(row.Name);
            if (key.Length > 0)
            {
                localByName.TryAdd(key, row);
            }
        }

        var map = new Dictionary<int, int>();
        foreach (var other in OtherActivePersons())
        {
            var key = NormalizeName(other.Name);
            if (key.Length > 0 && localByName.TryGetValue(key, out var local))
            {
                map.TryAdd(other.PersonId, local.PersonId);
            }
        }

        if (map.Count > 0)
        {
            var seen = result.Select(x => EventFingerprint(x.Event)).ToHashSet(StringComparer.Ordinal);
            foreach (var e in _otherEvents.LoadAllForView())
            {
                if (!e.PersonIds.Any(map.ContainsKey))
                {
                    continue;
                }

                var virtualEvent = ToVirtualEvent(e, map);
                if (seen.Add(EventFingerprint(virtualEvent)))
                {
                    result.Add(new UnifiedEventRecord(virtualEvent, 0, e.EventId));
                }
            }
        }

        result = result.OrderByDescending(x => x.Event.CreatedAt).ThenByDescending(x => x.Event.EventId).ToList();
        return Filter(result, query);
    }

    /// <summary>
    /// 记忆页改事件类型。另一库只在明确的管理操作时临时可写打开并补迁移；
    /// 平时读取仍只读，未迁移的旧库按琐事展示。
    /// </summary>
    public bool SetEventKind(string source, long eventId, string kind)
    {
        if (!EventKinds.TryParse(kind, out var normalized))
        {
            throw new ArgumentException("事件类型只能是 trivia 或 important", nameof(kind));
        }

        lock (_writeGate)
        {
            if (string.Equals(source, "other", StringComparison.OrdinalIgnoreCase))
            {
                if (_otherPath is null)
                {
                    throw new InvalidOperationException("另一份事件库当前不可用");
                }

                using var db = new Db(_otherPath);
                db.Initialize();
                var store = new EventStore(db, _clock, new MemoryOpLog(db));
                return store.SetKind(eventId, normalized);
            }

            return _localEvents.SetKind(eventId, normalized);
        }
    }

    private static IReadOnlyList<UnifiedEventRecord> Filter(IReadOnlyList<UnifiedEventRecord> rows, string? query)
    {
        var q = query?.Trim() ?? string.Empty;
        if (q.Length == 0)
        {
            return rows;
        }

        return rows.Where(x => x.Event.Detail.Contains(q, StringComparison.OrdinalIgnoreCase)
                               || x.Event.Keywords.Any(w => w.Contains(q, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    public (int Total, IReadOnlyList<UnifiedEventRecord> Items) PageEvents(string? query, int offset, int limit)
    {
        var all = MergedEvents(query);
        return (all.Count, all.Skip(offset).Take(limit).ToArray());
    }

    /// <summary>
    /// 对话检索用：当前库事件沿用原群作用域；另一库只加入与当前相关人物同名者关联的有效事件。
    /// 两套 event_id 和 person_id 先重映射，再共用原评分和预算。
    /// </summary>
    public IReadOnlyList<RetrievedEvent> Retrieve(string chatId, string queryText, IReadOnlyList<PersonRow> involved,
        EffectiveConfig cfg)
    {
        var localIds = involved.Select(p => p.PersonId).ToArray();
        if (!Enabled || _other is null || _otherEvents is null || involved.Count == 0)
        {
            return _retrieval.Retrieve(chatId, queryText, localIds, cfg);
        }

        var localsByName = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var local in involved)
        {
            var key = NormalizeName(local.Name);
            if (key.Length > 0)
            {
                localsByName.TryAdd(key, local.PersonId);
            }
        }

        var map = new Dictionary<int, int>();
        foreach (var other in OtherActivePersons())
        {
            var key = NormalizeName(other.Name);
            if (key.Length > 0 && localsByName.TryGetValue(key, out var localId))
            {
                map[other.PersonId] = localId;
            }
        }

        if (map.Count == 0)
        {
            return _retrieval.Retrieve(chatId, queryText, localIds, cfg);
        }

        var combined = _localEvents.LoadActive(chatId).ToList();
        var seen = combined.Select(EventFingerprint).ToHashSet(StringComparer.Ordinal);
        foreach (var e in _otherEvents.LoadActiveForView())
        {
            if (!e.PersonIds.Any(map.ContainsKey))
            {
                continue;
            }

            var virtualEvent = ToVirtualEvent(e, map);
            if (seen.Add(EventFingerprint(virtualEvent)))
            {
                combined.Add(virtualEvent);
            }
        }

        return _retrieval.RetrieveFromCandidates(chatId, combined, queryText, localIds, cfg);
    }

    public static bool IsVirtualEvent(long eventId) => eventId >= VirtualEventOffset;

    /// <summary>明确针对逻辑人物的忘记：双方同名记录一起删除。另一库只在这项管理操作时临时可写打开。</summary>
    public int Forget(int key)
    {
        var record = MergedPersons().FirstOrDefault(x => x.Person.PersonId == key);
        if (record is null)
        {
            return 0;
        }

        lock (_writeGate)
        {
            var removed = 0;
            foreach (var item in record.Records)
            {
                try
                {
                    if (item.Source == "local")
                    {
                        removed += _identity.Forget(item.OpenId);
                    }
                    else if (_otherPath is not null)
                    {
                        using var db = new Db(_otherPath);
                        var identity = new IdentityService(db, _config, _clock, new MemoryOpLog(db));
                        removed += identity.Forget(item.OpenId);
                    }
                }
                catch (Exception ex)
                {
                    _log.LogError(ex, "跨来源忘记人物失败，目标 {Source}/{PersonId}", item.Source, item.PersonId);
                }
            }

            Interlocked.Increment(ref _version);
            return removed;
        }
    }

    private void OnLocalNameChanged(PersonRow oldRow, string newName, string source)
    {
        if (!Enabled || _otherPath is null || NormalizeName(oldRow.Name).Length == 0)
        {
            return;
        }

        lock (_writeGate)
        {
            try
            {
                using var db = new Db(_otherPath);
                var other = OtherActivePersons().FirstOrDefault(p =>
                    NormalizeName(p.Name) == NormalizeName(oldRow.Name));
                if (other is null || NormalizeName(other.Name) == NormalizeName(newName))
                {
                    return;
                }

                var identity = new IdentityService(db, _config, _clock, new MemoryOpLog(db));
                var result = identity.TryApplyName(other.PersonId, newName, source == "manual" ? "manual" : source);
                if (!result.Ok)
                {
                    _log.LogWarning("跨来源同步改名未完成：{Message}", result.Message);
                }
                else
                {
                    Interlocked.Increment(ref _version);
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "跨来源同步改名失败");
            }
        }
    }

    public void Dispose()
    {
        _identity.NameChanged -= OnLocalNameChanged;
        _other?.Dispose();
    }
}
