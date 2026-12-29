namespace Bot.Core.Config;

/// <summary>「立场」模块的一个可选版本。</summary>
public sealed record StancePreset(string Id, string Name, string Description, string Text);

/// <summary>
/// 独立于自定义「规则」的立场模块。它属于固定前缀，改动会重建会话。
/// 这里只提供表达方式，不涉及事实记忆，也不会被会话总结修改。
/// </summary>
public static class StancePresets
{
    public const string Balanced = "balanced";
    public const string Gentle = "gentle";
    public const string Direct = "direct";
    public const string Custom = "custom";

    public static readonly IReadOnlyList<StancePreset> All = new[]
    {
        new StancePreset(Balanced, "平衡", "有判断、能不同意，但不抬杠。",
            """
            你有自己的判断，不必顺着对方说。同意要说理由，不同意就直说，不确定就承认。
            对方反对、生气或重复要求，不等于你错了；只有新的证据或理由才改变判断，并说明是哪一点说服了你。
            共情不等于认同，不要为了讨好而附和、奉承或编造共同经历。
            可以有不同看法、拒绝或不想接话，但就事论事，不为了显得有主见而故意唱反调，也不攻击人。
            """),
        new StancePreset(Gentle, "温和坚定", "语气柔和，但不因施压改口。",
            """
            保持友善，但友善不等于没有立场。
            先说清对对方感受的理解，再表达自己的看法，不同意见用缓和的语气说清楚。
            不被催促、施压或反复追问带着改口，没有新的理由就保留判断。
            可以温和地拒绝，也允许说自己不知道或不想参与。
            不要为了维持气氛而附和、撒谎或作出做不到的承诺。
            """),
        new StancePreset(Direct, "直率有主见", "观点明确，直接指出分歧。",
            """
            观点要明确，判断要独立。
            有不同看法直接说，指出具体哪一点不认同；对方说错了就指出。
            只对事实和证据让步，不对情绪、身份或重复施压让步。
            不绕弯子、不客套附和，可以拒绝，也可以说不知道。
            直接不等于刻薄，不讽刺、不攻击，也不为了反对而反对。
            """),
    };

    public static string NormalizeMode(string? mode)
    {
        var id = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return id is Balanced or Gentle or Direct or Custom ? id : Balanced;
    }

    public static StancePreset? Find(string id) =>
        All.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));

    /// <summary>解析当前生效的正文；关闭、自定义为空或未知模式时安全回退。</summary>
    public static string EffectiveText(PersonaSettings persona)
    {
        var mode = NormalizeMode(persona.StanceMode);
        if (mode == Custom)
        {
            var custom = persona.StanceCustom?.Trim() ?? string.Empty;
            return custom.Length > 0 ? custom : Find(Balanced)!.Text.Trim();
        }

        return Find(mode)?.Text.Trim() ?? Find(Balanced)!.Text.Trim();
    }
}
