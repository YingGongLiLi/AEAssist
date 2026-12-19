using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpActions;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpPolicy;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpTargeting;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP oGCD 优先级规则：净化、防御、回复、自动斩铁剑、猛击补刀、残心、控制与职能技能。</summary>
internal static class SamuraiPvpOgcdRules
{
    internal const string RulePurify = "sam.pvp.ogcd.purify";
    internal const string RulePurifyMeikyo = "sam.pvp.ogcd.purify-meikyo";
    internal const string RuleGuard = "sam.pvp.ogcd.guard";
    internal const string RuleSelfHeal = "sam.pvp.ogcd.self-heal";
    internal const string RuleHiElixir = "sam.pvp.ogcd.hi-elixir";
    internal const string RuleLeapingLb = "sam.pvp.ogcd.leaping-lb";
    internal const string RuleSelfSave = "sam.pvp.ogcd.self-save";
    internal const string RuleSmite = "sam.pvp.ogcd.smite";
    internal const string RuleZanshin = "sam.pvp.ogcd.zanshin";
    internal const string RuleStun = "sam.pvp.ogcd.stun";
    internal const string RuleChiten = "sam.pvp.ogcd.chiten";
    internal const string RuleMeikyo = "sam.pvp.ogcd.meikyo";
    internal const string RuleSoten = "sam.pvp.ogcd.soten";
    internal const string RuleBloodbath = "sam.pvp.ogcd.bloodbath";
    internal const string RuleSprint = "sam.pvp.ogcd.sprint";
    internal const string RuleSwift = "sam.pvp.ogcd.swift";

    private const long LeapingSafetyLockoutMs = 1_500;
    private const long LeapingMinIntervalMs = 250;
    private const int LowPlayerHpPercent = 80;
    private const int GuardHpPercent = 55;
    private const int GuardCrowdHpPercent = 70;
    private const int GuardBurstHpPercent = 75;
    private const int GuardBurstDropPercent = 15;
    // 自愈阈值来自 ACR 概览设置（默认 90%）：这里只是读不到设置时的兜底值。
    private const int SelfHealHpPercent = 90;
    // 骤降自愈：短时间掉血 ≥15% 且生命 ≤85% 时不等常规 75% 阈值立即自愈，避免被一轮爆发直接带走。
    private const int SelfHealBurstHpPercent = 85;
    private const int SelfHealBurstDropPercent = 15;
    private const int ElixirHpPercent = 35;
    // 没蓝（MP < 自愈消耗）时圣灵药放宽到 70%：没蓝意味着自愈/净化都用不了，靠血条+蓝条一起判断，
    // 别等血量掉到 35% 才读 4.5 秒圣灵药；蓝够且自愈可用时仍先用瞬发自愈。
    private const int ElixirNoManaHpPercent = 70;
    private const int SwiftHpPercent = 60;
    // 自愈（29711）每次消耗 2000 MP：蓝够时继续自愈，蓝不够（或自愈不可用）才读条军用圣灵药回满。
    private const uint SelfHealMpCost = 2_000;

    // 自保链（全局自保续链 / 净化 / 净化备用明镜 / 圣灵药 / 自愈 / 防御）：任何职能、任何时刻都持续评估，
    // 不绑定斩铁剑或某一种输出模式。oGCD 蓄势链与 GCD 让路判定共用同一组规则，
    // 保证两边口径一致——任一条命中即视为自保技能要出手，蓄势窗口撤销、GCD 让出本帧。
    private static readonly PriorityRule<SamuraiPvpOgcdContext>[] SelfSaveCoreRules =
    [
        new(RulePurify, EvaluatePurify),
        new(RulePurifyMeikyo, EvaluatePurifyMeikyo),
        new(RuleHiElixir, EvaluateHiElixir),
        new(RuleSelfHeal, EvaluateSelfHeal),
        new(RuleGuard, EvaluateGuard),
        // 续链放最后：防御/自愈等直接触发的技能先出手；防御结束后才由它接净化与明镜免控。
        new(RuleSelfSave, EvaluateSelfSave),
    ];

    // 共同技能中的冲刺也属于自保链，但战斗中不能抢占输出/保命队列：放在完整规则链末位（RuleSprint），
    // 脱战赶路则由 EvaluateSprintOnly 单独放行，避免"任何时候别忘了放"变成"永远抢先放"。

    // 地天蓄势停手期间的限制链：只保留斩铁剑与保命相关能力技，避免残心/早天等输出技占用动画锁与插槽
    // 而把斩铁剑挤回排队窗口；冲刺/敏捷也不补（补放会解除冲刺状态）。
    // 猛击是瞬发补刀，击杀收益高于继续等斩铁剑，因此必须保留在蓄势链里（否则残血敌人会在蓄势窗口里跑掉）。
    private static readonly PriorityRule<SamuraiPvpOgcdContext>[] HoldRules =
    [
        new(RuleLeapingLb, EvaluateLeapingLb),
        .. SelfSaveCoreRules,
        new(RuleSmite, EvaluateSmite),
    ];

    // 冲入场时的地天优先窗口：贴脸（敌群重心 ≤15 米）、身边 ≥2 人、斩铁剑还没转好时，
    // 地天（20 秒 CD 的减伤+反击+挂崩破）必须先落地，否则整场会被每帧命中的自愈/净化/眩晕
    // 一直压在后面（实测 nearby=8 地天可用却连续被 purify/self-heal 抢走，整场只放出 9 次）。
    // 只在这个「刚接敌」窗口提前；血量真的见底（≤50%）仍让自保链先行，避免该自愈时先开地天。
    private static ResolverResult EvaluateChitenOpening(in SamuraiPvpOgcdContext ctx)
    {
        if (ctx.HpPercent is <= 50)
            return ResolverResult.NoDecision;
        if (ctx.NearbyEnemies < 2 || ctx.EnemyCentroidDistance > 15f)
            return ResolverResult.NoDecision;
        // 斩铁剑就绪时仍以斩铁剑为先（它在链首已评估过，这里不再抢）。
        return EvaluateChiten(in ctx);
    }

    internal static readonly PriorityRule<SamuraiPvpOgcdContext>[] Rules =
    [
        // 斩铁剑优先级大于一切：只要满足斩杀/人数/崩破/地天规避等条件就立即释放，
        // 不被净化、回复、防御或任何其它职能技能抢先。
        new(RuleLeapingLb, EvaluateLeapingLb),
        // 斩后自保链排在净化之前：斩铁剑落地在敌阵里时先保命，再考虑其它能力技。
        // 先回复再评估防御：自愈是瞬发短复唱，防御是 4 秒 99% 减伤且期间暂停所有动作；
        // 若防御排在前面，只要周围 ≥2 人且血量 ≤60% 就永远先开防御，自愈一次都轮不到。
        .. SelfSaveCoreRules,
        new(RuleSmite, EvaluateSmite),
        new(RuleZanshin, EvaluateZanshin),
        new(RuleStun, EvaluateStun),
        new(RuleChiten, EvaluateChiten),
        new(RuleMeikyo, EvaluateMeikyo),
        new(RuleSoten, EvaluateSoten),
        new(RuleBloodbath, EvaluateBloodbath),
        new(RuleSprint, EvaluateSprint),
        new(RuleSwift, EvaluateSwift),
    ];

    internal static ResolverResult Evaluate(in SamuraiPvpOgcdContext ctx, out string? matchedRuleId)
    {
        // 冲进敌阵的入场窗口：地天优先于自保链落地挂崩破/减伤。该规则与常规地天共用 RuleChiten 标识，
        // 不能在同一优先级规则表内重复登记，故在链首前置评估；未命中时按常规顺序走 Rules/HoldRules。
        if (!ctx.ChitenHold)
        {
            // 斩铁剑仍严格先于入场地天：链首命中即停，与原表顺序一致。
            var leaping = EvaluateLeapingLb(in ctx);
            if (leaping.Outcome != ResolverOutcome.NoDecision)
            {
                matchedRuleId = RuleLeapingLb;
                return leaping;
            }
            var opening = EvaluateChitenOpening(in ctx);
            if (opening.Outcome != ResolverOutcome.NoDecision)
            {
                matchedRuleId = RuleChiten;
                return opening;
            }
        }
        return PriorityChain.Evaluate(ctx.ChitenHold ? HoldRules : Rules, in ctx, out matchedRuleId);
    }

    /// <summary>
    /// 自保链当前是否有技能要出手（供 GCD 通道让路与撤销地天蓄势窗口判定；与 oGCD 通道共用同一组自保规则）。
    /// </summary>
    internal static bool TryEvaluateSelfSave(
        in SamuraiPvpOgcdContext ctx,
        out ResolverResult result,
        out string? matchedRuleId)
    {
        result = PriorityChain.Evaluate(SelfSaveCoreRules, in ctx, out matchedRuleId);
        return result.Outcome == ResolverOutcome.Execute;
    }

    // 地天（29533）是常规减伤/反击技能：有人贴脸且血量有压力、人数 ≥2 或短时间掉血骤降时就开；
    // 早天/回天进场后的窗口见下方 SotenEngage*。
    private const int ChitenBurstDropPercent = 15;
    // 早天/回天进场后的地天窗口：早天入场后 3 秒内（或回天 3201 还在身上）都视为刚接敌，直接开地天反击挂崩破。
    private const long SotenEngageWindowMs = 3_000;
    // 早天入场判定用的敌人重心距离上限（雅尔姆）：确保人已经贴到敌群附近再开地天，不在 20 米外空放。
    private const float SotenEngageCentroidRange = 15f;
    // 浴血模式直接开地天的人数门槛：周围 ≥3 人（原 4 人过严，5v5/大战场小规模接敌常常凑不到）。
    private const int BloodbathChitenCrowd = 3;

    // 职能判定：优先读游戏内 4486/4487/4488 标记；读不到时退回 ACR 概览的显式下拉（自动模式返回 auto）。
    private static string ResolveRoleKey(in SamuraiPvpOgcdContext ctx)
    {
        if (ctx.RoleSelection != 0)
        {
            return ctx.RoleSelection switch
            {
                RoleSmiteSelectedStatusId => SamuraiPvpSettings.RoleActionSmite,
                RoleSprintSelectedStatusId => SamuraiPvpSettings.RoleActionSwift,
                RoleBloodbathSelectedStatusId => SamuraiPvpSettings.RoleActionBloodbath,
                _ => SamuraiPvpSettings.RoleActionAuto,
            };
        }
        return SettingQuery.ReadOptionOrDefault(
            ctx.Context, SamuraiPvpSettings.RoleActionMode, SamuraiPvpSettings.RoleActionAuto);
    }

    private static bool RoleIs(in SamuraiPvpOgcdContext ctx, uint statusId, string settingRole) =>
        ctx.RoleSelection != 0
            ? ctx.RoleSelection == statusId
            : string.Equals(ResolveRoleKey(in ctx), settingRole, StringComparison.Ordinal);

    // 1. 自动净化（29056）：自身带有可解除异常状态（眩晕/加重/止步/沉默/睡眠/冻结/自然的奇迹）时立刻解控。
    private static ResolverResult EvaluatePurify(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoPurify, true))
            return ResolverResult.NoDecision;
        if (!ctx.HasPurifyableDebuff)
            return ResolverResult.NoDecision;
        return ReadySelf(ctx.Frame, Purify)
            ? OgcdSelfIdle(Purify)
            : ResolverResult.NoDecision;
    }

    // 1b. 明镜止水作为净化的备用解控：净化在冷却中（或当前不可用）且自身带有可净化异常时，
    //     改用明镜止水（29536）获得 3 秒免疫可净化异常与击退/吸引，并接天道雪月花预备。
    //     不需要目标、不要求站定；若明镜止水已变为天道雪月花（预备中）则不会误按。
    private static ResolverResult EvaluatePurifyMeikyo(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoPurify, true))
            return ResolverResult.NoDecision;
        if (!ctx.HasPurifyableDebuff)
            return ResolverResult.NoDecision;
        if (ReadySelf(ctx.Frame, Purify))
            return ResolverResult.NoDecision;
        if (!Ready(ctx.Frame, Meikyo, out var resolved) || resolved != MeikyoId)
            return ResolverResult.NoDecision;
        return OgcdSelfIdle(Meikyo);
    }

    // 2. 自动防御（29054 / 29735）：开启 4 秒 99% 减伤；防御期间由策略暂停其它动作。
    //    触发口径：生命 ≤55%（身边有敌人）；生命 ≤70% 且（周围 ≥2 敌人 或 自愈不可用）；或短时间掉血 ≥15% 且生命 ≤75%。
    //    最后一条针对上一局"满血被一轮爆发直接带走、单帧跨过原 45% 阈值"的情况：掉血过快时不再等低血量。
    private static ResolverResult EvaluateGuard(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoGuard, true))
            return ResolverResult.NoDecision;
        if (ctx.NearbyEnemies < 1)
            return ResolverResult.NoDecision;
        var hp = ctx.HpPercent;
        var burst = hp is <= GuardBurstHpPercent && ctx.RecentHpDropPercent >= GuardBurstDropPercent;
        // 空间态势：正在撤退（被追着打）时同样按人群压力处理，不等第二个人贴上来才防御。
        var retreating = ctx.Movement == SamuraiPvpMovementState.Retreating;
        var needed = hp is <= GuardHpPercent
            || (hp is <= GuardCrowdHpPercent && (ctx.NearbyEnemies >= 2 || retreating || !ReadySelf(ctx.Frame, SelfHeal)))
            || burst;
        if (!needed)
            return ResolverResult.NoDecision;
        if (ReadySelf(ctx.Frame, Guard))
            return OgcdSelfIdle(Guard);
        return ReadySelf(ctx.Frame, GuardAlt)
            ? OgcdSelfIdle(GuardAlt)
            : ResolverResult.NoDecision;
    }

    // 3. 自动自愈（29711）：生命不高于概览设置的阈值（默认 90%）时使用对战专用回复动作（瞬发、10 秒复唱、耗 2000 MP）；
    //    短时间掉血 ≥15% 且生命 ≤85% 的骤降场景同样立即触发，不等常规阈值。
    private static ResolverResult EvaluateSelfHeal(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoSelfHeal, true))
            return ResolverResult.NoDecision;
        if (ctx.HpPercent is not { } hp)
            return ResolverResult.NoDecision;
        var threshold = Math.Clamp(
            (int)SettingQuery.ReadIntOrDefault(ctx.Context, SamuraiPvpSettings.SelfHealHpThreshold, SelfHealHpPercent),
            40,
            95);
        var burst = hp <= SelfHealBurstHpPercent && ctx.RecentHpDropPercent >= SelfHealBurstDropPercent;
        if (hp > threshold && !burst)
            return ResolverResult.NoDecision;
        return ReadySelf(ctx.Frame, SelfHeal)
            ? OgcdSelfIdle(SelfHeal)
            : ResolverResult.NoDecision;
    }

    // 3. 自动军用圣灵药（29055）：血条与蓝条结合判断。
    //    - 生命不高于 35%：常规读条回满体力与魔力；
    //    - 没蓝（MP < 自愈消耗 2000，自愈/净化都放不出）且生命 ≤70%：同样交圣灵药，同时回血回蓝；
    //    - 蓝够且周围有人时先用瞬发自愈，不读 4.5 秒圣灵药（原逻辑保留）。
    private static ResolverResult EvaluateHiElixir(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoHiElixir, true))
            return ResolverResult.NoDecision;
        if (ctx.HpPercent is not { } hp)
            return ResolverResult.NoDecision;
        var hasMana = HasMpForSelfHeal(ctx.Frame);
        var needed = hp <= ElixirHpPercent || (!hasMana && hp <= ElixirNoManaHpPercent);
        if (!needed)
            return ResolverResult.NoDecision;
        if (hasMana && ctx.NearbyEnemies > 0)
            return ResolverResult.NoDecision;
        // 军用圣灵药需 4.5 秒读条：移动中或宿主暂缓读条时不提交，避免被 Movement 取消后反复重试。
        if (ctx.Frame.Player.IsMoving == true || ctx.Frame.HoldCasts)
            return ResolverResult.NoDecision;
        return ReadySelf(ctx.Frame, HiElixir)
            ? OgcdSelfIdle(HiElixir)
            : ResolverResult.NoDecision;
    }

    // 是否还有蓝继续自愈（读不到 MP 时退回按自愈是否可用判断）。
    private static bool HasMpForSelfHeal(ICombatFrame frame) =>
        frame.Player.CurrentMp is { } mp ? mp >= SelfHealMpCost : ReadySelf(frame, SelfHeal);

    // 0. 自动斩铁剑（最高优先级）：极限槽满且主目标带有我方崩破，5 米溅射范围内「按减伤/护盾/免死估算能被这一刀斩杀」的
    //    人数达到阈值时释放；带免死/无敌/保护的目标不计入可杀数，带减伤/护盾的目标按估算伤害与当前体力比较。
    internal static ResolverResult EvaluateLeapingLb(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoLeapingLb, true))
            return ResolverResult.NoDecision;
        if (ctx.LeapingPaused)
            return ResolverResult.NoDecision;
        if (!ReadyEnemy(ctx.Frame, Leaping, out _))
            return ResolverResult.NoDecision;
        // 低血禁斩（参考插件 NoCastLowHp=35%）：刀还没落地人先走了——施放要站定约 1 秒动画锁，
        // 落地还有硬直，低血时跳进人堆这一刀的期望是负的，先让保命链把血线拉回来。
        if (ctx.HpPercent is <= LeapingNoCastLowHpPercent)
            return ResolverResult.NoDecision;
        // 各职能改变斩铁剑门槛（崩破硬门槛始终由 SelectLeapingTarget 保证）：
        // 猛击：按设置阈值，且把「斩完剩一口气、猛击能补掉」的目标计入可杀数（估算已考虑减伤/护盾）；
        // 敏捷：只要有一个能被这一刀直接斩杀的目标就马上斩（不算猛击补刀）；
        // 浴血：正常抬高预期阈值（等更多人上当吃崩破）；血线快速掉到 ≤50% 时只要有带崩破的目标就斩。
        var roleKey = ResolveRoleKey(in ctx);
        var allowSmiteFinisher = roleKey is not (SamuraiPvpSettings.RoleActionSwift or SamuraiPvpSettings.RoleActionBloodbath);
        // 拼命模式（含 6 秒锁存）：不再「让一让」，也不等熟/不等拉开——已经快死了，这一刀是换命/止损。
        var desperate = ctx.Desperate || SamuraiPvpTargeting.IsDesperate(ctx.Frame);
        // 传入目标锁（600ms 内保持同一目标）与自身风险档（进入候选综合评分的风险成本）。
        if (SelectLeapingTarget(ctx.Frame, allowSmiteFinisher, ctx.LeapingLockId, ctx.Risk) is not { } selected)
            return ResolverResult.NoDecision;
        // 斩铁剑 5 米溅射会波及主目标旁边的敌人：若旁边有处于地天的敌方武士，这一刀不打。
        if (HasChitenEnemyInLeapingSplash(ctx.Frame, selected.Target))
            return ResolverResult.NoDecision;
        var requiredKills = ctx.LeapingKillCount;
        if (roleKey == SamuraiPvpSettings.RoleActionSwift)
        {
            requiredKills = 1;
        }
        else if (roleKey == SamuraiPvpSettings.RoleActionBloodbath)
        {
            var bloodbathEmergency = ctx.HpPercent is <= 50 && ctx.RecentHpDropPercent >= 15;
            requiredKills = bloodbathEmergency ? 0 : Math.Max(2, ctx.LeapingKillCount + 1);
        }
        if (selected.KillCount < requiredKills)
            return ResolverResult.NoDecision;

        // 安全门槛（参考 OTFFXIVTools.PvpZantetsuken）：拼命模式下不再「让一让」——已经快死了，
        // 这一刀是换命/止损；其余情况先过两道「送人头」拦截：
        var targetDistance = SamuraiPvpTargeting.HitboxDistance(ctx.Frame, selected.Target) ?? ctx.Distance ?? 0f;
        // 1) 被围攻收手：目标周围 12 米内我方 ≥ 敌方×3、血量 ≤80%、不在射程边缘 → 队友会先收掉，省下极限槽。
        if (!desperate
            && SamuraiPvpTargeting.AllyChaseBlocked(ctx.Frame, selected.Target, targetDistance, selected.TargetHpPercent))
        {
            return ResolverResult.NoDecision;
        }
        // 2) 落点风险：不再用 0.62 一刀切禁单杀（战场密度基线就把风险顶到 0.7，会把所有好机会否掉）。
        //    风险已计入候选评分的 riskCost，这里只拦两类真送人头：
        //    a) 极端危险落点（≥0.85：残血深插敌阵、身边无队友）——多杀也谨慎，单杀一律不交；
        //    b) 高危落点（≥0.62）但机会质量差（score < 质量线）——为低价值单杀跳进去不划算。
        //    高分机会（如 score 900+、斩掉满血关键目标）即使落在 0.72 风险也放行。
        if (!desperate
            && selected.KillCount < 2
            && (selected.LandingRisk >= SamuraiPvpTargeting.LandingRiskExtreme
                || (selected.LandingRisk >= SamuraiPvpTargeting.LandingRiskHigh
                    && selected.Score < SamuraiPvpTargeting.LeapingQualityScore)))
        {
            return ResolverResult.NoDecision;
        }

        var lockoutMs = ctx.LeapingSafetyStop ? LeapingSafetyLockoutMs : LeapingMinIntervalMs;
        if (ctx.LastLeapingAtMs != long.MinValue
            && ctx.Frame.Header.SampledAtMs - ctx.LastLeapingAtMs < lockoutMs)
        {
            return ResolverResult.NoDecision;
        }

        if (!TargetQuery.CanReach(ctx.Frame, Leaping.Key, selected.Target.ObjectId, true))
            return ResolverResult.NoDecision;
        // 允许在 GCD 就绪的空闲窗口直接插：宿主 Gcd 通道先于 Ogcd 通道求值，若不带此标记，
        // GCD 已转好时斩铁剑会被判定为"oGCD 插槽容量为 0"而拒绝（WindowUnavailable）。
        return ResolverResult.Execute(OgcdOnTarget(Leaping, selected.Target).Intent with { AllowIdleOgcd = true });
    }

    // 0b. 全局自保链（参考 pvpza SelfSave）：不绑定斩铁剑，也不绑定任何职能/输出模式；任何时刻身处危险都按顺序
    //     防御 → 防御结束切净化 → 净化免控快结束切明镜止水。每一步之前都重新判断"还在不在危险里"
    //     （12 米内有敌人、生命 ≤70% 或近期掉血 ≥10%）；脱离危险立即停链。
    //     斩铁剑落地只是让"已经在敌阵里"这一事实更明确，因此仍会参与危险判定，但不再是启动条件。
    internal static ResolverResult EvaluateSelfSave(in SamuraiPvpOgcdContext ctx)
    {
        var frame = ctx.Frame;
        var now = frame.Header.SampledAtMs;
        var hpCritical = ctx.HpPercent is <= SelfSaveGuardHpPercent;
        var danger = CountNearbyEnemies(frame, SelfSaveDangerRadius) >= 1
            || hpCritical
            || ctx.RecentHpDropPercent >= SelfSaveHpDropPercent;
        if (!danger)
            return ResolverResult.NoDecision;

        var guardActive = HasSelfStatus(frame, GuardStatusId);
        var guardUsedAt = LastActionOccurredAtMs(frame, Guard.Key, SelfSaveTotalMs)
            ?? LastActionOccurredAtMs(frame, GuardAlt.Key, SelfSaveTotalMs);
        // 斩后链的历史只用于"同一轮链"排序：若斩铁剑之后又开过防御，从防御这一轮继续。
        var leapingAt = LastActionOccurredAtMs(frame, Leaping.Key, SelfSaveTotalMs);
        var guardSince = guardUsedAt is { } g && (leapingAt is null || g >= leapingAt) ? g : 0;

        // 第一步的常规"开防御"由 RuleGuard 处理（保持原有阈值与优先级）；
        // 斩铁剑刚落地且仍在敌阵时，即使没有防御历史也从这条自保链接手开防御。
        if (guardSince == 0 && !guardActive && leapingAt is not null
            && (CountNearbyEnemies(frame, SelfSaveCrowdRadius) >= 2 || hpCritical))
        {
            if (ReadySelf(frame, Guard))
                return OgcdSelfIdle(Guard);
            if (ReadySelf(frame, GuardAlt))
                return OgcdSelfIdle(GuardAlt);
        }

        // 防御还在生效：不提前进入净化/明镜，避免把 4 秒 99% 减伤的续链浪费掉。
        if (guardSince == 0 || guardActive)
            return ResolverResult.NoDecision;

        var purifyAt = LastActionOccurredAtMs(frame, Purify.Key, SelfSaveTotalMs);
        if (purifyAt is not { } purifyUsed || purifyUsed < guardSince)
        {
            // 第二步：防御结束后仍在危险里，主动交净化续免控（不等身上出现异常状态）。
            if (ReadySelf(frame, Purify))
                return OgcdSelfIdle(Purify);
            // 净化在冷却/没有充能时不能就此断链：改用明镜止水接 3 秒免控（同时接天道雪月花），
            // 否则防御一结束就裸奔，下一轮控制必吃满。
            if (Ready(frame, Meikyo, out var fallbackResolved) && fallbackResolved == MeikyoId)
                return OgcdSelfIdle(Meikyo);
            return ResolverResult.NoDecision;
        }

        // 第三步：净化免控 3 秒快结束且仍在危险里，切明镜止水续 3 秒免控。
        if (now - purifyUsed >= SelfSavePurifyDurationMs - SelfSavePurifyLeadMs
            && now - purifyUsed <= SelfSavePurifyDurationMs + SelfSaveMeikyoGraceMs
            && Ready(frame, Meikyo, out var resolved)
            && resolved == MeikyoId)
        {
            return OgcdSelfIdle(Meikyo);
        }
        return ResolverResult.NoDecision;
    }

    // 2. 必杀剑·地天（29533）：低血量或附近有多名敌人时开启反伤与减伤，触发残心预备。
    private static ResolverResult EvaluateChiten(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoChiten, true))
            return ResolverResult.NoDecision;
        if (ctx.HasZanshinProc || ctx.HasChitenBuff)
            return ResolverResult.NoDecision;
        if (ctx.NearbyEnemies < 1)
            return ResolverResult.NoDecision;
        // 地天（29533）本身就是常规减伤/反击技能（20 秒冷却）：平时有人贴脸、血量有压力或短时间掉血骤降就开，
        // 不再强制等到斩铁剑就绪/快转好才开——旧逻辑把地天绑死在斩铁剑对轴上，斩铁剑还早时整段不开，
        // 挨打时白白少一个 4 秒减伤+反伤。
        // 浴血模式早天进场后，周围 ≥3 人直接开地天反击，靠挨打回血并给敌人挂崩破。
        var roleKey = ResolveRoleKey(in ctx);
        var bloodbathCrowd = ctx.NearbyEnemies >= BloodbathChitenCrowd
            && roleKey == SamuraiPvpSettings.RoleActionBloodbath;
        // 早天（29532）入场 / 身上带着回天（3201）：刚接敌就开地天，让 4 秒反击窗口覆盖接敌第一轮集火，
        // 反击给攻击者挂崩破后再接斩铁剑。这是「早天入场要开地天」的主路径。
        var sotenEngage = (ctx.HasEcho
                || FrameQuery.RecentlyUsedAction(ctx.Frame, Soten.Key, SotenEngageWindowMs))
            && ctx.EnemyCentroidDistance <= SotenEngageCentroidRange;
        var pressured = ctx.HpPercent is <= LowPlayerHpPercent
            || ctx.NearbyEnemies >= 2
            || ctx.RecentHpDropPercent >= ChitenBurstDropPercent;
        if (!sotenEngage && !bloodbathCrowd && !pressured)
            return ResolverResult.NoDecision;
        if (!Ready(ctx.Frame, Chiten, out var resolved) || resolved != ChitenId)
            return ResolverResult.NoDecision;
        return OgcdSelf(Chiten);
    }

    /// <summary>评估地天规则本身是否会在本帧出手（供 GCD 通道让位：早天入场当帧先让 oGCD 落下地天再打回天三式）。</summary>
    internal static bool TryEvaluateChiten(in SamuraiPvpOgcdContext ctx, out ResolverResult result)
    {
        result = EvaluateChiten(in ctx);
        return result.Outcome == ResolverOutcome.Execute;
    }

    // 2. 残心（41577）：地天反击触发后的强力回复与伤害；8 米扇形 AoE，附近有地天敌方武士时停手。
    private static ResolverResult EvaluateZanshin(in SamuraiPvpOgcdContext ctx)
    {
        if (!ctx.HasZanshinProc)
            return ResolverResult.NoDecision;
        if (HasNearbyChitenEnemy(ctx.Frame, ZanshinRange))
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > ZanshinRange)
        {
            return ResolverResult.NoDecision;
        }

        return ReadyHostile(ctx.Frame, Zanshin, target, distance, ZanshinRange, out _)
            ? OgcdOnTarget(Zanshin, target)
            : ResolverResult.NoDecision;
    }

    // 4. 明镜止水（29536）：主要作为净化的平替（见 RulePurifyMeikyo），只在周围人不多时作为输出手段。
    //    - 人多（≥3）：保留给净化，不主动当输出开；只有净化本身不可用（冷却/没蓝）时才主动开出来顶控，
    //      此时它就是唯一免控底牌，不要求站定或贴近（瞬发自身能力技）。
    //    - 周围人不多（<3）：可作输出手段，但必须保证开出来就能接出天道雪月花（41454 → 41455）：
    //      目标在终结射程（OgiRange 8 米）内且玩家已停稳。实测整场 6 次明镜 0 次天道雪月花，
    //      全是移动中或目标在 20 米外时开的，开出来读不出就被移动打断/目标跑掉白白浪费。
    private static ResolverResult EvaluateMeikyo(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoMeikyo, true))
            return ResolverResult.NoDecision;
        if (ctx.HasTendoProc || ctx.HasMeikyoFinisherPending)
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > SotenRange)
        {
            return ResolverResult.NoDecision;
        }
        if (!Ready(ctx.Frame, Meikyo, out var resolved) || resolved != MeikyoId)
            return ResolverResult.NoDecision;

        if (ctx.NearbyEnemies >= 3)
            return ReadySelf(ctx.Frame, Purify) ? ResolverResult.NoDecision : OgcdSelf(Meikyo);

        if (distance > OgiRange)
            return ResolverResult.NoDecision;
        if (ctx.Frame.Player.IsMoving == true || ctx.CastUnstable || ctx.Frame.HoldCasts)
            return ResolverResult.NoDecision;
        return OgcdSelf(Meikyo);
    }

    // 5. 必杀剑·早天（29532）：没有回天且在 20 米射程内时使用，获取 10 秒回天并提供接近手段。
    private static ResolverResult EvaluateSoten(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoSoten, false))
            return ResolverResult.NoDecision;
        // 自动早天时只在连击回到雪风起手点释放：进场后用雪风→月光→花车的多段控制接敌，
        // 而不是在花车段打断连击（手动早天不受此限制）。
        if (ctx.ComboStage != 0)
            return ResolverResult.NoDecision;
        if (ctx.HasEcho)
            return ResolverResult.NoDecision;
        // 明镜止水/天道雪月花与回返窗口内不放早天：先让明镜止水直接接出终结+回返，
        // 否则早天会在两者之间插队（实测把终结推迟 0.7–1.3 秒，还把回天拖到 10 秒快过期才用掉）。
        if (ctx.HasTendoProc || ctx.HasMeikyoFinisherPending)
            return ResolverResult.NoDecision;
        // 空间态势：正在远离敌群撤退时不自动早天掉头冲回去，避免把脱战变成送头。
        if (ctx.Movement == SamuraiPvpMovementState.Retreating)
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > SotenRange)
        {
            return ResolverResult.NoDecision;
        }

        return ReadyHostile(ctx.Frame, Soten, target, distance, SotenRange, out _)
            ? OgcdOnTarget(Soten, target)
            : ResolverResult.NoDecision;
    }

    // 6. 刀背击打（29535）：目标未带有踉跄时使用，或用于打断正在读条的敌方玩家。
    private static ResolverResult EvaluateStun(in SamuraiPvpOgcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoStun, true))
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > StunRange)
        {
            return ResolverResult.NoDecision;
        }
        if (HasStatus(ctx.Frame, target.ObjectId, StaggerStatusId) && !IsCasting(target))
            return ResolverResult.NoDecision;

        return ReadyHostile(ctx.Frame, Stun, target, distance, StunRange, out _)
            ? OgcdOnTarget(Stun, target)
            : ResolverResult.NoDecision;
    }

    // 6. 职能猛击（43248）：优先补人头。射程 10 米内生命不高于 25%（满威力线）的敌方玩家中选生命百分比最低者。
    // 通过容器 43259 施放当前 PvP 配置选中的职能技能（国服 7.2 近战职能技能三选一），关闭容器开关则直按 43248。
    // 容器只会发动选中那一个子技能：若自身状态表明选中的是浴血/敏捷，按容器会放错技能，直接跳过。
    private static ResolverResult EvaluateSmite(in SamuraiPvpOgcdContext ctx)
    {
        if (!SamuraiPvpSettings.IsRoleActionEnabled(ctx.Context, SamuraiPvpSettings.RoleActionSmite))
            return ResolverResult.NoDecision;
        if (ctx.SmiteTarget is not { } target
            || ctx.SmiteDistance is not { } distance
            || distance > SmiteRange)
        {
            return ResolverResult.NoDecision;
        }
        var selectedRole = RoleSelectionStatus(ctx.Frame);
        if (selectedRole != 0 && selectedRole != RoleSmiteSelectedStatusId)
            return ResolverResult.NoDecision;

        // 容器 43259 的快照经 replace 解析为当前选中的子技能；只有解析结果就是猛击（43248）且猛击
        // 自身就绪（冷却/资源，对应参考插件 ReadFinisherRecast(43248) 与 FinisherReady）时才走容器提交。
        // 解析结果不是猛击（选了浴血/敏捷，或当前客户端不提供替换解析）时退回直按猛击条目 43248。
        // 两条路径最终提交的都是宿主可校验的实际动作 43248：容器本身无目标/射程元数据，
        // 拿 43259 直接去做 IsReadyOnTarget 会被原生判定不可用（日志 ready=False）。
        if (ctx.UseRoleActionContainer && ContainerReady(ctx.Frame))
            return OgcdOnTargetIdle(RoleActionContainer, target);
        if (ReadyHostile(ctx.Frame, Smite, target, distance, SmiteRange, out _))
            return OgcdOnTargetIdle(Smite, target);
        return ResolverResult.NoDecision;
    }

    /// <summary>
    /// 对战专用职能技能容器（43259）能否作为猛击入口提交：快照存在且已解锁、替换解析出的实际动作
    /// 就是猛击（43248），并且 43248 自身就绪（或已过冷却且资源足够）。
    /// </summary>
    internal static bool ContainerReady(ICombatFrame frame)
    {
        if (IsPlayerActionLocked(frame))
            return false;
        if (FrameQuery.Action(frame, RoleActionContainer.Key) is not
            {
                Availability: Availability.Available,
                ResolvedId: > 0,
                IsUnlocked: true,
            } container)
        {
            return false;
        }
        if (container.ResolvedId != SmiteId)
            return false;
        // 实测冷却残值 >0 时 IsUsable=False 但 IsOffCooldown 仍为真，继续放行会每帧提交被原生拒绝；
        // 等真实冷却归零后再交容器。
        if (FrameQuery.Action(frame, Smite.Key) is { CooldownRemainingMs: > 0 })
            return false;
        return FrameQuery.ActionReadyForExplicitTarget(frame, Smite.Key);
    }

    // 12. 职能浴血（43246）：自身血量偏低或附近有多名敌人时使用；仅当 PvP 职能选中浴血时才能发动，
    //     开启容器时通过 43259 发动，否则直按 43246。
    private static ResolverResult EvaluateBloodbath(in SamuraiPvpOgcdContext ctx)
    {
        if (!SamuraiPvpSettings.IsRoleActionEnabled(ctx.Context, SamuraiPvpSettings.RoleActionBloodbath))
            return ResolverResult.NoDecision;
        if (ctx.NearbyEnemies < 1)
            return ResolverResult.NoDecision;
        if (!(ctx.HpPercent is <= LowPlayerHpPercent + 5 || ctx.NearbyEnemies >= 2))
            return ResolverResult.NoDecision;
        var selectedRole = RoleSelectionStatus(ctx.Frame);
        if (selectedRole != 0 && selectedRole != RoleBloodbathSelectedStatusId)
            return ResolverResult.NoDecision;
        if (ctx.UseRoleActionContainer && ReadySelf(ctx.Frame, RoleActionContainer))
            return OgcdSelf(RoleActionContainer);
        return ReadySelf(ctx.Frame, Bloodbath)
            ? OgcdSelf(Bloodbath)
            : ResolverResult.NoDecision;
    }

    // 13. 自动冲刺（29057）：PvP 通用冲刺 +50% 移速且持续永久，但再次使用或发动其它技能都会解除。
    //     因此只要没有冲刺状态（1342）就补放一次：脱战赶路、战斗中技能后掉状态都会立刻续上；
    //     已带有 1342 时不再按，避免再次使用把冲刺自己取消。与敏捷（43247）完全独立，互不阻塞。
    private static ResolverResult EvaluateSprint(in SamuraiPvpOgcdContext ctx) =>
        EvaluateSprint(ctx.Frame, ctx.Context, idleAllowed: false);

    private static ResolverResult EvaluateSprint(ICombatFrame frame, ICallbackContext? context, bool idleAllowed)
    {
        if (!SettingQuery.ReadBoolOrDefault(context, SamuraiPvpSettings.AutoSprint, true))
            return ResolverResult.NoDecision;
        if (HasSelfStatus(frame, PvpSprintStatusId))
            return ResolverResult.NoDecision;
        if (!ReadySelf(frame, Dash))
            return ResolverResult.NoDecision;
        // 脱战走 Pull 队列时 GCD 周期尚未开始，宿主按"空闲 oGCD 窗口"放行，需要显式声明 AllowIdleOgcd。
        return idleAllowed
            ? ResolverResult.Execute(OgcdSelf(Dash).Intent with { AllowIdleOgcd = true })
            : OgcdSelf(Dash);
    }

    // 14. 自动敏捷（43247）：PvP 职能三选一中的敏捷，+100% 移速 4 秒并免疫可净化异常与击退/吸引。
    //     与冲刺分开：独立开关、独立触发、不被 1342 冲刺状态阻塞（也不阻塞冲刺续放）。
    //     仅当 PvP 职能选中敏捷时可用；残血、带可净化异常或移动追击目标时使用，通过容器 43259 发动。
    private static ResolverResult EvaluateSwift(in SamuraiPvpOgcdContext ctx)
    {
        if (!SamuraiPvpSettings.IsRoleActionEnabled(ctx.Context, SamuraiPvpSettings.RoleActionSwift))
            return ResolverResult.NoDecision;
        if (HasSelfStatus(ctx.Frame, SwiftStatusId))
            return ResolverResult.NoDecision;
        var selectedRole = RoleSelectionStatus(ctx.Frame);
        if (selectedRole != 0 && selectedRole != RoleSprintSelectedStatusId)
            return ResolverResult.NoDecision;

        var moving = ctx.Frame.Player.IsMoving == true;
        var lowHp = ctx.HpPercent is <= SwiftHpPercent;
        var chasing = ctx.Distance is > MeleeRange and <= SotenRange;
        // 防御快过期时补敏捷：敏捷自带免控与移速，正好接住防御结束后的空窗。
        var guardExpiring = ctx.GuardRemainingMs is > 0 and <= 1_000;
        var mode = ctx.Movement is SamuraiPvpMovementState.Retreating or SamuraiPvpMovementState.Chasing;
        if (!(lowHp || guardExpiring || ctx.HasPurifyableDebuff || mode || (moving && chasing)))
            return ResolverResult.NoDecision;

        if (ctx.UseRoleActionContainer && ReadySelf(ctx.Frame, RoleActionContainer))
            return OgcdSelf(RoleActionContainer);
        return ReadySelf(ctx.Frame, Sprint)
            ? OgcdSelf(Sprint)
            : ResolverResult.NoDecision;
    }

    // 脱战（尚未进战 / 已脱离战斗）时只评估自动冲刺（维持 29057 状态），不主动攻击附近敌人。
    internal static ResolverResult EvaluateSprintOnly(ICombatFrame frame, ICallbackContext? context, out string? matchedRuleId)
    {
        var result = EvaluateSprint(frame, context, idleAllowed: true);
        matchedRuleId = result.Outcome == ResolverOutcome.Execute ? RuleSprint : null;
        return result;
    }
}
