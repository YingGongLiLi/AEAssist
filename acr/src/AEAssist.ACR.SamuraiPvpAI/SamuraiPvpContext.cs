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
        bool castBackoff,
        bool targetCasting = false,
        bool targetLeavingRange = false,
        bool stunWillFire = false,
        bool castUnstable = false)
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
        TargetCasting = targetCasting;
        TargetLeavingRange = targetLeavingRange;
        StunWillFire = stunWillFire;
        CastUnstable = castUnstable;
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
    public readonly bool TargetCasting;
    public readonly bool TargetLeavingRange;
    /// <summary>本帧 oGCD 通道会落下刀背击打（就绪、5 米内且目标未处于踉跄）：奥义斩浪先让位给刀背击打。</summary>
    public readonly bool StunWillFire;
    /// <summary>玩家刚移动过（尚未停稳）：此时起手读条会被移动立刻打断并浪费掉天道 proc，先不起手。</summary>
    public readonly bool CastUnstable;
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
        bool useRoleActionContainer,
        SamuraiPvpMovementState movement = SamuraiPvpMovementState.Unknown,
        int nearbyAllies = 0,
        int enemiesAhead = 0,
        uint roleSelection = 0,
        int comboStage = 0,
        bool targetCasting = false,
        bool targetLeavingRange = false,
        bool stunReady = false,
        long guardRemainingMs = 0,
        float enemyCentroidDistance = float.MaxValue,
        bool castUnstable = false,
        SamuraiPvpRiskLevel risk = SamuraiPvpRiskLevel.Unknown,
        bool desperate = false,
        ulong leapingLockId = 0)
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
        Movement = movement;
        NearbyAllies = nearbyAllies;
        EnemiesAhead = enemiesAhead;
        RoleSelection = roleSelection;
        ComboStage = comboStage;
        TargetCasting = targetCasting;
        TargetLeavingRange = targetLeavingRange;
        StunReady = stunReady;
        GuardRemainingMs = guardRemainingMs;
        EnemyCentroidDistance = enemyCentroidDistance;
        CastUnstable = castUnstable;
        Risk = risk;
        Desperate = desperate;
        LeapingLockId = leapingLockId;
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
    /// <summary>位置差分推断出的进场/撤退/追击态势。</summary>
    public readonly SamuraiPvpMovementState Movement;
    public readonly int NearbyAllies;
    public readonly int EnemiesAhead;
    /// <summary>当前 PvP 职能选中标记（4486 浴血 / 4487 敏捷 / 4488 猛击；0 = 未知）。</summary>
    public readonly uint RoleSelection;
    public readonly int ComboStage;
    /// <summary>主目标正在读条：奥义斩浪应让位给刀背击打或等读条结束。</summary>
    public readonly bool TargetCasting;
    /// <summary>主目标正在脱离奥义斩浪范围：暂缓读条。</summary>
    public readonly bool TargetLeavingRange;
    /// <summary>刀背击打是否可用（用于奥义斩浪前置判断）。</summary>
    public readonly bool StunReady;
    /// <summary>防御状态剩余毫秒（敏捷补位用）。</summary>
    public readonly long GuardRemainingMs;
    /// <summary>到敌群重心的距离（雅尔姆；20 米内无敌人时为 float.MaxValue）：用于判断是否真的贴到敌群。</summary>
    public readonly float EnemyCentroidDistance;
    /// <summary>玩家刚移动过（尚未停稳 CastStationaryMs）：明镜输出模式此时不主动开，避免开出来读不出天道雪月花。</summary>
    public readonly bool CastUnstable;
    /// <summary>自身生存风险主档（3 秒档，含逼近速度模型）：供斩铁剑评分里的自身风险成本。</summary>
    public readonly SamuraiPvpRiskLevel Risk;
    /// <summary>拼命模式（含 6 秒锁存）：健康度低/蓝见底/被围时不再「等一等」。</summary>
    public readonly bool Desperate;
    /// <summary>斩铁剑目标锁（参考插件 lockedCastId）：提交后 600ms 内保持同一目标，除非新目标能多杀。</summary>
    public readonly ulong LeapingLockId;
}
