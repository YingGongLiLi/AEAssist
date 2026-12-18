using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.Jobs.Samurai;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpActions;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpTargeting;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP 执行策略：不依赖时间轴，按帧上下文与设置评估 GCD/oGCD 决策。</summary>
internal sealed class SamuraiPvpPolicy
{
    private const long StunWindowMs = 2_000;
    private const long SmiteDiagIntervalMs = 1_000;
    private const long DefenseDiagIntervalMs = 1_000;
    // 掉血骤降采样窗口：要覆盖一次 GCD 读条（奥义斩浪/天道雪月花 1.5 秒）期间策略不被求值的空档，
    // 否则读条结束后最新一次采样与上一次相隔超过窗口，骤降永远记成 0。
    private const long HpDropWindowMs = 2_500;
    private const float SmiteDiagEnemyRange = 12f;
    // 地天蓄势停手：动态等待最长 2 秒（参考插件 WaitEvaluator.WaitMaxSeconds），空等 0.4 秒没等到
    // 第 2 个同刀崩破就放刀；这个常量保留给「刚斩完 1.5 秒内不进入等待」的冷却判断。
    private const long ChitenHoldMaxMs = 1_500;
    // 斩铁剑还有约 4 秒转好才进入地天蓄势窗口；转好立刻斩，超过 4 秒则正常输出不空等。
    private const long ChitenHoldApproachMs = 4_000;
    // 目标锁（参考插件 lockedCastId）：按出去被拒/被控/等动画锁期间 600ms 内不换目标。
    private const long LeapingLockMs = 600;
    // 读条被打断后的退避窗口：宿主仅静默 500ms（CastSettleHoldMs），比 1.32/1.5 秒读条短，
    // 旧逻辑取消后下一帧就换目标重读，形成"起手-打断-起手"连环。退避 1.2 秒再重新起手。
    private const long CastInterruptBackoffMs = 1_200;
    // 读条至少被观察到这么久才判定"被打断"，排除排队提交/读条刚开始一帧的采样抖动。
    private const long CastInterruptObserveMs = 150;
    // 起手读条前要求玩家已停稳的时间：PvP 天道雪月花/奥义斩浪读条 1.5 秒，移动立刻打断，
    // 而天道 proc 在起手瞬间就被消耗，读条被打断等于整套明镜连招作废。单帧 IsMoving=false 常是移动间隙的抖动，
    // 要求连续停稳这么久才起手，避免"起手即断"。
    private const long CastStationaryMs = 200;
    // 同一 oGCD 动作提交后到游戏原生冷却/状态生效前的几帧（日志实测 300ms 级）会反复返回同一 Execute，
    // 导致宿主重复校验被拒、复盘同动作刷屏；同动作 400ms 内只放行第一次，等原生状态确认。
    private const long OgcdSameActionDebounceMs = 400;

    // 明镜止水一套（天道雪月花 41454 → 天道回返 41455）的待回返判定只跟踪这两个动作。
    private static readonly ActionCatalogKey[] FinisherHistoryKeys =
        [SamuraiPvpActions.MeikyoFinisher.Key, SamuraiPvpActions.MeikyoKaeshi.Key];

    private readonly IGameLogHost? _log;
    private readonly SamuraiPvpRecap? _recap;
    private readonly SamuraiPvpSpatialTracker _spatial = new();
    private readonly SamuraiPvpRiskTracker _risk = new();
    private bool _leapingLbPaused;
    private long _lastLeapingAtMs = long.MinValue;
    private long _desperateUntilMs = long.MinValue;
    private ulong _leapingLockId;
    private long _leapingLockAtMs = long.MinValue;
    // 动态等待决策器（参考插件 WaitEvaluator）：只有「继续等有机会把单杀变双杀」时才停手等待。
    private bool _waitActive;
    private long _waitOpenedAtMs = long.MinValue;
    private long _waitLastFreshAtMs = long.MinValue;
    private readonly HashSet<ulong> _waitOpenedMarkIds = new();
    private readonly List<ulong> _usableMarks = new();
    private ulong _lastStunTargetObjectId;
    private long _lastStunAtMs = long.MinValue;
    private long _lastSmiteDiagAtMs = long.MinValue;
    private long _lastChitenDiagAtMs = long.MinValue;
    private long _lastMeikyoDiagAtMs = long.MinValue;
    private long _lastLeapingDiagAtMs = long.MinValue;
    private long _lastDefenseDiagAtMs = long.MinValue;
    private int? _lastHpPercent;
    private long _lastHpAtMs = long.MinValue;
    private int _lastHpDropPercent;
    private uint _trackedCastActionId;
    private long _trackedCastStartMs = long.MinValue;
    private long _castBackoffUntilMs = long.MinValue;
    private long _lastMovingAtMs = long.MinValue;
    private ulong _trackedTargetObjectId;
    private float _lastTargetDistance = float.MaxValue;
    private long _lastTargetAtMs = long.MinValue;
    private long _lastTargetLeavingEvaluatedAtMs = long.MinValue;
    private bool _lastTargetLeaving;
    private string? _lastOgcdActionKey;
    private long _lastOgcdAtMs = long.MinValue;

    public SamuraiPvpPolicy(IGameLogHost? log = null, SamuraiPvpRecap? recap = null)
    {
        _log = log;
        _recap = recap;
    }

    /// <summary>
    /// 明镜止水一套是否还处于"打完了天道雪月花、等回返"的状态：在终结（41454）与回返（41455）中取最近一条执行记录，
    /// 只有最近一条是终结时才视为待回返；回返一旦打出立刻结束。旧口径按固定 5 秒窗口把"任一个近期用过"当作待回返，
    /// 回返已经打完仍被误判为可用，宿主原生校验拒绝后循环还在每帧提交已被消耗的回返，整套打完后空转约 3 秒。
    /// </summary>
    private static bool IsKaeshiFollowUpPending(ICombatFrame frame) =>
        FrameQuery.TryFindLatestActiveAction(frame, FinisherHistoryKeys, 5_000, out var latest)
        && latest.ActionKey == SamuraiPvpActions.MeikyoFinisher.Key;

    /// <summary>生成给 AI 的 PvP 复盘文本（由 ACR 侧自己记录）。</summary>
    public string BuildRecapMarkdown() => _recap?.BuildMarkdown() ?? string.Empty;

    private void Record(ICombatFrame frame, ResolverLane lane, string? ruleId, in ResolverResult result)
        => _recap?.Observe(frame, lane, ruleId, in result);

    /// <summary>热键切换的自动斩铁剑暂停状态。</summary>
    public bool IsLeapingLbPaused => _leapingLbPaused;

    /// <summary>当前是否处于地天蓄势停手窗口（供调试面板显示）。</summary>
    public bool IsChitenHoldActive => _waitActive;

    /// <summary>进入 rotation 时重置跨帧标量状态。</summary>
    public void Reset()
    {
        _leapingLbPaused = false;
        _lastLeapingAtMs = long.MinValue;
        _desperateUntilMs = long.MinValue;
        _leapingLockId = 0;
        _leapingLockAtMs = long.MinValue;
        ResetLeapingWait();
        _lastStunTargetObjectId = 0;
        _lastStunAtMs = long.MinValue;
        _lastSmiteDiagAtMs = long.MinValue;
        _lastChitenDiagAtMs = long.MinValue;
        _lastMeikyoDiagAtMs = long.MinValue;
        _lastLeapingDiagAtMs = long.MinValue;
        _lastDefenseDiagAtMs = long.MinValue;
        _lastHpPercent = null;
        _lastHpAtMs = long.MinValue;
        _lastHpDropPercent = 0;
        _trackedCastActionId = 0;
        _trackedCastStartMs = long.MinValue;
        _castBackoffUntilMs = long.MinValue;
        _lastMovingAtMs = long.MinValue;
        _trackedTargetObjectId = 0;
        _lastTargetDistance = float.MaxValue;
        _lastTargetAtMs = long.MinValue;
        _lastTargetLeavingEvaluatedAtMs = long.MinValue;
        _lastTargetLeaving = false;
        _lastOgcdActionKey = null;
        _lastOgcdAtMs = long.MinValue;
        _spatial.Reset();
        _risk.Reset();
        _recap?.Reset();
    }

    /// <summary>翻转自动斩铁剑暂停状态（热键命令调用）。</summary>
    public void ToggleLeapingLbPause() => _leapingLbPaused = !_leapingLbPaused;

    /// <summary>
    /// 跟踪天道雪月花（41454）/奥义斩浪（29530）读条是否被提前打断：
    /// 观察到读条开始后消失，而前置条件仍未消耗（天道 proc 还在 / 奥义仍是 29530 可用），
    /// 即视为被打断（移动、受控、目标丢失等），进入退避窗口，避免同帧立刻换目标重读。
    /// </summary>
    private void TrackCastInterrupt(ICombatFrame frame)
    {
        var now = frame.Header.SampledAtMs;
        var casting = frame.Player.IsCasting == true || (frame.Player.CastRemainingMs ?? 0) > 0;
        var castId = frame.Player.CastActionId ?? 0;
        if (casting && (castId == MeikyoFinisherId || castId == OgiNamikiriId))
        {
            if (_trackedCastActionId != castId)
            {
                _trackedCastActionId = castId;
                _trackedCastStartMs = now;
            }
            return;
        }
        if (_trackedCastActionId == 0)
            return;

        var tracked = _trackedCastActionId;
        var startedAt = _trackedCastStartMs;
        _trackedCastActionId = 0;
        _trackedCastStartMs = long.MinValue;
        if (now - startedAt < CastInterruptObserveMs)
            return;

        var interrupted = tracked == MeikyoFinisherId
            ? HasSelfStatus(frame, TendoProcStatusId)
            : (FrameQuery.Action(frame, OgiNamikiri.Key)?.ResolvedId ?? 0) == OgiNamikiriId
                && FrameQuery.ActionReadyForExplicitTarget(frame, OgiNamikiri.Key);
        if (interrupted)
            _castBackoffUntilMs = now + CastInterruptBackoffMs;
    }

    /// <summary>跟踪玩家移动时刻（Gcd/Ogcd/Pull 入口都调用），用于读条前确认已停稳。</summary>
    private void TrackMovement(ICombatFrame frame)
    {
        if (frame.Player.IsMoving == true)
            _lastMovingAtMs = frame.Header.SampledAtMs;
    }

    // 玩家是否刚移动过（尚未停稳够 CastStationaryMs）：读条类动作此时不起手。
    private bool IsCastUnstable(ICombatFrame frame)
    {
        if (frame.Player.IsMoving == true)
            return true;
        if (_lastMovingAtMs == long.MinValue)
            return false;
        var elapsed = frame.Header.SampledAtMs - _lastMovingAtMs;
        return elapsed > 0 && elapsed < CastStationaryMs;
    }

    /// <summary>评估 GCD 队列：基础连击、回天三式、奥义斩浪、明镜止水终结与回返。</summary>
    public ResolverResult Gcd(ICombatFrame frame, IResolverContext context, out string? matchedRuleId)
    {
        // 先更新读条打断跟踪，使本帧及后续帧的读条规则能吃到退避窗口。
        TrackMovement(frame);
        TrackCastInterrupt(frame);

        if (!SamuraiPvpTargeting.CanRunPvpRotation(frame) || IsDefensiveHold(frame))
        {
            matchedRuleId = null;
            return ResolverResult.NoDecision;
        }

        // 逼近速度风险模型每帧更新（与 oGCD 通道共用，同帧幂等）：GCD 通道也会先评估斩铁剑。
        _risk.Update(frame);

        // 宿主解析链是 Always → Gcd → Ogcd，GCD 通道先给出动作就会短路掉整个 oGCD 队列；
        // 斩铁剑优先级大于一切，因此这里先评估一次斩铁剑，满足条件时直接以 oGCD 意图插队，
        // 不让任意 GCD 连击/回返抢在它前面。
        // 但 Gcd 通道在 GCD 末段排队窗口（剩余 ≤ 排队窗口）也会被调用，此时 oGCD 插槽窗口已经关闭
        // （weavesThatFit=0），给出的 oGCD 意图必然被宿主以 WindowUnavailable 拒绝。若在此处误上锁，
        // 下一次真正可提交的早期窗口反而会被锁住，表现为"挂上崩破却不斩"。因此只有窗口真的允许
        // 能力技提交（空闲 idle 窗口或 oGCD 队列开放）时才从 Gcd 通道抢先评估斩铁剑。
        var window = frame.ExecutionWindow;
        if (window.CanSubmitIdleOgcd || window.CanSubmitOgcd)
        {
            var leaping = EvaluateLeapingPriority(frame, context, out matchedRuleId);
            if (leaping.Outcome == ResolverOutcome.Execute)
            {
                Record(frame, ResolverLane.Gcd, matchedRuleId, in leaping);
                return leaping;
            }
        }

        // 自保优先：自保链（斩后自保链/净化/圣灵药/自愈/防御）任一技能要出手时，
        // 立即撤销地天蓄势窗口并让出本帧 GCD（不产出 GCD 意图），让 oGCD 通道先把保命技能交出去，
        // 而不是让连击/回返/蓄势停手把自愈等保命压在后面。自保技能交完后蓄势条件仍成立会重新开窗。
        // 只在宿主当前真的能提交 oGCD（有插槽或空闲窗口）时才让路：若本周期插槽已用尽且 GCD 未转好，
        // 让路只会让 GCD 与 oGCD 两个通道都出不了动作，卡死到下一周期（而下一周期要靠 GCD 才能开启）。
        var ogcdWindowOpen = window.CanSubmitOgcd || window.CanSubmitIdleOgcd;
        if (ogcdWindowOpen && ShouldYieldToSelfSave(frame, context))
        {
            RevokeChitenHold();
            matchedRuleId = SamuraiPvpGcdRules.RuleSelfSaveYield;
            return ResolverResult.StopLane;
        }

        // 地天入场让位：GCD 就绪且本帧地天会出手（早天/回天入场、斩铁剑对轴或低血/人多）时，
        // 先让 oGCD 通道把地天落下来。否则 GCD 通道先打回天三式/连击会短路整个 oGCD 队列，
        // 地天被推迟一整个 GCD 周期（约 2.2 秒），接敌第一轮集火正好落在没有地天的空窗里。
        if (ogcdWindowOpen
            && SamuraiPvpOgcdRules.TryEvaluateChiten(BuildChitenYieldContext(frame, context), out _))
        {
            matchedRuleId = SamuraiPvpGcdRules.RuleChitenEngageYield;
            return ResolverResult.StopLane;
        }

        // 地天蓄势停手：地天反击姿态期间已有人带我方崩破时，暂停 GCD 连击，让游戏停在空闲窗口，
        // 一方面给斩铁剑留出随时可插队的释放空间，另一方面地天反击可以继续给更多敌人挂崩破。
        // 注意斩铁剑优先级评估在上方已经先跑过：本帧能斩就直接斩，只有"暂时斩不了"才进入蓄势。
        var chitenHold = ShouldChitenHold(frame, context);
        if (chitenHold)
        {
            matchedRuleId = SamuraiPvpGcdRules.RuleChitenHold;
            return ResolverResult.StopLane;
        }

        var target = SamuraiPvpTargeting.SelectGcdTarget(frame, SamuraiPvpTargeting.OgiRange);
        var distance = target is { } targetEntity
            ? SamuraiPvpTargeting.HitboxDistance(frame, targetEntity)
            : null;
        var stunnedByUs = target is { } stunnedTarget
            && (SamuraiPvpTargeting.HasOurStun(frame, stunnedTarget.ObjectId)
                || (_lastStunTargetObjectId == stunnedTarget.ObjectId
                    && _lastStunAtMs != long.MinValue
                    && frame.Header.SampledAtMs - _lastStunAtMs <= StunWindowMs));
        var ctx = new SamuraiPvpGcdContext(
            frame,
            context,
            target,
            distance,
            hasEcho: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.EchoStatusId),
            hasTendoProc: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.TendoProcStatusId),
            comboStage: SamuraiPvpTargeting.ComboStage(frame),
            finisherRecentlyUsed: IsKaeshiFollowUpPending(frame),
            targetStunnedByUs: stunnedByUs,
            hasNearbyChitenEnemy: SamuraiPvpTargeting.HasNearbyChitenEnemy(
                frame, SamuraiPvpTargeting.ChitenAoeAvoidRange),
            castBackoff: frame.Header.SampledAtMs < _castBackoffUntilMs,
            castUnstable: IsCastUnstable(frame),
            targetCasting: target is { } castingTarget && SamuraiPvpTargeting.IsCasting(castingTarget),
            targetLeavingRange: TrackTargetLeaving(frame, target, distance),
            // 刀背击打由 oGCD 通道施放；GCD 先求值，这里要判断它本帧会不会真的落下，才能让奥义斩浪先腾位。
            // 自动刀背关闭或地天蓄势期间（oGCD 只放斩铁剑/保命/猛击）刀背不会出手，不能让奥义斩浪空等。
            stunWillFire: SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.AutoStun, true)
                && !chitenHold
                && target is { } stunTarget
                && distance is { } stunDistance
                && stunDistance <= SamuraiPvpTargeting.StunRange
                && ReadyEnemy(frame, Stun, out _)
                && !SamuraiPvpTargeting.HasStatus(frame, stunTarget.ObjectId, StaggerStatusId)
                && !stunnedByUs);

        var gcdResult = SamuraiPvpGcdRules.Evaluate(in ctx, out matchedRuleId);
        DiagnoseChiten(frame, matchedRuleId, in gcdResult);
        DiagnoseMeikyo(frame, in ctx, matchedRuleId, in gcdResult);
        Record(frame, ResolverLane.Gcd, matchedRuleId, in gcdResult);
        return gcdResult;
    }

    /// <summary>评估 oGCD 队列：自动斩铁剑、残心、地天、明镜止水、早天、刀背击打与职能技能。</summary>
    public ResolverResult Ogcd(ICombatFrame frame, IResolverContext context, out string? matchedRuleId)
    {
        TrackMovement(frame);
        // 防御/圣灵药读条期间暂停所有输出；PvP 区域内即使未进战也允许评估自动冲刺（赶路用），
        // 其余规则在 EvaluateSprintOnly 之外的完整链里才会评估（由各规则自行检查目标/敌人）。
        if (!SamuraiPvpTargeting.IsPvpSamurai(frame) || IsDefensiveHold(frame))
        {
            matchedRuleId = null;
            return ResolverResult.NoDecision;
        }

        // 非战斗（且非进行中的 PvP 对战副本）时只维持自动冲刺，不更新掉血采样
        // （避免脱战治疗/区域切换被算成"骤降"）。PvP 对战副本脱战也要接敌，走完整规则链。
        if (!SamuraiPvpTargeting.CanRunPvpRotation(frame))
        {
            var sprintOnly = SamuraiPvpOgcdRules.EvaluateSprintOnly(frame, context, out matchedRuleId);
            Record(frame, ResolverLane.Ogcd, matchedRuleId, in sprintOnly);
            return sprintOnly;
        }

        var risk = _risk.Update(frame).Risk3s;
        var desperate = IsDesperateLatch(frame);
        var leapingLockId = CurrentLeapingLock(frame);
        var target = SamuraiPvpTargeting.SelectPrimaryTarget(frame, SamuraiPvpTargeting.SotenRange);
        var distance = target is { } targetEntity
            ? SamuraiPvpTargeting.HitboxDistance(frame, targetEntity)
            : null;
        var leapingPaused = _leapingLbPaused
            || SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingPause, false);
        var killCount = Math.Clamp(
            SettingQuery.ReadIntOrDefault(context, SamuraiPvpSettings.LeapingKillCount, 1), 1, 5);
        var safetyStop = SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingSafetyStop, true);
        var finisherPending = IsKaeshiFollowUpPending(frame);
        var smite = SamuraiPvpTargeting.SelectSmiteTarget(frame);
        var hpPercent = FrameQuery.HpPercent(frame.Player);
        var hpDrop = TrackHpDrop(frame, hpPercent);
        // 与 GCD 通道共用同一个蓄势判定（同一帧内幂等）：蓄势期间只放斩铁剑与保命链。
        var chitenHold = ShouldChitenHold(frame, context);
        var spatial = _spatial.Update(frame);

        var ctx = new SamuraiPvpOgcdContext(
            frame,
            context,
            target,
            distance,
            hpPercent: hpPercent,
            targetHpPercent: target is { } hpTarget ? FrameQuery.HpPercent(hpTarget) ?? 100 : 100,
            nearbyEnemies: SamuraiPvpTargeting.CountNearbyEnemies(frame, SamuraiPvpTargeting.NearbyEnemyRadius),
            recentHpDropPercent: hpDrop,
            hasEcho: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.EchoStatusId),
            hasTendoProc: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.TendoProcStatusId),
            hasMeikyoFinisherPending: finisherPending,
            hasZanshinProc: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyStatusId)
                || SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyAltStatusId)
                || FrameQuery.Action(frame, SamuraiPvpActions.Chiten.Key)?.ResolvedId == SamuraiPvpActions.ZanshinId,
            hasChitenBuff: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ChitenStatusId),
            chitenHold: chitenHold,
            leapingPaused: leapingPaused,
            leapingKillCount: killCount,
            leapingSafetyStop: safetyStop,
            lastLeapingAtMs: _lastLeapingAtMs,
            smiteTarget: smite?.Target,
            smiteDistance: smite?.Distance,
            hasPurifyableDebuff: SamuraiPvpTargeting.HasPurifyableDebuff(frame),
            useRoleActionContainer: SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.RoleActionContainer, true),
            movement: spatial.Movement,
            nearbyAllies: spatial.NearbyAllies,
            enemiesAhead: spatial.EnemiesAhead,
            roleSelection: SamuraiPvpTargeting.RoleSelectionStatus(frame),
            comboStage: SamuraiPvpTargeting.ComboStage(frame),
            targetCasting: target is { } castingTarget && SamuraiPvpTargeting.IsCasting(castingTarget),
            targetLeavingRange: TrackTargetLeaving(frame, target, distance),
            stunReady: FrameQuery.ActionReadyForExplicitTarget(frame, Stun.Key),
            guardRemainingMs: SamuraiPvpTargeting.TryGetSelfStatusRemainingMs(
                frame, SamuraiPvpActions.GuardStatusId, out var guardRemaining) ? guardRemaining : 0,
            enemyCentroidDistance: spatial.EnemyCentroidDistance,
            castUnstable: IsCastUnstable(frame),
            risk: risk,
            desperate: desperate,
            leapingLockId: leapingLockId);

        var result = SamuraiPvpOgcdRules.Evaluate(in ctx, out matchedRuleId);
        var now = frame.Header.SampledAtMs;
        // 同一 oGCD 动作在原生冷却/状态确认前会被连续帧反复选中（实测 4–26 帧）：跳过重复帧，
        // 避免宿主重复校验失败与复盘刷屏；冷却/状态更新后照常出手。
        if (result.Outcome == ResolverOutcome.Execute
            && matchedRuleId is not null
            && _lastOgcdActionKey is { } lastOgcdKey
            && string.Equals(lastOgcdKey, result.Intent.ActionKey.Value, StringComparison.Ordinal)
            && now - _lastOgcdAtMs >= 0
            && now - _lastOgcdAtMs < OgcdSameActionDebounceMs)
        {
            matchedRuleId = null;
            return ResolverResult.NoDecision;
        }
        if (result.Outcome == ResolverOutcome.Execute && matchedRuleId is not null)
        {
            _lastOgcdActionKey = result.Intent.ActionKey.Value;
            _lastOgcdAtMs = now;
            if (string.Equals(matchedRuleId, SamuraiPvpOgcdRules.RuleLeapingLb, StringComparison.Ordinal))
            {
                _lastLeapingAtMs = now;
                // 目标锁（参考插件 lockedCastId）：按下这一刻锁住目标 600ms，被拒/等动画锁重试期间不换人。
                _leapingLockId = result.Intent.Target.Kind == ActionTargetKind.ObjectId
                    ? result.Intent.Target.Value
                    : 0;
                _leapingLockAtMs = now;
                ResetLeapingWait();
            }
            else if (string.Equals(matchedRuleId, SamuraiPvpOgcdRules.RuleStun, StringComparison.Ordinal)
                && ctx.Target is { } stunnedTarget)
            {
                _lastStunTargetObjectId = stunnedTarget.ObjectId;
                _lastStunAtMs = now;
            }
        }
        DiagnoseSmite(frame, in ctx, smite, matchedRuleId, in result);
        DiagnoseChiten(frame, matchedRuleId, in result);
        DiagnoseLeaping(frame, in ctx, matchedRuleId, in result);
        DiagnoseDefense(frame, in ctx, matchedRuleId, in result);
        Record(frame, ResolverLane.Ogcd, matchedRuleId, in result);
        return result;
    }

    // 血量骤降采样：同一帧 GCD/oGCD 两个通道共用一次采样——重复调用直接返回本帧已算好的骤降值，
    // 避免第二个通道把第一个通道算出的骤降覆盖成 0。相邻采样间隔不超过 HpDropWindowMs 时记录掉落百分比。
    private int TrackHpDrop(ICombatFrame frame, int? hpPercent)
    {
        if (hpPercent is not { } current)
            return 0;
        var now = frame.Header.SampledAtMs;
        if (_lastHpAtMs == now)
            return _lastHpDropPercent;
        var drop = 0;
        if (_lastHpPercent is { } last
            && _lastHpAtMs != long.MinValue
            && now > _lastHpAtMs
            && now - _lastHpAtMs <= HpDropWindowMs
            && last > current)
        {
            drop = last - current;
        }
        _lastHpPercent = current;
        _lastHpAtMs = now;
        _lastHpDropPercent = drop;
        return drop;
    }

    // 主目标是否在脱离奥义斩浪射程：短暂窗口内距离持续变大即视为"出范围趋势"，暂缓起手读条。
    private bool TrackTargetLeaving(ICombatFrame frame, EntitySnapshot? target, float? distance)
    {
        var now = frame.Header.SampledAtMs;
        if (_lastTargetLeavingEvaluatedAtMs == now)
            return _lastTargetLeaving;
        var leaving = false;
        if (target is not { } entity || distance is not { } current)
        {
            _trackedTargetObjectId = 0;
            _lastTargetDistance = float.MaxValue;
            _lastTargetAtMs = long.MinValue;
        }
        else if (_trackedTargetObjectId != entity.ObjectId || _lastTargetAtMs == long.MinValue)
        {
            _trackedTargetObjectId = entity.ObjectId;
            _lastTargetDistance = current;
            _lastTargetAtMs = now;
        }
        else
        {
            var elapsed = now - _lastTargetAtMs;
            leaving = elapsed is > 0 and <= 900 && current > _lastTargetDistance + 0.5f;
            _lastTargetDistance = current;
            _lastTargetAtMs = now;
        }
        _lastTargetLeavingEvaluatedAtMs = now;
        _lastTargetLeaving = leaving;
        return leaving;
    }

    // 自保链让路判定（GCD 通道）：用与 oGCD 蓄势链完全相同的自保规则口径评估，命中即说明本帧 oGCD 通道会交出自保技能。
    private bool ShouldYieldToSelfSave(ICombatFrame frame, ICallbackContext context)
    {
        var hpPercent = FrameQuery.HpPercent(frame.Player);
        var ctx = new SamuraiPvpOgcdContext(
            frame,
            context,
            target: null,
            distance: null,
            hpPercent: hpPercent,
            targetHpPercent: 100,
            nearbyEnemies: SamuraiPvpTargeting.CountNearbyEnemies(frame, SamuraiPvpTargeting.NearbyEnemyRadius),
            recentHpDropPercent: TrackHpDrop(frame, hpPercent),
            hasEcho: false,
            hasTendoProc: false,
            hasMeikyoFinisherPending: false,
            hasZanshinProc: false,
            hasChitenBuff: false,
            chitenHold: false,
            leapingPaused: false,
            leapingKillCount: 1,
            leapingSafetyStop: false,
            lastLeapingAtMs: _lastLeapingAtMs,
            smiteTarget: null,
            smiteDistance: null,
            hasPurifyableDebuff: SamuraiPvpTargeting.HasPurifyableDebuff(frame),
            useRoleActionContainer: false,
            movement: _spatial.Update(frame).Movement);
        return SamuraiPvpOgcdRules.TryEvaluateSelfSave(in ctx, out _, out _);
    }

    // 撤销当前地天蓄势窗口：本轮等待清空，自保技能交完且条件仍满足时重新开启新一轮等待。
    private void RevokeChitenHold() => ResetLeapingWait();

    private void ResetLeapingWait()
    {
        _waitActive = false;
        _waitOpenedAtMs = long.MinValue;
        _waitLastFreshAtMs = long.MinValue;
        _waitOpenedMarkIds.Clear();
        _usableMarks.Clear();
    }

    // 拼命模式锁存（参考插件 DesperateLatchSeconds=6s）：掉到健康度线以下这一事实本身就是危险信号，
    // 之后哪怕被奶回来也继续按拼命模式打（血回来了，蓝已经花掉了）。阵亡/重载/到期解除。
    private bool IsDesperateLatch(ICombatFrame frame)
    {
        var now = frame.Header.SampledAtMs;
        if (frame.Player.IsDead == true)
        {
            _desperateUntilMs = long.MinValue;
            return false;
        }
        if (SamuraiPvpTargeting.IsDesperate(frame))
        {
            _desperateUntilMs = now + SamuraiPvpTargeting.DesperateLatchMs;
            return true;
        }
        return _desperateUntilMs != long.MinValue && now < _desperateUntilMs;
    }

    // 斩铁剑目标锁（参考插件 lockedCastId）：按出去被拒/被控/等动画锁期间不换人，除非出现能多秒一个的目标。
    private ulong CurrentLeapingLock(ICombatFrame frame)
    {
        if (_leapingLockId == 0)
            return 0;
        var now = frame.Header.SampledAtMs;
        if (now - _leapingLockAtMs > LeapingLockMs || now < _leapingLockAtMs)
        {
            _leapingLockId = 0;
            return 0;
        }
        return _leapingLockId;
    }

    // 地天诊断（节流）：附近有处于地天的敌方武士时记录一次，确认帧里能读到 1240 以及规则是否确实停手/换目标。
    private void DiagnoseChiten(ICombatFrame frame, string? matchedRuleId, in ResolverResult result)
    {
        if (_log is null)
            return;
        var now = frame.Header.SampledAtMs;
        if (_lastChitenDiagAtMs != long.MinValue && now - _lastChitenDiagAtMs < SmiteDiagIntervalMs)
            return;
        var currentId = frame.CurrentTarget.ObjectId ?? 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!SamuraiPvpTargeting.IsEnemyPlayer(frame, entity))
                continue;
            if (SamuraiPvpTargeting.HitboxDistance(frame, entity) is not { } distance
                || distance > SamuraiPvpTargeting.SotenRange)
            {
                continue;
            }
            if (!SamuraiPvpTargeting.IsUnderChiten(frame, entity.ObjectId))
                continue;
            _lastChitenDiagAtMs = now;
            _log.Info(
                $"SamuraiPvp chiten diag: enemy={entity.ObjectId} dist={distance:0.0} current={currentId} "
                + $"currentChiten={SamuraiPvpTargeting.IsUnderChiten(frame, currentId)} "
                + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome}");
            return;
        }
    }

    // 明镜诊断（节流）：天道 proc / 待回返窗口内记录 41454/41455 的卡点（移动、未停稳、退避、宿主暂缓、就绪/射程）。
    private void DiagnoseMeikyo(
        ICombatFrame frame,
        in SamuraiPvpGcdContext ctx,
        string? matchedRuleId,
        in ResolverResult result)
    {
        if (_log is null)
            return;
        if (!ctx.HasTendoProc && !ctx.FinisherRecentlyUsed)
            return;
        var now = frame.Header.SampledAtMs;
        if (_lastMeikyoDiagAtMs != long.MinValue && now - _lastMeikyoDiagAtMs < SmiteDiagIntervalMs)
            return;
        _lastMeikyoDiagAtMs = now;
        _log.Info(
            $"SamuraiPvp meikyo diag: tendo={ctx.HasTendoProc} pending={ctx.FinisherRecentlyUsed} "
            + $"moving={frame.Player.IsMoving == true} unstable={ctx.CastUnstable} backoff={ctx.CastBackoff} "
            + $"holdCasts={frame.HoldCasts} dist={ctx.Distance?.ToString("0.0") ?? "none"} "
            + $"finisher={DescribeAction(frame, MeikyoFinisher.Key)} "
            + $"kaeshi={DescribeAction(frame, MeikyoKaeshi.Key)} "
            + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome}");
    }

    /// <summary>
    /// 地天蓄势停手判定（GCD/oGCD 通道共用，按帧幂等；参考插件 WaitEvaluator.Decide）：
    /// 自动斩铁剑未暂停、斩铁剑就绪/4 秒内转好、自身处于地天反击姿态、且当前确实有一个可斩候选时，
    /// 只有「继续等有机会把单杀变双杀」才停手——硬门槛（读条中/地天快结束/血线 ≤50%/周围 &lt;5 人/
    /// 一刀能真秒 ≥2）任一成立就立刻交刀；开窗后崩破剩 ≤2 秒或目标逼近 20 米上限（机会衰减）、
    /// 出现能同刀覆盖（≤5 米）的新崩破、空等 0.4 秒没等到第 2 个、或达到 2 秒上限时结束等待。
    /// 窗口可被自保链撤销（见 <see cref="ShouldYieldToSelfSave"/>）。
    /// </summary>
    private bool ShouldChitenHold(ICombatFrame frame, ICallbackContext context)
    {
        // 斩铁剑关闭/暂停时停手没有意义；斩铁剑未就绪（槽未满/不可用）也不停，避免空等。
        if (!SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.AutoLeapingLb, true)
            || _leapingLbPaused
            || SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingPause, false))
        {
            ResetLeapingWait();
            return false;
        }
        // 斩铁剑已经就绪或约 4 秒内转好时进入蓄势窗口。
        // PvP 斩铁剑是极限技：靠极限槽而非冷却，槽满时 Ready 为真而 CooldownRemainingMs 恒为 0；
        // 旧条件只认 (0, 4000] 的冷却残值，实战里永远不成立（蓄势停手成了死代码）。这里把「已就绪」也算进来。
        var leapingReady = Ready(frame, Leaping, out _);
        var leapingCooldownMs = Math.Max(0, FrameQuery.Action(frame, Leaping.Key)?.CooldownRemainingMs ?? 0);
        var leapingDue = leapingReady || (leapingCooldownMs > 0 && leapingCooldownMs <= ChitenHoldApproachMs);
        if (!leapingDue)
        {
            ResetLeapingWait();
            return false;
        }
        var now = frame.Header.SampledAtMs;
        // 刚斩完（安全停/间隔锁内）不蓄势：这一刀已经把崩破兑现，接下来该自保/连击，不该原地停手。
        if (_lastLeapingAtMs != long.MinValue && now - _lastLeapingAtMs < ChitenHoldMaxMs)
        {
            ResetLeapingWait();
            return false;
        }
        // 地天反击姿态：只有地天还挂着，下一波攻击才可能继续给更多人挂崩破。
        if (!SamuraiPvpTargeting.HasSelfStatus(frame, ChitenStatusId)
            || !SamuraiPvpTargeting.TryGetSelfStatusRemainingMs(frame, ChitenStatusId, out var chitenRemainMs))
        {
            ResetLeapingWait();
            return false;
        }
        // 拼命模式（含 6 秒锁存）不压手：血线低时站着停手等于站在人堆里等死。
        if (IsDesperateLatch(frame))
        {
            ResetLeapingWait();
            return false;
        }
        // 动态等待决策器：必须先有一个当前最佳崩破候选（与交刀用同一套挑选/评分口径），否则谈不上等。
        var candidate = SelectLeapingTarget(
            frame, allowSmiteFinisher: true, CurrentLeapingLock(frame), _risk.Update(frame).Risk3s);
        if (candidate is not { } best)
        {
            ResetLeapingWait();
            return false;
        }
        // 硬性「不能等」门槛：自身读条中 / 地天快结束 / 血线 ≤50% / 周围敌人 <5 —— 等下去纯亏。
        if (frame.Player.IsCasting == true
            || chitenRemainMs - CastMarginMs <= 50
            || (FrameQuery.HpPercent(frame.Player) ?? 100) <= HoldMinSelfHpPercent
            || CountNearbyEnemies(frame, NearbyEnemyRadius) < BatchCrowdCount)
        {
            ResetLeapingWait();
            return false;
        }
        // 当前机会已经足够好（一刀能真秒 ≥2）：双杀窗口只有一瞬间，为赌第三个再等是负期望。
        if (best.KillCount >= Math.Max(2, OverlapReleaseCover))
        {
            ResetLeapingWait();
            return false;
        }
        // 首次开窗：记下此刻手上的崩破 id 与时间基准。
        if (!_waitActive)
        {
            CollectLeapingMarkIds(frame, _usableMarks);
            _waitActive = true;
            _waitOpenedAtMs = now;
            _waitLastFreshAtMs = now;
            _waitOpenedMarkIds.Clear();
            foreach (var id in _usableMarks)
                _waitOpenedMarkIds.Add(id);
            return true;
        }
        // 机会衰减：崩破剩余 ≤2 秒（敌人已跑远，再赌新崩破追不上）或目标接近 20 米上限（正在离开有效范围）。
        if (best.MarkRemainMs <= CrowdHoldUrgentRemainMs
            || best.Distance > LeapingRange - 2f)
        {
            ResetLeapingWait();
            return false;
        }
        // 新崩破追踪：出现能同刀覆盖（≤5 米溅射）的新崩破 → 双杀到手，立刻交刀。
        CollectLeapingMarkIds(frame, _usableMarks);
        if (AnyNewMarkTogether(frame, _usableMarks, _waitOpenedMarkIds))
        {
            ResetLeapingWait();
            return false;
        }
        // 空等早退：开窗起 0.4 秒没等到第 2 个同刀崩破 → 放刀（避免「等不出来」）。
        if (now - _waitLastFreshAtMs >= BatchIdleGiveUpMs)
        {
            ResetLeapingWait();
            return false;
        }
        // 最大等待 2 秒（上限、非强制）。
        if (now - _waitOpenedAtMs >= WaitMaxMs)
        {
            ResetLeapingWait();
            return false;
        }
        return true;
    }

    // 地天入场让位判定（GCD 通道）：用与 oGCD 通道完全相同的 EvaluateChiten 口径评估本帧地天是否会出手，
    // 只填该规则用到的字段（人数、血量、地天/残心状态、回天、职能、空间态势、蓄势暂停）。
    private SamuraiPvpOgcdContext BuildChitenYieldContext(ICombatFrame frame, IResolverContext context)
    {
        var spatial = _spatial.Update(frame);
        var hpPercent = FrameQuery.HpPercent(frame.Player);
        return new SamuraiPvpOgcdContext(
            frame,
            context,
            target: null,
            distance: null,
            hpPercent: hpPercent,
            targetHpPercent: 100,
            nearbyEnemies: SamuraiPvpTargeting.CountNearbyEnemies(frame, SamuraiPvpTargeting.NearbyEnemyRadius),
            recentHpDropPercent: TrackHpDrop(frame, hpPercent),
            hasEcho: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.EchoStatusId),
            hasTendoProc: false,
            hasMeikyoFinisherPending: false,
            hasZanshinProc: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyStatusId)
                || SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyAltStatusId)
                || FrameQuery.Action(frame, SamuraiPvpActions.Chiten.Key)?.ResolvedId == SamuraiPvpActions.ZanshinId,
            hasChitenBuff: SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.ChitenStatusId),
            chitenHold: false,
            leapingPaused: _leapingLbPaused
                || SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingPause, false),
            leapingKillCount: 1,
            leapingSafetyStop: false,
            lastLeapingAtMs: _lastLeapingAtMs,
            smiteTarget: null,
            smiteDistance: null,
            hasPurifyableDebuff: false,
            useRoleActionContainer: false,
            movement: spatial.Movement,
            roleSelection: SamuraiPvpTargeting.RoleSelectionStatus(frame),
            enemyCentroidDistance: spatial.EnemyCentroidDistance);
    }

    // 斩铁剑最高优先级评估（GCD 通道复用 oGCD 规则）：只填斩铁剑判定所需的字段，其余保持默认。
    private ResolverResult EvaluateLeapingPriority(
        ICombatFrame frame,
        IResolverContext context,
        out string? matchedRuleId)
    {
        matchedRuleId = null;
        var leapingPaused = _leapingLbPaused
            || SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingPause, false);
        var killCount = Math.Clamp(
            SettingQuery.ReadIntOrDefault(context, SamuraiPvpSettings.LeapingKillCount, 1), 1, 5);
        var safetyStop = SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.LeapingSafetyStop, true);
        var ctx = new SamuraiPvpOgcdContext(
            frame,
            context,
            target: null,
            distance: null,
            hpPercent: FrameQuery.HpPercent(frame.Player),
            targetHpPercent: 100,
            nearbyEnemies: 0,
            recentHpDropPercent: 0,
            hasEcho: false,
            hasTendoProc: false,
            hasMeikyoFinisherPending: false,
            hasZanshinProc: false,
            hasChitenBuff: false,
            chitenHold: false,
            leapingPaused: leapingPaused,
            leapingKillCount: killCount,
            leapingSafetyStop: safetyStop,
            lastLeapingAtMs: _lastLeapingAtMs,
            smiteTarget: null,
            smiteDistance: null,
            hasPurifyableDebuff: false,
            useRoleActionContainer: false,
            risk: _risk.Update(frame).Risk3s,
            desperate: IsDesperateLatch(frame),
            leapingLockId: CurrentLeapingLock(frame));
        var result = SamuraiPvpOgcdRules.EvaluateLeapingLb(in ctx);
        if (result.Outcome != ResolverOutcome.Execute)
            return ResolverResult.NoDecision;
        matchedRuleId = SamuraiPvpOgcdRules.RuleLeapingLb;
        var now = frame.Header.SampledAtMs;
        _lastLeapingAtMs = now;
        _leapingLockId = result.Intent.Target.Kind == ActionTargetKind.ObjectId
            ? result.Intent.Target.Value
            : 0;
        _leapingLockAtMs = now;
        ResetLeapingWait();
        return result;
    }

    // 斩铁剑诊断（节流）：存在带我方崩破的候选目标却未斩时，记录候选斩杀数/阈值/锁与当前窗口。
    private void DiagnoseLeaping(
        ICombatFrame frame,
        in SamuraiPvpOgcdContext ctx,
        string? matchedRuleId,
        in ResolverResult result)
    {
        if (_log is null)
            return;
        if (result.Outcome == ResolverOutcome.Execute
            && string.Equals(matchedRuleId, SamuraiPvpOgcdRules.RuleLeapingLb, StringComparison.Ordinal))
        {
            return;
        }
        if (SelectLeapingTarget(
                frame, preferredId: CurrentLeapingLock(frame), selfRisk: _risk.Snapshot.Risk3s) is not { } candidate)
        {
            return;
        }
        var now = frame.Header.SampledAtMs;
        if (_lastLeapingDiagAtMs != long.MinValue && now - _lastLeapingDiagAtMs < SmiteDiagIntervalMs)
            return;
        _lastLeapingDiagAtMs = now;
        var window = frame.ExecutionWindow;
        var lockElapsed = ctx.LastLeapingAtMs == long.MinValue ? -1 : now - ctx.LastLeapingAtMs;
        // 把 EvaluateLeapingLb 里会让它放弃的几道门也记下来：就绪与否、主目标是否在地天溅射里、
        // 以及目标能否被斩铁剑命中；否则只看到 kills≥need 却 rule=none 无法区分卡在哪一步。
        _log.Info(
            $"SamuraiPvp leaping diag: target={candidate.Target.ObjectId} hp={candidate.TargetHpPercent}% "
            + $"cut={candidate.CutPercent}% finisher={candidate.FinisherKill} kills={candidate.KillCount} "
            + $"need={ctx.LeapingKillCount} role={ctx.RoleSelection} ready={ReadyEnemy(frame, Leaping, out _)} "
            + $"splashChiten={HasChitenEnemyInLeapingSplash(frame, candidate.Target)} "
            + $"reach={TargetQuery.CanReach(frame, Leaping.Key, candidate.Target.ObjectId, true)} "
            + $"paused={ctx.LeapingPaused} hold={ctx.ChitenHold} "
            + $"selfHp={ctx.HpPercent?.ToString() ?? "?"}% desperate={ctx.Desperate} "
            + $"risk={ctx.Risk} landingRisk={candidate.LandingRisk:0.00} frontLine={candidate.FrontLine:0.00} "
            + $"score={candidate.Score:0} "
            + $"marks={SamuraiPvpTargeting.CountOurMarksInLeapingRange(frame)} "
            + $"lock={ctx.LeapingLockId} lockElapsed={lockElapsed} wait={_waitActive} "
            + $"window[remain={window.GcdRemainingMs} gcd={window.CanSubmitGcd} ogcd={window.CanSubmitOgcd} "
            + $"idle={window.CanSubmitIdleOgcd} weaves={window.WeavesThatFit}] "
            + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome}");
    }

    // 猛击诊断（节流）：确认是"没有 ≤25% 的 10 米内目标"还是"职能没选猛击/容器状态不对"。
    private void DiagnoseSmite(
        ICombatFrame frame,
        in SamuraiPvpOgcdContext ctx,
        (EntitySnapshot Target, float Distance)? smite,
        string? matchedRuleId,
        in ResolverResult result)
    {
        if (_log is null)
            return;
        var now = frame.Header.SampledAtMs;

        // 只要 12 米内有生命 ≤50% 的敌人就节流记录一次：能看到候选、目标筛选与容器快照的真实状态。
        var lowHp = 101;
        var lowDistance = float.MaxValue;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!SamuraiPvpTargeting.IsEnemyPlayer(frame, entity))
                continue;
            if (SamuraiPvpTargeting.HitboxDistance(frame, entity) is not { } distance
                || distance > SmiteDiagEnemyRange)
            {
                continue;
            }
            var hp = FrameQuery.HpPercent(entity) ?? 100;
            if (hp <= 50 && hp < lowHp)
            {
                lowHp = hp;
                lowDistance = distance;
            }
        }

        if (smite is { } candidate && (now - _lastSmiteDiagAtMs >= SmiteDiagIntervalMs || _lastSmiteDiagAtMs == long.MinValue))
        {
            _lastSmiteDiagAtMs = now;
            var targetHp = FrameQuery.HpPercent(candidate.Target) ?? -1;
            _log.Info(
                $"SamuraiPvp smite diag: target={candidate.Target.ObjectId} hp={targetHp}% dist={candidate.Distance:0.0} "
                + $"current={ctx.Frame.CurrentTarget.ObjectId ?? 0} role={RoleSelectionStatus(ctx.Frame)} "
                + $"auto={SamuraiPvpSettings.IsRoleActionEnabled(ctx.Context, SamuraiPvpSettings.RoleActionSmite)} "
                + $"useContainer={ctx.UseRoleActionContainer} "
                + $"container={DescribeAction(ctx.Frame, RoleActionContainer.Key)} "
                + $"smite={DescribeAction(ctx.Frame, Smite.Key)} "
                + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome}");
            return;
        }

        if (lowHp <= 50 && (now - _lastSmiteDiagAtMs >= SmiteDiagIntervalMs || _lastSmiteDiagAtMs == long.MinValue))
        {
            _lastSmiteDiagAtMs = now;
            _log.Info(
                $"SamuraiPvp smite none: lowEnemyHp={lowHp}% dist={lowDistance:0.0} "
                + $"current={ctx.Frame.CurrentTarget.ObjectId ?? 0} role={RoleSelectionStatus(ctx.Frame)} "
                + $"auto={SamuraiPvpSettings.IsRoleActionEnabled(ctx.Context, SamuraiPvpSettings.RoleActionSmite)} "
                + $"useContainer={ctx.UseRoleActionContainer} "
                + $"container={DescribeAction(ctx.Frame, RoleActionContainer.Key)} "
                + $"smite={DescribeAction(ctx.Frame, Smite.Key)} "
                + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome}");
        }
    }

    // 防御诊断（节流）：进入压力状态（生命 ≤85% 或身边有敌人）后每秒记录一次保命技能的真实就绪快照，
    // 用于区分"阈值没触发"与"技能在 CD/不可用/资源不足"，避免再次出现整场无保命动作却无从定位。
    private void DiagnoseDefense(
        ICombatFrame frame,
        in SamuraiPvpOgcdContext ctx,
        string? matchedRuleId,
        in ResolverResult result)
    {
        if (_log is null)
            return;
        if (ctx.HpPercent is not { } hp)
            return;
        if (hp > 85 && ctx.NearbyEnemies == 0)
            return;
        var now = frame.Header.SampledAtMs;
        if (_lastDefenseDiagAtMs != long.MinValue && now - _lastDefenseDiagAtMs < DefenseDiagIntervalMs)
            return;
        _lastDefenseDiagAtMs = now;
        _log.Info(
            $"SamuraiPvp defense diag: hp={hp}% drop={ctx.RecentHpDropPercent} nearby={ctx.NearbyEnemies} "
            + $"rule={matchedRuleId ?? "none"} outcome={result.Outcome} "
            + $"selfHeal={DescribeAction(frame, SelfHeal.Key)} guard={DescribeAction(frame, Guard.Key)} "
            + $"guardAlt={DescribeAction(frame, GuardAlt.Key)} elixir={DescribeAction(frame, HiElixir.Key)} "
            + $"purify={DescribeAction(frame, Purify.Key)} chiten={DescribeAction(frame, Chiten.Key)}");
    }

    private static string DescribeAction(ICombatFrame frame, ActionCatalogKey key)
    {
        var state = FrameQuery.Action(frame, key);
        return state is not { } s
            ? "missing"
            : $"[resolved={s.ResolvedId?.ToString() ?? "null"},unlocked={s.IsUnlocked?.ToString() ?? "null"},"
                + $"usable={s.IsUsable?.ToString() ?? "null"},offcd={s.IsOffCooldown?.ToString() ?? "null"},"
                + $"res={s.IsResourceSufficient?.ToString() ?? "null"},cd={s.CooldownRemainingMs?.ToString() ?? "null"}]";
    }

    /// <summary>
    /// 脱战队列（Pull 通道）：宿主在脱战且非 PvE 主动开怪时只运行 Pull 队列，Ogcd 队列不会执行。
    /// PvP 区域脱战时只维持自动冲刺（29057），不主动攻击附近敌人；进战后交由常规 Ogcd 队列处理。
    /// </summary>
    public ResolverResult Pull(ICombatFrame frame, IResolverContext context, out string? matchedRuleId)
    {
        matchedRuleId = null;
        if (!SamuraiPvpTargeting.IsPvpSamurai(frame)
            || SamuraiPvpTargeting.InPvpCombat(frame)
            || IsDefensiveHold(frame))
        {
            return ResolverResult.NoDecision;
        }
        var pull = SamuraiPvpOgcdRules.EvaluateSprintOnly(frame, context, out matchedRuleId);
        Record(frame, ResolverLane.Pull, matchedRuleId, in pull);
        return pull;
    }

    /// <summary>防御状态或军用圣灵药读条期间暂停所有输出，避免发动其它技能解除防御/打断读条。</summary>
    private static bool IsDefensiveHold(ICombatFrame frame) =>
        SamuraiPvpTargeting.HasSelfStatus(frame, SamuraiPvpActions.GuardStatusId)
        || (frame.Player.IsCasting == true
            && frame.Player.CastActionId == SamuraiPvpActions.HiElixirId);

    /// <summary>自身目标动作是否就绪（与宿主 ValidateLive 一致：要求 IsUsable 且非 AoE 禁用）。</summary>
    internal static bool Ready(ICombatFrame frame, in ActionCatalogEntry entry, out uint resolvedId)
    {
        resolvedId = FrameQuery.Action(frame, entry.Key)?.ResolvedId ?? 0;
        return ActionReadyQuery.IsReady(frame, entry);
    }

    /// <summary>自身目标动作是否就绪。</summary>
    internal static bool ReadySelf(ICombatFrame frame, in ActionCatalogEntry entry) =>
        Ready(frame, entry, out _);

    /// <summary>
    /// 玩家目标动作是否就绪：按显式目标口径判定，不依赖"当前选中目标恰好是目标"的 IsUsable。
    /// 意图可指向非当前选中的敌方玩家，真实目标的可打性由宿主提交时的原生 IsReadyOnTarget + CheckActionRange 复核。
    /// 但宽松口径（已过冷却且资源足够）在两种场景下与原生接受条件不一致，必须收紧为 IsUsable：
    /// 1. 自身被眩晕/沉默/睡眠/冻结：原生全部不可用而 IsOffCooldown 仍为真，会每帧提交被拒并拖死 GCD 通道；
    /// 2. GCD 技能的宿主排队窗（GCD 剩余 1–500ms）：原生队列要剩余 ≤450ms 才接纳，451–500ms 段
    ///    IsUsable=false，宽松口径却报就绪，提交即被宿主 ActionUnavailable。
    /// </summary>
    internal static bool ReadyEnemy(ICombatFrame frame, in ActionCatalogEntry entry, out uint resolvedId)
    {
        var state = FrameQuery.Action(frame, entry.Key);
        resolvedId = state?.ResolvedId ?? 0;
        // IsUsable=false 但 IsOffCooldown=true 且冷却残值 >0 的过渡帧（实测猛击/刀背会提前 ~300ms 报就绪）：
        // 必须等真实冷却归零再提交，否则宿主原生校验失败、每帧重试。
        if (state is { CooldownRemainingMs: > 0 })
            return false;
        if (!FrameQuery.ActionReadyForExplicitTarget(frame, entry.Key))
            return false;
        if (IsPlayerActionLocked(frame))
            return false;
        if (entry.Kind == ActionKind.Gcd && InGcdQueueSlack(frame, entry))
            return false;
        return !frame.AoeDisabled || !entry.HasOffensiveAoe(resolvedId);
    }

    // 宿主排队窗内（可提交 GCD 且 GCD 尚未转好）原生队列未必已开（≤450ms），以 IsUsable 为准。
    private static bool InGcdQueueSlack(ICombatFrame frame, in ActionCatalogEntry entry)
    {
        var window = frame.ExecutionWindow;
        return window.CanSubmitGcd
            && window.GcdRemainingMs is > 0
            && FrameQuery.Action(frame, entry.Key)?.IsUsable != true;
    }

    /// <summary>对指定敌方玩家目标检查动作就绪、射程与可达性。</summary>
    internal static bool ReadyHostile(
        ICombatFrame frame,
        in ActionCatalogEntry entry,
        in EntitySnapshot target,
        float? distance,
        float range,
        out uint resolvedId)
    {
        if (!ReadyEnemy(frame, entry, out resolvedId))
            return false;
        if (distance is not { } d || d > range)
            return false;
        return TargetQuery.CanReach(frame, entry.Key, target.ObjectId, d <= range);
    }

    internal static ActionTarget TargetOf(in EntitySnapshot target) => ActionTarget.ForObjectId(target.ObjectId);

    internal static ResolverResult GcdOnTarget(in ActionCatalogEntry entry, in EntitySnapshot target) =>
        IntentBuild.Gcd(entry.Key, TargetOf(target));

    internal static ResolverResult GcdSelf(in ActionCatalogEntry entry) =>
        IntentBuild.Gcd(entry.Key, ActionTarget.Self);

    internal static ResolverResult OgcdOnTarget(in ActionCatalogEntry entry, in EntitySnapshot target) =>
        IntentBuild.Ogcd(entry.Key, target: TargetOf(target));

    internal static ResolverResult OgcdSelf(in ActionCatalogEntry entry) =>
        IntentBuild.Ogcd(entry.Key, target: ActionTarget.Self);

    // 允许在 GCD 空闲窗口（GCD 剩余 0、无在途动作）直接插出的能力技：保命链与补刀不能因为
    // 上一周期的插槽已耗尽（或 GCD 通道让路）而永远排不进来。
    internal static ResolverResult OgcdSelfIdle(in ActionCatalogEntry entry) =>
        ResolverResult.Execute(OgcdSelf(entry).Intent with { AllowIdleOgcd = true });

    internal static ResolverResult OgcdOnTargetIdle(in ActionCatalogEntry entry, in EntitySnapshot target) =>
        ResolverResult.Execute(OgcdOnTarget(entry, target).Intent with { AllowIdleOgcd = true });
}
