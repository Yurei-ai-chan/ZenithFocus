# Runs scenes in a test game started by dev-launch.ps1 and records each of them.
#   sim-run.ps1 -Profile full -Scenes scal,dog -Runs 3 -Seconds 60
# Every scene starts from a clean world, warms up, is recorded once per run and is cleared again. -Exit closes the game afterwards.
# Inside a scene, 'record' starts the recording at that point instead of after the warm-up.
# A scene written as @{ Seconds = 200; Steps = ... } brings its own length.
param([string]$Profile = 'run', [string[]]$Scenes = @('scal'), [int]$Runs = 1, [int]$Seconds = 60, [int]$Warm = 12, [string]$Tag = '', [int]$WaitWorldSec = 240, [switch]$LoadGlobals, [switch]$Exit)
$ErrorActionPreference = 'Stop'
$Scenes = $Scenes -split ','
. "$PSScriptRoot\scenes.ps1"
Wait-World
foreach ($scene in $Scenes) {
    if (-not $table.ContainsKey($scene)) { throw "Unknown scene: $scene" }
    $steps = $table[$scene]; $length = $Seconds
    if ($steps -is [hashtable]) { $length = $steps.Seconds; $steps = $steps.Steps }
    for ($run = 1; $run -le $Runs; $run++) {
        $label = (@($Tag, $scene, $run) | Where-Object { "$_" }) -join '-'
        $recording = $false
        foreach ($step in @('/stl clear') + $steps) {
            if ($step -eq 'record') { $step = "/stb start $label"; $recording = $true }
            foreach ($result in (Send @($step)).results) {
                $text = "$($result.error) $($result.replies -join ' / ')".Trim()
                if ($run -eq 1 -and $step -notlike 'wait:*' -or $result.error -or $text -match '\u5931\u6557\uFF1A') { "   $($result.command) -> $text" }
            }
        }
        if (-not $recording) {
            Start-Sleep -Seconds $Warm
            $null = Send @("/stb start $label")
        }
        Start-Sleep -Seconds $length
        $middle = Get-Status
        $null = Send @('/stb stop')
        do { Start-Sleep -Milliseconds 700; $status = Get-Status } while ($status.state -ne 'idle')
        Assert-Recording $status.last_recording
        $note = if (-not $middle.focused -or $middle.paused) { '  ** NOT IN FRONT OR PAUSED: record again **' } else { '' }
        "$label : speed $($middle.last_second.game_speed), update $($middle.last_second.update_ms) ms, draw $($middle.last_second.draw_ms) ms, npc $($middle.npcs), proj $($middle.projectiles)$note"
    }
    $null = Send @('/stl clear')
}
if ($Exit) { $null = Send @('exit'); 'Game closing.' }
