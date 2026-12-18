using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.CombatRoutine.Ui;
using AEAssist4.Config;
using AEAssist4.Framework.Di;
using AEAssist4.ImGuiEx.Controls;
using AEAssist4.Simulation;
using AEAssist4.Simulator.Mocks;
using Dalamud.Plugin;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AEAssist4.CombatRoutine.Tests;

// 禁用 PVP：PVP 地图中自动停止战斗循环，PVP 中手动点运行也会被再次停止，离开 PVP 后保持停止。
public sealed class PvpDisableTests
{
    [Fact]
    public void DisablingInPvpStopsTheLoopAndItStaysStoppedAfterLeavingPvp()
    {
        using var harness = new Harness(disableInPvp: true);
        Assert.Equal(CombatControlState.Running, StateOf(harness.Routine));

        harness.World.SetEncounter(harness.World.Encounter with { IsPvp = true });
        harness.Step();

        Assert.True(harness.Routine.IsPvpArea);
        Assert.Equal(CombatControlState.Stopped, StateOf(harness.Routine));

        // PVP 中手动点「运行」也会在下一帧被重新停止。
        RotationPanel.ApplyControlState(harness.Routine, CombatControlState.Running);
        Assert.Equal(CombatControlState.Running, StateOf(harness.Routine));
        harness.Step();
        Assert.Equal(CombatControlState.Stopped, StateOf(harness.Routine));

        // 离开 PVP 后保持停止，需手动重新运行。
        harness.World.SetEncounter(harness.World.Encounter with { IsPvp = false });
        harness.Step();
        Assert.Equal(CombatControlState.Stopped, StateOf(harness.Routine));

        RotationPanel.ApplyControlState(harness.Routine, CombatControlState.Running);
        harness.Step();
        Assert.Equal(CombatControlState.Running, StateOf(harness.Routine));
    }

    [Fact]
    public void TurningTheOptionOffKeepsTheLoopRunningInPvp()
    {
        using var harness = new Harness(disableInPvp: false);
        harness.World.SetEncounter(harness.World.Encounter with { IsPvp = true });
        harness.Step();

        Assert.True(harness.Routine.IsPvpArea);
        Assert.Equal(CombatControlState.Running, StateOf(harness.Routine));
    }

    [Fact]
    public async Task ActivePvpRotationKeepsTheLoopRunningInPvpEvenWithLegacyDisableOptionOn()
    {
        using var harness = new Harness(disableInPvp: true);
        var identity = new RotationIdentity(new PackageId("pvp.test"), new RotationId("pvp"));
        var rotation = new StubRotation("PvP");
        var uiSession = harness.Ui.CreateSession(
            identity,
            rotation.SessionKey,
            Path.Combine(Path.GetTempPath(), "ae4-pvp-mode-" + Guid.NewGuid().ToString("N")),
            RotationUi.Empty,
            new HashSet<string>(StringComparer.Ordinal));
        var loaded = new LoadedRotation("pvp.test", "pvp.test.dll", rotation, uiSession, identity, rotation.SessionKey);
        try
        {
            ((ICombatRoutineHost)harness.Routine).SetCurrentRotation(loaded);
            harness.World.SetEncounter(harness.World.Encounter with { IsPvp = true });
            harness.Step();

            Assert.True(harness.Routine.IsPvpArea);
            Assert.True(harness.Routine.IsPvpRotationActive);
            Assert.Equal(CombatControlState.Running, StateOf(harness.Routine));
        }
        finally
        {
            ((ICombatRoutineHost)harness.Routine).SetCurrentRotation(null);
            await uiSession.DisposeAsync();
        }
    }

    private sealed class StubRotation(string kind) : IRotationCallbackHost
    {
        public string Name => "pvp-test";
        public string Author => "test";
        public IReadOnlyList<JobId> SupportedJobs => [JobId.Bard];
        public string Kind => kind;
        public PackageSessionKey SessionKey { get; } = PackageSessionKey.Create("pvp-test");
        public IReadOnlyDictionary<string, SettingValue>? SettingsValues { get; set; }
        public ResolverResult Resolve(ICombatFrame frame, string resolverKey, long epoch) => ResolverResult.NoDecision;
        public void Dispose() { }
    }

    private static CombatControlState StateOf(ICombatRoutineService routine)
        => SegmentedStateBar.MapState(routine.IsEnabled, routine.IsPaused, routine.IsStopped);

    private sealed class Harness : IDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly CombatRoutineHotkeys _hotkeys;
        private readonly TimelineInterpreter _timeline;
        private readonly IBindingDispatcher _dispatcher;

        public SimulatedCombatWorld World { get; } = new();
        public CombatRoutineService Routine { get; }
        public IRotationUiService Ui => _provider.GetRequiredService<IRotationUiService>();

        public Harness(bool disableInPvp)
        {
            var services = new ServiceCollection();
            services.AddSingleton<IDalamudHost>(new MockDalamudHost(World));
            ServiceRegistrar.Register(services);
            SimulatorEnvironment.Apply(services, World);
            services.AddSingleton(new Configuration
            {
                Probe = new ProbeSettings { Enabled = false },
                CombatRoutine = new CombatRoutineSettings { IsEnabled = true },
                DisableInPvp = disableInPvp,
            });
            _provider = services.BuildServiceProvider();
            Routine = _provider.GetRequiredService<CombatRoutineService>();
            _hotkeys = _provider.GetRequiredService<CombatRoutineHotkeys>();
            _timeline = _provider.GetRequiredService<TimelineInterpreter>();
            _dispatcher = _provider.GetRequiredService<IBindingDispatcher>();
        }

        public void Step()
        {
            World.Advance(100);
            Routine.ProcessFrame(_hotkeys, _timeline, _dispatcher);
        }

        public void Dispose() => _provider.Dispose();
    }
}
