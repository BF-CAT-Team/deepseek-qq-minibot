using System.Text.Encodings.Web;
using System.Text.Json;
using Bot.Core.Memory;
using Bot.Core.Search;

namespace Bot.Core.Runtime;

/// <summary>工具流程里一次模型调用的实际用量。</summary>
public sealed record ToolUsageStage(
    int PromptTokens,
    int CacheHitTokens,
    int CacheMissTokens,
    int CompletionTokens,
    int LatencyMs,
    string? Model = null);

/// <summary>搜索触发、总结子对话、主对话最终回复三段的用量拆分。</summary>
public sealed record ToolTraceUsage(
    ToolUsageStage? Decision,
    ToolUsageStage? Summary,
    ToolUsageStage? Final,
    int InjectedTokens,
    int SearchCount,
    int SummaryMaxChars,
    string? SummaryModel);

/// <summary>一次工具调用的结果；没有调用工具时不会生成记录。旧库可能还留有 not_called 行，但会话详情会过滤掉。</summary>
public sealed record ToolTraceEntry(
    string SessionId,
    string ChatId,
    int Seq,
    int Attempt,
    string Tool,
    string Status,
    string Command,
    string Query,
    string? ErrorCode,
    string? ErrorMessage,
    int ResultCount,
    int? SearchLatencyMs,
    IReadOnlyList<WebSearchItem> Results,
    string ResultBlock,
    string SummaryPrompt,
    string SummaryText,
    string InjectedBlock,
    string? UsageJson,
    string FinalReply,
    long CreatedAt);

/// <summary>费用统计用：一条真正执行过的联网搜索的分段用量与时间。</summary>
public sealed record SearchTraceUsageRow(long CreatedAt, string Status, int Attempt, string? UsageJson);

/// <summary>数据库/网页展示用的工具调用记录。</summary>
public sealed record ToolTraceRow(
    long Id,
    string SessionId,
    string ChatId,
    string ChatName,
    int Seq,
    int Attempt,
    string Tool,
    string Status,
    string Command,
    string Query,
    string? ErrorCode,
    string? ErrorMessage,
    int ResultCount,
    int? SearchLatencyMs,
    string ResultsJson,
    string ResultBlock,
    string SummaryPrompt,
    string SummaryText,
    string InjectedBlock,
    string? UsageJson,
    string FinalReply,
    long CreatedAt);

/// <summary>
/// tool_trace 的读写。工具指令、原始搜索结果和总结子对话不进入主对话历史，但必须能回看：
/// 这里保存模型工具指令、查询词、原始结果、总结子对话输入输出、注入主对话的【联网搜索】块、
/// 最终回复，以及三段模型调用的 Token 明细。
/// </summary>
public sealed class ToolTraceStore
{
    private static readonly JsonSerializerOptions ResultsJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Db _db;

    public ToolTraceStore(Db db) => _db = db;

    public void Record(ToolTraceEntry entry)
    {
        _db.Exec(
            """
            INSERT INTO tool_trace(
              session_id, chat_id, seq, attempt, tool, status, command, query, error_code, error_message,
              result_count, search_latency_ms, results_json, result_block, summary_prompt, summary_text,
              injected_block, usage_json, final_reply, created_at)
            VALUES(@sid, @cid, @seq, @attempt, @tool, @status, @cmd, @query, @ec, @em,
                   @rc, @lat, @rj, @rb, @sp, @st, @ib, @uj, @fr, @at)
            """,
            ("@sid", entry.SessionId),
            ("@cid", entry.ChatId),
            ("@seq", entry.Seq),
            ("@attempt", entry.Attempt),
            ("@tool", entry.Tool),
            ("@status", entry.Status),
            ("@cmd", entry.Command),
            ("@query", entry.Query),
            ("@ec", entry.ErrorCode),
            ("@em", entry.ErrorMessage),
            ("@rc", entry.ResultCount),
            ("@lat", entry.SearchLatencyMs),
            ("@rj", JsonSerializer.Serialize(entry.Results, ResultsJsonOptions)),
            ("@rb", entry.ResultBlock),
            ("@sp", entry.SummaryPrompt),
            ("@st", entry.SummaryText),
            ("@ib", entry.InjectedBlock),
            ("@uj", entry.UsageJson),
            ("@fr", entry.FinalReply),
            ("@at", entry.CreatedAt));
    }

    /// <summary>当前会话已经真正执行过的搜索次数（含失败/无结果/总结失败；不含未调用、格式错误和超限拦截）。</summary>
    public long CountSearchCalls(string sessionId) =>
        _db.ScalarLong(
            """
            SELECT COUNT(*) FROM tool_trace
            WHERE session_id = @s
              AND status IN ('success', 'empty', 'failed', 'summary_failed')
            """,
            ("@s", sessionId));

    /// <summary>某个时间点之后真正执行过的联网搜索次数（全局）。</summary>
    public long CountSearchCallsSince(long sinceUnix) =>
        _db.ScalarLong(
            """
            SELECT COUNT(*) FROM tool_trace
            WHERE created_at >= @since
              AND status IN ('success', 'empty', 'failed', 'summary_failed')
            """,
            ("@since", sinceUnix));

    /// <summary>费用统计用：真正执行过的联网搜索及其分段用量 JSON。</summary>
    public IReadOnlyList<SearchTraceUsageRow> ListSearchUsageRows() =>
        _db.Query(
            """
            SELECT created_at, status, attempt, usage_json
            FROM tool_trace
            WHERE status IN ('success', 'empty', 'failed', 'summary_failed')
            ORDER BY id
            """,
            reader => new SearchTraceUsageRow(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3)));

    /// <summary>会话详情用：只返回发生过工具调用/格式错误的记录；旧的 not_called 行不展示。</summary>
    public IReadOnlyList<ToolTraceRow> BySession(string sessionId, int limit = 200) =>
        _db.Query(
            """
            SELECT t.id, t.session_id, t.chat_id, COALESCE(c.display_name, ''), t.seq, t.attempt, t.tool, t.status,
                   t.command, t.query, t.error_code, t.error_message, t.result_count, t.search_latency_ms,
                   t.results_json, COALESCE(t.result_block, ''), COALESCE(t.summary_prompt, ''),
                   COALESCE(t.summary_text, ''), COALESCE(t.injected_block, ''), t.usage_json,
                   t.final_reply, t.created_at
            FROM tool_trace t LEFT JOIN chat c ON c.chat_id = t.chat_id
            WHERE t.session_id = @s AND t.status <> 'not_called' AND t.history_hidden = 0
            ORDER BY t.id ASC LIMIT @n
            """,
            Map,
            ("@s", sessionId),
            ("@n", limit));

    /// <summary>网页「最近联网搜索」的总条数（不含已清除的历史）。</summary>
    public long CountSearchHistory() =>
        _db.ScalarLong(
            """
            SELECT COUNT(*) FROM tool_trace
            WHERE history_hidden = 0
              AND status IN ('success', 'empty', 'failed', 'summary_failed')
            """);

    /// <summary>
    /// 网页「最近联网搜索」用：只列真正发起过搜索且未清除的轮次，按新到旧分页；
    /// 普通闲聊的 not_called 不混进来。
    /// </summary>
    public IReadOnlyList<ToolTraceRow> SearchHistoryPage(int offset, int limit) =>
        _db.Query(
            """
            SELECT t.id, t.session_id, t.chat_id, COALESCE(c.display_name, ''), t.seq, t.attempt, t.tool, t.status,
                   t.command, t.query, t.error_code, t.error_message, t.result_count, t.search_latency_ms,
                   t.results_json, COALESCE(t.result_block, ''), COALESCE(t.summary_prompt, ''),
                   COALESCE(t.summary_text, ''), COALESCE(t.injected_block, ''), t.usage_json,
                   t.final_reply, t.created_at
            FROM tool_trace t LEFT JOIN chat c ON c.chat_id = t.chat_id
            WHERE t.history_hidden = 0
              AND t.status IN ('success', 'empty', 'failed', 'summary_failed')
            ORDER BY t.id DESC LIMIT @n OFFSET @o
            """,
            Map,
            ("@n", limit),
            ("@o", offset));

    /// <summary>兼容旧调用：返回最新的未清除搜索记录。</summary>
    public IReadOnlyList<ToolTraceRow> RecentSearchCalls(int limit = 20) => SearchHistoryPage(0, limit);

    /// <summary>
    /// 清除网页搜索历史：只给已执行的搜索记录打隐藏标记，不删除底层行，
    /// 这样 #统计 的历史搜索用量与每会话搜索次数上限不受清理历史影响。
    /// 返回本次新隐藏的条数。
    /// </summary>
    public int ClearSearchHistory() =>
        _db.Exec(
            """
            UPDATE tool_trace
            SET history_hidden = 1
            WHERE history_hidden = 0
              AND status IN ('success', 'empty', 'failed', 'summary_failed')
            """);

    private static ToolTraceRow Map(Microsoft.Data.Sqlite.SqliteDataReader r) => new(
        r.GetInt64(0),
        r.GetString(1),
        r.GetString(2),
        r.GetString(3),
        r.GetInt32(4),
        r.GetInt32(5),
        r.GetString(6),
        r.GetString(7),
        r.GetString(8),
        r.GetString(9),
        r.IsDBNull(10) ? null : r.GetString(10),
        r.IsDBNull(11) ? null : r.GetString(11),
        r.GetInt32(12),
        r.IsDBNull(13) ? null : r.GetInt32(13),
        r.GetString(14),
        r.GetString(15),
        r.GetString(16),
        r.GetString(17),
        r.GetString(18),
        r.IsDBNull(19) ? null : r.GetString(19),
        r.GetString(20),
        r.GetInt64(21));
}
