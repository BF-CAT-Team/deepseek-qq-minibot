using Bot.Core.Config;

namespace Bot.App;

/// <summary>某个连接类型独占的一套运行文件。官方保持历史根目录；其他连接放独立子目录。</summary>
public sealed record ProfileStorage(
    string Source,
    string Root,
    string DbFile,
    string LogDirectory,
    string StickerDirectory,
    string VisionCacheDirectory);

/// <summary>
/// 数据目录。优先绿色便携：exe 同级的 <c>data\</c>；不可写（例如装在 Program Files）时回落到
/// <c>%LOCALAPPDATA%\ChatBot</c>。用户拷走整个文件夹就等于搬走机器人。
/// </summary>
public static class AppPaths
{
    private static readonly Lazy<string> RootLazy = new(Resolve, isThreadSafe: true);

    public static string Root => RootLazy.Value;

    public static string SettingsFile => Path.Combine(Root, "settings.json");

    public static string DbFile => Path.Combine(Root, "bot.db");

    public static string LogDirectory => Path.Combine(Root, "logs");

    /// <summary>表情包图片目录（配置页上传的图片落在这里）。</summary>
    public static string StickerDirectory => Path.Combine(Root, "stickers");

    public static bool IsPortable { get; private set; }

    public static string ResolveConnectionType(AppSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.Connection.Type))
        {
            var value = settings.Connection.Type.Trim().ToLowerInvariant();
            return value is "qq" or "snowluma" or "mock" ? value : "qq";
        }

        return SettingsStore.LegacyConnectionType(settings.Qq.Adapter);
    }

    public static ProfileStorage ResolveProfile(string connectionType)
    {
        var source = connectionType.ToLowerInvariant() switch
        {
            "snowluma" => "snowluma",
            "mock" => "mock",
            _ => "qq",
        };

        if (source == "qq")
        {
            return new ProfileStorage("qq", Root, DbFile, LogDirectory, StickerDirectory,
                Path.Combine(Root, "vision-cache"));
        }

        var profileRoot = Path.Combine(Root, source);
        return new ProfileStorage(
            source,
            profileRoot,
            Path.Combine(profileRoot, "bot.db"),
            Path.Combine(profileRoot, "logs"),
            Path.Combine(profileRoot, "stickers"),
            Path.Combine(profileRoot, "vision-cache"));
    }

    public static string OtherDatabase(string source) =>
        source == "snowluma"
            ? ResolveProfile("qq").DbFile
            : ResolveProfile("snowluma").DbFile;

    private static string Resolve()
    {
        try
        {
            var portable = Path.Combine(AppContext.BaseDirectory, "data");
            Directory.CreateDirectory(portable);

            var probe = Path.Combine(portable, ".write-probe");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);

            IsPortable = true;
            Directory.CreateDirectory(Path.Combine(portable, "logs"));
            return portable;
        }
        catch
        {
            var local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ChatBot");
            Directory.CreateDirectory(local);
            Directory.CreateDirectory(Path.Combine(local, "logs"));
            return local;
        }
    }
}
