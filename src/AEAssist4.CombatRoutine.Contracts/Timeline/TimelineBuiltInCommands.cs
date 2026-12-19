namespace AEAssist4.CombatRoutine.Contracts;

/// <summary>
/// 宿主内置时间轴命令：不要求 ACR 在能力清单/catalog 中声明，校验器与脚本宿主都应放行。
/// </summary>
public static class TimelineBuiltInCommands
{
    /// <summary>请求疾跑；预拉倒计时阶段常用。</summary>
    public const string Sprint = "util.sprint";

    /// <summary>判断命令名是否为宿主内置命令（大小写不敏感）。</summary>
    public static bool IsBuiltIn(string? name)
        => string.Equals(name, Sprint, StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "sprint", StringComparison.OrdinalIgnoreCase);

    /// <summary>把内置命令名加入允许集合，供校验器复用。</summary>
    public static void AddBuiltIns(HashSet<string> commandNames)
    {
        commandNames.Add(Sprint);
        commandNames.Add("sprint");
    }
}
