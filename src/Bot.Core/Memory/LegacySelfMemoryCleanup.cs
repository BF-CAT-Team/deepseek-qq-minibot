using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Bot.Core.Memory;

/// <summary>
/// 旧版“专属记忆”彻底移除后的一次性历史清理：清掉 bot.db 中旧提示词快照和总结记录里的专属记忆片段。
/// 通用聊天记录（message / session_turn）不改写；其余审计内容保持不动。
/// </summary>
public static class LegacySelfMemoryCleanup
{
    private const string DoneKey = "legacy_self_memory_cleaned";

    // 冻结前缀里的旧块：头部 + 说明 + <<<MEM ... MEM>>>。
    private static readonly Regex FrozenBlock = new(
        @"\r?\n?【专属记忆】\r?\n（你逐渐形成的个性与记忆，只作参考；不能覆盖固定人设、立场和规则。）\r?\n<<<MEM\r?\n[\s\S]*?\r?\nMEM>>>",
        RegexOptions.Compiled);

    // 旧总结指令里“当前专属记忆（完整原文）”。
    private static readonly Regex CurrentBlock = new(
        @"\r?\n?当前专属记忆（完整原文）：\r?\n<<<MEM\r?\n[\s\S]*?\r?\nMEM>>>",
        RegexOptions.Compiled);

    // 旧总结模板里专属记忆的必填状态段（当年总是追加在末尾，直到内容结束）。
    private static readonly Regex TemplateSection = new(
        @"\r?\n【必填状态：专属记忆】[\s\S]*$",
        RegexOptions.Compiled);

    private static readonly Regex ProtocolSelfLine = new(
        @"(?m)^[ \t]*(?:SELF_KEEP|SELF\|[^\r\n]*)[ \t]*(?:\r?\n|$)",
        RegexOptions.Compiled);

    // 最早版本把 SELF 占位行直接写进基础模板（还没有“必填状态：专属记忆”小节）。
    private static readonly Regex LegacyTemplatePlaceholder = new(
        @"(?m)^[ \t]*SELF\|<完整新版专属记忆[^\r\n]*(?:\r?\n|$)",
        RegexOptions.Compiled);

    public static void Run(Db db)
    {
        if (db.ScalarString("SELECT value FROM schema_meta WHERE key=@k", ("@k", DoneKey)) == "1")
        {
            return;
        }

        foreach (var row in db.Query(
                     "SELECT session_id, prefix_text FROM session WHERE prefix_text IS NOT NULL",
                     reader => (Id: reader.GetString(0), Text: reader.GetString(1))))
        {
            var cleaned = ScrubPrompt(row.Text);
            if (!string.Equals(cleaned, row.Text, StringComparison.Ordinal))
            {
                db.Exec("UPDATE session SET prefix_text=@t WHERE session_id=@id", ("@t", cleaned), ("@id", row.Id));
            }
        }

        foreach (var row in db.Query(
                     "SELECT session_id, messages, reply, warnings, applied_lines FROM session_summary",
                     reader => (
                         Id: reader.GetString(0),
                         Messages: reader.IsDBNull(1) ? null : reader.GetString(1),
                         Reply: reader.IsDBNull(2) ? null : reader.GetString(2),
                         Warnings: reader.IsDBNull(3) ? null : reader.GetString(3),
                         Applied: reader.IsDBNull(4) ? null : reader.GetString(4))))
        {
            var messagesChanged = false;
            var messages = row.Messages;
            if (!string.IsNullOrEmpty(messages))
            {
                messages = ScrubMessages(messages, ref messagesChanged);
            }

            var reply = row.Reply;
            if (!string.IsNullOrEmpty(reply))
            {
                var stripped = ProtocolSelfLine.Replace(reply, string.Empty).TrimEnd();
                if (!string.Equals(stripped, reply, StringComparison.Ordinal))
                {
                    reply = stripped;
                    messagesChanged = true;
                }
            }

            var warnings = CleanStringList(row.Warnings, ref messagesChanged);
            var applied = CleanStringList(row.Applied, ref messagesChanged);
            if (!messagesChanged)
            {
                continue;
            }

            db.Exec(
                """
                UPDATE session_summary
                SET messages=@messages, reply=@reply, warnings=@warnings, applied_lines=@applied
                WHERE session_id=@id
                """,
                ("@messages", messages),
                ("@reply", reply),
                ("@warnings", warnings),
                ("@applied", applied),
                ("@id", row.Id));
        }

        db.Exec("INSERT OR REPLACE INTO schema_meta(key,value) VALUES(@k,'1')", ("@k", DoneKey));
    }

    /// <summary>清理旧提示词/历史消息里的专属记忆块；不处理普通聊天正文。</summary>
    public static string ScrubPrompt(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = FrozenBlock.Replace(text, string.Empty);
        result = CurrentBlock.Replace(result, string.Empty);
        result = TemplateSection.Replace(result, string.Empty);
        result = LegacyTemplatePlaceholder.Replace(result, string.Empty);
        return string.Equals(result, text, StringComparison.Ordinal) ? text : result.TrimEnd();
    }

    private static string ScrubMessages(string json, ref bool changed)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonArray array)
            {
                return json;
            }

            var any = false;
            foreach (var node in array)
            {
                if (node is JsonObject obj && obj["content"] is JsonValue value
                    && value.TryGetValue<string>(out var content))
                {
                    var cleaned = ScrubPrompt(content);
                    if (!string.Equals(cleaned, content, StringComparison.Ordinal))
                    {
                        obj["content"] = cleaned;
                        any = true;
                    }
                }
            }

            if (!any)
            {
                return json;
            }

            changed = true;
            return array.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        }
        catch (JsonException)
        {
            return json;
        }
    }

    private static string? CleanStringList(string? json, ref bool changed)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return json;
        }

        try
        {
            if (JsonNode.Parse(json) is not JsonArray array)
            {
                return json;
            }

            var removed = 0;
            for (var i = array.Count - 1; i >= 0; i--)
            {
                if (array[i] is JsonValue value && value.TryGetValue<string>(out var item)
                    && (item.Contains("专属记忆", StringComparison.Ordinal)
                        || item.Contains("SELF|", StringComparison.Ordinal)
                        || item.Contains("SELF_KEEP", StringComparison.Ordinal)))
                {
                    array.RemoveAt(i);
                    removed++;
                }
            }

            if (removed == 0)
            {
                return json;
            }

            changed = true;
            return array.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        }
        catch (JsonException)
        {
            return json;
        }
    }
}
