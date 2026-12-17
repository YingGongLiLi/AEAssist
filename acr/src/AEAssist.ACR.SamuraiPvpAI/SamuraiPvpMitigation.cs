using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>目标身上「挡刀」状态的类别（斩铁剑对带有崩破的目标造成最大体力 100% 的伤害）。</summary>
internal enum MitigationKind : byte
{
    None = 0,
    /// <summary>吸收盾：抵消固定量的伤害，会被打穿。</summary>
    Absorb = 1,
    /// <summary>百分比减伤：按比例削减伤害。</summary>
    Reduce = 2,
    /// <summary>免死：体力不会降到 1 以下。</summary>
    Ward = 3,
    /// <summary>无敌：所有攻击都无法造成伤害。</summary>
    Immune = 4,
    /// <summary>伤害转移（被保护）：目标本身不掉血。</summary>
    Transfer = 5,
}

/// <summary>单个目标的挡刀扫描结果：挡刀状态数、估算削减比例、是否被绝对挡死。</summary>
internal readonly struct MitigationScan
{
    public MitigationScan(int count, float cut, bool blocked, MitigationKind worst, float shieldAbsorb)
    {
        Count = count;
        Cut = cut;
        Blocked = blocked;
        Worst = worst;
        ShieldAbsorb = shieldAbsorb;
    }

    public int Count { get; }
    public float Cut { get; }
    public bool Blocked { get; }
    public MitigationKind Worst { get; }
    /// <summary>护盾可吸收的绝对体力（读不到时为 0）。</summary>
    public float ShieldAbsorb { get; }
}

/// <summary>
/// 斩铁剑目标减伤判定：按国服 7.x 状态表预生成的 ID 分类表估算目标这一刀会被削掉多少。
/// 斩铁剑不受防御姿态（3054 / 4792）影响，因此防御不参与削减；免死/无敌/保护直接判为不可斩杀。
/// 吸收盾优先使用帧里的真实护盾百分比（EntitySnapshot.ShieldPercent），读不到时按固定吸收量保守估算。
/// </summary>
internal static class SamuraiPvpMitigation
{
    /// <summary>单个吸收盾的兜底吸收量（读不到 ShieldPercent 时使用）。</summary>
    public const float AbsorbAmount = 22_000f;

    /// <summary>单个百分比减伤状态的默认削减估值。</summary>
    public const float ReduceFactor = 0.18f;

    /// <summary>「减伤 + 吸收盾」复合状态的削减估值（如守护之光、剑身强部）。</summary>
    public const float ComboFactor = 0.30f;

    /// <summary>削减总量封顶，超过即视为绝对杀不死。</summary>
    public const float CutCap = 1.25f;

    /// <summary>勇气（受到伤害减轻 25%）的实测削减。</summary>
    public const float BraveryCut = 0.25f;

    /// <summary>状态属于哪类挡刀；None 表示与斩铁剑无关或为防御姿态。</summary>
    public static MitigationKind KindOf(uint statusId) => statusId switch
    {
        // 减伤（含复合状态 3224 守护之光 / 4320 剑身强部；4479 勇气见 CutForStatus 覆盖）。
        // 3054 与 4792 均为「防御」姿态，斩铁剑明写不受防御效果影响，故不列入。
        2908 or 3003 or 3037 or 3052 or 3088 or 3162 or 3188 or 3210 or 3220 or 3240
            or 3224 or 3281 or 3285 or 3303 or 3360 or 3491 or 3614 or 3673 or 3783 or 3784
            or 3829 or 3832 or 3835 or 3838 or 3853 or 3854 or 3890 or 3896 or 3985 or 4096
            or 4117 or 4168 or 4169 or 4170 or 4231 or 4233 or 4295 or 4304 or 4316 or 4320
            or 4436 or 4479 or 4835 or 4842 or 4857 or 4955 or 5318 or 5321 or 5338 or 5467
            or 5531 => MitigationKind.Reduce,

        // 吸收盾：抵消一定伤害。
        3026 or 3031 or 3047 or 3048 or 3049 or 3050 or 3086 or 3087 or 3097 or 3098
            or 3100 or 3109 or 3110 or 3156 or 3164 or 3173 or 3181 or 3186 or 3199 or 3200
            or 3221 or 3234 or 3235 or 3236 or 3365 or 3422 or 3546 or 3686 or 3687 or 3751
            or 3830 or 3892 or 3903 or 3951 or 3988 or 4040 or 4097 or 4114 or 4115 or 4243
            or 4253 or 4294 or 4330 or 4481 or 4788 or 4800 or 4840 or 4965 or 5319 or 5320
            => MitigationKind.Absorb,

        // 免死：体力不会减少到 1 以下。
        3039 or 3255 or 4183 or 4275 or 5326 => MitigationKind.Ward,

        // 无敌：除特定攻击外一切攻击无效化 / 一切攻击都无法造成伤害。
        3012 or 3118 or 3119 or 3301 or 3302 or 3946 or 4175 or 4234 or 4410 or 4539 or 4875 or 5463
            => MitigationKind.Immune,

        // 伤害转移（被保护）。
        4352 => MitigationKind.Transfer,

        _ => MitigationKind.None,
    };

    /// <summary>指定状态对这一刀的最大体力比例削减（吸收盾按目标最大体力换算固定吸收量）。</summary>
    public static float CutForStatus(uint statusId, MitigationKind kind, float maxHp)
    {
        if (statusId == 4479)
            return BraveryCut;
        if (statusId is 3224 or 4320)
            return ComboFactor;
        return kind switch
        {
            MitigationKind.Absorb => maxHp > 0.05f
                ? Math.Clamp(AbsorbAmount / maxHp, 0f, 1f)
                : 0f,
            MitigationKind.Reduce => ReduceFactor,
            MitigationKind.Ward or MitigationKind.Immune or MitigationKind.Transfer => 1f,
            _ => 0f,
        };
    }

    /// <summary>扫描目标当前帧的挡刀状态与护盾读数。</summary>
    public static MitigationScan Scan(ICombatFrame frame, in EntitySnapshot target)
    {
        var count = 0;
        var cut = 0f;
        var blocked = false;
        var worst = MitigationKind.None;
        var hasAbsorbStatus = false;
        var targetId = target.ObjectId;
        var maxHp = target.MaxHp ?? 0;

        foreach (ref readonly var status in frame.Statuses.Span)
        {
            if (status.TargetObjectId != targetId)
                continue;
            if (status.RemainingMs is <= 0)
                continue;
            var kind = KindOf(status.StatusId);
            if (kind == MitigationKind.None)
                continue;
            count++;
            if (kind is MitigationKind.Ward or MitigationKind.Immune or MitigationKind.Transfer)
            {
                blocked = true;
                if (WorstRank(kind) > WorstRank(worst))
                    worst = kind;
                continue;
            }
            if (kind == MitigationKind.Absorb)
            {
                hasAbsorbStatus = true;
                continue;
            }
            cut += CutForStatus(status.StatusId, kind, maxHp);
        }

        // 吸收盾优先用客户端真实护盾读数；盾值 ≤100 时按百分比理解（PvP 客户端 ShieldValue 的刻度），
        // 大于 100 时按绝对量换算。没有盾读数但有吸收盾状态时退回固定吸收量保守估算。
        var shield = target.ShieldPercent ?? 0;
        var shieldAbsorb = 0f;
        if (shield > 0)
        {
            if (shield <= 100)
            {
                var fraction = Math.Clamp(shield / 100f, 0f, 1f);
                cut += fraction;
                shieldAbsorb = maxHp * fraction;
            }
            else
            {
                shieldAbsorb = shield;
                cut += maxHp > 0.05f ? shield / maxHp : 0f;
            }
        }
        else if (hasAbsorbStatus)
        {
            var fraction = maxHp > 0.05f
                ? Math.Clamp(AbsorbAmount / maxHp, 0f, 1f)
                : 0f;
            cut += fraction;
            shieldAbsorb = maxHp > 0.05f ? AbsorbAmount : 0f;
        }

        if (cut > CutCap)
            cut = CutCap;
        return new MitigationScan(count, cut, blocked, worst, shieldAbsorb);
    }

    /// <summary>按扫描结果估算这一刀命中后目标剩余体力（可为负）；被挡死或数据缺失时返回 null。</summary>
    public static float? EstimatedRemain(in EntitySnapshot target, in MitigationScan scan)
    {
        if (scan.Blocked)
            return null;
        if (target.CurrentHp is not { } hp || target.MaxHp is not { } maxHp || maxHp == 0)
            return null;
        var damage = maxHp * Math.Max(0f, 1f - scan.Cut);
        return hp - damage;
    }

    /// <summary>按扫描结果估算这一刀能否直接斩杀目标。</summary>
    public static bool EstimatedKill(in EntitySnapshot target, in MitigationScan scan) =>
        EstimatedRemain(target, scan) is <= 0.01f;

    /// <summary>目标是否会被这一刀直接斩杀（含挡刀判定）。</summary>
    public static bool CanKill(ICombatFrame frame, in EntitySnapshot target) =>
        EstimatedKill(target, Scan(frame, target));

    private static int WorstRank(MitigationKind kind) => kind switch
    {
        MitigationKind.Immune => 3,
        MitigationKind.Ward => 2,
        MitigationKind.Transfer => 1,
        _ => 0,
    };
}
