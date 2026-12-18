using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpActions;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP 设置项键与标准 UI 声明。</summary>
internal static class SamuraiPvpSettings
{
    public const string AutoLeapingLb = "pvp-auto-leaping-lb";
    public const string LeapingKillCount = "pvp-leaping-kill-count";
    public const string LeapingSafetyStop = "pvp-leaping-safety-stop";
    public const string LeapingPause = "pvp-pause-leaping-lb";
    public const string AutoOgiNamikiri = "pvp-auto-oginamikiri";
    public const string AutoMeikyo = "pvp-auto-meikyo";
    public const string AutoChiten = "pvp-auto-chiten";
    public const string AutoSoten = "pvp-auto-soten";
    public const string AutoStun = "pvp-auto-stun";
    public const string AutoSmite = "pvp-auto-smite";
    public const string AutoBloodbath = "pvp-auto-bloodbath";
    public const string AutoSprint = "pvp-auto-sprint";
    public const string AutoSwift = "pvp-auto-swift";
    public const string RoleActionMode = "pvp-role-action-mode";
    public const string RoleActionAuto = "auto";
    public const string RoleActionOff = "off";
    public const string RoleActionSmite = "smite";
    public const string RoleActionBloodbath = "bloodbath";
    public const string RoleActionSwift = "swift";
    public const string AutoPurify = "pvp-auto-purify";
    public const string AutoGuard = "pvp-auto-guard";
    public const string AutoSelfHeal = "pvp-auto-self-heal";
    public const string AutoHiElixir = "pvp-auto-hi-elixir";
    /// <summary>自愈血量阈值（默认 90%）：生命低于该值即进入自保链尝试自愈。</summary>
    public const string SelfHealHpThreshold = "pvp-self-heal-hp-threshold";
    public const string RoleActionContainer = "pvp-role-action-container";
    public const string AutoTarget = "pvp-auto-target";
    public const string TargetPriority = "pvp-target-priority";
    public const string TargetPrioritySmart = "smart";
    public const string TargetPriorityNearest = "nearest";
    public const string TargetPriorityLowestHp = "lowest-hp";
    public const string TargetPriorityMarked = "marked";

    public const string HotkeyToggleLeapingLb = SamuraiPvpCommands.CommandToggleLeapingLb;

    private static readonly IReadOnlyList<UiOption> RoleActionOptions =
    [
        new(RoleActionAuto, "ai.sam.pvp.role_action_auto") { FollowsActiveStatus = true },
        new(RoleActionSmite, "ai.sam.pvp.role_action_smite") { ActiveStatusId = SamuraiPvpActions.RoleSmiteSelectedStatusId },
        new(RoleActionBloodbath, "ai.sam.pvp.role_action_bloodbath") { ActiveStatusId = SamuraiPvpActions.RoleBloodbathSelectedStatusId },
        new(RoleActionSwift, "ai.sam.pvp.role_action_swift") { ActiveStatusId = SamuraiPvpActions.RoleSprintSelectedStatusId },
        new(RoleActionOff, "ai.sam.pvp.role_action_off") { IsOff = true },
    ];

    /// <summary>
    /// 职能技能下拉（猛击 / 浴血 / 敏捷 三选一，互斥）：默认「自动」跟随游戏内当前选中的 PvP 职能技能，
    /// 也可手动指定其一或关闭；旧版三个独立开关若显式关闭仍作为兼容开关生效。
    /// </summary>
    internal static bool IsRoleActionEnabled(ICallbackContext? context, string roleKey)
    {
        var legacyKey = roleKey switch
        {
            RoleActionSmite => AutoSmite,
            RoleActionBloodbath => AutoBloodbath,
            RoleActionSwift => AutoSwift,
            _ => null,
        };
        if (legacyKey is not null && !SettingQuery.ReadBoolOrDefault(context, legacyKey, true))
            return false;

        var mode = SettingQuery.ReadOptionOrDefault(context, RoleActionMode, RoleActionAuto);
        if (string.Equals(mode, RoleActionOff, StringComparison.Ordinal))
            return false;
        if (string.Equals(mode, RoleActionAuto, StringComparison.Ordinal))
            return true;
        return string.Equals(mode, roleKey, StringComparison.Ordinal);
    }

    private static readonly IReadOnlyList<UiOption> TargetPriorityOptions =
    [
        new(TargetPrioritySmart, "ai.sam.pvp.target_priority_smart"),
        new(TargetPriorityNearest, "ai.sam.pvp.target_priority_nearest"),
        new(TargetPriorityLowestHp, "ai.sam.pvp.target_priority_lowest_hp"),
        new(TargetPriorityMarked, "ai.sam.pvp.target_priority_marked"),
    ];

    /// <summary>武士 PvP rotation 的 UI 声明（本地化前缀 ai.sam.pvp）。</summary>
    public static readonly RotationUi Ui = BuildUi();

    private static RotationUi BuildUi() =>
        new AcrStandardUiBuilder()
            .ConfigureStandardOverlayPanes("ai.sam.pvp")
            // PvP 开关面板只保留 PvP 技能开关：爆发/AoE/减伤是 PvE 框架开关，不进 PvP 面板。
            .ExcludeFrameworkToggles(
                FrameworkCombatToggleKeys.AutoMitigation,
                FrameworkCombatToggleKeys.Burst,
                FrameworkCombatToggleKeys.Aoe)
            .AddToggle(
                AutoLeapingLb,
                "ai.sam.pvp.auto_leaping_lb",
                "ai.sam.pvp.short.auto_leaping_lb",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.lb",
                descriptionKey: "ai.sam.pvp.auto_leaping_lb_hint",
                includeInOverlay: true)
            .AddIntSetting(
                LeapingKillCount,
                "ai.sam.pvp.leaping_kill_count",
                defaultValue: 1,
                minimum: 1,
                maximum: 5,
                step: 1,
                sectionKey: "ai.sam.pvp.section.lb",
                descriptionKey: "ai.sam.pvp.leaping_kill_count_hint")
            .AddToggleSetting(
                LeapingSafetyStop,
                "ai.sam.pvp.leaping_safety_stop",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.lb",
                descriptionKey: "ai.sam.pvp.leaping_safety_stop_hint")
            .AddToggleSetting(
                LeapingPause,
                "ai.sam.pvp.pause_leaping_lb",
                defaultValue: false,
                sectionKey: "ai.sam.pvp.section.lb",
                descriptionKey: "ai.sam.pvp.pause_leaping_lb_hint")
            .AddOverlayHotkey(
                HotkeyToggleLeapingLb,
                "ai.sam.pvp.hotkey.toggle_leaping_lb",
                new HotkeyChord(VirtualKeys.VK_S, Control: true, Shift: true),
                Leaping.CanonicalId)
            .AddToggle(
                AutoOgiNamikiri,
                "ai.sam.pvp.auto_oginamikiri",
                "ai.sam.pvp.short.auto_oginamikiri",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.rotation",
                descriptionKey: "ai.sam.pvp.auto_oginamikiri_hint",
                includeInOverlay: true)
            .AddToggle(
                AutoMeikyo,
                "ai.sam.pvp.auto_meikyo",
                "ai.sam.pvp.short.auto_meikyo",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.rotation",
                descriptionKey: "ai.sam.pvp.auto_meikyo_hint",
                includeInOverlay: true)
            .AddToggle(
                AutoChiten,
                "ai.sam.pvp.auto_chiten",
                "ai.sam.pvp.short.auto_chiten",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.rotation",
                descriptionKey: "ai.sam.pvp.auto_chiten_hint",
                includeInOverlay: true)
            .AddToggle(
                AutoSoten,
                "ai.sam.pvp.auto_soten",
                "ai.sam.pvp.short.auto_soten",
                defaultValue: false,
                sectionKey: "ai.sam.pvp.section.rotation",
                descriptionKey: "ai.sam.pvp.auto_soten_hint",
                includeInOverlay: true)
            .AddToggle(
                AutoStun,
                "ai.sam.pvp.auto_stun",
                "ai.sam.pvp.short.auto_stun",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.rotation",
                descriptionKey: "ai.sam.pvp.auto_stun_hint",
                includeInOverlay: true)
            .AddOverlaySelectSetting(
                RoleActionMode,
                "ai.sam.pvp.role_action",
                RoleActionAuto,
                RoleActionOptions,
                sectionKey: "ai.sam.pvp.section.role",
                descriptionKey: "ai.sam.pvp.role_action_hint")
            .AddControl(
                new UiControl(
                    AutoPurify,
                    "ai.sam.pvp.auto_purify",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_purify",
                    SectionKey = "ai.sam.pvp.section.common",
                    DescriptionKey = "ai.sam.pvp.auto_purify_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                },
                includeInOverlay: true)
            .AddControl(
                new UiControl(
                    AutoGuard,
                    "ai.sam.pvp.auto_guard",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_guard",
                    SectionKey = "ai.sam.pvp.section.defense",
                    DescriptionKey = "ai.sam.pvp.auto_guard_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                },
                includeInOverlay: true)
            .AddControl(
                new UiControl(
                    AutoSelfHeal,
                    "ai.sam.pvp.auto_self_heal",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_self_heal",
                    SectionKey = "ai.sam.pvp.section.defense",
                    DescriptionKey = "ai.sam.pvp.auto_self_heal_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                },
                includeInOverlay: true)
            .AddControl(
                new UiControl(
                    SelfHealHpThreshold,
                    "ai.sam.pvp.self_heal_hp_percent",
                    UiControlKind.Integer,
                    SettingValue.FromInt64(90),
                    Minimum: 40,
                    Maximum: 95,
                    Step: 1)
                {
                    SectionKey = "ai.sam.pvp.section.defense",
                    DescriptionKey = "ai.sam.pvp.self_heal_hp_percent_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                })
            .AddControl(
                new UiControl(
                    AutoHiElixir,
                    "ai.sam.pvp.auto_hi_elixir",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_hi_elixir",
                    SectionKey = "ai.sam.pvp.section.defense",
                    DescriptionKey = "ai.sam.pvp.auto_hi_elixir_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                },
                includeInOverlay: true)
            .AddControl(
                new UiControl(
                    AutoSprint,
                    "ai.sam.pvp.auto_sprint",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_sprint",
                    SectionKey = "ai.sam.pvp.section.common",
                    DescriptionKey = "ai.sam.pvp.auto_sprint_hint",
                    HostPageKey = HostPageKeys.PvpCommonSkills,
                },
                includeInOverlay: true)
            .AddControl(
                new UiControl(
                    AutoTarget,
                    "ai.sam.pvp.auto_target",
                    UiControlKind.Toggle,
                    SettingValue.FromBool(true))
                {
                    ShortLabelKey = "ai.sam.pvp.short.auto_target",
                    SectionKey = "ai.sam.pvp.section.target",
                    DescriptionKey = "ai.sam.pvp.auto_target_hint",
                    HostPageKey = HostPageKeys.PvpTargetSelector,
                },
                includeInOverlay: false)
            .AddSetting(
                new UiControl(
                    TargetPriority,
                    "ai.sam.pvp.target_priority",
                    UiControlKind.Select,
                    SettingValue.FromOptionKey(TargetPrioritySmart),
                    Options: TargetPriorityOptions)
                {
                    SectionKey = "ai.sam.pvp.section.target",
                    DescriptionKey = "ai.sam.pvp.target_priority_hint",
                    HostPageKey = HostPageKeys.PvpTargetSelector,
                })
            .AddToggleSetting(
                RoleActionContainer,
                "ai.sam.pvp.role_action_container",
                defaultValue: true,
                sectionKey: "ai.sam.pvp.section.role",
                descriptionKey: "ai.sam.pvp.role_action_container_hint")
            .AddChangelog(
                "1.0.23",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_23.title",
                "ai.sam.pvp.changelog.1_0_23.kaeshi")
            .AddChangelog(
                "1.0.22",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_22.title",
                "ai.sam.pvp.changelog.1_0_22.debounce",
                "ai.sam.pvp.changelog.1_0_22.soten")
            .AddChangelog(
                "1.0.21",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_21.title",
                "ai.sam.pvp.changelog.1_0_21.selfsave",
                "ai.sam.pvp.changelog.1_0_21.soten",
                "ai.sam.pvp.changelog.1_0_21.role",
                "ai.sam.pvp.changelog.1_0_21.recap")
            .AddChangelog(
                "1.0.20",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_20.title",
                "ai.sam.pvp.changelog.1_0_20.dummy")
            .AddChangelog(
                "1.0.19",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_19.title",
                "ai.sam.pvp.changelog.1_0_19.common",
                "ai.sam.pvp.changelog.1_0_19.target")
            .AddChangelog(
                "1.0.18",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_18.title",
                "ai.sam.pvp.changelog.1_0_18.role",
                "ai.sam.pvp.changelog.1_0_18.labels")
            .AddChangelog(
                "1.0.17",
                "2026-12-18",
                "ai.sam.pvp.changelog.1_0_17.title",
                "ai.sam.pvp.changelog.1_0_17.ui")
            .AddChangelog(
                "1.0.16",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_16.title",
                "ai.sam.pvp.changelog.1_0_16.backoff")
            .AddChangelog(
                "1.0.15",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_15.title",
                "ai.sam.pvp.changelog.1_0_15.window",
                "ai.sam.pvp.changelog.1_0_15.lock",
                "ai.sam.pvp.changelog.1_0_15.idle")
            .AddChangelog(
                "1.0.14",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_14.title",
                "ai.sam.pvp.changelog.1_0_14.hold",
                "ai.sam.pvp.changelog.1_0_14.smite",
                "ai.sam.pvp.changelog.1_0_14.heal")
            .AddChangelog(
                "1.0.13",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_13.title",
                "ai.sam.pvp.changelog.1_0_13.cast")
            .AddChangelog(
                "1.0.12",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_12.title",
                "ai.sam.pvp.changelog.1_0_12.hold",
                "ai.sam.pvp.changelog.1_0_12.window")
            .AddChangelog(
                "1.0.11",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_11.title",
                "ai.sam.pvp.changelog.1_0_11.leaping",
                "ai.sam.pvp.changelog.1_0_11.selfsave",
                "ai.sam.pvp.changelog.1_0_11.target")
            .AddChangelog(
                "1.0.10",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_10.title",
                "ai.sam.pvp.changelog.1_0_10.defense")
            .AddChangelog(
                "1.0.9",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_9.title",
                "ai.sam.pvp.changelog.1_0_9.leaping")
            .AddChangelog(
                "1.0.8",
                "2026-12-17",
                "ai.sam.pvp.changelog.1_0_8.title",
                "ai.sam.pvp.changelog.1_0_8.elixir",
                "ai.sam.pvp.changelog.1_0_8.chiten")
            .AddChangelog(
                "1.0.7",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_7.title",
                "ai.sam.pvp.changelog.1_0_7.leaping")
            .AddChangelog(
                "1.0.6",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_6.title",
                "ai.sam.pvp.changelog.1_0_6.meikyo")
            .AddChangelog(
                "1.0.5",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_5.title",
                "ai.sam.pvp.changelog.1_0_5.smite")
            .AddChangelog(
                "1.0.4",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_4.title",
                "ai.sam.pvp.changelog.1_0_4.smite",
                "ai.sam.pvp.changelog.1_0_4.elixir",
                "ai.sam.pvp.changelog.1_0_4.meikyo")
            .AddChangelog(
                "1.0.3",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_3.title",
                "ai.sam.pvp.changelog.1_0_3.sprint",
                "ai.sam.pvp.changelog.1_0_3.swift",
                "ai.sam.pvp.changelog.1_0_3.chiten")
            .AddChangelog(
                "1.0.2",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_2.title",
                "ai.sam.pvp.changelog.1_0_2.target",
                "ai.sam.pvp.changelog.1_0_2.sprint")
            .AddChangelog(
                "1.0.1",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_1.title",
                "ai.sam.pvp.changelog.1_0_1.defense",
                "ai.sam.pvp.changelog.1_0_1.rotation")
            .AddChangelog(
                "1.0.0",
                "2026-12-16",
                "ai.sam.pvp.changelog.1_0_0.title",
                "ai.sam.pvp.changelog.1_0_0.lb",
                "ai.sam.pvp.changelog.1_0_0.rotation")
            .Build();
}
