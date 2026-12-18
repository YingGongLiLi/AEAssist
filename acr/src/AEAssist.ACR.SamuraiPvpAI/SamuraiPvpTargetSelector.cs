using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using Dalamud.Plugin.Services;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>
/// 武士 PvP 自动选敌：通过宿主服务门面放行的 <see cref="ITargetManager"/> / <see cref="IObjectTable"/>
/// 切换客户端当前目标（硬目标），只改目标、不提交任何动作。候选与优先级完全由
/// <see cref="SamuraiPvpTargeting.SelectAutoTarget"/> 纯函数决定；玩家手动切换目标后保留短暂控制权，
/// 避免与手动操作抢夺目标。宿主服务不可用（如单元测试或未注入）时整体退化为无操作。
/// </summary>
internal sealed class SamuraiPvpTargetSelector
{
    private const long ManualHoldMs = 2_000;

    private readonly ITargetManager? _targets;
    private readonly IObjectTable? _objects;
    private ulong? _autoSelectedObjectId;
    private long _manualHoldUntilMs = long.MinValue;

    public SamuraiPvpTargetSelector(ITargetManager? targets, IObjectTable? objects)
    {
        _targets = targets;
        _objects = objects;
    }

    /// <summary>进入 rotation 时清空跨帧状态。</summary>
    public void Reset()
    {
        _autoSelectedObjectId = null;
        _manualHoldUntilMs = long.MinValue;
    }

    /// <summary>每帧评估并切换硬目标；仅在 PvP 战斗中生效。</summary>
    public void Update(ICombatFrame frame, ILifecycleContext context)
    {
        if (_targets is null || _objects is null)
            return;
        if (!SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.AutoTarget, true))
        {
            _autoSelectedObjectId = null;
            return;
        }
        if (!SamuraiPvpTargeting.CanRunPvpRotation(frame))
        {
            _autoSelectedObjectId = null;
            return;
        }

        var now = frame.Header.SampledAtMs;
        var currentId = frame.CurrentTarget.ObjectId ?? 0;
        // 当前目标不是上一帧由自动选敌设定的那个：视为玩家手动切换（或目标消失），交出控制权一段时间。
        if (_autoSelectedObjectId is { } lastSelected && currentId != lastSelected)
        {
            _autoSelectedObjectId = null;
            if (currentId != 0)
                _manualHoldUntilMs = now + ManualHoldMs;
        }
        if (now < _manualHoldUntilMs)
            return;

        var mode = SettingQuery.ReadOptionOrDefault(
            context, SamuraiPvpSettings.TargetPriority, SamuraiPvpSettings.TargetPrioritySmart);
        // 补刀目标优先钉成硬目标（与参考插件斩铁剑/补刀都指向同一个当前目标一致）：
        // 猛击射程 10 米内出现 ≤25% 生命且职能为猛击（或读不到标记）时，直接把硬目标切给他，
        // 既避免自动选敌按评分挑走别的敌人，也让宿主原生校验面对的就是当前选中目标。
        EntitySnapshot? desired;
        if (SamuraiPvpSettings.IsRoleActionEnabled(context, SamuraiPvpSettings.RoleActionSmite)
            && SamuraiPvpTargeting.RoleSelectionStatus(frame) is 0 or SamuraiPvpActions.RoleSmiteSelectedStatusId
            && SamuraiPvpTargeting.SelectSmiteTarget(frame) is { } smite)
        {
            desired = smite.Target;
        }
        else if (ShouldHoldCurrentTarget(frame)
            && currentId != 0
            && SamuraiPvpTargeting.IsValidAutoTarget(frame, currentId, SamuraiPvpTargeting.AutoTargetRange))
        {
            // 明镜止水/天道雪月花/回返窗口内锁定当前目标，避免终结与回返打到不同敌人。
            _autoSelectedObjectId = currentId;
            return;
        }
        else
        {
            // 传入上一次自动选中的目标做迟滞：新目标必须明显更好才切换，减少逐帧切目标抖动。
            desired = SamuraiPvpTargeting.SelectAutoTarget(frame, mode, stickObjectId: _autoSelectedObjectId ?? 0);
        }
        if (desired is not { } candidate)
            return;
        if (candidate.ObjectId == currentId)
        {
            _autoSelectedObjectId = currentId;
            return;
        }
        if (candidate.ObjectId is 0 or > uint.MaxValue)
            return;
        if (_objects.SearchByEntityId((uint)candidate.ObjectId) is not { } gameObject)
            return;

        _targets.Target = gameObject;
        if (_targets.Target is { } applied && applied.EntityId == candidate.ObjectId)
            _autoSelectedObjectId = candidate.ObjectId;
    }

    // 爆发窗口：明镜止水开启后到天道回返结束期间不主动换目标（除非当前目标失效）。
    private static bool ShouldHoldCurrentTarget(ICombatFrame frame) =>
        SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.TendoProcStatusId)
        || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Meikyo.Key, 2_500)
        || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.MeikyoFinisher.Key, 4_000)
        || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.MeikyoKaeshi.Key, 4_000);
}
