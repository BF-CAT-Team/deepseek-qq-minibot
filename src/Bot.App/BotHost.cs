using Bot.Core;
using Bot.Core.Abstractions;
using Bot.Core.Config;
using Bot.Core.Llm;
using Bot.Core.Memory;
using Bot.Core.Runtime;
using Bot.Core.Search;
using Bot.Core.Text;
using Bot.Core.Vision;
using Bot.QQ;
using Bot.SnowLuma;
using Microsoft.Extensions.Logging;

namespace Bot.App;

/// <summary>
/// 组装并托管整个机器人：数据库 → 记忆 → 运行时 → 适配器 → 本地配置页。
/// <para>切换适配器（mock ↔ qq）需要重启进程；其余设置可以热更新。</para>
/// </summary>
public sealed class BotHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private readonly ModelProvider _models;
    private readonly WebSearchProvider _webSearch;
    private AppSettings _settings;
    private readonly string? _settingsLoadError;
    private bool _started;

    public BotHost()
    {
        _settings = SettingsStore.Load(AppPaths.SettingsFile, out _settingsLoadError);
        ActiveConnection = AppPaths.ResolveConnectionType(_settings);
        Profile = AppPaths.ResolveProfile(ActiveConnection);
        Directory.CreateDirectory(Profile.Root);
        Directory.CreateDirectory(Profile.LogDirectory);
        Directory.CreateDirectory(Profile.StickerDirectory);
        LoggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(new FileLoggerProvider(Profile.LogDirectory));
        });

        Log = LoggerFactory.CreateLogger<BotHost>();
        _models = new ModelProvider(LoggerFactory.CreateLogger<Bot.Core.Llm.DeepSeekChatModel>());
        _webSearch = new WebSearchProvider();
#if NO_OCR
        Ocr = new UnavailableOcrEngine();
#else
        Ocr = new WindowsOcrEngine();
#endif
        Vision = new DeepSeekVisionEngine(() => _settings.Llm, LoggerFactory.CreateLogger<DeepSeekVisionEngine>());
        Db = new Db(Profile.DbFile);
        // 真实连接（官方 QQ / SnowLuma）共用 data\mind.db；Mock 单独隔离，避免试聊污染真实状态。
        var mindPath = ActiveConnection == "mock"
            ? Path.Combine(Profile.Root, "mind.db")
            : Path.Combine(AppPaths.Root, "mind.db");
        MindDb = new Db(mindPath);
    }

    public ILoggerFactory LoggerFactory { get; }

    public ILogger<BotHost> Log { get; }

    /// <summary>本地图片 OCR 引擎（Windows 自带）。功能默认关闭；开关在调参页「图片识别」。</summary>
    public IOcrEngine Ocr { get; }

    /// <summary>DeepSeek 图像理解引擎（复用聊天 API Key / Base URL，模型由 image_ds_model 单独指定）。</summary>
    public IVisionEngine Vision { get; }

    /// <summary>识图缓存：摘要与元数据存库，预览图片落盘在 Profile.VisionCacheDirectory。</summary>
    public VisionCacheStore VisionCache { get; private set; } = null!;

    public Db Db { get; }

    public Db MindDb { get; }

    public MindStateStore Mind { get; private set; } = null!;

    public GrowthStore Growth { get; private set; } = null!;

    public ProfileStorage Profile { get; }

    public string LogDirectory => Profile.LogDirectory;

    public string DataDirectory => Profile.Root;

    public string ActiveConnection { get; }

    public UnifiedMemoryView UnifiedMemory { get; private set; } = null!;

    public ConfigService Config { get; private set; } = new(new AppSettings());

    public TokenEstimator Estimator { get; } = new();

    /// <summary>三区组装器：运行时与调参页的提示词预览共用同一套规则。</summary>
    public PromptAssembler Assembler { get; private set; } = null!;

    /// <summary>只读：按当前参数渲染提示词框架（调参页用，不读取真实会话）。</summary>
    public PromptFrameworkService Framework { get; private set; } = null!;

    public MemoryOpLog OpLog { get; private set; } = null!;

    public IdentityService Identity { get; private set; } = null!;

    public EventStore Events { get; private set; } = null!;

    public RetrievalService Retrieval { get; private set; } = null!;

    public SessionManager Sessions { get; private set; } = null!;

    /// <summary>表情包图片库（图片落盘 + 元数据入库）。</summary>
    public StickerStore Stickers { get; private set; } = null!;

    /// <summary>只读：把某个会话当时发给 API 的 messages 还原出来（配置页"当前会话"用）。</summary>
    public SessionInspector Inspector { get; private set; } = null!;

    public WalStore Wal { get; private set; } = null!;

    public ChatRuntime Runtime { get; private set; } = null!;

    public IChatAdapter Adapter { get; private set; } = null!;

    public WebServer? Web { get; private set; }

    public ModelProvider Models => _models;

    public MockChatAdapter? MockAdapter => Adapter as MockChatAdapter;

    public AppSettings Settings => _settings;

    public string AdapterName => Adapter?.Name ?? "none";

    public async Task StartAsync()
    {
        if (_settingsLoadError is not null)
        {
            Log.LogWarning(_settingsLoadError);
        }

        Config = new ConfigService(_settings, ActiveConnection);
        foreach (var warning in Config.Warnings)
        {
            Log.LogWarning("配置告警：{Warning}", warning);
        }

        Db.Initialize();
        VisionCache = new VisionCacheStore(Db, Profile.VisionCacheDirectory);
        Mind = new MindStateStore(MindDb);
        Growth = new GrowthStore(MindDb);

        OpLog = new MemoryOpLog(Db);
        Identity = new IdentityService(Db, Config, SystemClock.Instance, OpLog);
        var clearedNames = Identity.CleanupDuplicateNames();
        if (clearedNames > 0)
        {
            Log.LogInformation("启动清理：{Count} 个重名人物已清掉名字（保留 person_id 更小的）", clearedNames);
        }

        Events = new EventStore(Db, SystemClock.Instance, OpLog, LoggerFactory.CreateLogger<EventStore>());
        Retrieval = new RetrievalService(Events, new BigramTokenizer(), LoggerFactory.CreateLogger<RetrievalService>());
        Sessions = new SessionManager(Db, SystemClock.Instance, LoggerFactory.CreateLogger<SessionManager>());
        Stickers = new StickerStore(Db, Profile.StickerDirectory);
        Wal = new WalStore(Db);
        Inspector = new SessionInspector(Db, Sessions, new RequestLogStore(Db), Estimator);
        Assembler = new PromptAssembler(Estimator);
        Framework = new PromptFrameworkService(Config, Assembler, Estimator, Mind, Growth);

        var summaryApplier = new SummaryApplier(
            Db, Identity, Events, OpLog, SystemClock.Instance, LoggerFactory.CreateLogger<SummaryApplier>());

        UnifiedMemory = CreateUnifiedMemory();
        Adapter = CreateAdapter();
        Runtime = new ChatRuntime(
            Db,
            SystemClock.Instance,
            Config,
            Identity,
            Events,
            Retrieval,
            Assembler,
            Sessions,
            new RequestLogStore(Db),
            Wal,
            summaryApplier,
            Estimator,
            Adapter,
            _models,
            LoggerFactory.CreateLogger<ChatRuntime>(),
            stickers: Stickers,
            memoryView: UnifiedMemory,
            mind: Mind,
            growth: Growth,
            ocr: Ocr,
            webSearch: _webSearch,
            vision: Vision,
            visionCache: VisionCache);

        Adapter.MessageReceived += message => Runtime.EnqueueAsync(message);

        await Adapter.StartAsync(_cts.Token).ConfigureAwait(false);
        await Runtime.StartAsync(_cts.Token).ConfigureAwait(false);

        Web = new WebServer(this, _settings.Server);
        await Web.StartAsync().ConfigureAwait(false);

        _started = true;

        Log.LogInformation("机器人已启动 v{Version}｜适配器={Adapter}｜图片 OCR={Ocr}｜DeepSeek 识图={Vision}｜数据目录={Root}",
            AppVersion.Current, AdapterName, Ocr.Status, Vision.Status, Profile.Root);
    }

    public void SaveSettings(AppSettings settings)
    {
        _settings = settings;
        SettingsStore.Save(AppPaths.SettingsFile, settings);
        Config.Update(settings);
        if (UnifiedMemory is not null)
        {
            UnifiedMemory.Enabled = settings.CrossSourceMemory.Enabled && UnifiedMemory.HasOther;
        }
    }

    public void RebuildSettings(Action<AppSettings> mutate)
    {
        mutate(_settings);
        SaveSettings(_settings);
    }

    private IChatAdapter CreateAdapter()
    {
        if (ActiveConnection == "qq")
        {
            var qq = _settings.Qq;
            if (string.IsNullOrWhiteSpace(qq.AppId) || string.IsNullOrWhiteSpace(qq.Secret))
            {
                Log.LogWarning("QQ 官方连接缺少 AppId / Secret，本次不启动消息收发");
                return new UnavailableChatAdapter("qq", "官方 QQ 配置不完整：请填写 AppID 和 AppSecret 后重启");
            }

            return new QqChatAdapter(qq, LoggerFactory.CreateLogger<QqChatAdapter>(), null, LoggerFactory.CreateLogger<Bot.QQ.QqGateway>());
        }

        if (ActiveConnection == "snowluma")
        {
            var snow = _settings.SnowLuma;
            if (!Uri.TryCreate(snow.WsUrl, UriKind.Absolute, out var uri)
                || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            {
                Log.LogWarning("SnowLuma WebSocket 地址无效，本次不启动消息收发");
                return new UnavailableChatAdapter("snowluma", "SnowLuma 地址无效：需要 ws:// 或 wss:// 地址，修改后重启");
            }

            return new SnowLumaAdapter(snow, LoggerFactory.CreateLogger<SnowLumaAdapter>());
        }

        return new MockChatAdapter();
    }

    private UnifiedMemoryView CreateUnifiedMemory()
    {
        Db? other = null;
        var otherPath = AppPaths.OtherDatabase(ActiveConnection);
        if (_settings.CrossSourceMemory.Enabled && ActiveConnection is "qq" or "snowluma" && File.Exists(otherPath))
        {
            try
            {
                other = new Db(otherPath, readOnly: true);
                _ = other.ScalarLong("SELECT COUNT(*) FROM person");
            }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "另一份记忆暂不可读，本次只使用当前连接自己的记忆：{Path}", otherPath);
                other?.Dispose();
                other = null;
            }
        }

        return new UnifiedMemoryView(
            Db,
            Identity,
            Events,
            Retrieval,
            Config,
            SystemClock.Instance,
            other,
            _settings.CrossSourceMemory.Enabled,
            LoggerFactory.CreateLogger<UnifiedMemoryView>());
    }

    public async Task StopAsync()
    {
        if (!_started)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            await Runtime.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.LogWarning(ex, "停止运行时出错");
        }

        if (Web is not null)
        {
            try
            {
                await Web.StopAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.LogWarning(ex, "停止配置页出错");
            }
        }

        await Adapter.DisposeAsync().ConfigureAwait(false);
        UnifiedMemory?.Dispose();
        _models.Dispose();
        _webSearch.Dispose();
        (Vision as IDisposable)?.Dispose();
        _started = false;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        LoggerFactory.Dispose();
        MindDb.Dispose();
        Db.Dispose();
        _cts.Dispose();
    }
}
