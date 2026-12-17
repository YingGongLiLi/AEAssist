using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP GCD 规则所需的本帧只读上下文（不跨帧保留）。</summary>
internal readonly ref struct SamuraiPvpGcdContext
{
    public SamuraiPvpGcdContext(
        ICombatFrame frame,
        ICallbackContext? context,
        EntitySnapshot? target,
        float? distance,
        bool hasEcho,
        bool hasTendoProc,
        int comboStage,
        bool finisherRecentlyUsed,
        bool targetStunnedByUs,
        bool hasNearbyChitenEnemy,
        bool castBackoff)
    {
        Frame = frame;
        Context = context;
        Target = target;
        Distance = distance;
        HasEcho = hasEcho;
        HasTendoProc = hasTendoProc;
        ComboStage = comboStage;
        FinisherRecentlyUsed = finisherRecentlyUsed;
        TargetStunnedByUs = targetStunnedByUs;
        HasNearbyChitenEnemy = hasNearbyChitenEnemy;
        CastBackoff = castBackoff;
    }

    public readonly ICombatFrame Frame;
    public readonly ICallbackContext? Context;
    public readonly EntitySnapshot? Target;
    public readonly float? Distance;
    public readonly bool HasEcho;
    public readonly bool HasTendoProc;
    public readonly int ComboStage;
    public readonly bool FinisherRecentlyUsed;
    public readonly bool TargetStunnedByUs;
    /// <summary>周围 8 米内是否存在处于地天（1240）的敌方武士：为 true 时禁用所有 AoE 技能。</summary>
    public readonly bool HasNearbyChitenEnemy;
    /// <summary>读条刚被打断（移动/受控/目标丢失）后的退避窗口：false 时才允许再次起手读条技。</summary>
    public readonly bool CastBackoff;
}

/// <summary>武士 PvP oGCD 规则所需的本帧只读上下文（不跨帧保留）。</summary>
internal readonly ref struct SamuraiPvpOgcdContext
{
    public SamuraiPvpOgcdContext(
        ICombatFrame frame,
        ICallbackContext? context,
        EntitySnapshot? target,
        float? distance,
        int? hpPercent,
        int targetHpPercent,
        int nearbyEnemies,
        int recentHpDropPercent,
        bool hasEcho,
        bool hasTendoProc,
        bool hasMeikyoFinisherPending,
        bool hasZanshinProc,
        bool hasChitenBuff,
        bool chitenHold,
        bool leapingPaused,
        int leapingKillCount,
        bool leapingSafetyStop,
        long lastLeapingAtMs,
        EntitySnapshot? smiteTarget,
        float? smiteDistance,
        bool hasPurifyableDebuff,
        bool useRoleActionContainer)
    {
        Frame = frame;
        Context = context;
        Target = target;
        Distance = distance;
        HpPercent = hpPercent;
        TargetHpPercent = targetHpPercent;
        NearbyEnemies = nearbyEnemies;
        RecentHpDropPercent = recentHpDropPercent;
        HasEcho = hasEcho;
        HasTendoProc = hasTendoProc;
        HasMeikyoFinisherPending = hasMeikyoFinisherPending;
        HasZanshinProc = hasZanshinProc;
        HasChitenBuff = hasChitenBuff;
        ChitenHold = chitenHold;
        LeapingPaused = leapingPaused;
        LeapingKillCount = leapingKillCount;
        LeapingSafetyStop = leapingSafetyStop;
        LastLeapingAtMs = lastLeapingAtMs;
        SmiteTarget = smiteTarget;
        SmiteDistance = smiteDistance;
        HasPurifyableDebuff = hasPurifyableDebuff;
        UseRoleActionContainer = useRoleActionContainer;
    }

    public readonly ICombatFrame Frame;
    public readonly ICallbackContext? Context;
    public readonly EntitySnapshot? Target;
    public readonly float? Distance;
    public readonly int? HpPercent;
    public readonly int TargetHpPercent;
    public readonly int NearbyEnemies;
    public readonly int RecentHpDropPercent;
    public readonly bool HasEcho;
    public readonly bool HasTendoProc;
    public readonly bool HasMeikyoFinisherPending;
    public readonly bool HasZanshinProc;
    public readonly bool HasChitenBuff;
    /// <summary>地天蓄势停手中：优先放出斩铁剑并保留保命链，其余输出能力技让路。</summary>
    public readonly bool ChitenHold;
    public readonly bool LeapingPaused;
    public readonly int LeapingKillCount;
    public readonly bool LeapingSafetyStop;
    public readonly long LastLeapingAtMs;
    public readonly EntitySnapshot? SmiteTarget;
    public readonly float? SmiteDistance;
    public readonly bool HasPurifyableDebuff;
    public readonly bool UseRoleActionContainer;
}
