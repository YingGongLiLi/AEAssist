using System.Numerics;
using AEAssist4.ACR.Common;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist4.Jobs.BlueMage.BlueMageJobFacts;

namespace AEAssist.ACR.BlueMageAI;

/// <summary>零堆分配读取当前帧存活小队成员血量与覆盖范围。</summary>
internal readonly ref struct BlueMageParty
{
    private readonly ICombatFrame _frame;

    public BlueMageParty(ICombatFrame frame)
    {
        _frame = frame;
        Lowest = ReadSelf(frame);
        foreach (ref readonly var member in frame.Party.Span)
        {
            if (TryRead(frame, member, out var ally) && (Lowest is not { } previous || ally.Hp < previous.Hp))
                Lowest = ally;
        }
    }

    public Ally? Lowest { get; }

    public int HurtNearPlayer(float radius, int hp) =>
        HurtAround(_frame.Player.PositionYalms, radius, hp, _frame.Player.ObjectId);

    public int HurtAround(Vector3? position, float radius, int hp, ulong centerObjectId)
    {
        var count = 0;
        if (ReadSelf(_frame) is { } self && Covered(self, position, centerObjectId, radius, hp))
            count++;
        foreach (ref readonly var member in _frame.Party.Span)
        {
            if (TryRead(_frame, member, out var ally) && Covered(ally, position, centerObjectId, radius, hp))
                count++;
        }

        return count;
    }

    public static Ally? ReadSelf(ICombatFrame frame) =>
        frame.Player is { IsDead: false, ObjectId: not 0 } player && FrameQuery.HpPercent(player) is { } hp
            ? new(player.ObjectId, hp, player.Role, player.PositionYalms)
            : null;

    public static bool TryRead(ICombatFrame frame, in PartyMemberSnapshot member, out Ally ally)
    {
        ally = default;
        if (!InReach(frame, member) || FrameQuery.HpPercent(member) is not { } hp)
            return false;

        ally = new(member.ObjectId, hp, member.Role, member.PositionYalms);
        return true;
    }

    public static bool InReach(ICombatFrame frame, in PartyMemberSnapshot member) =>
        PartyQuery.IsAllyReachable(frame, member, HealRange);

    private static bool Covered(in Ally ally, Vector3? center, ulong centerObjectId, float radius, int hp) =>
        ally.Hp <= hp && (ally.Id == centerObjectId || (center is { } origin && ally.Position is { } position
            && new AoeCircle(origin, radius).Distance(position) <= 0));

    /// <summary>单次治疗与距离判断所需的轻量队员快照。</summary>
    internal readonly record struct Ally(ulong Id, int Hp, JobRole? Role, Vector3? Position)
    {
        public ActionTarget Target(ICombatFrame frame) => Id == frame.Player.ObjectId
            ? ActionTarget.Self
            : ActionTarget.ForObjectId(Id);
    }
}
