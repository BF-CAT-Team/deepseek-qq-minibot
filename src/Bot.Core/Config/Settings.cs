using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Bot.Core.Config;

/// <summary>落盘的设置。密钥类字段是明文，文件权限依赖用户目录 ACL；后续可用 DPAPI 加密。</summary>
public sealed class AppSettings
{
    public int Version { get; set; } = 1;

    public string Preset { get; set; } = Presets.Balanced;

    /// <summary>全局覆盖项（只存与默认/预设不同的项）。</summary>
    public JsonObject Parameters { get; set; } = new();

    public Dictionary<string, ChatSettings> Chats { get; set; } = new(StringComparer.Ordinal);

    public LlmSettings Llm { get; set; } = new();

    /// <summary>当前真实消息连接。空 = 旧配置，从 qq.adapter 推断。</summary>
    public ConnectionSettings Connection { get; set; } = new();

    public QqSettings Qq { get; set; } = new();

    public SnowLumaSettings SnowLuma { get; set; } = new();

    /// <summary>同名人物及关联事件是否合并读取。默认开启；原始库仍各自写入。</summary>
    public CrossSourceMemorySettings CrossSourceMemory { get; set; } = new();

    public PersonaSettings Persona { get; set; } = new();

    /// <summary>跨群共享的心情开关。只控制是否参与提示词与总结，不清除已有状态。</summary>
    public MindSettings Mind { get; set; } = new();

    /// <summary>跨群共享的成长记忆：说话习惯、偏好、边界与逐渐形成的性格倾向。</summary>
    public GrowthSettings Growth { get; set; } = new();

    public ServerSettings Server { get; set; } = new();
}

public sealed class ConnectionSettings
{
    /// <summary>qq=官方 QQ；snowluma=SnowLuma OneBot；mock 仅开发试聊。</summary>
    public string Type { get; set; } = string.Empty;
}

public sealed class SnowLumaSettings
{
    public string WsUrl { get; set; } = "ws://127.0.0.1:3001/";

    public string AccessToken { get; set; } = string.Empty;

    public int MaxEventAgeSeconds { get; set; } = 120;
}

public sealed class CrossSourceMemorySettings
{
    public bool Enabled { get; set; } = true;
}

public sealed class ChatSettings
{
    public string? DisplayName { get; set; }

    /// <summary>群级预设；空=跟随全局。</summary>
    public string Preset { get; set; } = string.Empty;

    /// <summary>群 / 单聊，用于日志与气泡策略。</summary>
    public string Kind { get; set; } = "group";

    /// <summary>暂停：仍然记录消息，但不回复、不调用 API。</summary>
    public bool Paused { get; set; }

    public JsonObject Parameters { get; set; } = new();
}

public sealed class LlmSettings
{
    public string BaseUrl { get; set; } = "https://api.deepseek.com";

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>单次请求超时（文档 3.7.1 默认 30s）。</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>最大输出 token，防止异常长回复烧预算。</summary>
    public int MaxOutputTokens { get; set; } = 512;
}

public sealed class QqSettings
{
    /// <summary>qq=官方机器人 v2；mock=本地模拟（无需凭据即可跑通全流程）。</summary>
    public string Adapter { get; set; } = "mock";

    public string AppId { get; set; } = string.Empty;

    public string Secret { get; set; } = string.Empty;

    /// <summary>v1 的 BotToken（走 old token 换票方式时使用）；v2 用 AppId+Secret。</summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>沙箱环境网关。</summary>
    public bool Sandbox { get; set; }

    /// <summary>额外的订阅事件位（一般留 0）。</summary>
    public int ExtraIntents { get; set; }
}

public sealed class PersonaSettings
{
    public string BotName { get; set; } = "小助手";

    public string Persona { get; set; } =
        "二十多岁，话不多但接得住梗；对熟人放松，对生人客气；偶尔用语气词，不用客服腔，不主动说教。";

    /// <summary>追加到规则块末尾的额外约束（按群可覆盖，M4）。</summary>
    public string ExtraRules { get; set; } = string.Empty;

    /// <summary>
    /// 自定义「规则」块（空 = 用内置默认）。支持占位符 <c>{名字}</c> / <c>{场景}</c> / <c>{字数}</c>；
    /// 它属于前缀区，改动会让当前会话在下次空闲时自动重建。
    /// </summary>
    public string Rules { get; set; } = string.Empty;

    /// <summary>是否启用独立的「立场」模块；关闭时整块不进入提示词。</summary>
    public bool StanceEnabled { get; set; } = true;

    /// <summary>立场版本：balanced / gentle / direct / custom。</summary>
    public string StanceMode { get; set; } = StancePresets.Balanced;

    /// <summary>自定义立场正文；仅 StanceMode=custom 时生效。</summary>
    public string StanceCustom { get; set; } = string.Empty;
}

public sealed class MindSettings
{
    public bool MoodEnabled { get; set; } = true;
}

public sealed class GrowthSettings
{
    public const int MaxDirectionLength = 300;

    public const int DefaultEmergingSessions = 2;
    public const int MinEmergingSessions = 1;
    public const int MaxEmergingSessions = 20;

    public const int DefaultStableSessions = 4;
    public const int MinStableSessions = 2;
    public const int MaxStableSessions = 50;

    public const int DefaultMaxActiveTraits = 16;
    public const int MinMaxActiveTraits = 1;
    public const int MaxMaxActiveTraits = 50;

    public const int DefaultMaxStableTraits = 8;
    public const int MinMaxStableTraits = 1;
    public const int MaxMaxStableTraits = 30;

    public const int DefaultMaxStableChars = 300;
    public const int MinMaxStableChars = 50;
    public const int MaxMaxStableChars = 1000;

    public const int DefaultStableDecayDays = 45;
    public const int DefaultActiveDecayDays = 30;
    public const int MinDecayDays = 1;
    public const int MaxDecayDays = 3650;

    public const int DefaultMaxObservationsPerSummary = 2;
    public const int MinMaxObservationsPerSummary = 1;
    public const int MaxMaxObservationsPerSummary = 10;

    public const int DefaultMaxTextChars = 40;
    public const int MinMaxTextChars = 10;
    public const int MaxMaxTextChars = 80;

    public const int DefaultMaxQuoteChars = 20;
    public const int MinMaxQuoteChars = 4;
    public const int MaxMaxQuoteChars = 60;

    /// <summary>总开关：关闭后不进入提示词、不收集观察；已有条目保留，重新启用后恢复。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>可选的管理员成长方向，只用于引导总结时的观察，不直接写入主提示词。</summary>
    public string Direction { get; set; } = string.Empty;

    /// <summary>同一模式在多少个不同会话出现后进入“形成中”。</summary>
    public int EmergingSessions { get; set; } = DefaultEmergingSessions;

    /// <summary>同一模式在多少个不同会话出现后进入“稳定”并注入主提示词。</summary>
    public int StableSessions { get; set; } = DefaultStableSessions;

    public int MaxActiveTraits { get; set; } = DefaultMaxActiveTraits;

    public int MaxStableTraits { get; set; } = DefaultMaxStableTraits;

    public int MaxStableChars { get; set; } = DefaultMaxStableChars;

    /// <summary>稳定条目多少天没有新证据后降为形成中。</summary>
    public int StableDecayDays { get; set; } = DefaultStableDecayDays;

    /// <summary>观察中/形成中条目多少天没有新证据后归档。</summary>
    public int ActiveDecayDays { get; set; } = DefaultActiveDecayDays;

    public int MaxObservationsPerSummary { get; set; } = DefaultMaxObservationsPerSummary;

    /// <summary>单条成长描述的最大字数。</summary>
    public int MaxTextChars { get; set; } = DefaultMaxTextChars;

    /// <summary>证据原文的最大字数（提示词要求更短，程序校验以此为准）。</summary>
    public int MaxQuoteChars { get; set; } = DefaultMaxQuoteChars;

    /// <summary>加载旧配置时把越界值夹回允许范围，并修复门槛/上限之间的关系。</summary>
    public void Normalize()
    {
        Direction = (Direction ?? string.Empty).Trim();
        if (Direction.Length > MaxDirectionLength)
        {
            Direction = Direction[..MaxDirectionLength].TrimEnd();
        }

        EmergingSessions = Math.Clamp(EmergingSessions, MinEmergingSessions, MaxEmergingSessions);
        StableSessions = Math.Clamp(StableSessions, MinStableSessions, MaxStableSessions);
        if (StableSessions <= EmergingSessions)
        {
            StableSessions = Math.Min(MaxStableSessions, EmergingSessions + 1);
        }

        MaxActiveTraits = Math.Clamp(MaxActiveTraits, MinMaxActiveTraits, MaxMaxActiveTraits);
        MaxStableTraits = Math.Clamp(MaxStableTraits, MinMaxStableTraits, MaxMaxStableTraits);
        if (MaxStableTraits > MaxActiveTraits)
        {
            MaxStableTraits = MaxActiveTraits;
        }

        MaxTextChars = Math.Clamp(MaxTextChars, MinMaxTextChars, MaxMaxTextChars);
        MaxQuoteChars = Math.Clamp(MaxQuoteChars, MinMaxQuoteChars, MaxMaxQuoteChars);
        MaxStableChars = Math.Clamp(MaxStableChars, MinMaxStableChars, MaxMaxStableChars);
        if (MaxStableChars < MaxTextChars)
        {
            MaxStableChars = MaxTextChars;
        }

        StableDecayDays = Math.Clamp(StableDecayDays, MinDecayDays, MaxDecayDays);
        ActiveDecayDays = Math.Clamp(ActiveDecayDays, MinDecayDays, MaxDecayDays);
        MaxObservationsPerSummary = Math.Clamp(MaxObservationsPerSummary,
            MinMaxObservationsPerSummary, MaxMaxObservationsPerSummary);
    }

    /// <summary>保存前严格校验；返回 null 表示合法。</summary>
    public string? Validate()
    {
        if ((Direction ?? string.Empty).Trim().Length > MaxDirectionLength)
        {
            return $"成长方向不能超过 {MaxDirectionLength} 字";
        }

        if (EmergingSessions is < MinEmergingSessions or > MaxEmergingSessions)
        {
            return $"形成中门槛必须在 {MinEmergingSessions}–{MaxEmergingSessions} 个会话之间";
        }

        if (StableSessions is < MinStableSessions or > MaxStableSessions)
        {
            return $"稳定门槛必须在 {MinStableSessions}–{MaxStableSessions} 个会话之间";
        }

        if (StableSessions <= EmergingSessions)
        {
            return "稳定门槛必须大于形成中门槛";
        }

        if (MaxActiveTraits is < MinMaxActiveTraits or > MaxMaxActiveTraits)
        {
            return $"活动条目上限必须在 {MinMaxActiveTraits}–{MaxMaxActiveTraits} 之间";
        }

        if (MaxStableTraits is < MinMaxStableTraits or > MaxMaxStableTraits)
        {
            return $"稳定条目上限必须在 {MinMaxStableTraits}–{MaxMaxStableTraits} 之间";
        }

        if (MaxStableTraits > MaxActiveTraits)
        {
            return "稳定条目上限不能大于活动条目上限";
        }

        if (MaxStableChars is < MinMaxStableChars or > MaxMaxStableChars)
        {
            return $"稳定层总字数上限必须在 {MinMaxStableChars}–{MaxMaxStableChars} 字之间";
        }

        if (MaxTextChars is < MinMaxTextChars or > MaxMaxTextChars)
        {
            return $"单条描述最长字数必须在 {MinMaxTextChars}–{MaxMaxTextChars} 字之间";
        }

        if (MaxStableChars < MaxTextChars)
        {
            return "稳定层总字数上限不能小于单条描述最长字数";
        }

        if (MaxQuoteChars is < MinMaxQuoteChars or > MaxMaxQuoteChars)
        {
            return $"证据原文最长字数必须在 {MinMaxQuoteChars}–{MaxMaxQuoteChars} 字之间";
        }

        if (StableDecayDays is < MinDecayDays or > MaxDecayDays)
        {
            return $"稳定降级天数必须在 {MinDecayDays}–{MaxDecayDays} 天之间";
        }

        if (ActiveDecayDays is < MinDecayDays or > MaxDecayDays)
        {
            return $"观察/形成中归档天数必须在 {MinDecayDays}–{MaxDecayDays} 天之间";
        }

        if (MaxObservationsPerSummary is < MinMaxObservationsPerSummary or > MaxMaxObservationsPerSummary)
        {
            return $"每次总结最多观察数必须在 {MinMaxObservationsPerSummary}–{MaxMaxObservationsPerSummary} 条之间";
        }

        return null;
    }
}

public sealed class ServerSettings
{
    public string Host { get; set; } = "127.0.0.1";

    public int Port { get; set; } = 8765;

    public bool OpenBrowserOnStart { get; set; } = true;
}

public static class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static AppSettings Load(string path, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(path))
            {
                var created = new AppSettings();
                Save(path, created);
                return created;
            }

            var json = File.ReadAllText(path);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings is null)
            {
                error = "设置文件为空，已使用默认设置";
                return new AppSettings();
            }

            settings.Mind ??= new MindSettings();
            settings.Growth ??= new GrowthSettings();
            settings.Growth.Normalize();
            settings.Persona ??= new PersonaSettings();
            settings.Persona.StanceMode = StancePresets.NormalizeMode(settings.Persona.StanceMode);

            // reply_length 从"极简/简短/标准"改成数值：旧配置不迁移的话会落回默认值 + 一条告警。
            MigrateLegacyReplyLength(settings.Parameters);
            MigrateLegacyImageRecognition(settings.Parameters);
            RemoveObsoleteParameters(settings.Parameters);
            if (string.IsNullOrWhiteSpace(settings.Connection.Type))
            {
                settings.Connection.Type = LegacyConnectionType(settings.Qq.Adapter);
            }

            foreach (var chat in settings.Chats.Values)
            {
                MigrateLegacyReplyLength(chat.Parameters);
                MigrateLegacyImageRecognition(chat.Parameters);
                RemoveObsoleteParameters(chat.Parameters);
            }

            // 旧版专属记忆已彻底移除：把遗留字段从 settings.json 中一并清掉。
            var hadLegacySelfMemory = json.Contains("\"selfMemoryEnabled\"", StringComparison.OrdinalIgnoreCase)
                                      || json.Contains("\"selfMemoryLimit\"", StringComparison.OrdinalIgnoreCase)
                                      || json.Contains("\"effectiveSelfMemoryLimit\"", StringComparison.OrdinalIgnoreCase);
            if (hadLegacySelfMemory)
            {
                Save(path, settings);
            }

            return settings;
        }
        catch (Exception ex)
        {
            error = $"读取设置失败，已使用默认设置：{ex.Message}";
            return new AppSettings();
        }
    }

    private static void MigrateLegacyReplyLength(JsonObject? parameters)
    {
        if (parameters?["reply_length"] is JsonValue value && value.TryGetValue<string>(out var legacy))
        {
            parameters["reply_length"] = legacy switch
            {
                "极简" => 20,
                "标准" => 80,
                _ => 40,
            };
        }
    }

    /// <summary>
    /// 旧版只有 image_ocr_enabled 布尔开关；现在统一成三选一的 image_recognition_mode。
    /// 旧配置 true → ocr，false/缺失 → off（默认）；群级覆盖也同样迁移。
    /// </summary>
    private static void MigrateLegacyImageRecognition(JsonObject? parameters)
    {
        if (parameters is null)
        {
            return;
        }

        if (!parameters.ContainsKey("image_recognition_mode")
            && parameters["image_ocr_enabled"] is JsonValue value
            && value.TryGetValue<bool>(out var enabled))
        {
            parameters["image_recognition_mode"] = enabled ? "ocr" : "off";
        }

        parameters.Remove("image_ocr_enabled");
    }

    /// <summary>已删除的参数从旧配置里移除，避免启动时刷"未知参数"告警。</summary>
    private static void RemoveObsoleteParameters(JsonObject? parameters)
    {
        parameters?.Remove("person_materialize_min_msgs");
        // DS 识图改为“只在对话组装时识别并等完成”，不再需要单独的等待宽限参数。
        parameters?.Remove("image_ds_wait_ms");
    }

    public static void Save(string path, AppSettings settings)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(settings, JsonOptions);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
    }

    public static string LegacyConnectionType(string? adapter) =>
        string.Equals(adapter, "qq", StringComparison.OrdinalIgnoreCase) ? "qq"
        : string.Equals(adapter, "snowluma", StringComparison.OrdinalIgnoreCase) ? "snowluma"
        : "mock";
}

/// <summary>已知模型的上下文窗口，用于把 session_token_cap=0 解析成具体值。</summary>
public static class ModelCatalog
{
    private static readonly Dictionary<string, int> ContextWindows = new(StringComparer.OrdinalIgnoreCase)
    {
        // 2026-10 实测该 Key 可用的模型：deepseek-flash / deepseek-v4-pro。
        // 上下文窗口保守取 64k：即使真实值更大，也只是让轮换略早一点，不会超限报错。
        ["deepseek-flash"] = 64_000,
        ["deepseek-v4-pro"] = 64_000,
        ["deepseek-chat"] = 64_000,
        ["deepseek-reasoner"] = 64_000,
    };

    public const int DefaultContextWindow = 64_000;

    public static int ContextWindow(string model) =>
        ContextWindows.TryGetValue(model ?? string.Empty, out var window) ? window : DefaultContextWindow;

    /// <summary>配置页下拉用。</summary>
    public static readonly string[] KnownModels = { "deepseek-flash", "deepseek-v4-pro" };
}

/// <summary>强类型视图：运行时只读这些属性，避免满代码 stringly-typed。</summary>
public sealed class EffectiveConfig
{
    public EffectiveConfig(ParamSet parameters)
    {
        Params = parameters;
    }

    public ParamSet Params { get; }

    // ---- 触发与会话 ----
    public IReadOnlyList<string> TriggerKeywords => Params.GetStringList("trigger_keywords");

    public bool TriggerByName => Params.GetBool("trigger_by_name");

    /// <summary>
    /// 单条入站消息的字符上限；0=不限。超过上限的消息整条丢弃（不建档、不入历史、不触发回复），
    /// 防止粘贴的长文/聊天记录把 token 预算和上下文一口气撑爆。
    /// </summary>
    public int MaxMessageChars => Params.GetInt("max_message_chars");

    /// <summary>
    /// 入站屏蔽词/字符：消息里包含其中任意一项就整条丢弃（英文不区分大小写）；空=关闭。
    /// 和长度闸门同级——被屏蔽的消息不建档、不入库、不进任何缓冲，也就不可能出现在上下文里。
    /// </summary>
    public IReadOnlyList<string> BlockedKeywords => Params.GetStringList("blocked_keywords");

    /// <summary>被触发时补进上下文的"旁听"消息上限（0=关闭）。</summary>
    public int BackfillMaxMsgs => Params.GetInt("backfill_max_msgs");

    /// <summary>回填的时间窗（分钟）：更旧的发言不算"最近群聊"。</summary>
    public int BackfillWindowMin => Params.GetInt("backfill_window_min");

    /// <summary>会话进行中，收到的群聊是否直接并入对话（不再区分触发与否）。</summary>
    public bool CaptureAmbient => Params.GetBool("capture_ambient");

    /// <summary>
    /// 会话激活后的"主动接话"节拍（秒）。0=关闭，只在被触发时响应。
    /// <para>开启后，每隔这么久把"这段时间的所有群聊"汇总成一批交给模型并回复一次，直到静默超时。</para>
    /// </summary>
    public int ActiveTickSec => Params.GetInt("active_tick_sec");

    public string TriggerSchedule => Params.GetString("trigger_schedule");

    public double QuietSec => Params.GetDouble("quiet_sec");

    public double MaxWaitSec => Params.GetDouble("max_wait_sec");

    public bool AdaptiveWindow => Params.GetBool("adaptive_window");

    public double AdaptiveMinSec => Params.GetDouble("adaptive_min_sec");

    public double AdaptiveMaxSec => Params.GetDouble("adaptive_max_sec");

    public double ReplyProbability => Params.GetDouble("reply_probability");

    /// <summary>疑问句启发式的响应概率，与关键词概率完全独立。</summary>
    public double QuestionReplyProbability => Params.GetDouble("question_reply_probability");

    public int CooldownMin => Params.GetInt("cooldown_min");

    public int RetryOnParseFail => Params.GetInt("retry_on_parse_fail");

    public int SessionTimeoutMin => Params.GetInt("session_timeout_min");

    public int SessionMaxTurns => Params.GetInt("session_max_turns");

    public int SessionTokenCap => Params.GetInt("session_token_cap");

    public double DriftThreshold => Params.GetDouble("drift_threshold");

    // ---- 记忆 ----
    public int PersonMemoryLimit => Params.GetInt("person_memory_limit");

    /// <summary>前缀里最多放几个人物（0=只受预算限制）。</summary>
    public int PrefixPersonMax => Params.GetInt("prefix_person_max");

    /// <summary>会话中途按需补记忆（补进尾部，不动前缀）。</summary>
    public bool OnDemandMemory => Params.GetBool("on_demand_memory") && Params.GetInt("on_demand_max_items") > 0;

    /// <summary>每轮最多补几条。</summary>
    public int OnDemandMaxItems => Params.GetInt("on_demand_max_items");

    public int EventDetailLimit => Params.GetInt("event_detail_limit");

    public int EventTtlDays => Params.GetInt("event_ttl_days");

    public int ArchivePurgeDays => Params.GetInt("archive_purge_days");

    public int EventTopK => Params.GetInt("event_topk");

    public double EventScoreThreshold => Params.GetDouble("event_score_threshold");

    public int PinnedMax => Params.GetInt("pinned_max");

    public double WeightKeyword => Params.GetDouble("weight_keyword");

    public double WeightPerson => Params.GetDouble("weight_person");

    public double WeightLocation => Params.GetDouble("weight_location");

    public double DiversityLambda => Params.GetDouble("diversity_lambda");

    public int MaxOpsPerBatch => Params.GetInt("max_ops_per_batch");

    public int NameLearnConfirmCount => Params.GetInt("name_learn_confirm_count");

    public string SelfOpenId => Params.GetString("self_open_id");

    public bool MaskOpenIdInLogs => Params.GetBool("mask_open_id_in_logs");

    // ---- 对话与输出 ----
    public string Model => Params.GetString("model");

    /// <summary>
    /// 思考模式。deepseek-flash 默认会先产出 reasoning_content，两个字的回复也可能烧掉几十个推理 token；
    /// 聊天场景不需要思考过程，默认关掉。
    /// </summary>
    public string Thinking => Params.GetString("thinking");

    public double Temperature => Params.GetDouble("temperature");

    /// <summary>回复的最大字符数：既写进动态尾部提示模型，也在投递前做硬截断。</summary>
    public int ReplyLength => Params.GetInt("reply_length");

    public bool SplitBubbles => Params.GetBool("split_bubbles");

    public bool TypingJitter => Params.GetBool("typing_jitter");

    public int HistoryKeepTokens => Params.GetInt("history_keep_tokens");

    public string SummaryModel => Params.GetString("summary_model");

    // ---- 工具 ----
    /// <summary>是否启用联网搜索工具；关闭时提示词里不出现工具节，也不拦截“搜索-”输出。</summary>
    public bool WebSearchEnabled => Params.GetBool("web_search_enabled");

    /// <summary>同一轮回复里最多执行几次联网搜索（模型可连续请求搜索，由程序限制次数）。</summary>
    public int WebSearchMaxCallsPerTurn => Params.GetInt("web_search_max_calls_per_turn");

    /// <summary>同一个会话（轮换前）累计最多执行几次联网搜索。</summary>
    public int WebSearchMaxCallsPerSession => Params.GetInt("web_search_max_calls_per_session");

    /// <summary>Search API 请求条数，也是交给总结子对话的结果条数上限。</summary>
    public int WebSearchMaxResults => Params.GetInt("web_search_max_results");

    /// <summary>搜索词中命中后会被替换为日期的词，可带偏移天数：裸词=当天，“昨天=-1”“明天=1”（英文逗号分隔配置，空=不替换）。</summary>
    public IReadOnlyList<string> WebSearchDateWords => Params.GetStringList("web_search_date_words");

    /// <summary>总结子对话摘要的最大字数（提示词约束 + 程序硬截断）。</summary>
    public int WebSearchSummaryMaxChars => Params.GetInt("web_search_summary_max_chars");

    // ---- 表情包 ----
    /// <summary>回复发出后是否追加表情包（表情包不进入对话历史，也不改 prompt）。</summary>
    public bool StickerEnabled => Params.GetBool("sticker_enabled");

    /// <summary>选出得分最高的表情包后，真正发送的概率（全局）。</summary>
    public double StickerProbability => Params.GetDouble("sticker_probability");

    /// <summary>触发最低权重（全局）：所有图片共用这一个阈值。用 decimal 参与精确比较。</summary>
    public decimal StickerMinWeight => (decimal)Params.GetDouble("sticker_min_weight");

    /// <summary>同一个聊天两次表情包之间的最小间隔（秒）；0=不限。</summary>
    public int StickerCooldownSec => Params.GetInt("sticker_cooldown_sec");

    /// <summary>
    /// 这一轮没有可被动回复的 msg_id 时（全量模式下的主动接话，或消息已超过 5 分钟），
    /// 是否允许按主动消息发送表情包。关掉=这种场景宁可少发，也不占主动消息频控。
    /// </summary>
    public bool StickerActiveWhenNoMsg => Params.GetBool("sticker_active_when_no_msg");

    // ---- 图片识别 ----
    /// <summary>图片识别方式：off / ocr / ds。旧配置的 image_ocr_enabled 已在读取时迁移。</summary>
    public string ImageRecognitionMode
    {
        get
        {
            var mode = Params.GetString("image_recognition_mode");
            return mode is "ocr" or "ds" ? mode : "off";
        }
    }

    /// <summary>当前是否启用本地 Windows OCR（只影响动态尾部，不参与前缀缓存）。</summary>
    public bool ImageOcrEnabled => ImageRecognitionMode == "ocr";

    /// <summary>当前是否启用 DeepSeek 识图；开启时只识别真正进入对话的图片（回复/背景/环境历史；@/回复机器人的纯图直接识图）。</summary>
    public bool ImageDsEnabled => ImageRecognitionMode == "ds";

    /// <summary>每张图片 OCR 文字上限（规范化后的字符数），超出截断。</summary>
    public int ImageOcrMaxChars => Params.GetInt("image_ocr_max_chars");

    /// <summary>每条消息最多识别几张图片。</summary>
    public int ImageOcrMaxImages => Params.GetInt("image_ocr_max_images");

    /// <summary>单条消息的图片下载 + OCR 超时（毫秒）。</summary>
    public int ImageOcrTimeoutMs => Params.GetInt("image_ocr_timeout_ms");

    /// <summary>DS 识图模型；空时回退 deepseek-flash。</summary>
    public string ImageDsModel
    {
        get
        {
            var model = Params.GetString("image_ds_model").Trim();
            return model.Length == 0 ? "deepseek-flash" : model;
        }
    }

    /// <summary>每张图片识图摘要的最大字数（提示词约束 + 程序硬截断）。</summary>
    public int ImageDsMaxChars => Params.GetInt("image_ds_max_chars");

    /// <summary>图片细节级别：low（缩到 512×512）或 original。</summary>
    public string ImageDsDetail => Params.GetString("image_ds_detail") == "original" ? "original" : "low";

    /// <summary>每条消息最多识别几张图片。</summary>
    public int ImageDsMaxImages => Params.GetInt("image_ds_max_images");

    /// <summary>单条消息的图片下载 + 识图超时（毫秒）。</summary>
    public int ImageDsTimeoutMs => Params.GetInt("image_ds_timeout_ms");

    /// <summary>每天最多真正调用多少次 DS 识图（0=不限）。</summary>
    public int ImageDsDailyMaxCalls => Params.GetInt("image_ds_daily_max_calls");

    /// <summary>自定义识图提示词；空=内置默认。</summary>
    public string ImageDsPrompt => Params.GetString("image_ds_prompt");

    /// <summary>是否按图片哈希 + 参数档位缓存 DS 识图结果。</summary>
    public bool ImageCacheEnabled => Params.GetBool("image_cache_enabled");

    /// <summary>缓存自最近命中起多少天未使用即过期（0=不过期）。</summary>
    public int ImageCacheTtlDays => Params.GetInt("image_cache_ttl_days");

    /// <summary>缓存条数上限，超出按最久未命中淘汰。</summary>
    public int ImageCacheMaxEntries => Params.GetInt("image_cache_max_entries");

    /// <summary>缓存预览图片总大小上限（MB）。</summary>
    public int ImageCacheMaxMb => Params.GetInt("image_cache_max_mb");

    /// <summary>缓存时是否保存预览图片文件。</summary>
    public bool ImageCacheStoreImage => Params.GetBool("image_cache_store_image");

    // ---- 运维 ----
    public TimeOnly ArchiveJobTime => Params.GetTimeOfDay("archive_job_time");

    public int CacheAlertWindowMin => Params.GetInt("cache_alert_window_min");

    public bool PrefixDriftAlert => Params.GetBool("prefix_drift_alert");

    public int DailyTokenBudget => Params.GetInt("daily_token_budget");

    public int QpsLimit => Params.GetInt("qps_limit");

    // ---- 运行时 ----
    public int MaxReplyBubbles => Params.GetInt("max_reply_bubbles");

    public double BubbleGapMinSec => Params.GetDouble("bubble_gap_min_sec");

    public double BubbleGapMaxSec => Params.GetDouble("bubble_gap_max_sec");

    public double TypingBaseSec => Params.GetDouble("typing_base_sec");

    public double TypingPerCharSec => Params.GetDouble("typing_per_char_sec");

    public int PrefixTokenBudget => Params.GetInt("prefix_token_budget");

    public int PendingBufferMax => Params.GetInt("pending_buffer_max");

    /// <summary>session_token_cap=0 时按模型上下文的 60% 解析。</summary>
    public int EffectiveSessionTokenCap =>
        SessionTokenCap > 0 ? SessionTokenCap : (int)(ModelCatalog.ContextWindow(Model) * 0.6);
}
