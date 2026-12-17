using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist4.CombatRoutine;

// PvP 专属宿主适配规则：只在 `Encounter.IsPvp == true` 时生效，PvE 路径不读取这里的任何内容。
internal static class PvpHostRules
{
    // 与 `MemApiAction.GcdQueueLeadMs` 对齐：原生 CanQueueGcd 只接受剩余 ≤450ms 的 GCD 排队。
    public const float NativeGcdQueueWindowMs = 450f;

    // PvP 读条（1.32s/1.5s）被打断或取消后的宿主退避，比 PvE 的 CastSettleHoldMs(500ms) 更长，
    // 避免下一帧立刻换目标重读形成连环取消。ACR 自己的退避与此窗口重合，不会叠加。
    public const long CastInterruptBackoffMs = 1_200;

    private const uint StunStatusId = 1343;
    private const uint SilenceStatusId = 1347;
    private const uint SleepStatusId = 1348;
    private const uint FreezeStatusId = 3219;

    /// <summary>本地玩家是否带有会封锁技能发动的 PvP 受控状态（仍需放行 Purify 等自保动作，宿主不直接停手）。</summary>
    public static bool IsPlayerActionLocked(ReadOnlySpan<StatusSnapshot> statuses, ulong playerObjectId)
    {
        for (var i = 0; i < statuses.Length; i++)
        {
            ref readonly var status = ref statuses[i];
            if (status.TargetObjectId != playerObjectId || status.RemainingMs is <= 0)
                continue;
            switch (status.StatusId)
            {
                case StunStatusId:
                case SilenceStatusId:
                case SleepStatusId:
                case FreezeStatusId:
                    return true;
            }
        }
        return false;
    }
}
