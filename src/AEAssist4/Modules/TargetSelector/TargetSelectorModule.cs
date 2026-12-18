using AEAssist4.CombatRoutine;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.CombatRoutine.Ui;
using AEAssist4.Config;
using AEAssist4.Framework.Modules;
using AEAssist4.Framework.Services;
using AEAssist4.ImGuiEx.Controls;
using AEAssist4.ImGuiEx.Layout;
using AEAssist4.ImGuiEx.Primitives;
using AEAssist4.ImGuiEx.Safety;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin;

namespace AEAssist4.TargetSelector;

// 目标选择器设置页；选敌运行不依赖页面可见或战斗循环启用。
// 当前 PvP 职业包声明 HostPageKeys.PvpTargetSelector 控件时，在页首展示「PvP 目标选择」卡片（自动选敌与选敌优先级），
// 下方保留通用选敌设置。
[Module]
internal sealed class TargetSelectorModule : IModule
{
    private static readonly TargetSelectorPriority[] Priorities = Enum.GetValues<TargetSelectorPriority>();

    private readonly Configuration _configuration;
    private readonly IDalamudPluginInterface _pluginInterface;
    private readonly IRotationUiService? _uiService;
    private readonly IBindingDispatcher? _dispatcher;
    private readonly IClock? _clock;
    private readonly Action _drawPvpTargetSelector;
    private bool _pvpExpanded;

    public TargetSelectorModule(
        Configuration configuration,
        IDalamudPluginInterface pluginInterface,
        IRotationUiService? uiService = null,
        IBindingDispatcher? dispatcher = null,
        IClock? clock = null)
    {
        _configuration = configuration;
        _pluginInterface = pluginInterface;
        _uiService = uiService;
        _dispatcher = dispatcher;
        _clock = clock;
        _drawPvpTargetSelector = DrawPvpTargetSelectorContent;
    }

    public ModuleInfo Info { get; } = new("targetselector", "module.target_selector", ModuleOrder.TargetSelector);
    // 目标选择器

    public void DrawContent()
    {
        var settings = _configuration.TargetSelector ??= new TargetSelectorSettings();
        var changed = false;

        var ui = _uiService?.Current;
        var hasPvpControls = ui is not null && AcrComponentRenderer.HasHostPageControls(ui, HostPageKeys.PvpTargetSelector);
        if (hasPvpControls)
        {
            CollapsibleCard.Draw(
                "##target-selector-pvp",
                App.Loc("target_selector.pvp_group"), // PvP 目标选择
                IslandGlyph.Hand,
                UiColors.Highlight,
                ref _pvpExpanded,
                _drawPvpTargetSelector);
        }

        if (hasPvpControls)
        {
            UiText.Label(App.Loc("target_selector.general_group")); // 通用选敌设置
            UiLayout.Spacer();
        }

        changed |= ConfigCheckbox.Draw(App.Loc("target_selector.enabled"), settings.Enabled, value => settings.Enabled = value); // 自动选择敌人

        using (UiLayout.Indent())
        using (UiLayout.Disabled(!settings.Enabled))
        {
            changed |= ConfigCheckbox.Draw(App.Loc("target_selector.prioritize_attack_markers"), settings.PrioritizeAttackMarkers, value => settings.PrioritizeAttackMarkers = value); // 优先选中攻击标记目标
            changed |= ConfigCheckbox.Draw(App.Loc("target_selector.exclude_ignore_markers"), settings.ExcludeIgnoreMarkedTargets, value => settings.ExcludeIgnoreMarkedTargets = value); // 排除带禁止标记的目标
            changed |= ConfigCheckbox.Draw(App.Loc("target_selector.exclude_training_dummies"), settings.ExcludeTrainingDummies, value => settings.ExcludeTrainingDummies = value); // 排除训练假人
            changed |= ConfigCheckbox.Draw(App.Loc("target_selector.keep_current_target"), settings.KeepCurrentTarget, value => settings.KeepCurrentTarget = value); // 当前有目标时不切换
            changed |= ConfigCheckbox.Draw(App.Loc("target_selector.disable_on_death"), settings.DisableOnDeath, value => settings.DisableOnDeath = value); // 死亡时自动关闭

            UiLayout.Spacer();
            changed |= DrawPriority(settings);
        }

        UiLayout.Spacer();
        UiBanner.Info(App.Loc("target_selector.help")); // 自动选敌与 AoE 选敌说明

        UiLayout.Spacer();
        UiText.Label(App.Loc("target_selector.scenes.title")); // 各场景选敌规则
        UiText.Bullet(App.Loc("target_selector.scenes.open_world")); // 普通野外规则
        UiText.Bullet(App.Loc("target_selector.scenes.deep_dungeon")); // 深层迷宫规则
        UiText.Bullet(App.Loc("target_selector.scenes.fate_hunt")); // FATE 与狩猎规则
        UiText.Bullet(App.Loc("target_selector.scenes.duty")); // 普通副本规则

        if (changed)
            _configuration.Save(_pluginInterface);
    }

    // PvP 目标选择卡片内容：绘制当前 PvP 职业包声明归属 HostPageKeys.PvpTargetSelector 的控件。
    private void DrawPvpTargetSelectorContent()
    {
        var ui = _uiService?.Current;
        var dispatcher = _dispatcher ?? App.GetService<IBindingDispatcher>();
        if (ui is null || dispatcher is null || !AcrComponentRenderer.HasHostPageControls(ui, HostPageKeys.PvpTargetSelector))
            return;

        using (UiColors.Push(ImGuiCol.Text, UiColors.TextMuted()))
            UiText.Wrapped(App.Loc("target_selector.pvp_hint")); // PvP 目标选择说明
        UiLayout.Spacer();
        AcrComponentRenderer.DrawHostPageControls(ui, HostPageKeys.PvpTargetSelector, dispatcher, _clock);
    }

    private static bool DrawPriority(TargetSelectorSettings settings)
    {
        var selected = settings.Priority;
        var changed = false;
        UiLayout.Width(220f, () =>
        {
            UiSelect.Combo(App.Loc("target_selector.priority"), Label(selected), () => // 固定选敌优先级
            {
                foreach (var priority in Priorities)
                {
                    if (UiSelect.Selectable(Label(priority), priority == selected) && priority != selected)
                    {
                        settings.Priority = priority;
                        changed = true;
                    }
                }
            });
        });
        return changed;
    }

    private static string Label(TargetSelectorPriority priority) =>
        App.Loc(priority.ToLocalizationKey()); // 固定选敌优先级文案

    public void OnSelected() { }
    public void OnDeselected() { }
}
