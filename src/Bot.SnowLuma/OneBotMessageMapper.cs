using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core.Abstractions;
using Bot.Core.Domain;

namespace Bot.SnowLuma;

/// <summary>SnowLuma OneBot v11 群事件到内部消息的纯转换；号码只留在内部字段，不进正文。</summary>
public static class OneBotMessageMapper
{
    public const string EventType = "SNOWLUMA_GROUP_MESSAGE";

    public static string? CanonicalDigits(JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        if (string.IsNullOrWhiteSpace(text) || !text.All(char.IsAsciiDigit))
        {
            return null;
        }

        var trimmed = text.TrimStart('0');
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static IncomingMessage? CreateIncoming(
        JsonElement evt,
        string selfId,
        DateTimeOffset receivedAt,
        TimeSpan maxAge,
        out string? ignoreReason)
    {
        ignoreReason = null;
        if (evt.ValueKind != JsonValueKind.Object)
        {
            ignoreReason = "不是 JSON 对象";
            return null;
        }

        var postType = Text(evt, "post_type");
        if (!string.Equals(postType, "message", StringComparison.Ordinal)
            && !string.Equals(postType, "message_sent", StringComparison.Ordinal))
        {
            ignoreReason = "不是消息事件";
            return null;
        }

        if (!string.Equals(Text(evt, "message_type"), "group", StringComparison.Ordinal))
        {
            ignoreReason = "不是群聊";
            return null;
        }

        if (!TryGet(evt, "group_id", out var groupRaw) || CanonicalDigits(groupRaw) is not { } groupId
            || !TryGet(evt, "user_id", out var userRaw) || CanonicalDigits(userRaw) is not { } userId)
        {
            ignoreReason = "群号或发送者不是规范的正整数";
            return null;
        }

        if (string.Equals(postType, "message_sent", StringComparison.Ordinal) || userId == selfId)
        {
            ignoreReason = "机器人自己的消息回显";
            return null;
        }

        if (!TryGet(evt, "message", out var message) || message.ValueKind != JsonValueKind.Array)
        {
            ignoreReason = "message 不是数组段；请在 SnowLuma 把报文格式设为 array";
            return null;
        }

        var mentionsBot = false;
        string? replyId = null;
        var text = new System.Text.StringBuilder();
        var images = new List<IncomingImage>();
        foreach (var segment in message.EnumerateArray())
        {
            if (segment.ValueKind != JsonValueKind.Object || !TryGet(segment, "type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            if (!TryGet(segment, "data", out var data) || data.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            switch (typeEl.GetString())
            {
                case "text":
                    if (TryGet(data, "text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        text.Append(textEl.GetString());
                    }
                    break;
                case "at":
                    if (TryGet(data, "qq", out var qqEl) && CanonicalDigits(qqEl) is { } qq)
                    {
                        if (qq == selfId)
                        {
                            mentionsBot = true;
                        }
                    }
                    break;
                case "reply":
                    if (replyId is null)
                    {
                        var raw = TryGet(data, "id", out var idEl) ? ScalarText(idEl)
                            : TryGet(data, "message_id", out var midEl) ? ScalarText(midEl) : null;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            replyId = raw.Trim();
                        }
                    }
                    break;
                case "image":
                    var file = TryGet(data, "file", out var fileEl) && fileEl.ValueKind == JsonValueKind.String
                        ? fileEl.GetString() : null;
                    var url = TryGet(data, "url", out var urlEl) && urlEl.ValueKind == JsonValueKind.String
                        ? urlEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(file) || !string.IsNullOrWhiteSpace(url))
                    {
                        images.Add(new IncomingImage
                        {
                            File = string.IsNullOrWhiteSpace(file) ? null : file.Trim(),
                            Url = string.IsNullOrWhiteSpace(url) ? null : url.Trim(),
                        });
                    }
                    break;
                default:
                    // record/video/file/json/xml/markdown/forward 等首版不处理，只保留可用文字与图片引用。
                    break;
            }
        }

        var content = text.ToString().Trim();
        if (content.Length == 0 && images.Count == 0)
        {
            ignoreReason = "过滤后没有可用文本或图片";
            return null;
        }

        var timestamp = receivedAt;
        if (TryGet(evt, "time", out var timeEl) && timeEl.ValueKind == JsonValueKind.Number && timeEl.TryGetInt64(out var seconds))
        {
            try
            {
                var candidate = DateTimeOffset.FromUnixTimeSeconds(seconds);
                if (candidate <= receivedAt.AddMinutes(5)
                    && (maxAge <= TimeSpan.Zero || receivedAt - candidate <= maxAge))
                {
                    timestamp = candidate;
                }
                else if (maxAge > TimeSpan.Zero && receivedAt - candidate > maxAge)
                {
                    ignoreReason = "事件时间已超过旧消息时限";
                    return null;
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                ignoreReason = "事件时间超出范围";
                return null;
            }
        }

        var messageId = TryGet(evt, "message_id", out var mid) ? ScalarText(mid) : null;
        return new IncomingMessage
        {
            ChatId = groupId,
            Kind = ChatKind.Group,
            OpenId = userId,
            UnionOpenId = userId,
            Content = content,
            Images = images,
            MentionsBot = mentionsBot,
            ReplyToMessageId = replyId,
            MessageId = string.IsNullOrWhiteSpace(messageId) ? null : messageId,
            Timestamp = timestamp,
            EventType = EventType,
        };
    }

    private static bool TryGet(JsonElement element, string name, out JsonElement value) =>
        element.TryGetProperty(name, out value);

    private static string? Text(JsonElement element, string name) =>
        TryGet(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? ScalarText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        _ => null,
    };

    /// <summary>出站只用数组段；文本里的 CQ 字样不会被再次解析。</summary>
    public static JsonArray BuildSegments(OutgoingMessage message, string? base64Image = null)
    {
        var segments = new JsonArray();
        if (!string.IsNullOrWhiteSpace(message.ReplyToMessageId))
        {
            segments.Add(new JsonObject
            {
                ["type"] = "reply",
                ["data"] = new JsonObject { ["id"] = message.ReplyToMessageId },
            });
        }

        if (!string.IsNullOrWhiteSpace(message.MentionOpenId))
        {
            if (!message.MentionOpenId.All(char.IsAsciiDigit))
            {
                throw new ArgumentException("SnowLuma @ 目标必须是真实数字 QQ 号");
            }

            segments.Add(new JsonObject
            {
                ["type"] = "at",
                ["data"] = new JsonObject { ["qq"] = message.MentionOpenId },
            });
        }

        if (base64Image is not null)
        {
            segments.Add(new JsonObject
            {
                ["type"] = "image",
                ["data"] = new JsonObject { ["file"] = "base64://" + base64Image },
            });
        }
        else if (!string.IsNullOrEmpty(message.Content))
        {
            segments.Add(new JsonObject
            {
                ["type"] = "text",
                ["data"] = new JsonObject { ["text"] = message.Content },
            });
        }

        return segments;
    }
}
