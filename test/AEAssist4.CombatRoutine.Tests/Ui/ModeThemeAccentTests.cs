using AEAssist4.CombatRoutine;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.CombatRoutine.Ui;
using AEAssist4.Framework.Services;
using AEAssist4.Framework.Windows;
using Xunit;

namespace AEAssist4.CombatRoutine.Tests;

// 主题色随模式切换：PvP 模式绯红，PvE 模式雾蓝。
public sealed class ModeThemeAccentTests
{
    [Fact]
    public void ModeAccentMapsPvpToCrimsonAndPveToPeriwinkle()
    {
        var pvp = OverlayItemHelper.ModeAccent(true);
        var pve = OverlayItemHelper.ModeAccent(false);
        Assert.Equal(0.85f, pvp.X, 3);
        Assert.Equal(0.28f, pvp.Y, 3);
        Assert.Equal(0.30f, pvp.Z, 3);
        Assert.Equal(0.545f, pve.X, 3);
        Assert.Equal(0.608f, pve.Y, 3);
        Assert.Equal(1.0f, pve.Z, 3);
    }

    [Fact]
    public async Task RendererSwitchesAccentWhenModeChanges()
    {
        using var directory = new TemporaryDirectory();
        var ui = new RotationUiService();
        await using var session = ui.CreateSession(new(new("package"), new("rotation")), PackageSessionKey.Create("mode-theme"),
            directory.Path, new RotationUi([new("one", "one", UiControlKind.Toggle, SettingValue.FromBool(true))], [], []), new HashSet<string>());
        var combat = new CombatRoutineServiceFixture(CombatRoutineServiceFixture.DataIdOfA).Service;
        var overlay = new RotationOverlayRenderer(ui, new BindingDispatcher(combat, ui), null!, null!, null!, combat);
        for (var attempt = 0; attempt < 200 && !session.OverlayRecovered; attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            session.PublishFrame();
        }
        Assert.True(session.OverlayRecovered);

        overlay.ApplyModeTheme(session, isPvpMode: true);
        Assert.Equal(0.85, session.OverlayLayout.AccentColor[0], 3);
        Assert.Equal(0.28, session.OverlayLayout.AccentColor[1], 3);
        Assert.Equal(0.30, session.OverlayLayout.AccentColor[2], 3);

        overlay.ApplyModeTheme(session, isPvpMode: false);
        Assert.Equal(0.545, session.OverlayLayout.AccentColor[0], 3);
        Assert.Equal(0.608, session.OverlayLayout.AccentColor[1], 3);
        Assert.Equal(1.0, session.OverlayLayout.AccentColor[2], 3);

        // 同一模式下用户手动微调不被每帧覆盖；模式再次切换时才重置回模式色。
        var custom = OverlayLayoutEdit.SetAccentColor(session.OverlayLayout, 0.1, 0.2, 0.3);
        Assert.True(session.ApplyOverlayLayout(custom));
        overlay.ApplyModeTheme(session, isPvpMode: false);
        Assert.Equal(0.1, session.OverlayLayout.AccentColor[0], 3);
        overlay.ApplyModeTheme(session, isPvpMode: true);
        Assert.Equal(0.85, session.OverlayLayout.AccentColor[0], 3);
    }
}
