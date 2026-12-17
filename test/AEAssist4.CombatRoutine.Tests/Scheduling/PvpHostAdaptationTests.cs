using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.CombatRoutine.Ui;
using AEAssist4.Simulation;
using Xunit;
using static AEAssist4.CombatRoutine.Tests.SchedulerScaffold;

namespace AEAssist4.CombatRoutine.Tests;

// PvP 专属宿主适配：所有规则只在 IsPvp == true 时生效，PvE 保持原有行为。
public sealed class PvpHostAdaptationTests
{
    [Fact]
    public void PvpQueueWindowUsesNative450MsWhilePveKeeps500Ms()
    {
        var scheduler = new CombatScheduler();

        var pvp480 = scheduler.CalculateWindow(State(100, gcd: 480, duration: 2_500) with { IsPvp = true });
        Assert.False(pvp480.CanSubmitGcd);
        Assert.Equal(450, pvp480.GcdQueueOpenMs);
        Assert.True(pvp480.IsPvp);

        var pvp440 = scheduler.CalculateWindow(State(100, gcd: 440, duration: 2_500) with { IsPvp = true });
        Assert.True(pvp440.CanSubmitGcd);

        var pve480 = scheduler.CalculateWindow(State(100, gcd: 480, duration: 2_500));
        Assert.True(pve480.CanSubmitGcd);
        Assert.Equal(500, pve480.GcdQueueOpenMs);
        Assert.False(pve480.IsPvp);
    }

    [Fact]
    public void PvpIdleOgcdFallbackAllowsNormalOgcdOnlyInPvp()
    {
        var window = new ExecutionWindow(
            GcdCycle: 1,
            GcdDurationMs: 2_500,
            GcdRemainingMs: 0,
            GcdQueueOpenMs: 500,
            AnimationLockRemainingMs: 0,
            EstimatedLatencyMs: 80,
            SafetyMarginMs: 100,
            WeaveLockBudgetMs: 600,
            WeavesThatFit: 0,
            AllowedWeaves: 2,
            ConfirmedWeaveCount: 2,
            SubmittedWeaveReservations: 0,
            SubmittedReservations: 0,
            RemainingWeaveCapacity: 0,
            CanSubmitGcd: true,
            OgcdQueueOpen: true,
            CanSubmitOgcd: false,
            SecondHalfOpen: false,
            ClosedForCycle: false);
        var intent = Intent(10) with { Lane = ActionLane.Ogcd, Kind = ActionKind.Ogcd };

        Assert.True(ExecutionWindowGates.Allows(intent, window with { IsPvp = true }));
        Assert.False(ExecutionWindowGates.Allows(intent, window));
    }

    [Fact]
    public void PvpResolverStillEvaluatesOgcdWhenOnlyIdleWindowIsOpen()
    {
        var intent = Intent(10);

        var pvpScheduler = new CombatScheduler();
        var pvpHost = new Host();
        WithFrame(frame =>
        {
            var pvpFrame = frame with { Encounter = frame.Encounter with { IsPvp = true, InCombat = true } };
            pvpScheduler.ExecuteFrame(pvpFrame, State(100, gcd: 0, duration: 2_500) with { IsPvp = true },
                pvpHost, new TestRotation(intent), true, false);
        }, nowMs: 100);
        Assert.True(pvpScheduler.LastResult.Succeeded);
        Assert.Single(pvpScheduler.Attempts);

        // PvE 下没有可插槽时不会扫描 oGCD 通道（保持原行为）。
        var pveScheduler = new CombatScheduler();
        var pveHost = new Host();
        WithFrame(frame =>
        {
            var pveFrame = frame with { Encounter = frame.Encounter with { IsPvp = false, InCombat = true } };
            pveScheduler.ExecuteFrame(pveFrame, State(100, gcd: 0, duration: 2_500),
                pveHost, new TestRotation(intent), true, false);
        }, nowMs: 100);
        Assert.Empty(pveScheduler.Attempts);
    }

    [Theory]
    [InlineData(1343u, true)]  // 眩晕
    [InlineData(1347u, true)]  // 沉默
    [InlineData(1348u, true)]  // 睡眠
    [InlineData(3219u, true)]  // 冻结
    [InlineData(1344u, false)] // 加重只减速，不锁技能
    public void PublisherComputesActionLockedFactOnlyInPvp(uint statusId, bool expectedLocked)
    {
        var world = new SimulatedCombatWorld();
        var playerId = world.Player.ObjectId;
        var publisher = new CombatFramePublisher(world, new TargetMemory());

        // PvE：不计算该事实，保持 null。
        world.SetEncounter(SimulatedCombatWorld.DefaultEncounter with { IsPvp = false });
        world.SetStatuses([new StatusSnapshot(playerId, statusId, null, 1_000, 1)]);
        Assert.True(publisher.TryPublish(frame => Assert.Null(frame.Player.IsActionLocked)));

        // PvP：眩晕/沉默/睡眠/冻结为 true，其余为 false。
        world.SetEncounter(SimulatedCombatWorld.DefaultEncounter with { IsPvp = true });
        Assert.True(publisher.TryPublish(frame => Assert.Equal(expectedLocked, frame.Player.IsActionLocked)));
    }

    [Fact]
    public void PublisherReportsFalseWhenPvpPlayerHasNoLockingStatus()
    {
        var world = new SimulatedCombatWorld();
        world.SetEncounter(SimulatedCombatWorld.DefaultEncounter with { IsPvp = true });
        world.SetStatuses([]);
        var publisher = new CombatFramePublisher(world, new TargetMemory());
        Assert.True(publisher.TryPublish(frame => Assert.False(frame.Player.IsActionLocked)));
    }
}
