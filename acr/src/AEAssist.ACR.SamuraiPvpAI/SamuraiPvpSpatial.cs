using System.Numerics;
using AEAssist4.CombatRoutine.Contracts;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>跨帧推断出的 PvP 位置态势：进场 / 撤退 / 追击 / 稳定。</summary>
internal enum SamuraiPvpMovementState
{
    Unknown,
    Stable,
    Entering,
    Retreating,
    Chasing,
}

/// <summary>本帧空间态势快照（纯值，不持有帧引用）。</summary>
internal readonly record struct SamuraiPvpSpatialSnapshot(
    SamuraiPvpMovementState Movement,
    int NearbyAllies,
    int NearbyEnemies,
    int EnemiesAhead,
    float EnemyCentroidDistance);

/// <summary>
/// ACR 侧空间预判：坐标/朝向/敌我数量都在帧契约里，利用位置差分推断进场、撤退与追击。
/// 只保留少量标量，热重载或进入 rotation 时由 <see cref="Reset"/> 清空。
/// </summary>
internal sealed class SamuraiPvpSpatialTracker
{
    private const long SampleIntervalMs = 120;
    private const long HistoryWindowMs = 1_500;
    private const float MinimumStep = 0.15f;
    private const float EnteringDot = 0.25f;
    private const float RetreatingDot = -0.25f;
    private const float ChasingDot = 0.35f;

    private Vector3 _lastPosition;
    private long _lastSampleAtMs = long.MinValue;
    private Vector3 _lastVelocity;
    private SamuraiPvpMovementState _movement = SamuraiPvpMovementState.Unknown;

    public SamuraiPvpSpatialSnapshot Snapshot { get; private set; }

    public void Reset()
    {
        _lastPosition = default;
        _lastSampleAtMs = long.MinValue;
        _lastVelocity = default;
        _movement = SamuraiPvpMovementState.Unknown;
        Snapshot = default;
    }

    /// <summary>按帧更新位置差分与敌我分布；同一帧重复调用幂等。</summary>
    public SamuraiPvpSpatialSnapshot Update(ICombatFrame frame)
    {
        var now = frame.Header.SampledAtMs;
        if (_lastSampleAtMs == now)
            return Snapshot;

        var position = frame.Player.PositionYalms;
        var nearbyEnemies = 0;
        var nearbyAllies = 0;
        var enemiesAhead = 0;
        var enemyCenter = Vector3.Zero;
        var enemyCount = 0;
        var facing = FacingVector(frame.Player.FacingRadians);

        foreach (ref readonly var entity in frame.Entities.Span)
        {
            if (entity.ObjectId == frame.Player.ObjectId || entity.PositionYalms is not { } entityPosition)
                continue;
            var distance = Vector3.Distance(position ?? entityPosition, entityPosition);
            if (SamuraiPvpTargeting.IsEnemyPlayer(frame, entity))
            {
                if (distance <= SamuraiPvpTargeting.NearbyEnemyRadius)
                    nearbyEnemies++;
                if (distance <= SamuraiPvpTargeting.AutoTargetRange)
                {
                    enemyCenter += entityPosition;
                    enemyCount++;
                    if (facing is { } forward
                        && Vector3.Dot(Vector3.Normalize(entityPosition - (position ?? entityPosition)), forward) >= EnteringDot)
                    {
                        enemiesAhead++;
                    }
                }
            }
            else if ((entity.Category == CombatEntityCategory.PartyMember || entity.IsAllianceMember)
                     && distance <= SamuraiPvpTargeting.NearbyEnemyRadius)
            {
                nearbyAllies++;
            }
        }

        var centroidDistance = enemyCount > 0
            ? Vector3.Distance(position ?? enemyCenter / enemyCount, enemyCenter / enemyCount)
            : float.MaxValue;
        var movement = Classify(position, now, facing, enemyCount > 0 ? enemyCenter / enemyCount : (Vector3?)null);
        Snapshot = new SamuraiPvpSpatialSnapshot(movement, nearbyAllies, nearbyEnemies, enemiesAhead, centroidDistance);
        return Snapshot;
    }

    // 位置差分：朝向敌人靠近 = 进场；朝敌人远离 = 撤退；敌人在前方但距离拉远 = 追击失手/重新接敌。
    private SamuraiPvpMovementState Classify(Vector3? position, long now, Vector3? facing, Vector3? enemyCenter)
    {
        if (position is not { } current)
        {
            _lastSampleAtMs = long.MinValue;
            return _movement;
        }
        if (_lastSampleAtMs == long.MinValue)
        {
            _lastPosition = current;
            _lastSampleAtMs = now;
            return _movement;
        }
        var elapsed = now - _lastSampleAtMs;
        if (elapsed <= 0)
            return _movement;
        if (elapsed > HistoryWindowMs)
        {
            _lastVelocity = default;
            _movement = SamuraiPvpMovementState.Stable;
            _lastPosition = current;
            _lastSampleAtMs = now;
            return _movement;
        }

        var delta = current - _lastPosition;
        _lastPosition = current;
        _lastSampleAtMs = now;
        if (delta.Length() < MinimumStep)
        {
            _movement = SamuraiPvpMovementState.Stable;
            return _movement;
        }
        var velocity = delta / MathF.Max(1f, elapsed / 1000f);
        _lastVelocity = Vector3.Lerp(_lastVelocity, velocity, 0.5f);

        if (facing is not { } forward || enemyCenter is not { } center)
        {
            _movement = SamuraiPvpMovementState.Stable;
            return _movement;
        }
        var towardEnemy = Vector3.Normalize(center - current);
        var dot = Vector3.Dot(Vector3.Normalize(_lastVelocity), towardEnemy);
        _movement = dot >= EnteringDot
            ? SamuraiPvpMovementState.Entering
            : dot <= RetreatingDot
                ? SamuraiPvpMovementState.Retreating
                : Vector3.Dot(forward, towardEnemy) >= ChasingDot
                    ? SamuraiPvpMovementState.Chasing
                    : SamuraiPvpMovementState.Stable;
        return _movement;
    }

    // FacingRadians 的方向约定为 (sin f, 0, cos f)。
    internal static Vector3? FacingVector(float? facingRadians)
    {
        if (facingRadians is not { } radians || !float.IsFinite(radians))
            return null;
        var vector = new Vector3(MathF.Sin(radians), 0f, MathF.Cos(radians));
        return vector.LengthSquared() > 0.001f ? vector : null;
    }
}
