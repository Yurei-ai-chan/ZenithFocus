# Checks in the running test game that the optimizations change nothing. Run it after all timing: a crash here costs nothing then.
#   check-run.ps1 -Profile accept
# Pictures: every frame is drawn with one optimization off and on and compared pixel by pixel (ZenithFocusLab). The
# counterexample skips too much on purpose and has to be NOTICED, otherwise SAME means nothing in that scene.
# Hits: hit-filter only compares its answers with those of the game and skips nothing. Mismatches have to be 0.
param([string]$Profile = 'run', [string[]]$Scenes = @('scal', 'iscal60-ranged', 'idog-magic', 'goozma'), [int]$Frames = 50, [int]$FightOn = 15, [int]$WaitWorldSec = 240, [switch]$Exit)
$ErrorActionPreference = 'Stop'
$Scenes = $Scenes -split ','
. "$PSScriptRoot\scenes.ps1"
function Get-Results([string]$id) {
    @(Get-Log | Where-Object { $_ -match "ZenithFocusLab\]: (pixels $id|skipped \d+ times)" } | ForEach-Object { $_ -replace '^.*?ZenithFocusLab\]: ', '' })
}
function Compare-Pictures([string]$id, [string]$arguments) {
    $before = (Get-Results $id).Count
    $result = (Send @("/stlab pixels $id $arguments")).results[0]
    if ($why = Get-Failure $result) { "   ** $($result.command) WAS NOT DONE: $why **"; return }
    $end = (Get-Date).AddSeconds(240)
    do { Start-Sleep -Milliseconds 700; $lines = Get-Results $id } while ($lines.Count -lt $before + 2 -and (Get-Date) -lt $end)
    if ($lines.Count -lt $before + 2) { "   ** NO RESULT for $id $arguments. Is the game still running? **"; return }
    $lines | Select-Object -Skip $before | ForEach-Object { "   $_" }
}
Wait-World
foreach ($scene in $Scenes) {
    if (-not $table.ContainsKey($scene) -or $table[$scene] -is [hashtable]) { throw "Unknown scene, or one with its own recording: $scene" }
    "$scene"
    foreach ($step in @('/stl clear') + $table[$scene]) {
        foreach ($result in (Send @($step)).results) { if ($result.error) { "   $($result.command) -> $($result.error)" } }
    }
    # Verifying and comparing put hooks in and take them out. That is only safe for methods no other thread calls.
    $null = Send @('/stlab threads all')
    Start-Sleep -Seconds 15
    $threads = @((Send @('/stlab threads')).results[0].replies)
    $null = Send @('/stlab threads off')
    if ($threads[0] -notlike 'threads OK*') { $threads | ForEach-Object { "   $_" }; $null = Send @('/stl clear'); throw "Nothing was checked in $scene, because it could crash the game." }
    $null = Send @('/zenithfocus verify hit-filter on')
    # Only Supreme Calamitas has the arena.
    $id = if ($scene -like '*scal*') { 'arena-cull' } else { 'idle-outline' }
    Compare-Pictures $id '5 broken'
    Compare-Pictures $id "$Frames"
    Start-Sleep -Seconds $FightOn
    (Send @('/zenithfocus status')).results[0].replies | Where-Object { $_ -match '^hit-filter|arena-cull|idle-outline' } | ForEach-Object { "   $_" }
}
$null = Send @('/zenithfocus verify hit-filter off', '/stl clear')
if ($Exit) { $null = Send @('exit'); 'Game closing.' }
