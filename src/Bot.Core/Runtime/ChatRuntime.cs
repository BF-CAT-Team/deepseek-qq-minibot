using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Domain;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Search;
using Bot.Core.Text;
using Bot.Core.Vision;
using Microsoft.Extensions.Logging;

namespace Bot.Core.Runtime;

/// <summary>
/// 运行时编排：入站 → 触发决策 → 三区组装 → 调用 → 投递 → 轮换。
/// <para>线程模型：每个 chat 一个 Gate 串行执行（Actor 模式），跨群并行；
/// 全局只有一个 250ms 的调度循环，未命中触发时不做任何 API 调用。</para>
/// </summary>
public sealed class ChatRuntime : IAsyncDisposable
{
    private readonly Db _db;
    private readonly IClock _clock;
    private readonly ConfigService _config;
    private readonly IdentityService _identity;
    private readonly EventStore _events;
    private readonly RetrievalService _retrieval;
    private readonly PromptAssembler _assembler;
    private readonly SessionManager _sessions;
    private readonly RequestLogStore _requestLog;
    private readonly SummaryRecordStore _summaryRecords;
    private readonly ToolTraceStore _toolTraces;
    private readonly WalStore _wal;
    private readonly SummaryApplier _summaryApplier;
    private readonly TokenEstimator _estimator;
    private readonly IChatAdapter _adapter;
    private readonly ModelProvider _models;
    private readonly WebSearchProvider? _webSearch;
    private readonly ILogger<ChatRuntime> _log;
    private readonly TriggerEngine _trigger;
    private readonly StickerStore? _stickers;
    private readonly UnifiedMemoryView? _memoryView;
    private readonly MindStateStore _mind;
    private readonly IOcrEngine? _ocr;
    private readonly ConditionalWeakTable<IncomingMessage, Task<string?>> _ocrTasks = new();
    private string? _archiveLastDay;

    private readonly ConcurrentDictionary<string, ChatState> _chats = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private Task? _recovery;

    public ChatRuntime(
        Db db,
        IClock clock,
        ConfigService config,
        IdentityService identity,
        EventStore events,
        RetrievalService retrieval,
        PromptAssembler assembler,
        SessionManager sessions,
        RequestLogStore requestLog,
        WalStore wal,
        SummaryApplier summaryApplier,
        TokenEstimator estimator,
        IChatAdapter adapter,
        ModelProvider models,
        ILogger<ChatRuntime>? log = null,
        TriggerEngine? trigger = null,
        StickerStore? stickers = null,
        UnifiedMemoryView? memoryView = null,
        MindStateStore? mind = null,
        IOcrEngine? ocr = null,
        WebSearchProvider? webSearch = null)
    {
        _db = db;
        _clock = clock;
        _config = config;
        _identity = identity;
        _events = events;
        _retrieval = retrieval;
        _assembler = assembler;
        _sessions = sessions;
        _requestLog = requestLog;
        _summaryRecords = new SummaryRecordStore(db);
        _toolTraces = new ToolTraceStore(db);
        _wal = wal;
        _summaryApplier = summaryApplier;
        _estimator = estimator;
        _adapter = adapter;
        _models = models;
        _webSearch = webSearch;
        _trigger = trigger ?? new TriggerEngine();
        _stickers = stickers;
        _memoryView = memoryView;
        _mind = mind ?? new MindStateStore(db);
        _ocr = ocr;
        _log = log ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ChatRuntime>.Instance;
    }

    public int TickIntervalMs { get; set; } = 250;

    /// <summary>表情包概率掷骰子。默认随机；测试可替换成固定值。</summary>
    public Func<double> StickerRoll { get; set; } = static () => Random.Shared.NextDouble();

    /// <summary>未读缓冲的硬上限，防内存失控；真正的过期由 backfill_window_min 控制。</summary>
    private const int UnseenCapacity = 200;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _loop = LoopAsync(_cts.Token);

        // 恢复必须放后台：进程重启时要重放 WAL、给孤儿会话补总结，这些都要调模型。
        // 如果 API 不可达（断网/超时），同步等待会让托盘和配置页永远起不来。
        _recovery = Task.Run(() => SafeRecoverAsync(cancellationToken), CancellationToken.None);

        await Task.Yield();
    }

    private async Task SafeRecoverAsync(CancellationToken token)
    {
        try
        {
            await RecoverAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "启动恢复失败");
        }
    }

    public async Task StopAsync()
    {
        _cts.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // expected
            }
        }

        if (_recovery is not null)
        {
            // 退出时不等待恢复完成（可能正在等一个 30s 的模型超时）。
            await Task.WhenAny(_recovery, Task.Delay(2000)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 入站入口。适配器必须尽快返回：图片 OCR 在后台任务里做，不阻塞网关的 WebSocket 接收循环。
    /// </summary>
    public Task EnqueueAsync(IncomingMessage message)
    {
        var cfg = _config.ForChat(message.ChatId);

        // 长度闸门（只管人打的文字；OCR 文字有独立上限）：超长文本整条丢弃。
        // 放在最前面，确保它不建档、不进 message 表、不进 Recent/Unseen/Pending，也不触发回复。
        if (!message.IsSelf && cfg.MaxMessageChars > 0 && message.Content.Length > cfg.MaxMessageChars)
        {
            _log.LogInformation("[{Chat}] 聊天内容过长（{Length} 字 > 上限 {Limit}），已过滤：{Preview}",
                Mask(message.ChatId), message.Content.Length, cfg.MaxMessageChars, ClipForLog(message.Content, 40));
            return Task.CompletedTask;
        }

        // 屏蔽词闸门：消息里含任一屏蔽词/字符就整条丢弃。和长度闸门同一层级、同一个理由——
        // 只在组装 prompt 时剔除是不够的：Recent / Unseen / Pending / message 表都会把它带进
        // 回填、主动接话和总结，所以必须在入站这一处就拦住。
        if (!message.IsSelf && MatchBlockedKeyword(cfg.BlockedKeywords, message.Content, out var blocked))
        {
            _log.LogInformation("[{Chat}] 命中屏蔽词「{Word}」，已过滤：{Preview}",
                Mask(message.ChatId), blocked, ClipForLog(message.Content, 40));
            return Task.CompletedTask;
        }

        // 指令消息不进对话、不触发模型。
        if (!message.IsSelf && NameCommand.TryParse(message.Content, out var requestedName))
        {
            return HandleNameCommandAsync(message, requestedName);
        }

        var typedMeaningful = !TriggerEngine.IsOnlyNoise(message.Content);
        var canOcr = !message.IsSelf
                     && message.Images.Count > 0
                     && cfg.ImageOcrEnabled
                     && _adapter is IInboundImageSource
                     && _ocr is { IsAvailable: true };

        if (!typedMeaningful)
        {
            if (canOcr)
            {
                // 纯图消息：先 OCR，只有识别出可读文字才入站；失败/空/超时=这条消息从未存在。
                var task = ScheduleOcr(message, cfg);
                _ = CompletePureImageAsync(message, task);
                return Task.CompletedTask;
            }

            if (message.Images.Count > 0 && cfg.ImageOcrEnabled && _ocr is { } engine && !engine.IsAvailable)
            {
                _log.LogWarning("[{Chat}] 图片 OCR 引擎不可用，纯图片消息已忽略：{Status}",
                    Mask(message.ChatId), engine.Status);
            }
            else
            {
                _log.LogInformation("[{Chat}] 收到纯表情/占位内容，已忽略", Mask(message.ChatId));
            }

            return Task.CompletedTask;
        }

        if (canOcr)
        {
            // 带文字的消息立刻入站，OCR 结果稍后补到消息上；组装前只等一个短窗口，超时按仅文字处理。
            ScheduleOcr(message, cfg);
        }

        return IngestAsync(message);
    }

    private async Task CompletePureImageAsync(IncomingMessage message, Task<string?> ocrTask)
    {
        try
        {
            var text = await ocrTask.ConfigureAwait(false);
            if (string.IsNullOrEmpty(text))
            {
                _log.LogInformation("[{Chat}] 图片没有可读文字/识别失败，按没有收到图片处理", Mask(message.ChatId));
                return;
            }

            if (_cts.IsCancellationRequested)
            {
                return;
            }

            await IngestAsync(message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogWarning("[{Chat}] 纯图消息处理失败，已丢弃：{Error}", Mask(message.ChatId), ex.Message);
        }
    }

    /// <summary>登记并启动一条消息的图片 OCR 任务；同一消息只做一次，结果缓存在任务上。</summary>
    private Task<string?> ScheduleOcr(IncomingMessage message, EffectiveConfig cfg)
    {
        if (_ocr is null || !_ocr.IsAvailable || !cfg.ImageOcrEnabled || message.Images.Count == 0)
        {
            return Task.FromResult<string?>(null);
        }

        if (_ocrTasks.TryGetValue(message, out var existing))
        {
            return existing;
        }

        var task = Task.Run(() => RecognizeImagesAsync(message, cfg));
        _ocrTasks.Add(message, task);
        return task;
    }

    /// <summary>
    /// 下载图片→OCR→规范化/截断，最多处理 image_ocr_max_images 张；整条消息共用一个超时。
    /// 任何一张图失败就跳过这张；全部失败/超时则 OcrText 保持 null（当成没有图片）。
    /// 日志只记数量与长度，不记 OCR 原文或附件地址。
    /// </summary>
    private async Task<string?> RecognizeImagesAsync(IncomingMessage message, EffectiveConfig cfg)
    {
        var engine = _ocr;
        if (engine is null || _adapter is not IInboundImageSource source)
        {
            return null;
        }

        var limit = Math.Max(1, cfg.ImageOcrMaxImages);
        var took = message.Images.Take(limit).ToArray();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        cts.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1, cfg.ImageOcrTimeoutMs)));
        var texts = new List<string>();
        var skipped = 0;
        var truncated = false;
        try
        {
            foreach (var image in took)
            {
                cts.Token.ThrowIfCancellationRequested();

                byte[]? bytes;
                try
                {
                    bytes = await source.LoadImageAsync(image, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    skipped++;
                    _log.LogDebug("[{Chat}] 入站图片下载失败：{Error}", Mask(message.ChatId), ex.Message);
                    continue;
                }

                if (bytes is null || bytes.Length == 0)
                {
                    skipped++;
                    continue;
                }

                var read = await engine.ReadTextAsync(bytes, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
                if (!read.Ok)
                {
                    skipped++;
                    _log.LogDebug("[{Chat}] 入站图片 OCR 失败：{Error}", Mask(message.ChatId), read.Error);
                    continue;
                }

                var normalized = ImageTextProcessor.NormalizeAndTruncate(read.Text, cfg.ImageOcrMaxChars);
                if (normalized.IsEmpty)
                {
                    skipped++;
                    continue;
                }

                if (MatchBlockedKeyword(cfg.BlockedKeywords, normalized.Text, out _))
                {
                    skipped++;
                    _log.LogInformation("[{Chat}] 图片 OCR 文字命中屏蔽词，按没有图片处理", Mask(message.ChatId));
                    continue;
                }

                texts.Add(normalized.Text);
                truncated |= normalized.Truncated;
            }

            var combined = string.Join("\n", texts);
            message.OcrText = combined.Length == 0 ? null : combined;
            _log.LogInformation("[{Chat}] 图片 OCR 完成：识别 {Ok}/{Total} 张，文字 {Chars} 字{Trunc}，跳过/失败 {Skipped} 张",
                Mask(message.ChatId), texts.Count, took.Length, combined.Length,
                truncated ? "（已截断）" : string.Empty, skipped);
            return combined.Length == 0 ? null : combined;
        }
        catch (OperationCanceledException)
        {
            message.OcrText = null;
            _log.LogInformation("[{Chat}] 图片 OCR 超时/取消，按没有图片处理", Mask(message.ChatId));
            return null;
        }
        catch (Exception ex)
        {
            message.OcrText = null;
            _log.LogWarning("[{Chat}] 图片 OCR 失败，按没有图片处理：{Error}", Mask(message.ChatId), ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 组装提示词前给还没完成的 OCR 一个很短的宽限窗口。防抖本身已覆盖大部分识别耗时；
    /// 不能为了慢 OCR 长时间占住全局调度循环。晚到的结果不影响已经冻结的历史。
    /// </summary>
    private async Task WaitForOcrAsync(IEnumerable<IncomingMessage> messages, EffectiveConfig cfg)
    {
        if (_ocr is null || !cfg.ImageOcrEnabled)
        {
            return;
        }

        var tasks = new List<Task<string?>>();
        foreach (var message in messages)
        {
            if (_ocrTasks.TryGetValue(message, out var task) && !task.IsCompleted)
            {
                tasks.Add(task);
            }
        }

        if (tasks.Count == 0)
        {
            return;
        }

        try
        {
            var grace = Math.Clamp(cfg.ImageOcrTimeoutMs, 50, 300);
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromMilliseconds(grace), _cts.Token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // 没等在时限内完成：这一轮按仅文字处理。
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
        }
    }

    /// <summary>入站文本通过闸门后的公共落库/入缓冲路径（OCR 纯图消息会晚一点走到这里）。</summary>
    private Task IngestAsync(IncomingMessage message)
    {
        var cfg = _config.ForChat(message.ChatId);
        var state = _chats.GetOrAdd(message.ChatId, id => new ChatState(id));

        // 接收模式只看平台事件：GROUP_MESSAGE_CREATE = 群主开了全量，GROUP_AT_MESSAGE_CREATE = 仅 @。
        // 不再依赖手动开关——手动开了但群没开时，会把"仅 @"的群误当成能旁听全群。
        if (message.Kind == ChatKind.Group)
        {
            if (string.Equals(message.EventType, "GROUP_MESSAGE_CREATE", StringComparison.OrdinalIgnoreCase))
            {
                state.ReceivesAllGroupMessages = true;
            }
            else if (string.Equals(message.EventType, "GROUP_AT_MESSAGE_CREATE", StringComparison.OrdinalIgnoreCase))
            {
                state.ReceivesAllGroupMessages = false;
            }
            else
            {
                state.ReceivesAllGroupMessages ??= _adapter.Capabilities.ReceivesAllGroupMessages ? true : null;
            }
        }

        var botLabel = _config.Raw.Persona.BotName;

        var person = message.IsSelf ? null : _identity.Resolve(message, botLabel);
        var label = message.IsSelf ? botLabel : person!.DisplayLabel;

        SaveMessage(message, label);

        lock (state.Sync)
        {
            InsertByTimestamp(state.Recent, message);
            if (state.Recent.Count > 60)
            {
                state.Recent.RemoveRange(0, state.Recent.Count - 60);
            }

            state.Kind = message.Kind;
            state.DisplayName ??= message.ChatDisplayName;

            if (message.IsSelf)
            {
                return Task.CompletedTask;
            }

            state.Labels[message.OpenId] = label;
            InsertByTimestamp(state.Pending, message);

            // 「自上次回复以来群里的发言」：触发时会被补进上下文。
            // 必须带时间窗——否则整晚没被触发时，几小时前的旧话题会被当成"最近群聊"灌进新会话。
            InsertByTimestamp(state.Unseen, message);
            var unseenCutoff = _clock.UtcNow.AddMinutes(-cfg.BackfillWindowMin);
            state.Unseen.RemoveAll(m => m.Timestamp < unseenCutoff);
            if (state.Unseen.Count > UnseenCapacity)
            {
                state.Unseen.RemoveRange(0, state.Unseen.Count - UnseenCapacity);
            }

            // 纯图的 OCR 结果晚到时，消息入缓冲的时间会晚于它的时间戳；排序插入还要把
            // 首/末时间取极值，否则会把防抖窗口算短。
            state.FirstPendingAt = state.FirstPendingAt is { } firstAt && firstAt <= message.Timestamp
                ? firstAt : message.Timestamp;
            state.LastMessageAt = state.LastMessageAt is { } lastAt && lastAt >= message.Timestamp
                ? lastAt : message.Timestamp;
            state.ConsecutiveUnanswered = 0;
        }

        return Task.CompletedTask;
    }

    private static void InsertByTimestamp(List<IncomingMessage> list, IncomingMessage message)
    {
        var index = list.Count;
        while (index > 0 && list[index - 1].Timestamp > message.Timestamp)
        {
            index--;
        }

        list.Insert(index, message);
    }

    /// <summary>`名字=XXX`：直接改档案并回一句，不调用模型、不进历史。没有档案时按 open_id 建档。</summary>
    private async Task HandleNameCommandAsync(IncomingMessage message, string requestedName)
    {
        try
        {
            var check = NameRules.Check(requestedName, _config.Raw.Persona.BotName);
            if (!check.Ok)
            {
                await SendCommandReplyAsync(message, $"名字没改成：{check.Reason}");
                return;
            }

            var person = _identity.EnsurePerson(message.OpenId, message.UnionOpenId, string.Empty);
            var result = _identity.TryApplyName(person.PersonId, check.Name, "manual");

            var reply = result.Ok
                ? (result.Changed ? $"名字已改为「{result.Name}」" : $"名字已经是「{result.Name}」")
                : $"名字没改成：{result.Message}";

            await SendCommandReplyAsync(message, reply);
            _log.LogInformation("[{Chat}] 收到名字指令：{Reply}", Mask(message.ChatId), reply);
        }
        catch (OperationCanceledException)
        {
            // 关闭中
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 名字指令执行失败", Mask(message.ChatId));
        }
    }

    private async Task SendCommandReplyAsync(IncomingMessage source, string content)
    {
        try
        {
            await _adapter.SendAsync(new OutgoingMessage(
                source.ChatId,
                source.Kind,
                content,
                // 指令回复必须是被动回复（带 msg_id），否则在未开启全量接收的群里会被当成主动消息拒发。
                // 不带 MentionOpenId：QQ 群文本消息不支持嵌入 @，带标签会原样显示。
                ReplyToMessageId: source.MessageId), _cts.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 指令回复发送失败", Mask(source.ChatId));
        }
    }

    /// <summary>调度一次。测试可以直接调用，不必等待定时器。</summary>
    public async Task TickAsync()
    {
        var now = _clock.UtcNow;

        foreach (var state in _chats.Values)
        {
            bool due;
            lock (state.Sync)
            {
                due = IsBatchDue(state, now);
                if (state.CooldownUntil is { } until && now >= until)
                {
                    state.CooldownUntil = null;
                }
            }

            if (due)
            {
                await FireAsync(state).ConfigureAwait(false);
            }
        }

        // 会话激活后的"主动接话"节拍：每隔 active_tick_sec 把这段时间的群聊汇总进来回一次。
        foreach (var state in _chats.Values)
        {
            await CheckCadenceAsync(state, now).ConfigureAwait(false);
        }

        await CheckRotationsAsync().ConfigureAwait(false);
        CheckArchiveJob(now);
    }

    /// <summary>
    /// 每日归档：按全局的 archive_job_time 执行，错过时刻则在之后的第一次 Tick 补跑。
    /// 运行日期写入 schema_meta，保证同一天最多跑一次、重启也不会重复。
    /// </summary>
    private void CheckArchiveJob(DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        var cfg = _config.ForChat(string.Empty);
        if (TimeOnly.FromTimeSpan(local.TimeOfDay) < cfg.ArchiveJobTime)
        {
            return;
        }

        var today = local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _archiveLastDay ??= _db.ScalarString("SELECT value FROM schema_meta WHERE key='event_archive_last_day'");
        if (string.Equals(_archiveLastDay, today, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            var archived = _events.ArchiveStale(cfg.EventTtlDays);
            var purged = _events.PurgeArchived(cfg.ArchivePurgeDays);
            _db.Exec(
                "INSERT OR REPLACE INTO schema_meta(key,value) VALUES('event_archive_last_day',@day)",
                ("@day", today));
            _archiveLastDay = today;
            _log.LogInformation("每日归档完成（{Day}）：归档琐事 {Archived} 条，物理清理过期归档 {Purged} 条",
                today, archived, purged);
        }
        catch (Exception ex)
        {
            // 不写运行日期，下一 Tick 继续尝试；失败不能拖垮整轮调度。
            _log.LogError(ex, "每日归档失败，稍后重试");
        }
    }

    /// <summary>到点了就主动接一次话（只在全量模式、会话已激活、且有新群聊时）。</summary>
    private async Task CheckCadenceAsync(ChatState state, DateTimeOffset now)
    {
        if (state.Kind != ChatKind.Group)
        {
            return; // 主动接话只针对群聊
        }

        var cfg = _config.ForChat(state.ChatId);
        if (cfg.ActiveTickSec <= 0 || IsPaused(state.ChatId))
        {
            return;
        }

        if (!CanHearAllGroupMessages(state))
        {
            return; // 收不到全群发言时，主动接话没有素材
        }

        var session = state.Session;
        if (session is not { State: SessionState.Active } || !session.HasLiveContext)
        {
            return; // 还没被唤醒过，不该主动开口
        }

        lock (state.Sync)
        {
            // 有消息排队等触发时，先让 FireAsync 处理：
            // 否则节拍可能先把这条 @ 消息汇总回复一次，防抖结束后 @ 再回一次，造成重复回复。
            if (state.Pending.Count > 0)
            {
                return;
            }

            if (state.Unseen.Count == 0)
            {
                return;
            }

            if (state.NextCadenceAt is { } next && now < next)
            {
                return;
            }
        }

        await FireCadenceAsync(state, cfg).ConfigureAwait(false);
    }

    private async Task FireCadenceAsync(ChatState state, EffectiveConfig cfg)
    {
        await state.Gate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var now = _clock.UtcNow;
            if (state.CooldownUntil is { } until && now < until)
            {
                return;
            }

            var session = state.Session;
            if (session is null || session.State != SessionState.Active || !session.HasLiveContext)
            {
                return;
            }

            IncomingMessage[] batch;
            lock (state.Sync)
            {
                // 拿 Gate 期间可能又来了新消息（包括 @）；有 pending 就让触发路径先处理。
                if (state.Pending.Count > 0)
                {
                    return;
                }

                if (state.Unseen.Count == 0)
                {
                    return;
                }

                // 节拍同样只看时间窗内的消息：隔了几小时的旧发言不该被当成"这段时间的闲聊"。
                var cutoff = now.AddMinutes(-cfg.BackfillWindowMin);
                batch = state.Unseen.Where(m => m.Timestamp >= cutoff).ToArray();
                if (batch.Length == 0)
                {
                    state.Unseen.RemoveAll(m => m.Timestamp < cutoff);
                    return;
                }
            }

            _log.LogInformation("[{Chat}] 主动接话（每 {Sec}s 一次）：把这期间的 {Count} 条群聊汇总进来",
                Mask(state.ChatId), cfg.ActiveTickSec, batch.Length);

            await RespondAsync(state, session, batch, Array.Empty<IncomingMessage>(), cfg).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 关闭中
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 主动接话失败", Mask(state.ChatId));
        }
        finally
        {
            // 无论成败都推迟下一次，避免模型出错时每 250ms 打一次。
            if (cfg.ActiveTickSec > 0)
            {
                lock (state.Sync)
                {
                    state.NextCadenceAt = _clock.UtcNow.AddSeconds(cfg.ActiveTickSec);
                }
            }

            state.Gate.Release();
        }
    }

    public IReadOnlyList<ChatSnapshot> Snapshot() =>
        _chats.Values.Select(state => new ChatSnapshot(
                state.ChatId,
                state.Kind,
                state.DisplayName,
                state.Session?.SessionId,
                state.Session?.State ?? SessionState.Idle,
                state.Session?.TurnCount ?? 0,
                state.Pending.Count,
                state.CooldownUntil,
                state.Session?.PrefixHash,
                state.Session?.LastActivityAt,
                state.ReceivesAllGroupMessages))
            .ToArray();

    /// <summary>强制对某个群立即轮换（配置页"重建会话"按钮）。</summary>
    public Task ForceRotateAsync(string chatId) =>
        _chats.TryGetValue(chatId, out var state)
            ? RotateAsync(state, RotationReason.Manual, "人工触发")
            : Task.CompletedTask;

    // ------------------------------------------------------------------ 调度

    private async Task LoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await TickAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "调度循环异常");
            }

            try
            {
                await Task.Delay(TickIntervalMs, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private bool IsBatchDue(ChatState state, DateTimeOffset now)
    {
        if (state.Pending.Count == 0)
        {
            return false;
        }

        var cfg = _config.ForChat(state.ChatId);
        var first = state.FirstPendingAt ?? now;
        var last = state.LastMessageAt ?? now;
        var density = state.Recent.Count(m => (now - m.Timestamp).TotalSeconds <= 60);
        return Debounce.Remaining(first, last, now, cfg, density) <= TimeSpan.Zero;
    }

    private async Task FireAsync(ChatState state)
    {
        await state.Gate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var cfg = _config.ForChat(state.ChatId);
            IncomingMessage[] batch;
            IncomingMessage[] background;
            lock (state.Sync)
            {
                if (state.Pending.Count == 0)
                {
                    return;
                }

                batch = state.Pending.ToArray();
                state.Pending.Clear();
                state.FirstPendingAt = null;
                state.LastMessageAt = null;

                // 本批之前那些"没人叫它、也没触发"的发言，补进上下文当背景。
                // 只取时间窗内的：过期的一律不补，否则会拿几小时前的旧话题冒充"当前对话"。
                var cap = Math.Max(0, cfg.BackfillMaxMsgs);
                var cutoff = _clock.UtcNow.AddMinutes(-cfg.BackfillWindowMin);
                background = cap == 0
                    ? Array.Empty<IncomingMessage>()
                    : state.Unseen.Where(m => !batch.Contains(m) && m.Timestamp >= cutoff).ToArray();
                if (background.Length > cap)
                {
                    background = background[^cap..];
                }
            }

            if (IsPaused(state.ChatId))
            {
                _log.LogInformation("[{Chat}] 已暂停，丢弃 {Count} 条待回复", Mask(state.ChatId), batch.Length);
                return;
            }

            if (state.Session is { State: SessionState.Summarizing })
            {
                BufferPending(state, batch);
                return;
            }

            await WaitForOcrAsync(batch.Concat(background), cfg).ConfigureAwait(false);
            var triggerContext = BuildTriggerContext(state, cfg);
            var outcome = _trigger.EvaluateBatch(batch, triggerContext, cfg);
            if (!outcome.Triggered)
            {
                // 会话已经开起来了，那群里说的话就应该进对话——不然它每回一次就"失忆"一次。
                CaptureAmbient(state, batch, triggerContext, cfg);
                _log.LogInformation("[{Chat}] 不回：{Reason}", Mask(state.ChatId), outcome.Reason);
                return;
            }

            _log.LogInformation("[{Chat}] 触发：{Source} / {Decision} / {Reason}｜背景 {Background} 条",
                Mask(state.ChatId), outcome.Source, outcome.Decision, outcome.Reason, background.Length);

            var session = state.Session;
            if (session is null || session.State == SessionState.Closed || !session.HasLiveContext)
            {
                session = OpenSession(state, batch, cfg);
            }

            await RespondAsync(state, session, batch, background, cfg).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 关闭中
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 处理消息失败", Mask(state.ChatId));
        }
        finally
        {
            state.Gate.Release();
        }
    }

    /// <summary>
    /// 会话进行中、这一批又不该回复时，把它并入对话（不调用模型）。
    /// <para>
    /// 这样机器人"回完一句之后一直在听"，下一轮请求能看到中间所有发言，
    /// 而不是像之前那样：没触发的批次被丢掉，下次被叫到时对中间的对话一无所知。
    /// </para>
    /// <para>用 <see cref="TurnKind.Ambient"/> 记账：进历史但<b>不计轮次</b>，避免话多的群几分钟就把会话撑到轮换。</para>
    /// </summary>
    private void CaptureAmbient(ChatState state, IReadOnlyList<IncomingMessage> batch, TriggerContext context,
        EffectiveConfig cfg)
    {
        // 开了"主动接话节拍"时，这批消息要留着等节拍一次性喂给模型，不能现在就并进历史。
        if (cfg.ActiveTickSec > 0)
        {
            return;
        }

        if (!cfg.CaptureAmbient || !context.ReceivesAllMessages)
        {
            return;
        }

        var session = state.Session;
        if (session is not { State: SessionState.Active } || !session.HasLiveContext)
        {
            return;
        }

        // 纯表情/空内容（既没有可读文字也没有可读 OCR）不值得占历史位。
        if (batch.All(m => !TriggerEngine.IsMeaningful(m, cfg.ImageOcrEnabled)))
        {
            return;
        }

        var tail = BuildTail(state, batch, Array.Empty<IncomingMessage>(),
            Array.Empty<PersonRow>(), Array.Empty<EventRow>(), cfg, firstTurn: session.Turns.Count == 0);
        AppendTurn(state, session, new SessionTurn("user", tail.Text, TurnKind.Ambient));
        session.Touch(_clock.UtcNow);
        _sessions.SaveProgress(session);

        lock (state.Sync)
        {
            foreach (var message in batch)
            {
                state.Unseen.Remove(message);
            }
        }

        _log.LogInformation("[{Chat}] 不回复，但已并入对话（{Count} 条，不计轮次）", Mask(state.ChatId), batch.Count);
    }

    private TriggerContext BuildTriggerContext(ChatState state, EffectiveConfig cfg)
    {
        lock (state.Sync)
        {
            return new TriggerContext(
                _clock.UtcNow,
                state.Recent.ToArray(),
                CanHearAllGroupMessages(state),
                state.ConsecutiveUnanswered,
                state.CooldownUntil,
                _config.Raw.Persona.BotName);
        }
    }

    /// <summary>这个群是否真的能收到全量消息：优先用平台事件推出来的每群状态，未知时才退回适配器能力。</summary>
    private bool CanHearAllGroupMessages(ChatState state) =>
        state.ReceivesAllGroupMessages ?? _adapter.Capabilities.ReceivesAllGroupMessages;

    // ------------------------------------------------------------------ 会话开合

    private Session OpenSession(ChatState state, IReadOnlyList<IncomingMessage> batch, EffectiveConfig cfg)
    {
        var session = _sessions.Start(state.ChatId);

        // 冷启动加载"这一轮真正相关的人"：发言者 + 消息内容里点到名的人。
        // 不再把群成员画像全塞进前缀；没参与当前对话的档案不占 token、不干扰模型。
        var queryText = string.Join('\n', batch.Select(m => m.Content));
        var localPersons = _identity.ListInvolved(state.ChatId, batch.Select(m => m.OpenId), queryText)
            .Where(HasProfile)
            .ToArray();
        var persons = _memoryView?.MergeForRuntime(localPersons) ?? localPersons;
        var personIds = persons.Select(p => p.PersonId).ToArray();

        var retrieved = _memoryView is not null
            ? _memoryView.Retrieve(state.ChatId, queryText, persons, cfg)
            : _retrieval.Retrieve(state.ChatId, queryText, personIds, cfg);

        var persona = _config.Raw.Persona;
        var mindSettings = _config.Raw.Mind;
        var mindContext = MindPrompt.FromSnapshot(_mind.Snapshot(_clock.UtcNow), mindSettings);
        var prefix = _assembler.BuildPrefix(
            state.ChatId,
            cfg,
            persona,
            state.Kind,
            persons,
            retrieved.Select(r => r.Event).ToArray(),
            state.LastSummary,
            mindContext);

        session.FreezePrefix(prefix.Text, prefix.Hash, prefix.Tokens);
        // 总结请求只能用当前库自己的资料作为参考，避免把合并进来的另一库事实重新总结写回。
        var localEventIds = localPersons.Select(p => p.PersonId).ToArray();
        var localRetrieved = _retrieval.Retrieve(state.ChatId, queryText, localEventIds, cfg);
        var localPrefix = _assembler.BuildPrefix(
            state.ChatId,
            cfg,
            persona,
            state.Kind,
            localPersons,
            localRetrieved.Select(r => r.Event).ToArray(),
            state.LastSummary,
            mindContext,
            includeTools: false);
        var localBasePrefix = _assembler.BuildPrefix(
            state.ChatId,
            cfg,
            persona,
            state.Kind,
            localPersons,
            localRetrieved.Select(r => r.Event).ToArray(),
            state.LastSummary,
            mind: null,
            includeStance: false,
            includeTools: false);
        session.SetSummaryPrefix(localPrefix.Text, localBasePrefix.Text);
        session.Activate();
        _sessions.SavePrefix(session);
        _events.TouchInjected(retrieved.Select(r => r.Event.EventId).Where(id => !UnifiedMemoryView.IsVirtualEvent(id)).ToArray());

        state.Session = session;
        state.Seq = 0;
        state.Fingerprint = Fingerprint(cfg);
        state.SessionStanceText = PromptAssembler.RenderStance(persona) ?? string.Empty;
        state.SessionMindSettings = new MindSettings
        {
            MoodEnabled = mindSettings.MoodEnabled,
            SelfMemoryEnabled = mindSettings.SelfMemoryEnabled,
        };
        state.NextCadenceAt = cfg.ActiveTickSec > 0 ? _clock.UtcNow.AddSeconds(cfg.ActiveTickSec) : null;

        // 记下这个前缀里到底放了哪些人和事，后面才知道"谁还没给过"。
        state.PrefixPersonIds = prefix.PersonIds ?? Array.Empty<int>();
        state.PrefixEventIds = prefix.EventIds ?? Array.Empty<long>();
        state.TailPersonIds.Clear();
        state.TailEventIds.Clear();

        // 不要在这里清 Labels：本批消息的标签是入站时算好并冻结的，
        // 清掉会让"首条消息"在动态尾部显示成 群友??。标签只在收到新消息时按需刷新。

        _log.LogInformation("[{Chat}] 开新会话 {Session}｜前缀 {Tokens} token｜注入事件 {Events} 条｜人物 {Persons} 人{Trimmed}｜冷启动",
            Mask(state.ChatId), session.SessionId, prefix.Tokens, retrieved.Count, persons.Count,
            prefix.PersonsTrimmed > 0 ? $"（按预算裁掉 {prefix.PersonsTrimmed} 人）" : string.Empty);

        return session;
    }

    // ------------------------------------------------------------------ 请求

    private async Task RespondAsync(ChatState state, Session session, IReadOnlyList<IncomingMessage> batch,
        IReadOnlyList<IncomingMessage> background, EffectiveConfig cfg)
    {
        var now = _clock.UtcNow;
        await WaitForOcrAsync(batch.Concat(background), cfg).ConfigureAwait(false);

        // 前缀守护（文档 8.2）：冻结副本一旦被改动，后面每一轮都在为"永不命中"付全价。
        if (cfg.PrefixDriftAlert)
        {
            var actual = PromptHasher.Compute(session.PrefixText);
            if (!string.Equals(actual, session.PrefixHash, StringComparison.Ordinal))
            {
                _log.LogError("E_PREFIX_DRIFT 会话 {Session} 前缀被改写（期望 {Expected}，实际 {Actual}）",
                    session.SessionId, session.PrefixHash, actual);
            }
        }

        var (extraPersons, extraEvents) = BuildSupplement(state, batch, cfg);
        var tail = BuildTail(state, batch, background, extraPersons, extraEvents, cfg,
            firstTurn: session.Turns.Count == 0);
        if (tail.ScrubbedIds > 0)
        {
            _log.LogError("E_PROMPT_LEAK 动态尾部里出现了 {Count} 个不透明标识（open_id 形态），已替换为 <id>。"
                          + "这说明某处又在拿 chat_id / open_id 当展示名用。", tail.ScrubbedIds);
        }
        var historyTokens = _estimator.EstimateMessages(session.Turns.Select(t => t.Content));
        var messages = new List<PromptMessage>(session.Turns.Count + 2)
        {
            new("system", session.PrefixText!),
        };
        messages.AddRange(session.Turns.Select(t => new PromptMessage(t.Role, t.Content)));
        messages.Add(new PromptMessage("user", tail.Text));

        var seq = ++state.Seq;
        var idemKey = $"{session.SessionId}:{seq}";
        var requestId = Guid.NewGuid().ToString("N")[..16];

        _requestLog.Insert(new RequestLogRow(
            requestId, session.SessionId, state.ChatId, seq, "chat", cfg.Model, TimeUtil.Unix(now),
            session.PrefixHash ?? string.Empty, session.PrefixTokens, historyTokens, tail.Tokens,
            null, null, null, null, null, true, null, idemKey, false, null));

        var model = _models.Get(_config.Raw.Llm);
        var result = await model.CompleteAsync(
            new ChatCompletionRequest(cfg.Model, messages, cfg.Temperature, _config.Raw.Llm.MaxOutputTokens, cfg.Thinking),
            _cts.Token).ConfigureAwait(false);

        if (!result.Ok)
        {
            _log.LogWarning("[{Chat}] 调用失败 {Code}：{Message}", Mask(state.ChatId), result.ErrorCode, result.ErrorMessage);
            _db.Exec("UPDATE request_log SET error_code=@e, latency_ms=@l WHERE request_id=@id",
                ("@e", result.ErrorCode), ("@l", result.LatencyMs), ("@id", requestId));
            return;
        }

        var totalUsage = result.Usage;
        var totalLatencyMs = result.LatencyMs;
        var finalText = result.Text!;
        var mainTailText = tail.Text;
        _estimator.Observe(_estimator.EstimateMessages(messages.Select(m => m.Content)), result.Usage.PromptTokens);

        var traceStatus = string.Empty;
        var traceCommand = string.Empty;
        var traceQuery = string.Empty;
        string? traceErrorCode = null;
        string? traceErrorMessage = null;
        var traceResultCount = 0;
        int? traceLatencyMs = null;
        IReadOnlyList<WebSearchItem> traceResults = Array.Empty<WebSearchItem>();
        var traceResultBlock = string.Empty;
        var traceSummaryPrompt = string.Empty;
        var traceSummaryText = string.Empty;
        var traceInjectedBlock = string.Empty;
        var summaryModel = cfg.SummaryModel.Length > 0 ? cfg.SummaryModel : cfg.Model;
        var maxSearches = Math.Max(1, cfg.WebSearchMaxCallsPerTurn);
        var maxSessionSearches = Math.Max(1, cfg.WebSearchMaxCallsPerSession);
        var initialDecisionStage = ToUsageStage(result, cfg.Model);

        void SaveTrace(int attempt, ToolUsageStage decisionStage, ToolUsageStage? summaryStage,
            ToolUsageStage? finalStage, int injectedTokens, string reply)
        {
            if (!cfg.WebSearchEnabled)
            {
                return;
            }

            try
            {
                var usage = BuildTraceUsage(decisionStage, summaryStage, finalStage, injectedTokens, cfg, summaryModel);
                _toolTraces.Record(new ToolTraceEntry(
                    session.SessionId, state.ChatId, seq, attempt, "web_search", traceStatus, traceCommand, traceQuery,
                    traceErrorCode, traceErrorMessage, traceResultCount, traceLatencyMs, traceResults,
                    traceResultBlock, traceSummaryPrompt, traceSummaryText, traceInjectedBlock,
                    JsonUtil.ToJson(usage), reply, TimeUtil.Unix(now)));
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "[{Chat}] 记录工具调用记录失败", Mask(state.ChatId));
            }
        }

        if (cfg.WebSearchEnabled)
        {
            var parsed = ToolProtocol.ParseAssistant(finalText);
            if (parsed.Kind == ToolMessageKind.Invalid)
            {
                _log.LogWarning("[{Chat}] 工具调用格式无效：{Error}｜原文：{Preview}",
                    Mask(state.ChatId), parsed.Error, Trim(finalText, 80));
                traceStatus = "invalid";
                traceCommand = finalText;
                traceErrorCode = ErrorCodes.ToolProtocol;
                traceErrorMessage = parsed.Error;
                SaveTrace(1, initialDecisionStage, null, null, 0, string.Empty);
                MarkToolFailure(requestId, totalLatencyMs, ErrorCodes.ToolProtocol);
                return;
            }

            else if (parsed.Kind == ToolMessageKind.Search)
            {
                var currentText = finalText;
                var currentParsed = parsed;
                var currentDecisionStage = initialDecisionStage;
                var attempted = 0;

                while (currentParsed.Kind == ToolMessageKind.Search)
                {
                    attempted++;
                    var query = currentParsed.Query!;
                    var searchQuery = ToolProtocol.ReplaceRecencyWordsWithDate(query, now, cfg.WebSearchDateWords);

                    var usedInSession = _toolTraces.CountSearchCalls(session.SessionId);
                    if (usedInSession >= maxSessionSearches)
                    {
                        traceStatus = "limit_exceeded";
                        traceCommand = currentText;
                        traceQuery = searchQuery;
                        traceErrorCode = ErrorCodes.SearchLimit;
                        traceErrorMessage = $"本次会话联网搜索次数已达上限 {maxSessionSearches} 次，未执行搜索";
                        traceResultCount = 0;
                        traceLatencyMs = null;
                        traceResults = Array.Empty<WebSearchItem>();
                        traceResultBlock = string.Empty;
                        traceSummaryPrompt = string.Empty;
                        traceSummaryText = string.Empty;
                        traceInjectedBlock = string.Empty;
                        SaveTrace(attempted, currentDecisionStage, null, null, 0, string.Empty);
                        _log.LogWarning("[{Chat}] {Message}", Mask(state.ChatId), traceErrorMessage);
                        MarkToolFailure(requestId, totalLatencyMs, ErrorCodes.SearchLimit);
                        return;
                    }

                    _log.LogInformation("[{Chat}] 工具调用：联网搜索（第 {Attempt}/{Max} 次）｜{Query}",
                        Mask(state.ChatId), attempted, maxSearches, searchQuery);
                    if (!string.Equals(query, searchQuery, StringComparison.Ordinal))
                    {
                        _log.LogInformation("[{Chat}] 查询词中的日期替换词已替换为日期：{Original} → {Replaced}",
                            Mask(state.ChatId), query, searchQuery);
                    }

                    var search = await RunWebSearchAsync(searchQuery, cfg.WebSearchMaxResults).ConfigureAwait(false);
                    _log.LogInformation("[{Chat}] 联网搜索{Status}｜{Count} 条｜{Latency} ms｜{Error}",
                        Mask(state.ChatId), search.Ok ? "成功" : "失败", search.Items.Count, search.LatencyMs,
                        search.Ok ? null : $"{search.ErrorCode}: {search.ErrorMessage}");

                    traceStatus = !search.Ok ? "failed" : search.Items.Count == 0 ? "empty" : "success";
                    traceCommand = currentText;
                    traceQuery = searchQuery;
                    traceErrorCode = search.ErrorCode;
                    traceErrorMessage = search.ErrorMessage;
                    traceResults = search.Items.Take(cfg.WebSearchMaxResults).ToArray();
                    traceResultCount = traceResults.Count;
                    traceLatencyMs = search.LatencyMs;
                    traceResultBlock = string.Empty;
                    traceSummaryPrompt = string.Empty;
                    traceSummaryText = string.Empty;
                    traceInjectedBlock = string.Empty;
                    ToolUsageStage? summaryStage = null;

                    if (traceStatus == "success")
                    {
                        traceSummaryPrompt = ToolProtocol.SummarySystemPrompt;
                        traceResultBlock = ToolProtocol.BuildSummaryUserMessage(
                            searchQuery, traceResults, cfg.WebSearchSummaryMaxChars);
                        var summaryMessages = new List<PromptMessage>(2)
                        {
                            new("system", traceSummaryPrompt),
                            new("user", traceResultBlock),
                        };
                        var summaryMaxTokens = Math.Clamp(cfg.WebSearchSummaryMaxChars * 2 + 32, 64, 1024);
                        var summaryResult = await model.CompleteAsync(
                            new ChatCompletionRequest(summaryModel, summaryMessages, 0.2, summaryMaxTokens, "disabled"),
                            _cts.Token).ConfigureAwait(false);
                        totalLatencyMs += summaryResult.LatencyMs;
                        totalUsage = AddUsage(totalUsage, summaryResult.Usage);
                        _estimator.Observe(_estimator.EstimateMessages(summaryMessages.Select(m => m.Content)),
                            summaryResult.Usage.PromptTokens);
                        summaryStage = ToUsageStage(summaryResult, summaryModel);

                        if (!summaryResult.Ok)
                        {
                            traceStatus = "summary_failed";
                            traceErrorCode = summaryResult.ErrorCode;
                            traceErrorMessage = summaryResult.ErrorMessage;
                            _log.LogWarning("[{Chat}] 联网搜索总结失败 {Code}：{Message}",
                                Mask(state.ChatId), summaryResult.ErrorCode, summaryResult.ErrorMessage);
                        }
                        else
                        {
                            var summary = ToolProtocol.TruncateSummary(summaryResult.Text, cfg.WebSearchSummaryMaxChars);
                            if (summary.Length == 0)
                            {
                                traceStatus = "summary_failed";
                                traceErrorCode = ErrorCodes.Empty;
                                traceErrorMessage = "总结子对话返回空摘要";
                            }
                            else
                            {
                                traceSummaryText = summary;
                            }
                        }

                        _log.LogInformation("[{Chat}] 联网搜索总结{Status}｜{Chars} 字｜{Latency} ms",
                            Mask(state.ChatId), traceStatus == "success" ? "成功" : "失败",
                            traceSummaryText.Length, summaryResult.LatencyMs);
                    }

                    traceInjectedBlock = ToolProtocol.BuildSearchBlock(
                        traceStatus == "success" ? traceSummaryText : null);
                    var injectedTokens = _estimator.EstimateMessages(new[] { traceInjectedBlock });

                    // 把摘要块持续追加到主对话本轮动态尾部，再让主模型判断是回答还是继续搜索。
                    mainTailText = mainTailText.TrimEnd() + "\n" + traceInjectedBlock;
                    _db.Exec("UPDATE request_log SET tail_tokens=@t WHERE request_id=@id",
                        ("@t", _estimator.EstimateMessages(new[] { mainTailText })), ("@id", requestId));
                    messages[^1] = new PromptMessage("user", mainTailText);

                    var followUp = await model.CompleteAsync(
                        new ChatCompletionRequest(cfg.Model, messages, cfg.Temperature,
                            _config.Raw.Llm.MaxOutputTokens, cfg.Thinking),
                        _cts.Token).ConfigureAwait(false);
                    totalLatencyMs += followUp.LatencyMs;
                    totalUsage = AddUsage(totalUsage, followUp.Usage);
                    _estimator.Observe(_estimator.EstimateMessages(messages.Select(m => m.Content)),
                        followUp.Usage.PromptTokens);
                    var followUpStage = ToUsageStage(followUp, cfg.Model);
                    ToolProtocolParse? followParsed = null;
                    var continueSearching = false;
                    var stopWithLimit = false;
                    var reply = string.Empty;
                    ToolUsageStage? finalStageForRow = null;

                    if (!followUp.Ok)
                    {
                        _log.LogWarning("[{Chat}] 注入【联网搜索】后的主对话调用失败 {Code}：{Message}",
                            Mask(state.ChatId), followUp.ErrorCode, followUp.ErrorMessage);
                        traceErrorCode = followUp.ErrorCode ?? ErrorCodes.Network;
                        traceErrorMessage = followUp.ErrorMessage;
                        finalStageForRow = followUpStage;
                    }
                    else
                    {
                        followParsed = ToolProtocol.ParseAssistant(followUp.Text!);
                        if (followParsed.Kind == ToolMessageKind.None)
                        {
                            finalText = followUp.Text!;
                            reply = finalText;
                            finalStageForRow = followUpStage;
                        }
                        else if (followParsed.Kind == ToolMessageKind.Search && attempted < maxSearches)
                        {
                            // 这次主模型调用同时是下一次搜索的判定依据，下一行记录里记为 decision，避免重复计 Token。
                            continueSearching = true;
                        }
                        else
                        {
                            finalStageForRow = followUpStage;
                            stopWithLimit = true;
                            traceErrorCode = followParsed.Kind == ToolMessageKind.Search
                                ? ErrorCodes.SearchLimit
                                : ErrorCodes.ToolProtocol;
                            traceErrorMessage = followParsed.Kind == ToolMessageKind.Search
                                ? $"已达本轮联网搜索上限 {maxSearches} 次，模型仍请求搜索"
                                : "注入【联网搜索】后模型输出不合法的工具调用格式";
                            _log.LogError("[{Chat}] {Message}，已丢弃本轮回复", Mask(state.ChatId), traceErrorMessage);
                        }
                    }

                    SaveTrace(attempted, currentDecisionStage, summaryStage, finalStageForRow, injectedTokens, reply);

                    if (continueSearching)
                    {
                        currentText = followUp.Text!;
                        currentParsed = followParsed!;
                        currentDecisionStage = followUpStage;
                        continue;
                    }

                    if (!followUp.Ok)
                    {
                        MarkToolFailure(requestId, totalLatencyMs, followUp.ErrorCode ?? ErrorCodes.Network);
                        return;
                    }

                    if (stopWithLimit)
                    {
                        MarkToolFailure(requestId, totalLatencyMs, traceErrorCode ?? ErrorCodes.ToolProtocol);
                        return;
                    }

                    break;
                }
            }
        }

        var plan = Delivery.Plan(finalText, cfg);
        if (plan.Bubbles.Count == 0)
        {
            _log.LogWarning("[{Chat}] 空回复，静默", Mask(state.ChatId));
            _db.Exec("UPDATE request_log SET error_code=@e WHERE request_id=@id",
                ("@e", ErrorCodes.Empty), ("@id", requestId));
            return;
        }

        // 成功后一次性追加，保证历史区只追加（文档 1.3 铁律 2）。
        AppendTurn(state, session, new SessionTurn("user", mainTailText, TurnKind.DynamicTail));
        AppendTurn(state, session, new SessionTurn("assistant", string.Join('\n', plan.Bubbles)));

        // 这批（含补给它的背景）已经进了历史，从"未读"里摘掉；调用失败的批次则保留，下次继续补。
        lock (state.Sync)
        {
            foreach (var message in background)
            {
                state.Unseen.Remove(message);
            }

            foreach (var message in batch)
            {
                state.Unseen.Remove(message);
            }
        }

        // 补过的记忆记下来，本会话内不再重复补。
        foreach (var person in extraPersons)
        {
            state.TailPersonIds.Add(person.PersonId);
        }

        foreach (var item in extraEvents)
        {
            state.TailEventIds.Add(item.EventId);
        }

        session.RecordUsage(totalUsage.PromptTokens, totalUsage.CacheHitTokens, totalUsage.CompletionTokens);
        session.Touch(now);
        _sessions.SaveProgress(session);

        var mentionOpenId = ResolveMention(state, plan.MentionLabel);

        // QQ 的被动回复要求 msg_id 在 5 分钟内。主动接话的节拍可能比这更长，
        // 超时就别带 msg_id——否则接口会拒发，用户看到的是"机器人哑了"。
        var replyTo = batch[^1].MessageId;
        if (batch[^1].Timestamp != default
            && now - batch[^1].Timestamp > TimeSpan.FromMinutes(4.5))
        {
            replyTo = null;
            _log.LogInformation("[{Chat}] 这批消息已超过 4.5 分钟，改按主动消息发送（不带 msg_id）", Mask(state.ChatId));
        }

        var delivered = await DeliverAsync(state, plan, mentionOpenId, idemKey, replyTo, cfg).ConfigureAwait(false);

        _requestLog.MarkConfirmed(requestId,
            totalUsage.CompletionTokens,
            totalUsage.PromptTokens,
            totalUsage.CacheHitTokens,
            totalUsage.CacheMissTokens,
            totalLatencyMs);

        // 表情包只在正文真的发出去之后补一张；它不追加回合、不写 message 表，
        // 所以模型下一轮完全不知道发过图（需求：表情包不纳入原有对话）。
        // QQ 同一个 msg_id 最多回 5 次：已经用满 5 条气泡时就别再补图，否则会被接口拒掉。
        var hasStickerRoom = replyTo is null || plan.Bubbles.Count < 5;
        if (delivered && hasStickerRoom)
        {
            await TrySendStickerAsync(state, string.Join('\n', plan.Bubbles), replyTo, idemKey, cfg)
                .ConfigureAwait(false);
        }

        // 连续无人接话 → 静默冷却（文档 3.1.2）
        state.ConsecutiveUnanswered++;
        if (state.ConsecutiveUnanswered >= 3)
        {
            var until = now.AddMinutes(cfg.CooldownMin);
            state.CooldownUntil = until;
            PersistChatState(state.ChatId, state.LastSummary, until);
            _log.LogInformation("[{Chat}] 连续 {N} 条无人接话，冷却至 {Until}",
                Mask(state.ChatId), state.ConsecutiveUnanswered, TimeText.Format(until));
        }

        // 正常回复也算一次"开口"，把主动接话的节拍往后推。
        if (cfg.ActiveTickSec > 0)
        {
            lock (state.Sync)
            {
                state.NextCadenceAt = now.AddSeconds(cfg.ActiveTickSec);
            }
        }
    }

    private async Task<WebSearchResponse> RunWebSearchAsync(string query, int count)
    {
        if (_webSearch is null)
        {
            return WebSearchResponse.Fail("E_SEARCH_CONFIG", "未配置搜索客户端");
        }

        try
        {
            var client = _webSearch.Get(_config.Raw.Llm);
            return await client.SearchAsync(query, count, _cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!_cts.Token.IsCancellationRequested)
        {
            return WebSearchResponse.Fail("E_SEARCH_TIMEOUT", "搜索超时");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return WebSearchResponse.Fail("E_SEARCH_EXCEPTION", ex.Message);
        }
    }

    private void MarkToolFailure(string requestId, int latencyMs, string errorCode)
    {
        _db.Exec("UPDATE request_log SET error_code=@e, latency_ms=@l WHERE request_id=@id",
            ("@e", errorCode), ("@l", latencyMs), ("@id", requestId));
    }

    private static LlmUsage AddUsage(LlmUsage first, LlmUsage second) => new(
        first.PromptTokens + second.PromptTokens,
        first.CacheHitTokens + second.CacheHitTokens,
        first.CacheMissTokens + second.CacheMissTokens,
        first.CompletionTokens + second.CompletionTokens);

    private static ToolUsageStage ToUsageStage(LlmResult result, string? model = null) => new(
        result.Usage.PromptTokens,
        result.Usage.CacheHitTokens,
        result.Usage.CacheMissTokens,
        result.Usage.CompletionTokens,
        result.LatencyMs,
        model);

    private static ToolTraceUsage BuildTraceUsage(
        ToolUsageStage decision,
        ToolUsageStage? summary,
        ToolUsageStage? final,
        int injectedTokens,
        EffectiveConfig cfg,
        string summaryModel) => new(
        decision,
        summary,
        final,
        injectedTokens,
        cfg.WebSearchMaxResults,
        cfg.WebSearchSummaryMaxChars,
        summaryModel);

    /// <summary>
    /// 会话中途的按需补充：这轮发言者 / 这轮聊到的事，如果前缀里没有，就挑几条补进尾部。
    /// <para>只补一次：补过的记进 <c>TailPersonIds</c> / <c>TailEventIds</c>，后面靠历史自己携带。</para>
    /// </summary>
    private (IReadOnlyList<PersonRow> Persons, IReadOnlyList<EventRow> Events) BuildSupplement(
        ChatState state, IReadOnlyList<IncomingMessage> batch, EffectiveConfig cfg)
    {
        if (!cfg.OnDemandMemory || batch.Count == 0)
        {
            return (Array.Empty<PersonRow>(), Array.Empty<EventRow>());
        }

        var limit = cfg.OnDemandMaxItems;
        var persons = new List<PersonRow>();
        var events = new List<EventRow>();

        var query = string.Join('\n', batch.Select(m => m.Content));
        var localInvolved = _identity.ListInvolved(state.ChatId, batch.Select(m => m.OpenId), query).ToArray();
        var involved = _memoryView?.MergeForRuntime(localInvolved) ?? localInvolved;
        var involvedIds = involved.Select(p => p.PersonId).ToArray();

        foreach (var person in involved.Where(HasProfile))
        {
            if (persons.Count + events.Count >= limit)
            {
                break;
            }

            if (state.PrefixPersonIds.Contains(person.PersonId) || state.TailPersonIds.Contains(person.PersonId))
            {
                continue;
            }

            persons.Add(person);
        }

        if (persons.Count + events.Count < limit)
        {
            var retrievedSupplement = _memoryView is not null
                ? _memoryView.Retrieve(state.ChatId, query, involved, cfg)
                : _retrieval.Retrieve(state.ChatId, query, involvedIds, cfg);
            foreach (var hit in retrievedSupplement
                         .OrderByDescending(h => h.Score))
            {
                if (persons.Count + events.Count >= limit)
                {
                    break;
                }

                var eventId = hit.Event.EventId;
                if (state.PrefixEventIds.Contains(eventId) || state.TailEventIds.Contains(eventId))
                {
                    continue;
                }

                if (events.Any(e => e.EventId == eventId))
                {
                    continue;
                }

                events.Add(hit.Event);
            }
        }

        return (persons, events);
    }

    private PromptTail BuildTail(ChatState state, IReadOnlyList<IncomingMessage> batch,
        IReadOnlyList<IncomingMessage> background, IReadOnlyList<PersonRow> extraPersons,
        IReadOnlyList<EventRow> extraEvents, EffectiveConfig cfg, bool firstTurn)
    {
        var tailMessages = batch.Select(m => new TailMessage(LabelOfLocked(state, m), FormatContent(m, cfg))).ToArray();
        var backgroundMessages = background.Select(m => new TailMessage(LabelOfLocked(state, m), FormatContent(m, cfg))).ToArray();

        return _assembler.BuildTail(new PromptTailContext(
            state.ChatId,
            state.DisplayName,
            state.Kind,
            _clock.UtcNow,
            tailMessages,
            cfg.ReplyLength,
            backgroundMessages,
            extraPersons,
            extraEvents,
            FirstTurn: firstTurn));
    }

    /// <summary>
    /// 让模型看到的单条消息内容：人打的文字 + OCR 块（如果已识别出可读文字）。
    /// OCR 块明确标注“可能有误”，只进动态尾部/历史，绝不进冻结前缀；
    /// OCR 文字不参与关键词/疑问句等触发启发式（TriggerEngine 只看 Content）。
    /// </summary>
    private static string FormatContent(IncomingMessage message, EffectiveConfig cfg)
    {
        var ocr = cfg.ImageOcrEnabled ? message.OcrText : null;
        if (string.IsNullOrWhiteSpace(ocr))
        {
            return message.Content;
        }

        var typed = TriggerEngine.IsOnlyNoise(message.Content) ? string.Empty : message.Content;
        return typed.Length == 0
            ? ImageTextProcessor.PromptLabel + "\n" + ocr
            : typed + "\n" + ImageTextProcessor.PromptLabel + "\n" + ocr;
    }

    private async Task<bool> DeliverAsync(ChatState state, ReplyPlan plan, string? mentionOpenId, string idemKey,
        string? replyToMessageId, EffectiveConfig cfg)
    {
        var delay = Delivery.TypingDelay(plan.Bubbles[0], cfg);
        if (delay > TimeSpan.Zero)
        {
            try
            {
                await Task.Delay(delay, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        for (var i = 0; i < plan.Bubbles.Count; i++)
        {
            if (i > 0)
            {
                var gap = Delivery.BubbleGap(cfg);
                if (gap > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(gap, _cts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return false;
                    }
                }
            }

            // 只改实际发出去的文本：真的被切成多条时，去掉气泡末尾的句号/分号。
            // plan.Bubbles 不动，所以会话历史、下一轮模型上下文、表情包匹配仍用带标点的原文。
            var text = plan.Bubbles[i];
            if (plan.Bubbles.Count > 1)
            {
                text = Delivery.StripBubbleTail(text);
            }

            var message = new OutgoingMessage(
                state.ChatId,
                state.Kind,
                text,
                i == 0 ? mentionOpenId : null,
                replyToMessageId,
                $"{idemKey}:{i}");

            try
            {
                await _adapter.SendAsync(message, _cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "[{Chat}] 气泡发送失败", Mask(state.ChatId));
                _wal.Add(state.Session?.SessionId ?? "-", WalStore.KindSend,
                    System.Text.Json.JsonSerializer.Serialize(message));
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 正文发出后按关键词匹配图片库，可能追加一张表情包。
    /// <para>
    /// 顺序：算分（命中次数 × 关键词权重）→ 未启用 / 未过阈值淘汰 → 取得分最高（同分取 id 小的）
    /// → 全局概率掷骰子 → 发送。发送失败只记日志，不影响已经发出的回复。
    /// </para>
    /// <para>
    /// 被动 / 主动：带 msg_id 是 QQ 的被动回复（@ 模式、全量模式下 5 分钟内的普通回复都走这条）；
    /// 主动接话或消息超过 4.5 分钟时没有 msg_id，只能按主动消息发，可用参数关掉。
    /// </para>
    /// </summary>
    private async Task TrySendStickerAsync(ChatState state, string replyText, string? replyToMessageId,
        string idemKey, EffectiveConfig cfg)
    {
        if (_stickers is null || !cfg.StickerEnabled)
        {
            return;
        }

        StickerScore? best = null;
        var roll = 0d;
        var probability = cfg.StickerProbability;
        var mode = string.IsNullOrWhiteSpace(replyToMessageId) ? "active" : "passive";

        try
        {
            var now = _clock.UtcNow;

            if (cfg.StickerCooldownSec > 0
                && _stickers.LastSentAt(state.ChatId) is { } lastSent
                && now - lastSent < TimeSpan.FromSeconds(cfg.StickerCooldownSec))
            {
                return;
            }

            var stickers = _stickers.List(enabledOnly: true);
            if (stickers.Count == 0)
            {
                return;
            }

            best = StickerMatch.Best(StickerMatch.Score(replyText, stickers, cfg.StickerMinWeight));
            if (best is null)
            {
                return;
            }

            if (mode == "active" && !cfg.StickerActiveWhenNoMsg)
            {
                LogSticker(best, 0, "skipped_active", mode);
                _log.LogInformation("[{Chat}] 表情包跳过：这一轮没有可被动回复的 msg_id，且主动发送已关闭",
                    Mask(state.ChatId));
                return;
            }

            roll = StickerRoll();
            if (roll >= probability)
            {
                LogSticker(best, roll, "skipped_probability", mode);
                return;
            }

            var path = _stickers.ResolvePath(best.Sticker);
            if (path is null)
            {
                LogSticker(best, roll, "failed", mode);
                _log.LogWarning("[{Chat}] 表情包 #{Id} 的图片文件不见了，已跳过",
                    Mask(state.ChatId), best.Sticker.StickerId);
                return;
            }

            // 和上一条气泡之间留一点空隙，别像同时甩出来的。
            var gap = Delivery.BubbleGap(cfg);
            if (gap > TimeSpan.Zero)
            {
                await Task.Delay(gap, _cts.Token).ConfigureAwait(false);
            }

            var outgoing = new OutgoingMessage(
                state.ChatId,
                state.Kind,
                string.Empty,
                null,
                replyToMessageId,
                $"{idemKey}:sticker",
                new OutgoingSticker(best.Sticker.StickerId, path, best.Sticker.ContentType, best.Sticker.OriginalName));

            await _adapter.SendAsync(outgoing, _cts.Token).ConfigureAwait(false);

            _stickers.MarkSent(best.Sticker.StickerId, now);
            LogSticker(best, roll, "sent", mode);

            _log.LogInformation(
                "[{Chat}] 表情包 #{Id} 已发送（得分 {Score}/{Threshold}，roll {Roll:F2} < {Probability:F2}，{Mode}）",
                Mask(state.ChatId), best.Sticker.StickerId, best.Score, best.Threshold, roll, probability,
                mode == "passive" ? "被动回复" : "主动消息");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 表情包发送失败（正文已正常发出）", Mask(state.ChatId));
            if (best is not null)
            {
                LogSticker(best, roll, "failed", mode);
            }
        }

        void LogSticker(StickerScore score, double rollValue, string result, string sendMode)
        {
            _stickers!.Log(new StickerAttempt(
                state.ChatId,
                score.Sticker.StickerId,
                score.Sticker.Keywords,
                score.Score,
                score.Threshold,
                probability,
                rollValue,
                result,
                sendMode,
                ClipForLog(replyText, 80),
                _clock.UtcNow));
        }
    }

    private static string ClipForLog(string text, int limit)
    {
        var flat = text.Replace('\n', ' ').Trim();
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }

    /// <summary>命中任一屏蔽词即返回 true（子串匹配，英文不区分大小写）。</summary>
    private static bool MatchBlockedKeyword(IReadOnlyList<string> blocked, string content, out string hit)
    {
        foreach (var word in blocked)
        {
            if (content.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                hit = word;
                return true;
            }
        }

        hit = string.Empty;
        return false;
    }

    // ------------------------------------------------------------------ 轮换

    private async Task CheckRotationsAsync()
    {
        var now = _clock.UtcNow;
        foreach (var state in _chats.Values)
        {
            var session = state.Session;
            if (session is null || session.State != SessionState.Active)
            {
                continue;
            }

            bool hasPending;
            lock (state.Sync)
            {
                hasPending = state.Pending.Count > 0;
            }

            if (hasPending)
            {
                continue; // 有消息待回：先回完再轮换（文档 3.3.3）
            }

            var cfg = _config.ForChat(state.ChatId);
            if (!string.Equals(state.Fingerprint, Fingerprint(cfg), StringComparison.Ordinal))
            {
                await RotateAsync(state, RotationReason.Manual, "破坏缓存的配置发生变更").ConfigureAwait(false);
                continue;
            }

            var historyTokens = _estimator.EstimateMessages(session.Turns.Select(t => t.Content));
            var check = _sessions.Check(session, cfg, historyTokens, now);
            if (check.ShouldRotate)
            {
                await RotateAsync(state, check.Reason, check.Detail).ConfigureAwait(false);
            }
        }
    }

    private async Task RotateAsync(ChatState state, RotationReason reason, string detail)
    {
        await state.Gate.WaitAsync(_cts.Token).ConfigureAwait(false);
        try
        {
            var session = state.Session;
            if (session is null || session.State != SessionState.Active)
            {
                return;
            }

            var cfg = _config.ForChat(state.ChatId);
            _log.LogInformation("[{Chat}] 轮换开启（{Reason}）：{Detail}", Mask(state.ChatId), reason, detail);

            if (session.Turns.Count == 0)
            {
                CloseSession(state, session, reason);
                return;
            }

            session.BeginSummarizing();
            await SummarizeAsync(state, session, cfg).ConfigureAwait(false);
            CloseSession(state, session, reason);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "[{Chat}] 轮换失败", Mask(state.ChatId));
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task SummarizeAsync(ChatState state, Session session, EffectiveConfig cfg)
    {
        var model = cfg.SummaryModel.Length > 0 ? cfg.SummaryModel : cfg.Model;
        // 总结只读取“此刻启用”的全局状态；关闭的模块不进系统前缀，也不进总结指令。
        var observedAt = _clock.UtcNow;
        var requestedMind = _config.Raw.Mind;
        var mindSnapshot = _mind.Snapshot(observedAt);
        var instruction = SummaryParser.BuildInstruction(
            requestedMind.MoodEnabled, requestedMind.SelfMemoryEnabled, mindSnapshot,
            requestedMind.EffectiveSelfMemoryLimit);
        var messages = new List<PromptMessage>(session.Turns.Count + 2)
        {
            new("system", BuildSummarySystem(state, session, _config.Raw.Persona, mindSnapshot)),
        };
        messages.AddRange(session.Turns.Select(t =>
            new PromptMessage(t.Role, ToolProtocol.StripInjectedBlock(t.Content))));
        messages.Add(new PromptMessage("user", instruction));

        var requestId = Guid.NewGuid().ToString("N")[..16];
        var maxTokens = Math.Max(256, _config.Raw.Llm.MaxOutputTokens);
        if (requestedMind.SelfMemoryEnabled)
        {
            // 专属记忆上限允许到 800 字，总结输出预算必须留得出完整 SELF 行和其他记忆操作。
            maxTokens = Math.Max(maxTokens, requestedMind.EffectiveSelfMemoryLimit + 256);
        }

        // 先把"要发给模型的总结请求"落库：配置页点开会话时，看到的就是这份原文。
        _summaryRecords.Begin(session.SessionId, state.ChatId, requestId, model,
            messages.Select(m => new SummaryMessage(m.Role, m.Content)).ToArray(), TimeUtil.NowUnix());

        _requestLog.Insert(new RequestLogRow(
            requestId, session.SessionId, state.ChatId, 0, "summary", model, TimeUtil.NowUnix(),
            session.PrefixHash ?? string.Empty, session.PrefixTokens, null, null, null, null, null, null, null,
            false, null, null, false, null));

        var result = await _models.Get(_config.Raw.Llm).CompleteAsync(
            new ChatCompletionRequest(model, messages, Math.Max(0.1, cfg.Temperature * 0.7), maxTokens, cfg.Thinking),
            _cts.Token).ConfigureAwait(false);

        if (!result.Ok)
        {
            _log.LogWarning("[{Chat}] 总结请求失败 {Code}，写入 WAL", Mask(state.ChatId), result.ErrorCode);
            _summaryRecords.Fail(session.SessionId, result.ErrorCode, TimeUtil.NowUnix());
            _wal.Add(session.SessionId, WalStore.KindSummary,
                System.Text.Json.JsonSerializer.Serialize(new { chatId = state.ChatId, error = result.ErrorCode }));
            return;
        }

        var parsed = SummaryParser.Parse(result.Text);
        var attempts = 0;
        while (true)
        {
            var problems = SummaryParser.StateDecisionProblems(
                parsed, requestedMind.MoodEnabled, requestedMind.SelfMemoryEnabled);
            var usable = parsed.HasOps || parsed.IsNone;
            var incompleteNone = parsed.IsNone && !parsed.HasOps && problems.Count > 0;
            if (usable && !incompleteNone && problems.Count == 0)
            {
                break;
            }

            if (attempts >= cfg.RetryOnParseFail)
            {
                break;
            }

            attempts++;
            _log.LogWarning("[{Chat}] 总结格式或必填状态不合格，重试 {N}：{Problems}",
                Mask(state.ChatId), attempts, string.Join("；", problems));

            var retryMessages = new List<PromptMessage>(messages)
            {
                new("assistant", result.Text ?? string.Empty),
                new("user", SummaryParser.BuildRetryHint(
                    requestedMind.MoodEnabled, requestedMind.SelfMemoryEnabled, problems)),
            };

            result = await _models.Get(_config.Raw.Llm).CompleteAsync(
                new ChatCompletionRequest(model, retryMessages, Math.Max(0.1, cfg.Temperature * 0.5), maxTokens, cfg.Thinking),
                _cts.Token).ConfigureAwait(false);

            if (!result.Ok)
            {
                break;
            }

            parsed = SummaryParser.Parse(result.Text);
        }

        var finalProblems = SummaryParser.StateDecisionProblems(
            parsed, requestedMind.MoodEnabled, requestedMind.SelfMemoryEnabled);
        var finalUsable = parsed.HasOps || parsed.IsNone;
        var finalParseOk = finalUsable && !(parsed.IsNone && !parsed.HasOps && finalProblems.Count > 0)
                           && finalProblems.Count == 0;
        _db.Exec(
            "UPDATE request_log SET parse_ok=@ok, prompt_tokens=@p, cache_hit_tokens=@h, completion_tokens=@c, latency_ms=@lat WHERE request_id=@id",
            ("@ok", finalParseOk ? 1 : 0),
            ("@p", result.Usage.PromptTokens),
            ("@h", result.Usage.CacheHitTokens),
            ("@c", result.Usage.CompletionTokens),
            ("@lat", result.LatencyMs),
            ("@id", requestId));

        if (!finalUsable)
        {
            _log.LogError("[{Chat}] 总结解析失败，原文入 WAL（kind=summary_raw）", Mask(state.ChatId));
            _summaryRecords.Complete(session.SessionId, result.Text, attempts, parseOk: false, isNone: false,
                applied: 0, skipped: 0, batchId: null, parsed.Warnings, Array.Empty<string>(), TimeUtil.NowUnix());
            _wal.Add(session.SessionId, WalStore.KindSummaryRaw,
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    chatId = state.ChatId,
                    raw = result.Text,
                    moodEnabled = requestedMind.MoodEnabled,
                    selfMemoryEnabled = requestedMind.SelfMemoryEnabled,
                    baseSelfRevision = mindSnapshot.SelfRevision,
                    observedAt = TimeUtil.Unix(observedAt),
                }));
            return;
        }

        if (parsed.IsNone && !parsed.HasOps)
        {
            if (finalProblems.Count == 0)
            {
                _log.LogInformation("[{Chat}] 本轮无新增记忆（NONE）", Mask(state.ChatId));
                _summaryRecords.Complete(session.SessionId, result.Text, attempts, parseOk: true, isNone: true,
                    applied: 0, skipped: 0, batchId: null, parsed.Warnings, Array.Empty<string>(), TimeUtil.NowUnix());
            }
            else
            {
                var stateWarnings = parsed.Warnings
                    .Concat(finalProblems.Select(p => "总结缺少必填状态决定：" + p)).ToArray();
                _log.LogWarning("[{Chat}] 总结未完成必填状态决定，未写入任何状态：{Problems}",
                    Mask(state.ChatId), string.Join("；", finalProblems));
                _summaryRecords.Complete(session.SessionId, result.Text, attempts, parseOk: false, isNone: true,
                    applied: 0, skipped: finalProblems.Count, batchId: null, stateWarnings,
                    Array.Empty<string>(), TimeUtil.NowUnix());
            }
        }
        else
        {
            var labelToOpenId = state.Labels
                .GroupBy(kv => kv.Value)
                .ToDictionary(g => g.Key, g => g.First().Key, StringComparer.Ordinal);

            var applied = _summaryApplier.Apply(state.ChatId, session.SessionId, parsed, cfg, labelToOpenId);
            var currentMind = _config.Raw.Mind;
            var mindResult = ApplyMindOps(
                parsed,
                requestedMind.MoodEnabled && currentMind.MoodEnabled,
                requestedMind.SelfMemoryEnabled && currentMind.SelfMemoryEnabled,
                mindSnapshot.SelfRevision,
                observedAt,
                applied.BatchId);
            var warnings = applied.Warnings.Concat(mindResult.Warnings)
                .Concat(finalProblems.Select(p => "总结未完成必填状态决定：" + p)).ToArray();
            var lines = applied.AppliedDescriptions
                .Concat(mindResult.AppliedLines.Select(line => line.Length > 60 ? line[..60] + "…" : line))
                .ToArray();
            _log.LogInformation("[{Chat}] 记忆入库 batch={Batch} 成功 {Applied} 跳过 {Skipped}",
                Mask(state.ChatId), applied.BatchId, applied.Applied + mindResult.Applied,
                applied.Skipped + mindResult.Skipped);

            foreach (var warning in warnings)
            {
                _log.LogWarning("[{Chat}] 入库告警：{Warning}", Mask(state.ChatId), warning);
            }

            _summaryRecords.Complete(session.SessionId, result.Text, attempts, parseOk: finalParseOk, isNone: false,
                applied.Applied + mindResult.Applied,
                applied.Skipped + mindResult.Skipped + finalProblems.Count,
                applied.BatchId, warnings, lines, TimeUtil.NowUnix());
        }

        var rolling = BuildRollingSummary(session.Turns);
        if (rolling.Length > 0)
        {
            state.LastSummary = rolling;
            PersistChatState(state.ChatId, rolling, state.CooldownUntil);
        }
    }

    /// <summary>
    /// 会话中途关闭模块或改立场后，总结不能继续沿用旧前缀里的那些块：
    /// 用不含立场/动态状态的底稿按当前开关重装；配置没变时仍复用会话冻结前缀。
    /// </summary>
    private string BuildSummarySystem(ChatState state, Session session, PersonaSettings persona, MindSnapshot snapshot)
    {
        var full = session.SummaryPrefixText ?? session.PrefixText ?? string.Empty;
        if (state.SessionMindSettings is null || state.SessionStanceText is null)
        {
            return full;
        }

        var settings = _config.Raw.Mind;
        var stance = PromptAssembler.RenderStance(persona) ?? string.Empty;
        var unchanged = state.SessionMindSettings.MoodEnabled == settings.MoodEnabled
                        && state.SessionMindSettings.SelfMemoryEnabled == settings.SelfMemoryEnabled
                        && string.Equals(state.SessionStanceText, stance, StringComparison.Ordinal);
        if (unchanged || string.IsNullOrEmpty(session.SummaryBasePrefixText))
        {
            return full;
        }

        var builder = new StringBuilder(session.SummaryBasePrefixText.TrimEnd());
        if (stance.Length > 0)
        {
            builder.AppendLine().AppendLine().AppendLine(stance);
        }

        PromptAssembler.AppendMind(builder, MindPrompt.FromSnapshot(snapshot, settings));
        return builder.ToString();
    }

    /// <summary>
    /// 把总结里的 MOOD / SELF 行落到全局状态。开关在“请求时”和“提交时”都要启用；
    /// 任何一项被关闭时既不发送给模型，也不会在这里写入。
    /// </summary>
    private MindApplyResult ApplyMindOps(SummaryParseResult parsed, bool moodAllowed, bool selfAllowed,
        long baseSelfRevision, DateTimeOffset observedAt, string batchId)
    {
        var warnings = new List<string>();
        var lines = new List<string>();
        var skipped = 0;

        var moodOps = parsed.Ops.Where(op => op.Kind == SummaryOpKind.Mood).ToList();
        var emptySelfOps = parsed.Ops
            .Where(op => op.Kind == SummaryOpKind.SelfMemory && string.IsNullOrWhiteSpace(op.Fields[1]))
            .ToList();
        var selfOps = parsed.Ops
            .Where(op => op.Kind == SummaryOpKind.SelfMemory && !string.IsNullOrWhiteSpace(op.Fields[1]))
            .ToList();
        var selfKeepOps = parsed.Ops.Where(op => op.Kind == SummaryOpKind.SelfKeep).ToList();
        var selfDecisions = selfOps.Count + selfKeepOps.Count;
        if (emptySelfOps.Count > 0)
        {
            skipped += emptySelfOps.Count;
            warnings.Add("SELF 禁止输出空内容清空专属记忆；如需保持原样请输出 SELF_KEEP");
        }

        SummaryOp? moodOp = null;
        if (moodOps.Count > 1)
        {
            skipped += moodOps.Count;
            warnings.Add("MOOD 出现多行，无法判断采用哪一行，本次心情更新已跳过");
        }
        else if (moodOps.Count == 1)
        {
            if (moodAllowed)
            {
                moodOp = moodOps[0];
            }
            else
            {
                skipped++;
                warnings.Add("心情已关闭，跳过本次 MOOD 更新");
            }
        }

        SummaryOp? selfOp = null;
        if (selfDecisions > 1)
        {
            skipped += selfDecisions;
            warnings.Add("SELF_KEEP / SELF 出现多个决定，无法判断采用哪一个，本次专属记忆更新已跳过");
        }
        else if (selfDecisions == 1)
        {
            if (!selfAllowed)
            {
                skipped++;
                warnings.Add("专属记忆已关闭，跳过本次 SELF 决定");
            }
            else if (selfOps.Count == 1)
            {
                selfOp = selfOps[0];
            }
            // SELF_KEEP 是合法的“明确保持原样”，不调用写入。
        }

        string? mood = null;
        int? strength = null;
        if (moodOp is not null)
        {
            mood = moodOp.Fields[1];
            strength = int.Parse(moodOp.Fields[2], System.Globalization.CultureInfo.InvariantCulture);
        }

        var hasSelf = selfOp is not null;
        var result = _mind.Apply(new MindOps(
            moodOp is not null,
            mood,
            strength,
            selfAllowed,
            hasSelf,
            hasSelf ? selfOp!.Fields[1] : null,
            baseSelfRevision,
            observedAt,
            batchId,
            _config.Raw.Mind.EffectiveSelfMemoryLimit));

        warnings.AddRange(result.Warnings);
        lines.AddRange(result.AppliedLines);
        return new MindApplyResult(
            result.Applied,
            skipped + result.Skipped,
            warnings,
            lines);
    }

    private void CloseSession(ChatState state, Session session, RotationReason reason)
    {
        session.Close(reason, _clock.UtcNow);
        _sessions.MarkClosed(session);
        _identity.ResetSession(state.ChatId);

        state.Session = null;
        state.Seq = 0;
        state.Fingerprint = null;

        // 会话已经结束，之前攒的"未读"通通作废——留着只会在下次被叫时冒充当前对话。
        lock (state.Sync)
        {
            state.Unseen.Clear();
        }

        // 标签保留：IdentityService 的缓存已经在上一行被重置，下次该人发言时会重新解析出最新标签。
        // 清空反而会让"总结期间缓冲的消息"在新会话里丢掉发言人身份。

        lock (state.Sync)
        {
            if (state.SummarizingBuffer.Count > 0)
            {
                var buffer = state.SummarizingBuffer.ToArray();
                state.SummarizingBuffer.Clear();
                state.Pending.InsertRange(0, buffer);
                state.FirstPendingAt ??= buffer[0].Timestamp;
                state.LastMessageAt ??= buffer[^1].Timestamp;
            }
        }

        _log.LogInformation("[{Chat}] 会话 {Session} 关闭（{Reason}），上下文已释放",
            Mask(state.ChatId), session.SessionId, reason);
    }

    /// <summary>
    /// "上轮摘要"不额外花一次请求：从最后几轮对话里本地压一句，60 字。换连续性，成本为零。
    /// </summary>
    private static string BuildRollingSummary(IReadOnlyList<SessionTurn> turns)
    {
        var lastAssistant = turns.LastOrDefault(t => t.Role == "assistant" && t.Kind == TurnKind.History)?.Content;
        var lastUserTurn = turns.LastOrDefault(t => t.Role == "user" && t.Kind == TurnKind.DynamicTail)?.Content;

        var lastUserMessages = string.Empty;
        if (!string.IsNullOrEmpty(lastUserTurn))
        {
            var withoutSearch = ToolProtocol.StripInjectedBlock(lastUserTurn);
            var index = withoutSearch.IndexOf("【消息】", StringComparison.Ordinal);
            lastUserMessages = index >= 0 ? withoutSearch[(index + 4)..].Trim() : withoutSearch;
        }

        var builder = new StringBuilder();
        if (lastUserMessages.Length > 0)
        {
            builder.Append("聊到").Append(Trim(lastUserMessages, 30));
        }

        if (!string.IsNullOrWhiteSpace(lastAssistant))
        {
            if (builder.Length > 0)
            {
                builder.Append('，');
            }

            builder.Append("我回了").Append(Trim(lastAssistant, 24));
        }

        return Trim(builder.ToString(), 60);
    }

    private static string Trim(string text, int limit)
    {
        var flat = text.Replace('\n', ' ').Trim();
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }

    // ------------------------------------------------------------------ 恢复

    private async Task RecoverAsync(CancellationToken token)
    {
        foreach (var item in _wal.Pending())
        {
            try
            {
                switch (item.Kind)
                {
                    case WalStore.KindSend:
                        // 已生成未确认：绝不重发（文档 3.2.3 第 2 条）。
                        _wal.Remove(item.Id);
                        _log.LogInformation("丢弃未确认的发送意图，避免重复发送");
                        break;

                    case WalStore.KindSummaryRaw:
                        ReplaySummaryRaw(item);
                        break;

                    default:
                        _log.LogInformation("WAL 项 {Kind} 待后台重试", item.Kind);
                        break;
                }
            }
            catch (Exception ex)
            {
                _wal.Fail(item.Id, ex.Message);
            }
        }

        foreach (var (sessionId, chatId) in _sessions.ListOrphans())
        {
            if (token.IsCancellationRequested)
            {
                break;
            }

            var session = _sessions.TryResume(sessionId);
            if (session is null)
            {
                continue;
            }

            _log.LogInformation("崩溃恢复：会话 {Session} 降级为 SUMMARIZING 补总结", sessionId);
            var state = _chats.GetOrAdd(chatId, id => new ChatState(id));
            state.Session = session;
            await RotateAsync(state, RotationReason.Error, "进程重启后补总结").ConfigureAwait(false);
        }
    }

    private void ReplaySummaryRaw(WalItem item)
    {
        using var payload = System.Text.Json.JsonDocument.Parse(item.Payload);
        var chatId = payload.RootElement.TryGetProperty("chatId", out var chatElement) ? chatElement.GetString() : null;
        var raw = payload.RootElement.TryGetProperty("raw", out var rawElement) ? rawElement.GetString() : null;
        if (chatId is null || raw is null)
        {
            _wal.Remove(item.Id);
            return;
        }

        var parsed = SummaryParser.Parse(raw);
        if (!parsed.HasOps)
        {
            _wal.Fail(item.Id, "仍无法解析");
            return;
        }

        var cfg = _config.ForChat(chatId);
        var applied = _summaryApplier.Apply(chatId, item.SessionId, parsed, cfg, new Dictionary<string, string>());
        var root = payload.RootElement;
        var requestedMood = root.TryGetProperty("moodEnabled", out var moodFlag) && moodFlag.ValueKind == System.Text.Json.JsonValueKind.True;
        var requestedSelf = root.TryGetProperty("selfMemoryEnabled", out var selfFlag) && selfFlag.ValueKind == System.Text.Json.JsonValueKind.True;
        var baseRevision = root.TryGetProperty("baseSelfRevision", out var revisionElement) && revisionElement.TryGetInt64(out var revision)
            ? revision
            : 0;
        var observedAt = root.TryGetProperty("observedAt", out var observedElement) && observedElement.TryGetInt64(out var observedUnix)
            ? TimeUtil.FromUnix(observedUnix)
            : TimeUtil.FromUnix(TimeUtil.NowUnix());
        var currentMind = _config.Raw.Mind;
        var mindResult = ApplyMindOps(
            parsed,
            requestedMood && currentMind.MoodEnabled,
            requestedSelf && currentMind.SelfMemoryEnabled,
            baseRevision,
            observedAt,
            applied.BatchId);
        var warnings = applied.Warnings.Concat(mindResult.Warnings).ToArray();
        var lines = applied.AppliedDescriptions
            .Concat(mindResult.AppliedLines.Select(line => line.Length > 60 ? line[..60] + "…" : line))
            .ToArray();
        _summaryRecords.MarkApplied(item.SessionId, applied.BatchId,
            applied.Applied + mindResult.Applied, applied.Skipped + mindResult.Skipped,
            warnings, lines, TimeUtil.NowUnix());
        _log.LogInformation("WAL 重放总结：batch={Batch} 成功 {Applied}",
            applied.BatchId, applied.Applied + mindResult.Applied);
        _wal.Remove(item.Id);
    }

    // ------------------------------------------------------------------ 辅助

    private void AppendTurn(ChatState state, Session session, SessionTurn turn)
    {
        session.AppendTurn(turn);
        _sessions.SaveTurn(session, turn, session.Turns.Count);
    }

    private void BufferPending(ChatState state, IReadOnlyList<IncomingMessage> batch)
    {
        var cfg = _config.ForChat(state.ChatId);
        lock (state.Sync)
        {
            var room = Math.Max(0, cfg.PendingBufferMax - state.SummarizingBuffer.Count);
            state.SummarizingBuffer.AddRange(batch.Take(room));
        }

        _log.LogInformation("[{Chat}] 总结期间收到 {Count} 条消息，进入 pending_buffer", Mask(state.ChatId), batch.Count);
    }

    private void SaveMessage(IncomingMessage message, string label)
    {
        var id = message.MessageId ?? Guid.NewGuid().ToString("N")[..20];
        _db.Exec(
            """
            INSERT OR REPLACE INTO message(message_id, chat_id, open_id, sender_label, content, at, mentions_bot, reply_to)
            VALUES(@id, @chat, @open, @label, @content, @at, @mention, @reply)
            """,
            ("@id", id),
            ("@chat", message.ChatId),
            ("@open", message.OpenId),
            ("@label", label),
            ("@content", message.Content),
            ("@at", TimeUtil.Unix(message.Timestamp)),
            ("@mention", message.MentionsBot ? 1 : 0),
            ("@reply", message.ReplyToMessageId));
    }

    private void PersistChatState(string chatId, string? summary, DateTimeOffset? cooldownUntil)
    {
        _db.Exec(
            """
            INSERT INTO chat_state(chat_id, last_summary, cooldown_until, updated_at)
            VALUES(@c, @s, @u, @t)
            ON CONFLICT(chat_id) DO UPDATE SET last_summary=@s, cooldown_until=@u, updated_at=@t
            """,
            ("@c", chatId),
            ("@s", summary ?? string.Empty),
            ("@u", cooldownUntil is null ? null : TimeUtil.Unix(cooldownUntil.Value)),
            ("@t", TimeUtil.NowUnix()));
    }

    private string? ResolveMention(ChatState state, string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return null;
        }

        var person = _identity.ResolveByLabel(state.ChatId, label);
        return person?.OpenId;
    }

    /// <summary>调用方必须已持有 state.Sync。</summary>
    private string LabelOfLocked(ChatState state, IncomingMessage message)
    {
        if (state.Labels.TryGetValue(message.OpenId, out var label))
        {
            return label;
        }

        return message.IsSelf ? _config.Raw.Persona.BotName : "群友??";
    }

    private string Fingerprint(EffectiveConfig cfg)
    {
        var persona = _config.Raw.Persona;
        var builder = new StringBuilder(512);
        builder.Append(cfg.Model).Append('|')
            .Append(persona.BotName).Append('|')
            .Append(persona.Persona).Append('|')
            .Append(persona.Rules).Append('|')
            .Append(persona.ExtraRules).Append('|')
            .Append(PromptAssembler.RenderStance(persona) ?? string.Empty).Append('|')
            .Append(_config.Raw.Mind.MoodEnabled).Append('|')
            .Append(_config.Raw.Mind.SelfMemoryEnabled);
        // 心情与专属记忆的“内容”故意不放进指纹：更新后只给新会话用，不能逼其他活动会话重建。
        if (_memoryView is not null)
        {
            builder.Append('|').Append(_memoryView.Fingerprint);
        }

        foreach (var spec in ParamRegistry.All.Where(s => s.BreaksCache))
        {
            builder.Append(';').Append(spec.Name).Append('=').Append(cfg.Params.GetNode(spec.Name)?.ToJsonString());
        }

        return PromptHasher.Compute(builder.ToString());
    }

    private bool IsPaused(string chatId)
    {
        return _config.IsPaused(chatId);
    }

    private static string Mask(string chatId) =>
        chatId.Length <= 10 ? chatId : chatId[..6] + "…" + chatId[^4..];

    /// <summary>空档案（只有 open_id 映射、没有名字/性格/评价/记忆）没有注入价值。</summary>
    private static bool HasProfile(PersonRow person) =>
        !string.IsNullOrWhiteSpace(person.Name)
        || !string.IsNullOrWhiteSpace(person.Personality)
        || !string.IsNullOrWhiteSpace(person.Evaluation)
        || !string.IsNullOrWhiteSpace(person.MemoryText);

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    private sealed class ChatState
    {
        public ChatState(string chatId) => ChatId = chatId;

        public string ChatId { get; }

        public object Sync { get; } = new();

        public SemaphoreSlim Gate { get; } = new(1, 1);

        public ChatKind Kind { get; set; } = ChatKind.Group;

        public string? DisplayName { get; set; }

        /// <summary>平台事件推出来的接收模式：true=全量，false=仅 @，null=还没见过事件。</summary>
        public bool? ReceivesAllGroupMessages { get; set; }

        public Session? Session { get; set; }

        public List<IncomingMessage> Pending { get; } = new();

        public List<IncomingMessage> Recent { get; } = new();

        public List<IncomingMessage> SummarizingBuffer { get; } = new();

        /// <summary>自上次成功回复以来、还没进过上下文的群聊发言。</summary>
        public List<IncomingMessage> Unseen { get; } = new();

        public Dictionary<string, string> Labels { get; } = new(StringComparer.Ordinal);

        public DateTimeOffset? FirstPendingAt { get; set; }

        public DateTimeOffset? LastMessageAt { get; set; }

        public DateTimeOffset? CooldownUntil { get; set; }

        /// <summary>下一次"主动接话"的时间点（active_tick_sec 开启时才有意义）。</summary>
        public DateTimeOffset? NextCadenceAt { get; set; }

        /// <summary>当前会话前缀里已经包含的人/事。</summary>
        public IReadOnlyList<int> PrefixPersonIds { get; set; } = Array.Empty<int>();

        public IReadOnlyList<long> PrefixEventIds { get; set; } = Array.Empty<long>();

        /// <summary>已经通过「按需补充」补进对话尾部的人/事（每会话一次）。</summary>
        public HashSet<int> TailPersonIds { get; } = new();

        public HashSet<long> TailEventIds { get; } = new();

        public int ConsecutiveUnanswered { get; set; }

        public string LastSummary { get; set; } = string.Empty;

        /// <summary>本会话开场时的立场/开关，用于判断总结时是否需要重新组装提示词。</summary>
        public string? SessionStanceText { get; set; }

        public MindSettings? SessionMindSettings { get; set; }

        public string? Fingerprint { get; set; }

        public int Seq { get; set; }
    }
}

public sealed record ChatSnapshot(
    string ChatId,
    ChatKind Kind,
    string? DisplayName,
    string? SessionId,
    SessionState State,
    int TurnCount,
    int PendingCount,
    DateTimeOffset? CooldownUntil,
    string? PrefixHash,
    DateTimeOffset? LastActivityAt,
    bool? ReceivesAllGroupMessages);

/// <summary>按当前 API Key / 地址缓存客户端，配置页改了 key 不必重启进程。</summary>
public sealed class ModelProvider : IDisposable
{
    private readonly ILogger<DeepSeekChatModel>? _log;
    private readonly Func<LlmSettings, IChatModel> _factory;
    private readonly object _gate = new();
    private (string BaseUrl, string Key, int Timeout, IChatModel Model)? _cached;

    public ModelProvider(ILogger<DeepSeekChatModel>? log = null, Func<LlmSettings, IChatModel>? factory = null)
    {
        _log = log;
        _factory = factory ?? (settings => new DeepSeekChatModel(settings, _log));
    }

    public IChatModel Get(LlmSettings settings)
    {
        lock (_gate)
        {
            if (_cached is { } cached
                && cached.BaseUrl == settings.BaseUrl
                && cached.Key == settings.ApiKey
                && cached.Timeout == settings.TimeoutSeconds)
            {
                return cached.Model;
            }

            var model = _factory(settings);
            _cached = (settings.BaseUrl, settings.ApiKey, settings.TimeoutSeconds, model);
            return model;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            (_cached?.Model as IDisposable)?.Dispose();
            _cached = null;
        }
    }
}
