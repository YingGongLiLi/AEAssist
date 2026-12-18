using System.Reflection;
using System.Runtime.CompilerServices;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.CombatRoutine.Ui;
using AEAssist4.Config;
using AEAssist4.Framework.Localization;
using AEAssist4.Framework.MemApi;
using AEAssist4.Framework.Services;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AEAssist4.CombatRoutine.Tests;

/// <summary>
/// PvP 模式与 ACR 自动切换：进入 PvP 区域切到 Kind=PvP 的 rotation，离开恢复 PvE；
/// 两种模式各用独立持久化选择槽，且不可互相手动选中。
/// </summary>
public sealed class PvpModeRotationSelectionTests
{
    private const string PveKey = "test.pve::pve";
    private const string PvpKey = "test.pvp::pvp";

    [Fact]
    public void EnteringPvpAutoSelectsPvpRotationAndLeavingRestoresPveRotation()
    {
        using var harness = new Harness();
        Assert.False(harness.Manager.IsPvpModeActive);
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);

        harness.SetPvp(true);
        harness.Manager.ProcessFrameRequests();

        Assert.True(harness.Manager.IsPvpModeActive);
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);

        harness.SetPvp(false);
        harness.Manager.ProcessFrameRequests();

        Assert.False(harness.Manager.IsPvpModeActive);
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);
    }

    [Fact]
    public void LeavingPvpRemembersLastPvpRecapForPveMode()
    {
        using var harness = new Harness(pvpRecapMarkdown: "recap-body");

        // PvP 模式中复盘由当前 PvP rotation 实时提供，宿主尚未留存。
        harness.SetPvp(true);
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);
        Assert.Equal(string.Empty, harness.PvpMode.LastPvpRecapMarkdown);

        // 切回 PvE：当前 rotation 换成 PvE 包，离开前已把上一场 PvP 复盘留存到宿主，供总览继续复制。
        harness.SetPvp(false);
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);
        Assert.Equal("recap-body", harness.PvpMode.LastPvpRecapMarkdown);
    }

    [Fact]
    public void StoredPvpRecapSurvivesRestartSoPveCanStillCopyIt()
    {
        using var directory = new TemporaryDirectory("AEAssist4.PvpRecapStore");
        var pluginInterface = DispatchProxyStub.Create<IDalamudPluginInterface>((method, _) => method.Name switch
        {
            "GetPluginConfigDirectory" => directory.Path,
            _ => DispatchProxyStub.Default(method.ReturnType),
        });
        var duty = DispatchProxyStub.Create<IMemApiDuty>((_, _) => false);

        using (var first = new PvpModeService(duty, null, pluginInterface))
            first.RememberPvpRecap("# Samurai PvP Recap (ACR)");

        // 重载/重启后在 PvE 启动：新实例仍能读到上一场 PvP 复盘，总览的复盘页据此出现。
        using var restarted = new PvpModeService(duty, null, pluginInterface);
        Assert.Equal("# Samurai PvP Recap (ACR)", restarted.LastPvpRecapMarkdown);

        // 空复盘（没出手就离开 PvP）不覆盖上一次有效留存。
        restarted.RememberPvpRecap(string.Empty);
        Assert.Equal("# Samurai PvP Recap (ACR)", restarted.LastPvpRecapMarkdown);
    }

    [Fact]
    public void EnteringPvpWithoutMatchingPvpRotationClearsRotationAndRestoresPveOnExit()
    {
        using var harness = new Harness(emitPvpPackage: false);
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);

        harness.SetPvp(true);
        harness.Manager.ProcessFrameRequests();
        Assert.Null(harness.Manager.Snapshot.CurrentRotationKey);

        harness.SetPvp(false);
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);
    }

    [Fact]
    public void SelectionSlotsAreSeparatedByModeAndRejectCrossModeSelection()
    {
        using var harness = new Harness();
        var pveRotation = harness.Manager.Snapshot.LoadedRotations.Single(r => r.Key == PveKey);
        var pvpRotation = harness.Manager.Snapshot.LoadedRotations.Single(r => r.Key == PvpKey);

        // PvE：只接受 PvE rotation；PvP rotation 即使 key 匹配也被拒绝。
        Assert.True(harness.Manager.SupportsCurrentMode(pveRotation));
        Assert.False(harness.Manager.SupportsCurrentMode(pvpRotation));
        Assert.False(harness.Manager.SelectRotationByKey(PvpKey));
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);

        // 进入 PvP 后自动切到 PvP rotation；手动确认选择写入 PvP 槽，不覆盖 PvE 槽。
        harness.SetPvp(true);
        harness.Manager.ProcessFrameRequests();
        Assert.True(harness.Manager.SupportsCurrentMode(pvpRotation));
        Assert.False(harness.Manager.SupportsCurrentMode(pveRotation));
        Assert.False(harness.Manager.SelectRotationByKey(PveKey));
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);
        Assert.True(harness.Manager.SelectRotationByKey(PvpKey));
        Assert.Equal(PvpKey, harness.Configuration.CombatRoutine.SelectedPvpRotationKey);
        Assert.Equal(string.Empty, harness.Configuration.CombatRoutine.SelectedRotationKey);

        // 离开 PvP 恢复 PvE，手动选择写入 PvE 槽，不动 PvP 槽。
        harness.SetPvp(false);
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);
        Assert.False(harness.Manager.SelectRotationByKey(PvpKey));
        Assert.True(harness.Manager.SelectRotationByKey(PveKey));
        Assert.Equal(PveKey, harness.Configuration.CombatRoutine.SelectedRotationKey);
        Assert.Equal(PvpKey, harness.Configuration.CombatRoutine.SelectedPvpRotationKey);
    }

    [Fact]
    public void StartupDetectionEntersPvpModeWhenLoadedInPvpArea()
    {
        using var harness = new Harness(initialPvp: true);

        // 加载启动时即检测到当前区域是 PvP 区域：不等首帧请求，首次 ReloadAll 就选中 PvP ACR。
        Assert.True(harness.PvpMode.IsPvpMode);
        Assert.True(harness.Manager.IsPvpModeActive);
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);
    }

    [Fact]
    public void TerritoryChangeEventsRefreshPvpModeAndEmitModeChangedOncePerTransition()
    {
        using var harness = new Harness();
        var changes = new List<bool>();
        harness.PvpMode.ModeChanged += changes.Add;

        // 切区事件先于区域标志更新：TerritoryChanged 触发 Refresh，此刻标志仍为 PvE，不切换。
        harness.ClientState.RaiseTerritoryChanged(250);
        Assert.False(harness.PvpMode.IsPvpMode);
        Assert.Empty(changes);

        // 标志随后生效：EnterPvP 事件把模式切到 PvP；重复事件不重复触发。
        harness.SetPvp(true);
        harness.ClientState.RaiseEnterPvp();
        harness.ClientState.RaiseEnterPvp();
        Assert.True(harness.PvpMode.IsPvpMode);
        Assert.True(harness.Manager.IsPvpModeActive);
        Assert.Equal([true], changes);

        // 下一帧处理请求时 RotationManager 按新模式切到 PvP ACR。
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);

        // 离开 PvP：LeavePvP 事件立即把模式切回 PvE，随后恢复 PvE ACR。
        harness.SetPvp(false);
        harness.ClientState.RaiseLeavePvp();
        Assert.False(harness.PvpMode.IsPvpMode);
        Assert.Equal([true, false], changes);
        harness.Manager.ProcessFrameRequests();
        Assert.Equal(PveKey, harness.Manager.Snapshot.CurrentRotationKey);

        // 每帧 Refresh 兜底：没有事件时标志变化也能在下一帧被发现（只触发一次）。
        harness.SetPvp(true);
        harness.Manager.ProcessFrameRequests();
        Assert.True(harness.PvpMode.IsPvpMode);
        Assert.Equal(PvpKey, harness.Manager.Snapshot.CurrentRotationKey);
        Assert.Equal([true, false, true], changes);
    }

    private sealed class Harness : IDisposable
    {
        private readonly TemporaryDirectory _directory = new("AEAssist4.PvpModeTests");
        private bool _isPvp;

        public RotationManager Manager { get; }
        public Configuration Configuration { get; }
        public PvpModeService PvpMode { get; }
        public StubClientState ClientState { get; }

        public Harness(bool emitPvpPackage = true, bool initialPvp = false, string? pvpRecapMarkdown = null)
        {
            _isPvp = initialPvp;
            var pluginDir = Path.Combine(_directory.Path, "bin", "plugin");
            var configDir = Path.Combine(_directory.Path, "config");
            var acrRoot = Path.Combine(_directory.Path, "ACR");
            Directory.CreateDirectory(pluginDir);
            Directory.CreateDirectory(configDir);
            Directory.CreateDirectory(acrRoot);

            var pluginInterface = DispatchProxyStub.Create<IDalamudPluginInterface>((method, _) => method.Name switch
            {
                "get_AssemblyLocation" => new FileInfo(Path.Combine(pluginDir, "AEAssist4.Loader.dll")),
                "GetPluginConfigDirectory" => configDir,
                "SavePluginConfig" => null,
                "get_UiLanguage" => "en",
                _ => DispatchProxyStub.Default(method.ReturnType),
            });

            var combatRoutine = (CombatRoutineService)RuntimeHelpers.GetUninitializedObject(typeof(CombatRoutineService));
            typeof(CombatRoutineService).GetField("_execution", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(combatRoutine, new CombatScheduler());
            typeof(CombatRoutineService).GetField("_frames", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(combatRoutine, new CombatFramePublisher(new EmptySnapshotSource(), new TargetMemory()));
            typeof(CombatRoutineService).GetField("_rejections", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(combatRoutine, new TargetRejectionMemory());
            typeof(CombatRoutineService).GetField("_targetAdmissionLog", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(combatRoutine, new TargetSelectionLog());

            var client = DispatchProxyStub.Create<IMemApiClient>((method, _) => method.Name switch
            {
                "get_CurrentJob" => (JobId?)JobId.Samurai,
                "get_IsLoggedIn" => true,
                _ => DispatchProxyStub.Default(method.ReturnType),
            });
            var duty = DispatchProxyStub.Create<IMemApiDuty>((method, _) =>
                method.Name == nameof(IMemApiDuty.IsPvP) ? _isPvp : DispatchProxyStub.Default(method.ReturnType));
            var commands = DispatchProxyStub.Create<ICommandManager>((method, _) =>
                method.Name is "AddHandler" or "RemoveHandler" ? false : DispatchProxyStub.Default(method.ReturnType));
            var chatGui = DispatchProxyStub.Create<IChatGui>((method, _) => DispatchProxyStub.Default(method.ReturnType));
            var toastGui = DispatchProxyStub.Create<IToastGui>((method, _) => DispatchProxyStub.Default(method.ReturnType));
            ClientState = new StubClientState();
            PvpMode = new PvpModeService(duty, ClientState);
            var services = new ServiceCollection()
                .AddSingleton<IClock>(new Clock())
                .AddSingleton<IMemApiDuty>(duty)
                .AddSingleton(PvpMode)
                .BuildServiceProvider();

            Configuration = new Configuration();
            Manager = new RotationManager(
                combatRoutine,
                client,
                new RotationUiService(),
                new StubLocalization(),
                pluginInterface,
                commands,
                chatGui,
                toastGui,
                Configuration,
                services,
                new TimelineInterpreter());
            Manager.SetAcrRootDirectory(acrRoot);

            EmitPackage(acrRoot, "PvePack", "test.pve", "pve", "PvE Main", "Combat");
            if (emitPvpPackage)
                EmitPackage(acrRoot, "PvpPack", "test.pvp", "pvp", "PvP Main", "PvP", pvpRecapMarkdown);

            Manager.ReloadAll();
        }

        public void SetPvp(bool value) => _isPvp = value;

        public void Dispose()
        {
            Manager.Dispose();
            PvpMode.Dispose();
            _directory.Dispose();
        }
    }

    // 区域切换事件可手动触发的 IClientState 替身（只测试 TerritoryChanged / EnterPvP / LeavePvP / Login）。
    private sealed class StubClientState : IClientState
    {
        public bool IsLoggedIn => true;
        public uint TerritoryType { get; set; }
        public uint MapId => 0;
        public uint Instance => 0;
        public bool IsGPosing => false;
        public bool IsPvP { get; set; }
        public bool IsPvPExcludingDen => IsPvP;
        public Dalamud.Game.ClientLanguage ClientLanguage => Dalamud.Game.ClientLanguage.English;
        public event Action<Lumina.Excel.Sheets.ContentFinderCondition>? CfPop { add { } remove { } }
        public event IClientState.ClassJobChangeDelegate? ClassJobChanged { add { } remove { } }
        public event Action? EnterPvP;
        public event Action<uint>? InstanceChanged { add { } remove { } }
        public event Action? LeavePvP;
        public event IClientState.LevelChangeDelegate? LevelChanged { add { } remove { } }
        public event Action? Login;
        public event IClientState.LogoutDelegate? Logout { add { } remove { } }
        public event Action<uint>? MapIdChanged { add { } remove { } }
        public event Action<uint>? TerritoryChanged;
        public event Action<Dalamud.Game.ClientState.ZoneInitEventArgs>? ZoneInit { add { } remove { } }
        public bool IsClientIdle() => true;
        public bool IsClientIdle(out Dalamud.Game.ClientState.Conditions.ConditionFlag blockingFlag) { blockingFlag = default; return true; }
        public void RaiseTerritoryChanged(uint territoryId) => TerritoryChanged?.Invoke(territoryId);
        public void RaiseEnterPvp() => EnterPvP?.Invoke();
        public void RaiseLeavePvp() => LeavePvP?.Invoke();
    }

    private static void EmitPackage(string acrRoot, string folderName, string packageId, string rotationId, string displayName, string kind, string? recapMarkdown = null)
    {
        var packageDir = Path.Combine(acrRoot, folderName);
        Directory.CreateDirectory(packageDir);
        var outputPath = Path.Combine(packageDir, folderName + ".dll");
        var recapChain = recapMarkdown is null ? string.Empty : $".RecapMarkdown(() => \"{recapMarkdown}\")";
        var source = $$"""
            using System.Collections.Generic;
            using AEAssist4.CombatRoutine.Contracts;

            [assembly: CombatRoutinePackage("{{packageId}}")]

            namespace TestPvpModePackage;

            public sealed class Entry : IRoutinePackage
            {
                public PackageId PackageId => new("{{packageId}}");

                public IReadOnlyList<RotationInfo> GetRotations() =>
                [
                    new RotationInfo(new("{{rotationId}}"), "{{displayName}}", "Test", [JobId.Samurai], 1, 100, "{{kind}}")
                ];

                public Rotation CreateRotation(RotationId rotationId) =>
                    Rotation.Create().Resolver(ResolverLane.Gcd, "noop", (_, _) => ResolverResult.NoDecision){{recapChain}};
            }
            """;

        var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var references = new MetadataReference[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Runtime.dll")),
            MetadataReference.CreateFromFile(Path.Combine(runtimeDir, "System.Collections.dll")),
            MetadataReference.CreateFromFile(typeof(IRoutinePackage).Assembly.Location),
        };
        var compilation = CSharpCompilation.Create(
            Path.GetFileNameWithoutExtension(outputPath),
            [CSharpSyntaxTree.ParseText(source)],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(outputPath);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
    }

    private sealed class EmptySnapshotSource : ICombatFrameSnapshotSource
    {
        public long MonotonicTimeMs => 0;
        public CombatFrameHeader ReadHeader(long sampledAtMs) => new(sampledAtMs, 1, 1);
        public PlayerSnapshot? ReadPlayer() => null;
        public bool TryCopyEntities(Span<EntitySnapshot> destination, out int count) { count = 0; return false; }
        public bool TryCopyParty(Span<PartyMemberSnapshot> destination, out int count) { count = 0; return false; }
        public bool TryCopyStatuses(Span<StatusSnapshot> destination, out int count) { count = 0; return false; }
        public int CopyEvents(long windowStartMs, long windowEndMs, Span<CombatEvent> destination, out EventLoss loss) { loss = default; return 0; }
    }

    private sealed class StubLocalization : ILocalization
    {
        public string CurrentLanguage => "en";
        public event Action? LanguageChanged { add { } remove { } }
        public string Translate(string key, params object?[] args) => args.Length == 0 ? key : $"{key}:{string.Join(",", args)}";
        public void RegisterTranslations(string sourceId, Assembly assembly) { }
        public void UnregisterTranslations(string sourceId) { }
        public void Reload() { }
    }
}
