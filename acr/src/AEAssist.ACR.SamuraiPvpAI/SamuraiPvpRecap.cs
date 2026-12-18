using System.Text;
using AEAssist4.CombatRoutine.Contracts;
using static AEAssist.ACR.SamuraiPvpAI.SamuraiPvpTargeting;

namespace AEAssist.ACR.SamuraiPvpAI;

/// <summary>一条 PvP 复盘事件（纯值，不持有帧引用）。</summary>
internal readonly record struct SamuraiPvpRecapEvent(
    long AtMs,
    string Lane,
    string Rule,
    string Action,
    int HpPercent,
    int NearbyEnemies,
    string Movement);

/// <summary>
/// ACR 侧 PvP 复盘：记录最近若干次实际出手与当时的血量/敌人数/态势，生成 Markdown 供宿主"复制复盘给 AI"。
/// 不依赖时间轴，也不跨帧保留帧对象。
/// </summary>
internal sealed class SamuraiPvpRecap
{
    private const int Capacity = 160;
    // 宿主提交到原生冷却/状态生效前，同一动作会在连续帧被重复决策（实测 4–26 帧）；
    // 复盘里把 500ms 内连续相同的 (Lane, Rule, Action) 合并为一次，避免 26 行猛击刷屏。
    private const long DuplicateWindowMs = 500;

    private readonly SamuraiPvpRecapEvent?[] _events = new SamuraiPvpRecapEvent?[Capacity];
    private int _next;
    private int _count;
    private long _sessionStartMs = long.MinValue;

    public int EventCount => _count;

    public void Reset()
    {
        Array.Clear(_events);
        _next = 0;
        _count = 0;
        _sessionStartMs = long.MinValue;
    }

    /// <summary>只记录真正执行的决策；规则名、动作键与态势都转成纯值。</summary>
    public void Observe(ICombatFrame frame, ResolverLane lane, string? ruleId, in ResolverResult result)
    {
        if (result.Outcome != ResolverOutcome.Execute)
            return;
        var now = frame.Header.SampledAtMs;
        if (_sessionStartMs == long.MinValue)
            _sessionStartMs = now;
        var relativeMs = now - _sessionStartMs;
        var laneName = lane.ToString();
        var ruleName = ruleId ?? "unknown";
        var action = result.Intent.ActionKey.Value;
        var normalizedAction = string.IsNullOrEmpty(action) ? "-" : action;
        if (_count > 0
            && _events[(_next - 1 + Capacity) % Capacity] is { } last
            && relativeMs - last.AtMs is >= 0 and < DuplicateWindowMs
            && string.Equals(last.Lane, laneName, StringComparison.Ordinal)
            && string.Equals(last.Rule, ruleName, StringComparison.Ordinal)
            && string.Equals(last.Action, normalizedAction, StringComparison.Ordinal))
        {
            return;
        }
        var movement = DescribeMovement(frame);
        var item = new SamuraiPvpRecapEvent(
            relativeMs,
            laneName,
            ruleName,
            normalizedAction,
            FrameQuery.HpPercent(frame.Player) ?? 0,
            CountNearbyEnemies(frame, NearbyEnemyRadius),
            movement);
        _events[_next] = item;
        _next = (_next + 1) % Capacity;
        if (_count < Capacity)
            _count++;
    }

    /// <summary>生成可直接贴给 AI 的 Markdown 摘要。</summary>
    public string BuildMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Samurai PvP Recap (ACR)");
        sb.AppendLine();
        sb.AppendLine($"- Recorded events: {_count}");
        sb.AppendLine($"- Session duration: {(_sessionStartMs == long.MinValue ? 0 : LastAtMs() - _sessionStartMs)} ms");
        sb.AppendLine("- Columns: relative time / lane / rule / action / own HP / enemies within 10 yalms / movement state");
        sb.AppendLine();
        if (_count == 0)
        {
            sb.AppendLine("No executed actions were recorded in this session.");
            return sb.ToString();
        }

        sb.AppendLine("| Time (ms) | Lane | Rule | Action | HP | Enemies | Movement |");
        sb.AppendLine("|---:|---|---|---|---:|---:|---|");
        var start = (_next - _count + Capacity) % Capacity;
        for (var i = 0; i < _count; i++)
        {
            var item = _events[(start + i) % Capacity];
            if (item is not { } evt)
                continue;
            sb.Append('|').Append(evt.AtMs).Append('|')
              .Append(evt.Lane).Append('|')
              .Append(evt.Rule).Append('|')
              .Append(evt.Action).Append('|')
              .Append(evt.HpPercent).Append('|')
              .Append(evt.NearbyEnemies).Append('|')
              .Append(evt.Movement).Append('|');
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private long LastAtMs()
    {
        for (var i = 1; i <= _count; i++)
        {
            var index = (_next - i + Capacity) % Capacity;
            if (_events[index] is { } evt)
                return _sessionStartMs + evt.AtMs;
        }
        return _sessionStartMs;
    }

    // 态势只写纯文本：递归引用 SpatialTracker 会让它持有可变状态，此处只需按帧位置/朝向给出可读标签。
    private static string DescribeMovement(ICombatFrame frame)
    {
        if (frame.Player.IsMoving != true)
            return "still";
        var facing = SamuraiPvpSpatialTracker.FacingVector(frame.Player.FacingRadians);
        return facing is null ? "moving" : "moving-facing";
    }
}
