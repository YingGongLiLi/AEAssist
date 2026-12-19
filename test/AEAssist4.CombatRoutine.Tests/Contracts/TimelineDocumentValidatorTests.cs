using System.Text.Json;
using AEAssist4.CombatRoutine.Contracts;
using Xunit;

namespace AEAssist4.CombatRoutine.Tests;

/// <summary>
/// 共享 <see cref="TimelineDocumentValidator"/> 的 schema v4 校验测试：
/// 覆盖合法 encounter 文档与轻量 job 脚本清单、拒绝 v3 及更早版本、坏 JSON、未知/遗留顶层字段、
/// 阶段图监控触发器往返，以及 <c>scripts[]</c> 相对路径安全校验。
/// </summary>
public sealed class TimelineDocumentValidatorTests
{
    [Fact]
    public void AcceptsValidV4JobScriptManifest()
    {
        const string json = """
            {
              "schemaVersion": 4,
              "kind": "job",
              "id": "demo-v4",
              "title": "Demo v4",
              "territoryId": 1228,
              "acrId": "ai.bard",
              "encounterId": "m2s",
              "encounterHash": "0123456789abcdef",
              "scripts": [ "scripts/DemoScript.cs" ],
              "evidence": [],
              "unresolved": []
            }
            """;

        TimelineDocumentValidator.Validate(json, "demo.job.json", requireAcrId: true);
        TimelineDocumentValidator.Validate(json, "demo.job.json", requireAcrId: false);
    }

    [Fact]
    public void AcceptsPureFightScheduleWithoutAcrIdWhenNotRequired()
    {
        const string json = """
            {
              "kind": "encounter",
              "id": "m2s",
              "schemaVersion": 4,
              "title": "Two bosses",
              "territoryId": 1228,
              "contentId": 992,
              "encounter": 102,
              "zone": 73,
              "patch": "7.5",
              "schedule": {
                "lengthMs": 120000,
                "segments": [
                  { "startMs": 10000, "endMs": 15000, "window": "untargetable" }
                ],
                "events": [
                  {
                    "id": "raidwide-1",
                    "offsetMs": 12000,
                    "actionId": 10001,
                    "name": "Opening Raidwide",
                    "castMs": 4000,
                    "impactOffsetMs": 4000,
                    "kind": "Raidwide",
                    "damageType": "Magical",
                    "severity": "High",
                    "skippable": false,
                    "tags": ["mitigate"]
                  }
                ],
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "name": "Phase 1",
                      "transitions": [
                        {
                          "targetPhaseId": "p2",
                          "priority": 10,
                          "trigger": { "kind": "hp-below", "hpPercent": 70 }
                        }
                      ],
                      "syncPoints": [
                        {
                          "expectedOffsetMs": 20000,
                          "windowBeforeMs": 3000,
                          "windowAfterMs": 3000,
                          "trigger": { "kind": "ability-cast", "actionId": 10001 }
                        }
                      ]
                    },
                    {
                      "id": "p2",
                      "name": "Phase 2"
                    }
                  ]
                }
              },
              "layout": { "dummyHost": "boss" },
              "evidence": [],
              "unresolved": []
            }
            """;

        TimelineDocumentValidator.Validate(json, "m2s.encounter.json", requireAcrId: false);

        var hostError = Assert.Throws<FormatException>(
            () => TimelineDocumentValidator.Validate(json, "m2s.encounter.json", requireAcrId: true));
        Assert.Contains("scripts", hostError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("root", """{ "kind": "delay", "durationMs": 100 }""")]
    [InlineData("variables", """[]""")]
    [InlineData("rules", """[]""")]
    [InlineData("mitigationPlan", """[]""")]
    [InlineData("burstPlan", """[]""")]
    [InlineData("schedule", """{ "lengthMs": 1000 }""")]
    [InlineData("unknownExtra", """123""")]
    public void RejectsLegacyTreeAndUnknownTopLevelFieldsOnJobDocument(string fieldName, string fieldValue)
    {
        var json = $$"""
            {
              "schemaVersion": 4,
              "kind": "job",
              "acrId": "ai.bard",
              "encounterId": "m2s",
              "encounterHash": "0123456789abcdef",
              "scripts": [ "scripts/Demo.cs" ],
              "{{fieldName}}": {{fieldValue}}
            }
            """;

        var error = Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(json, "legacy.job.json", requireAcrId: true));
        Assert.Contains(fieldName, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsJobDocumentMissingRequiredManifestFieldsOrBadHashOrEmptyScripts()
    {
        // 缺少 acrId
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate("""
            {
              "schemaVersion": 4,
              "kind": "job",
              "encounterId": "m2s",
              "encounterHash": "0123456789abcdef",
              "scripts": [ "scripts/Demo.cs" ]
            }
            """, "no-acr.job.json", requireAcrId: true));

        // 缺少 encounterId
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate("""
            {
              "schemaVersion": 4,
              "kind": "job",
              "acrId": "ai.bard",
              "encounterHash": "0123456789abcdef",
              "scripts": [ "scripts/Demo.cs" ]
            }
            """, "no-enc.job.json", requireAcrId: true));

        // 非法 encounterHash（长度或非小写十六进制）
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate("""
            {
              "schemaVersion": 4,
              "kind": "job",
              "acrId": "ai.bard",
              "encounterId": "m2s",
              "encounterHash": "BADHASH",
              "scripts": [ "scripts/Demo.cs" ]
            }
            """, "bad-hash.job.json", requireAcrId: true));

        // 空 scripts 数组
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate("""
            {
              "schemaVersion": 4,
              "kind": "job",
              "acrId": "ai.bard",
              "encounterId": "m2s",
              "encounterHash": "0123456789abcdef",
              "scripts": []
            }
            """, "empty-scripts.job.json", requireAcrId: true));

        // 非正 territoryId
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate("""
            {
              "schemaVersion": 4,
              "kind": "job",
              "acrId": "ai.bard",
              "encounterId": "m2s",
              "encounterHash": "0123456789abcdef",
              "territoryId": 0,
              "scripts": [ "scripts/Demo.cs" ]
            }
            """, "zero-territory.job.json", requireAcrId: true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void RejectsNonV4SchemaVersions(int version)
    {
        var json = $$"""{ "schemaVersion": {{version}}, "kind": "encounter", "schedule": { "lengthMs": 1000 } }""";

        var error = Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(json, "old.json"));
        Assert.Contains("schemaVersion", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WrapsMalformedJsonIntoFormatException()
    {
        var error = Assert.Throws<FormatException>(
            () => TimelineDocumentValidator.Validate("{ invalid json", "broken.json"));
        Assert.Contains("invalid JSON", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsInvalidPhaseGraphAndDuplicateEventIds()
    {
        const string badTransition = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 60000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "transitions": [
                        { "targetPhaseId": "missing", "trigger": { "kind": "time", "atMs": 5000 } }
                      ]
                    }
                  ]
                }
              }
            }
            """;
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(badTransition, "bad-trans.json"));

        const string duplicateEvent = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 60000,
                "events": [
                  { "id": "ev1", "offsetMs": 1000, "kind": "Raidwide" },
                  { "id": "ev1", "offsetMs": 2000, "kind": "Raidwide" }
                ]
              }
            }
            """;
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(duplicateEvent, "dup-ev.json"));
    }

    [Fact]
    public void PhaseTriggerOccurrenceRoundTripsThroughReaderAndRejectsOutOfRange()
    {
        const string withOccurrence = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "transitions": [
                        { "targetPhaseId": "p2", "trigger": { "kind": "ability-cast", "actionId": 9917, "occurrence": 2 } }
                      ]
                    },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;

        TimelineDocumentValidator.Validate(withOccurrence, "occurrence.json");
        using var document = JsonDocument.Parse(withOccurrence);
        var schedule = TimelineScheduleReader.Read(document.RootElement.GetProperty("schedule"), "occurrence.json");
        var transition = Assert.Single(schedule.PhaseGraph!.Phases[0].Transitions);
        Assert.Equal(2, transition.Trigger.Occurrence);
        Assert.Contains("x2", transition.Trigger.Describe(), StringComparison.Ordinal);

        var first = TimelinePhaseTrigger.AbilityCast(9917);
        var explicitFirst = TimelinePhaseTrigger.AbilityCast(9917, occurrence: 1);
        Assert.Equal(first.Occurrence, explicitFirst.Occurrence);

        const string occurrenceOutOfRange = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "transitions": [
                        { "targetPhaseId": "p2", "trigger": { "kind": "ability-cast", "actionId": 9917, "occurrence": 0 } }
                      ]
                    },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(occurrenceOutOfRange, "bad-occurrence.json"));
    }

    [Fact]
    public void FocusLimitUsesOverlappingIntervalsAndKeepsUnknownFieldChecks()
    {
        const string json = """
            {"lengthMs":10000,"targets":[
              {"id":"a","role":"focus","dataId":1,"spawnMs":0},
              {"id":"b","role":"focus","dataId":2,"spawnMs":0,"targetable":[[0,5000]]},
              {"id":"c","role":"focus","dataId":3,"spawnMs":5000}
            ]}
            """;
        using var valid = JsonDocument.Parse(json);
        var schedule = TimelineScheduleReader.Read(valid.RootElement, "focus");
        Assert.Equal(["a", "b", "c"], schedule.Targets.Select(target => target.Id));
        using var overlap = JsonDocument.Parse(json.Replace("[0,5000]", "[0,5001]", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => TimelineScheduleReader.Read(overlap.RootElement, "focus"));
        using var unexpected = JsonDocument.Parse(json.Replace("\"lengthMs\"", "\"LengthMs\":1,\"lengthMs\"", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => TimelineScheduleReader.Read(unexpected.RootElement, "focus"));
    }

    [Fact]
    public void ScriptPathRejectsEmbeddedNullAndNormalizesRelativePath()
    {
        Assert.False(TimelineDocumentValidator.TryValidateRelativeScriptPath("scripts/a\0b.cs", out _, out var reason));
        Assert.Equal("script path contains invalid characters", reason);
        Assert.False(TimelineDocumentValidator.TryValidateRelativeScriptPath("../outside.cs", out _, out _));
        Assert.True(TimelineDocumentValidator.TryValidateRelativeScriptPath(@"scripts\./a.cs", out var path, out _));
        Assert.Equal("scripts/a.cs", path);
    }

    [Fact]
    public void EncounterActionIdVariantsRoundTripAndRejectInvalidAliases()
    {
        const string valid = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    { "id": "p1", "events": [
                      { "id": "branch", "offsetMs": 1000, "actionId": 10, "actionIds": [11, 12], "kind": "mechanic", "tags": ["left", "right"] }
                    ] }
                  ]
                }
              }
            }
            """;

        TimelineDocumentValidator.Validate(valid, "variants.json");
        using var document = JsonDocument.Parse(valid);
        var schedule = TimelineScheduleReader.Read(document.RootElement.GetProperty("schedule"), "variants.json");
        var variant = Assert.Single(schedule.PhaseGraph!.Phases[0].Events);
        Assert.Equal(new uint[] { 11, 12 }, variant.ActionIds);
        Assert.Equal(["left", "right"], variant.Tags);
        Assert.True(variant.MatchesActionId(10));
        Assert.True(variant.MatchesActionId(11));
        Assert.True(variant.MatchesActionId(12));
        Assert.False(variant.MatchesActionId(13));

        var withoutAliases = valid.Replace(", \"actionIds\": [11, 12]", "", StringComparison.Ordinal);
        using var legacyDocument = JsonDocument.Parse(withoutAliases);
        var legacySchedule = TimelineScheduleReader.Read(legacyDocument.RootElement.GetProperty("schedule"), "legacy.json");
        Assert.NotEqual(TimelineScheduleHash.Of(legacySchedule), TimelineScheduleHash.Of(schedule));
        var reversed = valid.Replace("[11, 12]", "[12, 11]", StringComparison.Ordinal);
        using var reversedDocument = JsonDocument.Parse(reversed);
        var reversedSchedule = TimelineScheduleReader.Read(reversedDocument.RootElement.GetProperty("schedule"), "reversed.json");
        Assert.Equal(TimelineScheduleHash.Of(schedule), TimelineScheduleHash.Of(reversedSchedule));

        foreach (var aliases in new[] { "[0]", "[10]", "[11, 11]", "[\"11\"]" })
        {
            var invalid = valid.Replace("[11, 12]", aliases, StringComparison.Ordinal);
            Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(invalid, "bad-variants.json"));
        }
    }

    [Fact]
    public void PrePullEventOffsetIsAcceptedWithinBound()
    {
        const string scheduleJson = """
            {
              "lengthMs": 60000,
              "events": [
                { "id": "pre", "offsetMs": -15000, "actionId": 0, "kind": "mechanic" },
                { "id": "pull", "offsetMs": 0, "actionId": 0, "kind": "raidwide" }
              ]
            }
            """;

        using var document = JsonDocument.Parse(scheduleJson);
        var schedule = TimelineScheduleReader.Read(document.RootElement, "prepull.json");
        Assert.Equal(-15_000, schedule.Events[0].OffsetMs);
        Assert.Equal(0, schedule.Events[1].OffsetMs);

        using var tooEarly = JsonDocument.Parse(scheduleJson.Replace("-15000", "-60001", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => TimelineScheduleReader.Read(tooEarly.RootElement, "too-early.json"));
    }

    [Fact]
    public void PhaseTriggerExtendedMonitoringKindsAndExpectedDurationRoundTripAndValidate()
    {
        const string json = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "expectedDurationMs": 45000,
                      "transitions": [
                        { "targetPhaseId": "p2", "priority": 10, "trigger": { "kind": "ability-cast", "actionId": 10001, "stage": "finish", "occurrence": 2 } },
                        { "targetPhaseId": "p2", "priority": 9, "trigger": { "kind": "voice-line", "yellId": 12345 } },
                        { "targetPhaseId": "p2", "priority": 8, "trigger": { "kind": "voice-line", "text": "Burn!", "yellId": 12346 } },
                        { "targetPhaseId": "p2", "priority": 7, "trigger": { "kind": "status-changed", "statusId": 2218, "gained": false, "minStacks": 2, "entityDataId": 11347, "occurrence": 3 } },
                        { "targetPhaseId": "p2", "priority": 6, "trigger": { "kind": "actor-despawn", "entityDataId": 11348, "allCleared": true } },
                        { "targetPhaseId": "p2", "priority": 5, "trigger": { "kind": "headmarker", "iconId": 139, "bnpcNameId": 9001, "occurrence": 2 } },
                        { "targetPhaseId": "p2", "priority": 4, "trigger": { "kind": "tether", "tetherId": 84, "active": false, "entityDataId": 11349 } },
                        { "targetPhaseId": "p2", "priority": 3, "trigger": { "kind": "map-effect", "index": 12, "state": 131073, "occurrence": 2 } },
                        { "targetPhaseId": "p2", "priority": 2, "trigger": { "kind": "director-update", "updateId": 1073741825, "param1": 0, "occurrence": 2 } },
                        { "targetPhaseId": "p2", "priority": 1, "trigger": { "kind": "action-timeline", "timelineId": 456, "entityDataId": 11350 } }
                      ]
                    },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;

        TimelineDocumentValidator.Validate(json, "monitoring.json");
        using var document = JsonDocument.Parse(json);
        var schedule = TimelineScheduleReader.Read(document.RootElement.GetProperty("schedule"), "monitoring.json");
        var p1 = schedule.PhaseGraph!.Phases[0];
        var p2 = schedule.PhaseGraph!.Phases[1];

        Assert.Equal(45000L, p1.ExpectedDurationMs);
        Assert.Null(p2.ExpectedDurationMs);
        Assert.Equal(10, p1.Transitions.Count);

        var castFinish = p1.Transitions[0].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.AbilityCast, castFinish.Kind);
        Assert.Equal(TimelineCastStage.Finish, castFinish.CastStage);
        Assert.Equal(2, castFinish.Occurrence);
        Assert.Equal("cast-finish 10001x2", castFinish.Describe());

        var yellOnly = p1.Transitions[1].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.VoiceLine, yellOnly.Kind);
        Assert.Null(yellOnly.Text);
        Assert.Equal(12345u, yellOnly.YellId);
        Assert.Equal("yell 12345", yellOnly.Describe());

        var textAndYell = p1.Transitions[2].Trigger;
        Assert.Equal("Burn!", textAndYell.Text);
        Assert.Equal(12346u, textAndYell.YellId);
        Assert.Equal("line \"Burn!\" (yell 12346)", textAndYell.Describe());

        var status = p1.Transitions[3].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.StatusChanged, status.Kind);
        Assert.Equal(2218u, status.StatusId);
        Assert.False(status.StatusGained);
        Assert.Equal(2u, status.MinStacks);
        Assert.Equal(11347u, status.EntityDataId);
        Assert.Equal(3, status.Occurrence);
        Assert.Equal("status 2218 ->=2x3", status.Describe());

        var despawn = p1.Transitions[4].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.ActorDespawn, despawn.Kind);
        Assert.Equal(11348u, despawn.EntityDataId);
        Assert.True(despawn.AllCleared);
        Assert.Equal("despawn 0/11348:all", despawn.Describe());

        var headmarker = p1.Transitions[5].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.Headmarker, headmarker.Kind);
        Assert.Equal(139u, headmarker.IconId);
        Assert.Equal(9001u, headmarker.BnpcNameId);
        Assert.Equal(2, headmarker.Occurrence);
        Assert.Equal("headmarker 139x2", headmarker.Describe());

        var tether = p1.Transitions[6].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.Tether, tether.Kind);
        Assert.Equal(84u, tether.TetherId);
        Assert.False(tether.Active);
        Assert.Equal(11349u, tether.EntityDataId);
        Assert.Equal("tether 84=offx1", tether.Describe());

        var mapEffect = p1.Transitions[7].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.MapEffect, mapEffect.Kind);
        Assert.Equal((byte)12, mapEffect.MapIndex);
        Assert.Equal(131073u, mapEffect.MapState);
        Assert.Equal(2, mapEffect.Occurrence);
        Assert.Equal("map-effect 12:00020001x2", mapEffect.Describe());

        var director = p1.Transitions[8].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.DirectorUpdate, director.Kind);
        Assert.Equal(1073741825u, director.DirectorUpdateId);
        Assert.Equal(0u, director.DirectorParam1);
        Assert.Equal(2, director.Occurrence);
        Assert.Equal("director 40000001:00000000x2", director.Describe());

        var actionTimeline = p1.Transitions[9].Trigger;
        Assert.Equal(TimelinePhaseTriggerKind.ActionTimeline, actionTimeline.Kind);
        Assert.Equal((ushort)456, actionTimeline.ActionTimelineId);
        Assert.Equal(11350u, actionTimeline.EntityDataId);
        Assert.Equal("action-timeline 456x1", actionTimeline.Describe());
    }

    [Theory]
    [InlineData("""{ "kind": "ability-cast", "actionId": 10001, "stage": "middle" }""")]
    [InlineData("""{ "kind": "voice-line" }""")]
    [InlineData("""{ "kind": "voice-line", "yellId": 0 }""")]
    [InlineData("""{ "kind": "status-changed", "statusId": 0 }""")]
    [InlineData("""{ "kind": "status-changed", "statusId": 100, "minStacks": 0 }""")]
    [InlineData("""{ "kind": "actor-despawn" }""")]
    [InlineData("""{ "kind": "actor-despawn", "nameId": 0, "entityDataId": 0 }""")]
    [InlineData("""{ "kind": "headmarker", "iconId": 0 }""")]
    [InlineData("""{ "kind": "tether", "tetherId": 0 }""")]
    [InlineData("""{ "kind": "map-effect", "index": 256, "state": 1 }""")]
    [InlineData("""{ "kind": "director-update", "updateId": 0 }""")]
    [InlineData("""{ "kind": "action-timeline", "timelineId": 0 }""")]
    [InlineData("""{ "kind": "action-timeline", "timelineId": 65536 }""")]
    public void RejectsInvalidMonitoringTriggerPayloads(string triggerJson)
    {
        var json = $$"""
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "transitions": [
                        { "targetPhaseId": "p2", "trigger": {{triggerJson}} }
                      ]
                    },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;

        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(json, "invalid-trigger.json"));
    }

    [Fact]
    public void RejectsNonPositiveExpectedDurationMsAndPreservesLegacyScheduleHashes()
    {
        const string legacyJson = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": {
                "lengthMs": 600000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    {
                      "id": "p1",
                      "transitions": [
                        { "targetPhaseId": "p2", "trigger": { "kind": "ability-cast", "actionId": 10001 } },
                        { "targetPhaseId": "p2", "trigger": { "kind": "voice-line", "text": "Behold!" } }
                      ]
                    },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;

        var explicitStartJson = legacyJson.Replace(
            """{ "kind": "ability-cast", "actionId": 10001 }""",
            """{ "kind": "ability-cast", "actionId": 10001, "stage": "start" }""",
            StringComparison.Ordinal);

        using var legacyDoc = JsonDocument.Parse(legacyJson);
        using var explicitStartDoc = JsonDocument.Parse(explicitStartJson);
        var legacySchedule = TimelineScheduleReader.Read(legacyDoc.RootElement.GetProperty("schedule"), "legacy.json");
        var explicitStartSchedule = TimelineScheduleReader.Read(explicitStartDoc.RootElement.GetProperty("schedule"), "start.json");
        var legacyHash = TimelineScheduleHash.Of(legacySchedule);
        Assert.Equal(legacyHash, TimelineScheduleHash.Of(explicitStartSchedule));

        var finishJson = legacyJson.Replace(
            """{ "kind": "ability-cast", "actionId": 10001 }""",
            """{ "kind": "ability-cast", "actionId": 10001, "stage": "finish" }""",
            StringComparison.Ordinal);
        using var finishDoc = JsonDocument.Parse(finishJson);
        Assert.NotEqual(legacyHash, TimelineScheduleHash.Of(
            TimelineScheduleReader.Read(finishDoc.RootElement.GetProperty("schedule"), "finish.json")));

        var yellJson = legacyJson.Replace(
            """{ "kind": "voice-line", "text": "Behold!" }""",
            """{ "kind": "voice-line", "text": "Behold!", "yellId": 55 }""",
            StringComparison.Ordinal);
        using var yellDoc = JsonDocument.Parse(yellJson);
        Assert.NotEqual(legacyHash, TimelineScheduleHash.Of(
            TimelineScheduleReader.Read(yellDoc.RootElement.GetProperty("schedule"), "yell.json")));

        var durationJson = legacyJson.Replace(
            """
                      "id": "p1",
            """,
            """
                      "id": "p1",
                      "expectedDurationMs": 30000,
            """,
            StringComparison.Ordinal);
        using var durationDoc = JsonDocument.Parse(durationJson);
        Assert.NotEqual(legacyHash, TimelineScheduleHash.Of(
            TimelineScheduleReader.Read(durationDoc.RootElement.GetProperty("schedule"), "duration.json")));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TimelinePhase("p1", null, null, [], [], [], []) { ExpectedDurationMs = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new TimelinePhase("p1", null, null, [], [], [], []) { ExpectedDurationMs = -100 });

        var zeroDurationJson = legacyJson.Replace(
            """
                      "id": "p1",
            """,
            """
                      "id": "p1",
                      "expectedDurationMs": 0,
            """,
            StringComparison.Ordinal);
        Assert.Throws<FormatException>(() => TimelineDocumentValidator.Validate(zeroDurationJson, "zero-duration.json"));
    }

    [Fact]
    public void CombatEventKindPreservesValuesAndAuxiliaryValueDefaultsToZero()
    {
        Assert.Equal((byte)0, (byte)CombatEventKind.RequestAccepted);
        Assert.Equal((byte)6, (byte)CombatEventKind.StatusRemoved);
        Assert.Equal((byte)7, (byte)CombatEventKind.CastFinished);
        Assert.Equal((byte)8, (byte)CombatEventKind.Headmarker);
        Assert.Equal((byte)9, (byte)CombatEventKind.Tether);
        Assert.Equal((byte)10, (byte)CombatEventKind.TetherBroken);
        Assert.Equal((byte)11, (byte)CombatEventKind.MapEffect);
        Assert.Equal((byte)12, (byte)CombatEventKind.DirectorUpdate);
        Assert.Equal((byte)13, (byte)CombatEventKind.PlayActionTimeline);
        Assert.Equal((byte)14, (byte)CombatEventKind.EventObjectState);
        Assert.Equal((byte)15, (byte)CombatEventKind.EventObjectAnimation);
        Assert.Equal((byte)16, (byte)CombatEventKind.NpcYell);

        var legacyEvent = new CombatEvent(CombatEventKind.ActionEffect, 10, 100, 500, 1, 1);
        Assert.Equal(0u, legacyEvent.AuxiliaryValue);

        var mapEvent = new CombatEvent(CombatEventKind.MapEffect, 0, 0x00020001u, 600, 1, 2, AuxiliaryValue: 12u);
        Assert.Equal(12u, mapEvent.AuxiliaryValue);
    }

    [Fact]
    public void AcceptsEncounterDocumentWithOptionalScriptsAndPreservesScheduleHash()
    {
        const string withoutScripts = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "id": "m2s",
              "schedule": {
                "lengthMs": 120000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    { "id": "p1" },
                    { "id": "p2" }
                  ]
                }
              }
            }
            """;

        const string withScriptsExplicit = """
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "id": "m2s",
              "schedule": {
                "lengthMs": 120000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    { "id": "p1" },
                    { "id": "p2" }
                  ]
                }
              },
              "scripts": [ "scripts/EncounterSensors.cs" ]
            }
            """;

        const string withScriptsImplicitKind = """
            {
              "schemaVersion": 4,
              "id": "m2s",
              "schedule": {
                "lengthMs": 120000,
                "phaseGraph": {
                  "initialPhaseId": "p1",
                  "phases": [
                    { "id": "p1" },
                    { "id": "p2" }
                  ]
                }
              },
              "scripts": [ "scripts/EncounterSensors.cs" ]
            }
            """;

        TimelineDocumentValidator.Validate(withoutScripts, "m2s.encounter.json", requireAcrId: false);
        TimelineDocumentValidator.Validate(withScriptsExplicit, "m2s.encounter.json", requireAcrId: false);
        TimelineDocumentValidator.Validate(withScriptsImplicitKind, "m2s.encounter.json", requireAcrId: false);

        Assert.Throws<FormatException>(() =>
            TimelineDocumentValidator.Validate(withScriptsExplicit, "m2s.encounter.json", requireAcrId: true));

        using var baseDoc = JsonDocument.Parse(withoutScripts);
        using var scriptDoc = JsonDocument.Parse(withScriptsExplicit);
        var baseSchedule = TimelineScheduleReader.Read(baseDoc.RootElement.GetProperty("schedule"), "base");
        var scriptSchedule = TimelineScheduleReader.Read(scriptDoc.RootElement.GetProperty("schedule"), "scripted");
        Assert.Equal(TimelineScheduleHash.Of(baseSchedule), TimelineScheduleHash.Of(scriptSchedule));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("""[ "../outside.cs" ]""")]
    [InlineData("""[ "/abs/sensor.cs" ]""")]
    [InlineData("""[ "C:\\abs\\sensor.cs" ]""")]
    [InlineData("""[ "scripts/sensor.txt" ]""")]
    [InlineData("""[ "scripts/a.cs", "scripts/a.cs" ]""")]
    [InlineData("""123""")]
    public void RejectsEncounterDocumentWithInvalidScriptsPayload(string scriptsJson)
    {
        var json = $$"""
            {
              "schemaVersion": 4,
              "kind": "encounter",
              "schedule": { "lengthMs": 60000 },
              "scripts": {{scriptsJson}}
            }
            """;

        Assert.Throws<FormatException>(() =>
            TimelineDocumentValidator.Validate(json, "bad-encounter-scripts.encounter.json", requireAcrId: false));
    }
}
