using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using Dalamud.Plugin.Services;

[assembly: CombatRoutinePackage("AEAssist.ACR.SamuraiPvpAI", ContractVersion = CombatRoutineContractVersion.Current)]

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP ACR 包入口：不依赖时间轴，只注册 PvP 执行策略与调试面板。</summary>
public sealed class SamuraiPvpPackageEntry : IRoutinePackage, ICombatRoutinePackageHost
{
    private static readonly RotationId RotationId = new("ai.sam.pvp");

    private ICombatRoutineHostAbilities? _host;

    public PackageId PackageId => new("AEAssist.ACR.SamuraiPvpAI");

    public IReadOnlyList<RotationInfo> GetRotations() =>
        [new(RotationId, "Samurai PvP", "AEAssist4", [JobId.Samurai], MinLevel: 1, MaxLevel: 100, Kind: "PvP")];

    public void Start(ICombatRoutineHostAbilities host)
    {
        // 保存宿主能力门面：自动选敌通过其放行的 ITargetManager / IObjectTable 切换硬目标。
        // 测试会以 null 调用 Start，后续取服务时按空值降级为不启用自动选敌。
        _host = host;
    }

    public void Stop()
    {
        _host = null;
    }

    public Rotation CreateRotation(RotationId rotationId)
    {
        if (rotationId != RotationId)
            throw new ArgumentOutOfRangeException(nameof(rotationId));

        var debugMonitor = new AcrDebugMonitor<SamuraiPvpDebugMetrics>();
        var debugPanel = new SamuraiPvpDebugPanel(debugMonitor);
        var recap = new SamuraiPvpRecap();
        var policy = new SamuraiPvpPolicy(_host?.Log, recap);
        var targetSelector = new SamuraiPvpTargetSelector(
            _host?.Services.Get<ITargetManager>(),
            _host?.Services.Get<IObjectTable>());
        Func<ICombatFrame, SamuraiPvpDebugMetrics> sample = frame => SamuraiPvpDebugPanel.Sample(frame, policy);

        return Rotation.Create()
            .ActionCatalog(SamuraiPvpActions.Catalog)
            .Ui(SamuraiPvpSettings.Ui)
            .StandalonePanels(debugPanel)
            .RecapMarkdown(() => policy.BuildRecapMarkdown())
            .Command(
                SamuraiPvpCommands.CommandToggleLeapingLb,
                (_, _) =>
                {
                    policy.ToggleLeapingLbPause();
                    return NamedCommandResult.Completed;
                },
                SamuraiPvpCommands.SpecToggleLeapingLb)
            .OnEnter(_ =>
            {
                debugMonitor.Reset();
                policy.Reset();
                targetSelector.Reset();
            })
            .OnUpdate((frame, context) =>
            {
                targetSelector.Update(frame, context);
                debugMonitor.Observe(frame, sample);
            })
            .Resolver(ResolverLane.Pull, "samurai-pvp-pull", (frame, context) =>
            {
                var result = policy.Pull(frame, context, out var ruleId);
                debugMonitor.Record(frame.Header.SampledAtMs, ResolverLane.Pull, ruleId ?? "sam.pvp.pull", in result);
                return result;
            })
            .Resolver(ResolverLane.Gcd, "samurai-pvp-gcd", (frame, context) =>
            {
                var result = policy.Gcd(frame, context, out var ruleId);
                debugMonitor.Record(frame.Header.SampledAtMs, ResolverLane.Gcd, ruleId ?? "sam.pvp.gcd", in result);
                return result;
            })
            .Resolver(ResolverLane.Ogcd, "samurai-pvp-ogcd", (frame, context) =>
            {
                var result = policy.Ogcd(frame, context, out var ruleId);
                debugMonitor.Record(frame.Header.SampledAtMs, ResolverLane.Ogcd, ruleId ?? "sam.pvp.ogcd", in result);
                return result;
            });
    }
}
