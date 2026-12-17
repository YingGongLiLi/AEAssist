using AEAssist4.CombatRoutine.Contracts;
using static AEAssist4.CombatRoutine.Contracts.ActionTargetCompatibility;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>国服 7.x 武士 PvP 动作 ID、状态 ID 与独立动作目录。</summary>
internal static class SamuraiPvpActions
{
    // ── PvP 武器技能与连击（雪风/月光/花车 与 回天变体 冰雪/满月/樱花）──
    public const uint YukikazeId = 29523;
    public const uint GekkoId = 29524;
    public const uint KashaId = 29525;
    public const uint HyosetsuId = 29526;
    public const uint MangetsuId = 29527;
    public const uint OukaId = 29528;

    // ── PvP 奥义斩浪、明镜止水、必杀剑与职能动作 ──
    public const uint OgiNamikiriId = 29530;
    public const uint SotenId = 29532;
    public const uint ChitenId = 29533;
    public const uint StunId = 29535;
    public const uint MeikyoId = 29536;
    public const uint LeapingId = 29537;
    public const uint MeikyoFinisherId = 41454;
    public const uint MeikyoKaeshiId = 41455;
    public const uint ZanshinId = 41577;
    public const uint BloodbathId = 43246;
    public const uint SprintId = 43247;
    public const uint SmiteId = 43248;

    // ── PvP 通用动作与对战职能技能容器 ──
    public const uint PurifyId = 29056;
    public const uint DashId = 29057;
    public const uint HiElixirId = 29055;
    public const uint GuardId = 29054;
    public const uint GuardAltId = 29735;
    public const uint SelfHealId = 29711;
    public const uint RoleActionContainerId = 43259;

    // ── PvP 状态 ──
    public const uint EchoStatusId = 3201;
    public const uint MarkStatusId = 3202;
    public const uint TendoProcStatusId = 3203;
    public const uint ZanshinReadyStatusId = 1318;
    public const uint ZanshinReadyAltStatusId = 3855;
    public const uint ChitenStatusId = 1240;
    public const uint StaggerStatusId = 4306;
    public const uint GuardStatusId = 3054;

    // ── PvP 可被净化解除的异常状态 ──
    public const uint StunStatusId = 1343;
    public const uint HeavyStatusId = 1344;
    public const uint BindStatusId = 1345;
    public const uint SilenceStatusId = 1347;
    public const uint SleepStatusId = 1348;
    public const uint FreezeStatusId = 3219;
    public const uint NaturalMiracleStatusId = 3085;

    // ── PvP 加速状态与「对战专用职能技能」选中标记 ──
    // 冲刺（29057）附加 1342；敏捷（43247，经容器 43259 发动）附加 4477。
    // 4486/4487/4488 是自身携带的「对战专用职能技能选择了浴血/敏捷/猛击」状态，用来确认容器当前会发动哪一个子技能。
    public const uint PvpSprintStatusId = 1342;
    public const uint SwiftStatusId = 4477;
    public const uint RoleBloodbathSelectedStatusId = 4486;
    public const uint RoleSprintSelectedStatusId = 4487;
    public const uint RoleSmiteSelectedStatusId = 4488;

    // ── 动作目录条目 ──
    // 敌方玩家在帧契约里归为 Friendly（非小队玩家，IsHostile=false）。若把玩家目标动作声明成 Hostile，
    // 宿主目标准入（TargetSelection.Admit）会因 IsHostile!=true 拒绝非当前选中的敌人（NotHostile），
    // 自动斩铁剑与切目标攻击都会被拦。声明 Friendly 既保留作者显式 ObjectId 目标，也让提交路径按
    // 真实目标走原生 IsReadyOnTarget + CheckActionRange 校验。自身技保持 Self。
    public static readonly ActionCatalogEntry Yukikaze = Gcd("pvp-yukikaze", YukikazeId, Friendly);
    public static readonly ActionCatalogEntry Gekko = Gcd("pvp-gekko", GekkoId, Friendly);
    public static readonly ActionCatalogEntry Kasha = Gcd("pvp-kasha", KashaId, Friendly);
    public static readonly ActionCatalogEntry Hyosetsu = Gcd("pvp-hyosetsu", HyosetsuId, Self, area: true);
    public static readonly ActionCatalogEntry Mangetsu = Gcd("pvp-mangetsu", MangetsuId, Self, area: true);
    public static readonly ActionCatalogEntry Ouka = Gcd("pvp-ouka", OukaId, Self, area: true);
    public static readonly ActionCatalogEntry OgiNamikiri = Gcd("pvp-oginamikiri", OgiNamikiriId, Friendly, replace: true, area: true);
    public static readonly ActionCatalogEntry MeikyoFinisher = Gcd("pvp-meikyo-finisher", MeikyoFinisherId, Friendly);
    public static readonly ActionCatalogEntry MeikyoKaeshi = Gcd("pvp-meikyo-kaeshi", MeikyoKaeshiId, Friendly);
    public static readonly ActionCatalogEntry Soten = Ogcd("pvp-soten", SotenId, Friendly);
    public static readonly ActionCatalogEntry Chiten = Ogcd("pvp-chiten", ChitenId, Self, replace: true);
    public static readonly ActionCatalogEntry Stun = Ogcd("pvp-stun", StunId, Friendly);
    public static readonly ActionCatalogEntry Meikyo = Ogcd("pvp-meikyo", MeikyoId, Self, replace: true);
    // 斩铁剑是带 5 米溅射的斩杀极限技，是否释放由本包的斩杀阈值与开关决定，不标 IsOffensiveAoe 以免被宿主通用 AoE 开关静默拦截。
    public static readonly ActionCatalogEntry Leaping = Ogcd("pvp-leaping", LeapingId, Friendly);
    public static readonly ActionCatalogEntry Zanshin = Ogcd("pvp-zanshin", ZanshinId, Friendly);
    public static readonly ActionCatalogEntry Bloodbath = Ogcd("role-pvp-bloodbath", BloodbathId, Self);
    public static readonly ActionCatalogEntry Sprint = Ogcd("role-pvp-sprint", SprintId, Self);
    // 国服 7.2 起近战职能技能（浴血/敏捷/猛击）三选一，实战入口是容器 43259「对战专用职能技能」。
    // 目录以 Friendly 声明，让敌方玩家目标显式 ObjectId 通过宿主目标准入（同其它玩家目标动作）。
    // 容器不是可直接施放的独立动作：客户端通过 GetAdjustedActionId(43259) 把它解析成当前选中的
    // 子技能（43246 浴血 / 43247 敏捷 / 43248 猛击）。标 replace: true 让宿主快照/提交都以解析后的
    // 实际动作 ID 进行原生就绪校验与施放，而不是拿容器本身（射程 0、无可选目标）去问 GetActionStatus。
    public static readonly ActionCatalogEntry RoleActionContainer =
        Ogcd("pvp-role-action-container", RoleActionContainerId, Friendly, replace: true);
    public static readonly ActionCatalogEntry Smite = Ogcd("role-pvp-smite", SmiteId, Friendly);

    // PvP 通用动作：净化（解控 + 2 秒免控）、冲刺（常驻 50% 移速，发动其它技能解除）、
    // 防御（4 秒 99% 减伤，发动其它技能解除）与军用圣灵药（4.5 秒读条回满体力魔力）。
    public static readonly ActionCatalogEntry Purify = Ogcd("pvp-purify", PurifyId, Self);
    public static readonly ActionCatalogEntry Dash = Ogcd("pvp-dash", DashId, Self);
    public static readonly ActionCatalogEntry Guard = Ogcd("pvp-guard", GuardId, Self);
    public static readonly ActionCatalogEntry GuardAlt = Ogcd("pvp-guard-alt", GuardAltId, Self);
    public static readonly ActionCatalogEntry HiElixir = Ogcd("pvp-hi-elixir", HiElixirId, Self);
    // 自愈（29711）：对战专用回复动作，恢复力 16000。
    public static readonly ActionCatalogEntry SelfHeal = Ogcd("pvp-self-heal", SelfHealId, Self);

    public static readonly ActionCatalog Catalog = new([
        Yukikaze, Gekko, Kasha, Hyosetsu, Mangetsu, Ouka,
        OgiNamikiri, MeikyoFinisher, MeikyoKaeshi,
        Soten, Chiten, Stun, Meikyo, Leaping, Zanshin,
        Bloodbath, Sprint, Smite, RoleActionContainer,
        Purify, Dash, Guard, GuardAlt, HiElixir, SelfHeal,
    ]);

    private static ActionCatalogEntry Gcd(
        string key,
        uint id,
        ActionTargetCompatibility compatibility,
        bool replace = false,
        bool area = false) =>
        new(new ActionCatalogKey(key), ActionKind.Gcd, id, compatibility, replace)
        {
            IsOffensiveAoe = area,
        };

    private static ActionCatalogEntry Ogcd(
        string key,
        uint id,
        ActionTargetCompatibility compatibility,
        bool replace = false,
        bool area = false) =>
        new(new ActionCatalogKey(key), ActionKind.Ogcd, id, compatibility, replace)
        {
            IsOffensiveAoe = area,
        };
}
