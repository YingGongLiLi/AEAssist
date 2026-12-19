using AEAssist4.Actions;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.Config;
using AEAssist4.Framework.Automation;
using AEAssist4.Framework.Log;
using AEAssist4.Jobs;
using ContractErrorCode = AEAssist4.CombatRoutine.Contracts.ErrorCode;
using ContractExecutionResult = AEAssist4.CombatRoutine.Contracts.ActionExecutionResult;
// ?掩????港葵?賢?蝛粹 using嚗?????MemApi ??ActionKind 撘??伐?銝?蝥虫儒???蜀?脩???using ResolvedActionTarget = AEAssist4.Framework.MemApi.ResolvedActionTarget;
using ResolvedActionTargetKind = AEAssist4.Framework.MemApi.ResolvedActionTargetKind;
using IMemApiAction = AEAssist4.Framework.MemApi.IMemApiAction;
using ManualActionPress = AEAssist4.Framework.MemApi.ManualActionPress;

namespace AEAssist4.CombatRoutine;

// ??靚漲?詨?嚗esolver/霈∪?/隡?蝥扯窈瘙?摰?其?瘙??靚漲?剁?撣批??喳?銝甈⊥??雿?鈭扎?// ?芸?蝻?嚗lan ?????漣霂瑟??esolver ?桀??ane ?扯??ttempt 霈啗揭銝??剖??芰蝡?隞嗚?public sealed class CombatScheduler
{
    public const float ActionQueueWindowMs = 500;
    // ?券??∪?????憭扳?選??脫迫銝Ｗ??嗆偶銋憛? lane嚗?    internal const long ServerAckBarrierMaxMs = 1_000;
    // ?其?蝖株恕蝑??∪?? 3s嚗????舀偌?雿?隞塚?蝑??梯絲頧穿?1.5s嚗?    private const long ActionAttemptWindowMs = 3_000;
    private const long ItemAttemptWindowMs = 1_500;
    private const int AttemptCapacity = 64;
    private const int ExecutionHistoryCapacity = 64;
    private readonly AttemptLedger _attempts;
    private readonly ResolverLaneRunner _resolvers;
    private readonly FrameRangeCheckCache _rangeChecks = new();
    // ?儒???梁??葷閫嚗??撣批笆 CombatFrame 餈?鋆拳?? FrameView??    private readonly FrameView _callbackFrame;
    // 蝻??嗆?????畾蛛?靽?蝔單葷?嗅???    private readonly AttemptTransitioned _onAttemptTransition;
    private readonly Action<ActionAttempt, long> _onAttemptLocallyDispatched;
    private readonly SchedulerDiagnostics _diagnostics;
    private readonly PlanCoordinator _plan;
    private readonly PriorityRequestFacade _priority = new();
    private readonly ManualActionQueue _manualActions = new();
    private readonly PullWindowTracker _pullWindow = new();
    private readonly IMemApiAction? _actions;
    private readonly IncomingDamageMitigation? _mitigation;
    private readonly CombatRoutineSettings? _settings;
    private readonly FrameworkActionDecision? _frameworkActionDecision;
    private readonly DutyActionAutomation? _dutyActions;
    private readonly Func<uint, bool> _hasSubmittedAction;
    private readonly Func<bool>? _isServerActionEffectAvailable;
    private long _epoch = 1;
    private long _executingFrame = long.MinValue;
    // ???甈∪歇?亦?撣扳?湔嚗?撣批???/?迫/?貉蝸/??scope 雿輻嚗?擐葷?蛹 0??    private long _lastFrameMs;
    private uint _lastGcdActionId;
    private long _lastGcdCycle = -1;
    private bool _submittedThisFrame;
    private bool _stopped;
    private bool _observedInCombat;
    /// <summary>撘?芰?????拙?撠神蝘?0 = 瘝∪?嚗??剖?頝喃?蝳餌瑪?其?霂餉?銝銝芾粉?啜?/summary>
    internal long PullWindowRemainingMs => _pullWindow.RemainingMs(_lastFrameMs);
    internal bool IsPullWindowOpen(long nowMs) => _pullWindow.IsOpen(nowMs);
    private bool _entered;
    private long? _pausedAt;
    private uint? _observedTerritory;
    private ulong? _observedRuntimeSession;
    private JobId? _observedJob;
    // ??鈭斤??砍??輸??其?嚗?600ms嚗? 800ms 雿宏? / 1150ms ?株?撏抵? / 1500ms ???荔?憸恣?函??湛?
    // ?典???AnimationLock 撠?????亙?暺恕?剝??嗉‘朣?摨衣????摰寥?隡啁?嚗??孵???霂餅??    private AttemptId _pendingLockAttemptId;
    private long _pendingLockStartMs;
    private long _pendingLockUntilMs = long.MinValue;
    // 蝏?銝????葷?湔? OnAttemptTransition 霂餃?嚗etach ?箸銝?_settleFrame 銝?null??    private long _settleAtMs;
    private IRotationCallbackHost? _settleRotation;
    private CombatFrame? _settleFrame;
    private bool _settleDeliver;


    public CombatScheduler(bool diagnosticsEnabled = true) : this(diagnosticsEnabled, null) { }

    internal CombatScheduler(
        bool diagnosticsEnabled,
        IMemApiAction? actions,
        Action<ulong, long>? onLineOfSightBlocked = null,
        bool serverActionEffectAvailable = true,
        Func<bool>? isServerActionEffectAvailable = null)
    {
        _actions = actions;
        _callbackFrame = new(actions, onLineOfSightBlocked, _rangeChecks);
        _diagnostics = new(diagnosticsEnabled);
        _plan = new(_diagnostics);
        _resolvers = new(_plan, _diagnostics);
        _onAttemptTransition = OnAttemptTransition;
        _onAttemptLocallyDispatched = OnAttemptLocallyDispatched;
        _attempts = new(AttemptCapacity, ExecutionHistoryCapacity, _diagnostics.Enabled ? _diagnostics.RecordExternalAction : null);
        _hasSubmittedAction = _attempts.HasSubmittedAction;
        _isServerActionEffectAvailable = isServerActionEffectAvailable ?? (serverActionEffectAvailable ? null : static () => false);
    }

    internal CombatScheduler(CombatRoutineSettings settings, Func<IReadOnlySet<uint>?>? aoeActions,
        bool diagnosticsEnabled = true, FrameworkActionDecision? frameworkActionDecision = null,
        Func<IReadOnlySet<uint>?>? tankBusterActions = null, DamageMarkerTracker? damageMarkers = null,
        IMemApiAction? actions = null, DutyActionAutomation? dutyActions = null,
        Func<IReadOnlyList<TimelineEncounterEvent>?>? timelineEvents = null,
        Action<ulong, long>? onLineOfSightBlocked = null,
        Func<(TimelineSchedule? Schedule, TimelinePhaseState PhaseState)>? timelineContext = null,
        Func<bool>? isServerActionEffectAvailable = null)
        : this(diagnosticsEnabled, actions, onLineOfSightBlocked, isServerActionEffectAvailable: isServerActionEffectAvailable)
    {
        _settings = settings;
        _mitigation = new(aoeActions, tankBusterActions, damageMarkers, timelineEvents, timelineContext);
        _frameworkActionDecision = frameworkActionDecision;
        _dutyActions = dutyActions;
    }

    private bool IsServerActionEffectAvailable => _isServerActionEffectAvailable?.Invoke() ?? true;

    public long Epoch => _epoch;
    public IReadOnlyList<ActionAttempt> Attempts => _attempts.Attempts;
    // ??蝝航恣?漱?堆?Attempts 摰寥?銝?銝?64嚗?    public long SubmittedCount => _attempts.SubmittedCount;
    public IReadOnlyList<string> Diagnostics => _diagnostics.Diagnostics;

    // ?餈?甈∟??喳?摮蝏?敹怎??批?剜銝箇征嚗DiagnosticsEnabled` ?其??箏?"?冽?喟?"銝?瘝⊥?鋆"??    public DebugVerdictSnapshot Verdicts => _diagnostics.Verdicts;
    internal FrameRangeCheckCache RangeChecks => _rangeChecks;
    internal FaultVerdict? LastFault => _diagnostics.LastFault;
    internal SubmitFailureVerdict? LastSubmitFailure => _diagnostics.LastSubmitFailure;
    public PlanState PlanState => _plan.State;
    public PlanAbortReason PlanAbortReason => _plan.AbortReason;
    public PlanActivationSnapshot? ActivePlanSnapshot => _plan.Snapshot;
    // 瞈瘣颱葉 plan ???脫?桀??瘀???plan ?嗡蛹 0嚗Interrupt` 銝?嗆?敹怎?????綽??芾???瑯?    internal long ActivePlanTransitionSequence => _plan.ActivePlan?.TransitionSequence ?? 0;
    // 瞈瘣颱葉 plan ??撅??瘀???plan ?嗡蛹 0嚗??芸??餈?????? +1嚗?    // `Waited` 銝?`ExecuteSelected` 銝??鈭閮?Ｘ??函??亙憸???    internal long ActivePlanProgressSequence => _plan.ActivePlan?.ProgressSequence ?? 0;
    public ExecutionWindow LastWindow { get; private set; }
    public PriorityRequestHistory PriorityRequestHistory => _priority.History;
    // ?園頧游?砍葷蝏??粉??ledger嚗??賢銝葷??撌脰???????    internal ExecutionHistory TimelineHistory => _attempts.Snapshot();
    public ContractExecutionResult LastResult { get; private set; }

    // ?餈?甈∪?靘扯??曉笆摨?撣改??怎????銝支遢?嚗?靘葷?游??蝔?UI/?剝/timeline 閫血?嚗??具?    public CombatFrame LastFrame { get; private set; }

    // ?餈?撣抒?摰蹂蜓?嗆?GCD/?函???冽???weave 銝?嚗?靘?霂?敶望霂Ｕ?    // 靚? RPC 霂餃?銝?撣抒??????征隡?蝥?0?葷????5嚗PackageView` ?芸???典??孵???    public ExecutionHostState LastHostState { get; private set; }
    // 敶? GCD ?冽??歇?漱??GCD 摰??其? ID嚗?餈?頨思?撟踵蝚砌?撅蝙?剁???    internal uint LastGcdActionId => _lastGcdActionId;

    // 隞?霂? Benchmark 雿輻嚗?鈭扯楝敺 InstallPublication 鋆蝸??    public void RegisterPlans(IEnumerable<PlanDefinition> plans) => _plan.RegisterPlans(plans);

    public void InstallPublication(IRotationCallbackHost rotation)
    {
        var plans = rotation.Plans.ToArray();
        var namedCommands = rotation.NamedCommands.ToArray();
        ValidateUnique(plans.Select(item => item.Key), "plan key");
        ValidateUnique(namedCommands.Select(item => item.Name), "named command name");

        // ??publication 銝蝏扳?批???resolver?恣??撌脫?鈭文雿??踹???ALC 鋡?scheduler ????        UnloadPublication();
        _priority.Session = rotation.SessionKey;
        _plan.Install(plans);
        _priority.InstallCommands(namedCommands.Select(item => item.Name));
    }

    public void UnloadPublication()
    {
        _manualActions.Reset();
        // ?蝙??蝖株恕 attempt 蝏迫嚗???券?批? callback ?航噢??摨衣??        BeginDetachedSettlement();
        _attempts.CancelSubmitted(_onAttemptTransition, _settleAtMs);
        // 銝?request ??CreatedAtMs/ExpiresAtMs ??撣扳?湔嚗?霂?箔??氬?        _priority.UnloadPublication(PriorityRequestHistoryState.Cancelled, ContractErrorCode.StaleSession, LastFrame.Header.SampledAtMs);
        _resolvers.Reset();
        _attempts.Reset();
        _plan.Reset();
        _mitigation?.Reset();
        _frameworkActionDecision?.Reset();
        _dutyActions?.Reset();
        _observedTerritory = null;
        _observedRuntimeSession = null;
        _observedJob = null;
        _observedInCombat = false;
        _lastGcdActionId = 0;
        _lastGcdCycle = -1;
        ClearPendingAnimationLock();
        _pullWindow.Reset();
        _rangeChecks.Clear();
        _diagnostics.SetCastSettleHoldOnly(false);
        _diagnostics.ResetGates();
        _epoch++;
    }

    public PriorityRequestResult SubmitPriorityRequest(PriorityRequestTemplate template, PackageSessionKey ownerSession, long epoch, InvocationIdentity source, CombatFrame frame, IActionExecutionHost host, IRotationCallbackHost rotation)
        => SubmitPriorityRequest(template, ownerSession, epoch, source, frame, host, rotation, allowIdleOgcd: false);

    internal PriorityRequestResult SubmitPriorityRequest(PriorityRequestTemplate template, PackageSessionKey ownerSession, long epoch, InvocationIdentity source, CombatFrame frame, IActionExecutionHost host, IRotationCallbackHost rotation, bool allowIdleOgcd)
    {
        var result = SubmitPriorityRequestCore(template, ownerSession, epoch, source, frame, host, rotation, allowIdleOgcd);
        // 蝏??冽迨憭扇敶◤?敹?閬??券霂瑟??亙嚗? SchedulerDiagnostics.LogRequestRejected嚗?        _diagnostics.LogRequestRejected(template.SourceKey, template.ActionKey.Value, result.Outcome, result.Reason, frame.Header.SampledAtMs);

        return result;
    }

    // 隞撉葷蝞∠瑪?銝?epoch 銝?湔改?頨思遢/璅⊥/?桀?/摰寥??⊿??券?Ｗ???    private PriorityRequestResult SubmitPriorityRequestCore(PriorityRequestTemplate template, PackageSessionKey ownerSession, long epoch, InvocationIdentity source, CombatFrame frame, IActionExecutionHost host, IRotationCallbackHost rotation, bool allowIdleOgcd)
    {
        if (_stopped) return new(PriorityRequestSubmitOutcome.Unavailable, null, PriorityRequestReason.Closing);
        if (!ReferenceEquals(rotation, _resolvers.Owner) && _priority.Session != rotation.SessionKey)
            _priority.Session = rotation.SessionKey;
        if (epoch != _epoch)
            return new(PriorityRequestSubmitOutcome.Rejected, null, PriorityRequestReason.StaleSession);
        return _priority.SubmitCore(template, ownerSession, epoch, source, ApplyActionToggles(frame), host, rotation, allowIdleOgcd);
    }

    internal PriorityRequestResult SubmitCustomHotkeyAction(
        PriorityRequestTemplate template,
        PackageSessionKey ownerSession,
        long epoch,
        InvocationIdentity source,
        CombatFrame frame,
        IRotationCallbackHost rotation,
        ActionIntent intent,
        FrozenSubmission frozen,
        bool requiresDeadTarget,
        bool isFriendlyTarget = false)
    {
        var result = SubmitCustomHotkeyActionCore(template, ownerSession, epoch, source, frame, rotation, intent, frozen, requiresDeadTarget, isFriendlyTarget);
        _diagnostics.LogRequestRejected(template.SourceKey, template.ActionKey.Value, result.Outcome, result.Reason, frame.Header.SampledAtMs);
        return result;
    }

    private PriorityRequestResult SubmitCustomHotkeyActionCore(
        PriorityRequestTemplate template,
        PackageSessionKey ownerSession,
        long epoch,
        InvocationIdentity source,
        CombatFrame frame,
        IRotationCallbackHost rotation,
        ActionIntent intent,
        FrozenSubmission frozen,
        bool requiresDeadTarget,
        bool isFriendlyTarget)
    {
        if (_stopped) return new(PriorityRequestSubmitOutcome.Unavailable, null, PriorityRequestReason.Closing);
        if (!ReferenceEquals(rotation, _resolvers.Owner) && _priority.Session != rotation.SessionKey)
            _priority.Session = rotation.SessionKey;
        if (epoch != _epoch)
            return new(PriorityRequestSubmitOutcome.Rejected, null, PriorityRequestReason.StaleSession);
        return _priority.SubmitCustomAction(template, ownerSession, epoch, source, frame, rotation, intent, frozen, requiresDeadTarget, isFriendlyTarget);
    }

    internal PriorityRequestResult CancelPriorityRequest(RequestId requestId, PackageSessionKey ownerSession, long nowMs)
        => _priority.Cancel(requestId, ownerSession, nowMs);

    public NamedCommandResult InvokeNamedCommand(string name, CombatFrame frame, IRotationCallbackHost rotation)
        => InvokeNamedCommand(name, frame, rotation, null);

    public NamedCommandResult InvokeNamedCommand(string name, CombatFrame frame, IRotationCallbackHost rotation, IReadOnlyDictionary<string, TimelineValue>? arguments)
    {
        if (_stopped || !_priority.HasCommand(name)) return NamedCommandResult.Rejected;
        // 撣批?靚憭 LastFrame嚗xecute 蝏??梯??冽??銝?Forced 霂瑟???        PackageView(frame);
        var result = rotation.InvokeNamedCommand(_callbackFrame, name, _epoch, arguments);
        if (result.Outcome != NamedCommandOutcome.RequestPlan) return result;
        return RequestPlan(result.PlanRequest) == PlanRequestResult.Accepted ? result : NamedCommandResult.Rejected;
    }

    // 撣批??亙雿輻???甈∪歇?亙葷?園嚗?瘚???蛹 500ms ?漣嚗?    public PlanRequestResult RequestPlan(PlanRequest request)
        => _stopped ? PlanRequestResult.Closing : _plan.Request(request, _lastFrameMs);

    public ContractExecutionResult RequestUtility(ActionIntent intent)
    {
        if (_stopped || _priority.PendingUtility != null) return ContractExecutionResult.Error(ContractErrorCode.CapabilityDenied);
        _priority.PendingUtility = intent;
        return new(true, ContractErrorCode.None, null);
    }

    public void SetPaused(bool paused, long nowMs)
    {
        if (paused)
        {
            _manualActions.Reset();
            _pausedAt ??= nowMs;
        }
        else if (_pausedAt is { } started)
        {
            _plan.ActivePlan?.Resume(nowMs, nowMs - started);
            _pausedAt = null;
        }
    }

    // 隞?瘚?/蝳餌瑪雿輻嚗蝙??LastFrame 蝏???    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        _observedInCombat = false;
        _lastGcdActionId = 0;
        _lastGcdCycle = -1;
        ClearPendingAnimationLock();
        _diagnostics.SetCastSettleHoldOnly(false);
        _manualActions.Reset();
        BeginDetachedSettlement();
        _attempts.CancelSubmitted(_onAttemptTransition, _settleAtMs);
        // 銝?ActivePlan 靽???撣扳?綽??踹?頝冽?箸郊?輯恣蝞?        var nowMs = LastFrame.Header.SampledAtMs;
        _priority.ClearQueue(PriorityRequestHistoryState.Cancelled, ContractErrorCode.CapabilityDenied, nowMs);
        _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
        _plan.Cancel(PlanCancellationReason.Stop, nowMs);
    }

    public void Resume()
    {
        if (!_stopped) return;
        _stopped = false;
        _pausedAt = null;
        _observedInCombat = false;
        _plan.ClearActivation();
        _diagnostics.ResetGates();
        _epoch++;
    }

    public void Enter(IRotationCallbackHost? rotation)
    {
        if (rotation == null || _entered || _stopped) return;
        // Enter ??fault ??registry 颲寧?霈?Warning嚗??腺撘??潘?餈蝏?銝蔣??嗆??        _ = rotation.OnEnter();
        _entered = true;
    }

    public void MarkEntered(bool entered) => _entered = entered;

    public void Stop(IRotationCallbackHost? rotation, CombatFrame frame)
    {
        if (_stopped) return;
        _stopped = true;
        _observedInCombat = false;
        _lastGcdActionId = 0;
        _lastGcdCycle = -1;
        ClearPendingAnimationLock();
        _diagnostics.SetCastSettleHoldOnly(false);
        _manualActions.Reset();
        _settleAtMs = frame.Header.SampledAtMs;
        _settleRotation = rotation;
        _settleFrame = frame;
        _settleDeliver = true;
        _attempts.CancelSubmitted(_onAttemptTransition, _settleAtMs);
        _priority.ClearQueue(PriorityRequestHistoryState.Cancelled, ContractErrorCode.CapabilityDenied, frame.Header.SampledAtMs);
        _plan.ActivePlan?.Observe(_attempts.Attempts, frame.Header.SampledAtMs);
        _plan.Cancel(PlanCancellationReason.Stop, frame.Header.SampledAtMs);
        _priority.PendingUtility = null;
        if (!_entered || rotation == null) return;
        // Stop ?芣? Exit嚗???OnReset?xit ??fault 銝憛?stop嚗egistry 撌脰扇 Warning嚗?        _ = rotation.OnExit();
        _entered = false;
    }

    public void Restart(IRotationCallbackHost? rotation)
    {
        if (!_stopped) return;
        _stopped = false;
        _pausedAt = null;
        _observedInCombat = false;
        ClearPendingAnimationLock();
        _plan.ClearActivation();
        _attempts.Reset();
        _diagnostics.ResetGates();
        _epoch++;
        Enter(rotation);
    }

    public void CancelPlan(PlanCancellationReason reason, long nowMs) => _plan.Cancel(reason, nowMs);

    public void InterruptPlan(long nowMs) => _plan.Interrupt(nowMs);

    internal void SetCastSettleHold(bool castSettleHold, bool bossModHoldCasts)
        => _diagnostics.SetCastSettleHoldOnly(castSettleHold && !bossModHoldCasts);

    internal void NotifyCastCancelled(CastCancelReason reason, uint actionId, ulong targetObjectId, long nowMs,
        in CombatFrame frame, IRotationCallbackHost? rotation, bool deliver)
    {
        _diagnostics.NoteCastCancel(reason, actionId, targetObjectId, nowMs);
        _settleAtMs = frame.Header.SampledAtMs;
        _settleRotation = rotation;
        _settleFrame = frame;
        _settleDeliver = deliver;
        _attempts.CancelSubmittedForCast(actionId, targetObjectId, _onAttemptTransition, _settleAtMs);
        _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
    }

    internal bool CancelSubmittedAttempt(AttemptId id, in CombatFrame frame, IRotationCallbackHost? rotation, bool deliver, long nowMs)
    {
        _settleAtMs = nowMs;
        _settleRotation = rotation;
        _settleFrame = frame;
        _settleDeliver = deliver;
        var cancelled = _attempts.CancelAttempt(id, nowMs, _onAttemptTransition);
        if (cancelled)
            _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
        return cancelled;
    }

    internal bool IsAttemptSubmitted(AttemptId id)
    {
        var attempts = _attempts.Attempts;
        for (var i = 0; i < attempts.Count; i++)
            if (attempts[i].Id == id)
                return attempts[i].State == ActionAttemptState.Submitted;
        return false;
    }

    internal bool IsEffectivelyAnimationLocked(in ExecutionHostState state)
        => EffectiveAnimationLockMs(in state) > 0f;

    internal bool TryQueueManualAction(ManualActionPress press) => _manualActions.TryEnqueue(press);

    internal void ResetManualActions() => _manualActions.Reset();

    public ExecutionWindow CalculateWindow(ExecutionHostState state, long? prePullOpenMs = null, bool pullWindowOpen = false)
    {
        var effectiveAnimationLockMs = EffectiveAnimationLockMs(in state);
        // 憭??駁?銝??勗?典??嗅?嚗???GCD ??甇?憭??餉圻?隞塚?隞?函???銝凋??賣??摰??腺憭晞?        var gcdExecutable = state.GcdRemainingMs <= 0 && effectiveAnimationLockMs <= 0 && !state.IsCasting;
        var (confirmedWeaves, submittedGcd, submittedOgcd) = _attempts.Summarize(_epoch, state.GcdCycle, state.NowMs, gcdExecutable);
        // ??GCD ?冽???????????乩??撘嚗粉銝 GCD ??remaining 銝?600 ?典?潘?銝銵?        var policyMaximum = state.AllowTripleWeave ? Math.Max(state.MaxWeaves, 3) : Math.Min(state.MaxWeaves, 2);
        var noGcdCycle = state.GcdRemainingMs <= 0 && (state.GcdDurationMs <= 0 || prePullOpenMs is > 0);
        // GCD 撌脣停蝏芯??冽?隞頝?remaining == 0嚗 weavesThatFit 銝?0嚗??oGCD lane ?脫迫?刻?銝葵 GCD嚗?        // ?????憸??芾澈??+ 撱嗉? + 摰雿???        var weavesThatFit = state.ActionsSuppressed ? 0 : noGcdCycle ? policyMaximum
            : state.WeaveLockBudgetMs <= 0 ? 0
            : Math.Max(0, (int)((state.GcdRemainingMs - effectiveAnimationLockMs - state.LatencyMs - state.SafetyMarginMs) / state.WeaveLockBudgetMs));
        var usedWeaves = confirmedWeaves + submittedOgcd;
        // RemainingWeaveCapacity 靘?鈭日雿輻嚗llowedWeaves 銝箸?冽??餃捆??撌脤?蝥?GCD ?嗅???0 霈∠???        var remainingWeaves = submittedGcd
            ? 0
            : Math.Min(Math.Max(0, policyMaximum - usedWeaves), weavesThatFit);
        var allowedWeaves = usedWeaves + remainingWeaves;
        // ?喲?蝏?隞餈???plan 瞈瘣鳴???GCD 餈??蝒??蕃憿菜?芰???        var closed = state.GcdRemainingMs > ActionQueueWindowMs && _plan.IsCycleClosed(state.GcdCycle);
        var serverAckPending = IsServerActionEffectAvailable
            && _attempts.HasPendingServerAck(_epoch, state.NowMs, ServerAckBarrierMaxMs);
        var canGcd = !_stopped && !state.ActionsSuppressed && !closed && !state.IsCasting && !submittedGcd && !serverAckPending && state.GcdRemainingMs <= ActionQueueWindowMs;
        // ?券?oGCD ?? usedWeaves ???摰寥?嚗????蝖株恕?其??餃??港葵 oGCD ??嚗??∪?????舐?園憭???        var ogcdQueueOpen = !_stopped && !state.ActionsSuppressed && !closed && !state.IsCasting && effectiveAnimationLockMs <= 0;
        var canOgcd = ogcdQueueOpen && !serverAckPending && remainingWeaves > 0;
        // ??畾萇雿?GCD ??畾萄?憪?憒?2.5s GCD ?典 (2.5-0.5)/2 = 1.0s ?嗅??荔???        var secondHalfOpen = state.GcdDurationMs > 0
            && state.GcdRemainingMs >= 0
            && state.GcdRemainingMs <= (state.GcdDurationMs - state.GcdAnimLockEstimateMs) / 2f;
        return LastWindow = new(
            state.GcdCycle,
            (long)state.GcdDurationMs,
            (long)state.GcdRemainingMs,
            (long)ActionQueueWindowMs,
            (long)effectiveAnimationLockMs,
            (long)state.LatencyMs,
            (long)state.SafetyMarginMs,
            (long)state.WeaveLockBudgetMs,
            weavesThatFit,
            allowedWeaves,
            confirmedWeaves,
            submittedOgcd,
            submittedOgcd + (submittedGcd ? 1 : 0),
            Math.Max(0, remainingWeaves),
            canGcd,
            ogcdQueueOpen,
            canOgcd,
            secondHalfOpen,
            closed,
            prePullOpenMs)
        {
            PullWindowOpen = pullWindowOpen,
            ServerAckPending = serverAckPending
        };
    }

    /// <summary>?恣?嗆??湛?銝??芾??亙??芰????餈?頝氖撘?芰??拐?瘥怎?嚗????null嚗雿????勗?靘扯???文???/summary>
    private static long? PrePullOpenMsOf(in CombatFrame frame, bool pullWindowOpen)
    {
        if (pullWindowOpen || frame.Encounter.InCombat == true || FrameQuery.IsCurrentTargetInCombat(frame))
            return null;
        if (frame.Encounter.CountdownRemainingMs is not { } remaining || remaining < 0)
            return null;
        return remaining;
    }

    /// <summary>隞?雿撘ㄟ??PrePull 銝???鈭恣?嗥?????嗅?霈詨??芸??箸???/summary>
    private static bool IsPrePullAllowed(ActionIntent intent, in ExecutionWindow window)
        => intent.PrePull && window.PrePullOpenMs is not null;

    // ??????????????????????????? 撣抒恣蝥????????????????????????????
    //
    // ExecuteFrame 瘥葷銝甈∴?蝏? ??蝒 ????冽? ???? ???漱??    //
    //   1. 蝏?嚗ettle嚗?銝?撣扳?鈭斤? attempt ?典葷憭游??箇????∪蝖株恕/??/頞??    //      蝏????喟?嚗◤?雿??曄???敶葷撠梯鋡怠蝑恣蝥輸??唬蝙?剁??砍葷???喟?銝甈∴???    //   2. 蝒嚗alculateWindow嚗?GCD/?局?舐?找??? GCD ?園頧湔撖潦?    //   3. ??冽?嚗unLifecycle嚗?plan ????颲寧? + OnUpdate??    //   4. ??嚗electIntent嚗?隡?蝥找?擃雿?
    //        Forced 霂瑟?嚗? Plan嚗??典撩?嗡?銝銝芣?摰??踝?
    //        ????剜????    //        ??摰蹂蜓 Utility嚗?綽?
    //        ???芸甇餃??oE?慾嚗CD 頧砍?嗡蝙?典虜閫???局嚗?    //        ??獢?梢??踝?靘??號嚗?    //        ???舀??質?典?
    //        ??瞈瘣颱葉??Plan嚗??郊撉歹?
    //        ??High 霂瑟?嚗?撣貉? resolver ?港??????其?嚗?    //        ??Resolver ?橘?Always ??Gcd ??Ogcd ??嚗ㄟ???喃??漣嚗?    //   5. ?漱嚗ommit ??Submit嚗?蝒?⊿? ?????格? ??live 撉? ??皜豢? request ??attempt 霈啗揭??    //      蝒?芸??暹甇?虜蝑?嚗?暺歲餈?嚗?鈭文仃韐交??秤??甇Ｘ撣改?銝?fallback??    public ContractExecutionResult ExecuteFrame(in CombatFrame inputFrame, ExecutionHostState hostState, IActionExecutionHost host, IRotationCallbackHost? rotation, bool enabled, bool paused)
    {
        var burstDisabled = inputFrame.BurstDisabled || _settings?.BurstEnabled == false;
        var aoeDisabled = inputFrame.AoeDisabled || _settings?.AoeEnabled == false;
        var encounter = _settings is { EffectiveDutyMode: var dutyMode }
            ? CombatRoutineService.ApplyDutyModeOverride(inputFrame.Encounter, dutyMode)
            : inputFrame.Encounter;
        var toggled = burstDisabled != inputFrame.BurstDisabled
            || aoeDisabled != inputFrame.AoeDisabled
            || encounter != inputFrame.Encounter;
        var frame = toggled
            ? inputFrame with { BurstDisabled = burstDisabled, AoeDisabled = aoeDisabled, Encounter = encounter }
            : inputFrame;
        paused |= hostState.ActionsSuppressed;
        if (!enabled || paused || _stopped || hostState.GcdCycle != _lastGcdCycle)
        {
            _lastGcdActionId = 0;
            _lastGcdCycle = hostState.GcdCycle;
        }
        LastResult = default;
        _executingFrame = frame.Header.SampledAtMs;
        _submittedThisFrame = false;
        _diagnostics.NoteFrameStart();
        ObserveScope(in frame);
        _manualActions.Observe(frame, hostState.ManualActionsEnabled && enabled && !paused && !_stopped && rotation is not null);
        _pullWindow.Observe(in frame);
        var rawPullWindowOpen = _pullWindow.IsOpen(frame.Header.SampledAtMs);
        if (enabled && !paused && !_stopped)
            TryActivateOpener(in frame, rawPullWindowOpen);
        var pullWindowOpen = IsPullWindowOpenForFrame(in frame);
        Settle(in frame, hostState.NowMs, rotation, enabled && !paused && !_stopped);
        _priority.Queue.Expire(hostState.NowMs);
        var effectiveHostState = WithEffectiveAnimationLock(in hostState);
        LastWindow = CalculateWindow(effectiveHostState, PrePullOpenMsOf(in frame, pullWindowOpen), pullWindowOpen);
        // ?儒??蝏??銵仿???撣改???撣?+ ?砍葷?扯?蝒 + scheduler ???舅隞賢??脯?撣批??甈∪僎?芾?蝞曹?甈～?        if (frame.BurstDisabled || frame.AoeDisabled)
            _priority.Queue.CancelDisabledActions(hostState.NowMs, frame.BurstDisabled, frame.AoeDisabled);
        var packageFrame = PackageView(in frame, hostState.HoldCasts || hostState.ForceCancelCast);
        LastFrame = packageFrame;
        LastHostState = hostState;
        // 撣扳?渲蓬?????甈∪歇?交??撠勗餈?銵?銝嚗??臬葷憭???Stop / UnloadPublication /
        // ObserveScope ??detach 蝏?嚗銝??湔皞?銋 `LastFrame.Header.SampledAtMs` ??銝銝芸潦?        _lastFrameMs = packageFrame.Header.SampledAtMs;
        _diagnostics.NoteFrame(packageFrame.Header.SampledAtMs);
        RunLifecycle(in packageFrame, effectiveHostState, rotation, enabled, paused);
        // plan ?嗆??瘚?曉??冽?銋?嚗?銝撣折? plan ?航鋡急?瘣颯餈葉甇Ｘ???嚗?        // 雿蔭?曉????賭?甈∠??剁???敹銝銝芸????????～?        if (_diagnostics.Enabled)
            _diagnostics.EmitPlanTransition(_plan.ActivePlan, packageFrame.Header.SampledAtMs);
        if (!enabled || paused || _stopped)
            return LastResult;

        var castGate = new CastSubmissionGate(hostState.HoldCasts, hostState.MaxCastTimeMs, _diagnostics, hostState.NowMs, hostState.ForceCancelCast);
        var decision = SelectIntent(in frame, in packageFrame, effectiveHostState, host, rotation, castGate);
        if (decision.StopFrame || decision.Intent is not { } intent)
        {
            if (_diagnostics.Enabled)
            {
                _diagnostics.EmitPlanTransition(_plan.ActivePlan, packageFrame.Header.SampledAtMs);
                if (decision.Intent is null)
                    _diagnostics.EmitNoDecision(frame, effectiveHostState, decision.StopFrame, LastWindow, _plan.ActivePlan, _priority.Session);
            }
            return LastResult;
        }
        var result = Commit(decision, intent, in packageFrame, effectiveHostState, host, rotation, castGate);
        if (_diagnostics.Enabled)
            _diagnostics.EmitPlanTransition(_plan.ActivePlan, packageFrame.Header.SampledAtMs);
        return result;
    }

    // 撣批???喟?蝏?嚗皞摰?鈭文???擐楝敺?隞?Plan ?交??賣餈?憭梯揖 plan嚗??漣霂瑟??霈啗揭嚗?    private readonly record struct FrameDecision(
        ActionIntent? Intent,
        DecisionSource Source,
        PendingPriorityRequest? PrioritySource,
        bool StopFrame,
        IncomingMitigation? Mitigation = null,
        FrozenSubmission? FrozenAction = null,
        bool MitigationPreparation = false);

    // ?砍葷??蝑皞??喳??漱????頝臬???    private enum DecisionSource : byte
    {
        None,
        ForcedRequest,
        ManualAction,
        Utility,
        Mitigation,
        TankBusterMitigation,
        FrameworkAction,
        DutyAction,
        Plan,
        HighRequest,
        Resolver,
        Pull
    }

    private FrameDecision SelectIntent(in CombatFrame frame, in CombatFrame packageFrame, ExecutionHostState hostState,
        IActionExecutionHost host, IRotationCallbackHost? rotation, CastSubmissionGate castGate)
    {
        // ???詨??gate嚗摰嗆?敶??格?餈??恣?嗥???????恣?嗅??嗅????芰????餈?嚗?        // Forced 霂瑟??igh 霂瑟?銝挪銝?utility ?舀撘?韏瘀?銝??憭?芥?        var pullWindowOpen = IsPullWindowOpenForFrame(in frame);
        var combatRelevant = CombatRelevant(frame, pullWindowOpen);
        // 霈拐?蝏?GCD ??plan 甇仿炊?嚗??resolver ?暹瓷蝏?怎??其?"?嗆??典?嚗?銝??????        ActionIntent? deferredPlanIntent = null;

        if (TrySelectUpperLayerIntent(in frame, in packageFrame, hostState, host, rotation, castGate, out var upperDecision))
        {
            _plan.ActivePlan?.CheckStepTimeout(packageFrame, hostState.NowMs, canAct: false, preempted: true);
            return upperDecision;
        }

        _plan.ActivePlan?.CheckStepTimeout(packageFrame, hostState.NowMs, _plan.CanStepAct(hostState, LastWindow), preempted: false);

        // Plan嚗?瘣颱葉???郊撉文???詨?嗆餈?撌脫?瘣餌? plan ?喃蝙???詨?扳?憭曹?蝏抒賒?刻???        // opener ?典恣?嗆??渲◤瞈瘣鳴??恣?嗥??? combatRelevant ??false嚗? plan ?閬??撌梁?摨???        if (combatRelevant || _plan.State == PlanState.Active)
        {
            var planned = _plan.Advance(packageFrame, rotation, _callbackFrame, _epoch);
            // 甇仿炊閬?"?漱???單???GCD ?冽?"嚗扇銝?銝?韏瑕???甈⊥?瘣鳴??砍葷銝?其?嚗?            // ?砍?銝??園靚銝?漱嚗CD??瑽賬??漣霂瑟??tility ?刻◤?漱?冽雿???            if (_plan.ActivePlan is { } holdPlan && holdPlan.ConsumeCycleHoldRequest())
            {
                _plan.SetCycleHold(LastWindow.GcdCycle, holdPlan.ActivationId);
                // ?喲???喲?蝞????蝖桐??砍葷敹怎銝??剖???貊???                LastWindow = CalculateWindow(hostState, PrePullOpenMsOf(in frame, pullWindowOpen), pullWindowOpen);
                return default;
            }
            if (planned is { } plannedIntent && !castGate.Blocks(_callbackFrame, plannedIntent))
            {
                if (!ExecutionWindowGates.Allows(plannedIntent, LastWindow, planStep: true))
                {
                    // 撖??冽?啣?憿餃?鈭敹?改??踹?鋡?3 蝘?扳??腺憭勗?銝憛?摰?                    _diagnostics.NotePlanWindowBlock(_plan.ActivePlan?.PlanKey ?? string.Empty, _plan.ActivePlan?.StepKey ?? string.Empty,
                        plannedIntent.ActionKey.Value, packageFrame.Header.SampledAtMs);
                    // 甇仿炊蝏鈭??曆??漱?冽?曇?嚗?箏?銝芾??伐??箏?"蝒瘝∪?"銝?甇仿炊?函??嗆"??                    if (_diagnostics.ShouldLogPlanWindowBlock(packageFrame.Header.SampledAtMs))
                    {
                        CoreLogger.Warning($"ACR plan window-blocked: action={plannedIntent.ActionKey.Value} lane={plannedIntent.Lane} weave={plannedIntent.Weave} "
                            + $"closed={LastWindow.ClosedForCycle} ogcdOpen={LastWindow.OgcdQueueOpen} canGcd={LastWindow.CanSubmitGcd} "
                            + $"weaves={LastWindow.ConfirmedWeaveCount}+{LastWindow.SubmittedWeaveReservations}/{LastWindow.AllowedWeaves} secondHalf={LastWindow.SecondHalfOpen}");
                        if (CombatLog.IsActive)
                        {
                            CombatLog.Warning(
                                CombatLogCategory.Plan,
                                "plan.window_blocked",
                                nameof(CombatScheduler),
                                null,
                                CombatLog.Field("planKey", _plan.ActivePlan?.PlanKey ?? string.Empty),
                                CombatLog.Field("stepKey", _plan.ActivePlan?.StepKey ?? string.Empty),
                                CombatLog.Field("action", plannedIntent.ActionKey.Value),
                                CombatLog.Field("lane", plannedIntent.Lane == ActionLane.Gcd ? "Gcd" : "Ogcd"),
                                CombatLog.Field("weave", plannedIntent.Weave.ToString()),
                                CombatLog.Field("closed", LastWindow.ClosedForCycle),
                                CombatLog.Field("ogcdOpen", LastWindow.OgcdQueueOpen),
                                CombatLog.Field("canGcd", LastWindow.CanSubmitGcd),
                                CombatLog.Field("confirmedWeaves", LastWindow.ConfirmedWeaveCount),
                                CombatLog.Field("submittedWeaves", LastWindow.SubmittedWeaveReservations),
                                CombatLog.Field("allowedWeaves", LastWindow.AllowedWeaves),
                                CombatLog.Field("secondHalf", LastWindow.SecondHalfOpen));
                        }
                    }
                    // oGCD 甇仿炊鋡急?塚???GCD 撌脰???蝒嚗迨?嗥??瑽賢?銝?0嚗??曇??賒 GCD lane??                    if (plannedIntent.Lane == ActionLane.Gcd || !LastWindow.CanSubmitGcd)
                        return default;
                }
                else
                {
                    // GCD 隡?嚗?銝撣?GCD 撌脩?餈??????銝甇交"??蝵桀停??嚗sap嚗? oGCD ?塚??悟 GCD lane ?箸???                    // ?亙??扯? oGCD嚗???函??撖潸?????GCD 撱嗉?韏瑁蓮??                    // 霈拐??芷◇撱嗡?撣改?resolver ?曇?芰???GCD嚗甇仿炊?賒隞??漱??                    if (ShouldLetGcdGoFirst(plannedIntent))
                        deferredPlanIntent = plannedIntent;
                    else
                        return new(plannedIntent, DecisionSource.Plan, null, false);
                }
            }
            // 甇仿炊??餈? Wait嚗??芾◤靚嚗?plan ???甇乓?桀鈭?`eligible`嚗?            // 憯唳?鈭恣?嗅?蝘餌?甇仿炊?啁?撠曹?霂亙??eligible 銝箇??港???Wait ???雿??舐???餉???            else if (planned is null && _plan.ActivePlan is { State: PlanState.Active } activePlan)
            {
                // 撖??典?鈭?改???嚗?                _diagnostics.NotePlanWait(activePlan.PlanKey, activePlan.StepKey, packageFrame.Header.SampledAtMs);
                if (_diagnostics.ShouldLogPlanWait(packageFrame.Header.SampledAtMs))
                {
                    var eligible = activePlan.IsEligible(packageFrame);
                    CoreLogger.Warning($"ACR plan wait: step={activePlan.StepKey} eligible={eligible} "
                        + $"countdown={packageFrame.Encounter.CountdownRemainingMs} inCombat={packageFrame.Encounter.InCombat} "
                        + $"{DescribeStepAction(packageFrame, activePlan.StepKey)}");
                    if (CombatLog.IsActive)
                    {
                        CombatLog.Warning(
                            CombatLogCategory.Plan,
                            "plan.wait",
                            nameof(CombatScheduler),
                            null,
                            CombatLog.Field("planKey", activePlan.PlanKey),
                            CombatLog.Field("stepKey", activePlan.StepKey),
                            CombatLog.Field("eligible", eligible),
                            packageFrame.Encounter.CountdownRemainingMs.HasValue
                                ? CombatLog.Field("countdownMs", packageFrame.Encounter.CountdownRemainingMs.Value)
                                : CombatLog.FieldNull("countdownMs"),
                            packageFrame.Encounter.InCombat.HasValue
                                ? CombatLog.Field("inCombat", packageFrame.Encounter.InCombat.Value)
                                : CombatLog.FieldNull("inCombat"));
                    }
                }
            }
        }

        // High嚗?撣貉? resolver ?港??????其?嚗?嗅歇?????皛歹???        var high = _priority.Queue.Select(PriorityClass.High, LastWindow, _callbackFrame, castGate, host, hostState.NowMs, _actions);
        if (high is not null)
            return new(high.Intent, DecisionSource.HighRequest, high, false);

        // ?箏?摨?蝑??嗡???蝏剜郊撉斤?韏??歇銝?GCD 霈拐??恣?雿??臬?砍葷?漱??        if (_plan.ActivePlan is { State: PlanState.Active, AllowResolverFallback: false })
            return deferredPlanIntent is { } pending ? new(pending, DecisionSource.Plan, null, false) : default;

        if (_plan.State == PlanState.Active
            && deferredPlanIntent is null
            && !LastWindow.ClosedForCycle
            && _frameworkActionDecision is { } deferredFramework
            && LastWindow.PrePullOpenMs is not > 0)
        {
            var allowOgcd = ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, hostState);
            if (deferredFramework.SelectDeferredUtility(packageFrame, allowOgcd) is { } deferredAction
                && !castGate.Blocks(deferredAction.Intent.Kind, deferredAction.CastTimeMs, deferredAction.Intent.ActionKey, deferredAction.ActionId)
                && PrepareFrameworkAction(frame, deferredAction) is { Intent: not null } preparedDeferred)
                return preparedDeferred;
        }

        // ??望??嗅???Pull ??嚗蜓?冽?餃蝏抒賒餈?撣貉????恣?嗆??湔?勗虜閫???鈭斗撘ㄟ??憸??其???        var playable = frame.Encounter.InCombat != false || FrameQuery.IsCurrentTargetInCombat(frame) || pullWindowOpen;
        var countdownRunning = frame.Encounter.CountdownRemainingMs is >= 0;
        var outOfCombat = !playable && !countdownRunning;
        if (rotation is null)
            return TryAfterRotationDuty(in packageFrame, in hostState, castGate, out var afterRotationWithoutAcr)
                ? afterRotationWithoutAcr : default;
        if (outOfCombat && _plan.State == PlanState.Active)
            return default;
        var (intent, stopFrame) = _resolvers.Resolve(
            rotation,
            _callbackFrame,
            _epoch,
            LastWindow,
            outOfCombat: outOfCombat,
            allowProactiveAttack: _settings?.ProactiveAttackEnabled == true,
            prePullOnly: !playable && countdownRunning,
            castGate: castGate);
        if (stopFrame)
            return new(null, DecisionSource.None, null, true);
        if (intent is not null)
        {
            if (!playable && countdownRunning && !IsPrePullAllowed(intent.Value, LastWindow))
                return default;
            return new(intent, outOfCombat ? DecisionSource.Pull : DecisionSource.Resolver, null, false);
        }
        // resolver ?暹瓷蝏?其?嚗???蝏?GCD 霈拐??銝甇乩漱?箏??銝撣批??芣? GCD ?嚗瓷?◤銝Ｘ???        if (deferredPlanIntent is { } deferred)
            return new(deferred, DecisionSource.Plan, null, false);

        // ?寞?餈瑕悍?Ｙ揣???潸蕭?餃?刻??‘銝銝芾??嚗CR ?砍葷瘝⊥??舐?其??嗆?頧桀摰?
        // 銝??ACR ?儐?舀??賢???局嚗?銝瞈瘣颱葉??plan ???其?銝??瑽賬?        if (TryAfterRotationDuty(in packageFrame, in hostState, castGate, out var afterRotation))
            return afterRotation;

        return default;
    }

    private bool TryAfterRotationDuty(in CombatFrame packageFrame, in ExecutionHostState hostState,
        CastSubmissionGate castGate, out FrameDecision decision)
    {
        decision = default;
        if (_plan.State == PlanState.Active || _dutyActions is not { } dutyAfterRotation
            || LastWindow.ClosedForCycle || LastWindow.PrePullOpenMs is > 0
            || dutyAfterRotation.SelectAfterRotation(packageFrame,
                ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, hostState),
                _hasSubmittedAction, castGate) is not { } afterRotation)
            return false;
        decision = DutyDecision(afterRotation);
        return true;
    }

    private static bool AcrDeclaresSwiftcast(IRotationCallbackHost? rotation)
    {
        var entries = rotation?.ActionCatalog.Entries;
        if (entries is null)
            return false;
        for (var index = 0; index < entries.Count; index++)
            if (entries[index].CanonicalId == 7561)
                return true;
        return false;
    }

    private bool TrySelectUpperLayerIntent(in CombatFrame frame, in CombatFrame packageFrame, ExecutionHostState hostState,
        IActionExecutionHost host, IRotationCallbackHost? rotation, CastSubmissionGate castGate, out FrameDecision decision)
    {
        // Forced嚗??典撩?嗅雿?韏Ｚ?銝????嗅歇?????皛歹?嚗nterruptPlan 蝑銝??單??剜?瘣颱葉??plan??        var forced = _priority.Queue.Select(PriorityClass.Forced, LastWindow, _callbackFrame, castGate, host, hostState.NowMs, _actions);
        if (forced is not null)
        {
            if (forced.Template.InterruptionPolicy == PriorityInterruptionPolicy.InterruptPlan)
                InterruptPlan(hostState.NowMs);
            decision = new(forced.Intent, DecisionSource.ForcedRequest, forced, false);
            return true;
        }

        if (host is IManualActionExecutionHost manualHost
            && _manualActions.Select(LastWindow, hostState, manualHost, _attempts, _actions, castGate) is { } manual)
        {
            decision = new(manual.Intent, DecisionSource.ManualAction, null, false, FrozenAction: manual.Frozen);
            return true;
        }

        // 摰蹂蜓 utility嚗???撘??= 甇?虜蝑?嚗?暺歲餈?銝?蝏?resolver ??銝?銝撘窈瘙?敺銝悟憛怠??其???嚗?        if (_priority.PendingUtility is { } utility && !castGate.Blocks(_callbackFrame, utility))
        {
            decision = ExecutionWindowGates.Allows(utility, LastWindow)
                ? new(utility, DecisionSource.Utility, null, false)
                : default;
            return true;
        }

        // ?慾??蝖格甇Ｘ?湛?瞈瘣颱葉??plan ?銝?撣抒誧蝏剜餈?        var mitigation = SelectMitigation(packageFrame, hostState, rotation, castGate);
        if (mitigation.Intent is not null)
        {
            decision = mitigation;
            return true;
        }

        if (_frameworkActionDecision is { } framework && LastWindow.PrePullOpenMs is not > 0)
        {
            var allowOgcd = ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, hostState);
            var selection = framework.Select(packageFrame, allowOgcd, out var holdFrame,
                hostState.HoldCasts || hostState.ForceCancelCast, hostState.KnockbackAtMs, _hasSubmittedAction,
                suppressInterrupt: hostState.HoldInterrupt || rotation?.HasDeclaredSetting("auto-interrupt") == true,
                suppressCleanse: rotation?.HasDeclaredSetting("esuna") == true,
                urgentOnly: _plan.State == PlanState.Active,
                acrUsesSwiftcast: AcrDeclaresSwiftcast(rotation),
                cleansePartyMask: hostState.CleansePartyMask);
            if (selection is { } action && !castGate.Blocks(action.Intent.Kind, action.CastTimeMs, action.Intent.ActionKey, action.ActionId)
                && PrepareFrameworkAction(frame, action) is { Intent: not null } prepared)
            {
                decision = prepared;
                return true;
            }
            if (holdFrame)
            {
                decision = new(null, DecisionSource.FrameworkAction, null, true);
                return true;
            }
        }

        var stance = SelectTankStance(packageFrame, hostState);
        if (stance.Intent is not null)
        {
            decision = stance;
            return true;
        }

        if (_dutyActions is { } duty && !LastWindow.ClosedForCycle && LastWindow.PrePullOpenMs is not > 0
            && duty.Select(packageFrame, LastWindow.CanSubmitGcd,
                 ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, hostState), hostState.GcdRemainingMs, _hasSubmittedAction,
                 castGate: castGate) is { } dutyAction)
        {
            decision = DutyDecision(dutyAction);
            return true;
        }

        decision = default;
        return false;
    }

    private FrameDecision SelectMitigation(in CombatFrame frame, in ExecutionHostState hostState, IRotationCallbackHost? rotation,
        CastSubmissionGate castGate)
    {
        if (_mitigation is null)
            return default;

        var ogcdOpen = ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, hostState);
        var allowDuty = !LastWindow.ClosedForCycle && LastWindow.PrePullOpenMs is not > 0
            && (LastWindow.CanSubmitGcd || ogcdOpen) && _dutyActions?.IsMitigationEnabled(frame) == true;
        var allowRotation = frame.AutoMitigationEnabled && IncomingDamageMitigation.CanObserve(frame);
        var allowAoe = allowRotation && rotation?.SupportsMitigation == true && ogcdOpen;
        var allowTankBuster = allowRotation && rotation?.SupportsTankBusterMitigation == true && ogcdOpen;
        if (!allowAoe && !allowTankBuster && !allowDuty)
            return default;

        var (tankBuster, aoe, allyTankBuster) = _mitigation.Find(frame, allowAoe || allowDuty, allowTankBuster || allowDuty,
            allowDuty || rotation?.IncludePartyTankBusterTargets == true,
            allowDuty ? IncomingDamageMitigation.PhantomLeadMs : IncomingDamageMitigation.LeadMs,
            hostState.RaidwideAtMs, hostState.TankBusterAtMs,
            allowTankBuster ? IncomingDamageMitigation.TankBusterLeadMs : (allowDuty ? IncomingDamageMitigation.PhantomLeadMs : IncomingDamageMitigation.LeadMs),
            hostState.TankBusterPlayersMask,
            allowDuty ? null : _settings?.EffectiveBossModRaidwideLeadMs,
            allowDuty && !allowTankBuster ? null : _settings?.EffectiveBossModTankbusterLeadMs);
        var aoeFirst = aoe is { } party && (tankBuster is not { } personal || party.Request.ImpactAtMs < personal.Request.ImpactAtMs);
        return ResolveIncomingDamage(frame, hostState, rotation, aoeFirst ? aoe : tankBuster, allowAoe, allowTankBuster, allowDuty, castGate)
            ?? ResolveIncomingDamage(frame, hostState, rotation, aoeFirst ? tankBuster : aoe, allowAoe, allowTankBuster, allowDuty, castGate)
            ?? ResolveIncomingDamage(frame, hostState, rotation, allyTankBuster, allowAoe, allowTankBuster, allowDuty, castGate) ?? default;
    }

    private FrameDecision? ResolveIncomingDamage(in CombatFrame frame, in ExecutionHostState state, IRotationCallbackHost? rotation,
        IncomingMitigation? candidate, bool allowAoe, bool allowTankBuster, bool allowDuty, CastSubmissionGate castGate)
    {
        if (candidate is not { } incoming)
            return null;
        var request = incoming.Request;
        var tankBuster = request.TargetObjectId != 0;
        var allowRotation = tankBuster
            ? allowTankBuster && (request.TargetObjectId == frame.Player.ObjectId || rotation?.IncludePartyTankBusterTargets == true)
            : allowAoe;
        var rotationLeadMs = tankBuster ? IncomingDamageMitigation.TankBusterLeadMs : IncomingDamageMitigation.LeadMs;
        var configuredBmrLeadMs = tankBuster
            ? _settings?.EffectiveBossModTankbusterLeadMs
            : _settings?.EffectiveBossModRaidwideLeadMs;
        var effectiveRotationLeadMs = incoming.Source == (tankBuster ? MitigationHintSource.BossModTankBuster : MitigationHintSource.BossModRaidwide)
            && configuredBmrLeadMs is { } bmrLead
            ? Math.Max(rotationLeadMs, bmrLead)
            : rotationLeadMs;
        if (allowRotation && rotation is not null && request.ImpactAtMs - frame.Header.SampledAtMs <= effectiveRotationLeadMs
            && ResolveMitigation(frame, rotation, incoming, tankBuster ? DecisionSource.TankBusterMitigation : DecisionSource.Mitigation,
                castGate) is { } decision)
            return decision;
        if (allowDuty && _dutyActions?.Select(frame, LastWindow.CanSubmitGcd,
                 ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, state), state.GcdRemainingMs, _hasSubmittedAction, request,
                 castGate) is { } action)
            return DutyDecision(action, incoming);
        return null;
    }

    private static FrameDecision DutyDecision(DutyActionChoice action, IncomingMitigation? damage = null) =>
        new(action.Intent, DecisionSource.DutyAction, null, false, damage,
            new(ContractErrorCode.None, action.ActionId, action.Target) { ExpectedCastTimeMs = action.CastTimeMs });

    private FrameDecision? ResolveMitigation(in CombatFrame frame, IRotationCallbackHost rotation,
        IncomingMitigation incoming, DecisionSource source, CastSubmissionGate castGate)
    {
        var request = incoming.Request;
        var tankBuster = source == DecisionSource.TankBusterMitigation;
        var selection = tankBuster
            ? rotation.ResolveTankBusterMitigation(_callbackFrame, request, _epoch)
            : rotation.ResolveMitigation(_callbackFrame, request, _epoch);
        if (selection is not { } action)
        {
            _mitigation?.LogSkip(frame.Header.SampledAtMs, "rotation_declined", request.EnemyActionId, request.TargetObjectId);
            return null;
        }

        if (!rotation.ActionCatalog.TryGetEntry(action.ActionKey, out var entry) || entry.Kind != ActionKind.Ogcd)
        {
            _mitigation?.LogSkip(frame.Header.SampledAtMs, "not_ogcd", request.EnemyActionId, request.TargetObjectId);
            return null;
        }
        var ready = entry.TargetCompatibility == ActionTargetCompatibility.Friendly && action.Target.Kind == ActionTargetKind.ObjectId
            ? FrameQuery.ActionReadyForExplicitTarget(frame, action.ActionKey)
            : FrameQuery.ActionReady(frame, action.ActionKey);
        if (!ready)
        {
            _mitigation?.LogSkip(frame.Header.SampledAtMs, "not_ready", request.EnemyActionId, request.TargetObjectId);
            return null;
        }
        var intent = new ActionIntent(action.ActionKey, ActionKind.Ogcd, ActionLane.Ogcd, action.Target,
            DeadlineMs: IncomingDamageMitigation.Deadline(request),
            Source: tankBuster ? "tank-buster-mitigation" : "mitigation");
        if (castGate.Blocks(_callbackFrame, intent))
        {
            _mitigation?.LogSkip(frame.Header.SampledAtMs, "cast_gate", request.EnemyActionId, request.TargetObjectId);
            return null;
        }
        return new(intent, source, null, false, incoming, MitigationPreparation: action.IsPreparation);
    }

    private FrameDecision SelectTankStance(in CombatFrame frame, in ExecutionHostState state) =>
        ExecutionWindowGates.AllowsFrameworkOgcd(LastWindow, state, allowPrePull: true)
        && _frameworkActionDecision?.SelectTankStance(frame) is { } action
            ? PrepareFrameworkAction(frame, action) : default;

    private FrameDecision PrepareFrameworkAction(in CombatFrame frame, in FrameworkActionChoice action)
    {
        if (_attempts.HasSubmittedAction(action.ActionId)
            || (action.Target ?? ActionTargetResolver.Resolve(frame, action.Intent.Target).Target) is not { } target)
            return default;
        return new(action.Intent, DecisionSource.FrameworkAction, null, false,
            FrozenAction: new(ContractErrorCode.None, action.ActionId, target) { ExpectedCastTimeMs = action.CastTimeMs });
    }

    // 餈?甇亥砲銝砲蝏?GCD 霈拐?嚗???oGCD????蝵桀停??嚗撣?GCD 撌脩??賭漱?箏嚗???蝒銝?冽?餈瓷?漱餈???    // ?∩辣??`CanSubmitGcd`??撌脩????砍?歇?漱餈?GCD"??餈瓷餈?????銝支辣鈭蝞??颱???    private bool ShouldLetGcdGoFirst(ActionIntent intent)
        => intent.Lane != ActionLane.Gcd
            && intent.Weave == WeaveTiming.Asap
            && LastWindow.CanSubmitGcd;

    // ?漱銝?鈭文???嚗??漣霂瑟?霈啗揭 ??plan ?刻?/憭梯揖 ??fire-and-forget 敶葷蝖株恕??    private ContractExecutionResult Commit(FrameDecision decision, ActionIntent intent, in CombatFrame packageFrame, ExecutionHostState hostState,
        IActionExecutionHost host, IRotationCallbackHost? rotation, CastSubmissionGate castGate)
    {
        // ?犖?鈭蝑?no-decision ?銝?撌脩??賒憭?"隞????啗絲蝞?        _diagnostics.NoteCommitSuccess();
        if (decision.PrioritySource is { } priority)
            _priority.Queue.RecordSelected(priority, hostState.NowMs);
        LastResult = Submit(intent, in packageFrame, hostState, host, rotation, decision, castGate, out var castDeferred);
        if (castDeferred)
            return LastResult;
        if (decision.Mitigation is { } mitigation)
            _mitigation?.Record(mitigation.Request, LastResult.AttemptId, hostState.NowMs, decision.MitigationPreparation);
        if (decision.Source == DecisionSource.FrameworkAction && !LastResult.Succeeded)
            _frameworkActionDecision?.NoteFailure(intent.ActionKey, hostState.NowMs);
        if (decision.Source == DecisionSource.DutyAction && !LastResult.Succeeded && decision.FrozenAction is { } dutyAction)
            _dutyActions?.NoteFailure(dutyAction.ActualId, hostState.NowMs);
        if (decision.PrioritySource is { } source)
        {
            if (LastResult.Succeeded)
            {
                _priority.Queue.BindAttempt(LastResult.AttemptId!.Value, source.Id);
                _priority.Queue.RecordSubmitted(source, hostState.NowMs);
                _priority.Queue.Remove(source.Id);
            }
            else
                _priority.Queue.Terminal(source.Id, PriorityRequestHistoryState.ValidationBlocked, LastResult.ErrorCode, hostState.NowMs);
        }
        if (decision.Source == DecisionSource.Utility)
            _priority.PendingUtility = null;
        // 隞?Plan ?交???鈭文?擐?瞈瘣颱葉??plan嚗???attempt嚗撩?嗉窈瘙?摰蹂蜓 utility/閫??其?嚗銝?刻?摰?銝憭梯揖摰?        if (decision.Source == DecisionSource.Plan)
        {
            if (!LastResult.Succeeded)
                _plan.ActivePlan?.Fail(PlanCoordinator.MapAbort(LastResult.ErrorCode), hostState.NowMs, intent.Kind);
            else
                _plan.ActivePlan?.Bind(LastResult.AttemptId!.Value, hostState.NowMs);
        }
        // ?踹? ValidateLive 憭梯揖?銵?隞嗅紡?港???瘜??交?鈭方◤??        if (!LastResult.Succeeded && rotation is not null)
            rotation.OnSubmissionFailed(intent.ActionKey, LastResult.ErrorCode, packageFrame);
        // fire-and-forget嚗?鈭斗???撣抒＆霈歹?銝?敺??∪??嚗lan 撌脣?銵?摰????葷 Observe 甇亥?嚗?        // weave 憸?蝡頧砌蛹撌脩＆霈歹?????隞?函?葡銵?嚗?        if (LastResult.Succeeded && intent.ConfirmPolicy == ConfirmPolicy.FireAndForget)
        {
            _settleAtMs = hostState.NowMs;
            _attempts.ConfirmNow(LastResult.AttemptId!.Value, _onAttemptTransition, hostState.NowMs);
            _plan.ActivePlan?.Observe(_attempts.Attempts, hostState.NowMs);
        }
        return LastResult;
    }

    private ContractExecutionResult Submit(ActionIntent intent, in CombatFrame frame, ExecutionHostState state, IActionExecutionHost host,
        IRotationCallbackHost? rotation, FrameDecision decision, CastSubmissionGate castGate, out bool castDeferred)
    {
        castDeferred = false;
        // 霂瑟??典靚??哨??迨 host ?銋??賢?? frame ?絲蝚砌?甈⊥虜?窈瘙?        if (_executingFrame != frame.Header.SampledAtMs || _submittedThisFrame)
            return Fail(ContractErrorCode.WindowUnavailable, intent);
        var manual = decision.Source == DecisionSource.ManualAction || decision.PrioritySource?.IsCustomHotkey == true;
        var toggleRejection = manual ? ContractErrorCode.None : CombatActionToggleGate.RejectionReason(frame, intent, rotation?.ActionCatalog);
        if (toggleRejection != ContractErrorCode.None)
            return Fail(toggleRejection, intent);

        var pullWindowOpen = IsPullWindowOpenForFrame(in frame);
        var currentWindow = CalculateWindow(state, PrePullOpenMsOf(in frame, pullWindowOpen), pullWindowOpen);
        if (intent.DeadlineMs is { } deadline && state.NowMs > deadline)
            return Fail(ContractErrorCode.DeadlineExpired, intent);
        var allowed = decision.Source switch
        {
            DecisionSource.ManualAction => ManualActionQueue.Allows(intent, currentWindow, state),
            DecisionSource.FrameworkAction or DecisionSource.DutyAction or DecisionSource.Mitigation or DecisionSource.TankBusterMitigation
                => ExecutionWindowGates.AllowsFrameworkAction(intent, currentWindow, state),
            _ => ExecutionWindowGates.Allows(intent, currentWindow, decision.Source == DecisionSource.Plan)
        };
        if (!allowed)
            return Fail(ContractErrorCode.WindowUnavailable, intent);
        var frozen = decision.FrozenAction ?? decision.PrioritySource?.Frozen ?? host.Freeze(intent, frame);
        if (frozen.ErrorCode != ContractErrorCode.None || frozen.Target is null)
            return Fail(frozen.ErrorCode, intent);
        // 隡?霂瑟?????砍??嗆?賣???漱?典?蝖株恕頞?梁敶?霂餅?園??        var castTimeMs = decision.FrozenAction?.ExpectedCastTimeMs;
        if (decision.PrioritySource is not null || castGate.IsRestricted)
            castTimeMs ??= _actions?.GetCastTimeMs(frozen.ActualId);
        if (decision.PrioritySource?.IsCustomHotkey == true)
            castTimeMs ??= decision.PrioritySource.Frozen.ExpectedCastTimeMs;
        if (castGate.IsRestricted && castGate.Blocks(intent.Kind,
            castTimeMs ?? FrameQuery.Action(_callbackFrame, intent.ActionKey)?.CastTimeMs, intent.ActionKey, frozen.ActualId))
        {
            castDeferred = true;
            return default;
        }
        // ?餌????????賢??賂??芾澈????航撌脣?銝粹??隡文拿??Ｘ???        var preparationOnly = decision.Source == DecisionSource.Pull && _settings?.ProactiveAttackEnabled != true;
        if (!manual && (frame.AoeDisabled || preparationOnly))
        {
            var rejection = CombatActionToggleGate.RejectionReason(frame, intent, rotation?.ActionCatalog, frozen.ActualId, preparationOnly);
            if (rejection != ContractErrorCode.None)
                return Fail(rejection, intent);
        }
        // ????靚??撌脣??園?霂??銝?冽??其?蝏抒賒?隞雿?
        // ?芸?銋?桐??冽?鈭日畾萇? ValidateLive 憭嚗迤撣賊??嗡?鈭抒???霂?臭??剁???        var liveError = decision.Source == DecisionSource.ManualAction
            ? ContractErrorCode.None
            : host.ValidateLive(intent, frozen.ActualId, frozen.Target.Value);
        if (liveError != ContractErrorCode.None)
            return Fail(liveError, intent);
        _submittedThisFrame = true;
        if (!host.Request(intent, frozen.ActualId, frozen.Target.Value))
            return Fail(ContractErrorCode.RequestNotAccepted, intent);

        if (intent.Lane == ActionLane.Gcd)
        {
            _settleAtMs = frame.Header.SampledAtMs;
            _settleRotation = rotation;
            _settleFrame = frame;
            _settleDeliver = true;
            _attempts.CancelSubmittedGcds(_onAttemptTransition, _settleAtMs);
            _plan.ActivePlan?.Observe(_attempts.Attempts, state.NowMs);
            _lastGcdActionId = frozen.ActualId;
            _lastGcdCycle = state.GcdCycle;
        }

        var id = new AttemptId(_epoch, _attempts.NextSequence());
        RecordPendingAnimationLock(id, intent.Lane, frozen.ActualId, frozen.ExpectedCastTimeMs, in state);
        ulong maxBoundary = 0;
        ulong ordinal0 = 0, ordinal1 = 0, ordinal2 = 0, ordinal3 = 0, otherMax = 0;
        var frameEvents = frame.Events.Events.Span;
        for (var i = 0; i < frameEvents.Length; i++)
        {
            ref readonly var ev = ref frameEvents[i];
            if (ev.SourceSequence > maxBoundary)
                maxBoundary = ev.SourceSequence;
            switch (ev.SourceOrdinal)
            {
                case 0:
                    if (ev.SourceSequence > ordinal0) ordinal0 = ev.SourceSequence;
                    break;
                case 1:
                    if (ev.SourceSequence > ordinal1) ordinal1 = ev.SourceSequence;
                    break;
                case 2:
                    if (ev.SourceSequence > ordinal2) ordinal2 = ev.SourceSequence;
                    break;
                case 3:
                    if (ev.SourceSequence > ordinal3) ordinal3 = ev.SourceSequence;
                    break;
                default:
                    if (ev.SourceSequence > otherMax) otherMax = ev.SourceSequence;
                    break;
            }
        }
        var boundaries = new AttemptSequenceBoundaries(true, ordinal0, ordinal1, ordinal2, ordinal3, otherMax, maxBoundary);
        var confirmPolicy = intent.ConfirmPolicy == ConfirmPolicy.AwaitServer
            && ActionConfirmationRules.ShouldConfirmOnLocalDispatch(frozen.ActualId)
            ? ConfirmPolicy.LocalDispatch
            : intent.ConfirmPolicy;
        // attempt ?芯???摰??笆鞊?ID嚗?蝵桃?瓷??蝏凋?隞嗅???        ulong? targetObjectId = frozen.Target.Value.Kind == ResolvedActionTargetKind.ObjectId
            ? frozen.Target.Value.ObjectId
            : null;
        // ?圈?格???摰??亦???銝撟嗉扇韐佗?ObjectId ?格?瘝⊥?雿蔭嚗 null??        var resolvedCastTimeMs = castTimeMs ?? frozen.ExpectedCastTimeMs;
        var expiresAt = state.NowMs + AttemptWindowMs(intent.Kind) + resolvedCastTimeMs;
        var attempt = new ActionAttempt(id, state.ActorId, intent.ActionKey, intent.Kind, frozen.ActualId, intent.Lane, targetObjectId, (long)maxBoundary, expiresAt, ActionAttemptState.Submitted, state.GcdCycle, intent.Source)
        {
            TargetLocationYalms = frozen.Target.Value.Kind == ResolvedActionTargetKind.Location ? frozen.Target.Value.Location : null,
            // ?漱?嗅嚗CD 憸??洵鈭葵??斗閬?"?漱銋?"蝞?閫?`AttemptLedger.Summarize`??            SubmittedAtMs = state.NowMs,
            ConfirmPolicy = confirmPolicy,
            ExpectedCastTimeMs = resolvedCastTimeMs
        };
        _attempts.Add(attempt, boundaries);
        // ?扯??霈啣? Submitted 韏瑞?嗆?        _attempts.RecordSubmitted(attempt, state.NowMs);
        // 摰?雿??憭??蓮?銝靘嚗?甇方?銝銵???嚗???圈???鈭雿???GCD 2.5 蝘?銝???        if (_diagnostics.Enabled)
        {
            _diagnostics.RecordSubmitted(id.Epoch, id.Sequence);
            _diagnostics.NoteSubmitOk(intent, frozen.ActualId, state, state.NowMs);
            if (decision.Mitigation is { } mitigation)
                _diagnostics.NoteMitigation(intent.ActionKey, frozen.ActualId, mitigation, decision.MitigationPreparation, state.NowMs);
            CoreLogger.Info($"ACR submit ok: action={intent.ActionKey.Value} id={frozen.ActualId} kind={intent.Kind} lane={intent.Lane} weave={intent.Weave} target={DescribeTarget(frozen.Target.Value)} source={intent.Source} cycle={state.GcdCycle} gcdRemain={state.GcdRemainingMs:F0} attempt={id.Epoch}:{id.Sequence} confirm={confirmPolicy}");
        }
        if (CombatLog.IsActive)
        {
            EmitSubmitOkCombatLog(intent, frozen.ActualId, frozen.Target.Value, in state, id, decision.Source, confirmPolicy);
            if (decision.Mitigation is { } mit)
            {
                CombatLog.Info(
                    CombatLogCategory.Req,
                    "req.mit.trigger",
                    nameof(CombatScheduler),
                    null,
                    CombatLog.Field("action", intent.ActionKey.Value),
                    CombatLog.Field("actionId", frozen.ActualId),
                    CombatLog.Field("hintSource", MitigationHintSourceName(mit.Source)),
                    CombatLog.Field("enemyActionId", mit.Request.EnemyActionId),
                    CombatLog.Field("casterId", mit.Request.CasterObjectId),
                    CombatLog.Field("targetId", mit.Request.TargetObjectId),
                    CombatLog.Field("impactAtMs", mit.Request.ImpactAtMs),
                    CombatLog.Field("leadMs", mit.Request.ImpactAtMs - frame.Header.SampledAtMs),
                    CombatLog.Field("isPreparation", decision.MitigationPreparation));
            }
        }
        Deliver(rotation, in frame, attempt, true);
        return ContractExecutionResult.Submitted(id);
    }

    // ?格??敹”蝷綽?撖寡情?格???id嚗?蝵桃???嚗舅雿??堆????瑕銝銝脫筑?孵憯堆???    private static string DescribeTarget(in ResolvedActionTarget target) => target.Kind == ResolvedActionTargetKind.ObjectId
        ? $"object:{target.ObjectId}"
        : $"location:{target.Location.X:F2},{target.Location.Y:F2},{target.Location.Z:F2}";

    // 甇仿炊?典葷???其??嗆?靘?plan ???甇????剔??    // 甇仿炊?桃漲摰蛹 `"{摨}.{?其??徐"`嚗? `01.windbite`嚗???銝?`.` ??其??格銵具?    // 餈?航??凋噶?抬?銝霂凋?憟漲嚗銝撠勗?摰嚗????輸??⊿▲?踴?    private static string DescribeStepAction(in CombatFrame frame, string stepKey)
    {
        var separator = stepKey.IndexOf('.');
        var actionKey = separator >= 0 ? stepKey[(separator + 1)..] : stepKey;
        var states = frame.ActionStates.Span;
        for (var i = 0; i < states.Length; i++)
        {
            if (!string.Equals(states[i].ActionKey.Value, actionKey, StringComparison.OrdinalIgnoreCase))
                continue;
            var state = states[i];
            return $"action={state.ActionKey.Value} avail={state.Availability} usable={state.IsUsable} unlocked={state.IsUnlocked} "
                + $"offCd={state.IsOffCooldown} resource={state.IsResourceSufficient} cdRemain={state.CooldownRemainingMs} resolvedId={state.ResolvedId}";
        }
        return $"action=<none matching '{actionKey}' among {states.Length}>";
    }

    // 蝏?嚗?隞嗅??+ 頞嚗???雿蝏?OnAttemptTransition嚗?plan 閫?????    private void Settle(in CombatFrame frame, long nowMs, IRotationCallbackHost? rotation, bool deliver)
    {
        _settleAtMs = frame.Header.SampledAtMs;
        _settleRotation = rotation;
        _settleFrame = frame;
        _settleDeliver = deliver;
        _attempts.Correlate(frame.Events, _epoch, _onAttemptTransition, IsServerActionEffectAvailable, _onAttemptLocallyDispatched);
        // ?/?舀偌瘝⊥??其?鈭辣嚗???瑁撌梁?憭?瓷?絲頧砂?????颱?"?銝霂??        _attempts.ConfirmItems(frame, _onAttemptTransition);
        _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
        var combatEnded = _observedInCombat
            && frame.Encounter.InCombat == false
            && frame.Encounter.CountdownRemainingMs is not >= 0;
        if (frame.Encounter.InCombat == true)
            _observedInCombat = true;
        else if (combatEnded)
            _observedInCombat = false;
        // ?拙振甇颱滿?楊?箄粉?暹??望??嗅偏?塚??券??芰＆霈斤? attempt ????蝡?????蝏?銝?Cancelled??        if (frame.Player.IsDead == true || frame.Encounter.IsBetweenAreas == true || combatEnded)
        {
            _attempts.CancelSubmitted(_onAttemptTransition, _settleAtMs);
            _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
        }
        _attempts.Expire(nowMs, _onAttemptTransition);
        _plan.ActivePlan?.Observe(_attempts.Attempts, nowMs);
    }

    // detach ?箸??_lastFrameMs ?? default(CombatFrame)嚗?霂銵???CutoffMs ?嗅????    private void BeginDetachedSettlement()
    {
        _settleAtMs = _lastFrameMs;
        _settleRotation = null;
        _settleFrame = null;
        _settleDeliver = false;
    }

    private void OnAttemptLocallyDispatched(ActionAttempt attempt, long dispatchedAtMs)
    {
        if (attempt.Id == _pendingLockAttemptId && dispatchedAtMs < _pendingLockStartMs)
        {
            var duration = _pendingLockUntilMs - _pendingLockStartMs;
            _pendingLockStartMs = dispatchedAtMs;
            _pendingLockUntilMs = dispatchedAtMs + duration;
        }
    }

    // attempt 蝏????臭??剁?憿箏??喟???祗銋?嚗窈瘙?摰?蝞???憭梯揖霅血? ???扯?? ??霂 ???儒鈭辣??    private void OnAttemptTransition(int index, ActionAttemptState state, ContractErrorCode evidence)
    {
        var attempt = _attempts.Attempts[index];
        if (attempt.Id == _pendingLockAttemptId)
        {
            if (state is ActionAttemptState.Rejected or ActionAttemptState.TimedOut or ActionAttemptState.Cancelled)
                ClearPendingAnimationLock();
            else if (state == ActionAttemptState.Confirmed && _settleAtMs < _pendingLockStartMs)
            {
                var duration = _pendingLockUntilMs - _pendingLockStartMs;
                _pendingLockStartMs = _settleAtMs;
                _pendingLockUntilMs = _settleAtMs + duration;
            }
        }
        var requestId = _priority.Queue.TakeBound(attempt.Id);
        if (requestId is { } bound)
        {
            _priority.Queue.RecordAttemptTerminal(bound, state, _settleAtMs);
            _attempts.BindTerminalRequest(attempt.Id, state, bound, _settleAtMs);
        }
        if (state == ActionAttemptState.Confirmed)
            _mitigation?.Confirm(attempt.Id, _settleAtMs);
        // ??冽?蝏?頞 = 霂交活?其?憭梯揖嚗扇霅血??亙?嚗?交?嚗???撌脤??橘??砍葷/?賒撣抒??喟?蝞∠瑪?臬??喟???        if (state is ActionAttemptState.Rejected or ActionAttemptState.TimedOut)
        {
            _mitigation?.Reject(attempt.Id, _settleAtMs);
            if (FrameworkActionDecision.OwnsKey(attempt.ActionKey))
                _frameworkActionDecision?.NoteFailure(attempt.ActionKey, _settleAtMs);
            if (DutyActionAutomation.OwnsKey(attempt.ActionKey))
                _dutyActions?.NoteFailure(attempt.ActualId, _settleAtMs);
            CoreLogger.Warning($"Combat action attempt {state}: action={attempt.ActualId} key={attempt.ActionKey.Value} source={attempt.Source} evidence={evidence}{DescribeAttemptRecast(attempt)}");
        }
        if (_diagnostics.Enabled)
            _diagnostics.RecordAttemptState(state, attempt.Id.Sequence);
        if (CombatLog.IsActive)
        {
            var level = state is ActionAttemptState.Rejected or ActionAttemptState.TimedOut
                ? CombatLogLevel.Warning
                : state == ActionAttemptState.Cancelled
                    ? CombatLogLevel.Info
                    : CombatLogLevel.Debug;
            CombatLog.Write(
                level,
                CombatLogCategory.Sched,
                "sched.attempt",
                nameof(CombatScheduler),
                null,
                CombatLog.Field("state", AttemptStateName(state)),
                CombatLog.Field("action", attempt.ActionKey.Value),
                CombatLog.Field("actionId", attempt.ActualId),
                CombatLog.Field("source", attempt.Source),
                CombatLog.Field("evidence", evidence.ToString()),
                CombatLog.Field("attemptEpoch", attempt.Id.Epoch),
                CombatLog.Field("attemptSeq", attempt.Id.Sequence),
                attempt.TargetObjectId.HasValue
                    ? CombatLog.Field("targetId", attempt.TargetObjectId.Value)
                    : CombatLog.FieldNull("targetId"));
        }
        if (_settleFrame is { } settleFrame)
            Deliver(_settleRotation, settleFrame, attempt, _settleDeliver);
    }

    // 頞/鋡急?霂颲憭?嗆??典??梢?嚗雿?> 0嚗秩?雿＆摰銵?雿?唾??唬?隞塚?銝憭銝剛秩?雿鋡急??∠垢?扯???    private string DescribeAttemptRecast(ActionAttempt attempt)
    {
        if (_settleFrame is not { } frame)
            return string.Empty;
        var states = frame.ActionStates.Span;
        for (var i = 0; i < states.Length; i++)
        {
            if (!string.Equals(states[i].ActionKey.Value, attempt.ActionKey.Value, StringComparison.Ordinal))
                continue;
            var state = states[i];
            return $" recastRemaining={state.CooldownRemainingMs} offCooldown={state.IsOffCooldown} usable={state.IsUsable}";
        }
        return " recast=<unsampled>";
    }

    private void ObserveScope(in CombatFrame frame)
    {
        var runtimeChanged = _observedRuntimeSession is { } runtime && runtime != frame.Header.RuntimeSessionId;
        var territoryChanged = _observedTerritory is { } territory && territory != frame.Header.TerritoryId;
        var currentJob = frame.Player.JobId;
        var jobChanged = _observedJob is { } job && currentJob is { } nextJob && job != nextJob;
        if (runtimeChanged || territoryChanged || jobChanged)
        {
            CancelPlan(runtimeChanged ? PlanCancellationReason.RuntimeSessionChanged : PlanCancellationReason.TerritoryChanged, frame.Header.SampledAtMs);
            BeginDetachedSettlement();
            _attempts.CancelSubmitted(_onAttemptTransition, _settleAtMs);
            _priority.ClearQueue(PriorityRequestHistoryState.Cancelled, ContractErrorCode.StaleSession, frame.Header.SampledAtMs);
            _priority.PendingUtility = null;
            _plan.ClearOpenerDedup();
            _mitigation?.Reset();
            _frameworkActionDecision?.Reset();
            _dutyActions?.Reset();
            // ??scope 銋?撘?芰????摨?銝?撘?恣?嗡??航?銝撘??撽砌?撘????            _pullWindow.Reset();
            _observedInCombat = false;
            ClearPendingAnimationLock();
            _diagnostics.ResetGates();
            // ??scope 隡?瘨?plan??蝛箔??漣霂瑟???甇Ｗ??attempt嚗扇銝??Info ????            if (_diagnostics.Enabled)
                CoreLogger.Info($"ACR scope: runtime={frame.Header.RuntimeSessionId} territory={frame.Header.TerritoryId} job={currentJob} changed[runtime:{runtimeChanged} territory:{territoryChanged} job:{jobChanged}]");
            if (CombatLog.IsActive)
            {
                CombatLog.Info(
                    CombatLogCategory.Combat,
                    "combat.scope",
                    nameof(CombatScheduler),
                    null,
                    CombatLog.Field("runtimeSessionId", frame.Header.RuntimeSessionId),
                    CombatLog.Field("territoryId", frame.Header.TerritoryId),
                    currentJob.HasValue ? CombatLog.Field("job", currentJob.Value.ToString()) : CombatLog.FieldNull("job"),
                    CombatLog.Field("runtimeChanged", runtimeChanged),
                    CombatLog.Field("territoryChanged", territoryChanged),
                    CombatLog.Field("jobChanged", jobChanged));
            }
        }
        _observedRuntimeSession = frame.Header.RuntimeSessionId;
        _observedTerritory = frame.Header.TerritoryId;
        _observedJob = currentJob;
    }

    // ???詨?改??拙振??????恣?嗅???撘?芰??????亦??拙振???嗆窒?典??銵祗銋?    private static bool CombatRelevant(in CombatFrame frame, bool pullWindowOpen) =>
        frame.Encounter.InCombat != false
        || FrameQuery.IsCurrentTargetInCombat(frame)
        || frame.Encounter.CountdownRemainingMs is >= 0
        || pullWindowOpen;

    private bool IsPullWindowOpenForFrame(in CombatFrame frame) =>
        _pullWindow.IsOpen(frame.Header.SampledAtMs)
        && !(frame.Encounter.CountdownRemainingMs is > 0 && _plan.IsCountdownOpenerActive);

    private void TryActivateOpener(in CombatFrame frame, bool pullWindowOpen)
    {
        var (activatedKey, policy, alreadyActivated) = _plan.TryActivateOpener(frame, pullWindowOpen);
        if (activatedKey is not null)
        {
            if (_diagnostics.Enabled)
                CoreLogger.Info($"ACR opener: activated plan={activatedKey} policy={policy} territory={frame.Header.TerritoryId} runtime={frame.Header.RuntimeSessionId}");
            if (CombatLog.IsActive)
            {
                CombatLog.Info(
                    CombatLogCategory.Sched,
                    "sched.opener",
                    nameof(CombatScheduler),
                    null,
                    CombatLog.Field("outcome", "activated"),
                    CombatLog.Field("plan", activatedKey),
                    CombatLog.Field("policy", policy?.ToString() ?? string.Empty),
                    CombatLog.Field("territoryId", frame.Header.TerritoryId));
            }
            return;
        }
        if (policy is null || alreadyActivated) return;

        // ?恣?嗆???撘憪歇??嚗??游?瘝⊥?憯唳?撖孵? policy ??opener嚗?        // 雿???policy ?瓷?嚗”?唬?"?嗆餈瓷???詨???        if (_diagnostics.ShouldLogOpenerMiss((int)policy.Value))
        {
            CoreLogger.Info($"ACR opener: no opener plan declared for policy={policy} territory={frame.Header.TerritoryId}");
            if (CombatLog.IsActive)
            {
                CombatLog.Info(
                    CombatLogCategory.Sched,
                    "sched.opener",
                    nameof(CombatScheduler),
                    null,
                    CombatLog.Field("outcome", "missing"),
                    CombatLog.Field("policy", policy.Value.ToString()),
                    CombatLog.Field("territoryId", frame.Header.TerritoryId));
            }
        }
    }

    // ?儒撣扯???= ??撣?+ 敶?蝒 + scheduler ???舅隞賢??莎?resolver/plan/command/lifecycle ??瘥葷?梁銝甈⊥???    // ?扯?鈭辣??賢???砍葷蝒霈∠???Correlate ?嗆挾嚗?甇斗蝒瘝輻銝?撣批潘??撌脣??怠?霈啣???柴?    private CombatFrame PackageView(in CombatFrame frame, bool holdCasts = false)
    {
        var view = frame with
        {
            BurstDisabled = frame.BurstDisabled || _settings?.BurstEnabled == false,
            AoeDisabled = frame.AoeDisabled || _settings?.AoeEnabled == false,
            ExecutionWindow = LastWindow,
            AutoMitigationEnabled = _settings?.AutoMitigation ?? frame.AutoMitigationEnabled,
            ExecutionHistory = _attempts.Snapshot(),
            PriorityRequestHistory = _priority.Queue.Snapshot(),
            HoldCasts = holdCasts || frame.HoldCasts
        };
        // 撠勗?瑟?梁閫嚗???靘批?靚?典?嚗???潸?蝞晞?        _callbackFrame.Update(in view, holdCasts);
        return view;
    }

    private CombatFrame ApplyActionToggles(in CombatFrame frame)
    {
        var burstDisabled = frame.BurstDisabled || _settings?.BurstEnabled == false;
        var aoeDisabled = frame.AoeDisabled || _settings?.AoeEnabled == false;
        return burstDisabled == frame.BurstDisabled && aoeDisabled == frame.AoeDisabled
            ? frame
            : frame with { BurstDisabled = burstDisabled, AoeDisabled = aoeDisabled };
    }

    // plan ????颲寧? + OnUpdate嚗nabled 銝??/?迫?嗆?撣扯??剁?銝?血??銝剜??喉???    private void RunLifecycle(in CombatFrame packageFrame, ExecutionHostState hostState, IRotationCallbackHost? rotation, bool enabled, bool paused)
    {
        if (!enabled || paused || _stopped)
            return;
        _plan.ActivePlan?.Initialize(packageFrame, hostState.NowMs);
        // ?恣?嗉?瘚??刻器???????恣?嗡?霈拇??opener 蝏?嚗?蝞?霂亙?憭銝撣扼?        _plan.ObserveCountdown(packageFrame, hostState.NowMs);
        // ?典??芣迫?園?函??賢???伐?甇仿炊頞憸?撱嗅??啁＆霈斗鋡思?撅蝑??霈∠???        _plan.ActivePlan?.CheckDeadline(hostState.NowMs);
        if (rotation == null)
            return;
        try { rotation.OnUpdate(_callbackFrame, _epoch); }
        catch (Exception exception)
        {
            _diagnostics.RecordLifecycleError(exception.GetType().Name);
            _diagnostics.EmitLifecycleFault("OnUpdate", exception, hostState.NowMs);
        }
    }

    private void Deliver(IRotationCallbackHost? rotation, in CombatFrame frame, ActionAttempt attempt, bool deliver)
    {
        if (!deliver || rotation == null) return;
        // ??賢???砍葷 PackageView 銋?嚗ettle ?嗆挾嚗??隞亥???閫?瑟?餈?撣抒??瑕???        PackageView(in frame);
        try { rotation.OnExecutionEvent(new(ExecutionEventKind.AttemptTransition, attempt.Id, attempt.State, string.Empty, ContractErrorCode.None), _callbackFrame); }
        catch (Exception exception)
        {
            _diagnostics.RecordExecutionEventError(exception.GetType().Name);
            _diagnostics.EmitExecutionEventFault(attempt.ActionKey.Value, exception, frame.Header.SampledAtMs);
        }
    }

    private static long AttemptWindowMs(ActionKind kind) => kind is ActionKind.Item or ActionKind.Potion ? ItemAttemptWindowMs : ActionAttemptWindowMs;

    private ContractExecutionResult Fail(ContractErrorCode code, ActionIntent intent)
    {
        if (_diagnostics.Enabled)
        {
            _diagnostics.RecordSubmitError(code, intent.ActionKey.Value, intent.Source);
            _diagnostics.EmitSubmitFailure(code, intent, LastFrame, LastWindow);
        }
        return ContractExecutionResult.Error(code);
    }

    private static void ValidateUnique(IEnumerable<string> names, string kind)
    {
        var values = names.ToArray();
        if (values.Any(string.IsNullOrWhiteSpace) || values.Distinct(StringComparer.Ordinal).Count() != values.Length)
            throw new ArgumentException($"Duplicate or empty {kind}.");
    }

    private void ClearPendingAnimationLock()
    {
        _pendingLockAttemptId = default;
        _pendingLockStartMs = 0;
        _pendingLockUntilMs = long.MinValue;
    }

    private float PendingAnimationLockRemainingMs(long nowMs)
    {
        if (_pendingLockUntilMs == long.MinValue)
            return 0f;
        if (nowMs >= _pendingLockUntilMs)
        {
            ClearPendingAnimationLock();
            return 0f;
        }
        return nowMs < _pendingLockStartMs ? 0f : _pendingLockUntilMs - nowMs;
    }

    private float EffectiveAnimationLockMs(in ExecutionHostState state)
    {
        var pending = PendingAnimationLockRemainingMs(state.NowMs);
        return pending > state.AnimationLockMs ? pending : state.AnimationLockMs;
    }

    private ExecutionHostState WithEffectiveAnimationLock(in ExecutionHostState state)
    {
        var effective = EffectiveAnimationLockMs(in state);
        return effective > state.AnimationLockMs
            ? state with { AnimationLockMs = effective }
            : state;
    }

    private void RecordPendingAnimationLock(AttemptId attemptId, ActionLane lane, uint actualId, long expectedCastTimeMs, in ExecutionHostState state)
    {
        if (expectedCastTimeMs > 0
            || !JobCatalog.TryGetAnimationLockMs(actualId, out var intrinsicLockMs)
            || intrinsicLockMs <= Math.Max(state.WeaveLockBudgetMs, SimulatedActionTiming.DefaultAnimationLockMs))
            return;

        var lockStartMs = lane == ActionLane.Gcd
            ? state.NowMs + (long)MathF.Ceiling(Math.Max(0f, state.GcdRemainingMs))
            : state.NowMs;
        var lockUntilMs = lockStartMs + (long)MathF.Ceiling(intrinsicLockMs);
        if (lockUntilMs <= _pendingLockUntilMs)
            return;

        _pendingLockAttemptId = attemptId;
        _pendingLockStartMs = lockStartMs;
        _pendingLockUntilMs = lockUntilMs;
    }

    private static void EmitSubmitOkCombatLog(
        in ActionIntent intent,
        uint actualId,
        in ResolvedActionTarget target,
        in ExecutionHostState state,
        AttemptId id,
        DecisionSource decisionSource,
        ConfirmPolicy confirmPolicy)
    {
        var targetField = target.Kind == ResolvedActionTargetKind.ObjectId
            ? CombatLog.Field("targetId", target.ObjectId)
            : CombatLog.FieldObj(
                "targetLoc",
                CombatLogField.Float("x", target.Location.X),
                CombatLogField.Float("y", target.Location.Y),
                CombatLogField.Float("z", target.Location.Z));

        CombatLog.Info(
            CombatLogCategory.Sched,
            "sched.submit.ok",
            nameof(CombatScheduler),
            null,
            CombatLog.Field("action", intent.ActionKey.Value),
            CombatLog.Field("actionId", actualId),
            CombatLog.Field("kind", ActionKindName(intent.Kind)),
            CombatLog.Field("lane", intent.Lane == ActionLane.Gcd ? "Gcd" : "Ogcd"),
            CombatLog.Field("weave", intent.Weave.ToString()),
            CombatLog.Field("targetKind", target.Kind == ResolvedActionTargetKind.ObjectId ? "ObjectId" : "Location"),
            targetField,
            CombatLog.Field("source", intent.Source),
            CombatLog.Field("decisionSource", DecisionSourceName(decisionSource)),
            CombatLog.Field("cycle", state.GcdCycle),
            CombatLog.Field("gcdRemainMs", (long)state.GcdRemainingMs),
            CombatLog.Field("attemptEpoch", id.Epoch),
            CombatLog.Field("attemptSeq", id.Sequence),
            CombatLog.Field("confirmPolicy", confirmPolicy switch
            {
                ConfirmPolicy.FireAndForget => "FireAndForget",
                ConfirmPolicy.LocalDispatch => "LocalDispatch",
                _ => "EventOrTimeout"
            }));
    }

    private static string ActionKindName(ActionKind kind) => kind switch
    {
        ActionKind.Gcd => "Gcd",
        ActionKind.Ogcd => "Ogcd",
        ActionKind.Item => "Item",
        ActionKind.Potion => "Potion",
        _ => "Virtual",
    };

    private static string DecisionSourceName(DecisionSource source) => source switch
    {
        DecisionSource.ForcedRequest => "ForcedRequest",
        DecisionSource.ManualAction => "ManualAction",
        DecisionSource.Utility => "Utility",
        DecisionSource.Mitigation => "Mitigation",
        DecisionSource.TankBusterMitigation => "TankBusterMitigation",
        DecisionSource.FrameworkAction => "FrameworkAction",
        DecisionSource.DutyAction => "DutyAction",
        DecisionSource.Plan => "Plan",
        DecisionSource.HighRequest => "HighRequest",
        DecisionSource.Resolver => "Resolver",
        DecisionSource.Pull => "Pull",
        _ => "None",
    };

    private static string AttemptStateName(ActionAttemptState state) => state switch
    {
        ActionAttemptState.Submitted => "Submitted",
        ActionAttemptState.Confirmed => "Confirmed",
        ActionAttemptState.Rejected => "Rejected",
        ActionAttemptState.TimedOut => "TimedOut",
        ActionAttemptState.Cancelled => "Cancelled",
        _ => "Unknown",
    };

    private static string MitigationHintSourceName(MitigationHintSource source) => source switch
    {
        MitigationHintSource.EnemyCast => "EnemyCast",
        MitigationHintSource.DamageMarker => "DamageMarker",
        MitigationHintSource.BossModRaidwide => "BossModRaidwide",
        MitigationHintSource.BossModTankBuster => "BossModTankBuster",
        MitigationHintSource.TimelineEvent => "TimelineEvent",
        MitigationHintSource.BossCast => "BossCast",
        _ => "Unknown",
    };
}
