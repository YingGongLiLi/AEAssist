#requires -Version 5.1
<#
PvP branch auto-merge for the local AEAssist git repo.

What it does:
  1. Fetches upstream/main (AEAssistDev/AEAssist) into the local repo.
  2. Pre-flights the merge with 'git merge-tree --write-tree' (no worktree changes)
     to detect whether upstream can be merged cleanly and list conflicting paths.
  3. Merges it into the current 'pvp' branch. On conflict the default is -X ours
     (keep pvp side); every upstream conflicting version is backed up to
     .workbuddy/tmp/pvp-sync/conflicts-<stamp>/ before merging. Use -AbortOnConflict
     to restore the old strict behaviour (abort and leave the branch untouched).
  4. Rebuilds Release host Core + SamuraiPvpAI into Output/Release (runtime root).
  5. Runs host tests and SamuraiPvpAI policy tests; restores old DLLs on failure.
  6. On success, spawns pvp-reload.ps1 detached to stop/start AEAssist4.Loader
     through the OTFFXIVTools MCPBridge (skipped with -NoReload, e.g. on startup
     where the loader has not loaded Core yet).

This replaces the loader's binary autoUpdate (which overwrites locally built
Core/AEAssist4.dll). Keep loader.config.json "autoUpdate": false.
#>
[CmdletBinding()]
param(
    [string]$Branch = 'pvp',
    [string]$Upstream = 'upstream',
    [string]$UpstreamBranch = 'main',
    [string]$Proxy = 'http://127.0.0.1:7890',
    [switch]$NoBuild,
    [switch]$NoTests,
    [int]$GamePid = 0,
    [switch]$NoReload,
    [switch]$AbortOnConflict,
    # 后台静默：不写控制台、loader 侧不再把成功 tail 记进更新日志；文件日志与冲突备份照常保留。
    [switch]$Quiet
)

$ErrorActionPreference = 'Continue'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location -LiteralPath $repoRoot

$stateDir = Join-Path $repoRoot '.workbuddy\tmp\pvp-sync'
New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$logPath = Join-Path $stateDir "sync-$stamp.log"
$resultPath = Join-Path $stateDir 'last-result.json'
$backupDir = Join-Path $stateDir 'backup'

function Write-Log {
    param([string]$Message)
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $Message
    if (-not $Quiet) { Write-Host $line }
    Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8
}

function Write-Result {
    param([string]$Status, [string]$Message, [string[]]$Conflicts = @(), [string]$Before = '', [string]$After = '', [bool]$AutoReload = $false, [string]$Resolution = 'none', [string]$ConflictBackup = '')
    $obj = [ordered]@{
        time           = (Get-Date).ToString('o')
        status         = $Status
        message        = $Message
        branch         = $Branch
        before         = $Before
        after          = $After
        conflicts      = @($Conflicts)
        resolution     = $Resolution
        conflictBackup = $ConflictBackup
        autoReload     = $AutoReload
        log            = $logPath
    }
    $json = $obj | ConvertTo-Json -Depth 4
    Set-Content -LiteralPath $resultPath -Value $json -Encoding UTF8
}

# 防止游戏启动钩子、计划轮询与手动执行同时跑同一份工作区。
$lockStream = $null
try {
    $lockPath = Join-Path $stateDir 'sync.lock'
    $lockStream = [System.IO.File]::Open($lockPath, [System.IO.FileMode]::OpenOrCreate, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
}
catch {
    if (-not $Quiet) { Write-Host "[$(Get-Date -Format 'HH:mm:ss')] another pvp-sync is already running; skip" }
    exit 0
}

function Invoke-Git {
    param([string[]]$GitArgs)
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = (& git @GitArgs 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prev
    }
    return [pscustomobject]@{ ExitCode = $code; Output = $out.Trim() }
}

# 干跑合并：git merge-tree --write-tree 在不改工作区的前提下做真实三方合并。
# exit 0 = 可和平合并；exit 1 = 有冲突。stdout 第一行是合并树 OID，其后是冲突文件列表。
function Test-CleanMerge {
    param([string]$Ours, [string]$Theirs)
    $probe = Invoke-Git @('merge-tree', '--write-tree', '--name-only', '--no-messages', $Ours, $Theirs)
    $paths = @()
    if ($probe.ExitCode -eq 1 -and $probe.Output) {
        $paths = @($probe.Output -split "`r?`n" | Where-Object { $_ } | Select-Object -Skip 1)
    }
    return [pscustomobject]@{ CanMergeCleanly = ($probe.ExitCode -eq 0); Paths = $paths; Raw = $probe.Output }
}

# 把上游（theirs/stage-3）在冲突文件上的版本从 merge-tree 结果里还原出来留档。
# git merge-tree --write-tree 不带 --name-only 时会输出冲突文件的 stage 条目：
#   <mode> <blob> <stage>\t<path>   （stage 3 = theirs）
function Backup-TheirsVersions {
    param([string]$Ours, [string]$Theirs, [string[]]$Paths, [string]$DestDir)
    New-Item -ItemType Directory -Force -Path $DestDir | Out-Null
    $full = Invoke-Git @('merge-tree', '--write-tree', $Ours, $Theirs)
    $blobs = @{}
    foreach ($line in ($full.Output -split "`r?`n")) {
        if ($line -match '^\d+ ([0-9a-f]{40}) 3\t(.+)$') {
            $blobs[$Matches[2]] = $Matches[1]
        }
    }
    $backed = @()
    $manifest = @(
        "Conflict backup",
        "Time:     $(Get-Date -Format 'o')",
        "Ours:     $Ours (pvp branch)",
        "Theirs:   $Theirs (upstream)",
        "Policy:   -X ours (keep pvp side); upstream versions archived below",
        "Conflicting paths: $($Paths.Count)",
        ""
    )
    foreach ($p in $Paths) {
        $blob = $blobs[$p]
        if (-not $blob) {
            $manifest += "  [no stage-3 blob] $p"
            continue
        }
        $content = & git cat-file blob $blob 2>&1 | Out-String
        $safe = ($p -replace '[\\/:*?"<>|]', '_')
        $dest = Join-Path $DestDir $safe
        # 用无 BOM 的 UTF8 写出，避免 Windows PowerShell 默认编码给备份文件加 BOM
        [System.IO.File]::WriteAllText($dest, $content, (New-Object System.Text.UTF8Encoding($false)))
        $manifest += "  $p"
        $manifest += "    upstream blob: $blob"
        $manifest += "    backup file:   $safe"
        $backed += "$p -> $dest"
    }
    # 冲突详情消息（merge-tree 自带），便于事后核对冲突性质
    $manifest += ""
    $manifest += "--- merge-tree conflict messages ---"
    $manifest += ($full.Output -split "`r?`n" | Where-Object { $_ -and $_ -notmatch '^\d+ [0-9a-f]{40} \d\t' })
    $manifestPath = Join-Path $DestDir 'README.txt'
    Set-Content -LiteralPath $manifestPath -Value ($manifest -join "`r`n") -Encoding UTF8
    return $backed
}

function Invoke-Dotnet {
    param([string]$Name, [string[]]$DotnetArgs)
    $logFile = Join-Path $stateDir "$stamp-$Name.log"
    Write-Log "step: $Name"
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & dotnet @DotnetArgs *> $logFile
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $prev
    }
    if ($code -ne 0) {
        Write-Log "$Name failed (exit $code), log: $logFile"
        if (Test-Path -LiteralPath $logFile) {
            if (-not $Quiet) { Get-Content -LiteralPath $logFile -Tail 25 | ForEach-Object { Write-Host "    $_" } }
        }
    }
    else {
        Write-Log "$Name ok"
    }
    return $code
}

$dllPaths = @(
    'Output\Release\AEAssist4\Core\AEAssist4.dll',
    'Output\Release\ACR\SamuraiPvpAI\SamuraiPvpAI.dll'
)

function Backup-Runtime {
    if (Test-Path -LiteralPath $backupDir) { Remove-Item -LiteralPath $backupDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
    foreach ($rel in $dllPaths) {
        $src = Join-Path $repoRoot $rel
        if (Test-Path -LiteralPath $src) {
            $name = ($rel -replace '[\\/:]', '_')
            Copy-Item -LiteralPath $src -Destination (Join-Path $backupDir $name) -Force
        }
    }
}

function Restore-Runtime {
    foreach ($rel in $dllPaths) {
        $name = ($rel -replace '[\\/:]', '_')
        $bak = Join-Path $backupDir $name
        $dst = Join-Path $repoRoot $rel
        if (Test-Path -LiteralPath $bak) {
            Copy-Item -LiteralPath $bak -Destination $dst -Force
            Write-Log "restored $rel"
        }
    }
}

function Start-DetachedReload {
    param([string]$ScriptPath)
    $psExe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $argLine = '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $ScriptPath + '"'
    if ($GamePid -gt 0) { $argLine += ' -GamePid ' + $GamePid }
    $cmdLine = '"' + $psExe + '" ' + $argLine

    # Win32_Process.Create 让重载器脱离本进程树：loader 取消/超时只会杀本脚本，
    # 不会连带杀掉稍后要 stop/start loader 的重载器。
    try {
        $created = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmdLine } -ErrorAction Stop
        if ($created.ReturnValue -eq 0) {
            Write-Log "auto-reload scheduled (pid $($created.ProcessId))"
            return $true
        }
        Write-Log "auto-reload WMI create returned $($created.ReturnValue); falling back to Start-Process"
    }
    catch {
        Write-Log "auto-reload WMI create failed: $($_.Exception.Message); falling back to Start-Process"
    }
    try {
        Start-Process -FilePath $psExe -ArgumentList $argLine -WindowStyle Hidden | Out-Null
        Write-Log 'auto-reload started via Start-Process'
        return $true
    }
    catch {
        Write-Log "auto-reload failed to start: $($_.Exception.Message)"
        return $false
    }
}

try {
    Write-Log "repo: $repoRoot"

    $cur = Invoke-Git @('rev-parse', '--abbrev-ref', 'HEAD')
    if ($cur.ExitCode -ne 0) { throw "git rev-parse failed: $($cur.Output)" }
    if ($cur.Output -ne $Branch) {
        throw "current branch is '$($cur.Output)', expected '$Branch'. Switch to '$Branch' first."
    }

    $dirty = Invoke-Git @('status', '--porcelain', '--untracked-files=no')
    if ($dirty.Output) {
        throw "tracked files have uncommitted changes; commit or stash them first:`n$($dirty.Output)"
    }

    $before = (Invoke-Git @('rev-parse', 'HEAD')).Output
    Write-Log "HEAD before: $before"

    Write-Log "fetching $Upstream/$UpstreamBranch ..."
    $fetch = Invoke-Git @('-c', "http.proxy=$Proxy", 'fetch', $Upstream, $UpstreamBranch)
    if ($fetch.ExitCode -ne 0) {
        Write-Log "proxy fetch failed, retry direct"
        $fetch = Invoke-Git @('fetch', $Upstream, $UpstreamBranch)
    }
    if ($fetch.ExitCode -ne 0) { throw "git fetch failed: $($fetch.Output)" }

    $upstreamRef = "$Upstream/$UpstreamBranch"
    $upHead = (Invoke-Git @('rev-parse', $upstreamRef)).Output
    Write-Log "upstream head: $upHead"

    $isAncestor = Invoke-Git @('merge-base', '--is-ancestor', $upstreamRef, 'HEAD')
    $merged = $false
    if ($isAncestor.ExitCode -eq 0) {
        Write-Log "already up to date; checking build outputs"
        if ($NoBuild) {
            Write-Result -Status 'up-to-date' -Message 'already up to date' -Before $before -After $before
            exit 0
        }
        $headUnix = (Invoke-Git @('log', '-1', '--format=%ct', 'HEAD')).Output
        $headUtc = [DateTimeOffset]::FromUnixTimeSeconds([int64]$headUnix).UtcDateTime
        $stale = $false
        foreach ($rel in $dllPaths) {
            $dll = Join-Path $repoRoot $rel
            if (-not (Test-Path -LiteralPath $dll)) {
                $stale = $true
                break
            }
            if ((Get-Item -LiteralPath $dll).LastWriteTimeUtc -lt $headUtc) {
                $stale = $true
                break
            }
        }
        if (-not $stale) {
            Write-Log "already up to date; build outputs are current"
            Write-Result -Status 'up-to-date' -Message 'already up to date' -Before $before -After $before
            exit 0
        }
        Write-Log "build outputs are older than HEAD; rebuilding without merge"
        $after = $before
        $subject = (Invoke-Git @('log', '-1', '--format=%s')).Output
    }
    else {
        Write-Log "pre-flight merge (merge-tree --write-tree) ..."
        $probe = Test-CleanMerge -Ours 'HEAD' -Theirs $upstreamRef
        $conflictPaths = @($probe.Paths)
        $resolution = 'clean'
        $conflictBackupDir = ''
        if ($probe.CanMergeCleanly) {
            Write-Log "pre-flight: clean merge, no conflicts"
        }
        else {
            Write-Log "pre-flight: $($conflictPaths.Count) conflicting path(s): $($conflictPaths -join ', ')"
            if ($AbortOnConflict) {
                Write-Log '-AbortOnConflict set; leaving branch untouched'
                Write-Result -Status 'conflict' -Message 'pre-flight conflict; aborted' -Conflicts $conflictPaths -Before $before -After $before -Resolution 'aborted'
                exit 2
            }
            # 备份上游冲突版本，再以 -X ours 合并（pvp 侧优先，其余上游更新照常合入）
            $conflictBackupDir = Join-Path $stateDir "conflicts-$stamp"
            $backed = Backup-TheirsVersions -Ours 'HEAD' -Theirs $upstreamRef -Paths $conflictPaths -DestDir $conflictBackupDir
            Write-Log "conflict backup dir: $conflictBackupDir (details in README.txt)"
            Write-Log "backed up $($backed.Count) upstream version(s)"
            foreach ($b in $backed) { Write-Log "  $b" }
            # 冲突详情写入同步日志（逐条），便于事后回放
            $detail = Invoke-Git @('merge-tree', '--write-tree', 'HEAD', $upstreamRef)
            foreach ($line in ($detail.Output -split "`r?`n")) {
                if ($line -match '^(CONFLICT|Auto-merging|warning)') { Write-Log "  [merge-tree] $line" }
            }
            $resolution = 'ours-with-upstream-backup'
        }

        Write-Log "merging $upstreamRef into $Branch ..."
        if ($resolution -eq 'ours-with-upstream-backup') {
            $merge = Invoke-Git @('merge', '-X', 'ours', '--no-edit', $upstreamRef)
        }
        else {
            $merge = Invoke-Git @('merge', '--no-edit', $upstreamRef)
        }
        if ($merge.ExitCode -ne 0) {
            $unmerged = Invoke-Git @('diff', '--name-only', '--diff-filter=U')
            $conflicts = @()
            if ($unmerged.Output) {
                $conflicts = @($unmerged.Output -split "`r?`n" | Where-Object { $_ })
            }
            if ($conflicts.Count -eq 0) { $conflicts = $conflictPaths }
            Write-Log "merge failed; aborting merge"
            Invoke-Git @('merge', '--abort') | Out-Null
            $msg = 'git merge failed: ' + ($merge.Output)
            Write-Log $msg
            Write-Result -Status 'error' -Message $msg -Conflicts $conflicts -Before $before -After $before -Resolution $resolution -ConflictBackup $conflictBackupDir
            exit 2
        }

        $merged = $true
        $after = (Invoke-Git @('rev-parse', 'HEAD')).Output
        $subject = (Invoke-Git @('log', '-1', '--format=%s')).Output
        Write-Log "merged: $after ($subject)"

        if ($NoBuild) {
            Write-Log 'skip build and tests (-NoBuild)'
            Write-Result -Status 'merged-only' -Message $subject -Conflicts $conflictPaths -Before $before -After $after -Resolution $resolution -ConflictBackup $conflictBackupDir
            exit 0
        }
    }

    Backup-Runtime

    $failedStep = $null
    $steps = @(
        @{ Name = 'build-host-release'; Args = @('build', 'src\AEAssist4\AEAssist4.csproj', '-c', 'Release', '-p:Platform=x64', '-nologo', '-v:q') },
        @{ Name = 'build-pvp-release';  Args = @('build', 'acr\src\AEAssist.ACR.SamuraiPvpAI\AEAssist.ACR.SamuraiPvpAI.csproj', '-c', 'Release', '-p:Platform=x64', '-nologo', '-v:q') }
    )
    if (-not $NoTests) {
        $steps += @(
            @{ Name = 'build-host-tests'; Args = @('build', 'test\AEAssist4.CombatRoutine.Tests\AEAssist4.CombatRoutine.Tests.csproj', '-c', 'Debug', '-p:Platform=x64', '-nologo', '-v:q') },
            @{ Name = 'build-acr-tests';  Args = @('build', 'acr\test\AEAssist4.CombatRoutine.AcrTests\AEAssist4.CombatRoutine.AcrTests.csproj', '-c', 'Debug', '-p:Platform=x64', '-nologo', '-v:q') }
        )
    }
    foreach ($step in $steps) {
        if ((Invoke-Dotnet $step.Name $step.Args) -ne 0) {
            $failedStep = 'build-failed'
            break
        }
    }

    if (-not $failedStep -and -not $NoTests) {
        $runSteps = @(
            @{ Name = 'test-host'; Args = @('test\AEAssist4.CombatRoutine.Tests\bin\x64\Debug\AEAssist4.CombatRoutine.Tests.dll') },
            @{ Name = 'test-pvp-policy'; Args = @('acr\test\AEAssist4.CombatRoutine.AcrTests\bin\x64\Debug\AEAssist4.CombatRoutine.AcrTests.dll', '-class', 'AEAssist4.CombatRoutine.Tests.SamuraiPvpPolicyTests') }
        )
        foreach ($step in $runSteps) {
            if ((Invoke-Dotnet $step.Name $step.Args) -ne 0) {
                $failedStep = 'test-failed'
                break
            }
        }
    }

    if ($failedStep) {
        Restore-Runtime
        $short = $after.Substring(0, [Math]::Min(8, $after.Length))
        if ($merged) {
            $msg = "merged $short but $failedStep; old runtime DLLs restored"
        }
        else {
            $msg = "rebuild of $short failed ($failedStep); old runtime DLLs restored"
        }
        Write-Log $msg
        Write-Result -Status $failedStep -Message $msg -Before $before -After $after
        exit 3
    }

    $reloadScheduled = $false
    if (-not $NoReload) {
        $reloadScript = Join-Path $PSScriptRoot 'pvp-reload.ps1'
        if (Test-Path -LiteralPath $reloadScript) {
            $reloadScheduled = Start-DetachedReload -ScriptPath $reloadScript
        }
        else {
            Write-Log "auto-reload skipped: script not found at $reloadScript"
        }
    }
    else {
        Write-Log 'auto-reload skipped (-NoReload)'
    }

    if ($merged) {
        Write-Log "all good: merged ($resolution) and rebuilt"
        Write-Result -Status 'merged' -Message $subject -Before $before -After $after -AutoReload $reloadScheduled -Resolution $resolution -ConflictBackup $conflictBackupDir -Conflicts $conflictPaths
    }
    else {
        Write-Log "all good: rebuilt"
        Write-Result -Status 'rebuilt' -Message $subject -Before $before -After $after -AutoReload $reloadScheduled
    }
    exit 0
}
catch {
    $msg = $_.Exception.Message
    Write-Log "ERROR: $msg"
    Write-Result -Status 'error' -Message $msg
    exit 1
}
