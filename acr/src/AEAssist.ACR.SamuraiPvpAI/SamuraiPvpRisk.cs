using System.Numerics;
using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>自身生存风险档（参考插件 RiskLevel）：只输出档位，不把估算伪装成概率。</summary>
internal enum SamuraiPvpRiskLevel
{
    Unknown = 0,
    Low = 1,
    Mid = 2,
    High = 3,
}

/// <summary>本帧生存风险快照：1s/3s/5s 三档（3s 为主档：斩铁剑落地约 1.7s + 后摇 + 走出去 1~2s）。</summary>
internal readonly record struct SamuraiPvpRiskSnapshot(
    SamuraiPvpRiskLevel Risk1s,
    SamuraiPvpRiskLevel Risk3s,
    SamuraiPvpRiskLevel Risk5s,
    int EnemiesNow,
    int AlliesNear)
{
    /// <summary>主档折算成 0~1 的风险系数（评分里的自身风险成本，参考插件 selfRisk 表）。</summary>
    public float SelfRisk01 => Risk3s switch
    {
        SamuraiPvpRiskLevel.High => 1.00f,
        SamuraiPvpRiskLevel.Mid => 0.50f,
        SamuraiPvpRiskLevel.Low => 0.15f,
        _ => 0.40f,
    };
}

/// <summary>
/// 逼近速度风险模型（参考 OTFFXIVTools.PvpZantetsuken / Watcher.ComputeRisk）：
///   · 10 米内敌人「现在就能打到我」，三档同时计入；
///   · 10~25 米内敌人按位置差分算朝我这一侧的逼近速度（closing，横向跑动不算威胁），
///     推出多久贴到 10 米（eta ≤ 1s / 3s / 5s 分别计入三档）；
///   · 档位：≥5 敌 或 ≥3 敌且身边 0 友 或 血 &lt;35% 且 ≥2 敌 = 高；
///     ≥3 敌 或 ≥2 敌且 0 友 或 血 &lt;35% = 中；≤1 敌 或 友 ≥ 敌 = 低。
/// 每 200ms 采样一次敌人位置（间隔太短会被网络插值抖动放大成假速度），30m/s 以上视为位移/传送丢弃。
/// </summary>
internal sealed class SamuraiPvpRiskTracker
{
    private const float RiskRadius = 10f;
    private const float ApproachRadius = 25f;
    private const long TrackIntervalMs = 200;
    private const long MinSampleMs = 120;
    private const float MaxClosingSpeed = 30f;
    private const int MaxTracked = 128;

    private readonly Dictionary<ulong, (Vector3 Position, long AtMs)> _previous = new();
    private long _lastFrameMs = long.MinValue;
    private long _lastSampleMs = long.MinValue;

    public SamuraiPvpRiskSnapshot Snapshot { get; private set; }

    public void Reset()
    {
        _previous.Clear();
        _lastFrameMs = long.MinValue;
        _lastSampleMs = long.MinValue;
        Snapshot = default;
    }

    /// <summary>按帧更新；同一帧重复调用幂等。</summary>
    public SamuraiPvpRiskSnapshot Update(ICombatFrame frame)
    {
        var now = frame.Header.SampledAtMs;
        if (now == _lastFrameMs)
            return Snapshot;
        _lastFrameMs = now;
        if (frame.Player.PositionYalms is not { } me)
            return Snapshot;

        var sampleNow = _lastSampleMs == long.MinValue || now - _lastSampleMs >= TrackIntervalMs;
        var e1 = 0;
        var e3 = 0;
        var e5 = 0;
        var enemiesNow = 0;
        var allies = 0;
        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (entity.ObjectId == frame.Player.ObjectId || entity.PositionYalms is not { } position)
                continue;
            var distance = Vector3.Distance(me, position);
            if (SamuraiPvpTargeting.IsEnemyPlayer(frame, entity))
            {
                if (entity.IsDummy == true)
                    continue;
                if (distance <= RiskRadius)
                {
                    enemiesNow++;
                    e1++;
                    e3++;
                    e5++;
                }
                else if (distance <= ApproachRadius)
                {
                    var closing = 0f;
                    if (_previous.TryGetValue(entity.ObjectId, out var previous) && now - previous.AtMs >= MinSampleMs)
                    {
                        var dt = (now - previous.AtMs) / 1000f;
                        var velocity = (position - previous.Position) / dt;
                        var speed = velocity.Length();
                        if (speed > 0.1f && speed < MaxClosingSpeed)
                        {
                            var toMe = me - position;
                            if (toMe.LengthSquared() > 0.0001f)
                                closing = MathF.Max(0f, Vector3.Dot(velocity, Vector3.Normalize(toMe)));
                        }
                    }
                    var eta = closing > 0.3f ? (distance - RiskRadius) / closing : float.MaxValue;
                    if (eta <= 1f)
                        e1++;
                    if (eta <= 3f)
                        e3++;
                    if (eta <= 5f)
                        e5++;
                }
                if (sampleNow && _previous.Count < MaxTracked)
                    _previous[entity.ObjectId] = (position, now);
            }
            else if ((entity.Category == CombatEntityCategory.PartyMember || entity.IsAllianceMember)
                     && entity.IsDead != true
                     && distance <= RiskRadius)
            {
                allies++;
            }
        }
        if (sampleNow)
        {
            _lastSampleMs = now;
            if (_previous.Count >= MaxTracked)
                _previous.Clear();
        }

        var hp = (FrameQuery.HpPercent(frame.Player) ?? 100) / 100f;
        Snapshot = new SamuraiPvpRiskSnapshot(
            Grade(e1, allies, hp),
            Grade(e3, allies, hp),
            Grade(e5, allies, hp),
            enemiesNow,
            allies);
        return Snapshot;
    }

    // 把「N 个敌人会不会在窗口内贴到我」折算成风险档（参考插件 Grade）。
    private static SamuraiPvpRiskLevel Grade(int enemies, int allies, float hp)
    {
        if (enemies >= 5 || (enemies >= 3 && allies == 0) || (hp < 0.35f && enemies >= 2))
            return SamuraiPvpRiskLevel.High;
        if (enemies >= 3 || (enemies >= 2 && allies == 0) || hp < 0.35f)
            return SamuraiPvpRiskLevel.Mid;
        if (enemies <= 1 || allies >= enemies)
            return SamuraiPvpRiskLevel.Low;
        return SamuraiPvpRiskLevel.Mid;
    }
}
