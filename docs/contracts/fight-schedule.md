# Boss 时间轴文件契约（schema 4）

`test/AEAssist4.Simulation/Schedules/*.json` 描述实战标定的 Boss 时间轴数据：战斗总长、不可攻击/机制窗口、目标生命周期、DoT 黑名单、可选阶段图与站位轨迹、标定证据及未确认项。运行时战斗世界按 `FightSchedule` 执行，JSON 文件是其持久化输入格式，采用严格解析与全量校验。

## 类型与文件

| 路径 | 类型 | 职责 |
|---|---|---|
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelineSchedule.cs` | `TimelineSchedule` | 纯值时间轴：总长、全局窗口、DoT 黑名单、目标表、爆发时段与可选 `ResponsePayload` |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelineScheduleReader.cs` | `TimelineScheduleReader` | 解析 `schedule` 段（Core、Simulation 与离线校验器共用） |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelineResponsePayload.cs` | `TimelineResponsePayload` | 职业无关原始应对轴载荷（`RawJson` / `ScheduleHash` / `Origin`） |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelineResponseWindows.cs` | `TimelineResponseWindows` | 核对副本轴哈希、提取通用 `burstWindows` 并挂载 `ResponsePayload`（`SchemaVersion = 1`） |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelineScheduleHash.cs` | `TimelineScheduleHash` | 计算副本轴内容指纹（16 位小写十六进制 SHA-256 前缀） |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/CombatTimeline.cs` | `CombatTimeline` | 通用时间轴查询面（`CombatTimeline.FromSchedule`）；ACR 可直接继承扩展或通过 `AcrTimelineView`（`AEAssist4.ACR.Common`）复用只读查询 |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/ICombatTimeline.cs` | `ICombatTimeline` | ACR 只读门面：`TimelineSchedule? Current` 与 `TimelinePhaseState PhaseState` |
| `src/AEAssist4.CombatRoutine.Contracts/CombatFrame/Events.cs` | `CombatEventKind` / `CombatEvent` | 战斗事件种类（含 `CastFinished`、`Headmarker`、`Tether`、`TetherBroken`、`MapEffect`、`DirectorUpdate`、`PlayActionTimeline`、`EventObjectState`、`EventObjectAnimation`、`NpcYell`）与可选 `AuxiliaryValue` |
| `src/AEAssist4.CombatRoutine.Contracts/Timeline/TimelinePhaseGraph.cs` | `TimelinePhaseGraph` | 阶段图模型：`TimelinePhase`（含可选 `ExpectedDurationMs`）、`TimelinePhaseScript`、`TimelinePhaseTrigger`（含 `TimelineCastStage` 与扩展触发器）、`TimelinePhaseTransition`、`TimelinePhaseSyncPoint` |
| `src/AEAssist4/Modules/CombatRoutine/Timeline/EncounterTimelineLoader.cs` | `EncounterTimelineLoader` | 宿主侧加载副本轴并经 `TimelineResponseWindows.Bind` 绑定应对轴 |
| `src/AEAssist4/Modules/CombatRoutine/Timeline/EncounterSensorHost.cs` | `EncounterSensorHost` | 宿主侧独立托管可选副本感知脚本（`ITimelineEncounterScript`）并执行独立熔断隔离 |
| `src/AEAssist4/Modules/CombatRoutine/Timeline/CombatTimelineService.cs` | `CombatTimelineService` | Core 内当前快照的唯一写入面 |
| `src/AEAssist4/Modules/CombatRoutine/Timeline/CombatTimelineProvider.cs` | `CombatTimelineProvider` | 向 ACR 暴露 `ICombatTimeline` |
| `acr/src/AEAssist4.ACR.Common/AcrTimelineView.cs` | `AcrTimelineView` | ACR 共享只读时间轴视图：封装 `ICombatTimeline` 与 `CombatTimeline.FromSchedule`，按引用对比零分配刷新 |
| `test/AEAssist4.Simulation/Schedules/FightScheduleFile.cs` | `FightScheduleFile` | 解析整份文档（含 `layout`、`phaseGraph`、`evidence`、`unresolved`）并构建 `FightSchedule` |
| `test/AEAssist4.Simulation/FightSchedule.cs` | `FightSchedule` | 模拟世界窗口表与 `Timeline` 本体 |
| `test/AEAssist4.Simulation/FightSchedules.cs` | `FightSchedules` | 注册表：`LoadDirectory` / `Register` / `Resolve` / `TryGetFile` |
| `acr/tools/AEAssist4.Timeline.Validator/Program.cs` | `Program` | 离线校验 `--file` / `--dir`、生成/同步 `.encounter.json`/`.job.json` 与 `verify-acr`，退出码 0/1/2 |

顶层 `evidence` 与 `unresolved` 复用 `test/AEAssist4.Simulation/Profiles/` 下的 `MechanicsEvidence` 与 `MechanicsUnresolved`。

## 顶层与 `schedule` 字段

| 字段 | 类型 | 约束 |
|---|---|---|
| `id` | string | 必填，kebab-case `[a-z0-9]+(-[a-z0-9]+)*`；等于去扩展名后的文件名及 `--schedule=` 键；不得与内置预设重名 |
| `schemaVersion` | int | 必填，必须等于 `4`（其他版本直接拒绝，不做兼容猜测） |
| `title` | string | 可选，人类可读说明 |
| `encounter` / `zone` | int | 可选，FFLogs 元数据 |
| `patch` | string | 可选，标定游戏版本 |
| `schedule.lengthMs` | long | 必填，`> 0`，战斗总长（毫秒） |
| `schedule.segments[]` | object[] | 可选，全局窗口；`startMs ≥ 0`、`endMs > startMs`、`endMs ≤ lengthMs`，升序不重叠；`window` 为 `untargetable\|invulnerable\|action-locked\|player-dead` 的 `+` 组合 |
| `schedule.dotBlacklist[]` | object[] | 可选，`{ dataId, name? }`，`dataId > 0` 且唯一；禁止施加 DoT 的单位 |
| `schedule.targets[]` | object[] | 可选，目标生命周期表；任意时刻最多 2 个可选中的 `focus` 目标，`aoe` 不限 |
| `schedule.burstWindows` | — | **禁止出现**；爆发时段属于应对轴，副本轴声明该字段直接报错 |
| `schedule.events[]` | object[] | 可选，全局机制事件表（`TimelineEncounterEvent`），按 `offsetMs` 升序；`offsetMs` 可为负（最低 `-60000`），表示开怪前倒计时，0 为进战瞬间 |
| `schedule.phaseGraph` | object | 可选，阶段图定义（`{ initialPhaseId, phases[] }`，运行时由 `EncounterPhaseTracker` 推进并校准时钟）；缺省解析为 `null` |
| `scripts[]` | string[] | 可选（`.encounter.json` 专用），受控副本感知 `.cs` 相对路径列表，格式与限制见 [combat-routine-timeline-format.md](../combat-routine-timeline-format.md) |
| `layout` | object | 可选，仅 Simulation 侧使用：`{ dummyHost?, tracks[] }`。每条 track 为 `{ targetId, keyframes: [[atMs, x, z], ...] }`，`targetId` 与 `dummyHost` 必须在 `schedule.targets` 中声明，`atMs ≥ 0` 严格升序，阶梯保持（早于首帧取首帧）；缺省保持原点 |
| `evidence[]` | object[] | 必填且至少 1 条；`kind` ∈ `fflogs\|code\|probe\|external` |
| `unresolved[]` | object[] | 必填（可为空数组）；每条 `id` 唯一，`question`/`currentDefault`/`probe` 非空 |

### `targets[]`

| 字段 | 类型 | 约束 |
|---|---|---|
| `id` | string | 必填，非空标识 |
| `dataId` | uint | 必填，`> 0`，绑定实时实体的稳定键 |
| `bnpcNameId` | uint? | 可选，辅助绑定键 |
| `name` | string? | 可选，仅人读 |
| `role` | string | `focus`（需维护 DoT，同刻可选中上限 2 个）或 `aoe`（仅 AoE 覆盖） |
| `spawnMs` | long | 必填，`0 ≤ spawnMs < lengthMs` |
| `despawnMs` | long? | 可选，`≤ lengthMs`；`null` 表示持续至战斗结束 |
| `targetable` | `[[startMs, endMs], ...]` | 可选，须落在 `[spawnMs, despawnMs ?? lengthMs]` 内且升序不重叠；空表示整个存活期可选中 |

有效可选中判定：`!全局 untargetable && spawnMs ≤ t < despawnMs && (targetable 为空 || t ∈ targetable)`。`action-locked` 只限制玩家行动，不改变目标可选中；`invulnerable` 仅使伤害不结算，不改变可选中。

### `phaseGraph` 与 `phases[]`

阶段图（`TimelinePhaseGraph`）包含 `initialPhaseId`（string，必填，须存在于 `phases[]`）与非空 `phases[]`（`TimelinePhase`），按触发器激活阶段、推进转移并在当前阶段内展开相对时间窗口（`TimelinePhaseScript`）：

- `id`（string，必填）：阶段唯一标识；`name`（string?，可选）：显示名；`reentrant`（bool，可选，默认 `false`）：是否允许重复进入；`expectedDurationMs`（long?，可选；非空时必须 `> 0`）：阶段期望持续时间（毫秒）。
- `entryTrigger`（object?，可选 `TimelinePhaseTrigger`）：入口触发器；`transitions[]`（object[]，可选 `TimelinePhaseTransition`）：含 `targetPhaseId`、`trigger`、可选 `priority`（int，默认 `0`）与 `entryOffsetMs`（long，`0 ≤ entryOffsetMs ≤ int.MaxValue`）。
- `syncPoints[]`（object[]，可选 `TimelinePhaseSyncPoint`）：阶段内时钟校准点，含 `expectedOffsetMs`（long，`≥ 0`）、可选 `windowBeforeMs` / `windowAfterMs`（long，`≥ 0`）与 `trigger`。
- `trigger` / `entryTrigger` 按 `kind` 校验参数键：
  - `time`：`atMs`（long，`≥ 0`）
  - `hp-below`：`hpPercent`（float，`0 < hpPercent ≤ 100`），可选 `entityDataId` / `bnpcNameId`
  - `ability-cast`：`actionId`（uint，`> 0`），可选 `entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）与 `stage`（`"start"` | `"finish"`，对应 `TimelineCastStage`，默认 `"start"`）
  - `action-effect`：`actionId`（uint，`> 0`），可选 `entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）
  - `actor-spawn`：`nameId`（uint）与 `entityDataId`（uint?，`> 0`）至少声明一个非零值
  - `actor-despawn`：`nameId`（uint）与 `entityDataId`（uint?，`> 0`）至少声明一个非零值，可选 `allCleared`（bool，默认 `false`）
  - `targetable-changed`：`targetable`（bool），可选 `entityDataId` / `bnpcNameId`
  - `voice-line`：`text`（string?，非空）与 `yellId`（uint?，`> 0`）至少声明其一
  - `status-changed`：`statusId`（uint，`> 0`），可选 `gained`（bool，默认 `true`）、`minStacks`（uint?，`> 0`）、`entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）
  - `headmarker`：`iconId`（uint，`> 0`），可选 `entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）
  - `tether`：`tetherId`（uint，`> 0`），可选 `active`（bool，默认 `true`）、`entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）
  - `map-effect`：`index`（byte，`0..255`）与 `state`（uint，`≥ 0`），可选 `occurrence`（int，`[1, 64]`，默认 `1`）
  - `director-update`：`updateId`（uint，`> 0`），可选 `param1`（uint?，`≥ 0`）与 `occurrence`（int，`[1, 64]`，默认 `1`）
  - `action-timeline`：`timelineId`（ushort，`> 0`），可选 `entityDataId` / `bnpcNameId` / `occurrence`（int，`[1, 64]`，默认 `1`）
  - `variable`：`variableName`（string，非空），可选 `variableValue`（标量转文本）
  - `any` / `all`：`children` 或 `triggers`（非空子触发器数组，最大嵌套深度 16）
- 哈希向后兼容：`TimelineScheduleHash.Of` 仅在显式提供非默认值（`expectedDurationMs != null`、`stage != "start"`、`yellId != null`）或新增触发器种类时追加对应指纹段落；未使用的旧格式副本轴哈希保持不变。
- `windows[]`（object[]，可选，对应 `TimelinePhase.Windows` / `TimelinePhaseScript[]`）：每项含 `offsetMs`（long，`≥ 0`）、`durationMs`（long，`> 0`）、`window`（`+` 组合标志）、可选 `targetId`（string?，缺省为全局窗口）；同 `targetId` 下须按 `offsetMs` 升序不重叠。
- `events[]`（object[]，可选，对应 `TimelinePhase.Events`）：阶段内机制事件表（`TimelineEncounterEvent[]`）。

## 副本轴与应对轴分离

副本轴只描述 Boss 与怪物事实；爆发时段与职业专属排班存放在同目录 `responses/<id>.json`（通用信封 `schemaVersion = 1`）。

```text
Schedules/m1s.json                       副本轴（schema 4，不含 burstWindows）
Schedules/responses/m1s.json             应对轴（通用信封 burstWindows/scheduleHash + 职业专属字段）
Timelines/<repo>/encounters/{territoryId}/      独立副本轴（*.encounter.json；<repo> 见 timeline-repository-v1.md）
Timelines/<repo>/jobs/{territoryId}/{acrId}/    双文件职业轴（*.job.json，通过 encounterId + encounterHash 绑定）+ 可选 scripts/*.cs
Timelines/_baseline/                            官方仓库，其余子目录为第三方仓库
```

1. **宿主与加载方（职业无关）**：`FightScheduleFile.Load`、`EncounterTimelineLoader.Load` 等调用 `TimelineResponseWindows.Bind(schedule, json, origin)`：
   - 校验 `schemaVersion == 1`、`lengthMs > 0`、`burstWindows` 升序不重叠且不越界；
   - 校验 `scheduleHash == TimelineScheduleHash.Of(schedule)`（仅基于副本轴本体计算），不匹配当场抛 `FormatException`；
   - 将 `burstWindows` 写入 `TimelineSchedule.BurstWindows`，原始 JSON 与哈希封装为 `TimelineResponsePayload` 挂到 `TimelineSchedule.ResponsePayload`。
   - 无对应应对轴文件时正常加载，仅爆发时段为空且 `ResponsePayload == null`。
2. **ACR 策略消费**：宿主负责读文件，ACR 包只读内存快照 `ICombatTimeline.Current`。需要通用爆发时段、DoT 黑名单与停手窗口时通过 `AcrTimelineView`（`AEAssist4.ACR.Common`，内部经 `CombatTimeline.FromSchedule(schedule)` 构建查询）或直接调用 `CombatTimeline.FromSchedule(schedule)` 查询；需要职业专属原始载荷的包可自行读取 `schedule.ResponsePayload` 并复核副本轴哈希。
3. **随库应对轴同步**：`test/AEAssist4.Simulation/Schedules/responses/` 下六份文件与模拟测试锁定的副本轴哈希保持一致；副本轴未变时 `scheduleHash` 保持不变。

## 运行时消费

- **模拟世界（`SimulatedCombatWorld.SetSchedule`）**：
  - 目标按 `Advance` 在 `spawnMs` 出现、`despawnMs` 消失；绑定优先复用场景中相同 `dataId` 实体，未命中则新建（对象 ID 自 `0x40000000` 起）。
  - 每目标 DoT 按 `(targetObjectId, statusId)` 存储，切目标不清除状态，目标消失时清理该目标状态并清空当前目标；`PlayerDead` 只清玩家状态与量谱，不影响目标。
  - DoT 黑名单在 `TryUseAction` 修改状态前按实体 `dataId` 拒绝（`TargetResolutionFailed`），不影响自身 buff 与纯 debuff。
  - `TimelineScheduleReader` 与 `SetSchedule` 双重校验同刻可选中 `focus` 数量不超过 2。
- **宿主与 ACR**：`CombatRoutineService` 在帧中换轴后将不可变 `TimelineSchedule` 写入 `CombatTimelineService`，ACR 通过 `AcrTimelineView.Refresh(ICombatTimeline)` 按 `ICombatTimeline.Current` 引用变化惰性重建内部 `CombatTimeline`（或自行包装 `CombatTimeline.FromSchedule(schedule)`），下一帧生效，不重建 rotation。

## 校验与注册规则

- 格式、schema 版本、字段越界或未知字段均抛出 `InvalidDataException` / `FormatException`（带 `origin`），不返回部分解析结果；非 `4` 版本直接拒绝。
- `FightSchedules.LoadDirectory(path)` 按文件名 ordinal 顺序加载 `*.json` 并注册。
- `FightSchedules.Register` 幂等：同 `id` 且总长、窗口、目标、黑名单、爆发时段完全一致为 no-op，内容不同或与内置预设名（`free`/`none`/`demo`/`immune`/`mix1..mix8`/`death-burst`/`death-song`/`death-empty`）冲突时抛异常。
- `FightSchedules.Resolve` 优先匹配内置名，再查小写化后的文件注册表；`TryGetFile` 仅查文件注册表。

## 离线阶段规格 DSL、副本感知边界与级联同步

- **离线阶段规格 C# DSL（`compose-encounter --phase-script`）**：`AEAssist4.Timeline.Validator` 支持使用强类型 C# 阶段规格脚本（`*.phases.cs`）替代手写 `*.phases.json`。`PhaseSpecScriptCompiler` 编译并执行实现 `IEncounterPhaseSpecScript` 的脚本，通过 `EncounterPhaseSpecBuilder` 声明阶段与锚点，并借助 `TriggerSpec` 工厂方法（如 `TriggerSpec.Retire`、`TriggerSpec.GuardedRetire`、`TriggerSpec.PacketWithFallback` 等）构建防漏退场组合与带技能回退的封包触发器，由 `compose-encounter` 结合 `analyze-encounter` 分析结果机械合成为 `.encounter.json` 并执行 L1+L2 校验。
- **可选副本感知脚本边界（`scripts[]`）**：`.encounter.json` 可选携带 `scripts[]` 指向受控 `ITimelineEncounterScript` 脚本（仅编译于 `TimelineScriptKind.Encounter` 模式）。脚本严格职业无关，仅用于声明有限离散变量（`DeclareVariable`）并在 `EncounterSensorHost` 中响应战斗帧更新变量供 `TimelinePhaseTriggerKind.Variable` 求值；不得包含职业技能、命令、设置变更、热键或爆发时段。
- **级联哈希同步（`sync-encounter`）**：修改 `.encounter.json` 的 `schedule`（含 `phaseGraph`）后，`TimelineScheduleHash.Of(schedule)` 随之改变。通过 `AEAssist4.Timeline.Validator` 的 `sync-encounter` 子命令（`SyncEncounterCommand`）可级联更新引用该 `encounterId` 的 `.job.json` 中的 `encounterHash`，并执行 L1–L3 校验拦截失效的阶段或机制引用。

## 相关测试

- `test/AEAssist4.CombatRoutine.Tests/Contracts/TimelineDocumentValidatorTests.cs` — schema v4 校验、双格式、条件与阶段图解析规则。
- `test/AEAssist4.CombatRoutine.Tests/SimulatedCombatWorldTimelineTests.cs` — 目标生命周期、逐目标可选中、双 `focus` DoT、DoT 黑名单与 `dataId` 绑定。
- `test/AEAssist4.CombatRoutine.Tests/SimulatedAoeSplashAndLayoutTests.cs` — 站位轨迹 `layout` 与 AoE 命中几何。
