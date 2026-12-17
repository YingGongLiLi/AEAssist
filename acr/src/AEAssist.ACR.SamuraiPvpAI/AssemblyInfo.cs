using System.Runtime.CompilerServices;

// 测试与基准工程需要直接访问 internal 的 PvP 规则与策略实现。
[assembly: InternalsVisibleTo("AEAssist4.CombatRoutine.AcrTests")]
[assembly: InternalsVisibleTo("AEAssist4.CombatRoutine.Benchmarks")]
