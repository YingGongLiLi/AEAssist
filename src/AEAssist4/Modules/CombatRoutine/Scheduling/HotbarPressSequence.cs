using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.Framework.MemApi;

namespace AEAssist4.CombatRoutine;

// 在真实技能队列等待期间重复播放原生热栏动画，全部时刻来自战斗帧。
internal struct HotbarPressSequence
{
    private const long PulseIntervalMs = 140;
    private ActionQueueRead? _queued;
    private long _gcdCycle;
    private long _untilMs;
    private ulong _session;
    private uint _territory;
    private JobId? _job;
    private uint _lastPulsedAction;
    private long _nextPulseMs;

    internal static bool InQueueWindow(float gcdRemainingMs, bool isPvp = false)
        => gcdRemainingMs is > 0 and <= CombatScheduler.ActionQueueWindowMs
            && (!isPvp || gcdRemainingMs <= CombatScheduler.PvpActionQueueWindowMs);

    internal void Track(ActionQueueRead? before, ActionQueueRead? after, uint actionId, ulong targetId,
        in CombatFrame frame, in ExecutionHostState state)
    {
        // 同一队列项可能是玩家先按的。只认本次请求创建的新队列项，且序号尚未推进。
        if (before is not { } previous || after is not { } current || current == previous
            || current.Sequence != previous.Sequence || current.ActionId == 0
            || current.ActionId != actionId || current.TargetObjectId != targetId
            || !InQueueWindow(state.GcdRemainingMs, state.IsPvp))
            return;

        _queued = current;
        _gcdCycle = state.GcdCycle;
        _untilMs = state.NowMs + (long)Math.Ceiling(state.GcdRemainingMs);
        _session = frame.Header.RuntimeSessionId;
        _territory = frame.Header.TerritoryId;
        _job = frame.Player.JobId;
    }

    internal void Advance(IMemApiAction actions, in CombatFrame frame, in ExecutionHostState state)
    {
        if (_queued is not { } queued)
            return;

        if (state.NowMs >= _untilMs || state.GcdCycle != _gcdCycle || state.IsCasting
            || !InQueueWindow(state.GcdRemainingMs, state.IsPvp) || frame.Header.RuntimeSessionId != _session
            || frame.Header.TerritoryId != _territory || frame.Player.JobId != _job
            || actions.ReadActionQueue() != queued)
        {
            _queued = null;
            return;
        }

        Pulse(actions, queued.ActionId, state.NowMs);
    }

    internal void Pulse(IMemApiAction actions, uint actionId, long nowMs)
    {
        if (actionId == 0 || (actionId == _lastPulsedAction && nowMs < _nextPulseMs))
            return;

        _lastPulsedAction = actionId;
        _nextPulseMs = nowMs + PulseIntervalMs;
        actions.PulseHotbarAction(actionId);
    }

    internal void Reset() => this = default;
}
