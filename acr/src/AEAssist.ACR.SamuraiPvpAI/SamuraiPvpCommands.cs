using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>武士 PvP 命名命令声明（热键切换自动斩铁剑暂停）。</summary>
internal static class SamuraiPvpCommands
{
    public const string CommandToggleLeapingLb = "util.pvp.toggle_leaping_lb";

    public static readonly CommandSpec SpecToggleLeapingLb = AcrCommonCommands.UtilitySpec(
        "Pause or resume automatic Leaping LB for the Samurai PvP rotation.",
        CommandToggleLeapingLb);
}
