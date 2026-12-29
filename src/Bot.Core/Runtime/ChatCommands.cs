using System.Text;
using System.Text.RegularExpressions;

namespace Bot.Core.Runtime;

/// <summary>一条解析后的聊天指令：指令名与参数（参数可为空）。</summary>
public sealed record ChatCommand(string Name, string Arguments);

/// <summary>一条聊天指令的说明，用于生成 `#菜单`。</summary>
public sealed record ChatCommandSpec(string Name, string Usage, string Description);

/// <summary>
/// 聊天指令目录。所有聊天指令统一使用 `#指令 [参数]` 格式，例如 `#名字 寒阳`。
/// <para>
/// 新增指令时在 <see cref="All"/> 里登记说明、在 <c>ChatRuntime.HandleCommandAsync</c> 里加入处理分支，
/// `#菜单` 会自动把它列出来。指令消息不进对话、不触发模型。
/// </para>
/// </summary>
public static class ChatCommands
{
    public const string Name = "名字";

    public const string Menu = "菜单";

    public const string Stats = "统计";

    /// <summary>所有可用指令。顺序即 `#菜单` 中的显示顺序。</summary>
    public static readonly IReadOnlyList<ChatCommandSpec> All = new[]
    {
        new ChatCommandSpec(Name, "#名字 新名字", "修改你在档案里的名字（2–6 个字）"),
        new ChatCommandSpec(Stats, "#统计", "查看今日与累计的 Token 消耗、调用次数等用量数据"),
        new ChatCommandSpec(Menu, "#菜单", "查看所有可用指令"),
    };

    private static readonly Regex Pattern = new(
        @"^\s*(?:@[^\s]{1,32}\s+)?[#＃](?<cmd>[^\s#＃]{1,32})(?:\s+(?<args>[\s\S]+))?\s*$",
        RegexOptions.Compiled);

    /// <summary>解析 `#指令 [参数]`。允许前面带一个 @机器人（QQ 群里的常见写法）。</summary>
    public static bool TryParse(string? content, out ChatCommand command)
    {
        command = new ChatCommand(string.Empty, string.Empty);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        var match = Pattern.Match(content.Trim());
        if (!match.Success)
        {
            return false;
        }

        var name = match.Groups["cmd"].Value.Trim();
        if (name.Length == 0)
        {
            return false;
        }

        command = new ChatCommand(name, match.Groups["args"].Value.Trim());
        return true;
    }

    public static bool IsKnown(string name) =>
        All.Any(spec => string.Equals(spec.Name, name, StringComparison.Ordinal));

    public static ChatCommandSpec? Find(string name) =>
        All.FirstOrDefault(spec => string.Equals(spec.Name, name, StringComparison.Ordinal));

    /// <summary>生成 `#菜单` 的回复正文，内容直接来自 <see cref="All"/>。</summary>
    public static string BuildMenu()
    {
        var builder = new StringBuilder();
        builder.AppendLine("可用指令：");
        foreach (var spec in All)
        {
            builder.Append(spec.Usage).Append(" — ").AppendLine(spec.Description);
        }

        return builder.ToString().TrimEnd();
    }
}
