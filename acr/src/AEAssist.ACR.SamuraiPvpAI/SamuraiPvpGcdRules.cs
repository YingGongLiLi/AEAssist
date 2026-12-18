using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpActions;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpPolicy;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpTargeting;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP GCD 优先级规则：天道回返/雪月花、奥义斩浪、回天三式与雪风连击。</summary>
internal static class SamuraiPvpGcdRules
{
    internal const string RuleChitenHold = "sam.pvp.gcd.chiten-hold";
    internal const string RuleSelfSaveYield = "sam.pvp.gcd.self-save-yield";
    internal const string RuleChitenEngageYield = "sam.pvp.gcd.chiten-engage-yield";
    internal const string RuleKaeshi = "sam.pvp.gcd.kaeshi";
    internal const string RuleStunOgi = "sam.pvp.gcd.stun-oginamikiri";
    internal const string RuleOgi = "sam.pvp.gcd.oginamikiri";
    internal const string RuleEcho = "sam.pvp.gcd.echo-combo";
    internal const string RuleCombo = "sam.pvp.gcd.yukikaze-combo";

    // 被围（10 米内 ≥3 敌人）时不起手读条技：奥义斩浪本体（29530）与天道雪月花（41454）都要读条
    // 约 1.5 秒，读条期间角色被锁住无法走位。用户明确要求「被围时别卡我移动，让我走」——
    // 这种局面改用瞬发的回天三式/连击/居合，随时能边打边撤。回返斩浪（29531）与天道回返（41455）
    // 是瞬发跟进技，不受此限制。
    private const int CastCrowdEnemies = 3;

    // 被围时天道雪月花的血量下限：低于等于该值站桩读条等于送人头，让位保命链；高于该值允许搏连招。
    private const int MeikyoCastMinHpPercent = 55;

    private static bool Surrounded(in SamuraiPvpGcdContext ctx) =>
        CountNearbyEnemies(ctx.Frame, NearbyEnemyRadius) >= CastCrowdEnemies;

    internal static readonly PriorityRule<SamuraiPvpGcdContext>[] Rules =
    [
        new(RuleKaeshi, Kaeshi),
        new(RuleStunOgi, StunOgiFollowUp),
        new(RuleOgi, OgiNamikiriStrike),
        new(RuleEcho, EchoCombo),
        new(RuleCombo, YukikazeCombo),
    ];

    internal static ResolverResult Evaluate(in SamuraiPvpGcdContext ctx, out string? matchedRuleId) =>
        PriorityChain.Evaluate(Rules, in ctx, out matchedRuleId);

    // 明镜止水预备：先打天道雪月花（41454），随后接天道回返雪月花（41455）。
    private static ResolverResult Kaeshi(in SamuraiPvpGcdContext ctx)
    {
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > OgiRange)
        {
            return ResolverResult.NoDecision;
        }

        if (ctx.HasTendoProc)
        {
            // 天道雪月花（41454）需读条：移动中、宿主暂缓读条或刚被打断的退避期内不提交。
            // 否则会被 Movement/受控取消 → ready=False/suppressed → 每帧重试，形成死循环卡住动画锁与窗口。
            // 实战中天道 proc 在起手瞬间就被消耗，读条一旦被移动打断整套明镜连招（41454→41455）直接作废。
            if (ctx.Frame.Player.IsMoving == true || ctx.CastBackoff || ctx.Frame.HoldCasts)
                return ResolverResult.NoDecision;
            // 被围读条：天道雪月花是明镜连招的唯一起手（41454→41455），proc 窗口约 15 秒且全场都在被围，
            // 若被围一刀切禁读，整场 41454 会一次都打不出来（实测一场 19 分钟 0 次）。
            // 这里改为：只要玩家已停稳（上方 IsMoving/CastUnstable 已保证）且血量健康，被围也允许读条；
            // 只有血量掉到危险线（站桩读条等于送人头）时才让位保命链。奥义斩浪是纯输出，仍保留被围禁读。
            if (Surrounded(in ctx)
                && (FrameQuery.HpPercent(ctx.Frame.Player) ?? 100) <= MeikyoCastMinHpPercent)
                return ResolverResult.NoDecision;
            if (!ReadyHostile(ctx.Frame, MeikyoFinisher, target, distance, OgiRange, out _))
                return ResolverResult.NoDecision;
            // 玩家已经停下、但停稳还不足 CastStationaryMs：GCD 通道停手等停稳，而不是让回天三式/连击的瞬发
            // 立刻抢走这个 GCD。天道窗口有限（实测约 15 秒），跑动间隙里每次 GCD 都被瞬发技能抢先占掉，
            // 41454 就永远读不出来（实测整场 6 次明镜 0 次天道雪月花）。最多等 CastStationaryMs，下一帧停稳即起手。
            if (ctx.CastUnstable)
                return ResolverResult.StopLane;
            return GcdOnTarget(MeikyoFinisher, target);
        }

        if (ctx.FinisherRecentlyUsed
            // 回返是连击跟进技：没有独立冷却，被消耗后 IsOffCooldown 仍为真而 IsUsable 为假。
            // 必须以游戏原生可用性为准，否则宿主会以 ActionUnavailable 连续拒绝直到待回返窗口过期。
            && FrameQuery.Action(ctx.Frame, MeikyoKaeshi.Key) is { IsUsable: true }
            && ReadyHostile(ctx.Frame, MeikyoKaeshi, target, distance, OgiRange, out _))
        {
            return GcdOnTarget(MeikyoKaeshi, target);
        }

        return ResolverResult.NoDecision;
    }

    // 刀背击打命中后（目标处于我方眩晕窗口）：若奥义斩浪可用则立刻读条追加，2 秒眩晕正好覆盖 1.5 秒读条。
    private static ResolverResult StunOgiFollowUp(in SamuraiPvpGcdContext ctx)
    {
        if (!ctx.TargetStunnedByUs)
            return ResolverResult.NoDecision;
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoOgiNamikiri, true))
            return ResolverResult.NoDecision;
        return OgiStrike(in ctx, fromStun: true);
    }

    // 奥义斩浪（16 秒冷却）：29530 需 1.5 秒读条，移动时暂缓；回返斩浪 29531 可立即打出。
    private static ResolverResult OgiNamikiriStrike(in SamuraiPvpGcdContext ctx)
    {
        if (!SettingQuery.ReadBoolOrDefault(ctx.Context, SamuraiPvpSettings.AutoOgiNamikiri, true))
            return ResolverResult.NoDecision;
        return OgiStrike(in ctx, fromStun: false);
    }

    private static ResolverResult OgiStrike(in SamuraiPvpGcdContext ctx, bool fromStun)
    {
        // 奥义斩浪是 8 米扇形 AoE：周围有处于地天的敌方武士时停手，改用单体连击。
        if (ctx.HasNearbyChitenEnemy)
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > OgiRange)
        {
            return ResolverResult.NoDecision;
        }

        if (!ReadyEnemy(ctx.Frame, OgiNamikiri, out var resolved))
            return ResolverResult.NoDecision;
        if (resolved == OgiNamikiriId)
        {
            if (ctx.CastBackoff || ctx.CastUnstable || ctx.Frame.Player.IsMoving == true || ctx.Frame.HoldCasts)
                return ResolverResult.NoDecision;
            // 被围时不锁读条：奥义斩浪本体 1.5 秒读条期间被钉在原地，多人集火时等于站桩送人头。
            // 回返斩浪（29531）是瞬发，不受此限制，仍可在被围时打出。
            if (Surrounded(in ctx))
                return ResolverResult.NoDecision;
            // 起手前先让刀背击打（oGCD）落下：GCD 先于 oGCD 求值，若不主动让位，奥义斩浪会在同一帧抢在刀背击打前读出。
            // 刀背击打进入 CD 后，只有目标不在读条且没有出范围趋势时才重新起手，降低 1.5 秒读条被打断的风险。
            if (!fromStun && (ctx.TargetCasting || ctx.TargetLeavingRange || ctx.StunWillFire))
                return ResolverResult.NoDecision;
        }
        if (!TargetQuery.CanReach(ctx.Frame, OgiNamikiri.Key, target.ObjectId, distance <= OgiRange))
            return ResolverResult.NoDecision;

        return GcdOnTarget(OgiNamikiri, target);
    }

    // 回天（3201）：雪风→冰雪、月光→满月、花车→樱花，均以自身 6 米范围结算。
    private static ResolverResult EchoCombo(in SamuraiPvpGcdContext ctx)
    {
        // 回天三式（冰雪/满月/樱花）以自身 6 米范围结算：周围有处于地天的敌方武士时不用 AoE。
        if (ctx.HasNearbyChitenEnemy)
            return ResolverResult.NoDecision;
        if (!ctx.HasEcho)
            return ResolverResult.NoDecision;
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > ProcRange)
        {
            return ResolverResult.NoDecision;
        }

        var entry = ctx.ComboStage switch
        {
            1 => Mangetsu,
            2 => Ouka,
            _ => Hyosetsu,
        };
        return ReadySelf(ctx.Frame, entry)
            ? GcdSelf(entry)
            : ResolverResult.NoDecision;
    }

    // 无回天时的单体连击：雪风（29523）→ 月光（29524）→ 花车（29525）。
    private static ResolverResult YukikazeCombo(in SamuraiPvpGcdContext ctx)
    {
        if (ctx.Target is not { } target
            || ctx.Distance is not { } distance
            || distance > MeleeRange)
        {
            return ResolverResult.NoDecision;
        }

        var entry = ctx.ComboStage switch
        {
            1 => Gekko,
            2 => Kasha,
            _ => Yukikaze,
        };
        return ReadyHostile(ctx.Frame, entry, target, distance, MeleeRange, out _)
            ? GcdOnTarget(entry, target)
            : ResolverResult.NoDecision;
    }
}
