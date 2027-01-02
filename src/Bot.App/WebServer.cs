using System.Text.Json;
using System.Text.Json.Nodes;
using Bot.Core;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Vision;
using Bot.SnowLuma;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bot.App;

/// <summary>
/// 本地配置页 / 看板。只监听 127.0.0.1，不对外暴露；它是"记忆浏览视图"与配置入口，
/// 让用户能看见机器人到底记住了什么（文档 3.4.6 第 4 条）。
/// </summary>
public sealed class WebServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = SettingsStore.JsonOptions;

    private readonly BotHost _host;
    private readonly ServerSettings _server;
    private WebApplication? _app;

    public WebServer(BotHost host, ServerSettings server)
    {
        _host = host;
        _server = server;
    }

    public string Url => $"http://{_server.Host}:{_server.Port}";

    public async Task StartAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls(Url);

        var app = builder.Build();

        // 本地配置页更新后不能拿浏览器缓存里的旧 JS 继续用；否则新面板/新字段会“看起来不存在”。
        app.Use(async (context, next) =>
        {
            context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            context.Response.Headers["Pragma"] = "no-cache";
            await next();
        });

        app.MapGet("/", () => Results.Content(WebPage.Html, "text/html; charset=utf-8"));
        app.MapGet("/api/status", () => Results.Json(BuildStatus(), Json));
        app.MapGet("/api/config", () => Results.Json(BuildConfig(), Json));
        app.MapPost("/api/config", SaveConfig);
        app.MapGet("/api/params", () => Results.Json(BuildParams(), Json));
        app.MapPost("/api/params", SaveParams);
        app.MapGet("/api/rules", () => Results.Json(BuildRules(), Json));
        app.MapPost("/api/rules", SaveRules);
        app.MapGet("/api/stance", () => Results.Json(BuildStance(), Json));
        app.MapPost("/api/stance", SaveStance);
        app.MapGet("/api/mind", () => Results.Json(BuildMind(), Json));
        app.MapPost("/api/mind/settings", SaveMindSettings);
        app.MapPost("/api/mind/clear", ClearMind);
        app.MapGet("/api/growth", () => Results.Json(BuildGrowth(), Json));
        app.MapPost("/api/growth/settings", SaveGrowthSettings);
        app.MapPost("/api/growth/pin", SetGrowthPinned);
        app.MapPost("/api/growth/edit", EditGrowthTrait);
        app.MapPost("/api/growth/retire", RetireGrowthTrait);
        app.MapPost("/api/growth/clear", ClearGrowth);
        app.MapPost("/api/test", TestConnection);
        app.MapPost("/api/test/snowluma", TestSnowLuma);
        app.MapGet("/api/persons", (int? page, int? pageSize) => Results.Json(ListPersons(page, pageSize), Json));
        app.MapGet("/api/events", (string? q, int? page, int? pageSize) => Results.Json(ListEvents(q, page, pageSize), Json));
        app.MapPost("/api/events/kind", SetEventKind);
        app.MapGet("/api/session", GetSession);
        app.MapGet("/api/tool-calls", (int? page, int? pageSize) =>
            Results.Json(ListToolCalls(page, pageSize), Json));
        app.MapPost("/api/tool-calls/clear", ClearToolCalls);
        app.MapGet("/api/prompt-framework", () => Results.Json(_host.Framework.Build(), Json));
        app.MapGet("/api/summary-prompt", () => Results.Json(_host.Framework.BuildSummaryPrompt(), Json));
        app.MapPost("/api/simulate", Simulate);
        app.MapPost("/api/rotate", Rotate);
        app.MapPost("/api/memory/forget", Forget);
        app.MapPost("/api/memory/rollback", Rollback);
        app.MapPost("/api/memory/merge", SetMemoryMerge);
        app.MapGet("/api/stickers", () => Results.Json(ListStickers(), Json));
        app.MapPost("/api/stickers", SaveSticker);
        app.MapPost("/api/stickers/test", TestStickers);
        app.MapGet("/api/stickers/log", (int? page, int? pageSize) => Results.Json(RecentStickerLog(page, pageSize), Json));
        app.MapPost("/api/stickers/{id:int}/enabled", SetStickerEnabled);
        app.MapDelete("/api/stickers/{id:int}", DeleteSticker);
        app.MapGet("/api/stickers/{id:int}/image", GetStickerImage);
        app.MapGet("/api/vision/cache", (string? q, string? profile, string? sort, int? page, int? pageSize) =>
            Results.Json(ListVisionCache(q, profile, sort, page, pageSize), Json));
        app.MapGet("/api/vision/cache/{key}", GetVisionCacheItem);
        app.MapGet("/api/vision/cache/{key}/image", GetVisionCacheImage);
        app.MapDelete("/api/vision/cache/{key}", DeleteVisionCacheItem);
        app.MapPost("/api/vision/cache/delete", DeleteVisionCacheBatch);
        app.MapPost("/api/vision/cache/cleanup", CleanupVisionCache);
        app.MapPost("/api/vision/cache/clear", ClearVisionCache);
        app.MapGet("/api/vision/log", (int? page, int? pageSize) => Results.Json(ListVisionLog(page, pageSize), Json));
        app.MapPost("/api/vision/test", TestVision);

        _app = app;
        await app.StartAsync().ConfigureAwait(false);
        _host.Log.LogInformation("配置页已启动：{Url}", Url);
    }

    public async Task StopAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
            _app = null;
        }
    }

    // ------------------------------------------------------------------ 状态

    private object BuildStatus()
    {
        var db = _host.Db;
        var since = new DateTimeOffset(DateTime.Today).ToUnixTimeSeconds();
        var cost = new RequestLogStore(db).Summarize(null, since);
        var adapterStatus = DescribeAdapter();
        var memory = _host.UnifiedMemory;
        var configured = AppPaths.ResolveConnectionType(_host.Settings);

        return new
        {
            version = AppVersion.Current,
            adapter = _host.AdapterName,
            connected = adapterStatus.Online,
            adapterStatus,
            connection = new
            {
                configured,
                running = _host.ActiveConnection,
                pendingRestart = !string.Equals(configured, _host.ActiveConnection, StringComparison.OrdinalIgnoreCase),
                mergedEnabled = _host.Settings.CrossSourceMemory.Enabled,
                mergedActive = memory.Enabled,
                otherAvailable = memory.HasOther,
            },
            qq = new
            {
                configured = configured == "qq",
                appIdSet = !string.IsNullOrWhiteSpace(_host.Settings.Qq.AppId),
                secretSet = !string.IsNullOrWhiteSpace(_host.Settings.Qq.Secret),
                runningAdapter = _host.AdapterName,
            },
            snowLuma = new
            {
                configured = configured == "snowluma",
                tokenSet = !string.IsNullOrWhiteSpace(_host.Settings.SnowLuma.AccessToken),
                running = _host.ActiveConnection == "snowluma",
            },
            persons = memory.MergedPersons().Count,
            events = memory.MergedEvents().Count(e => e.Event.Status == "active"),
            archived = memory.MergedEvents().Count(e => e.Event.Status == "archived"),
            stickers = db.ScalarLong("SELECT COUNT(*) FROM sticker WHERE enabled=1"),
            ocr = new
            {
                name = _host.Ocr.Name,
                available = _host.Ocr.IsAvailable,
                status = _host.Ocr.Status,
                enabled = _host.Config.ForChat(string.Empty).ImageOcrEnabled,
                mode = _host.Config.ForChat(string.Empty).ImageRecognitionMode,
            },
            vision = new
            {
                name = _host.Vision.Name,
                available = _host.Vision.IsAvailable,
                status = _host.Vision.Status,
                enabled = _host.Config.ForChat(string.Empty).ImageDsEnabled,
                model = _host.Config.ForChat(string.Empty).ImageDsModel,
                cacheEntries = _host.VisionCache?.Stats(DateTimeOffset.UtcNow).Entries ?? 0,
            },
            todayTokens = cost.PromptTokens + cost.CompletionTokens,
            todayRequests = cost.Requests,
            cacheHitRatio = Math.Round(cost.PrefixHitRatio, 4),
            walPending = _host.Wal.Count(),
            chats = _host.Runtime.Snapshot().Select(c => DescribeChat(c)),
            warnings = _host.Config.Warnings,
            memoryMergeFingerprint = memory.Fingerprint,
            dataDirectory = _host.DataDirectory,
        };
    }

    /// <summary>
    /// 把适配器的真实状态翻译成页面能直接显示的内容。
    /// <para>配置里选的和进程里跑的可能不是同一个（切换适配器要重启），这里必须说清楚，
    /// 否则用户会以为"选了 QQ 就是在收 QQ 消息"。</para>
    /// </summary>
    /// <summary>
    /// 会话列表的一行。
    /// <para>
    /// 会话因空闲/轮次/超时关闭后，运行时会把内存里的 <c>Session</c> 释放掉（<c>sessionId</c> 变成 null），
    /// 但库里的记录还在。这里补一个轻量索引，让"空闲"的聊天仍然显示上一次的轮次/前缀哈希，
    /// 并且能点回去看当时的 API 对话。
    /// </para>
    /// </summary>
    private object DescribeChat(ChatSnapshot chat)
    {
        var live = !string.IsNullOrEmpty(chat.SessionId);
        var last = live ? null : _host.Inspector.FindLatestBrief(chat.ChatId);

        DateTimeOffset? lastActivity = chat.LastActivityAt;
        if (last is not null)
        {
            lastActivity ??= DateTimeOffset.FromUnixTimeSeconds(last.LastAt);
        }

        return new
        {
            chatId = chat.ChatId,
            displayName = chat.DisplayName,
            kind = chat.Kind.ToString().ToLowerInvariant(),
            sessionId = chat.SessionId,
            lastSessionId = last?.SessionId,
            state = chat.State.ToString(),
            receivesAll = chat.ReceivesAllGroupMessages,
            turnCount = live ? chat.TurnCount : (last?.TurnCount ?? 0),
            pendingCount = chat.PendingCount,
            prefixHash = live ? (chat.PrefixHash ?? string.Empty) : (last?.PrefixHash ?? string.Empty),
            lastActivityAt = lastActivity,
        };
    }

    private AdapterStatus DescribeAdapter()
    {
        var configured = AppPaths.ResolveConnectionType(_host.Settings);
        var running = _host.ActiveConnection;
        var status = _host.Adapter.Status;
        static string Label(string type) => type switch
        {
            "qq" => "官方 QQ",
            "snowluma" => "SnowLuma",
            "mock" => "Mock",
            _ => type,
        };

        if (!string.Equals(configured, running, StringComparison.OrdinalIgnoreCase))
        {
            return status with
            {
                Online = false,
                State = "pending-restart",
                Summary = $"配置已选择 {Label(configured)}，当前进程仍为 {Label(running)}；重启后只运行选中的这一条连接",
                Detail = "当前生效的适配器：" + _host.AdapterName,
            };
        }

        return status;
    }

    private JsonNode BuildConfig()
    {
        var node = JsonSerializer.SerializeToNode(_host.Settings, Json)!.AsObject();
        var llm = node["llm"]?.AsObject();
        if (llm is not null)
        {
            var hasKey = !string.IsNullOrWhiteSpace(llm["apiKey"]?.GetValue<string>());
            llm["apiKey"] = string.Empty;
            llm["apiKeySet"] = hasKey;
        }

        // AppSecret 同样不回显：页面只需要知道"填过没有"，保存时留空 = 不修改。
        var qq = node["qq"]?.AsObject();
        if (qq is not null)
        {
            var hasSecret = !string.IsNullOrWhiteSpace(qq["secret"]?.GetValue<string>());
            qq["secret"] = string.Empty;
            qq["secretSet"] = hasSecret;
        }

        var snow = node["snowLuma"]?.AsObject();
        if (snow is not null)
        {
            var hasToken = !string.IsNullOrWhiteSpace(snow["accessToken"]?.GetValue<string>());
            snow["accessToken"] = string.Empty;
            snow["accessTokenSet"] = hasToken;
        }

        var connection = node["connection"]?.AsObject();
        if (connection is not null)
        {
            connection["type"] = AppPaths.ResolveConnectionType(_host.Settings);
        }

        return node;
    }

    private async Task<IResult> SaveConfig(HttpRequest request)
    {
        try
        {
            var incoming = await JsonSerializer.DeserializeAsync<AppSettings>(request.Body, Json).ConfigureAwait(false);
            if (incoming is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            // 密码框留空 = 不修改（避免用户为了改别的字段把密钥清掉）。
            if (string.IsNullOrWhiteSpace(incoming.Llm.ApiKey))
            {
                incoming.Llm.ApiKey = _host.Settings.Llm.ApiKey;
            }

            if (string.IsNullOrWhiteSpace(incoming.Qq.Secret))
            {
                incoming.Qq.Secret = _host.Settings.Qq.Secret;
            }

            if (string.IsNullOrWhiteSpace(incoming.SnowLuma.AccessToken))
            {
                incoming.SnowLuma.AccessToken = _host.Settings.SnowLuma.AccessToken;
            }

            var connectionType = AppPaths.ResolveConnectionType(incoming);
            incoming.Connection.Type = connectionType;
            // 旧字段只用于老版本/调试视图；运行选择以 connection.type 为准。
            incoming.Qq.Adapter = connectionType == "qq" ? "qq" : "mock";
            incoming.Preset = Presets.Normalize(incoming.Preset);
            _host.SaveSettings(incoming);

            var warnings = _host.Config.Warnings.ToList();
            if (!string.Equals(_host.ActiveConnection, connectionType, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add("适配器已切换，需要重启程序才能生效");
            }

            return Results.Json(new { ok = true, warnings }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // ------------------------------------------------------------------ 规则块

    /// <summary>
    /// 「规则」块的单独编辑：返回当前生效的文本（用默认时直接返回内置模板，用户可以在上面改），
    /// 同时返回内置模板本身，配置页「恢复默认」不用再猜默认值长什么样。
    /// </summary>
    private object BuildRules()
    {
        var persona = _host.Settings.Persona;
        var custom = persona.Rules ?? string.Empty;
        var isDefault = string.IsNullOrWhiteSpace(custom);
        return new
        {
            text = isDefault ? PromptAssembler.DefaultRulesTemplate : custom,
            template = PromptAssembler.DefaultRulesTemplate,
            isDefault,
            botName = persona.BotName,
            replyLength = _host.Config.ForChat(string.Empty).ReplyLength,
        };
    }

    /// <summary>
    /// 保存自定义规则；<c>reset=true</c>（或文本为空）等于恢复内置默认。
    /// 规则在冻结的前缀区里，改完由运行时的指纹比对在下次空闲时自动重建会话，不用重启。
    /// </summary>
    private async Task<IResult> SaveRules(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (body is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            var reset = body["reset"]?.GetValue<bool>() ?? false;
            var text = body["text"]?.GetValue<string>() ?? string.Empty;
            var stored = reset || string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();

            _host.RebuildSettings(settings => settings.Persona.Rules = stored);

            return Results.Json(new
            {
                ok = true,
                isDefault = stored.Length == 0,
                text = stored.Length == 0 ? PromptAssembler.DefaultRulesTemplate : stored,
                warnings = _host.Config.Warnings,
            }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // ------------------------------------------------------------------ 立场模块

    private object BuildStance()
    {
        var persona = _host.Settings.Persona;
        return new
        {
            enabled = persona.StanceEnabled,
            mode = StancePresets.NormalizeMode(persona.StanceMode),
            customText = persona.StanceCustom ?? string.Empty,
            effectiveText = StancePresets.EffectiveText(persona),
            presets = StancePresets.All.Select(item => new
            {
                id = item.Id,
                name = item.Name,
                description = item.Description,
                text = item.Text.Trim(),
            }),
        };
    }

    private async Task<IResult> SaveStance(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (body is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            var current = _host.Settings.Persona;
            var enabled = body["enabled"]?.GetValue<bool>() ?? current.StanceEnabled;
            var mode = StancePresets.NormalizeMode(body["mode"]?.GetValue<string>() ?? current.StanceMode);
            var custom = (body["customText"]?.GetValue<string>() ?? current.StanceCustom ?? string.Empty).Trim();
            if (mode == StancePresets.Custom && custom.Length == 0)
            {
                return Results.BadRequest(new { error = "自定义立场不能为空" });
            }

            if (custom.Length > 2000)
            {
                return Results.BadRequest(new { error = "自定义立场不能超过 2000 字" });
            }

            _host.RebuildSettings(settings =>
            {
                settings.Persona.StanceEnabled = enabled;
                settings.Persona.StanceMode = mode;
                settings.Persona.StanceCustom = custom;
            });

            return Results.Json(new
            {
                ok = true,
                stance = BuildStance(),
                warnings = _host.Config.Warnings,
            }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // ------------------------------------------------------------------ 全局心情 / 成长记忆

    private object BuildMind()
    {
        var now = DateTimeOffset.UtcNow;
        var snapshot = _host.Mind.Snapshot(now);
        var enabled = _host.Settings.Mind;
        return new
        {
            moodEnabled = enabled.MoodEnabled,
            mood = snapshot.Mood,
            moodStrength = Math.Round(snapshot.MoodStrength, 2),
            intensity = snapshot.Mood == MoodCatalog.Normal ? string.Empty : MoodCatalog.IntensityLabel(snapshot.MoodStrength),
            moodGuidance = MoodCatalog.Get(snapshot.Mood).Guidance,
            moodAt = snapshot.MoodAt,
            moodHalfLifeHours = MindStateStore.MoodHalfLifeHours,
            moodChoices = MoodCatalog.Names,
        };
    }

    private async Task<IResult> SaveMindSettings(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (body is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            var current = _host.Settings.Mind;
            var moodEnabled = body["moodEnabled"]?.GetValue<bool>() ?? current.MoodEnabled;

            _host.RebuildSettings(settings =>
            {
                settings.Mind.MoodEnabled = moodEnabled;
            });

            return Results.Json(new
            {
                ok = true,
                mind = BuildMind(),
                warnings = _host.Config.Warnings,
            }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> ClearMind(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var target = (body?["target"]?.GetValue<string>() ?? string.Empty).Trim().ToLowerInvariant();
            if (target != "mood")
            {
                return Results.BadRequest(new { error = "target 只能是 mood" });
            }

            var now = DateTimeOffset.UtcNow;
            _host.Mind.ClearMood(now);

            return Results.Json(new { ok = true, mind = BuildMind() }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private object BuildGrowth()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = _host.Settings.Growth;
        _host.Growth.ApplyDecay(now, settings);
        var traits = _host.Growth.ListTraits(includeRetired: true);
        var stable = traits.Where(t => t.Status == GrowthStatuses.Stable).ToList();
        return new
        {
            enabled = settings.Enabled,
            direction = settings.Direction,
            emergingSessions = settings.EmergingSessions,
            stableSessions = settings.StableSessions,
            maxActiveTraits = settings.MaxActiveTraits,
            maxStableTraits = settings.MaxStableTraits,
            maxStableChars = settings.MaxStableChars,
            stableDecayDays = settings.StableDecayDays,
            activeDecayDays = settings.ActiveDecayDays,
            maxObservationsPerSummary = settings.MaxObservationsPerSummary,
            maxTextChars = settings.MaxTextChars,
            maxQuoteChars = settings.MaxQuoteChars,
            stableCount = stable.Count,
            stableChars = stable.Sum(t => t.Text.Trim().Length),
            traits = traits.Select(t => new
            {
                id = t.TraitId,
                category = t.Category,
                categoryLabel = GrowthCategories.Label(t.Category),
                text = t.Text,
                status = t.Status,
                statusLabel = GrowthStatuses.Label(t.Status),
                distinctSessions = t.DistinctSessions,
                evidenceCount = t.EvidenceCount,
                firstSeenAt = TimeUtil.FromUnix(t.FirstSeenAt),
                lastSeenAt = TimeUtil.FromUnix(t.LastSeenAt),
                lastReinforcedAt = TimeUtil.FromUnix(t.LastReinforcedAt),
                pinned = t.Pinned,
                retiredAt = t.RetiredAt is null ? (DateTimeOffset?)null : TimeUtil.FromUnix(t.RetiredAt.Value),
                evidence = _host.Growth.ListEvidence(t.TraitId).Select(e => new
                {
                    quote = e.Quote,
                    at = TimeUtil.FromUnix(e.CreatedAt),
                }).ToArray(),
            }).ToArray(),
            history = _host.Growth.ListHistory(100).Select(h => new
            {
                id = h.HistoryId,
                traitId = h.TraitId,
                action = h.Action,
                actionLabel = GrowthActionLabel(h.Action),
                before = h.Before,
                after = h.After,
                source = h.Source,
                at = TimeUtil.FromUnix(h.CreatedAt),
            }).ToArray(),
        };
    }

    private static string GrowthActionLabel(string action) => action switch
    {
        "create" => "新建",
        "promote" => "晋级",
        "demote" => "降级",
        "decay" => "消退",
        "retire" => "归档",
        "edit" => "修改",
        "pin" => "钉选",
        "unpin" => "取消钉选",
        "merge" => "合并",
        "merged_into" => "并入",
        _ => action,
    };

    private async Task<IResult> SaveGrowthSettings(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (body is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            var current = _host.Settings.Growth;
            var proposed = new GrowthSettings
            {
                Enabled = body["enabled"]?.GetValue<bool>() ?? current.Enabled,
                Direction = (body["direction"]?.GetValue<string>() ?? current.Direction ?? string.Empty).Trim(),
                EmergingSessions = body["emergingSessions"]?.GetValue<int>() ?? current.EmergingSessions,
                StableSessions = body["stableSessions"]?.GetValue<int>() ?? current.StableSessions,
                MaxActiveTraits = body["maxActiveTraits"]?.GetValue<int>() ?? current.MaxActiveTraits,
                MaxStableTraits = body["maxStableTraits"]?.GetValue<int>() ?? current.MaxStableTraits,
                MaxStableChars = body["maxStableChars"]?.GetValue<int>() ?? current.MaxStableChars,
                StableDecayDays = body["stableDecayDays"]?.GetValue<int>() ?? current.StableDecayDays,
                ActiveDecayDays = body["activeDecayDays"]?.GetValue<int>() ?? current.ActiveDecayDays,
                MaxObservationsPerSummary = body["maxObservationsPerSummary"]?.GetValue<int>() ?? current.MaxObservationsPerSummary,
                MaxTextChars = body["maxTextChars"]?.GetValue<int>() ?? current.MaxTextChars,
                MaxQuoteChars = body["maxQuoteChars"]?.GetValue<int>() ?? current.MaxQuoteChars,
            };
            if (proposed.Validate() is { } error)
            {
                return Results.BadRequest(new { error });
            }

            _host.RebuildSettings(settings =>
            {
                settings.Growth.Enabled = proposed.Enabled;
                settings.Growth.Direction = proposed.Direction;
                settings.Growth.EmergingSessions = proposed.EmergingSessions;
                settings.Growth.StableSessions = proposed.StableSessions;
                settings.Growth.MaxActiveTraits = proposed.MaxActiveTraits;
                settings.Growth.MaxStableTraits = proposed.MaxStableTraits;
                settings.Growth.MaxStableChars = proposed.MaxStableChars;
                settings.Growth.StableDecayDays = proposed.StableDecayDays;
                settings.Growth.ActiveDecayDays = proposed.ActiveDecayDays;
                settings.Growth.MaxObservationsPerSummary = proposed.MaxObservationsPerSummary;
                settings.Growth.MaxTextChars = proposed.MaxTextChars;
                settings.Growth.MaxQuoteChars = proposed.MaxQuoteChars;
            });
            return Results.Json(new
            {
                ok = true,
                growth = BuildGrowth(),
                warnings = _host.Config.Warnings,
            }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> SetGrowthPinned(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var id = body?["id"]?.GetValue<int>() ?? 0;
            var pinned = body?["pinned"]?.GetValue<bool>() ?? false;
            if (id <= 0 || !_host.Growth.SetPinned(id, pinned, DateTimeOffset.UtcNow))
            {
                return Results.BadRequest(new { error = "找不到该成长条目" });
            }

            return Results.Json(new { ok = true, growth = BuildGrowth() }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> EditGrowthTrait(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var id = body?["id"]?.GetValue<int>() ?? 0;
            var text = body?["text"]?.GetValue<string>() ?? string.Empty;
            if (id <= 0 || !_host.Growth.UpdateText(id, text, DateTimeOffset.UtcNow, _host.Settings.Growth))
            {
                return Results.BadRequest(new { error = "修改失败：条目不存在、已归档或描述不合法（2–40 字）" });
            }

            return Results.Json(new { ok = true, growth = BuildGrowth() }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> RetireGrowthTrait(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var id = body?["id"]?.GetValue<int>() ?? 0;
            if (id <= 0 || !_host.Growth.Retire(id, DateTimeOffset.UtcNow))
            {
                return Results.BadRequest(new { error = "找不到该成长条目或已归档" });
            }

            return Results.Json(new { ok = true, growth = BuildGrowth() }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private IResult ClearGrowth()
    {
        try
        {
            _host.Growth.ClearAll();
            return Results.Json(new { ok = true, growth = BuildGrowth() }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    // ------------------------------------------------------------------ 参数

    private object BuildParams()
    {
        var effective = _host.Config.ForChat(string.Empty);
        return ParamRegistry.All.Select(spec =>
        {
            var node = effective.Params.GetNode(spec.Name);
            object? value = spec.Type switch
            {
                ParamType.Bool => effective.Params.GetBool(spec.Name),
                ParamType.Int => effective.Params.GetInt(spec.Name),
                ParamType.Double => effective.Params.GetDouble(spec.Name),
                ParamType.StringList => effective.Params.GetStringList(spec.Name),
                _ => effective.Params.GetString(spec.Name),
            };

            return new
            {
                name = spec.Name,
                category = spec.Category,
                description = spec.Description,
                type = spec.Type switch
                {
                    ParamType.Bool => "bool",
                    ParamType.Int => "int",
                    ParamType.Double => "double",
                    ParamType.StringList => "list",
                    _ => "string",
                },
                value,
                min = spec.Min,
                max = spec.Max,
                choices = spec.Choices ?? Array.Empty<string>(),
                breaksCache = spec.BreaksCache,
                needsRestart = spec.NeedsRestart,
                raw = node?.ToJsonString(),
            };
        }).ToArray();
    }

    private async Task<IResult> SaveParams(HttpRequest request)
    {
        try
        {
            var incoming = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (incoming is null)
            {
                return Results.BadRequest(new { error = "请求体为空" });
            }

            var settings = _host.Settings;
            var baseline = ConfigResolver.Resolve(settings.Preset, null, null);
            var overrides = settings.Parameters ?? new JsonObject();
            var warnings = new List<string>();

            foreach (var (key, value) in incoming)
            {
                if (!ParamRegistry.TryGet(key, out _))
                {
                    warnings.Add($"未知参数：{key}");
                    continue;
                }

                // 只存"与预设不同"的项（文档 5.3：config_json 仅存覆盖项）。
                var baselineValue = baseline.GetNode(key)?.ToJsonString();
                if (string.Equals(baselineValue, value?.ToJsonString(), StringComparison.Ordinal))
                {
                    overrides.Remove(key);
                }
                else
                {
                    overrides[key] = value?.DeepClone();
                }
            }

            settings.Parameters = overrides;
            _host.SaveSettings(settings);
            warnings.AddRange(_host.Config.Warnings);

            return Results.Json(new { ok = true, warnings }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// 连通性自检：真的发一个 8 token 的请求。
    /// 用户点一下就知道"是 key 错了、模型名错了，还是网络不通"，不用去翻日志。
    /// </summary>
    private async Task<IResult> TestConnection()
    {
        var settings = _host.Settings;
        if (string.IsNullOrWhiteSpace(settings.Llm.ApiKey))
        {
            return Results.Json(new { ok = false, error = "还没有配置 API Key（先点保存）" }, Json);
        }

        var cfg = _host.Config.ForChat(string.Empty);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try
        {
            var result = await _host.Models.Get(settings.Llm).CompleteAsync(
                new Bot.Core.Llm.ChatCompletionRequest(
                    cfg.Model,
                    new[] { new Bot.Core.Llm.PromptMessage("user", "只回复两个字：在的") },
                    0.1,
                    64,
                    cfg.Thinking),
                cts.Token).ConfigureAwait(false);

            return Results.Json(new
            {
                ok = result.Ok,
                model = cfg.Model,
                thinking = cfg.Thinking,
                latencyMs = result.LatencyMs,
                text = result.Text,
                error = result.Ok ? null : $"{result.ErrorCode}: {result.ErrorMessage}",
                usage = new
                {
                    prompt = result.Usage.PromptTokens,
                    hit = result.Usage.CacheHitTokens,
                    miss = result.Usage.CacheMissTokens,
                    completion = result.Usage.CompletionTokens,
                },
            }, Json);
        }
        catch (Exception ex)
        {
            return Results.Json(new { ok = false, error = ex.Message }, Json);
        }
    }

    /// <summary>用表单里尚未保存的地址/令牌实际握手并 get_login_info；失败不改变正在运行的连接。</summary>
    private async Task<IResult> TestSnowLuma(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var wsUrl = body?["wsUrl"]?.GetValue<string>()?.Trim() ?? string.Empty;
            var token = body?["accessToken"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(token))
            {
                token = _host.Settings.SnowLuma.AccessToken;
            }

            if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            {
                return Results.Json(new { ok = false, error = "地址需要 ws:// 或 wss://" }, Json);
            }

            await using var adapter = new SnowLumaAdapter(new SnowLumaSettings
            {
                WsUrl = wsUrl,
                AccessToken = token ?? string.Empty,
                MaxEventAgeSeconds = 120,
            });
            await adapter.StartAsync(CancellationToken.None).ConfigureAwait(false);
            var deadline = DateTime.UtcNow.AddSeconds(6);
            while (DateTime.UtcNow < deadline)
            {
                var status = adapter.Status;
                if (status.Online)
                {
                    return Results.Json(new { ok = true, message = "SnowLuma 登录成功，可接收群消息" }, Json);
                }

                if (status.State == "error")
                {
                    return Results.Json(new { ok = false, error = status.LastError ?? status.Summary }, Json);
                }

                await Task.Delay(100).ConfigureAwait(false);
            }

            return Results.Json(new { ok = false, error = adapter.Status.LastError ?? "6 秒内未完成连接和登录" }, Json);
        }
        catch (Exception ex)
        {
            return Results.Json(new { ok = false, error = ex.Message }, Json);
        }
    }

    // ------------------------------------------------------------------ 记忆

    /// <summary>分页参数归一化：页大小 5–200，页码超出范围时收敛到最后一页。</summary>
    private static (int Page, int Size, int Offset) ResolvePaging(int? page, int? pageSize, int total)
    {
        var size = Math.Clamp(pageSize ?? 20, 5, 200);
        var pages = Math.Max(1, (total + size - 1) / size);
        var current = Math.Clamp(page ?? 1, 1, pages);
        return (current, size, (current - 1) * size);
    }

    private object ListPersons(int? page, int? pageSize)
    {
        var all = _host.UnifiedMemory.MergedPersons();
        var total = all.Count;
        var (current, size, offset) = ResolvePaging(page, pageSize, total);
        var items = all.Skip(offset).Take(size).Select(x => new
        {
            key = x.Person.PersonId,
            name = x.Person.Name,
            personality = x.Person.Personality,
            evaluation = x.Person.Evaluation,
            memoryText = x.Person.MemoryText,
            msgCount = x.Person.MsgCount,
            pinned = x.Person.Pinned,
        }).ToArray();

        return new { total, page = current, pageSize = size, items };
    }

    private object ListEvents(string? query, int? page, int? pageSize)
    {
        var all = _host.UnifiedMemory.MergedEvents(query);
        var total = all.Count;
        var (current, size, offset) = ResolvePaging(page, pageSize, total);
        var items = all.Skip(offset).Take(size).Select(x => new
        {
            id = x.LocalEventId > 0 ? x.LocalEventId : x.OtherEventId,
            source = x.LocalEventId > 0 ? "local" : "other",
            timeText = x.Event.TimeText,
            detail = x.Event.Detail,
            status = x.Event.Status,
            kind = x.Event.EventKind,
            pinned = x.Event.Pinned,
            injectedCount = x.Event.InjectedCount,
        }).ToArray();

        return new { total, page = current, pageSize = size, items };
    }

    /// <summary>网页「工具 → 联网搜索 → 最近联网搜索」：按新到旧分页，默认每页 10 条。</summary>
    private object ListToolCalls(int? page, int? pageSize)
    {
        var store = new ToolTraceStore(_host.Db);
        var total = (int)store.CountSearchHistory();
        var (current, size, offset) = ResolvePaging(page, pageSize ?? 10, total);
        var items = store.SearchHistoryPage(offset, size);
        return new { total, page = current, pageSize = size, items };
    }

    /// <summary>清除网页搜索历史；只隐藏展示，不删除用量统计与会话搜索次数所依赖的底层记录。</summary>
    private IResult ClearToolCalls()
    {
        var removed = new ToolTraceStore(_host.Db).ClearSearchHistory();
        return Results.Json(new { ok = true, removed }, Json);
    }

    private async Task<IResult> SetEventKind(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            if (body is null || body["id"] is not JsonValue idNode || !idNode.TryGetValue<long>(out var id) || id <= 0)
            {
                return Results.BadRequest(new { error = "缺少有效的事件 id" });
            }

            var source = (body["source"]?.GetValue<string>() ?? "local").Trim().ToLowerInvariant();
            if (source is not ("local" or "other"))
            {
                return Results.BadRequest(new { error = "source 只能是 local 或 other" });
            }

            var kind = body["kind"]?.GetValue<string>() ?? string.Empty;
            if (!EventKinds.TryParse(kind, out var normalized))
            {
                return Results.BadRequest(new { error = "kind 只能是 trivia 或 important" });
            }

            var ok = _host.UnifiedMemory.SetEventKind(source, id, normalized);
            if (!ok)
            {
                return Results.NotFound(new { error = "没有找到这个事件" });
            }

            return Results.Json(new { ok = true, kind = normalized }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// 会话的 API 侧视图：点开"当前会话"时看的就是它。
    /// 支持 <c>sessionId</c>（精确）与 <c>chatId</c>（该聊天最近的会话），两者都给时以 sessionId 为准。
    /// </summary>
    private IResult GetSession(string? chatId, string? sessionId)
    {
        try
        {
            SessionView? view;
            if (!string.IsNullOrWhiteSpace(sessionId))
            {
                view = _host.Inspector.Get(sessionId.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(chatId))
            {
                view = _host.Inspector.FindLatest(chatId.Trim());
            }
            else
            {
                return Results.BadRequest(new { error = "缺少 chatId 或 sessionId" });
            }

            if (view is null)
            {
                return Results.NotFound(new { error = "没有找到这个会话（可能还没有开过会话）" });
            }

            var live = _host.Runtime.Snapshot().FirstOrDefault(c => c.ChatId == view.ChatId);
            if (live is not null)
            {
                view = view with
                {
                    ChatName = string.IsNullOrWhiteSpace(view.ChatName) ? live.DisplayName : view.ChatName,
                    Kind = live.Kind.ToString().ToLowerInvariant(),
                    // 只有当前内存里的会话就是它时，才把运行时状态贴上去；
                    // 否则看历史会话会误显示成"进行中"。
                    LiveState = string.Equals(live.SessionId, view.SessionId, StringComparison.Ordinal)
                        ? live.State.ToString().ToLowerInvariant()
                        : null,
                    LiveSessionId = string.IsNullOrEmpty(live.SessionId) ? null : live.SessionId,
                };
            }

            return Results.Json(view, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> Simulate(HttpRequest request)
    {
        var mock = _host.MockAdapter;
        if (mock is null)
        {
            return Results.BadRequest(new { error = "当前不是 Mock 适配器，请先切到 Mock 再试聊" });
        }

        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        var content = body?["content"]?.GetValue<string>() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            return Results.BadRequest(new { error = "内容为空" });
        }

        var mention = body?["mention"]?.GetValue<bool>() ?? true;
        var before = mock.Sent.Count;

        await mock.InjectAsync(new IncomingMessage
        {
            ChatId = "mock-group",
            Kind = ChatKind.Group,
            OpenId = "mock_user_001",
            Content = content,
            MentionsBot = mention,
            MessageId = Guid.NewGuid().ToString("N")[..16],
            Timestamp = DateTimeOffset.UtcNow,
            ChatDisplayName = "本地测试群",
        }).ConfigureAwait(false);

        // 等运行时走完防抖 + 打字延迟 + 表情包（表情包在正文之后才发），
        // 以「一段时间没有新消息」作为结束条件，最多 12 秒。
        var deadline = DateTime.UtcNow.AddSeconds(12);
        var lastCount = before;
        var stableSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(150).ConfigureAwait(false);
            var count = mock.Sent.Count;
            if (count != lastCount)
            {
                lastCount = count;
                stableSince = DateTime.UtcNow;
                continue;
            }

            if (count > before && DateTime.UtcNow - stableSince >= TimeSpan.FromMilliseconds(1500))
            {
                break;
            }
        }

        var botName = _host.Settings.Persona.BotName;
        var replies = new List<object>();
        foreach (var sent in mock.Sent.Skip(before))
        {
            if (sent.Sticker is { } sticker)
            {
                replies.Add(new
                {
                    kind = "sticker",
                    label = botName,
                    content = string.Empty,
                    stickerId = sticker.StickerId,
                    imageUrl = $"/api/stickers/{sticker.StickerId}/image",
                });
            }
            else
            {
                replies.Add(new
                {
                    kind = "text",
                    label = botName,
                    content = sent.Content,
                    stickerId = 0,
                    imageUrl = string.Empty,
                });
            }
        }

        return Results.Json(new
        {
            replies,
            reason = replies.Count > 0 ? null : "本轮没有触发回复（未 @ 且未命中关键词/疑问句，或处于冷却中）",
        }, Json);
    }

    private async Task<IResult> Rotate(HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        var chatId = body?["chatId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(chatId))
        {
            return Results.BadRequest(new { error = "缺少 chatId" });
        }

        await _host.Runtime.ForceRotateAsync(chatId).ConfigureAwait(false);
        return Results.Json(new { ok = true }, Json);
    }

    private async Task<IResult> Forget(HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        if (body?["key"] is JsonValue keyNode && keyNode.TryGetValue<int>(out var key))
        {
            var byKey = _host.UnifiedMemory.Forget(key);
            return Results.Json(new { ok = true, removed = byKey }, Json);
        }

        var openId = body?["openId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(openId))
        {
            return Results.BadRequest(new { error = "缺少 openId" });
        }

        var removed = _host.Identity.Forget(openId);
        return Results.Json(new { ok = true, removed }, Json);
    }

    private async Task<IResult> SetMemoryMerge(HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        if (body?["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabled))
        {
            return Results.BadRequest(new { error = "缺少 enabled" });
        }

        var settings = _host.Settings;
        settings.CrossSourceMemory.Enabled = enabled;
        _host.SaveSettings(settings);
        var view = _host.UnifiedMemory;
        return Results.Json(new
        {
            ok = true,
            enabled = settings.CrossSourceMemory.Enabled,
            active = view.Enabled,
            otherAvailable = view.HasOther,
        }, Json);
    }

    private async Task<IResult> Rollback(HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        var batchId = body?["batchId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(batchId))
        {
            return Results.BadRequest(new { error = "缺少 batchId" });
        }

        var reverted = _host.OpLog.Revert(batchId);
        return Results.Json(new { ok = true, reverted }, Json);
    }

    // ------------------------------------------------------------------ 表情包

    private object ListStickers() => _host.Stickers.List().Select(row => new
    {
        id = row.StickerId,
        keywords = row.Keywords,
        enabled = row.Enabled,
        useCount = row.SendCount,
        lastSentAt = row.LastSentAt,
        originalName = row.OriginalName,
        createdAt = row.CreatedAt,
        updatedAt = row.UpdatedAt,
        imageUrl = $"/api/stickers/{row.StickerId}/image?v={row.UpdatedAt}",
    }).ToArray();

    private static object DescribeSticker(StickerRow row) => new
    {
        id = row.StickerId,
        keywords = row.Keywords,
        enabled = row.Enabled,
        useCount = row.SendCount,
        lastSentAt = row.LastSentAt,
        originalName = row.OriginalName,
        updatedAt = row.UpdatedAt,
        imageUrl = $"/api/stickers/{row.StickerId}/image?v={row.UpdatedAt}",
    };

    private async Task<IResult> SaveSticker(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false)
                       ?? new JsonObject();

            var id = JsonInt(body, "id", 0);
            var keywords = JsonString(body, "keywords");
            var enabled = JsonBool(body, "enabled", true);
            var image = DecodeImage(JsonString(body, "dataUrl"));
            var originalName = JsonString(body, "fileName");
            var input = new StickerInput(keywords, enabled, image,
                string.IsNullOrWhiteSpace(originalName) ? null : originalName);

            var row = id > 0 ? _host.Stickers.Update(id, input) : _host.Stickers.Create(input);
            return Results.Json(new { ok = true, sticker = DescribeSticker(row) }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private async Task<IResult> SetStickerEnabled(int id, HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        var enabled = JsonBool(body, "enabled", true);
        return _host.Stickers.SetEnabled(id, enabled)
            ? Results.Json(new { ok = true }, Json)
            : Results.NotFound(new { error = "表情包不存在" });
    }

    private IResult DeleteSticker(int id) =>
        _host.Stickers.Delete(id)
            ? Results.Json(new { ok = true }, Json)
            : Results.NotFound(new { error = "表情包不存在" });

    private IResult GetStickerImage(int id)
    {
        var image = _host.Stickers.ReadImage(id);
        if (image is null)
        {
            return Results.NotFound(new { error = "图片不存在（文件可能已被删除）" });
        }

        return Results.File(image.Value.Bytes, image.Value.ContentType);
    }

    /// <summary>只算不发：拿一段文本试算每张图的得分，方便调关键词和阈值。</summary>
    private async Task<IResult> TestStickers(HttpRequest request)
    {
        var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
        var text = JsonString(body, "text");
        var cfg = _host.Config.ForChat(string.Empty);
        var scores = StickerMatch.Score(text, _host.Stickers.List(), cfg.StickerMinWeight);
        var best = StickerMatch.Best(scores);

        return Results.Json(new
        {
            enabled = cfg.StickerEnabled,
            probability = cfg.StickerProbability,
            threshold = cfg.StickerMinWeight,
            bestId = best?.Sticker.StickerId,
            bestScore = best?.Score,
            scores = scores.OrderByDescending(score => score.Score).Select(score => new
            {
                id = score.Sticker.StickerId,
                keywords = score.Sticker.Keywords,
                enabled = score.Sticker.Enabled,
                useCount = score.Sticker.SendCount,
                score = score.Score,
                threshold = score.Threshold,
                meets = score.MeetsThreshold,
                hitText = score.HitText,
                hits = score.Hits.Select(hit => new { word = hit.Word, weight = hit.Weight, count = hit.Count }),
                imageUrl = $"/api/stickers/{score.Sticker.StickerId}/image?v={score.Sticker.UpdatedAt}",
            }),
        }, Json);
    }

    private object RecentStickerLog(int? page, int? pageSize)
    {
        var total = _host.Stickers.LogCount();
        var (current, size, offset) = ResolvePaging(page, pageSize, total);
        var items = _host.Stickers.LogPage(offset, size).Select(row => new
        {
            id = row.Id,
            chatId = row.ChatId,
            stickerId = row.StickerId,
            keywords = row.Keywords,
            score = row.Score,
            threshold = row.Threshold,
            probability = row.Probability,
            roll = row.Roll,
            result = row.Result,
            mode = row.Mode,
            replyExcerpt = row.ReplyExcerpt,
            createdAt = row.CreatedAt,
        }).ToArray();

        return new { total, page = current, pageSize = size, items };
    }

    // ------------------------------------------------------------------ 识图缓存

    private static bool IsVisionCacheKey(string? key) =>
        !string.IsNullOrEmpty(key) && key.Length == 64 && key.All(c => Uri.IsHexDigit(c));

    private static object DescribeVisionRow(VisionCacheRow row)
    {
        var hasImage = !string.IsNullOrEmpty(row.PreviewFile);
        var version = row.LastHitAt ?? row.CreatedAt;
        return new
        {
            cacheKey = row.CacheKey,
            sha256 = row.Sha256,
            md5 = row.Md5,
            profile = row.Profile,
            engine = row.Engine,
            model = row.Model,
            detail = row.Detail,
            maxChars = row.MaxChars,
            promptVersion = row.PromptVersion,
            summary = row.Summary,
            charCount = row.CharCount,
            // 缓存是完整摘要；该字段只表示“注入对话时是否会被截断”（内部标记，不写进摘要正文）。
            willTruncate = VisionSummary.TruncateForPrompt(row.Summary, row.MaxChars).Truncated,
            contentType = row.ContentType,
            width = row.Width,
            height = row.Height,
            byteSize = row.ByteSize,
            hasImage,
            imageUrl = hasImage ? $"/api/vision/cache/{row.CacheKey}/image?v={version}" : string.Empty,
            createdAt = row.CreatedAt,
            lastHitAt = row.LastHitAt,
            hitCount = row.HitCount,
            lastPromptTokens = row.LastPromptTokens,
            lastCompletionTokens = row.LastCompletionTokens,
            lastLatencyMs = row.LastLatencyMs,
        };
    }

    private object ListVisionCache(string? q, string? profile, string? sort, int? page, int? pageSize)
    {
        var cache = _host.VisionCache;
        var cfg = _host.Config.ForChat(string.Empty);
        var total = cache.CountCache(q, profile);
        var (current, size, offset) = ResolvePaging(page, pageSize, total);
        var items = cache.ListCache(q, profile, sort, offset, size).Select(DescribeVisionRow).ToArray();
        var stats = cache.Stats(DateTimeOffset.UtcNow);

        return new
        {
            total,
            page = current,
            pageSize = size,
            items,
            stats = new
            {
                entries = stats.Entries,
                imageBytes = stats.ImageBytes,
                totalHits = stats.TotalHits,
                logRows = stats.LogRows,
                callsToday = stats.CallsToday,
                tokensToday = stats.PromptTokensToday + stats.CompletionTokensToday,
                profiles = stats.Profiles.Select(p => new { profile = p.Profile, count = p.Count }).ToArray(),
            },
            status = new
            {
                mode = cfg.ImageRecognitionMode,
                ocr = new
                {
                    name = _host.Ocr.Name,
                    available = _host.Ocr.IsAvailable,
                    status = _host.Ocr.Status,
                    enabled = cfg.ImageOcrEnabled,
                },
                ds = new
                {
                    name = _host.Vision.Name,
                    available = _host.Vision.IsAvailable,
                    status = _host.Vision.Status,
                    enabled = cfg.ImageDsEnabled,
                    model = cfg.ImageDsModel,
                    maxChars = cfg.ImageDsMaxChars,
                    detail = cfg.ImageDsDetail,
                },
                cacheEnabled = cfg.ImageCacheEnabled,
                cacheTtlDays = cfg.ImageCacheTtlDays,
                cacheMaxEntries = cfg.ImageCacheMaxEntries,
                cacheMaxMb = cfg.ImageCacheMaxMb,
                storeImage = cfg.ImageCacheStoreImage,
                dailyMaxCalls = cfg.ImageDsDailyMaxCalls,
            },
        };
    }

    private IResult GetVisionCacheItem(string key)
    {
        var row = IsVisionCacheKey(key) ? _host.VisionCache.GetByKey(key) : null;
        return row is null
            ? Results.NotFound(new { error = "缓存不存在（可能已被清理）" })
            : Results.Json(DescribeVisionRow(row), Json);
    }

    private IResult GetVisionCacheImage(string key)
    {
        var image = IsVisionCacheKey(key) ? _host.VisionCache.ReadPreview(key) : null;
        if (image is null)
        {
            return Results.NotFound(new { error = "预览图片不存在（可能未保存或被清理）" });
        }

        return Results.File(image.Value.Bytes, image.Value.ContentType);
    }

    private IResult DeleteVisionCacheItem(string key)
    {
        if (!IsVisionCacheKey(key) || !_host.VisionCache.Delete(key))
        {
            return Results.NotFound(new { error = "缓存不存在" });
        }

        return Results.Json(new { ok = true }, Json);
    }

    private async Task<IResult> DeleteVisionCacheBatch(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var keys = body?["keys"] is JsonArray array
                ? array.Select(node => node is JsonValue value && value.TryGetValue<string>(out var key) ? key : null)
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Select(key => key!)
                    .Where(IsVisionCacheKey)
                    .Take(500)
                    .ToArray()
                : Array.Empty<string>();
            var removed = _host.VisionCache.DeleteByKeys(keys);
            return Results.Json(new { ok = true, removed }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private IResult CleanupVisionCache()
    {
        var cfg = _host.Config.ForChat(string.Empty);
        var removed = _host.VisionCache.Cleanup(cfg.ImageCacheTtlDays, cfg.ImageCacheMaxEntries, cfg.ImageCacheMaxMb,
            DateTimeOffset.UtcNow);
        var stats = _host.VisionCache.Stats(DateTimeOffset.UtcNow);
        return Results.Json(new { ok = true, removed, entries = stats.Entries, imageBytes = stats.ImageBytes }, Json);
    }

    private IResult ClearVisionCache()
    {
        var removed = _host.VisionCache.ClearAll();
        return Results.Json(new { ok = true, removed }, Json);
    }

    private object ListVisionLog(int? page, int? pageSize)
    {
        var cache = _host.VisionCache;
        var total = cache.CountLog();
        var (current, size, offset) = ResolvePaging(page, pageSize, total);
        var items = cache.ListLog(offset, size).Select(row => new
        {
            id = row.Id,
            chatId = row.ChatId,
            sha256 = row.Sha256,
            cacheKey = row.CacheKey,
            profile = row.Profile,
            result = row.Result,
            called = row.Called,
            promptTokens = row.PromptTokens,
            completionTokens = row.CompletionTokens,
            latencyMs = row.LatencyMs,
            summaryExcerpt = row.SummaryExcerpt,
            error = row.Error,
            createdAt = row.CreatedAt,
        }).ToArray();

        return new { total, page = current, pageSize = size, items };
    }

    /// <summary>测试卡片：用当前配置真调一次 DS 识图（不读缓存、不写缓存、不写聊天记录）。</summary>
    private async Task<IResult> TestVision(HttpRequest request)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync<JsonObject>(request.Body, Json).ConfigureAwait(false);
            var bytes = DecodeImage(JsonString(body, "dataUrl"));
            if (bytes is null || bytes.Length == 0)
            {
                return Results.BadRequest(new { error = "请选择一张图片" });
            }

            if (bytes.Length > ImageFetch.DefaultMaxBytes)
            {
                return Results.BadRequest(new { error = "图片超过 10MB" });
            }

            var cfg = _host.Config.ForChat(string.Empty);
            if (!_host.Vision.IsAvailable)
            {
                return Results.Json(new { ok = false, error = "未配置 API Key（先在「连接」页填写并保存）" }, Json);
            }

            var fp = ImageFingerprint.Compute(bytes);
            if (!fp.IsSupported)
            {
                return Results.Json(new
                {
                    ok = false,
                    error = "只支持 JPEG / PNG / GIF / WebP 图片（按文件内容判断）",
                    fingerprint = new { sha256 = fp.Sha256, md5 = fp.Md5, format = fp.Format, byteSize = fp.ByteSize },
                }, Json);
            }

            var maxChars = Math.Clamp(cfg.ImageDsMaxChars, 10, 200);
            var prompt = VisionSummary.BuildPrompt(maxChars, cfg.ImageDsPrompt);
            var profile = VisionSummary.BuildProfile(cfg.ImageDsModel, cfg.ImageDsDetail, maxChars, prompt);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(Math.Max(1000, cfg.ImageDsTimeoutMs)));
            var read = await _host.Vision.DescribeAsync(
                new VisionRequest(bytes, fp.ContentType, cfg.ImageDsModel, prompt, cfg.ImageDsDetail, VisionSummary.MaxTokensFor(maxChars)),
                cts.Token).ConfigureAwait(false);
            // 缓存保存完整摘要（轻量清理、不截断）；注入对话时才按 maxChars 截断，截断标记只作为状态字段。
            var fullSummary = read.Ok ? VisionSummary.Normalize(read.Text) : string.Empty;
            var injected = VisionSummary.TruncateForPrompt(fullSummary, maxChars);
            var ok = read.Ok && fullSummary.Length > 0;
            var error = read.Ok ? (fullSummary.Length == 0 ? "识图结果为空" : null) : (read.Error ?? "识图失败");

            return Results.Json(new
            {
                ok,
                text = fullSummary.Length == 0 ? null : fullSummary,
                charCount = fullSummary.Length,
                promptText = injected.IsEmpty ? null : injected.Text,
                rawText = read.Text,
                truncated = injected.Truncated,
                error,
                cached = _host.VisionCache.Has(fp.Sha256, profile),
                model = cfg.ImageDsModel,
                detail = cfg.ImageDsDetail,
                maxChars,
                latencyMs = read.LatencyMs,
                usage = new { prompt = read.PromptTokens, completion = read.CompletionTokens },
                fingerprint = new
                {
                    sha256 = fp.Sha256,
                    md5 = fp.Md5,
                    format = fp.Format,
                    width = fp.Width,
                    height = fp.Height,
                    byteSize = fp.ByteSize,
                },
            }, Json);
        }
        catch (OperationCanceledException)
        {
            return Results.Json(new { ok = false, error = "测试超时" }, Json);
        }
        catch (Exception ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static string JsonString(JsonObject? body, string name)
    {
        var node = body?[name];
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text ?? string.Empty : string.Empty;
    }

    private static int JsonInt(JsonObject? body, string name, int fallback)
    {
        var node = body?[name];
        if (node is JsonValue value)
        {
            if (value.TryGetValue<int>(out var number))
            {
                return number;
            }

            if (value.TryGetValue<double>(out var real))
            {
                return (int)Math.Round(real);
            }
        }

        return fallback;
    }

    private static bool JsonBool(JsonObject? body, string name, bool fallback)
    {
        var node = body?[name];
        return node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : fallback;
    }

    /// <summary>浏览器传的是 data URL（data:image/png;base64,…）；也接受裸 base64。</summary>
    private static byte[]? DecodeImage(string? dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
        {
            return null;
        }

        var text = dataUrl.Trim();
        var comma = text.IndexOf(',');
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
        {
            text = text[(comma + 1)..];
        }

        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new ArgumentException("图片数据不是有效的 base64");
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
