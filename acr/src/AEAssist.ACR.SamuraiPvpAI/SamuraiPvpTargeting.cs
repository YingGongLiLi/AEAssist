using System.Numerics;
using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP 目标筛选、距离与状态判定工具（零分配，仅读取当前帧）。</summary>
internal static class SamuraiPvpTargeting
{
    public const float MeleeRange = 5f;
    public const float ProcRange = 6f;
    public const float OgiRange = 8f;
    public const float ZanshinRange = 8f;
    public const float StunRange = 5f;
    public const float SmiteRange = 10f;
    public const int SmiteExecuteHpPercent = 25;
    public const float SotenRange = 20f;
    public const float LeapingRange = 20f;
    public const float LeapingSplashRadius = 5f;
    public const float NearbyEnemyRadius = 10f;
    // 斩铁剑落地自保链参数（参考 OTFFXIVTools.PvpZantetsuken / SelfSave）：
    // 斩后 15 秒窗口内按危险程度依次 防御 → 净化 → 明镜止水；12 米内有敌人或近期掉血即视为仍在危险中。
    public const float SelfSaveDangerRadius = 12f;
    public const float SelfSaveCrowdRadius = 10f;
    public const long SelfSaveTotalMs = 15_000;
    public const long SelfSavePurifyDurationMs = 3_000;
    public const long SelfSavePurifyLeadMs = 600;
    public const long SelfSaveMeikyoGraceMs = 300;
    public const int SelfSaveHpDropPercent = 10;
    public const int SelfSaveGuardHpPercent = 70;
    // 周围有处于地天（1240）的敌方武士时，AoE 技能（回天三式 6 米自身圈、奥义斩浪 8 米扇形）全部停手。
    public const float ChitenAoeAvoidRange = 8f;
    // 自动选敌搜索半径与智能评分的加减权（基准是到目标的 hitbox 距离，单位雅尔姆）。
    public const float AutoTargetRange = 20f;
    private const float SmartExecuteBonus = 12f;
    private const float SmartMarkBonus = 6f;
    private const float SmartWoundedBonus = 3f;
    private const float SmartCastingBonus = 2f;
    private const int SmartWoundedHpPercent = 50;
    // 斩铁剑落地时间模型（参考 OTFFXIVTools.PvpZantetsuken / Watcher.NeedRemainFor）：
    // 实测落地约 1.55s 且距离影响很小（+0.015s/米），再加 0.30s 抖动余量；崩破剩余不足时不交刀。
    public const float MarkFlightBaseMs = 1_550f;
    public const float MarkFlightPerMeterMs = 15f;
    public const float MarkMinRemainMs = 550f;
    public const float MarkFlightSafetyMs = 300f;
    // 崩破持续约 4 秒：刚挂上 0.4 秒内不斩（服务端可能还按"未生效/重挂"结算，参考插件 MinKuzushiAge）。
    public const long MarkDurationMs = 4_000;
    public const long MarkMinAgeMs = 400;
    // 猛击补刀估算：18000 威力 × 0.6 系数（参考插件 FinisherPower / FinisherReach）。
    public const float SmitePower = 18_000f;
    public const float SmiteCoefficient = 0.6f;
    public const float SmiteReach = SmitePower * SmiteCoefficient;
    // 崩破"未生效"时斩铁剑只按普通伤害结算的保守估值（参考插件 NormalHitValue）。
    public const float LeapingNormalHitValue = 15_000f;
    // 斩铁剑安全门槛（参考 OTFFXIVTools.PvpZantetsuken / Watcher）：
    // 低血禁斩：自身生命 ≤35% 时硬拦截，不交刀（刀还没落地人先走了）。
    public const int LeapingNoCastLowHpPercent = 35;
    // 落点风险（目标周围 10 米）：敌人密度 0.45 + 落点孤立 0.25 + 自身残血 0.20。
    public const float LandingRiskRadius = 10f;
    public const float LandingRiskHigh = 0.62f;
    // 被围攻收手：目标周围 12 米内我方 ≥ 敌方×3、目标血量 ≤80%、不在射程边缘时留给队友，不浪费极限槽。
    public const float AllyChaseRadius = 12f;
    public const float AllyChaseRatio = 3f;
    public const int AllyChaseHpSkipPercent = 80;
    public const float AllyChaseEdgeMargin = 3f;
    // 拼命模式（参考插件 IsDesperate）：综合健康度 = 0.6×血% + 0.4×蓝%，门槛 60% 随周围人数上抬（每人 +6%，上限 +18%）。
    public const int DesperateHealthLinePercent = 60;
    public const int DesperateCrowdStepPercent = 6;
    public const int DesperateCrowdMaxBonusPercent = 18;
    public const int DesperateHardHpPercent = 35;
    public const int DesperateHardMpPercent = 20;
    // PvP 满蓝 10000：蓝 ≤20%（2000）恰好等于一次自愈/净化的消耗，放不出下一张牌。
    public const int PvpMaxMp = 10_000;

    private const long ComboMemoryMs = 5_000;

    /// <summary>当前帧是否处于武士 PvP 战斗上下文。</summary>
    public static bool IsPvpSamurai(ICombatFrame frame) =>
        frame.Player.JobId == JobId.Samurai
        && frame.Encounter.IsPvp == true
        && frame.Player.IsDead != true;

    /// <summary>当前帧是否可运行 PvP 循环（PvP 区域、存活且已进战）。</summary>
    public static bool InPvpCombat(ICombatFrame frame) =>
        IsPvpSamurai(frame) && frame.Encounter.InCombat == true;

    /// <summary>
    /// 当前帧是否允许 PvP 循环出手：PvP 区域存活，且已进战或正处于进行中的 PvP 对战副本（大战场等）。
    /// 对战副本里「战斗中」标记只在首次交手后才点亮：若脱战一律停手只补冲刺，就永远不会主动接敌
    /// （死锁：不进战→不打人→进不了战）。狼狱停船场等非副本 PvP 区域脱战仍不主动攻击附近玩家。
    /// </summary>
    public static bool CanRunPvpRotation(ICombatFrame frame) =>
        IsPvpSamurai(frame)
        && (frame.Encounter.InCombat == true || frame.Encounter.DutyState == DutyState.InProgress);

    /// <summary>
    /// 判定实体是否为可攻击的 PvP 目标：敌方玩家（PvP 中分类为 Friendly 且非敌对标记），
    /// 或 PvP 区域内的训练假人（狼狱木桩，NameId 541）。假人不是玩家角色，但作为测拳对象是合法的 PvP 目标；
    /// 仍需 <see cref="InPvpCombat"/> 的进战门槛，因此脱战状态下不会自动起手打木桩。
    /// </summary>
    public static bool IsEnemyPlayer(ICombatFrame frame, in EntitySnapshot entity)
    {
        if (entity.ObjectId == frame.Player.ObjectId)
            return false;
        if (entity.IsDead == true || entity.IsTargetable != true)
            return false;
        if (entity.Category == CombatEntityCategory.PartyMember || entity.IsAllianceMember)
            return false;

        var party = frame.Party.Span;
        for (var i = 0; i < party.Length; i++)
        {
            if (party[i].ObjectId == entity.ObjectId)
                return false;
        }

        // 狼狱训练假人：PvP 区域内按合法目标处理（分类可能是 Friendly，也可能是 Hostile）。
        if (frame.Encounter.IsPvp == true && entity.IsDummy == true)
            return true;
        if (entity.IsPlayerCharacter != true)
            return false;

        return entity.Category == CombatEntityCategory.Friendly
            || entity.Category == CombatEntityCategory.Hostile
            || entity.IsHostile == true;
    }

    /// <summary>玩家到实体的 hitbox 距离（雅尔姆）；位置不可读时返回 null。</summary>
    public static float? HitboxDistance(ICombatFrame frame, in EntitySnapshot entity) =>
        FrameQuery.HitboxDistanceYalms(frame.Player, entity);

    /// <summary>
    /// 在指定射程内选择主目标：当前选中的敌方玩家（自动选敌或玩家手选）仍在射程内时优先沿用，
    /// 否则选择最近的敌方玩家。当前目标不可用/超距时回退到最近敌人，不保留失效目标。
    /// </summary>
    public static EntitySnapshot? SelectPrimaryTarget(ICombatFrame frame, float maxRange)
    {
        if (TryCurrentEnemy(frame, maxRange, out var current))
            return current;
        return TryFindNearestEnemy(frame, maxRange, out var nearest) ? nearest : null;
    }

    /// <summary>
    /// GCD 选择目标：当前选中目标在射程内时优先沿用；但近战连击只有 5 米射程，
    /// 当前目标够不到且近战范围内有别的敌人时先打近战范围内最近的敌人，避免 GCD 空转。
    /// </summary>
    public static EntitySnapshot? SelectGcdTarget(ICombatFrame frame, float maxRange)
    {
        var hasCurrent = TryCurrentEnemy(frame, maxRange, out var current);
        if (hasCurrent
            && (HitboxDistance(frame, current) is <= MeleeRange || !TryFindNearestEnemy(frame, MeleeRange, out _)))
        {
            return current;
        }
        if (TryFindNearestEnemy(frame, MeleeRange, out var melee))
            return melee;
        return hasCurrent
            ? current
            : TryFindNearestEnemy(frame, maxRange, out var nearest) ? nearest : null;
    }

    /// <summary>
    /// 按选定优先级从 20 米内存活、可选中、未被免死/无敌/保护挡住的敌方玩家中选出自动目标。
    /// <paramref name="stickObjectId"/> 为当前已选中的目标时加入迟滞：新目标必须明显更好才切换，
    /// 避免逐帧在几乎等价的敌人之间来回跳导致连击/终结分散。
    /// 结果只依赖当前帧事实且决胜条件完整（距离、生命、ObjectId），同分不抖动。
    /// </summary>
    public static EntitySnapshot? SelectAutoTarget(ICombatFrame frame, string mode, ulong stickObjectId = 0)
    {
        EntitySnapshot? best = null;
        EntitySnapshot? stick = null;
        var bestScore = float.MaxValue;
        var bestHp = int.MaxValue;
        var bestDistance = float.MaxValue;
        var bestMarked = false;
        var bestCasting = false;
        var stickScore = float.MaxValue;
        var stickHp = int.MaxValue;
        var stickDistance = float.MaxValue;
        var stickMarked = false;
        var stickCasting = false;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > AutoTargetRange)
                continue;
            if (SamuraiPvpMitigation.Scan(frame, entity).Blocked)
                continue;
            // 地天目标不选、不打、不换到它身上：自动选敌会自动换到其它合法敌人，没有则保持停手。
            if (IsUnderChiten(frame, entity.ObjectId))
                continue;

            var hpPercent = FrameQuery.HpPercent(entity) ?? 100;
            var marked = HasOurMark(frame, entity.ObjectId);
            var casting = IsCasting(entity);
            var smartScore = SmartTargetScore(distance, hpPercent, marked, casting);
            if (stickObjectId != 0 && entity.ObjectId == stickObjectId)
            {
                stick = entity;
                stickScore = smartScore;
                stickHp = hpPercent;
                stickDistance = distance;
                stickMarked = marked;
                stickCasting = casting;
            }
            var better = false;
            if (best is not { } incumbent)
            {
                better = true;
            }
            else if (mode == SamuraiPvpSettings.TargetPriorityNearest)
            {
                better = distance < bestDistance
                    || (distance == bestDistance && hpPercent < bestHp)
                    || (distance == bestDistance && hpPercent == bestHp && entity.ObjectId < incumbent.ObjectId);
            }
            else if (mode == SamuraiPvpSettings.TargetPriorityLowestHp)
            {
                better = hpPercent < bestHp
                    || (hpPercent == bestHp && distance < bestDistance)
                    || (hpPercent == bestHp && distance == bestDistance && entity.ObjectId < incumbent.ObjectId);
            }
            else if (mode == SamuraiPvpSettings.TargetPriorityMarked)
            {
                better = (marked && !bestMarked)
                    || (marked == bestMarked && distance < bestDistance)
                    || (marked == bestMarked && distance == bestDistance && hpPercent < bestHp)
                    || (marked == bestMarked && distance == bestDistance && hpPercent == bestHp
                        && entity.ObjectId < incumbent.ObjectId);
            }
            else
            {
                var incumbentId = incumbent.ObjectId;
                better = smartScore < bestScore
                    || (smartScore == bestScore && distance < bestDistance)
                    || (smartScore == bestScore && distance == bestDistance && entity.ObjectId < incumbentId);
            }

            if (!better)
                continue;
            best = entity;
            bestScore = smartScore;
            bestHp = hpPercent;
            bestDistance = distance;
            bestMarked = marked;
            bestCasting = casting;
        }

        // 迟滞：保留目标仍合法且新目标没有明显优势时，继续打当前目标。
        if (best is { } chosen && stick is { } retained && retained.ObjectId != chosen.ObjectId)
        {
            var keep = mode switch
            {
                SamuraiPvpSettings.TargetPriorityNearest => stickDistance <= bestDistance + 1.5f,
                SamuraiPvpSettings.TargetPriorityLowestHp => stickHp <= bestHp + 10,
                SamuraiPvpSettings.TargetPriorityMarked => stickMarked == bestMarked
                    ? stickDistance <= bestDistance + 1.5f
                    : stickMarked,
                _ => stickScore <= bestScore + 4f,
            };
            if (keep)
                return retained;
        }
        return best;
    }

    /// <summary>指定目标当前是否仍为合法自动目标（敌方玩家、射程内、非地天、未被绝对挡刀）。</summary>
    public static bool IsValidAutoTarget(ICombatFrame frame, ulong objectId, float maxRange)
    {
        if (objectId == 0 || !FrameQuery.TryFindEntity(frame, objectId, out var entity))
            return false;
        if (!IsEnemyPlayer(frame, entity))
            return false;
        if (HitboxDistance(frame, entity) is not { } distance || distance > maxRange)
            return false;
        if (IsUnderChiten(frame, objectId))
            return false;
        return !SamuraiPvpMitigation.Scan(frame, entity).Blocked;
    }

    // 智能评分：以距离为基准，可被猛击收掉的残血目标 > 带我方崩破 > 半血以下 > 正在读条。
    private static float SmartTargetScore(float distance, int hpPercent, bool marked, bool casting)
    {
        var score = distance;
        if (hpPercent <= SmiteExecuteHpPercent && distance <= SmiteRange)
            score -= SmartExecuteBonus;
        if (marked)
            score -= SmartMarkBonus;
        if (hpPercent <= SmartWoundedHpPercent)
            score -= SmartWoundedBonus;
        if (casting)
            score -= SmartCastingBonus;
        return score;
    }

    // 当前选中目标是否为射程内的合法敌方玩家。
    private static bool TryCurrentEnemy(ICombatFrame frame, float maxRange, out EntitySnapshot target)
    {
        target = default;
        if (frame.CurrentTarget.ObjectId is not { } currentId || currentId == 0)
            return false;
        if (!FrameQuery.TryFindEntity(frame, currentId, out var entity))
            return false;
        if (!IsEnemyPlayer(frame, entity))
            return false;
        if (IsUnderChiten(frame, entity.ObjectId))
            return false;
        if (HitboxDistance(frame, entity) is not { } distance || distance > maxRange)
            return false;
        target = entity;
        return true;
    }

    // 射程内最近的敌方玩家；同距离取 ObjectId 较小者保证结果确定。
    private static bool TryFindNearestEnemy(ICombatFrame frame, float maxRange, out EntitySnapshot target)
    {
        target = default;
        var bestDistance = float.MaxValue;
        var bestId = ulong.MaxValue;
        var found = false;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > maxRange)
                continue;
            if (distance > bestDistance || (distance == bestDistance && entity.ObjectId >= bestId))
                continue;
            target = entity;
            bestDistance = distance;
            bestId = entity.ObjectId;
            found = true;
        }
        return found;
    }

    /// <summary>
    /// 自身是否带有指定状态（剩余时间未知或为 0 时视为存在）。
    /// 冲刺 1342 与职能选中标记 4486/4487/4488 是永久状态，帧里采样到的剩余毫秒为 0，不能按"过期"处理。
    /// </summary>
    public static bool HasSelfStatus(ICombatFrame frame, uint statusId) =>
        FrameQuery.Status(frame, frame.Player.ObjectId, statusId) is { RemainingMs: null or >= 0 };

    /// <summary>目标是否带有指定状态（不限制施加者；剩余时间未知或为 0 时视为存在）。</summary>
    public static bool HasStatus(ICombatFrame frame, ulong targetObjectId, uint statusId) =>
        FrameQuery.Status(frame, targetObjectId, statusId) is { RemainingMs: null or >= 0 };

    /// <summary>
    /// 周围（指定 hitbox 距离内）是否存在处于地天（1240）的敌方玩家。
    /// 1240 是武士「必杀剑·地天」的专属状态，因此等价于「周围有敌方武士正在地天」：
    /// 此时不打任何 AoE 技能，避免波及他触发反击。
    /// </summary>
    public static bool HasNearbyChitenEnemy(ICombatFrame frame, float maxRange)
    {
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > maxRange)
                continue;
            if (IsUnderChiten(frame, entity.ObjectId))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 斩铁剑以主目标为中心 5 米溅射范围内是否存在处于地天（1240）的敌方武士。
    /// 主目标本身已在地天过滤中排除，这里只检查会被溅射波及的其它敌人。
    /// </summary>
    public static bool HasChitenEnemyInLeapingSplash(ICombatFrame frame, in EntitySnapshot mainTarget)
    {
        if (mainTarget.PositionYalms is not { } center)
            return false;
        var area = new AoeCircle(center, LeapingSplashRadius);
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity) || entity.ObjectId == mainTarget.ObjectId)
                continue;
            if (!IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (area.Contains(entity))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 目标是否处于武士「必杀剑·地天」（1240，仅武士可获得）：攻击会触发减伤与反击（残心预备），
    /// 因此自动停手并换目标——选敌、GCD、猛击、斩铁剑及溅射计数都跳过该目标。
    /// </summary>
    public static bool IsUnderChiten(ICombatFrame frame, ulong targetObjectId) =>
        HasStatus(frame, targetObjectId, SamuraiPvpActions.ChitenStatusId);

    /// <summary>自身是否带有可被净化解除的异常状态（眩晕/加重/止步/沉默/睡眠/冻结/自然的奇迹）。</summary>
    public static bool HasPurifyableDebuff(ICombatFrame frame)
    {
        var selfId = frame.Player.ObjectId;
        foreach (ref readonly var status in frame.Statuses.Span)
        {
            if (status.TargetObjectId != selfId)
                continue;
            if (status.RemainingMs is <= 0)
                continue;
            if (IsPurifyableStatus(status.StatusId))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 自身是否处于会阻止发动技能的控制状态（眩晕/沉默/睡眠/冻结）：
    /// 此时原生动作状态非 0、IsUsable 为 false，但显式目标的宽松判定（已过冷却且资源足够）
    /// 仍会报就绪，导致每帧提交被宿主以 ActionUnavailable 拒绝、GCD 通道卡死。
    /// 解除交给自保链（净化/明镜止水），其它输出与追击技能在此期间一律不出手。
    /// </summary>
    public static bool IsPlayerActionLocked(ICombatFrame frame) =>
        frame.Player.IsActionLocked
        ?? (HasSelfStatus(frame, SamuraiPvpActions.StunStatusId)
            || HasSelfStatus(frame, SamuraiPvpActions.SilenceStatusId)
            || HasSelfStatus(frame, SamuraiPvpActions.SleepStatusId)
            || HasSelfStatus(frame, SamuraiPvpActions.FreezeStatusId));

    private static bool IsPurifyableStatus(uint statusId) => statusId switch
    {
        SamuraiPvpActions.StunStatusId => true,
        SamuraiPvpActions.HeavyStatusId => true,
        SamuraiPvpActions.BindStatusId => true,
        SamuraiPvpActions.SilenceStatusId => true,
        SamuraiPvpActions.SleepStatusId => true,
        SamuraiPvpActions.FreezeStatusId => true,
        SamuraiPvpActions.NaturalMiracleStatusId => true,
        _ => false,
    };

    /// <summary>
    /// 当前角色在「对战专用职能技能」容器（43259）中选中的近战职能子技能状态 ID：
    /// 4486 = 浴血、4487 = 敏捷、4488 = 猛击；三种选中标记都没有时返回 0（未知，按旧假设处理）。
    /// </summary>
    public static uint RoleSelectionStatus(ICombatFrame frame)
    {
        if (HasSelfStatus(frame, SamuraiPvpActions.RoleBloodbathSelectedStatusId))
            return SamuraiPvpActions.RoleBloodbathSelectedStatusId;
        if (HasSelfStatus(frame, SamuraiPvpActions.RoleSprintSelectedStatusId))
            return SamuraiPvpActions.RoleSprintSelectedStatusId;
        if (HasSelfStatus(frame, SamuraiPvpActions.RoleSmiteSelectedStatusId))
            return SamuraiPvpActions.RoleSmiteSelectedStatusId;
        return 0;
    }

    /// <summary>目标是否处于由本地玩家施加的眩晕状态（刀背击打命中窗口）。</summary>
    public static bool HasOurStun(ICombatFrame frame, ulong targetObjectId)
    {
        var playerId = frame.Player.ObjectId;
        foreach (ref readonly var status in frame.Statuses.Span)
        {
            if (status.TargetObjectId == targetObjectId
                && status.StatusId == SamuraiPvpActions.StunStatusId
                && status is { RemainingMs: null or > 0 }
                && (status.SourceObjectId == playerId || status.SourceObjectId is null))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>选择猛击补刀目标：射程内生命百分比不高于执行线的敌方玩家中，生命百分比最低者；同百分比取更近者。
    /// 带有免死/无敌/保护的敌方玩家不会被猛击收掉，直接跳过。</summary>
    public static (EntitySnapshot Target, float Distance)? SelectSmiteTarget(ICombatFrame frame)
    {
        EntitySnapshot? best = null;
        var bestHp = int.MaxValue;
        var bestDistance = float.MaxValue;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > SmiteRange)
                continue;
            var hp = FrameQuery.HpPercent(entity) ?? 100;
            if (hp > SmiteExecuteHpPercent)
                continue;
            if (SamuraiPvpMitigation.Scan(frame, entity).Blocked)
                continue;
            if (IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (hp < bestHp || (hp == bestHp && distance < bestDistance))
            {
                best = entity;
                bestHp = hp;
                bestDistance = distance;
            }
        }
        return best is { } target ? (target, bestDistance) : null;
    }

    /// <summary>斩铁剑落地前需要崩破至少剩余的毫秒数（随距离变化，含安全余量）。</summary>
    public static long NeedMarkRemainMs(float distance) =>
        (long)(MathF.Max(MarkMinRemainMs, MarkFlightBaseMs + distance * MarkFlightPerMeterMs) + MarkFlightSafetyMs);

    /// <summary>指定状态在本地玩家身上的剩余毫秒（取剩余最长的一条）。</summary>
    public static bool TryGetSelfStatusRemainingMs(ICombatFrame frame, uint statusId, out long remainingMs)
    {
        remainingMs = 0;
        var playerId = frame.Player.ObjectId;
        var found = false;
        foreach (ref readonly var status in frame.Statuses.Span)
        {
            if (status.TargetObjectId != playerId
                || status.StatusId != statusId
                || status.RemainingMs is <= 0)
            {
                continue;
            }
            var remaining = status.RemainingMs ?? long.MaxValue;
            if (!found || remaining > remainingMs)
            {
                remainingMs = remaining;
                found = true;
            }
        }
        return found;
    }

    /// <summary>斩后自保链阶段：0 无 / 1 防御 / 2 净化免控 / 3 明镜免控（面板与诊断展示用）。</summary>
    public const int SelfSavePhaseNone = 0;
    public const int SelfSavePhaseGuard = 1;
    public const int SelfSavePhasePurify = 2;
    public const int SelfSavePhaseMeikyo = 3;

    /// <summary>按执行历史与防御状态推断当前斩后自保链阶段。</summary>
    public static int SelfSavePhaseOf(ICombatFrame frame)
    {
        var now = frame.Header.SampledAtMs;
        // 自保链是全局链路，不再要求最近放过斩铁剑。
        var guardSince = LastActionOccurredAtMs(frame, SamuraiPvpActions.Guard.Key, SelfSaveTotalMs)
            ?? LastActionOccurredAtMs(frame, SamuraiPvpActions.GuardAlt.Key, SelfSaveTotalMs);
        if (guardSince is { } guardAt)
        {
            var purifyAt = LastActionOccurredAtMs(frame, SamuraiPvpActions.Purify.Key, SelfSaveTotalMs);
            if (purifyAt is not { } purifyUsed || purifyUsed < guardAt)
                return SelfSavePhaseGuard;
            if (now - purifyUsed <= SelfSavePurifyDurationMs + SelfSaveMeikyoGraceMs)
                return SelfSavePhasePurify;
            if (LastActionOccurredAtMs(frame, SamuraiPvpActions.Meikyo.Key, SelfSaveTotalMs) is { } meikyoAt
                && meikyoAt >= purifyUsed
                && now - meikyoAt <= SelfSavePurifyDurationMs + SelfSaveMeikyoGraceMs)
            {
                return SelfSavePhaseMeikyo;
            }
            return SelfSavePhaseNone;
        }
        return HasSelfStatus(frame, SamuraiPvpActions.GuardStatusId) ? SelfSavePhaseGuard : SelfSavePhaseNone;
    }

    /// <summary>最近一次指定动作的提交/确认时刻（OccurredAtMs）；窗口内没有记录返回 null。</summary>
    public static long? LastActionOccurredAtMs(ICombatFrame frame, ActionCatalogKey key, long windowMs)
    {
        var cutoff = frame.Header.SampledAtMs - windowMs;
        long? latest = null;
        foreach (ref readonly var entry in frame.ExecutionHistory.Entries.Span)
        {
            if (entry.ActionKey != key || entry.OccurredAtMs < cutoff)
                continue;
            if (entry.State != ExecutionHistoryState.Submitted && entry.State != ExecutionHistoryState.Confirmed)
                continue;
            if (latest is null || entry.OccurredAtMs > latest.Value)
                latest = entry.OccurredAtMs;
        }
        return latest;
    }

    /// <summary>目标是否带有由本地玩家施加的崩破状态，并返回其剩余毫秒（未知时为 long.MaxValue）。</summary>
    public static bool TryGetOurMarkRemainingMs(ICombatFrame frame, ulong targetObjectId, out long remainingMs)
    {
        remainingMs = 0;
        var playerId = frame.Player.ObjectId;
        var found = false;
        foreach (ref readonly var status in frame.Statuses.Span)
        {
            if (status.TargetObjectId != targetObjectId
                || status.StatusId != SamuraiPvpActions.MarkStatusId
                || status.SourceObjectId != playerId
                || status.RemainingMs is <= 0)
            {
                continue;
            }
            var remaining = status.RemainingMs ?? long.MaxValue;
            if (!found || remaining > remainingMs)
            {
                remainingMs = remaining;
                found = true;
            }
        }
        return found;
    }

    /// <summary>目标是否带有由本地玩家施加的崩破状态。</summary>
    public static bool HasOurMark(ICombatFrame frame, ulong targetObjectId) =>
        TryGetOurMarkRemainingMs(frame, targetObjectId, out _);

    /// <summary>
    /// 选择斩铁剑主目标：仅考虑带有我方崩破且在 20 米内的敌方玩家，按期望可斩杀数、主目标能否被斩杀、
    /// 目标生命百分比择优。期望可斩杀数 = 溅射范围内直接斩杀人数 + 主目标差一口气但能被猛击补掉的人头。
    /// 带有免死/无敌/保护的目标不会被选作主目标，刚挂上不足 0.4 秒的崩破不交刀。
    /// </summary>
    public static (EntitySnapshot Target, int KillCount, bool FinisherKill, int TargetHpPercent, int CutPercent)?
        SelectLeapingTarget(ICombatFrame frame, bool allowSmiteFinisher = true)
    {
        EntitySnapshot? best = null;
        var bestKills = 0;
        var bestCenterKill = false;
        var bestFinisherKill = false;
        var bestHpPercent = int.MaxValue;
        var bestCutPercent = 0;
        var bestDistance = float.MaxValue;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (!HasOurMark(frame, entity.ObjectId))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > LeapingRange)
                continue;
            // 崩破剩余时间必须够斩铁剑飞到并落地，否则落地时崩破已过期，只吃普通伤害。
            if (TryGetOurMarkRemainingMs(frame, entity.ObjectId, out var markRemainMs))
            {
                if (markRemainMs < NeedMarkRemainMs(distance))
                    continue;
                // 刚挂上不足 0.4 秒：服务端可能还没认（或正处于重挂窗口），此时交刀会被按无崩破结算。
                if (markRemainMs > MarkDurationMs - MarkMinAgeMs)
                    continue;
            }

            var scan = SamuraiPvpMitigation.Scan(frame, entity);
            if (scan.Blocked)
                continue;

            var centerKill = SamuraiPvpMitigation.EstimatedKill(entity, scan);
            var kills = CountSplashKills(frame, entity);
            var finisherKill = allowSmiteFinisher && !centerKill && CanFinishWithSmite(frame, entity, scan);
            if (finisherKill)
                kills++;
            var hpPercent = FrameQuery.HpPercent(entity) ?? 101;
            var cutPercent = (int)MathF.Round(scan.Cut * 100f);
            var better = best is null
                || kills > bestKills
                || (kills == bestKills && centerKill && !bestCenterKill)
                || (kills == bestKills && centerKill == bestCenterKill && hpPercent < bestHpPercent)
                || (kills == bestKills && centerKill == bestCenterKill && hpPercent == bestHpPercent && distance < bestDistance);
            if (better)
            {
                best = entity;
                bestKills = kills;
                bestCenterKill = centerKill;
                bestFinisherKill = finisherKill;
                bestHpPercent = hpPercent;
                bestCutPercent = cutPercent;
                bestDistance = distance;
            }
        }

        return best is { } target
            ? (target, bestKills, bestFinisherKill, FrameQuery.HpPercent(target) ?? 101, bestCutPercent)
            : null;
    }

    /// <summary>
    /// 主目标被斩铁剑打剩一口气时，猛击能否补掉这一刀留下的人头（参考插件 CanKillWithFinisher）。
    /// 带减伤/护盾时按两种假设取更坏的那个：崩破生效的剩余体力，以及崩破未生效只吃 15000 普通伤害的剩余体力；
    /// 只有两种都能被猛击（≤25% 生命线且 ≤猛击实际杀伤上限）收掉，且猛击当前就绪，才计为一个人头。
    /// </summary>
    private static bool CanFinishWithSmite(ICombatFrame frame, in EntitySnapshot target, in MitigationScan scan)
    {
        if (scan.Blocked)
            return false;
        if (target.CurrentHp is not { } hp || target.MaxHp is not { } maxHp || maxHp == 0)
            return false;
        var optimistic = hp - maxHp * MathF.Max(0f, 1f - scan.Cut);
        if (optimistic <= 0.01f)
            return false;
        var need = optimistic;
        if (scan.Cut > 0.01f)
        {
            var normalRemain = hp - MathF.Max(0f, LeapingNormalHitValue - scan.ShieldAbsorb);
            need = MathF.Max(need, normalRemain);
        }
        var cap = MathF.Min(SmiteReach, maxHp * SmiteExecuteHpPercent / 100f);
        if (need > cap)
            return false;
        return FrameQuery.ActionReadyForExplicitTarget(frame, SamuraiPvpActions.Smite.Key);
    }

    /// <summary>
    /// 统计以主目标为中心 5 米溅射范围内、带有我方崩破且按减伤/护盾估算能被这一刀斩杀的敌方玩家人数（含主目标）。
    /// 免死/无敌/被保护的目标不计入；带减伤或护盾的目标只有在估算伤害足以击杀时才计入。
    /// </summary>
    public static int CountSplashKills(ICombatFrame frame, in EntitySnapshot mainTarget)
    {
        var circle = mainTarget.PositionYalms is { } center
            ? new AoeCircle(center, LeapingSplashRadius)
            : (AoeCircle?)null;
        var count = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (!HasOurMark(frame, entity.ObjectId))
                continue;
            var isMain = entity.ObjectId == mainTarget.ObjectId;
            if (!isMain && (circle is not { } area || !area.Contains(entity)))
                continue;
            if (SamuraiPvpMitigation.CanKill(frame, entity))
                count++;
        }
        return count;
    }

    /// <summary>当前连击段：0 = 雪风/冰雪，1 = 月光/满月，2 = 花车/樱花。</summary>
    public static int ComboStage(ICombatFrame frame)
    {
        if (frame.Player.Combo is { } combo)
        {
            if (combo.RemainingMs <= 0)
                return 0;
            return combo.LastActionId switch
            {
                SamuraiPvpActions.YukikazeId or SamuraiPvpActions.HyosetsuId => 1,
                SamuraiPvpActions.GekkoId or SamuraiPvpActions.MangetsuId => 2,
                _ => 0,
            };
        }

        if (FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Ouka.Key, ComboMemoryMs)
            || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Kasha.Key, ComboMemoryMs))
        {
            return 0;
        }
        if (FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Mangetsu.Key, ComboMemoryMs)
            || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Gekko.Key, ComboMemoryMs))
        {
            return 2;
        }
        if (FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Hyosetsu.Key, ComboMemoryMs)
            || FrameQuery.RecentlyUsedAction(frame, SamuraiPvpActions.Yukikaze.Key, ComboMemoryMs))
        {
            return 1;
        }
        return 0;
    }

    /// <summary>指定半径内的敌方玩家数量。</summary>
    public static int CountNearbyEnemies(ICombatFrame frame, float radiusYalms)
    {
        var count = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity))
                continue;
            if (HitboxDistance(frame, entity) is { } distance && distance <= radiusYalms)
                count++;
        }
        return count;
    }

    /// <summary>统计指定位置周围半径内的队友与敌方玩家数量（不含自己与木桩）。</summary>
    public static void CountAroundPosition(
        ICombatFrame frame,
        Vector3 center,
        float radiusYalms,
        out int allies,
        out int enemies)
    {
        allies = 0;
        enemies = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (entity.ObjectId == frame.Player.ObjectId || entity.PositionYalms is not { } position)
                continue;
            if (Vector3.Distance(center, position) > radiusYalms)
                continue;
            if (IsEnemyPlayer(frame, entity))
            {
                if (entity.IsDummy != true)
                    enemies++;
            }
            else if ((entity.Category == CombatEntityCategory.PartyMember || entity.IsAllianceMember)
                     && entity.IsDead != true)
            {
                allies++;
            }
        }
    }

    /// <summary>
    /// 斩铁剑落点风险（0~1，参考插件 LandingRiskOf）：斩铁剑跃向目标落地，落点就是目标位置。
    /// 密度 0.45（落点 10 米内敌人数，1 人常态不加分、5 人封顶）
    /// + 孤立 0.25（落点 10 米内队友数，0 友拉满、2 友归零）
    /// + 残血 0.20（自身血量 60% 以上不加分、0% 拉满）。
    /// </summary>
    public static float LandingRisk(ICombatFrame frame, in EntitySnapshot target)
    {
        if (target.PositionYalms is not { } center)
            return 0.35f;
        CountAroundPosition(frame, center, LandingRiskRadius, out var allies, out var enemies);
        var density = Math.Clamp((enemies - 1) / 4f, 0f, 1f);
        var isolation = Math.Clamp(1f - allies / 2f, 0f, 1f);
        var hp = FrameQuery.HpPercent(frame.Player) ?? 100;
        var frail = Math.Clamp(1f - hp / 60f, 0f, 1f);
        return Math.Clamp(0.45f * density + 0.25f * isolation + 0.20f * frail, 0f, 1f);
    }

    /// <summary>
    /// 被围攻收手（参考插件 AllyChase）：目标周围 12 米内我方 ≥ 敌方×3 且目标血量 ≤80%、不在射程边缘
    /// （距 20 米上限 >3 米）时，队友会先收掉，这一刀留给队友、省下极限槽。
    /// </summary>
    public static bool AllyChaseBlocked(
        ICombatFrame frame,
        in EntitySnapshot target,
        float distance,
        int targetHpPercent)
    {
        if (target.PositionYalms is not { } center)
            return false;
        CountAroundPosition(frame, center, AllyChaseRadius, out var allies, out var enemies);
        if (enemies < 1 || allies < enemies * AllyChaseRatio)
            return false;
        if (targetHpPercent > AllyChaseHpSkipPercent)
            return false;
        return LeapingRange - distance > AllyChaseEdgeMargin;
    }

    /// <summary>
    /// 拼命模式（参考插件 IsDesperate）：综合健康度 = 0.6×血% + 0.4×蓝%，门槛 60% 且随周围敌人数上抬
    /// （每多 1 人 +6%，上限 +18%）；血 ≤35% 或蓝 ≤20%（放不出下一次自愈）为硬底线。
    /// 拼命模式下所有「等一等」的门槛让位：不蓄势停手、不让队友、不因风险犹豫。
    /// </summary>
    public static bool IsDesperate(ICombatFrame frame)
    {
        if (FrameQuery.HpPercent(frame.Player) is not { } hp)
            return false;
        var mpPercent = frame.Player.CurrentMp is { } mp
            ? (int)Math.Clamp(mp * 100L / PvpMaxMp, 0L, 100L)
            : 100;
        var enemies = CountNearbyEnemies(frame, NearbyEnemyRadius);
        var line = Math.Min(
            100,
            DesperateHealthLinePercent
            + Math.Min(DesperateCrowdMaxBonusPercent, Math.Max(0, enemies - 1) * DesperateCrowdStepPercent));
        var health = (hp * 6 + mpPercent * 4) / 10;
        return health <= line || hp <= DesperateHardHpPercent || mpPercent <= DesperateHardMpPercent;
    }

    /// <summary>射程内是否存在我方崩破且剩余时间足够「再等 holdMs 后仍能飞到落地」的目标（供蓄势停手判定）。</summary>
    public static bool HasOurMarkSurvivingHold(ICombatFrame frame, long holdMs)
    {
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity) || IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > LeapingRange)
                continue;
            if (!TryGetOurMarkRemainingMs(frame, entity.ObjectId, out var remain))
                continue;
            if (remain >= NeedMarkRemainMs(distance) + holdMs)
                return true;
        }
        return false;
    }

    /// <summary>
    /// 斩铁剑射程内、带有我方崩破且未被地天保护的敌方玩家数量（不判斩杀/最小龄，供地天蓄势停手判定用）。
    /// 地天反击会持续给攻击者挂崩破，因此这个数量会在蓄势窗口内增长。
    /// </summary>
    public static int CountOurMarksInLeapingRange(ICombatFrame frame)
    {
        var count = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (!IsEnemyPlayer(frame, entity) || IsUnderChiten(frame, entity.ObjectId))
                continue;
            if (HitboxDistance(frame, entity) is not { } distance || distance > LeapingRange)
                continue;
            if (HasOurMark(frame, entity.ObjectId))
                count++;
        }
        return count;
    }

    /// <summary>目标是否正在读条。</summary>
    public static bool IsCasting(in EntitySnapshot entity) =>
        entity.IsCasting == true || entity.CastRemainingMs is > 0;
}
