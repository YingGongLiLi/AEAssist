using AEAssist4.CombatRoutine.Contracts;
using ContractErrorCode = AEAssist4.CombatRoutine.Contracts.ErrorCode;
using ResolvedActionTarget = AEAssist4.Framework.MemApi.ResolvedActionTarget;
using ResolvedActionTargetKind = AEAssist4.Framework.MemApi.ResolvedActionTargetKind;
using static AEAssist4.CombatRoutine.Tests.SchedulerScaffold;

namespace AEAssist4.CombatRoutine.Tests;

// 调度器测试用的 rotation 替身集合：基类 `TestRotation` 每帧给固定意图且 plan 始终 Wait，其余子类各自覆盖单项行为。

public class TestRotation(ActionIntent intent) : IRotationCallbackHost
{
    public string Name => "test";
    public string Author => "test";
    public virtual string Kind => "Combat";
    public virtual IReadOnlyList<ResolverRegistration> ResolverRegistrations => [new("resolver", ResolverLane.Ogcd)];
    public int Calls { get; private set; }
    public virtual ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch) { Calls++; return ResolverResult.Execute(intent); }
    public virtual PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation) => PlanStepResult.Wait;
    public virtual LifecycleNoticeResult OnEnter() => LifecycleNoticeResult.Success;
    public virtual LifecycleNoticeResult OnExit() => LifecycleNoticeResult.Success;
    public virtual void OnUpdate(ICombatFrame frame, long epoch) { }
    public virtual void OnExecutionEvent(ExecutionEvent value, ICombatFrame frame) { }
    public void Dispose() { }
}

// 统计 OnUpdate 调用次数的 rotation 替身。
public sealed class CountingRotation(ActionIntent intent) : TestRotation(intent)
{
    public int Updates { get; private set; }
    public override void OnUpdate(ICombatFrame frame, long epoch) => Updates++;
}

// 按脚本逐步吐出 PlanStepResult（可选抛异常），resolver 侧不决策。
public sealed class PlanRotation(IReadOnlyList<PlanStepResult> results, bool throws = false) : TestRotation(Intent(99))
{
    private int _index;
    public override ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch) => ResolverResult.NoDecision;
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation)
    {
        if (throws) throw new InvalidOperationException("test");
        return _index < results.Count ? results[_index++] : PlanStepResult.Wait;
    }
}

// 提交排序测试用：plan 与 resolver 各自按独立脚本推进，耗尽后分别 Wait / NoDecision。
public sealed class PlanAndResolverRotation(
    IReadOnlyList<PlanStepResult> planResults,
    IReadOnlyList<ResolverResult> resolverResults) : TestRotation(Intent(99))
{
    private int _planIndex;
    private int _resolverIndex;
    public override IReadOnlyList<ResolverRegistration> ResolverRegistrations => [new("resolver", ResolverLane.Gcd)];
    public override ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch)
        => _resolverIndex < resolverResults.Count ? resolverResults[_resolverIndex++] : ResolverResult.NoDecision;
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation)
        => _planIndex < planResults.Count ? planResults[_planIndex++] : PlanStepResult.Wait;
}

// 关闸测试用：plan 按脚本推进并在耗尽后让出本帧，resolver 侧保持返回默认意图以验证关闸拦截。
public sealed class ScriptedPlanRotation(IReadOnlyList<PlanStepResult> results, ResolverLane lane = ResolverLane.Ogcd) : TestRotation(Intent(99))
{
    private int _index;
    public override IReadOnlyList<ResolverRegistration> ResolverRegistrations => [new("resolver", lane)];
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation)
        => _index < results.Count ? results[_index++] : PlanStepResult.Wait;
}

// 按脚本推进 plan 并记录每次 PlanInvocation 入参的替身。
public sealed class CapturingPlanRotation(IReadOnlyList<PlanStepResult> results) : TestRotation(Intent(99))
{
    private int _index;
    public List<PlanInvocation> Invocations { get; } = [];
    public override ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch) => ResolverResult.NoDecision;
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation) { Invocations.Add(invocation); return _index < results.Count ? results[_index++] : PlanStepResult.Wait; }
}

// 仅统计 AdvancePlan 调用次数且始终 Wait 的替身（PlanCalls 避免遮蔽基类 Calls）。
public sealed class WaitOnlyRotation() : TestRotation(Intent(99))
{
    public int PlanCalls { get; private set; }
    public override ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch) => ResolverResult.NoDecision;
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation) { PlanCalls++; return PlanStepResult.Wait; }
}

// 触发规则路径用：resolver 首次调用返回脚本结果（RequestPlan），plan 推进首步出动作后完成。
public sealed class TriggerPlanRotation(ResolverResult resolveResult) : TestRotation(Intent(0))
{
    private bool _triggered;
    private int _step;
    public override ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch)
    {
        if (_triggered)
            return ResolverResult.NoDecision;
        _triggered = true;
        return resolveResult;
    }
    public override PlanStepResult AdvancePlan(ICombatFrame frame, long epoch, PlanInvocation invocation)
        => _step++ == 0 ? PlanStepResult.Execute(Intent(10)) : PlanStepResult.Complete;
}

// 按注册列表与预设结果序列驱动的 resolver 替身（序列项为 null 时抛异常）。
public sealed class ScriptedRotation(IReadOnlyList<ResolverRegistration> registrations, IReadOnlyList<ResolverResult?> results) : IRotationCallbackHost
{
    private int _index;
    public string Name => "scripted"; public string Author => "test";
    public IReadOnlyList<ResolverRegistration> ResolverRegistrations => registrations;
    public int Calls { get; private set; }
    public List<string> Keys { get; } = [];
    public ResolverResult Resolve(ICombatFrame frame, string key, long epoch) { Calls++; Keys.Add(key); var value = _index < results.Count ? results[_index++] : ResolverResult.NoDecision; return value ?? throw new InvalidOperationException("test"); }
    public void Dispose() { }
}

// 带内置序列 plan 与四条命名命令（complete/reject/request/execute）的替身。
public class NamedRotation : IRotationCallbackHost
{
    public string Name => "named"; public string Author => "test";
    public IReadOnlyList<ResolverRegistration> ResolverRegistrations => [new("none", ResolverLane.Always)];
    public virtual IReadOnlyList<PlanDefinition> Plans => [PlanDefinition.Create("burst-plan", PlanKind.Sequence, PlanActivationPolicy.Explicit).WithSteps([new("step")]).WithCallback((_, _) => PlanStepResult.Wait)];
    public virtual IReadOnlyList<Command> NamedCommands => [new("complete"), new("reject"), new("request"), new("execute")];
    public ResolverResult Resolve(ICombatFrame frame, string key, long epoch) => ResolverResult.NoDecision;
    public NamedCommandResult InvokeNamedCommand(ICombatFrame frame, string name, long epoch) => name switch { "complete" => NamedCommandResult.Completed, "request" => NamedCommandResult.Request(new("burst-plan", "command")), "execute" => NamedCommandResult.Execute(new(new("burst-plan"), ActionKind.Ogcd, ActionLane.Ogcd, ActionTarget.Self, Source: "command.execute")), _ => NamedCommandResult.Rejected };
    public void Dispose() { }
}

// 声明重复命名命令的替身，用于校验注册去重/冲突拒绝。
public sealed class DuplicateCommandRotation : NamedRotation
{
    public override IReadOnlyList<Command> NamedCommands => [new("same"), new("same")];
}

// 录制 Enter/Exit 与执行事件序列的替身。
public sealed class EventRotation(ActionIntent intent) : TestRotation(intent)
{
    public List<string> Events { get; } = [];
    public override LifecycleNoticeResult OnEnter() { Events.Add("Enter"); return LifecycleNoticeResult.Success; }
    public override LifecycleNoticeResult OnExit() { Events.Add("Exit"); return LifecycleNoticeResult.Success; }
    public override void OnExecutionEvent(ExecutionEvent value, ICombatFrame frame) => Events.Add(value.AttemptState?.ToString() ?? value.Kind.ToString());
}

// 每次 OnUpdate 计数并抛出异常的替身，用于验证单帧异常隔离。
public sealed class ThrowingUpdateRotation : TestRotation
{
    public ThrowingUpdateRotation() : base(Intent(10)) { }
    public int UpdateCalls { get; private set; }
    public override void OnUpdate(ICombatFrame frame, long epoch) { UpdateCalls++; throw new InvalidOperationException("test"); }
}
