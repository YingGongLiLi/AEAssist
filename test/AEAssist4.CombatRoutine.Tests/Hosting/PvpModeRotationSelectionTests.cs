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

    private sealed class Harness : IDisposable
    {
        private readonly TemporaryDirectory _directory = new("AEAssist4.PvpModeTests");
        private bool _isPvp;

        public RotationManager Manager { get; }
        public Configuration Configuration { get; }

        public Harness(bool emitPvpPackage = true)
        {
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
            var services = new ServiceCollection()
                .AddSingleton<IClock>(new Clock())
                .AddSingleton<IMemApiDuty>(duty)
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
                EmitPackage(acrRoot, "PvpPack", "test.pvp", "pvp", "PvP Main", "PvP");

            Manager.ReloadAll();
        }

        public void SetPvp(bool value) => _isPvp = value;

        public void Dispose()
        {
            Manager.Dispose();
            _directory.Dispose();
        }
    }

    private static void EmitPackage(string acrRoot, string folderName, string packageId, string rotationId, string displayName, string kind)
    {
        var packageDir = Path.Combine(acrRoot, folderName);
        Directory.CreateDirectory(packageDir);
        var outputPath = Path.Combine(packageDir, folderName + ".dll");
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
                    Rotation.Create().Resolver(ResolverLane.Gcd, "noop", (_, _) => ResolverResult.NoDecision);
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
