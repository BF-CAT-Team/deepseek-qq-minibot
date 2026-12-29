using System.Reflection;

namespace Bot.App;

/// <summary>程序版本号，来自 Directory.Build.props 的 Version（程序集元数据）。</summary>
internal static class AppVersion
{
    public static string Current { get; } = Resolve();

    private static string Resolve()
    {
        var assembly = typeof(AppVersion).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            // 带源码信息的构建会形如 "0.2.0+abcdef"，配置页只显示版本主体。
            return informational.Split('+', 2)[0].Trim();
        }

        var version = assembly.GetName().Version;
        return version is null ? "未知" : version.ToString(3);
    }
}
