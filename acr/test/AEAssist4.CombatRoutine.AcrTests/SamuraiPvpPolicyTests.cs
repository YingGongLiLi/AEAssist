using System.Numerics;
using AEAssist.ACR.SamuraiPvpAI;
using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using Xunit;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpActions;

namespace AEAssist4.CombatRoutine.Tests;

/// <summary>验证武士 PvP 执行策略：连击/回天/明镜止水 GCD 选择、自动斩铁剑筛选/阈值/暂停/防误触，以及包声明完整性。</summary>
public sealed class SamuraiPvpPolicyTests
{
    private const ulong PlayerId = 1;
    private const ulong EnemyA = 10;
    private const ulong EnemyB = 20;
    private const ulong EnemyC = 30;
    private const ulong EnemyD = 40;
    private const ulong OtherPlayerId = 99;
    private const uint OverallMitigationStatusId = 3003;
    private const uint BraveryStatusId = 4479;
    private const uint WardStatusId = 3039;
    private const uint ImmuneStatusId = 4410;
    private const uint TransferStatusId = 4352;

    [Fact]
    public void GcdSelectsYukikazeComboAndFollowsComboStage()
    {
        var policy = new SamuraiPvpPolicy();

        var stage0 = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Yukikaze, YukikazeId)]);
        var result0 = policy.Gcd(stage0, new ResolverContext(1, default), out var rule0);
        Assert.Equal(ResolverOutcome.Execute, result0.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, rule0);
        Assert.Equal(Yukikaze.Key, result0.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result0.Intent.Target);

        var stage1 = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Gekko, GekkoId)],
            combo: new ComboSnapshot(YukikazeId, 10_000));
        var result1 = policy.Gcd(stage1, new ResolverContext(1, default), out var rule1);
        Assert.Equal(ResolverOutcome.Execute, result1.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, rule1);
        Assert.Equal(Gekko.Key, result1.Intent.ActionKey);

        var stage2 = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Kasha, KashaId)],
            combo: new ComboSnapshot(GekkoId, 10_000));
        var result2 = policy.Gcd(stage2, new ResolverContext(1, default), out var rule2);
        Assert.Equal(ResolverOutcome.Execute, result2.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, rule2);
        Assert.Equal(Kasha.Key, result2.Intent.ActionKey);
    }

    [Fact]
    public void PvpTrainingDummyIsTargetedOnlyAfterEnteringCombat()
    {
        // 狼狱木桩（训练假人 NameId 541）在 PvP 区域内合法。
        // 进行中的 PvP 对战副本（大战场等）里战斗标记只在首次交手后才点亮，脱战也必须能主动接敌，
        // 否则只会补冲刺永远进不了战；非副本 PvP 区域（狼狱停船场等）脱战仍不主动起手。
        var policy = new SamuraiPvpPolicy();
        var dummy = TrainingDummy(EnemyA, new Vector3(3, 0, 0));

        var dutyIdle = BuildFrame([dummy], actions: [State(Yukikaze, YukikazeId)], inCombat: false);
        Assert.False(SamuraiPvpTargeting.InPvpCombat(dutyIdle));
        Assert.True(SamuraiPvpTargeting.CanRunPvpRotation(dutyIdle));
        var idleResult = policy.Gcd(dutyIdle, new ResolverContext(1, default), out var idleRule);
        Assert.Equal(ResolverOutcome.Execute, idleResult.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, idleRule);
        Assert.Equal(Yukikaze.Key, idleResult.Intent.ActionKey);

        // 非副本 PvP 区域脱战：只允许冲刺，不自动起手。
        var openWorld = dutyIdle with { Encounter = dutyIdle.Encounter with { DutyState = DutyState.None } };
        Assert.False(SamuraiPvpTargeting.CanRunPvpRotation(openWorld));
        Assert.Equal(ResolverOutcome.NoDecision, policy.Gcd(openWorld, new ResolverContext(1, default), out _).Outcome);

        var engaged = BuildFrame([dummy], actions: [State(Yukikaze, YukikazeId)], inCombat: true);
        Assert.True(SamuraiPvpTargeting.InPvpCombat(engaged));
        var selected = SamuraiPvpTargeting.SelectPrimaryTarget(engaged, SamuraiPvpTargeting.MeleeRange);
        Assert.NotNull(selected);
        Assert.Equal(EnemyA, selected.Value.ObjectId);
        var result = policy.Gcd(engaged, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void PvpDutyWaitingToStartOnlySprints()
    {
        // 进场候场阶段（DutyState=InProgress 但 IsDutyStarted=false）：宿主已给「进行中」标记，
        // 但服务器还没开放技能，此时不能按脱战接敌口径空放地天/奥义斩浪（实测每 200ms 重提到 TimedOut）。
        // 只保留自动冲刺；正式开局后（IsDutyStarted=true）脱战接敌仍然生效。
        var actions = new[]
        {
            State(Yukikaze, YukikazeId),
            State(Chiten, ChitenId),
            State(Dash, DashId),
        };
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: actions,
            inCombat: false);
        var staging = frame with
        {
            Encounter = frame.Encounter with { DutyState = DutyState.InProgress, IsDutyStarted = false },
        };
        Assert.False(SamuraiPvpTargeting.CanRunPvpRotation(staging));
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(ResolverOutcome.NoDecision, policy.Gcd(staging, new ResolverContext(1, default), out _).Outcome);
        // oGCD 通道在候场阶段同样只走 sprint-only 分支（与 Pull 一致），不会放地天/残心/斩铁剑。
        var sprintOnly = policy.Ogcd(staging, new ResolverContext(1, default), out var sprintRule);
        Assert.Equal(ResolverOutcome.Execute, sprintOnly.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, sprintRule);
        Assert.Equal(Dash.Key, sprintOnly.Intent.ActionKey);

        var pull = policy.Pull(staging, new ResolverContext(1, default), out var pullRule);
        Assert.Equal(ResolverOutcome.Execute, pull.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, pullRule);
        Assert.Equal(Dash.Key, pull.Intent.ActionKey);

        var started = staging with { Encounter = staging.Encounter with { IsDutyStarted = true } };
        Assert.True(SamuraiPvpTargeting.CanRunPvpRotation(started));
        var engagedResult = policy.Gcd(started, new ResolverContext(1, default), out var engagedRule);
        Assert.Equal(ResolverOutcome.Execute, engagedResult.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, engagedRule);
    }

    [Fact]
    public void DeadFrameProducesNoPvpDecision()
    {
        // 死亡帧不应产出任何动作决策：宿主 gate 虽会拦真实提交，但 ACR 仍逐帧提交连击/冲刺，
        // 被宿主以 ActionUnavailable/TimedOut 拒绝（实测死亡帧 suppressed 计数飙升）。
        var actions = new[]
        {
            State(Yukikaze, YukikazeId),
            State(Chiten, ChitenId),
            State(Dash, DashId),
        };
        var alive = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: actions);
        var dead = alive with { Player = alive.Player with { IsDead = true } };

        Assert.False(SamuraiPvpTargeting.CanRunPvpRotation(dead));
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(ResolverOutcome.NoDecision, policy.Gcd(dead, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(ResolverOutcome.NoDecision, policy.Ogcd(dead, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(ResolverOutcome.NoDecision, policy.Pull(dead, new ResolverContext(1, default), out _).Outcome);

        // 存活帧仍正常出手，确认短路只针对死亡帧。
        Assert.True(SamuraiPvpTargeting.CanRunPvpRotation(alive));
        Assert.Equal(ResolverOutcome.Execute, policy.Gcd(alive, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void TrainingDummyIsNotPvpTargetOutsidePvpArea()
    {
        var dummy = TrainingDummy(EnemyA, new Vector3(3, 0, 0));
        var pvp = BuildFrame([dummy]);
        Assert.True(SamuraiPvpTargeting.IsEnemyPlayer(pvp, dummy));

        var pve = pvp with { Encounter = pvp.Encounter with { IsPvp = false } };
        Assert.False(SamuraiPvpTargeting.IsEnemyPlayer(pve, dummy));
    }

    [Fact]
    public void GcdUsesEchoSelfAreaVariantWhenEchoIsActive()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            statuses: [SelfStatus(EchoStatusId)],
            actions: [State(Hyosetsu, HyosetsuId)],
            combo: new ComboSnapshot(0, 0));

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleEcho, ruleId);
        Assert.Equal(Hyosetsu.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);
    }

    [Fact]
    public void GcdSkipsAoeWhenNearbySamuraiHasChiten()
    {
        // 6 米内有处于地天（1240）的敌方武士：回天三式与奥义斩浪都停手，改用单体雪风连击。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(5, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [SelfStatus(EchoStatusId), EnemyStatus(EnemyB, ChitenStatusId)],
            actions:
            [
                State(Hyosetsu, HyosetsuId),
                State(OgiNamikiri, OgiNamikiriId),
                State(Yukikaze, YukikazeId),
            ],
            combo: new ComboSnapshot(0, 0));

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(Yukikaze.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void LeapingLbSkippedWhenChitenSamuraiInsideSplashCircle()
    {
        // 主目标旁的敌方武士处于地天：斩铁剑 5 米溅射会打到他，这一刀不打。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyB, ChitenStatusId)],
            actions: [State(Leaping, LeapingId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
    }

    [Fact]
    public void GcdUsesTendoFinisherWhenProcIsActive()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)]);

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleKaeshi, ruleId);
        Assert.Equal(MeikyoFinisher.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void GcdSkipsOgiCastWhenSurroundedButAllowsHealthyTendoCombo()
    {
        // 被围（≥3 敌）时读条技会被钉在原地 1.5 秒：
        //   - 奥义斩浪是纯输出，被围一律不起手，把走位权交还玩家；
        //   - 天道雪月花是明镜连招唯一起手（41454→41455），proc 窗口有限且战场几乎全程被围，
        //     一刀切禁读会让整场 0 次天道。只要玩家停稳、血量健康就允许搏连招；血量危险才让位保命。
        var policy = new SamuraiPvpPolicy();
        var crowd = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(-4, 0, 0)),
            EnemyPlayer(EnemyC, new Vector3(0, 0, 5)),
        };

        var ogiCrowded = BuildFrame(
            enemies: crowd,
            actions: [State(OgiNamikiri, OgiNamikiriId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(ogiCrowded, new ResolverContext(1, default), out _).Outcome);

        // 被围但血量健康：天道照常读条（默认满血）。
        var tendoCrowdedHealthy = BuildFrame(
            enemies: crowd,
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)]);
        Assert.Equal(
            MeikyoFinisher.Key,
            policy.Gcd(tendoCrowdedHealthy, new ResolverContext(1, default), out _).Intent.ActionKey);

        // 被围且血量危险：站桩读条等于送人头，仍不起手。
        var tendoCrowdedLowHp = BuildFrame(
            enemies: crowd,
            selfHp: 20_000,
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(tendoCrowdedLowHp, new ResolverContext(1, default), out _).Outcome);

        // 只有一名敌人时照常读条，避免把正常输出也误伤掉。
        var tendoSolo = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)]);
        Assert.Equal(
            MeikyoFinisher.Key,
            policy.Gcd(tendoSolo, new ResolverContext(1, default), out _).Intent.ActionKey);
    }

    [Fact]
    public void GcdResumesComboAfterKaeshiWasUsedInsteadOfRetryingIt()
    {
        // 回返已经打出（最近一次执行记录是 41455）：旧口径按 5 秒窗口把"终结或回返任一个近期用过"都当成待回返，
        // 导致整套打完后仍每帧提交已被消耗的回返、空转约 3 秒；现在应立刻回到雪风连击。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions:
            [
                State(MeikyoFinisher, MeikyoFinisherId),
                State(MeikyoKaeshi, MeikyoKaeshiId),
                State(Gekko, GekkoId),
            ],
            combo: new ComboSnapshot(YukikazeId, 10_000),
            sampledAtMs: 4_000,
            history: History((MeikyoFinisher, 1_000), (MeikyoKaeshi, 3_000)));

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(Gekko.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void GcdDoesNotSubmitUnusableKaeshiWhileWaitingForFollowUp()
    {
        // 回返是连击跟进技：被消耗后没有独立冷却（offcd 仍为 true），但原生 IsUsable=false。
        // 待回返窗口内也不能把宽松就绪口径当作可提交，否则宿主会连续 ActionUnavailable 并空过 GCD。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions:
            [
                State(MeikyoKaeshi, MeikyoKaeshiId, isUsable: false, isOffCooldown: true),
                State(Gekko, GekkoId),
            ],
            combo: new ComboSnapshot(YukikazeId, 10_000),
            sampledAtMs: 4_000,
            history: History((MeikyoFinisher, 1_000)));

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(Gekko.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GcdSkipsTendoFinisherWhileMoving()
    {
        var policy = new SamuraiPvpPolicy();
        // 天道雪月花是读条技：移动中即使 proc 激活、技能就绪也不提交，避免被 Movement 反复取消。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            isMoving: true);

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
        Assert.Null(ruleId);

        // 站定同一帧应正常打出终结技（与 GcdUsesTendoFinisherWhenProcIsActive 对齐）。
        var still = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)]);
        Assert.Equal(
            MeikyoFinisher.Key,
            policy.Gcd(still, new ResolverContext(1, default), out _).Intent.ActionKey);
    }

    [Fact]
    public void GcdBacksOffAfterInterruptedTendoFinisherCast()
    {
        // 天道雪月花读条被移动/受控打断后，proc 仍在但进入 1.2 秒退避，不再同帧换目标重读。
        var policy = new SamuraiPvpPolicy();
        var casting = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            sampledAtMs: 1_000) with
        {
            Player = BuildFrame(
                enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
                sampledAtMs: 1_000).Player with
            {
                IsCasting = true,
                CastActionId = MeikyoFinisherId,
                CastRemainingMs = 800,
            },
        };
        policy.Gcd(casting, new ResolverContext(1, default), out _);

        // 读条消失（被打断）且 proc 未消耗：本帧立即进入退避。
        var interrupted = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            sampledAtMs: 1_400);
        var during = policy.Gcd(interrupted, new ResolverContext(1, default), out var duringRule);
        Assert.Equal(ResolverOutcome.NoDecision, during.Outcome);
        Assert.Null(duringRule);

        var later = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            sampledAtMs: 2_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(later, new ResolverContext(1, default), out _).Outcome);

        // 退避结束（1_400 + 1_200 = 2_600ms）后恢复读条。
        var recovered = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            sampledAtMs: 2_700);
        var result = policy.Gcd(recovered, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleKaeshi, ruleId);
        Assert.Equal(MeikyoFinisher.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GcdDoesNotBackOffWhenTendoFinisherCastCompletes()
    {
        // 读条正常完成（proc 被消耗）不触发退避，后续连击正常评估。
        var policy = new SamuraiPvpPolicy();
        var castPlayer = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            sampledAtMs: 1_000).Player with
        {
            IsCasting = true,
            CastActionId = MeikyoFinisherId,
            CastRemainingMs = 800,
        };
        var casting = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(MeikyoFinisher, MeikyoFinisherId)],
            sampledAtMs: 1_000) with { Player = castPlayer };
        policy.Gcd(casting, new ResolverContext(1, default), out _);

        var completed = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            actions: [State(Yukikaze, YukikazeId)],
            sampledAtMs: 1_400);
        var result = policy.Gcd(completed, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(Yukikaze.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GcdBacksOffAfterInterruptedOgiCast()
    {
        // 奥义斩浪读条被打断后同样退避：29530 仍可读条时 1.2 秒内不再重读。
        var policy = new SamuraiPvpPolicy();
        var castPlayer = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            sampledAtMs: 1_000).Player with
        {
            IsCasting = true,
            CastActionId = OgiNamikiriId,
            CastRemainingMs = 1_000,
        };
        var casting = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId)],
            sampledAtMs: 1_000) with { Player = castPlayer };
        Assert.Equal(
            ResolverOutcome.Execute,
            policy.Gcd(casting, new ResolverContext(1, default), out _).Outcome);

        var interrupted = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId)],
            sampledAtMs: 1_300);
        var during = policy.Gcd(interrupted, new ResolverContext(1, default), out var duringRule);
        Assert.Equal(ResolverOutcome.NoDecision, during.Outcome);
        Assert.Null(duringRule);

        var later = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId)],
            sampledAtMs: 1_800);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(later, new ResolverContext(1, default), out _).Outcome);

        var recovered = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId)],
            sampledAtMs: 2_600);
        var result = policy.Gcd(recovered, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleOgi, ruleId);
        Assert.Equal(OgiNamikiri.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GcdPrefersOgiNamikiriWithinEightYalms()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(7, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId)]);

        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleOgi, ruleId);
        Assert.Equal(OgiNamikiri.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void LeapingLbSelectsMarkedTargetWithHighestSplashKillCount()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(15, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB), Mark(EnemyC)],
            actions: [State(Leaping, LeapingId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(Leaping.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void LeapingLbPreemptsGcdComboWhenReady()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId),
                State(Yukikaze, YukikazeId),
            ],
            window: IdleWindow());

        var policy = new SamuraiPvpPolicy();
        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(Leaping.Key, result.Intent.ActionKey);
        Assert.Equal(ActionKind.Ogcd, result.Intent.Kind);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
        Assert.True(result.Intent.AllowIdleOgcd);
    }

    [Fact]
    public void LeapingLbSkipsGcdQueueWindowAndDoesNotBlockNextOgcdWindow()
    {
        // GCD 末段排队窗口（oGCD 插槽已关闭）里 Gcd 通道不能抢挂斩铁剑，
        // 否则会被宿主 WindowUnavailable 拒绝并误上安全锁，导致接下来早期窗口也不斩。
        var lateWindow = new ExecutionWindow(
            GcdCycle: 1,
            GcdDurationMs: 2_400,
            GcdRemainingMs: 489,
            GcdQueueOpenMs: 500,
            AnimationLockRemainingMs: 0,
            EstimatedLatencyMs: 0,
            SafetyMarginMs: 0,
            WeaveLockBudgetMs: 600,
            WeavesThatFit: 0,
            AllowedWeaves: 0,
            ConfirmedWeaveCount: 0,
            SubmittedWeaveReservations: 0,
            SubmittedReservations: 0,
            RemainingWeaveCapacity: 0,
            CanSubmitGcd: true,
            OgcdQueueOpen: false,
            CanSubmitOgcd: false,
            SecondHalfOpen: true,
            ClosedForCycle: false);
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            window: lateWindow);

        var policy = new SamuraiPvpPolicy();
        var gcdResult = policy.Gcd(frame, new ResolverContext(1, default), out var gcdRule);
        Assert.Equal(ResolverOutcome.NoDecision, gcdResult.Outcome);
        Assert.NotEqual(SamuraiPvpOgcdRules.RuleLeapingLb, gcdRule);

        // 随后的早期 oGCD 窗口里应立刻可用（未被误上锁）。
        var earlyWindow = new ExecutionWindow(
            GcdCycle: 1,
            GcdDurationMs: 2_400,
            GcdRemainingMs: 1_500,
            GcdQueueOpenMs: 500,
            AnimationLockRemainingMs: 0,
            EstimatedLatencyMs: 0,
            SafetyMarginMs: 0,
            WeaveLockBudgetMs: 600,
            WeavesThatFit: 2,
            AllowedWeaves: 2,
            ConfirmedWeaveCount: 0,
            SubmittedWeaveReservations: 0,
            SubmittedReservations: 0,
            RemainingWeaveCapacity: 2,
            CanSubmitGcd: false,
            OgcdQueueOpen: true,
            CanSubmitOgcd: true,
            SecondHalfOpen: false,
            ClosedForCycle: false);
        var earlyFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            sampledAtMs: 1_200,
            window: earlyWindow);
        var ogcdResult = policy.Ogcd(earlyFrame, new ResolverContext(1, default), out var ogcdRule);
        Assert.Equal(ResolverOutcome.Execute, ogcdResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ogcdRule);
        Assert.Equal(Leaping.Key, ogcdResult.Intent.ActionKey);
    }

    [Fact]
    public void LeapingLbPreemptsPurifyAndOtherOgcdRules()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses:
            [
                Mark(EnemyA),
                // 止步（1345）可被净化解除但不封锁行动：斩铁剑仍可释放并优先于净化。
                new StatusSnapshot(PlayerId, BindStatusId, OtherPlayerId, 1_500, 1),
            ],
            actions:
            [
                State(Leaping, LeapingId),
                State(Purify, PurifyId),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(Leaping.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void StunnedPlayerPurifiesBeforeLeapingBecauseActionsAreLocked()
    {
        // 眩晕（1343）封锁一切行动（含斩铁剑）：宽松就绪判定会误报斩铁剑可用，
        // 此时应由净化先解控，而不是提交一个必被原生拒绝的斩铁剑。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses:
            [
                Mark(EnemyA),
                new StatusSnapshot(PlayerId, StunStatusId, OtherPlayerId, 1_500, 1),
            ],
            actions:
            [
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: true),
                State(Purify, PurifyId),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RulePurify, ruleId);
        Assert.Equal(Purify.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void LeapingLbRequiresOwnMarkAndRespectsKillCountThreshold()
    {
        var policy = new SamuraiPvpPolicy();
        var otherMarkFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses:
            [
                new StatusSnapshot(EnemyA, MarkStatusId, OtherPlayerId, 5_000, 1),
            ],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(otherMarkFrame, new ResolverContext(1, default), out _).Outcome);

        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB)],
            actions: [State(Leaping, LeapingId)]);
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var blocked = policy.Ogcd(frame, new ResolverContext(1, default, settings), out _);
        Assert.Equal(ResolverOutcome.NoDecision, blocked.Outcome);
    }

    [Fact]
    public void LeapingLbSkipsBelowLowHpLine()
    {
        // 低血禁斩（参考插件 NoCastLowHp=35%）：自身 30% 血即使目标带崩破也不交刀，先保命。
        var lowHp = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            selfHp: 30_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(lowHp, new ResolverContext(1, default), out _).Outcome);

        // 40% 血（高于 35% 禁斩线）且单挑：正常交刀。
        var normal = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            selfHp: 40_000);
        Assert.Equal(
            ResolverOutcome.Execute,
            new SamuraiPvpPolicy().Ogcd(normal, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void LeapingLbYieldsWhenAlliesAreChasingTheTarget()
    {
        // 被围攻收手（参考插件 AllyChase）：目标周围 12 米内 3 个队友追 1 个残血敌人 → 留给队友，省下极限槽。
        var chased = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 20_000),
                AllyPlayer(EnemyA + 1, new Vector3(4, 3, 0)),
                AllyPlayer(EnemyA + 2, new Vector3(4, -3, 0)),
                AllyPlayer(EnemyA + 3, new Vector3(7, 0, 0)),
            ],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(chased, new ResolverContext(1, default), out _).Outcome);

        // 目标满血（>80%）：队友一时收不掉，这一刀打得值 → 照常交刀。
        var healthyTarget = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                AllyPlayer(EnemyA + 1, new Vector3(4, 3, 0)),
                AllyPlayer(EnemyA + 2, new Vector3(4, -3, 0)),
                AllyPlayer(EnemyA + 3, new Vector3(7, 0, 0)),
            ],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.Execute,
            new SamuraiPvpPolicy().Ogcd(healthyTarget, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void LeapingLbAllowsHighScoreSingleKillInModeratelyRiskyLanding()
    {
        // 落点风险 0.70（5 敌围绕、无队友、自身 80% 血）是战场结构性基线，不再是硬禁单杀的理由。
        // 崩破成熟（Mark 剩 3000ms → 龄 1000ms）评分高，风险已计入 score 的 riskCost，这种机会应当放行。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(7, 0, 0)),
                EnemyPlayer(EnemyD, new Vector3(8, 0, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(9, 0, 0)),
            ],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            selfHp: 80_000);
        var result = new SamuraiPvpPolicy().Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
    }

    [Fact]
    public void LeapingLbStillBlocksExtremeLandingRiskSingleKill()
    {
        // 极端危险落点（≥0.80）仍硬禁单杀，这是「防送人头」的最后底线，不能被高分豁免绕过。
        // 5 敌围绕目标（密度拉满 0.45）+ 无队友（孤立 0.25）+ 目标在阵型最深处（depth 0.10×1）
        // = 0.80；血量保持 80% 避开 35% 禁斩线与拼命模式，单靠阵型深度触发极端门槛。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(8, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(5, 0, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(7, 0, 0)),
            ],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            selfHp: 80_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void ChitenHoldSkipsWhenDesperate()
    {
        // 拼命模式（血 60% + 蓝 0% → 综合健康度 36% ≤ 60%）不蓄势：站着停手等于站在人堆里等死。
        // 人群 5 人、血线 60%（>50%）都满足等待门槛，只有拼命模式把它拦下。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
            ],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                State(Yukikaze, YukikazeId),
            ],
            selfHp: 60_000,
            selfMp: 0);
        var policy = new SamuraiPvpPolicy();
        var result = policy.Gcd(frame, new ResolverContext(1, default, settings), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.False(policy.IsChitenHoldActive);
    }

    [Fact]
    public void ChitenHoldStopsGcdComboWhenLeapingAlmostReady()
    {
        // 地天反击姿态 + 我方崩破 + 斩铁剑约 2 秒后转好：Gcd 通道停手蓄势等地天继续挂崩破。
        // 动态等待门槛（参考插件 WaitEvaluator）：周围 ≥5 人、自身血线 >50%、当前只有单杀机会才进入等待。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
            ],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                State(Yukikaze, YukikazeId),
            ]);
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var policy = new SamuraiPvpPolicy();
        var result = policy.Gcd(frame, new ResolverContext(1, default, settings), out var ruleId);

        Assert.Equal(ResolverOutcome.StopLane, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleChitenHold, ruleId);
        Assert.True(policy.IsChitenHoldActive);
    }

    [Fact]
    public void ChitenHoldSuppressesOutputOgcdsButKeepsLeapingAndSelfSave()
    {
        // 蓄势窗口内 oGCD 只保留斩铁剑与保命链：早天/眩晕即使就绪也不能占动画锁。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
            ],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                State(Soten, SotenId),
                State(Stun, StunId),
                State(Purify, PurifyId),
            ]);
        var highThreshold = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(5),
        };
        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default, highThreshold), out var ruleId);

        // 斩铁剑达不到 5 杀、身上无异常无需净化，输出型能力技又被蓄势链排除 → 整帧 NoDecision。
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
        Assert.Null(ruleId);

        // 击杀阈值降到 1（满血 60k、崩破可斩）时，蓄势链第一条仍是斩铁剑，立即释放。
        var leapingReadyFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions: [State(Leaping, LeapingId), State(Soten, SotenId)]);
        var leapingReady = policy.Ogcd(
            leapingReadyFrame, new ResolverContext(1, default), out var leapingRule);
        Assert.Equal(ResolverOutcome.Execute, leapingReady.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, leapingRule);
        Assert.Equal(Leaping.Key, leapingReady.Intent.ActionKey);
    }

    [Fact]
    public void ChitenHoldReleasesAfterTimeoutAndResetsOnNextWindow()
    {
        // 动态等待空等早退（参考插件 BatchIdleGiveUpSeconds=0.4s）：开窗后 0.4 秒没等到第 2 个同刀崩破就放刀，
        // 不会无限停手，也不会周期性「停一帧打一帧」。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var policy = new SamuraiPvpPolicy();
        var enemies = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
            EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
            EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
        };
        var actions = new[]
        {
            State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
            State(Yukikaze, YukikazeId),
        };
        var holdFrame = BuildFrame(
            enemies: enemies,
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions: actions,
            sampledAtMs: 1_000);
        Assert.Equal(
            ResolverOutcome.StopLane,
            policy.Gcd(holdFrame, new ResolverContext(1, default, settings), out _).Outcome);

        var stillHolding = BuildFrame(
            enemies: enemies,
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions: actions,
            sampledAtMs: 1_300);
        Assert.Equal(
            ResolverOutcome.StopLane,
            policy.Gcd(stillHolding, new ResolverContext(1, default, settings), out _).Outcome);

        var afterTimeout = BuildFrame(
            enemies: enemies,
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions: actions,
            sampledAtMs: 1_450);
        Assert.Equal(
            ResolverOutcome.Execute,
            policy.Gcd(afterTimeout, new ResolverContext(1, default, settings), out _).Outcome);
        Assert.False(policy.IsChitenHoldActive);
    }

    [Fact]
    public void ChitenHoldMissingPrerequisiteFallsBackToCombo()
    {
        var actions = new[] { State(Leaping, LeapingId), State(Yukikaze, YukikazeId) };

        // 无地天 buff：只有崩破时不蓄势。
        var noChitenFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: actions);
        var noChiten = new SamuraiPvpPolicy().Gcd(
            noChitenFrame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.Execute, noChiten.Outcome);
        Assert.Equal(Yukikaze.Key, noChiten.Intent.ActionKey);

        // 无崩破：地天中但没有人带我方崩破，也不蓄势。
        var noMarkFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [SelfStatus(ChitenStatusId)],
            actions: actions);
        var noMark = new SamuraiPvpPolicy().Gcd(
            noMarkFrame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.Execute, noMark.Outcome);
        Assert.Equal(Yukikaze.Key, noMark.Intent.ActionKey);
    }

    [Fact]
    public void ChitenHoldStillFiresSmiteFinisher()
    {
        // 蓄势停手期间 10 米内出现 ≤25% 生命的残血敌人：猛击必须能补刀，不能被蓄势链排除
        // （实机日志：9% 敌人 1.5 米内，猛击快照全就绪却 rule=none，正是被 HoldRules 挡掉）。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(7, 0, 0), hp: 5_000),
                EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
            ],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                State(Smite, SmiteId),
                State(RoleActionContainer, SmiteId),
            ]);
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var policy = new SamuraiPvpPolicy();

        // 地天 + 崩破 + 斩铁剑约 2 秒后转好：GCD 通道确实处于蓄势停手。
        var gcd = policy.Gcd(frame, new ResolverContext(1, default, settings), out var gcdRule);
        Assert.Equal(ResolverOutcome.StopLane, gcd.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleChitenHold, gcdRule);

        var result = policy.Ogcd(frame, new ResolverContext(1, default, settings), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSmite, ruleId);
        Assert.Equal(RoleActionContainer.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyB), result.Intent.Target);
    }

    [Fact]
    public void ChitenHoldRevokedAndGcdYieldsToEverySelfSaveSkill()
    {
        // 地天蓄势窗口可撤销：自保链任一技能（自愈/防御/净化/圣灵药/斩后自保链）要出手时，
        // 撤销蓄势并让出本帧 GCD，由 oGCD 通道先把自保技能交出去，而不是让蓄势停手或连击把保命压在后面。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var chitenAndMark = new StatusSnapshot[] { SelfStatus(ChitenStatusId), Mark(EnemyA) };

        AssertSelfSaveYields(
            BuildFrame(
                enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
                statuses: chitenAndMark,
                actions:
                [
                    State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                    State(Yukikaze, YukikazeId),
                    State(SelfHeal, SelfHealId),
                ],
                selfHp: 60_000),
            settings,
            SamuraiPvpOgcdRules.RuleSelfHeal,
            SelfHeal.Key);

        AssertSelfSaveYields(
            BuildFrame(
                enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
                statuses: chitenAndMark,
                actions:
                [
                    State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                    State(Yukikaze, YukikazeId),
                    State(Guard, GuardId),
                ],
                selfHp: 40_000),
            settings,
            SamuraiPvpOgcdRules.RuleGuard,
            Guard.Key);

        AssertSelfSaveYields(
            BuildFrame(
                enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
                statuses:
                [
                    SelfStatus(ChitenStatusId),
                    Mark(EnemyA),
                    new StatusSnapshot(PlayerId, StunStatusId, OtherPlayerId, 1_500, 1),
                ],
                actions:
                [
                    State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                    State(Yukikaze, YukikazeId),
                    State(Purify, PurifyId),
                ]),
            settings,
            SamuraiPvpOgcdRules.RulePurify,
            Purify.Key);

        AssertSelfSaveYields(
            BuildFrame(
                enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
                statuses: chitenAndMark,
                actions:
                [
                    State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                    State(Yukikaze, YukikazeId),
                    State(HiElixir, HiElixirId),
                ],
                selfHp: 30_000,
                selfMp: 1_000),
            settings,
            SamuraiPvpOgcdRules.RuleHiElixir,
            HiElixir.Key);

        AssertSelfSaveYields(
            BuildFrame(
                enemies:
                [
                    EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                    EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                ],
                statuses: chitenAndMark,
                actions:
                [
                    State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
                    State(Yukikaze, YukikazeId),
                    State(Guard, GuardId),
                ],
                sampledAtMs: 6_000,
                history: History((Leaping, 5_000))),
            settings,
            SamuraiPvpOgcdRules.RuleSelfSave,
            Guard.Key);
    }

    [Fact]
    public void GcdYieldsToSelfHealEvenWithoutChitenHold()
    {
        // 非蓄势状态下的普通连击同样要给自愈让路：自愈要出手时本帧不出 GCD。
        var policy = new SamuraiPvpPolicy();
        var lowHp = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions:
            [
                State(Yukikaze, YukikazeId),
                State(SelfHeal, SelfHealId),
            ],
            selfHp: 60_000,
            window: IdleWindow());
        var gcd = policy.Gcd(lowHp, new ResolverContext(1, default), out var gcdRule);
        Assert.Equal(ResolverOutcome.StopLane, gcd.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleSelfSaveYield, gcdRule);
        Assert.False(policy.IsChitenHoldActive);

        var ogcd = policy.Ogcd(lowHp, new ResolverContext(1, default), out var ogcdRule);
        Assert.Equal(ResolverOutcome.Execute, ogcd.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, ogcdRule);
        Assert.Equal(SelfHeal.Key, ogcd.Intent.ActionKey);

        // 血量 96%、无骤降：默认自愈阈值 90%，不满足条件，GCD 照常打连击。
        var healthy = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions:
            [
                State(Yukikaze, YukikazeId),
                State(SelfHeal, SelfHealId),
            ],
            selfHp: 96_000,
            window: IdleWindow());
        var normal = policy.Gcd(healthy, new ResolverContext(1, default), out var normalRule);
        Assert.Equal(ResolverOutcome.Execute, normal.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, normalRule);
        Assert.Equal(Yukikaze.Key, normal.Intent.ActionKey);
    }

    [Fact]
    public void GcdSkipsQueueSlackBeforeNativeQueueOpens()
    {
        // 宿主排队窗是 GCD 剩余 ≤500ms，原生队列要到剩余 ≤450ms 才接纳：451–500ms 段 IsUsable=false
        // 而宽松口径（已过冷却）仍报就绪，若继续产出 GCD 意图就会每帧被宿主 ActionUnavailable 拒绝。
        var policy = new SamuraiPvpPolicy();
        var slack = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Yukikaze, YukikazeId, isUsable: false, isOffCooldown: true)],
            window: QueueWindow(480));
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(slack, new ResolverContext(1, default), out _).Outcome);

        var open = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Yukikaze, YukikazeId, isUsable: true, isOffCooldown: true)],
            window: QueueWindow(440));
        var ready = policy.Gcd(open, new ResolverContext(1, default), out var rule);
        Assert.Equal(ResolverOutcome.Execute, ready.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, rule);
    }

    [Fact]
    public void StunnedPlayerYieldsToPurifyInsteadOfSubmittingBlockedGcd()
    {
        // 被眩晕（1343）时原生动作全部不可用（ready=False），但宽松判定仍因已过冷却报就绪；
        // GCD 通道不得再提交天道雪月花，而是让路给净化，由 oGCD 通道在空闲窗口解控。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses:
            [
                SelfStatus(TendoProcStatusId),
                new StatusSnapshot(PlayerId, StunStatusId, OtherPlayerId, 1_800, 1),
            ],
            actions:
            [
                State(MeikyoFinisher, MeikyoFinisherId, isUsable: false, isOffCooldown: true),
                State(Purify, PurifyId),
                State(Yukikaze, YukikazeId, isUsable: false, isOffCooldown: true),
            ],
            window: IdleWindow());
        var policy = new SamuraiPvpPolicy();
        var context = new ResolverContext(1, default);
        var gcd = policy.Gcd(frame, context, out var gcdRule);
        Assert.Equal(ResolverOutcome.StopLane, gcd.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleSelfSaveYield, gcdRule);

        var ogcd = policy.Ogcd(frame, context, out var ogcdRule);
        Assert.Equal(ResolverOutcome.Execute, ogcd.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RulePurify, ogcdRule);
        Assert.Equal(Purify.Key, ogcd.Intent.ActionKey);
        Assert.True(ogcd.Intent.AllowIdleOgcd);
    }

    [Fact]
    public void StunnedPlayerDoesNotSubmitLooseReadyGcdWithoutSelfSave()
    {
        // 没有可交的自保技能时，被控期间宁可不决策，也不能凭宽松判定反复提交被拒的技能。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses:
            [
                SelfStatus(TendoProcStatusId),
                new StatusSnapshot(PlayerId, StunStatusId, OtherPlayerId, 1_800, 1),
            ],
            actions:
            [
                State(MeikyoFinisher, MeikyoFinisherId, isUsable: false, isOffCooldown: true),
                State(Yukikaze, YukikazeId, isUsable: false, isOffCooldown: true),
            ],
            window: IdleWindow());
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void LeapingLbStopsWhenPausedByHotkeyOrSetting()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB)],
            actions: [State(Leaping, LeapingId)]);

        var policy = new SamuraiPvpPolicy();
        policy.ToggleLeapingLbPause();
        Assert.True(policy.IsLeapingLbPaused);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);

        policy.ToggleLeapingLbPause();
        var pausedSettings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingPause] = SettingValue.FromBool(true),
        };
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default, pausedSettings), out _).Outcome);
    }

    [Fact]
    public void LeapingLbSafetyStopPreventsRepeatWithinLockoutWindow()
    {
        var first = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            sampledAtMs: 1_000);
        var close = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            sampledAtMs: 2_000);
        var later = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            sampledAtMs: 3_000);

        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.Execute,
            policy.Ogcd(first, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(close, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(
            ResolverOutcome.Execute,
            policy.Ogcd(later, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void EnemyPlayerTargetIsAdmittedByHostOnlyWhenCatalogDeclaresFriendly()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
            ],
            currentTargetId: EnemyA);
        var focusedTarget = AEAssist4.Framework.MemApi.ResolvedActionTarget.ForObjectId(EnemyB);

        Assert.Equal(ActionTargetCompatibility.Friendly, Leaping.TargetCompatibility);
        Assert.Equal(TargetAdmission.Admitted, HostileTargetAdmission.Check(State(Leaping, LeapingId), frame, focusedTarget));

        // 帧契约里敌方玩家归为 Friendly 且 IsHostile=false：若误声明 Hostile，宿主会以 NotHostile 拒绝非当前选中的敌人。
        var hostileDeclared = State(Leaping with { TargetCompatibility = ActionTargetCompatibility.Hostile }, LeapingId);
        Assert.Equal(TargetAdmission.NotHostile, HostileTargetAdmission.Check(hostileDeclared, frame, focusedTarget));
    }

    [Fact]
    public void LeapingLbFiresOnNonCurrentMarkedEnemyWhenCurrentTargetDoesNotAnswerReadiness()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(12, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
            ],
            statuses: [Mark(EnemyB)],
            actions: [State(Leaping, LeapingId, isUsable: false, isOffCooldown: true, isResourceSufficient: true)],
            currentTargetId: EnemyA);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(ActionTarget.ForObjectId(EnemyB), result.Intent.Target);
    }

    [Fact]
    public void LeapingLbRequiresMarkRemainingForLandingTime()
    {
        var policy = new SamuraiPvpPolicy();

        // 崩破只剩 1 秒：不够斩铁剑飞到并落地（约 1.9s 门槛），不斩。
        var shortMark = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 1_000, 1)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(shortMark, new ResolverContext(1, default), out _).Outcome);

        // 崩破剩余 3.5 秒（龄 0.5 秒）：足够落地且已过 0.4 秒最小龄，正常斩。
        // 放在 10 米（命中距离 9 米 ≥ MinCastDistance=8）：贴身缓冲只拦 <8 米的新鲜崩破，这里不触发。
        var longMark = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 3_500, 1)],
            actions: [State(Leaping, LeapingId)]);
        var result = policy.Ogcd(longMark, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
    }

    [Fact]
    public void LeapingLbSkipsFreshMarkUnderMinAge()
    {
        // 崩破挂上才 0.2 秒（剩余 3.8 秒 > 3.6 秒）：服务端可能还没认，先不交刀。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 3_800, 1)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void LeapingLbCountsFinisherPotentialKillOnShieldedTarget()
    {
        // 厚盾目标：斩铁剑只打掉 6000（剩 4000 血），猛击就绪时判为可补刀人头；
        // 猛击不可用时不计人头，不交刀。
        var withoutSmite = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 10_000, shieldPercent: 90)],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)]);
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(withoutSmite, new ResolverContext(1, default), out _).Outcome);

        var withSmite = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 10_000, shieldPercent: 90)],
            statuses: [Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId),
                State(Smite, SmiteId),
            ]);
        var result = policy.Ogcd(withSmite, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(Leaping.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void LeapingLbSkipsTargetWhoseMitigationPreventsKill()
    {
        // 满血 + 勇气（减伤 25%）：斩铁剑预计伤害 45000 < 60000，不应释放。
        var reducedFullHp = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyA, BraveryStatusId)],
            actions: [State(Leaping, LeapingId)]);
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(reducedFullHp, new ResolverContext(1, default), out _).Outcome);

        // 同一减伤下目标只有 66% 体力：45000 >= 40000，可以斩杀。
        var reducedLowHp = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 40_000)],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyA, BraveryStatusId)],
            actions: [State(Leaping, LeapingId)]);
        var result = policy.Ogcd(reducedLowHp, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Theory]
    [InlineData(WardStatusId)]
    [InlineData(ImmuneStatusId)]
    [InlineData(TransferStatusId)]
    public void LeapingLbNeverTargetsBlockedEnemies(uint blockingStatusId)
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 6_000)],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyA, blockingStatusId)],
            actions: [State(Leaping, LeapingId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
    }

    [Fact]
    public void LeapingLbSplashKillCountExcludesMitigatedOrBlockedEnemies()
    {
        var policy = new SamuraiPvpPolicy();
        var twoKillsRequired = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(2),
        };

        // 副目标带免死：不计入可杀数，2 杀阈值不满足。
        var wardedSplash = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB), EnemyStatus(EnemyB, WardStatusId)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(wardedSplash, new ResolverContext(1, default, twoKillsRequired), out _).Outcome);

        // 副目标满血且带减伤：估算打不死，同样不计入。
        var mitigatedSplash = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB), EnemyStatus(EnemyB, OverallMitigationStatusId)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(mitigatedSplash, new ResolverContext(1, default, twoKillsRequired), out _).Outcome);

        // 副目标只有 50% 体力且带减伤：估算伤害 49200 >= 30000，计入后达到 2 杀阈值。
        var killableSplash = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0), hp: 30_000),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB), EnemyStatus(EnemyB, OverallMitigationStatusId)],
            actions: [State(Leaping, LeapingId)]);
        var result = policy.Ogcd(killableSplash, new ResolverContext(1, default, twoKillsRequired), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
    }

    [Fact]
    public void LeapingLbIgnoresGuardStanceStatuses()
    {
        // 防御姿态（3054 / 4792）不参与斩铁剑减伤判定。
        Assert.Equal(MitigationKind.None, SamuraiPvpMitigation.KindOf(GuardStatusId));
        Assert.Equal(MitigationKind.None, SamuraiPvpMitigation.KindOf(4792));

        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyA, GuardStatusId)],
            actions: [State(Leaping, LeapingId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
    }

    [Fact]
    public void LeapingLbUsesShieldPercentWhenEstimatingKills()
    {
        var policy = new SamuraiPvpPolicy();

        // 40% 护盾：满血目标预计只受 36000 伤害，不应释放。
        var shielded = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), shieldPercent: 40)],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(shielded, new ResolverContext(1, default), out _).Outcome);

        // 10% 护盾 + 目标 83% 体力：预计伤害 54000 >= 50000，可以斩杀。
        var shieldedLowHp = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 50_000, shieldPercent: 10)],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)]);
        var result = policy.Ogcd(shieldedLowHp, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, ruleId);
    }

    [Fact]
    public void MitigationClassificationCoversKeyPvpStatuses()
    {
        Assert.Equal(MitigationKind.Reduce, SamuraiPvpMitigation.KindOf(OverallMitigationStatusId));
        Assert.Equal(MitigationKind.Reduce, SamuraiPvpMitigation.KindOf(BraveryStatusId));
        Assert.Equal(MitigationKind.Reduce, SamuraiPvpMitigation.KindOf(3224));
        Assert.Equal(MitigationKind.Absorb, SamuraiPvpMitigation.KindOf(3026));
        Assert.Equal(MitigationKind.Ward, SamuraiPvpMitigation.KindOf(WardStatusId));
        Assert.Equal(MitigationKind.Immune, SamuraiPvpMitigation.KindOf(ImmuneStatusId));
        Assert.Equal(MitigationKind.Transfer, SamuraiPvpMitigation.KindOf(TransferStatusId));

        var bravery = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [EnemyStatus(EnemyA, BraveryStatusId)]);
        var scan = SamuraiPvpMitigation.Scan(bravery, bravery.Entities.Span[0]);
        Assert.Equal(1, scan.Count);
        Assert.False(scan.Blocked);
        Assert.Equal(SamuraiPvpMitigation.BraveryCut, scan.Cut, 3);
    }

    [Fact]
    public void SmiteSkipsBlockedTargetAndUsesRoleActionContainer()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0), hp: 6_000),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0), hp: 12_000),
            ],
            statuses: [EnemyStatus(EnemyA, WardStatusId)],
            actions:
            [
                State(Smite, SmiteId),
                State(RoleActionContainer, SmiteId),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSmite, ruleId);
        Assert.Equal(RoleActionContainer.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyB), result.Intent.Target);
    }

    [Fact]
    public void SmiteSkipsWhenSmiteSnapshotIsNotReady()
    {
        // 容器经 replace 解析为 43248，但猛击快照显示未就绪（冷却/资源）时不提交，避免宿主校验被拒刷屏。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            statuses: [SelfStatusPermanent(RoleSmiteSelectedStatusId)],
            actions:
            [
                State(Smite, SmiteId, isUsable: false, isOffCooldown: false),
                State(RoleActionContainer, SmiteId, isUsable: false, isOffCooldown: false),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
    }

    [Fact]
    public void SmiteFallsBackToDirectEntryWhenContainerResolvesToOtherRoleAction()
    {
        // 容器解析出的不是猛击（例如职能实际选中了敏捷）：不能拿容器当猛击提交，退回直按猛击条目。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            actions:
            [
                State(Smite, SmiteId),
                State(RoleActionContainer, SprintId),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSmite, ruleId);
        Assert.Equal(Smite.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void SmiteSkipsWhenSelectedRoleIsNotSmite()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            statuses: [SelfStatusPermanent(RoleBloodbathSelectedStatusId)],
            actions:
            [
                State(Smite, SmiteId),
                State(RoleActionContainer, RoleActionContainerId),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
    }

    [Fact]
    public void SmiteFallsBackToDirectActionWhenContainerUnavailable()
    {
        // 不使用容器的场合（例如水晶冲突）容器快照缺失时，应直接按 43248。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            actions: [State(Smite, SmiteId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSmite, ruleId);
        Assert.Equal(Smite.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void StunFollowsUpWithOgiNamikiriDuringStunWindow()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, StunStatusId, PlayerId, 1_500, 1)],
            actions: [State(OgiNamikiri, OgiNamikiriId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleStunOgi, ruleId);
        Assert.Equal(OgiNamikiri.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), result.Intent.Target);
    }

    [Fact]
    public void AutoPurifyUsesPurifyOnCleansableDebuff()
    {
        var frame = BuildFrame(
            enemies: [],
            statuses: [new StatusSnapshot(PlayerId, StunStatusId, OtherPlayerId, 1_500, 1)],
            actions: [State(Purify, PurifyId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RulePurify, ruleId);
        Assert.Equal(Purify.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);
    }

    [Fact]
    public void AutoPurifyFallsBackToMeikyoWhenPurifyOnCooldown()
    {
        var policy = new SamuraiPvpPolicy();

        // 净化冷却中（不可用）且带有可净化异常：改用明镜止水获得免疫。
        var frame = BuildFrame(
            enemies: [],
            statuses: [new StatusSnapshot(PlayerId, BindStatusId, OtherPlayerId, 1_500, 1)],
            actions:
            [
                State(Purify, PurifyId, isUsable: false, isOffCooldown: false),
                State(Meikyo, MeikyoId),
            ]);
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RulePurifyMeikyo, ruleId);
        Assert.Equal(Meikyo.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);

        // 净化可用时仍优先净化，不用明镜止水。
        var purifyReady = BuildFrame(
            enemies: [],
            statuses: [new StatusSnapshot(PlayerId, BindStatusId, OtherPlayerId, 1_500, 1)],
            actions:
            [
                State(Purify, PurifyId),
                State(Meikyo, MeikyoId),
            ]);
        var purifyResult = policy.Ogcd(purifyReady, new ResolverContext(1, default), out var purifyRule);
        Assert.Equal(ResolverOutcome.Execute, purifyResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RulePurify, purifyRule);
        Assert.Equal(Purify.Key, purifyResult.Intent.ActionKey);

        // 明镜止水已变为天道雪月花（预备中）或冷却中：不再作为备用触发。
        var meikyoReplaced = BuildFrame(
            enemies: [],
            statuses:
            [
                new StatusSnapshot(PlayerId, BindStatusId, OtherPlayerId, 1_500, 1),
                SelfStatus(TendoProcStatusId),
            ],
            actions:
            [
                State(Purify, PurifyId, isUsable: false, isOffCooldown: false),
                State(Meikyo, MeikyoFinisherId),
            ]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(meikyoReplaced, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void OgcdMeikyoOutputModeRequiresFewEnemiesStationaryAndFinisherRange()
    {
        // 明镜止水主要作为净化的平替；只有周围人不多（<3）时才作为输出手段，
        // 且必须保证开出来就能接出天道雪月花（41454）：目标在终结射程 8 米内且玩家已停稳。
        var ready = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(Meikyo, MeikyoId)]);
        var result = new SamuraiPvpPolicy().Ogcd(ready, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleMeikyo, ruleId);
        Assert.Equal(Meikyo.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);

        // 移动中不主动开输出明镜（实测移动中开的明镜一次都读不出 41454，白耗一套连招）。
        var moving = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(Meikyo, MeikyoId)],
            isMoving: true);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(moving, new ResolverContext(1, default), out _).Outcome);

        // 目标在终结射程（8 米）外：开了也接不出天道雪月花，不主动开。
        var far = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(12, 0, 0))],
            actions: [State(Meikyo, MeikyoId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(far, new ResolverContext(1, default), out _).Outcome);

        // 已处于天道雪月花预备（3203）时不再重复开明镜止水。
        var tendo = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(Meikyo, MeikyoId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(tendo, new ResolverContext(1, default), out _).Outcome);

        // 目标超出 20 米（无法选主目标）时不空开。
        var outOfRange = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(30, 0, 0))],
            actions: [State(Meikyo, MeikyoId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(outOfRange, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoGuardAndSelfHealRespondToHealthThresholds()
    {
        var policy = new SamuraiPvpPolicy();

        var guardFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Guard, GuardId)],
            selfHp: 40_000);
        var guardResult = policy.Ogcd(guardFrame, new ResolverContext(1, default), out var guardRule);
        Assert.Equal(ResolverOutcome.Execute, guardResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleGuard, guardRule);
        Assert.Equal(Guard.Key, guardResult.Intent.ActionKey);

        var healFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            selfHp: 50_000);
        var healResult = policy.Ogcd(healFrame, new ResolverContext(1, default), out var healRule);
        Assert.Equal(ResolverOutcome.Execute, healResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, healRule);
        Assert.Equal(SelfHeal.Key, healResult.Intent.ActionKey);
    }

    [Fact]
    public void SelfHealTakesPriorityOverGuardWhenBothReady()
    {
        // 自愈瞬发且复唱短，低血量并且周围≥2 人时也必须先自愈，不能永远被 4 秒防御抢走。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            actions:
            [
                State(SelfHeal, SelfHealId),
                State(Guard, GuardId),
            ],
            selfHp: 40_000);
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, ruleId);
        Assert.Equal(SelfHeal.Key, result.Intent.ActionKey);

        // 自愈不可用时才轮到防御。
        var guardOnlyFrame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            actions: [State(Guard, GuardId)],
            selfHp: 40_000);
        var guardResult = policy.Ogcd(guardOnlyFrame, new ResolverContext(1, default), out var guardRule);
        Assert.Equal(ResolverOutcome.Execute, guardResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleGuard, guardRule);
        Assert.Equal(Guard.Key, guardResult.Intent.ActionKey);
    }

    [Fact]
    public void GuardRaisesThresholdWhenSelfHealIsUnavailable()
    {
        // 上一局死亡时整场没有任何保命动作：自愈在 CD 且生命 65%（原阈值 45/60 都够不到）时也必须开防御。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Guard, GuardId)],
            selfHp: 65_000);
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleGuard, ruleId);
        Assert.Equal(Guard.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GuardRespondsToSuddenHpDropAboveThreshold()
    {
        // 满血被爆发打掉 22%：即使还没到 70% 阈值，骤降也立刻触发防御。
        var policy = new SamuraiPvpPolicy();
        var calm = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Guard, GuardId)],
            sampledAtMs: 1_000,
            selfHp: 96_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(calm, new ResolverContext(1, default), out _).Outcome);

        var burst = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Guard, GuardId)],
            sampledAtMs: 1_300,
            selfHp: 74_000);
        var burstResult = policy.Ogcd(burst, new ResolverContext(1, default), out var burstRule);
        Assert.Equal(ResolverOutcome.Execute, burstResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleGuard, burstRule);
        Assert.Equal(Guard.Key, burstResult.Intent.ActionKey);

        // 没有继续掉血后（血线稳定在 74%）不再仅凭血量触发防御。
        var stable = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Guard, GuardId)],
            sampledAtMs: 1_600,
            selfHp: 74_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(stable, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void SelfHealTriggersAtSeventyPercent()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            selfHp: 68_000);
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, ruleId);
        Assert.Equal(SelfHeal.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void SelfHealTriggersOnBurstEvenAcrossLongEvaluationGap()
    {
        // 生命 80% 高于骤降辅助线 85%，但 2.4 秒内掉 16%（模拟读条期间两帧求值间隔）：
        // 骤降口径必须触发自愈，覆盖"读条期间采样断档导致 drop 永远记 0"的漏判。
        var policy = new SamuraiPvpPolicy();
        // 显式把常规阈值压到 60%，单独验证骤降触发线不被阈值上调掩盖。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.SelfHealHpThreshold] = SettingValue.FromInt64(60),
        };
        var calm = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            sampledAtMs: 1_000,
            selfHp: 96_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(calm, new ResolverContext(1, default, settings), out _).Outcome);

        var burst = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            sampledAtMs: 3_400,
            selfHp: 80_000);
        var burstResult = policy.Ogcd(burst, new ResolverContext(1, default, settings), out var burstRule);
        Assert.Equal(ResolverOutcome.Execute, burstResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, burstRule);
        Assert.Equal(SelfHeal.Key, burstResult.Intent.ActionKey);

        // 从满血只掉 4%（未达骤降线且高于常规阈值）：不触发自愈。
        var slowPolicy = new SamuraiPvpPolicy();
        var start = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            sampledAtMs: 1_000,
            selfHp: 100_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            slowPolicy.Ogcd(start, new ResolverContext(1, default), out _).Outcome);
        var slowDrop = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            sampledAtMs: 3_400,
            selfHp: 96_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            slowPolicy.Ogcd(slowDrop, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void SelfSaveChainGuardsAfterLeapingInCrowd()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            actions: [State(Guard, GuardId)],
            sampledAtMs: 6_000,
            history: History((Leaping, 5_000)));
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfSave, ruleId);
        Assert.Equal(Guard.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void SelfSaveChainStopsWhenOutOfDanger()
    {
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(20, 0, 0))],
            actions: [State(Guard, GuardId)],
            sampledAtMs: 6_000,
            history: History((Leaping, 5_000)));
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void SelfSaveChainPurifiesAfterGuardEnds()
    {
        // 防御已结束、仍在危险里：主动交净化续免控（不等身上出现异常状态）。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Purify, PurifyId)],
            sampledAtMs: 10_000,
            history: History((Leaping, 5_000), (Guard, 6_000)));
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfSave, ruleId);
        Assert.Equal(Purify.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void SelfSaveChainFallsBackToMeikyoWhenPurifyUnavailable()
    {
        // 防御已结束、仍在危险里但净化不可用（冷却/没蓝）：不断链，改用明镜止水接 3 秒免控。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions:
            [
                State(Purify, PurifyId, isUsable: false, isOffCooldown: true, isResourceSufficient: false),
                State(Meikyo, MeikyoId),
            ],
            sampledAtMs: 10_000,
            history: History((Leaping, 5_000), (Guard, 6_000)));
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfSave, ruleId);
        Assert.Equal(Meikyo.Key, result.Intent.ActionKey);

        // 净化与明镜都不可用时保持 NoDecision（不空转）。
        var bothUnavailable = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions:
            [
                State(Purify, PurifyId, isUsable: false, isOffCooldown: false),
                State(Meikyo, MeikyoId, isUsable: false, isOffCooldown: false),
            ],
            sampledAtMs: 10_000,
            history: History((Leaping, 5_000), (Guard, 6_000)));
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(bothUnavailable, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void SelfSaveChainSwitchesToMeikyoNearPurifyExpiry()
    {
        // 净化免控 3 秒快结束（已过 2.5 秒）且仍在危险里：切明镜止水续免控。
        var policy = new SamuraiPvpPolicy();
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(Meikyo, MeikyoId)],
            sampledAtMs: 12_000,
            history: History((Leaping, 5_000), (Guard, 6_000), (Purify, 9_500)));
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfSave, ruleId);
        Assert.Equal(Meikyo.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void AutoHiElixirHealsOutOfMpFirstWithEnemiesNearby()
    {
        var policy = new SamuraiPvpPolicy();

        // 周围没人：直接圣灵药回满，不浪费蓝。
        var safeFrame = BuildFrame(
            enemies: [],
            actions: [State(HiElixir, HiElixirId)],
            selfHp: 30_000);
        var safeResult = policy.Ogcd(safeFrame, new ResolverContext(1, default), out var safeRule);
        Assert.Equal(ResolverOutcome.Execute, safeResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleHiElixir, safeRule);
        Assert.Equal(HiElixir.Key, safeResult.Intent.ActionKey);

        // 周围有人且还有蓝（≥2000 MP）：继续自愈，不交圣灵药。
        var healFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions:
            [
                State(SelfHeal, SelfHealId),
                State(HiElixir, HiElixirId),
            ],
            selfHp: 30_000,
            selfMp: 4_000);
        var healResult = policy.Ogcd(healFrame, new ResolverContext(1, default), out var healRule);
        Assert.Equal(ResolverOutcome.Execute, healResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, healRule);
        Assert.Equal(SelfHeal.Key, healResult.Intent.ActionKey);

        // 周围有人且已经把蓝奶空（<2000 MP）：自愈不可用，改交圣灵药。
        var oomFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions:
            [
                State(SelfHeal, SelfHealId, isUsable: false, isOffCooldown: true, isResourceSufficient: false),
                State(HiElixir, HiElixirId),
            ],
            selfHp: 30_000,
            selfMp: 1_500);
        var oomResult = policy.Ogcd(oomFrame, new ResolverContext(1, default), out var oomRule);
        Assert.Equal(ResolverOutcome.Execute, oomResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleHiElixir, oomRule);
        Assert.Equal(HiElixir.Key, oomResult.Intent.ActionKey);

        // 周围有人、还有蓝但自愈在冷却：等待自愈而不是提前交圣灵药。
        var cooldownFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions:
            [
                State(SelfHeal, SelfHealId, isUsable: false, isOffCooldown: false, isResourceSufficient: true),
                State(HiElixir, HiElixirId),
            ],
            selfHp: 30_000,
            selfMp: 4_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(cooldownFrame, new ResolverContext(1, default), out _).Outcome);

        // 10 米外没有敌人：仍按安全窗口优先圣灵药。
        var farEnemyFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(15, 0, 0))],
            actions:
            [
                State(SelfHeal, SelfHealId),
                State(HiElixir, HiElixirId),
            ],
            selfHp: 30_000,
            selfMp: 4_000,
            sampledAtMs: 2_000);
        var farResult = policy.Ogcd(farEnemyFrame, new ResolverContext(1, default), out var farRule);
        Assert.Equal(ResolverOutcome.Execute, farResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleHiElixir, farRule);
        Assert.Equal(HiElixir.Key, farResult.Intent.ActionKey);
    }

    [Fact]
    public void HiElixirTriggersWhenOutOfMpAboveLowHpThreshold()
    {
        // 血条 + 蓝条结合：没蓝（<2000 MP，自愈/净化都用不了）时圣灵药阈值放宽到 70%，
        // 不用等血量掉到 35% 才读 4.5 秒圣灵药；蓝够时仍按原逻辑只在 ≤35% 交。
        var policy = new SamuraiPvpPolicy();

        var oomMidHp = BuildFrame(
            enemies: [],
            actions:
            [
                State(SelfHeal, SelfHealId, isUsable: false, isOffCooldown: true, isResourceSufficient: false),
                State(HiElixir, HiElixirId),
            ],
            selfHp: 60_000,
            selfMp: 1_500);
        var oomResult = policy.Ogcd(oomMidHp, new ResolverContext(1, default), out var oomRule);
        Assert.Equal(ResolverOutcome.Execute, oomResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleHiElixir, oomRule);
        Assert.Equal(HiElixir.Key, oomResult.Intent.ActionKey);

        var mpMidHp = BuildFrame(
            enemies: [],
            actions: [State(HiElixir, HiElixirId)],
            selfHp: 60_000,
            selfMp: 4_000,
            sampledAtMs: 2_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(mpMidHp, new ResolverContext(1, default), out _).Outcome);

        var oomHighHp = BuildFrame(
            enemies: [],
            actions: [State(HiElixir, HiElixirId)],
            selfHp: 85_000,
            selfMp: 1_500,
            sampledAtMs: 3_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(oomHighHp, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoHiElixirSkippedWhileMoving()
    {
        var policy = new SamuraiPvpPolicy();
        // 圣灵药是读条技：移动中低血也不提交，避免被 Movement 取消后每帧重试。
        var moving = BuildFrame(
            enemies: [],
            actions: [State(HiElixir, HiElixirId)],
            selfHp: 30_000,
            isMoving: true);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(moving, new ResolverContext(1, default), out _).Outcome);

        // 站定同一帧应正常读条。
        var still = BuildFrame(
            enemies: [],
            actions: [State(HiElixir, HiElixirId)],
            selfHp: 30_000);
        var result = policy.Ogcd(still, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleHiElixir, ruleId);
    }

    [Fact]
    public void ZanshinSkipsAoeWhenNearbySamuraiHasChiten()
    {
        var policy = new SamuraiPvpPolicy();
        var chitenNearby = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses:
            [
                SelfStatus(ZanshinReadyStatusId),
                EnemyStatus(EnemyB, ChitenStatusId),
            ],
            actions: [State(Zanshin, ZanshinId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(chitenNearby, new ResolverContext(1, default), out _).Outcome);

        var clear = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [SelfStatus(ZanshinReadyStatusId)],
            actions: [State(Zanshin, ZanshinId)]);
        var result = policy.Ogcd(clear, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleZanshin, ruleId);
        Assert.Equal(Zanshin.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void GuardStatusPausesGcdAndOgcdOutput()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            statuses: [SelfStatus(GuardStatusId)],
            actions: [State(Yukikaze, YukikazeId)]);

        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(frame, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoTargetSelectionRespectsPriorityModes()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(9, 0, 0), hp: 12_000),
                EnemyPlayer(EnemyC, new Vector3(15, 0, 0)),
            ],
            statuses: [Mark(EnemyC)],
            currentTargetId: EnemyA);

        // 智能：9 米处 20% 体力目标可被猛击收掉，评分最高。
        Assert.Equal(EnemyB, SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPrioritySmart)!.Value.ObjectId);
        // 最近：3 米敌人。
        Assert.Equal(EnemyA, SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPriorityNearest)!.Value.ObjectId);
        // 生命最低：20% 体力的敌人。
        Assert.Equal(EnemyB, SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPriorityLowestHp)!.Value.ObjectId);
        // 优先崩破：仅 EnemyC 带有我方崩破。
        Assert.Equal(EnemyC, SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPriorityMarked)!.Value.ObjectId);
    }

    [Fact]
    public void AutoTargetSelectionSticksToCurrentTargetWithinHysteresis()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(5, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ]);
        // 无粘滞：智能评分按距离选更近的 EnemyA。
        Assert.Equal(
            EnemyA,
            SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPrioritySmart)!.Value.ObjectId);
        // 带粘滞：保留 EnemyB，新目标只近 1 米（在 4 分迟滞以内）不切换。
        Assert.Equal(
            EnemyB,
            SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPrioritySmart, EnemyB)!.Value.ObjectId);
        // 明显更好的目标（可被猛击收掉的残血）仍会切换。
        var executeFrame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(5, 0, 0), hp: 12_000),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ]);
        Assert.Equal(
            EnemyA,
            SamuraiPvpTargeting.SelectAutoTarget(executeFrame, SamuraiPvpSettings.TargetPrioritySmart, EnemyB)!.Value.ObjectId);
        // 保留目标仍合法；不存在/超距目标不合法。
        Assert.True(SamuraiPvpTargeting.IsValidAutoTarget(frame, EnemyB, 20f));
        Assert.False(SamuraiPvpTargeting.IsValidAutoTarget(frame, 999, 20f));
    }

    [Fact]
    public void AutoTargetSelectionSkipsBlockedEnemies()
    {
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0), hp: 6_000),
                EnemyPlayer(EnemyB, new Vector3(8, 0, 0)),
            ],
            statuses: [EnemyStatus(EnemyA, WardStatusId)],
            currentTargetId: EnemyB);

        var selected = SamuraiPvpTargeting.SelectAutoTarget(frame, SamuraiPvpSettings.TargetPriorityLowestHp);
        Assert.NotNull(selected);
        Assert.Equal(EnemyB, selected!.Value.ObjectId);
    }

    [Fact]
    public void GcdTargetFollowsSelectedEnemyWhenReachable()
    {
        var policy = new SamuraiPvpPolicy();

        var inMelee = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
            ],
            actions: [State(Yukikaze, YukikazeId)],
            currentTargetId: EnemyB);
        var result = policy.Gcd(inMelee, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.Equal(ActionTarget.ForObjectId(EnemyB), result.Intent.Target);

        // 当前选中目标在 8 米（近战连击够不到），近战范围内有别的敌人时先打近战目标。
        var outOfMelee = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(8, 0, 0)),
            ],
            actions: [State(Yukikaze, YukikazeId)],
            currentTargetId: EnemyB);
        var fallback = policy.Gcd(outOfMelee, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.Execute, fallback.Outcome);
        Assert.Equal(ActionTarget.ForObjectId(EnemyA), fallback.Intent.Target);
    }

    [Fact]
    public void AutoSprintUsesSprint29057OutOfCombatWhileMoving()
    {
        var policy = new SamuraiPvpPolicy();

        // 脱战赶路：没有目标且正在移动，未进战也要自动使用 29057 冲刺。
        var roaming = BuildFrame(
            enemies: [],
            actions: [State(Dash, DashId)],
            isMoving: true,
            inCombat: false);
        var result = policy.Ogcd(roaming, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, ruleId);
        Assert.Equal(Dash.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);

        // 已处于冲刺状态：不重复触发（冲刺再次使用会解除加速）。
        var sprinting = BuildFrame(
            enemies: [],
            statuses: [SelfStatus(PvpSprintStatusId)],
            actions: [State(Dash, DashId)],
            isMoving: true,
            inCombat: false);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(sprinting, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoSprintUsesDashWhenRoleActionSelectedIsSmite()
    {
        // 职能选中猛击时容器 43259 只会发动猛击：自动冲刺必须直接按 29057 冲刺，不能按容器。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(12, 0, 0))],
            statuses: [SelfStatus(RoleSmiteSelectedStatusId)],
            actions:
            [
                State(Sprint, SprintId),
                State(RoleActionContainer, RoleActionContainerId),
                State(Dash, DashId),
            ],
            isMoving: true);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, ruleId);
        Assert.Equal(Dash.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void SmiteSkipsWhenRoleActionSelectedIsSwift()
    {
        // 职能选中敏捷时不能按容器补刀，否则会把敏捷当猛击放出去。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            statuses: [SelfStatus(RoleSprintSelectedStatusId)],
            actions: [State(Smite, SmiteId)]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, result.Outcome);
    }

    [Fact]
    public void PullLaneMaintainsSprintOutOfCombatWithIdleOgcdFlag()
    {
        var policy = new SamuraiPvpPolicy();

        // 宿主脱战只运行 Pull 队列：这里必须返回带 AllowIdleOgcd 的冲刺意图。
        var roaming = BuildFrame(
            enemies: [],
            actions: [State(Dash, DashId)],
            inCombat: false);
        var result = policy.Pull(roaming, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, ruleId);
        Assert.Equal(Dash.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);
        Assert.True(result.Intent.AllowIdleOgcd);

        // 已有冲刺状态：不重复按。
        var sprinting = BuildFrame(
            enemies: [],
            statuses: [SelfStatus(PvpSprintStatusId)],
            actions: [State(Dash, DashId)],
            inCombat: false);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Pull(sprinting, new ResolverContext(1, default), out _).Outcome);

        // 进战后 Pull 队列不产出动作，交由常规 Ogcd 队列。
        var fighting = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            actions: [State(Dash, DashId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Pull(fighting, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoSprintRenewsWheneverSprintStatusDrops()
    {
        var policy = new SamuraiPvpPolicy();

        // 脱战站着不动、没有冲刺状态也要补放（冲刺状态永久，只有发动其它技能才会掉）。
        var standing = BuildFrame(
            enemies: [],
            actions: [State(Dash, DashId)],
            inCombat: false);
        var standingResult = policy.Ogcd(standing, new ResolverContext(1, default), out var standingRule);
        Assert.Equal(ResolverOutcome.Execute, standingResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, standingRule);
        Assert.Equal(Dash.Key, standingResult.Intent.ActionKey);

        // 战斗中近战刚打完技能导致 1342 被移除：立刻续上 29057，不需要满足追击/移动条件。
        var inCombatDropped = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            statuses: [SelfStatus(EchoStatusId)],
            actions: [State(Dash, DashId)],
            sampledAtMs: 2_000);
        var droppedResult = policy.Ogcd(inCombatDropped, new ResolverContext(1, default), out var droppedRule);
        Assert.Equal(ResolverOutcome.Execute, droppedResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, droppedRule);
        Assert.Equal(Dash.Key, droppedResult.Intent.ActionKey);

        // 敏捷状态 4477 不再阻塞冲刺续放（两者分开）。
        var swiftButNoSprint = BuildFrame(
            enemies: [],
            statuses: [SelfStatus(SwiftStatusId)],
            actions: [State(Dash, DashId)],
            inCombat: false,
            sampledAtMs: 3_000);
        var swiftResult = policy.Ogcd(swiftButNoSprint, new ResolverContext(1, default), out var swiftRule);
        Assert.Equal(ResolverOutcome.Execute, swiftResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSprint, swiftRule);
        Assert.Equal(Dash.Key, swiftResult.Intent.ActionKey);

        // 已有冲刺状态 1342 时不重复按（再次使用会把冲刺取消）。
        var hasSprint = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0))],
            statuses: [SelfStatus(EchoStatusId), SelfStatus(PvpSprintStatusId)],
            actions: [State(Dash, DashId)],
            sampledAtMs: 4_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(hasSprint, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void AutoSwiftUsesRoleContainerIndependentlyFromSprint()
    {
        // 冲刺状态 1342 正在生效、职能选中敏捷时，残血的敏捷仍应独立触发（不被冲刺状态阻塞）。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0))],
            statuses: [SelfStatus(PvpSprintStatusId), SelfStatus(RoleSprintSelectedStatusId)],
            actions:
            [
                State(Dash, DashId),
                State(RoleActionContainer, RoleActionContainerId),
                State(Sprint, SprintId),
            ],
            selfHp: 50_000);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSwift, ruleId);
        Assert.Equal(RoleActionContainer.Key, result.Intent.ActionKey);
        Assert.Equal(ActionTarget.Self, result.Intent.Target);

        // 独立开关：关闭自动敏捷后不再触发。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoSwift] = SettingValue.FromBool(false),
        };
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default, settings), out _).Outcome);
    }

    [Fact]
    public void AutoSwiftSkipsWhenRoleSelectedIsSmite()
    {
        // 职能选中猛击时容器 43259 只会发动猛击：自动敏捷不能按容器，否则会把猛击当敏捷放出去。
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0))],
            statuses: [SelfStatus(PvpSprintStatusId), SelfStatus(RoleSmiteSelectedStatusId)],
            actions:
            [
                State(RoleActionContainer, RoleActionContainerId),
                State(Sprint, SprintId),
            ],
            selfHp: 50_000);

        var policy = new SamuraiPvpPolicy();
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void TargetUnderChitenIsSkippedAndStopsAttacks()
    {
        var policy = new SamuraiPvpPolicy();

        // 自动选敌：3 米残血但处于地天的武士被跳过，改选 6 米普通敌人。
        var autoFrame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0), hp: 6_000),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            ],
            statuses: [EnemyStatus(EnemyA, ChitenStatusId)],
            currentTargetId: EnemyA);
        Assert.Equal(
            EnemyB,
            SamuraiPvpTargeting.SelectAutoTarget(autoFrame, SamuraiPvpSettings.TargetPrioritySmart)!.Value.ObjectId);
        Assert.Equal(
            EnemyB,
            SamuraiPvpTargeting.SelectAutoTarget(autoFrame, SamuraiPvpSettings.TargetPriorityNearest)!.Value.ObjectId);
        Assert.Equal(
            EnemyB,
            SamuraiPvpTargeting.SelectAutoTarget(autoFrame, SamuraiPvpSettings.TargetPriorityLowestHp)!.Value.ObjectId);

        // GCD：当前目标是地天武士时换打近战范围内另一个非地天敌人。
        var gcdFrame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
            ],
            statuses: [EnemyStatus(EnemyA, ChitenStatusId)],
            actions: [State(Yukikaze, YukikazeId)],
            currentTargetId: EnemyA);
        var gcdResult = policy.Gcd(gcdFrame, new ResolverContext(1, default), out var gcdRule);
        Assert.Equal(ResolverOutcome.Execute, gcdResult.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, gcdRule);
        Assert.Equal(ActionTarget.ForObjectId(EnemyB), gcdResult.Intent.Target);

        // 只有地天武士可选时自动停手：GCD、猛击、斩铁剑与刀背击打都不打。
        var onlyChiten = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(3, 0, 0), hp: 6_000)],
            statuses: [EnemyStatus(EnemyA, ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Yukikaze, YukikazeId),
                State(Smite, SmiteId),
                State(Leaping, LeapingId),
                State(Stun, StunId),
            ],
            currentTargetId: EnemyA);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(onlyChiten, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(onlyChiten, new ResolverContext(1, default), out _).Outcome);
        Assert.Null(SamuraiPvpTargeting.SelectLeapingTarget(onlyChiten));
        Assert.Null(SamuraiPvpTargeting.SelectSmiteTarget(onlyChiten));
    }

    [Fact]
    public void PermanentPvpStatusWithZeroRemainingIsDetected()
    {
        var policy = new SamuraiPvpPolicy();

        // 冲刺 1342 是永久状态，帧里剩余毫秒为 0：必须识别为已存在，不能再按 29057（再次使用会解除冲刺）。
        var sprinting = BuildFrame(
            enemies: [],
            statuses: [SelfStatusPermanent(PvpSprintStatusId)],
            actions: [State(Dash, DashId)],
            inCombat: false);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Pull(sprinting, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(sprinting, new ResolverContext(1, default), out _).Outcome);

        // 职能选中标记 4486/4487/4488 同样是永久状态：剩余 0 时也必须识别出选中的是敏捷，不能误按容器放猛击。
        var swiftSelected = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 6_000)],
            statuses: [SelfStatusPermanent(RoleSprintSelectedStatusId)],
            actions:
            [
                State(Smite, SmiteId),
                State(RoleActionContainer, RoleActionContainerId),
            ]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(swiftSelected, new ResolverContext(1, default), out _).Outcome);
        Assert.Equal(RoleSprintSelectedStatusId, SamuraiPvpTargeting.RoleSelectionStatus(swiftSelected));
    }

    [Fact]
    public void PackageExposesSinglePvpRotationWithoutTimelineDependency()
    {
        var package = new SamuraiPvpPackageEntry();
        Assert.Equal("AEAssist.ACR.SamuraiPvpAI", package.PackageId.Value);
        var info = Assert.Single(package.GetRotations());
        Assert.Equal("ai.sam.pvp", info.RotationId.Value);
        Assert.Equal("PvP", info.Kind);
        Assert.Contains(JobId.Samurai, info.SupportedJobs);

        package.Start(null!);
        var frozen = package.CreateRotation(info.RotationId).Freeze();
        // Pull（脱战维持冲刺）、Gcd、Ogcd 三条队列。
        Assert.Equal(3, frozen.Resolvers.Count);
        Assert.NotNull(frozen.Ui);
        Assert.NotEmpty(frozen.Ui.Changelog);
        // 地天蓄势停手改为默认策略，不再作为开关暴露；PvP 开关面板排除 PvE 框架开关（减伤/爆发/AoE）。
        Assert.DoesNotContain(frozen.Ui.Controls, c => c.Key == "pvp-chiten-leaping-hold");
        Assert.Equal(
            [
                FrameworkCombatToggleKeys.AutoMitigation,
                FrameworkCombatToggleKeys.Burst,
                FrameworkCombatToggleKeys.Aoe,
            ],
            frozen.Ui.ExcludedFrameworkToggleKeys);
        Assert.Contains(frozen.StandalonePanels, panel => panel is PriorityDebugPanelBase);
        Assert.Contains(SamuraiPvpCommands.CommandToggleLeapingLb, frozen.CommandHandlers.Keys);
    }

    [Fact]
    public void PvpCommonSkillsAndTargetSelectorControlsRouteToHostPages()
    {
        var package = new SamuraiPvpPackageEntry();
        var info = Assert.Single(package.GetRotations());
        package.Start(null!);
        var frozen = package.CreateRotation(info.RotationId).Freeze();

        // 五个共同技能开关（净化/防御/自愈/军用圣灵药/冲刺）改由宿主「共通技能」页 PvP 共同技能区呈现。
        var commonKeys = frozen.Ui!.Controls
            .Where(c => c.HostPageKey == HostPageKeys.PvpCommonSkills)
            .Select(c => c.Key)
            .Order()
            .ToArray();
        Assert.Equal(
            [
                "pvp-auto-guard", "pvp-auto-hi-elixir", "pvp-auto-purify", "pvp-auto-self-heal",
                "pvp-auto-sprint", "pvp-self-heal-hp-threshold",
            ],
            commonKeys);
        // 自动选敌与选敌优先级改由宿主「目标选择器」页 PvP 目标选择区呈现。
        Assert.Equal("pvp-auto-target", Assert.Single(frozen.Ui.Controls, c => c.HostPageKey == HostPageKeys.PvpTargetSelector).Key);
        Assert.Equal("pvp-target-priority", Assert.Single(frozen.Ui.Settings, s => s.HostPageKey == HostPageKeys.PvpTargetSelector).Key);
        // 浮层 controls 窗格仍引用五个共同技能开关，不引用宿主目标选择器与概览专属的整数阈值设置。
        var controlsPane = Assert.Single(frozen.Ui.Panes, p => p.Key == "controls");
        foreach (var key in commonKeys.Where(k => k != "pvp-self-heal-hp-threshold"))
            Assert.Contains(key, controlsPane.ItemKeys);
        Assert.DoesNotContain("pvp-auto-target", controlsPane.ItemKeys);
        Assert.DoesNotContain("pvp-target-priority", controlsPane.ItemKeys);
    }

    [Fact]
    public void SelfHealThresholdComesFromOverviewSetting()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            selfHp: 88_000);
        var policy = new SamuraiPvpPolicy();

        var defaultSettings = new Dictionary<string, SettingValue>(StringComparer.Ordinal);
        var heal = policy.Ogcd(frame, new ResolverContext(1, default, defaultSettings), out var rule);
        Assert.Equal(ResolverOutcome.Execute, heal.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, rule);

        var raised = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.SelfHealHpThreshold] = SettingValue.FromInt64(80),
        };
        var held = policy.Ogcd(frame, new ResolverContext(1, default, raised), out _);
        Assert.Equal(ResolverOutcome.NoDecision, held.Outcome);
    }

    [Fact]
    public void AutoSotenIsOffByDefaultAndWaitsForYukikazeCombo()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)]);
        var policy = new SamuraiPvpPolicy();

        var off = policy.Ogcd(frame, new ResolverContext(1, default), out _);
        Assert.Equal(ResolverOutcome.NoDecision, off.Outcome);

        var enabled = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoSoten] = SettingValue.FromBool(true),
        };
        var fromKasha = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            combo: new ComboSnapshot(GekkoId, 10_000));
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(fromKasha, new ResolverContext(1, default, enabled), out _).Outcome);

        var fromYukikaze = policy.Ogcd(frame, new ResolverContext(1, default, enabled), out var rule);
        Assert.Equal(ResolverOutcome.Execute, fromYukikaze.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSoten, rule);
    }

    [Fact]
    public void AutoSotenWaitsForMeikyoFinisherAndKaeshiWindow()
    {
        var enabled = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoSoten] = SettingValue.FromBool(true),
        };
        var context = new ResolverContext(1, default, enabled);
        var policy = new SamuraiPvpPolicy();

        // 明镜止水刚开（天道预备）：先让明镜止水直接接天道雪月花，不能插早天。
        var tendo = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            statuses: [SelfStatus(TendoProcStatusId)],
            actions: [State(Soten, SotenId)]);
        Assert.Equal(ResolverOutcome.NoDecision, policy.Ogcd(tendo, context, out _).Outcome);

        // 天道雪月花刚打完、回返窗口内：同样不能插早天，避免把回返推迟。
        var kaeshiWindow = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            sampledAtMs: 2_000,
            history: History((MeikyoFinisher, 1_000)));
        Assert.Equal(ResolverOutcome.NoDecision, new SamuraiPvpPolicy().Ogcd(kaeshiWindow, context, out _).Outcome);

        // 窗口结束（连击回雪风起手点）后恢复自动早天。
        var outsideWindow = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            sampledAtMs: 7_000,
            history: History((MeikyoFinisher, 1_000)));
        Assert.Equal(ResolverOutcome.Execute, policy.Ogcd(outsideWindow, context, out var rule).Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSoten, rule);
    }

    [Fact]
    public void AutoSotenResumesAfterKaeshiIsUsed()
    {
        // 回返打完后待回返窗口立即结束：早天不应因为"回返刚刚用过"再被压住最多 5 秒。
        var enabled = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoSoten] = SettingValue.FromBool(true),
        };
        var context = new ResolverContext(1, default, enabled);
        var policy = new SamuraiPvpPolicy();
        var afterKaeshi = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            sampledAtMs: 4_000,
            history: History((MeikyoFinisher, 1_000), (MeikyoKaeshi, 3_000)));

        var result = policy.Ogcd(afterKaeshi, context, out var rule);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSoten, rule);
    }

    [Fact]
    public void StunWaitsForCooldownRemainingEvenWhenOffCooldownFlagIsTrue()
    {
        // 实测日志里刀背击打在冷却残值 300ms 时仍带 usable=False/offcd=True：必须等冷却真正归零。
        var cooling = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(Stun, StunId, isUsable: false, isOffCooldown: true, cooldownRemainingMs: 300)]);
        var policy = new SamuraiPvpPolicy();
        Assert.Equal(ResolverOutcome.NoDecision, policy.Ogcd(cooling, new ResolverContext(1, default), out _).Outcome);

        var ready = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(Stun, StunId)]);
        var fire = policy.Ogcd(ready, new ResolverContext(1, default), out var rule);
        Assert.Equal(ResolverOutcome.Execute, fire.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleStun, rule);
    }

    [Fact]
    public void SmiteContainerWaitsForSmiteCooldown()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(8, 0, 0), hp: 12_000)],
            statuses: [SelfStatusPermanent(RoleSmiteSelectedStatusId)],
            actions:
            [
                State(Smite, SmiteId, isUsable: false, isOffCooldown: true, cooldownRemainingMs: 300),
                State(RoleActionContainer, SmiteId),
            ]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(frame, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void RepeatedOgcdFrameIsDebouncedAndRecapMergesDuplicateDecisions()
    {
        var enabled = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoSoten] = SettingValue.FromBool(true),
        };
        var context = new ResolverContext(1, default, enabled);
        var first = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            sampledAtMs: 1_000);
        var next = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(10, 0, 0))],
            actions: [State(Soten, SotenId)],
            sampledAtMs: 1_012);

        // 同一策略连续两帧返回同一 oGCD 动作：第二帧被去抖，复盘只记一次。
        var recap = new SamuraiPvpRecap();
        var policy = new SamuraiPvpPolicy(recap: recap);
        Assert.Equal(ResolverOutcome.Execute, policy.Ogcd(first, context, out _).Outcome);
        Assert.Equal(ResolverOutcome.NoDecision, policy.Ogcd(next, context, out _).Outcome);
        Assert.Equal(1, CountRows(recap.BuildMarkdown(), SamuraiPvpOgcdRules.RuleSoten));

        // 即便决策来自不同策略实例（宿主重载等），复盘自身也合并 500ms 内相同的连续动作。
        var merged = new SamuraiPvpRecap();
        Assert.Equal(ResolverOutcome.Execute, new SamuraiPvpPolicy(recap: merged).Ogcd(first, context, out _).Outcome);
        Assert.Equal(ResolverOutcome.Execute, new SamuraiPvpPolicy(recap: merged).Ogcd(next, context, out _).Outcome);
        Assert.Equal(1, CountRows(merged.BuildMarkdown(), SamuraiPvpOgcdRules.RuleSoten));
    }

    [Fact]
    public void OgiDoesNotYieldToStunWhenAutoStunIsOff()
    {
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId), State(Stun, StunId)]);
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.AutoStun] = SettingValue.FromBool(false),
        };
        var result = new SamuraiPvpPolicy().Gcd(frame, new ResolverContext(1, default, settings), out var rule);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleOgi, rule);
    }

    private static int CountRows(string markdown, string rule)
    {
        var needle = $"|{rule}|";
        var count = 0;
        var index = 0;
        while ((index = markdown.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    [Fact]
    public void RecapRecordsExecutedSelfSaveRule()
    {
        var recap = new SamuraiPvpRecap();
        var policy = new SamuraiPvpPolicy(recap: recap);
        var frame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(5, 0, 0))],
            actions: [State(SelfHeal, SelfHealId)],
            selfHp: 88_000);
        Assert.Equal(ResolverOutcome.Execute, policy.Ogcd(frame, new ResolverContext(1, default), out _).Outcome);

        var markdown = policy.BuildRecapMarkdown();
        Assert.Contains("Samurai PvP Recap", markdown);
        Assert.Contains(SamuraiPvpOgcdRules.RuleSelfHeal, markdown);
        Assert.Contains("88", markdown);
    }

    [Fact]
    public void ChitenActsAsRegularMitigationUnderPressure()
    {
        var policy = new SamuraiPvpPolicy();
        var enemies = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(5, 0, 0)),
        };
        var farLeaping = State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 8_000);

        // 地天是常规减伤/反击技能：斩铁剑还早，但两名敌人贴脸时也照开，不再强制等斩铁剑对轴。
        var pressured = BuildFrame(
            enemies: enemies,
            actions: [State(Chiten, ChitenId), farLeaping]);
        var pressuredResult = policy.Ogcd(pressured, new ResolverContext(1, default), out var pressuredRule);
        Assert.Equal(ResolverOutcome.Execute, pressuredResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleChiten, pressuredRule);
        Assert.Equal(Chiten.Key, pressuredResult.Intent.ActionKey);

        // 只有一名敌人且满血、斩铁剑还早：不空放地天。
        var singleFullHp = BuildFrame(
            enemies: [enemies[0]],
            actions: [State(Chiten, ChitenId), farLeaping],
            sampledAtMs: 2_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(singleFullHp, new ResolverContext(1, default), out _).Outcome);

        // 一名敌人但血量有压力（≤80%）：地天作为减伤开出来。
        var lowHp = BuildFrame(
            enemies: [enemies[0]],
            actions: [State(Chiten, ChitenId), farLeaping],
            selfHp: 70_000,
            sampledAtMs: 3_000);
        var lowHpResult = new SamuraiPvpPolicy().Ogcd(lowHp, new ResolverContext(1, default), out var lowHpRule);
        Assert.Equal(ResolverOutcome.Execute, lowHpResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleChiten, lowHpRule);
    }

    [Fact]
    public void BloodbathRoleOpensChitenImmediatelyInCrowd()
    {
        // 浴血模式周围 >3 人：不等斩铁剑冷却，直接开地天反击回血。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(3, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(5, 0, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, 0, 0)),
            ],
            statuses: [SelfStatusPermanent(RoleBloodbathSelectedStatusId)],
            actions:
            [
                State(Chiten, ChitenId),
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 12_000),
            ]);

        var policy = new SamuraiPvpPolicy();
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleChiten, ruleId);
    }

    [Fact]
    public void ChitenOpensOnSotenEngageAndGcdYieldsToIt()
    {
        // 早天入场：身上带 3201 回天且已贴到敌群（重心 4 米 ≤ 15 米），斩铁剑还早也立刻开地天，
        // 且 GCD 通道让位给 oGCD 通道先落地下天，不让回天三式/连击抢走 GCD 周期。
        var enemies = new[] { EnemyPlayer(EnemyA, new Vector3(4, 0, 0)) };
        var actions = new[]
        {
            State(Chiten, ChitenId),
            State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 12_000),
            State(Yukikaze, YukikazeId),
        };
        var engage = BuildFrame(
            enemies: enemies,
            statuses: [SelfStatus(EchoStatusId)],
            actions: actions,
            window: IdleWindow());
        var policy = new SamuraiPvpPolicy();

        var gcd = policy.Gcd(engage, new ResolverContext(1, default), out var gcdRule);
        Assert.Equal(ResolverOutcome.StopLane, gcd.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleChitenEngageYield, gcdRule);

        var ogcd = policy.Ogcd(engage, new ResolverContext(1, default), out var ogcdRule);
        Assert.Equal(ResolverOutcome.Execute, ogcd.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleChiten, ogcdRule);
        Assert.Equal(Chiten.Key, ogcd.Intent.ActionKey);

        // 没有回天也没有早天记录时，同样贴脸且斩铁剑还早：不开地天，GCD 正常打连击。
        var noEngage = BuildFrame(
            enemies: enemies,
            actions: actions,
            window: IdleWindow());
        var combo = new SamuraiPvpPolicy().Gcd(noEngage, new ResolverContext(1, default), out var comboRule);
        Assert.Equal(ResolverOutcome.Execute, combo.Outcome);
        Assert.Equal(Yukikaze.Key, combo.Intent.ActionKey);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, comboRule);
    }

    [Fact]
    public void ChitenOpeningWinsOverSelfSaveWhenNotCritical()
    {
        // 冲进敌阵（贴脸+≥2 人+斩铁剑还早）时地天必须先落地挂崩破/减伤，
        // 不能被每帧命中的自愈/净化一直压在后面（实测 nearby=8 可用却连续被抢）。
        var policy = new SamuraiPvpPolicy();
        var enemies = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(5, 0, 0)),
            EnemyPlayer(EnemyC, new Vector3(6, 0, 0)),
        };
        var frame = BuildFrame(
            enemies: enemies,
            actions:
            [
                State(Chiten, ChitenId),
                State(SelfHeal, SelfHealId),
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 12_000),
            ],
            selfHp: 85_000);
        var result = policy.Ogcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleChiten, ruleId);
        Assert.Equal(Chiten.Key, result.Intent.ActionKey);

        // 真正见底（≤50%）时仍让自保链先行，避免该自愈的瞬间先开地天。
        var critical = BuildFrame(
            enemies: enemies,
            actions:
            [
                State(Chiten, ChitenId),
                State(SelfHeal, SelfHealId),
                State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 12_000),
            ],
            selfHp: 40_000);
        var criticalResult = new SamuraiPvpPolicy().Ogcd(critical, new ResolverContext(1, default), out var criticalRule);
        Assert.Equal(ResolverOutcome.Execute, criticalResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleSelfHeal, criticalRule);
        Assert.Equal(SelfHeal.Key, criticalResult.Intent.ActionKey);
    }

    [Fact]
    public void ChitenHoldStopsGcdComboWhenLeapingIsReady()
    {
        // PvP 斩铁剑是极限技：就绪时 IsUsable=true 而冷却恒为 0，旧逻辑只认 (0,4000] 冷却残值导致蓄势永不触发。
        // 动态等待下需要周围 ≥5 人（除目标外再补 4 个未挂崩破的敌人）且只有单杀机会才停手等待。
        var frame = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
                EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
                EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
            ],
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions:
            [
                State(Leaping, LeapingId),
                State(Yukikaze, YukikazeId),
            ]);
        var policy = new SamuraiPvpPolicy();
        var result = policy.Gcd(frame, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.StopLane, result.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleChitenHold, ruleId);
        Assert.True(policy.IsChitenHoldActive);
    }

    [Fact]
    public void FinisherCastWaitsUntilPlayerIsStationary()
    {
        // 移动中不起手读条：41454 起手瞬间消耗天道 proc，被移动打断等于整套明镜连招作废。
        var statuses = new[] { SelfStatus(TendoProcStatusId) };
        var actions = new[]
        {
            State(MeikyoFinisher, MeikyoFinisherId),
            State(Yukikaze, YukikazeId),
        };
        var policy = new SamuraiPvpPolicy();

        var moving = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: statuses,
            actions: actions,
            sampledAtMs: 1_000,
            isMoving: true);
        var movingResult = policy.Gcd(moving, new ResolverContext(1, default), out _);
        Assert.NotEqual(MeikyoFinisher.Key, movingResult.Intent.ActionKey);

        // 刚停下不足 200ms：停手等停稳（StopLane），不让回天三式/连击的瞬发抢走这个 GCD。
        var justStopped = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: statuses,
            actions: actions,
            sampledAtMs: 1_100);
        var justStoppedResult = policy.Gcd(justStopped, new ResolverContext(1, default), out var justStoppedRule);
        Assert.Equal(ResolverOutcome.StopLane, justStoppedResult.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleKaeshi, justStoppedRule);

        // 停稳超过 200ms：立刻起手天道雪月花。
        var settled = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: statuses,
            actions: actions,
            sampledAtMs: 1_250);
        var settledResult = policy.Gcd(settled, new ResolverContext(1, default), out var settledRule);
        Assert.Equal(ResolverOutcome.Execute, settledResult.Outcome);
        Assert.Equal(MeikyoFinisher.Key, settledResult.Intent.ActionKey);
        Assert.Equal(SamuraiPvpGcdRules.RuleKaeshi, settledRule);
    }

    [Fact]
    public void MeikyoOpensInCrowdWhenPurifyIsUnavailable()
    {
        // 人多（≥3）时明镜留给净化做平替：净化可用就不主动开；
        // 净化在冷却/没蓝时它是唯一免控底牌，主动开出来顶控并接天道雪月花。
        var enemies = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(5, 0, 0)),
            EnemyPlayer(EnemyC, new Vector3(6, 0, 0)),
        };
        var purifyReady = BuildFrame(
            enemies: enemies,
            actions: [State(Purify, PurifyId), State(Meikyo, MeikyoId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(purifyReady, new ResolverContext(1, default), out _).Outcome);

        var purifyUnavailable = BuildFrame(
            enemies: enemies,
            actions:
            [
                State(Purify, PurifyId, isUsable: false, isOffCooldown: true, isResourceSufficient: false),
                State(Meikyo, MeikyoId),
            ],
            sampledAtMs: 2_000);
        var result = new SamuraiPvpPolicy().Ogcd(
            purifyUnavailable, new ResolverContext(1, default), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, result.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleMeikyo, ruleId);
        Assert.Equal(Meikyo.Key, result.Intent.ActionKey);
    }

    [Fact]
    public void SwiftRoleLeapingIgnoresSmiteFinisherWhileSmiteRoleUsesIt()
    {
        var policy = new SamuraiPvpPolicy();
        // 厚盾目标：斩铁剑只打掉 6000（剩 4000），只有猛击能补掉——数据上仅构成「猛击补刀人头」。
        CombatFrame FinisherFrame(uint roleStatus) => BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 10_000, shieldPercent: 90)],
            statuses: [Mark(EnemyA), SelfStatusPermanent(roleStatus)],
            actions:
            [
                State(Leaping, LeapingId),
                State(Smite, SmiteId),
                State(RoleActionContainer, SmiteId),
            ]);

        // 敏捷模式：没有能直接斩死的目标，不应为了猛击补刀而交斩铁剑（敏捷也按不出猛击，本帧无动作）。
        var swift = policy.Ogcd(FinisherFrame(RoleSprintSelectedStatusId), new ResolverContext(1, default), out var swiftRule);
        Assert.Equal(ResolverOutcome.NoDecision, swift.Outcome);
        Assert.Null(swiftRule);

        // 猛击模式：估算「斩铁剑 + 猛击补死」成立，直接交斩铁剑。
        var smite = new SamuraiPvpPolicy().Ogcd(
            FinisherFrame(RoleSmiteSelectedStatusId), new ResolverContext(1, default), out var smiteRule);
        Assert.Equal(ResolverOutcome.Execute, smite.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, smiteRule);
        Assert.Equal(Leaping.Key, smite.Intent.ActionKey);
    }

    [Fact]
    public void BloodbathRoleRaisesLeapingThresholdButCutsEmergencyWithFastHpDrop()
    {
        var policy = new SamuraiPvpPolicy();
        var role = SelfStatusPermanent(RoleBloodbathSelectedStatusId);

        // 单个可斩目标：浴血模式把阈值抬高到至少 2 杀，先不交刀。
        var single = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA), role],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(single, new ResolverContext(1, default), out _).Outcome);

        // 同一刀覆盖两个带崩破目标：达到抬高后的 2 杀阈值，交刀。
        var pair = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(5, 0, 0)),
            ],
            statuses: [Mark(EnemyA), Mark(EnemyB), role],
            actions: [State(Leaping, LeapingId)]);
        var pairResult = policy.Ogcd(pair, new ResolverContext(1, default), out var pairRule);
        Assert.Equal(ResolverOutcome.Execute, pairResult.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, pairRule);

        // 血线快速从 100% 掉到 40%：即使目标带减伤、这一刀本身斩不死，只要有带崩破的目标也立刻斩。
        var emergencyPolicy = new SamuraiPvpPolicy();
        CombatFrame EmergencyFrame(uint selfHp) => BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [Mark(EnemyA), EnemyStatus(EnemyA, BraveryStatusId), role],
            actions: [State(Leaping, LeapingId)],
            selfHp: selfHp,
            sampledAtMs: selfHp == 100_000 ? 1_000 : 2_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            emergencyPolicy.Ogcd(EmergencyFrame(100_000), new ResolverContext(1, default), out _).Outcome);
        var emergency = emergencyPolicy.Ogcd(EmergencyFrame(40_000), new ResolverContext(1, default), out var emergencyRule);
        Assert.Equal(ResolverOutcome.Execute, emergency.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, emergencyRule);
    }

    [Fact]
    public void OgiNamikiriYieldsToStunBeforeCastingWhenStunIsReadyInRange()
    {
        var policy = new SamuraiPvpPolicy();
        var ready = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(OgiNamikiri, OgiNamikiriId), State(Stun, StunId)]);

        // GCD 先于 oGCD 求值：刀背击打就绪且 5 米内时，奥义斩浪先让位，让本帧 oGCD 落下眩晕再读条。
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Gcd(ready, new ResolverContext(1, default), out _).Outcome);
        var stun = policy.Ogcd(ready, new ResolverContext(1, default), out var stunRule);
        Assert.Equal(ResolverOutcome.Execute, stun.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleStun, stunRule);
        Assert.Equal(Stun.Key, stun.Intent.ActionKey);

        // 目标已被我方眩晕：奥义斩浪走眩晕连携直接读出，不再等待。
        var stunned = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, StunStatusId, PlayerId, 1_500, 1)],
            actions: [State(OgiNamikiri, OgiNamikiriId), State(Stun, StunId)]);
        var ogi = policy.Gcd(stunned, new ResolverContext(1, default), out var ogiRule);
        Assert.Equal(ResolverOutcome.Execute, ogi.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleStunOgi, ogiRule);
        Assert.Equal(OgiNamikiri.Key, ogi.Intent.ActionKey);

        // 刀背击打在冷却：没有读条目标时正常读条奥义斩浪。
        var stunOnCooldown = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(6, 0, 0))],
            actions:
            [
                State(OgiNamikiri, OgiNamikiriId),
                State(Stun, StunId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 8_000),
            ]);
        var direct = new SamuraiPvpPolicy().Gcd(stunOnCooldown, new ResolverContext(1, default), out var directRule);
        Assert.Equal(ResolverOutcome.Execute, direct.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleOgi, directRule);
    }

    [Fact]
    public void LeapingLbCloseRangeBufferWaitsForFreshMarkExceptMultiKill()
    {
        // 贴身缓冲（参考插件 MinCastDistance=8 / CloseHoldSeconds=0.35）：<8 米且崩破刚挂上（龄 0.5 秒）
        // 先等他被后摇/位移拉开，不立刻交刀；龄过 0.4+0.35=0.75 秒后照斩。
        var fresh = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 3_500, 1)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            new SamuraiPvpPolicy().Ogcd(fresh, new ResolverContext(1, default), out _).Outcome);

        var matured = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            statuses: [new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 3_200, 1)],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.Execute,
            new SamuraiPvpPolicy().Ogcd(matured, new ResolverContext(1, default), out _).Outcome);

        // 贴脸双杀不缓冲：一刀能真秒 ≥2 时等的代价是两个人一起散开，直接斩。
        var doubleKill = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(5, 0, 0)),
            ],
            statuses:
            [
                new StatusSnapshot(EnemyA, MarkStatusId, PlayerId, 3_500, 1),
                new StatusSnapshot(EnemyB, MarkStatusId, PlayerId, 3_500, 1),
            ],
            actions: [State(Leaping, LeapingId)]);
        Assert.Equal(
            ResolverOutcome.Execute,
            new SamuraiPvpPolicy().Ogcd(doubleKill, new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void ChitenHoldReleasesWhenSecondMarkJoinsSplashOrWhenWaitingGoesIdle()
    {
        // 动态等待：开窗后出现能同刀覆盖（≤5 米溅射）的第 2 个崩破 → 双杀到手，立刻结束等待交刀。
        var settings = new Dictionary<string, SettingValue>(StringComparer.Ordinal)
        {
            [SamuraiPvpSettings.LeapingKillCount] = SettingValue.FromInt64(3),
        };
        var actions = new[]
        {
            State(Leaping, LeapingId, isUsable: false, isOffCooldown: false, cooldownRemainingMs: 2_000),
            State(Yukikaze, YukikazeId),
        };
        var crowd = new[]
        {
            EnemyPlayer(EnemyA, new Vector3(4, 0, 0)),
            EnemyPlayer(EnemyB, new Vector3(6, 0, 0)),
            EnemyPlayer(EnemyC, new Vector3(6, 2, 0)),
            EnemyPlayer(EnemyD, new Vector3(6, -2, 0)),
            EnemyPlayer(EnemyD + 10, new Vector3(8, 0, 0)),
        };
        var policy = new SamuraiPvpPolicy();
        var open = BuildFrame(
            enemies: crowd,
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA)],
            actions: actions,
            sampledAtMs: 1_000);
        Assert.Equal(
            ResolverOutcome.StopLane,
            policy.Gcd(open, new ResolverContext(1, default, settings), out _).Outcome);
        Assert.True(policy.IsChitenHoldActive);

        var secondMark = BuildFrame(
            enemies: crowd,
            statuses: [SelfStatus(ChitenStatusId), Mark(EnemyA), Mark(EnemyB)],
            actions: actions,
            sampledAtMs: 1_100);
        var released = policy.Gcd(secondMark, new ResolverContext(1, default, settings), out var ruleId);
        Assert.Equal(ResolverOutcome.Execute, released.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleCombo, ruleId);
        Assert.False(policy.IsChitenHoldActive);
    }

    [Fact]
    public void DesperateLatchKeepsBypassingAllyChaseAfterHealing()
    {
        // 拼命模式锁存 6 秒（参考插件 DesperateLatchSeconds）：掉到健康度线以下这一事实本身就是危险信号，
        // 之后哪怕被奶回满血也继续按拼命模式打（不让队友、不压手）。
        var policy = new SamuraiPvpPolicy();
        var lowFrame = BuildFrame(
            enemies: [EnemyPlayer(EnemyA, new Vector3(4, 0, 0))],
            actions: [State(Leaping, LeapingId)],
            selfHp: 60_000,
            selfMp: 0,
            sampledAtMs: 1_000);
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(lowFrame, new ResolverContext(1, default), out _).Outcome);

        CombatFrame ChasedFrame(long sampledAtMs) => BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(4, 0, 0), hp: 20_000),
                AllyPlayer(EnemyA + 1, new Vector3(4, 3, 0)),
                AllyPlayer(EnemyA + 2, new Vector3(4, -3, 0)),
                AllyPlayer(EnemyA + 3, new Vector3(7, 0, 0)),
            ],
            statuses: [Mark(EnemyA)],
            actions: [State(Leaping, LeapingId)],
            sampledAtMs: sampledAtMs);

        // 满血被奶回来，但仍在 6 秒锁存内：不让队友，直接交刀。
        var healed = policy.Ogcd(ChasedFrame(2_000), new ResolverContext(1, default), out var healedRule);
        Assert.Equal(ResolverOutcome.Execute, healed.Outcome);
        Assert.Equal(SamuraiPvpOgcdRules.RuleLeapingLb, healedRule);

        // 锁存到期后回到常规口径：队友正在围攻残血目标 → 让给队友。
        Assert.Equal(
            ResolverOutcome.NoDecision,
            policy.Ogcd(ChasedFrame(8_000), new ResolverContext(1, default), out _).Outcome);
    }

    [Fact]
    public void RiskTrackerGradesApproachingEnemiesAsHighRisk()
    {
        // 逼近速度风险模型（参考插件 ComputeRisk）：3 个敌人 200ms 内从 18 米逼近到 14 米（20m/s，eta 0.2s ≤1s）
        // 且身边 0 友 → 3 秒档判高（≥3 敌且 0 友）。
        var tracker = new SamuraiPvpRiskTracker();
        var far = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(18, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(18, 2, 0)),
                EnemyPlayer(EnemyC, new Vector3(18, -2, 0)),
            ],
            sampledAtMs: 1_000);
        tracker.Update(far);

        var near = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(14, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(14, 2, 0)),
                EnemyPlayer(EnemyC, new Vector3(14, -2, 0)),
            ],
            sampledAtMs: 1_200);
        var snapshot = tracker.Update(near);
        Assert.Equal(SamuraiPvpRiskLevel.High, snapshot.Risk1s);
        Assert.Equal(SamuraiPvpRiskLevel.High, snapshot.Risk3s);
        Assert.Equal(1.0f, snapshot.SelfRisk01);
    }

    [Fact]
    public void FrontLineMeasuresHowDeepTargetSitsInsideEnemyCluster()
    {
        // 阵型前沿度（参考插件 RecountClusters）：沿「我 → 目标」轴，目标背后同群（12 米连通）人数占比。
        var front = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(10, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(12, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(13, 1, 0)),
                EnemyPlayer(EnemyD, new Vector3(14, -1, 0)),
            ]);
        var target = front.Entities.Span[0];
        Assert.Equal(1f, SamuraiPvpTargeting.FrontLine(front, target), 2);

        var back = BuildFrame(
            enemies:
            [
                EnemyPlayer(EnemyA, new Vector3(16, 0, 0)),
                EnemyPlayer(EnemyB, new Vector3(12, 0, 0)),
                EnemyPlayer(EnemyC, new Vector3(13, 1, 0)),
                EnemyPlayer(EnemyD, new Vector3(14, -1, 0)),
            ]);
        Assert.Equal(0f, SamuraiPvpTargeting.FrontLine(back, back.Entities.Span[0]), 2);
    }

    // 自保让路断言：GCD 通道撤销蓄势并让出本帧，oGCD 通道立即交出自保技能。
    private static void AssertSelfSaveYields(
        CombatFrame frame,
        IReadOnlyDictionary<string, SettingValue> settings,
        string expectedOgcdRule,
        ActionCatalogKey expectedAction)
    {
        // GCD 转好且无在途动作（宿主空闲窗口）才允许让路与插入自保能力技。
        var windowed = frame with { ExecutionWindow = IdleWindow() };
        var policy = new SamuraiPvpPolicy();
        var context = new ResolverContext(1, default, settings);
        var gcd = policy.Gcd(windowed, context, out var gcdRule);
        Assert.Equal(ResolverOutcome.StopLane, gcd.Outcome);
        Assert.Equal(SamuraiPvpGcdRules.RuleSelfSaveYield, gcdRule);
        Assert.False(policy.IsChitenHoldActive);

        var ogcd = policy.Ogcd(windowed, context, out var ogcdRule);
        Assert.Equal(ResolverOutcome.Execute, ogcd.Outcome);
        Assert.Equal(expectedOgcdRule, ogcdRule);
        Assert.Equal(expectedAction, ogcd.Intent.ActionKey);
        // 插槽耗尽但 GCD 空闲时必须带 AllowIdleOgcd 才能被宿主放行，否则让路会让两个通道同时空转。
        Assert.True(ogcd.Intent.AllowIdleOgcd);
    }

    private static CombatFrame BuildFrame(
        IReadOnlyList<EntitySnapshot> enemies,
        IReadOnlyList<StatusSnapshot>? statuses = null,
        IReadOnlyList<ActionStateSnapshot>? actions = null,
        ComboSnapshot? combo = null,
        long sampledAtMs = 1_000,
        uint selfHp = 100_000,
        uint selfMp = 10_000,
        ulong? currentTargetId = null,
        bool isMoving = false,
        bool inCombat = true,
        ExecutionWindow window = default,
        ExecutionHistory history = default)
    {
        var currentTarget = currentTargetId ?? (enemies.Count > 0 ? enemies[0].ObjectId : (ulong?)null);
        var player = new PlayerSnapshot(
            PlayerId,
            JobId.Samurai,
            100,
            Vector3.Zero,
            0f,
            selfHp,
            100_000,
            selfMp,
            10_000,
            IsMoving: isMoving,
            IsCasting: false,
            CastActionId: null,
            CastRemainingMs: null,
            IsDead: false,
            InCombat: inCombat,
            CurrentTargetObjectId: currentTarget)
        {
            HitboxRadiusYalms = 0.5f,
            Combo = combo ?? new ComboSnapshot(0, 0),
        };

        var encounter = new EncounterSnapshot(
            InCombat: inCombat,
            CombatElapsedMs: 10_000,
            CountdownRemainingMs: null,
            TerritoryId: 1,
            ContentId: 1,
            DutyState.InProgress,
            WeatherId: 1,
            IsPvp: true,
            IsHighEndDuty: false,
            IsLevelSynced: false,
            SyncedLevel: null);

        return new CombatFrame(
            new CombatFrameHeader(sampledAtMs, 1, 1),
            player,
            new CurrentTargetSnapshot(currentTarget),
            ReadOnlyMemory<PartyMemberSnapshot>.Empty,
            enemies.ToArray(),
            (statuses ?? []).ToArray(),
            null,
            (actions ?? []).ToArray(),
            encounter,
            window,
            default,
            history,
            default,
            default,
            default,
            default);
    }

    // GCD 恰好转好且无在途动作：Gcd 通道可在此空闲窗口提交带 AllowIdleOgcd 的能力技。
    private static ExecutionWindow IdleWindow() => new(
        GcdCycle: 1,
        GcdDurationMs: 2_400,
        GcdRemainingMs: 0,
        GcdQueueOpenMs: 500,
        AnimationLockRemainingMs: 0,
        EstimatedLatencyMs: 0,
        SafetyMarginMs: 0,
        WeaveLockBudgetMs: 600,
        WeavesThatFit: 0,
        AllowedWeaves: 0,
        ConfirmedWeaveCount: 0,
        SubmittedWeaveReservations: 0,
        SubmittedReservations: 0,
        RemainingWeaveCapacity: 0,
        CanSubmitGcd: true,
        OgcdQueueOpen: true,
        CanSubmitOgcd: false,
        SecondHalfOpen: false,
        ClosedForCycle: false);

    // GCD 排队窗：宿主视为可提交 GCD，但 GCD 尚未转好（原生队列可能还没开）。
    private static ExecutionWindow QueueWindow(long remainMs) => new(
        GcdCycle: 1,
        GcdDurationMs: 2_200,
        GcdRemainingMs: remainMs,
        GcdQueueOpenMs: 500,
        AnimationLockRemainingMs: 0,
        EstimatedLatencyMs: 0,
        SafetyMarginMs: 0,
        WeaveLockBudgetMs: 600,
        WeavesThatFit: 0,
        AllowedWeaves: 0,
        ConfirmedWeaveCount: 0,
        SubmittedWeaveReservations: 0,
        SubmittedReservations: 0,
        RemainingWeaveCapacity: 0,
        CanSubmitGcd: true,
        OgcdQueueOpen: false,
        CanSubmitOgcd: false,
        SecondHalfOpen: true,
        ClosedForCycle: false);

    private static EntitySnapshot EnemyPlayer(
        ulong id,
        Vector3 position,
        uint hp = 60_000,
        uint? shieldPercent = null) => new(
        id,
        1,
        CombatEntityCategory.Friendly,
        position,
        0.5f,
        0f,
        null,
        false,
        null,
        null,
        IsTargetable: true,
        IsHostile: false,
        IsDead: false,
        InCombat: true,
        CurrentHp: hp,
        MaxHp: 60_000,
        CurrentMp: 10_000,
        MaxMp: 10_000,
        CurrentTargetObjectId: PlayerId)
    {
        IsPlayerCharacter = true,
        ShieldPercent = shieldPercent,
    };

    // 队友（小队成员）：用于被围攻收手 / 落点孤立的风险统计。
    private static EntitySnapshot AllyPlayer(ulong id, Vector3 position) => new(
        id,
        1,
        CombatEntityCategory.PartyMember,
        position,
        0.5f,
        0f,
        null,
        false,
        null,
        null,
        IsTargetable: true,
        IsHostile: false,
        IsDead: false,
        InCombat: true,
        CurrentHp: 60_000,
        MaxHp: 60_000,
        CurrentMp: 10_000,
        MaxMp: 10_000,
        CurrentTargetObjectId: EnemyA)
    {
        IsPlayerCharacter = true,
    };

    // PvP 训练假人（狼狱木桩 NameId 541）：非玩家角色，帧里按 IsDummy 标记。
    private static EntitySnapshot TrainingDummy(ulong id, Vector3 position) => new(
        id,
        1,
        CombatEntityCategory.Friendly,
        position,
        0.5f,
        0f,
        null,
        false,
        null,
        null,
        IsTargetable: true,
        IsHostile: false,
        IsDead: false,
        InCombat: true,
        CurrentHp: 100_000,
        MaxHp: 100_000,
        CurrentMp: 0,
        MaxMp: 0,
        CurrentTargetObjectId: PlayerId)
    {
        IsPlayerCharacter = false,
        IsDummy = true,
    };

    private static StatusSnapshot SelfStatus(uint statusId) =>
        new(PlayerId, statusId, PlayerId, 9_000, 1);

    // 永久状态（冲刺 1342、职能选中标记）在帧里剩余时间为 0。
    private static StatusSnapshot SelfStatusPermanent(uint statusId) =>
        new(PlayerId, statusId, PlayerId, 0, 1);

    private static StatusSnapshot EnemyStatus(ulong targetId, uint statusId) =>
        new(targetId, statusId, OtherPlayerId, 8_000, 1);

    private static StatusSnapshot Mark(ulong targetId) =>
        new(targetId, MarkStatusId, PlayerId, 3_000, 1);

    // 构造执行历史：每次提交记录一条 Submitted 条目（自保链靠它判断斩铁剑/防御/净化是否刚用过）。
    private static ExecutionHistory History(params (ActionCatalogEntry Entry, long AtMs)[] entries)
    {
        var list = new ExecutionHistoryEntry[entries.Length];
        for (var i = 0; i < entries.Length; i++)
        {
            var (entry, at) = entries[i];
            list[i] = new ExecutionHistoryEntry(
                i + 1,
                new AttemptId(1, i + 1),
                null,
                entry.Key,
                entry.CanonicalId,
                PlayerId,
                0,
                null,
                at,
                ExecutionHistoryState.Submitted,
                ExecutionEvidenceKind.RequestAccepted);
        }
        return new ExecutionHistory(list);
    }

    private static ActionStateSnapshot State(
        ActionCatalogEntry entry,
        uint resolvedId,
        bool isUsable = true,
        bool isOffCooldown = true,
        bool isResourceSufficient = true,
        long cooldownRemainingMs = 0) => new(
        entry.Key,
        Availability.Available,
        entry.CanonicalId,
        resolvedId,
        IsUnlocked: true,
        IsUsable: isUsable,
        CooldownDurationMs: 2_500,
        CooldownRemainingMs: cooldownRemainingMs,
        CurrentCharges: 1,
        MaximumCharges: 1,
        NextChargeRemainingMs: 0,
        CastTimeMs: 0,
        AnimationLockMs: 600,
        RecastGroup: 0,
        RangeYalms: 20f,
        entry.TargetCompatibility,
        IsOffCooldown: isOffCooldown,
        IsResourceSufficient: isResourceSufficient);
}
