using System.Globalization;
using System.Text;
using AEAssist4.CombatRoutine.Contracts;
using AEAssist4.Timeline.Scripting;
using AEAssist4.Timeline.Validator.Validation;

namespace AEAssist4.Timeline.Validator.Generation.Job;

/// <summary>
/// 时间轴审阅器：编译并提取 <see cref="TimelineCompiledJobPlan"/>（来自 <c>.job.json</c> + <c>scripts[]</c>），
/// 按阶段输出脚本归属、爆发窗口、机制覆盖表（含源码位置 <c>scripts/Foo.cs:Lxx</c>、CD 余量与
/// 无条件/条件分支标记 <c>⚡ HandlerMethodName</c>）、反应式监听与未覆盖高危告警。
/// </summary>
public static class TimelineInspector
{
    /// <summary>生成紧凑 Markdown 审阅报告（支持可选已编译计划或按磁盘路径即时编译）。</summary>
    public static string Inspect(
        TimelineSchedule schedule,
        JobTimelineDocument? job = null,
        JobProfileDocument? profile = null,
        string? encounterId = null,
        string? jobFilePath = null,
        TimelineCompiledJobPlan? compiledPlan = null,
        AcrCapabilityManifest? manifest = null)
    {
        ArgumentNullException.ThrowIfNull(schedule);

        CompiledTimelineScript? ownedCompiled = null;
        string? tempCacheDir = null;
        var compileErrors = new List<string>();
        var planDiagnostics = new List<TimelinePlanDiagnostic>();

        try
        {
            var effectivePlan = compiledPlan;
            if (effectivePlan is null && job is not null && job.Scripts.Count > 0 && !string.IsNullOrWhiteSpace(jobFilePath))
            {
                (ownedCompiled, effectivePlan, tempCacheDir) = TryCompileFromDisk(
                    schedule,
                    job,
                    jobFilePath!,
                    compileErrors,
                    planDiagnostics);
            }

            JobPlanProjection? projection = effectivePlan is not null
                ? JobPlanProjector.Project(
                    schedule,
                    effectivePlan,
                    manifest,
                    profile,
                    ownedCompiled,
                    encounterId ?? job?.EncounterId,
                    TimelineScheduleHash.Of(schedule),
                    job?.AcrId ?? manifest?.AcrId ?? profile?.AcrId)
                : null;

            return RenderMarkdown(schedule, job, profile, encounterId, projection, compileErrors, planDiagnostics);
        }
        finally
        {
            ownedCompiled?.Dispose();
            if (tempCacheDir is not null && Directory.Exists(tempCacheDir))
            {
                try { Directory.Delete(tempCacheDir, recursive: true); }
                catch { }
            }
        }
    }

    private static (CompiledTimelineScript? Compiled, TimelineCompiledJobPlan? Plan, string? TempCacheDir) TryCompileFromDisk(
        TimelineSchedule schedule,
        JobTimelineDocument job,
        string jobFilePath,
        List<string> compileErrors,
        List<TimelinePlanDiagnostic> planDiagnostics)
    {
        var fullJobDir = Path.GetDirectoryName(Path.GetFullPath(jobFilePath));
        if (string.IsNullOrEmpty(fullJobDir))
        {
            compileErrors.Add($"Cannot resolve directory for job file '{jobFilePath}'.");
            return (null, null, null);
        }

        var jobDirWithSep = fullJobDir.EndsWith(Path.DirectorySeparatorChar)
            ? fullJobDir
            : fullJobDir + Path.DirectorySeparatorChar;

        var sources = new List<TimelineScriptSource>(job.Scripts.Count);
        foreach (var raw in job.Scripts)
        {
            if (!TimelineDocumentValidator.TryValidateRelativeScriptPath(raw, out var normalized, out var reason))
            {
                compileErrors.Add($"Invalid script path '{raw}': {reason}.");
                continue;
            }

            var fullPath = Path.GetFullPath(Path.Combine(fullJobDir, normalized));
            if (!fullPath.StartsWith(jobDirWithSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
            {
                compileErrors.Add($"Script file not found: '{normalized}'.");
                continue;
            }

            sources.Add(new TimelineScriptSource(normalized, fullPath, File.ReadAllText(fullPath)));
        }

        if (compileErrors.Count > 0 || sources.Count == 0)
            return (null, null, null);

        var tempCacheDir = Path.Combine(Path.GetTempPath(), "ae-inspect-" + Guid.NewGuid().ToString("N"));
        var compileResult = TimelineScriptCompiler.CompileOrLoadFromCache(sources, tempCacheDir, bypassCache: true);
        foreach (var diag in compileResult.Diagnostics)
        {
            if (diag.Severity == TimelineScriptDiagnosticSeverity.Error)
                compileErrors.Add(diag.ToString());
        }

        if (!compileResult.Success || compileResult.Compiled is null)
            return (null, null, tempCacheDir);

        var extraction = TimelineScriptPlanExtractor.Extract(compileResult.Compiled, schedule);
        planDiagnostics.AddRange(extraction.Diagnostics);
        return (compileResult.Compiled, extraction.Plan, tempCacheDir);
    }

    private static string RenderMarkdown(
        TimelineSchedule schedule,
        JobTimelineDocument? job,
        JobProfileDocument? profile,
        string? encounterId,
        JobPlanProjection? projection,
        List<string> compileErrors,
        List<TimelinePlanDiagnostic> planDiagnostics)
    {
        var sb = new StringBuilder(2048);
        var encName = encounterId ?? job?.EncounterId ?? "encounter";
        var encHash = TimelineScheduleHash.Of(schedule);
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Timeline Inspection: {encName}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Length: {FormatMs(schedule.LengthMs)} ({schedule.LengthMs}ms) | ScheduleHash: `{encHash}`");
        if (job is not null || projection is not null)
        {
            var acrId = job?.AcrId ?? projection?.AcrId ?? "<none>";
            var jobId = job?.Id ?? encName;
            var scriptCount = projection?.Scripts.Count ?? job?.Scripts.Count ?? 0;
            var burstCount = projection?.BurstWindows.Count ?? 0;
            var mechCount = projection?.MechanicWatches.Count ?? 0;
            var reactiveCount = projection?.ReactiveWatches.Count ?? 0;
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"- Job: `{acrId}` (`{jobId}`) | Scripts: {scriptCount} | BurstWindows: {burstCount} | MechanicWatches: {mechCount} | ReactiveWatches: {reactiveCount}");
        }
        sb.AppendLine();

        if (compileErrors.Count > 0 || planDiagnostics.Any(static d => d.Severity == TimelinePlanDiagnosticSeverity.Error))
        {
            sb.AppendLine("## Script Compilation / Plan Errors");
            sb.AppendLine();
            foreach (var err in compileErrors)
                sb.AppendLine(CultureInfo.InvariantCulture, $"- ERR: {err}");
            foreach (var d in planDiagnostics.Where(static d => d.Severity == TimelinePlanDiagnosticSeverity.Error))
                sb.AppendLine(CultureInfo.InvariantCulture, $"- ERR [{d.Code}] `{d.FilePath}:L{d.StartLine}`: {d.Message}");
            sb.AppendLine();
        }

        if (projection is { Scripts.Count: > 0 })
        {
            sb.AppendLine("## Scripts & Owned Phases");
            sb.AppendLine();
            sb.AppendLine("| Script | Class | Owned Phases |");
            sb.AppendLine("| --- | --- | --- |");
            foreach (var s in projection.Scripts)
            {
                var phases = s.DeclaredPhases.Count > 0 ? string.Join(", ", s.DeclaredPhases.Select(static p => $"`{p}`")) : "-";
                sb.AppendLine(CultureInfo.InvariantCulture, $"| `{s.RelativePath}` | `{s.ScriptClassName}` | {phases} |");
            }
            sb.AppendLine();
        }

        if (projection is { BurstWindows.Count: > 0 })
        {
            sb.AppendLine("## Burst Windows");
            sb.AppendLine();
            sb.AppendLine("| Phase | Local Window | Nominal Fight Window | Mode | Source |");
            sb.AppendLine("| --- | --- | --- | --- | --- |");
            foreach (var bw in projection.BurstWindows)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| `{bw.PhaseId}` | {FormatMs(bw.StartMs)}..{FormatMs(bw.EndMs)} | {FormatMs(bw.NominalStartMs)}..{FormatMs(bw.NominalEndMs)} | {bw.Mode} | `{bw.SourceSpan.FilePath}:L{bw.SourceSpan.StartLine}` |");
            }
            sb.AppendLine();
        }

        var watchesByEvent = projection?.MechanicWatches
            .Where(static w => !string.IsNullOrWhiteSpace(w.EventId))
            .GroupBy(static w => w.EventId!, StringComparer.Ordinal)
            .ToDictionary(static g => g.Key, static g => g.ToList(), StringComparer.Ordinal)
            ?? new Dictionary<string, List<JobPlanMechanicWatchProjection>>(StringComparer.Ordinal);

        var navigator = JobTimelineGenerator.PhaseGraphNavigator.Build(schedule);
        var warnings = new List<string>();
        var lastUsesByCommand = new Dictionary<string, List<(string PhaseId, long TriggerMs, bool IsConditional)>>(StringComparer.Ordinal);

        if (schedule.PhaseGraph is not { } graph)
        {
            RenderPhaseSection(
                sb,
                "global",
                "Global Schedule",
                refStartMs: 0L,
                schedule.Events,
                schedule.Segments.Select(static s => new TimelinePhaseScript(s.StartMs, s.DurationMs, s.Window)).ToList(),
                projection,
                profile,
                watchesByEvent,
                navigator,
                lastUsesByCommand,
                warnings);
        }
        else
        {
            var refStarts = JobTimelineGenerator.ComputeNominalPhaseStarts(graph, schedule.LengthMs);
            foreach (var phase in graph.Phases)
            {
                var refStart = refStarts.GetValueOrDefault(phase.Id, 0L);
                var label = string.IsNullOrWhiteSpace(phase.Name) ? phase.Id : $"{phase.Id} ({phase.Name})";
                RenderPhaseSection(
                    sb,
                    phase.Id,
                    label,
                    refStart,
                    phase.Events,
                    phase.Windows,
                    projection,
                    profile,
                    watchesByEvent,
                    navigator,
                    lastUsesByCommand,
                    warnings);
            }
        }

        if (projection is { ReactiveWatches.Count: > 0 })
        {
            sb.AppendLine("## Reactive Watches");
            sb.AppendLine();
            sb.AppendLine("| Phase | Trigger | Action | Source |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var rw in projection.ReactiveWatches)
            {
                var actionDesc = FormatReactiveAction(rw);
                var phaseLabel = rw.Kind == nameof(TimelineWatchKind.PhaseTime) && rw.OffsetMs < 0
                    ? TimelinePhaseAliases.PrePullDisplay
                    : rw.PhaseId;
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| `{phaseLabel}` | `{rw.TriggerSummary}` | {actionDesc} | `{rw.SourceSpan.FilePath}:L{rw.SourceSpan.StartLine}` |");
            }
            sb.AppendLine();
        }

        sb.AppendLine("## Uncovered Critical Mechanics");
        sb.AppendLine();
        if (projection is null)
        {
            sb.AppendLine("- (No compiled job plan provided.)");
        }
        else if (projection.UncoveredEvents.Count == 0)
        {
            sb.AppendLine("- None.");
        }
        else
        {
            foreach (var u in projection.UncoveredEvents)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- `{u.PhaseId}`@{FormatMs(u.OffsetMs)} `{u.EventId}` ({u.Name ?? u.EventId}): {u.Severity} {u.Kind}/{u.DamageType}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## Warnings");
        sb.AppendLine();
        foreach (var d in planDiagnostics.Where(static d => d.Severity == TimelinePlanDiagnosticSeverity.Warning))
            warnings.Add($"[{d.Code}] `{d.FilePath}:L{d.StartLine}`: {d.Message}");

        if (warnings.Count == 0)
        {
            sb.AppendLine("- None.");
        }
        else
        {
            foreach (var w in warnings)
                sb.AppendLine(CultureInfo.InvariantCulture, $"- {w}");
        }

        return sb.ToString();
    }

    private static void RenderPhaseSection(
        StringBuilder sb,
        string phaseId,
        string title,
        long refStartMs,
        IReadOnlyList<TimelineEncounterEvent> events,
        IReadOnlyList<TimelinePhaseScript> windows,
        JobPlanProjection? projection,
        JobProfileDocument? profile,
        Dictionary<string, List<JobPlanMechanicWatchProjection>> watchesByEvent,
        JobTimelineGenerator.PhaseGraphNavigator navigator,
        Dictionary<string, List<(string PhaseId, long TriggerMs, bool IsConditional)>> lastUsesByCommand,
        List<string> warnings)
    {
        sb.AppendLine(CultureInfo.InvariantCulture, $"## Phase `{title}` (ref start: {FormatMs(refStartMs)})");
        sb.AppendLine();
        sb.AppendLine("| Local Offset | Ref Abs Time | Mechanic | Kind / DamageType / Severity | Downtime | Burst Window | Coverage / Watch (CD Margin) | Warning |");
        sb.AppendLine("| --- | --- | --- | --- | --- | --- | --- | --- |");

        foreach (var ev in events)
        {
            var absMs = refStartMs + ev.OffsetMs;
            var downtimeDesc = FormatDowntimeAt(ev.OffsetMs, windows);
            var burstDesc = FormatBurstAt(phaseId, ev.OffsetMs, absMs, projection);
            var (covDesc, rowWarn) = FormatWatchesAndCheck(
                ev, phaseId, watchesByEvent, profile, navigator, lastUsesByCommand, projection is not null);

            if (!string.IsNullOrEmpty(rowWarn))
                warnings.Add($"[{phaseId}@{FormatMs(ev.OffsetMs)}] {ev.Name ?? ev.Id}: {rowWarn}");

            var mechName = ev.Name is { Length: > 0 } ? $"{ev.Name} (`{ev.Id}`)" : $"`{ev.Id}`";
            if (ev.Skippable)
                mechName += " [skip]";

            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {FormatMs(ev.OffsetMs)} | {FormatMs(absMs)} | {mechName} | {ev.Kind} / {ev.DamageType} / {ev.Severity} | {downtimeDesc} | {burstDesc} | {covDesc} | {(string.IsNullOrEmpty(rowWarn) ? "-" : rowWarn)} |");
        }

        if (events.Count == 0)
            sb.AppendLine("| - | - | *(no events)* | - | - | - | - | - |");

        sb.AppendLine();
    }

    private static (string CoverageDesc, string Warning) FormatWatchesAndCheck(
        TimelineEncounterEvent ev,
        string phaseId,
        Dictionary<string, List<JobPlanMechanicWatchProjection>> watchesByEvent,
        JobProfileDocument? profile,
        JobTimelineGenerator.PhaseGraphNavigator navigator,
        Dictionary<string, List<(string PhaseId, long TriggerMs, bool IsConditional)>> lastUsesByCommand,
        bool hasPlan)
    {
        if (!watchesByEvent.TryGetValue(ev.Id, out var watches) || watches.Count == 0)
        {
            if (hasPlan && (ev.Severity >= TimelineEventSeverity.High || ev.Kind == TimelineEncounterEventKind.Knockback))
                return ("-", $"Uncovered {ev.Severity} {ev.Kind}");
            return ("-", string.Empty);
        }

        var parts = new List<string>(watches.Count);
        var rowWarning = string.Empty;

        foreach (var w in watches)
        {
            var triggerMs = w.TriggerOffsetMs ?? ev.OffsetMs;
            var sourceTag = $"`{w.SourceSpan.FilePath}:L{w.SourceSpan.StartLine}`";

            if (w.IsConditional)
            {
                var cmdList = w.ExtractedCommands.Count > 0
                    ? string.Join(", ", w.ExtractedCommands.Select(static c => c.CommandName))
                    : "-";
                var cdNotes = new List<string>();
                foreach (var cmd in w.ExtractedCommands)
                {
                    var marginText = EvaluateCooldownMargin(
                        cmd.CommandName, phaseId, triggerMs, isConditional: true, profile, navigator, lastUsesByCommand, out var warn);
                    cdNotes.Add($"{cmd.CommandName} ({marginText})");
                    if (!string.IsNullOrEmpty(warn) && string.IsNullOrEmpty(rowWarning))
                        rowWarning = warn;
                }

                var branchSummary = cdNotes.Count > 0 ? string.Join(", ", cdNotes) : cmdList;
                parts.Add($"⚡ `{w.HandlerMethodName ?? "handler"}` [{branchSummary}] @ {sourceTag}");
            }
            else if (!string.IsNullOrWhiteSpace(w.DirectCommand))
            {
                var marginText = EvaluateCooldownMargin(
                    w.DirectCommand!, phaseId, triggerMs, isConditional: false, profile, navigator, lastUsesByCommand, out var warn);
                if (!string.IsNullOrEmpty(warn) && string.IsNullOrEmpty(rowWarning))
                    rowWarning = warn;

                var confirmTag = w.ConfirmActionKey is not null ? $" -> confirm `{w.ConfirmActionKey}`" : string.Empty;
                parts.Add($"`{w.DirectCommand}`{confirmTag} ({marginText}) @ {sourceTag}");
            }
            else
            {
                parts.Add($"{w.DisplayName} @ {sourceTag}");
            }
        }

        return (string.Join("; ", parts), rowWarning);
    }

    private static string EvaluateCooldownMargin(
        string command,
        string phaseId,
        long triggerMs,
        bool isConditional,
        JobProfileDocument? profile,
        JobTimelineGenerator.PhaseGraphNavigator navigator,
        Dictionary<string, List<(string PhaseId, long TriggerMs, bool IsConditional)>> lastUsesByCommand,
        out string warning)
    {
        warning = string.Empty;
        var cdMs = TimelineL3Validator.ResolveCooldownMs(command, profile) ?? 0L;
        var marginText = "ready";

        if (cdMs > 0 && lastUsesByCommand.TryGetValue(command, out var prevUses))
        {
            long? minMargin = null;
            foreach (var (prevPhase, prevTrig, _) in prevUses)
            {
                if (navigator.TryMinElapsedMs(prevPhase, prevTrig, phaseId, triggerMs, out var gap))
                {
                    var margin = gap - cdMs;
                    if (minMargin is null || margin < minMargin)
                        minMargin = margin;
                }
            }

            if (minMargin is { } m)
            {
                marginText = m >= 0 ? $"+{m / 1000.0:0.#}s" : $"CONFLICT {m / 1000.0:0.#}s";
                if (m < 0)
                    warning = $"{(isConditional ? "[cond] " : string.Empty)}CD negative margin ({m}ms) for {command}";
            }
        }

        if (!lastUsesByCommand.TryGetValue(command, out var list))
        {
            list = [];
            lastUsesByCommand[command] = list;
        }
        list.Add((phaseId, triggerMs, isConditional));

        return marginText;
    }

    private static string FormatReactiveAction(JobPlanReactiveWatchProjection rw)
    {
        if (rw.IsConditional)
        {
            var cmds = rw.ExtractedCommands.Count > 0
                ? string.Join(", ", rw.ExtractedCommands.Select(static c => $"`{c.CommandName}`"))
                : "-";
            return $"⚡ `{rw.HandlerMethodName ?? "handler"}` ({cmds})";
        }
        return !string.IsNullOrWhiteSpace(rw.DirectCommand)
            ? $"`{rw.DirectCommand}`"
            : $"`{rw.ActionKind}`";
    }

    private static string FormatDowntimeAt(long localOffsetMs, IReadOnlyList<TimelinePhaseScript> windows)
    {
        foreach (var w in windows)
        {
            if (localOffsetMs >= w.OffsetMs && localOffsetMs < w.OffsetMs + w.DurationMs)
                return w.Window.ToString();
        }
        return "-";
    }

    private static string FormatBurstAt(string phaseId, long localOffsetMs, long absMs, JobPlanProjection? projection)
    {
        if (projection is null || projection.BurstWindows.Count == 0)
            return "-";

        foreach (var w in projection.BurstWindows)
        {
            if (string.Equals(w.PhaseId, phaseId, StringComparison.Ordinal)
                && localOffsetMs >= w.StartMs && localOffsetMs < w.EndMs)
            {
                return w.Mode;
            }
        }

        foreach (var w in projection.BurstWindows)
        {
            if (absMs >= w.NominalStartMs && absMs < w.NominalEndMs)
                return w.Mode;
        }

        return "-";
    }

    private static string FormatMs(long ms)
    {
        // 负值表示开怪前倒计时，保留符号而不是输出 "00:-15.0"。
        var neg = ms < 0;
        var totalSec = Math.Abs(ms) / 1000.0;
        var mins = (int)(totalSec / 60);
        var rem = totalSec - mins * 60;
        return string.Create(CultureInfo.InvariantCulture, $"{(neg ? "-" : "")}{mins:00}:{rem:00.0}");
    }
}
