using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpTargeting;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP 调试面板每帧采样指标（仅标量，不保留帧引用）。</summary>
internal readonly record struct SamuraiPvpDebugMetrics(
    bool InPvp,
    bool LeapingReady,
    long LeapingCooldownMs,
    bool LeapingPaused,
    bool ChitenHold,
    int EnemyPlayers,
    int MarkedEnemies,
    int BestKillCount,
    int BestMitigationCount,
    int BestMitigationCutPercent,
    bool BestMitigationBlocked,
    bool HasEcho,
    bool HasTendoProc,
    bool HasZanshinProc,
    int SelfHpPercent,
    int NearbyEnemies,
    int LowHpEnemies,
    int SelfSavePhase);

/// <summary>
/// 武士 PvP 调试面板：显示斩铁剑就绪/暂停、敌方玩家与崩破/斩杀计数、回天与雪月花/残心预备状态以及决策轨迹。
/// </summary>
internal sealed class SamuraiPvpDebugPanel : PriorityDebugPanelBase
{
    private readonly AcrDebugMonitor<SamuraiPvpDebugMetrics> _monitor;

    public SamuraiPvpDebugPanel(AcrDebugMonitor<SamuraiPvpDebugMetrics> monitor)
        : base(traceCapacity: 24)
    {
        _monitor = monitor;
    }

    /// <inheritdoc />
    public override string PanelKey => "sam.pvp.debug";

    /// <inheritdoc />
    public override string TitleKey => "ai.sam.pvp.debug.title";

    /// <inheritdoc />
    protected override string MetricsHeaderKey => "ai.sam.pvp.debug.metrics";

    /// <inheritdoc />
    protected override string TraceHeaderKey => "ai.sam.pvp.debug.trace";

    /// <inheritdoc />
    protected override string SwitchesHeaderKey => "ai.sam.pvp.debug.switches";

    /// <summary>采样当前帧的 PvP 调试指标；policy 提供热键暂停状态。</summary>
    public static SamuraiPvpDebugMetrics Sample(ICombatFrame frame, SamuraiPvpPolicy? policy = null)
    {
        var inPvp = IsPvpSamurai(frame);
        var leapingState = FrameQuery.Action(frame, SamuraiPvpActions.Leaping.Key);
        var leapingReady = ActionReadyQuery.IsReady(frame, SamuraiPvpActions.Leaping);

        var enemyPlayers = 0;
        var markedEnemies = 0;
        var lowHpEnemies = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            enemyPlayers++;
            if (HasOurMark(frame, entity.ObjectId))
                markedEnemies++;
            if ((FrameQuery.HpPercent(entity) ?? 100) <= SmiteExecuteHpPercent
                && HitboxDistance(frame, entity) is { } smiteDistance && smiteDistance <= SmiteRange)
            {
                lowHpEnemies++;
            }
        }

        var best = SelectLeapingTarget(frame);
        var scan = best is { } selected
            ? SamuraiPvpMitigation.Scan(frame, selected.Target)
            : default;
        return new SamuraiPvpDebugMetrics(
            InPvp: inPvp,
            LeapingReady: leapingReady,
            LeapingCooldownMs: Math.Max(0, leapingState?.CooldownRemainingMs ?? 0),
            LeapingPaused: policy?.IsLeapingLbPaused ?? false,
            ChitenHold: policy?.IsChitenHoldActive ?? false,
            EnemyPlayers: enemyPlayers,
            MarkedEnemies: markedEnemies,
            BestKillCount: best?.KillCount ?? 0,
            BestMitigationCount: scan.Count,
            BestMitigationCutPercent: (int)MathF.Round(scan.Cut * 100f),
            BestMitigationBlocked: scan.Blocked,
            HasEcho: HasSelfStatus(frame, SamuraiPvpActions.EchoStatusId),
            HasTendoProc: HasSelfStatus(frame, SamuraiPvpActions.TendoProcStatusId),
            HasZanshinProc: HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyStatusId)
                || HasSelfStatus(frame, SamuraiPvpActions.ZanshinReadyAltStatusId)
                || FrameQuery.Action(frame, SamuraiPvpActions.Chiten.Key)?.ResolvedId == SamuraiPvpActions.ZanshinId,
            SelfHpPercent: FrameQuery.HpPercent(frame.Player) ?? 0,
            NearbyEnemies: CountNearbyEnemies(frame, SelfSaveDangerRadius),
            LowHpEnemies: lowHpEnemies,
            SelfSavePhase: SelfSavePhaseOf(frame));
    }

    /// <inheritdoc />
    protected override void PopulateSnapshot(IAcrPanelContext context, PriorityDebugSnapshot snapshot)
    {
        var m = _monitor.Metrics;

        var leapingText = m.LeapingReady
            ? context.Resolve("ai.sam.pvp.debug.ready")
            : context.Resolve("ai.sam.pvp.debug.cd_sec", m.LeapingCooldownMs / 1000.0);
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.leaping_lb"), leapingText, m.LeapingReady));

        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.leaping_paused"),
            m.LeapingPaused
                ? context.Resolve("ai.sam.pvp.debug.yes")
                : context.Resolve("ai.sam.pvp.debug.no"),
            m.LeapingPaused));

        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.chiten_hold"),
            context.Resolve(m.ChitenHold ? "ai.sam.pvp.debug.chiten_hold_active" : "ai.sam.pvp.debug.chiten_hold_inactive"),
            m.ChitenHold));

        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.enemy_players"), m.EnemyPlayers.ToString()));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.marked_enemies"), m.MarkedEnemies.ToString(),
            m.MarkedEnemies > 0));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.best_kill_count"), m.BestKillCount.ToString(),
            m.BestKillCount > 0));
        var mitiText = m.BestMitigationBlocked
            ? context.Resolve("ai.sam.pvp.debug.miti_blocked")
            : context.Resolve("ai.sam.pvp.debug.miti_cut", m.BestMitigationCount, m.BestMitigationCutPercent);
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.target_miti"), mitiText,
            m.BestMitigationCount > 0 || m.BestMitigationBlocked));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.echo"),
            context.Resolve(m.HasEcho ? "ai.sam.pvp.debug.echo_active" : "ai.sam.pvp.debug.echo_inactive"),
            m.HasEcho));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.tendo"),
            context.Resolve(m.HasTendoProc ? "ai.sam.pvp.debug.tendo_active" : "ai.sam.pvp.debug.tendo_inactive"),
            m.HasTendoProc));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.zanshin"),
            context.Resolve(m.HasZanshinProc ? "ai.sam.pvp.debug.zanshin_active" : "ai.sam.pvp.debug.zanshin_inactive"),
            m.HasZanshinProc));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.self_hp"),
            context.Resolve("ai.sam.pvp.debug.self_hp_value", m.SelfHpPercent),
            m.SelfHpPercent <= SelfSaveGuardHpPercent));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.nearby_enemies"), m.NearbyEnemies.ToString(),
            m.NearbyEnemies > 0));
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.low_hp_enemies"), m.LowHpEnemies.ToString(),
            m.LowHpEnemies > 0));
        var selfSaveText = m.SelfSavePhase switch
        {
            SelfSavePhaseGuard => context.Resolve("ai.sam.pvp.debug.self_save_guard"),
            SelfSavePhasePurify => context.Resolve("ai.sam.pvp.debug.self_save_purify"),
            SelfSavePhaseMeikyo => context.Resolve("ai.sam.pvp.debug.self_save_meikyo"),
            _ => context.Resolve("ai.sam.pvp.debug.self_save_none"),
        };
        snapshot.Metrics.Add(new MetricEntry(
            context.Resolve("ai.sam.pvp.debug.self_save"), selfSaveText, m.SelfSavePhase != SelfSavePhaseNone));

        AddTraceSwitch(context, snapshot, _monitor, "sam-pvp-trace-capture", "ai.sam.pvp.debug.switch_trace");
    }
}
