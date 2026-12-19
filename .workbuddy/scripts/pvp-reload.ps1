#requires -Version 5.1
<#
Auto-reload AEAssist4.Loader through the OTFFXIVTools MCPBridge after pvp-sync.ps1
has merged/rebuilt Release outputs while the game is running.

pvp-sync.ps1 starts this script as a detached process (Win32_Process.Create) on
success, so stopping the loader cannot kill the reloader before it restarts it.
The bridge instance id is random per game process, so discover it via GET /status
on the candidate loopback ports instead of hardcoding one.

Safe no-op when the game / MCPBridge is not running. Result is written to
.workbuddy/tmp/pvp-sync/reload-result.json and reload.log for diagnosis.
#>
[CmdletBinding()]
param(
    [string]$PluginName = 'AEAssist4.Loader',
    [int]$GamePid = 0,
    [int]$WaitMs = 4000,
    [int]$StopTimeoutSec = 30,
    [int]$StartTimeoutSec = 60
)

$ErrorActionPreference = 'Continue'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$stateDir = Join-Path $repoRoot '.workbuddy\tmp\pvp-sync'
New-Item -ItemType Directory -Force -Path $stateDir | Out-Null
$logPath = Join-Path $stateDir 'reload.log'
$resultPath = Join-Path $stateDir 'reload-result.json'

function Write-Log {
    param([string]$Message)
    $line = "[{0}] {1}" -f (Get-Date -Format 'HH:mm:ss'), $Message
    Write-Host $line
    try { Add-Content -LiteralPath $logPath -Value $line -Encoding UTF8 } catch { }
}

function Write-Result {
    param(
        [string]$Status,
        [string]$Message,
        [int]$BridgePort = 0,
        [int]$DurationMs = 0
    )
    $obj = [ordered]@{
        time       = (Get-Date).ToString('o')
        status     = $Status
        message    = $Message
        plugin     = $PluginName
        gamePid    = $GamePid
        bridgePort = $BridgePort
        durationMs = $DurationMs
        log        = $logPath
    }
    try {
        Set-Content -LiteralPath $resultPath -Value ($obj | ConvertTo-Json -Depth 4) -Encoding UTF8
    }
    catch { }
}

# 防止重叠的重载器同时 stop/start。
$lockStream = $null
try {
    $lockStream = [System.IO.File]::Open(
        (Join-Path $stateDir 'reload.lock'),
        [System.IO.FileMode]::OpenOrCreate,
        [System.IO.FileAccess]::ReadWrite,
        [System.IO.FileShare]::None)
}
catch {
    Write-Log 'another pvp-reload is already running; skip'
    exit 0
}

$startedAt = Get-Date
try {
    Write-Log "reload requested: plugin=$PluginName gamePid=$GamePid waitMs=$WaitMs"
    if ($WaitMs -gt 0) { Start-Sleep -Milliseconds $WaitMs }

    $ports = @(47833, 47834) + (47836..47849)
    $bridges = @()
    foreach ($port in $ports) {
        try {
            $status = Invoke-RestMethod -Uri "http://127.0.0.1:$port/status" -TimeoutSec 1 -ErrorAction Stop
            if ($status.plugin -eq 'OTFFXIVTools.McpBridge' -and $status.instanceId) {
                $entry = [pscustomobject]@{
                    Base       = "http://127.0.0.1:$port"
                    InstanceId = [string]$status.instanceId
                    GamePid    = [int]$status.pid
                    Port       = $port
                }
                $bridges += $entry
                if ($GamePid -le 0 -or $entry.GamePid -eq $GamePid) { break }
            }
        }
        catch { }
    }

    if ($bridges.Count -eq 0) {
        Write-Log 'MCP bridge not reachable (game not running?); reload skipped'
        Write-Result -Status 'offline' -Message 'MCP bridge not reachable; reload skipped'
        exit 0
    }

    $bridge = $null
    if ($GamePid -gt 0) {
        $bridge = $bridges | Where-Object { $_.GamePid -eq $GamePid } | Select-Object -First 1
        if ($null -eq $bridge) {
            Write-Log "bridge for game pid $GamePid not found; reload skipped"
            Write-Result -Status 'offline' -Message "MCP bridge for game pid $GamePid not found; reload skipped"
            exit 0
        }
    }
    else {
        $bridge = $bridges | Select-Object -First 1
    }

    $base = $bridge.Base
    $headers = @{ 'X-OT-Bridge-Instance' = $bridge.InstanceId }
    Write-Log "bridge found: port=$($bridge.Port) gamePid=$($bridge.GamePid)"

    function Get-PluginEntry {
        try {
            $list = Invoke-RestMethod -Uri "$base/plugins/list" -Headers $headers -TimeoutSec 5 -ErrorAction Stop
            return @($list.plugins) | Where-Object { $_.InternalName -eq $PluginName } | Select-Object -First 1
        }
        catch {
            return $null
        }
    }

    $entry = Get-PluginEntry
    if ($null -eq $entry) {
        Write-Log "plugin $PluginName not listed; reload skipped"
        Write-Result -Status 'not-listed' -Message "plugin $PluginName not listed; reload skipped" -BridgePort $bridge.Port
        exit 0
    }
    if (-not $entry.IsLoaded) {
        Write-Log "plugin $PluginName is not loaded; reload skipped"
        Write-Result -Status 'not-loaded' -Message "plugin $PluginName is not loaded; reload skipped" -BridgePort $bridge.Port
        exit 0
    }

    $narrateOff = $false
    try {
        try {
            Invoke-RestMethod -Uri "$base/chat/narrate?on=0" -Method Post -Headers $headers -TimeoutSec 5 -ErrorAction Stop | Out-Null
            $narrateOff = $true
        }
        catch { }

        $stopResp = Invoke-RestMethod -Uri "$base/devplugin/stop?name=$PluginName" -Method Post -Headers $headers -TimeoutSec 15 -ErrorAction Stop
        Write-Log "stop requested: $($stopResp | ConvertTo-Json -Compress)"

        $stopped = $false
        $deadline = (Get-Date).AddSeconds($StopTimeoutSec)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 500
            $p = Get-PluginEntry
            if ($null -eq $p -or -not $p.IsLoaded) {
                $stopped = $true
                break
            }
        }
        if (-not $stopped) {
            $msg = "plugin did not unload within ${StopTimeoutSec}s"
            Write-Log $msg
            Write-Result -Status 'stop-timeout' -Message $msg -BridgePort $bridge.Port -DurationMs ([int]((Get-Date) - $startedAt).TotalMilliseconds)
            exit 1
        }
        Write-Log 'plugin unloaded; starting again'

        # 给 ALC / 插件清理留出一点时间，避免紧贴卸载立刻加载。
        Start-Sleep -Milliseconds 800

        $startResp = Invoke-RestMethod -Uri "$base/devplugin/start?name=$PluginName" -Method Post -Headers $headers -TimeoutSec 15 -ErrorAction Stop
        Write-Log "start requested: $($startResp | ConvertTo-Json -Compress)"

        $started = $false
        $deadline = (Get-Date).AddSeconds($StartTimeoutSec)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 700
            $p = Get-PluginEntry
            if ($null -ne $p -and $p.IsLoaded) {
                $started = $true
                break
            }
        }
        if (-not $started) {
            $msg = "plugin did not load within ${StartTimeoutSec}s"
            Write-Log $msg
            Write-Result -Status 'start-timeout' -Message $msg -BridgePort $bridge.Port -DurationMs ([int]((Get-Date) - $startedAt).TotalMilliseconds)
            exit 1
        }

        $ms = [int]((Get-Date) - $startedAt).TotalMilliseconds
        Write-Log "plugin reloaded (${ms}ms)"
        Write-Result -Status 'reloaded' -Message "plugin $PluginName reloaded" -BridgePort $bridge.Port -DurationMs $ms
        exit 0
    }
    finally {
        if ($narrateOff) {
            try {
                Invoke-RestMethod -Uri "$base/chat/narrate?on=1" -Method Post -Headers $headers -TimeoutSec 5 -ErrorAction Stop | Out-Null
            }
            catch { }
        }
    }
}
catch {
    $msg = $_.Exception.Message
    Write-Log "reload error: $msg"
    Write-Result -Status 'error' -Message $msg -DurationMs ([int]((Get-Date) - $startedAt).TotalMilliseconds)
    exit 1
}
