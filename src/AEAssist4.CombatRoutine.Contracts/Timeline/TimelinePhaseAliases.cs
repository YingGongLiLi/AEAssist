namespace AEAssist4.CombatRoutine.Contracts;

/// <summary>
/// 时间轴阶段特殊别名：脚本层用 <see cref="Initial"/> 指代初始阶段，Studio/报告展示倒计时区使用 <see cref="PrePullDisplay"/>。
/// </summary>
public static class TimelinePhaseAliases
{
    /// <summary>脚本监听 <c>phaseId</c> 的保留别名：解析为副本 <c>phaseGraph.initialPhaseId</c>（无阶段图时为 <c>global</c>）。</summary>
    public const string Initial = "init";

    /// <summary>Studio 与报告展示倒计时（预拉）区使用的缩写。</summary>
    public const string PrePullDisplay = "pre";

    /// <summary>判断给定 phaseId 是否为初始阶段别名。</summary>
    public static bool IsInitial(string? phaseId)
        => string.Equals(phaseId, Initial, StringComparison.Ordinal);
}
