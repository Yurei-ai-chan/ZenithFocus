# Compares ZenithFocus features off and on inside the same fights of one started game.
#   ab-run.ps1 -Profile full -Tag A1 -Scenes scal,idog-magic -Order off,on
#   ab-run.ps1 -Profile full -Tag B1 -Scenes scal,idog-magic -Order on,off      (after a restart)
# A fight gets lighter and heavier, so only the n-th recording of one start may be compared with the n-th of another.
# Do an even number of starts and swap the order every time: then every part of the fight is recorded off and on.
# Supreme Calamitas needs 20 seconds until all parts of her body are there, hence -Warm.
# Everything is counted in updates of the world, from right after the last command of the scene: a part begins and ends at the
# same place of the fight on a fast computer and on a slow one. -Seconds and -Warm mean seconds at full speed, 60 updates each.
# Between two parts there are -GapUpdates, for writing the files and for switching. When that was not enough, a part is left out.
# "off" takes the hooks of ALL features out, also of those the settings of the profile turn on, and "on" means exactly the list in
# -Features, with hit-opt-in when hit-filter is in it. After every switch ZenithFocus is asked, and this stops when anything else is active. In the end everything is
# switched back. For a start without hooks at all, turn the features off in the settings and use -Order none.
# Taking a hook out while another thread calls the same method can crash the game. ZenithFocusLab counts who calls what, and
# if that ever was another thread, this stops before it switches anything. Counting costs time, so the counters are taken
# out before the first recording. Then nobody counts any more, also not while the features are switched.
# hidden-player and hidden-player-hunt change a little of what the player sees, so they are only switched when -Features names them.
# The game has to run without the empty global classes of ZenithFocusLoad, see scenes.ps1. This stops when it does not.
param([string]$Profile = 'run', [string]$Tag = 'A1', [string[]]$Scenes = @('scal'), [string[]]$Order = @('off', 'on'), [int]$Parts = 6, [int]$Seconds = 7, [int]$Warm = 20,
    [int]$PartUpdates = 60 * $Seconds, [int]$WarmUpdates = 60 * $Warm, [int]$GapUpdates = 300,
    [string[]]$Features = @('hit-filter', 'section-spread', 'idle-outline', 'arena-cull', 'shadow-scan', 'music-scan', 'lumenyl-scan'), [int]$WaitWorldSec = 240, [switch]$LoadGlobals, [switch]$Exit)
$ErrorActionPreference = 'Stop'
$Scenes = $Scenes -split ','; $Order = $Order -split ','; $Features = $Features -split ','
. "$PSScriptRoot\scenes.ps1"
$switches = @($Order | Where-Object { $_ -ne 'none' }).Count -gt 0
# What ZenithFocus says about each feature. The first line about one is "hit-filter: Active", or the same in Chinese.
function Get-Features($result) {
    $found = [ordered]@{}
    foreach ($reply in $result.replies) { if ($reply -cmatch '^([a-z][a-z-]+)(?:: |\uFF1A)(.+)$' -and -not $found.Contains($Matches[1])) { $found[$Matches[1]] = $Matches[2] } }
    $found
}
function Get-Active($all) { @($all.Keys | Where-Object { $all[$_] -in 'Active', "$([char]0x555F)$([char]0x7528)" }) }
# Leaves exactly these on. Returns what is on then.
function Switch-Features([string[]]$Wanted, [string]$What) {
    $Wanted = @($Wanted | Where-Object { $_ }) # an empty list arrives as nothing at all
    $active = Get-Active $script:state
    $commands = @($active | Where-Object { $_ -notin $Wanted } | ForEach-Object { "/zenithfocus off $_" }) + @($Wanted | Where-Object { $_ -notin $active } | ForEach-Object { "/zenithfocus on $_" })
    # Switching compiles a method again, which must not be recorded.
    $results = (Send ($commands + 'wait:60u' + '/zenithfocus status')).results
    $script:state = Get-Features $results[-1]
    $active = Get-Active $script:state
    $wrong = @($active | Where-Object { $_ -notin $Wanted } | ForEach-Object { "$_ is active" }) + @($Wanted | Where-Object { $_ -notin $active } | ForEach-Object { "$_ is not active ($($script:state[$_]))" })
    if ($wrong) { $null = Send @('/stl clear'); throw "STOP, ${What}: $($wrong -join ', '). -Features has to name what can run here." }
    $active
}
function Get-Threads([string]$Change) {
    $result = (Send @("/stlab threads $Change".Trim())).results[0]
    if ($result.error) { "no answer: $($result.error)" } else { $result.replies }
}
Wait-World
$script:state = Get-Features (Send @('/zenithfocus status')).results[0]
$before = Get-Active $script:state
"Active in the settings of this profile: $(if ($before) { $before -join ', ' } else { 'nothing' })"
# hit-opt-in belongs to hit-filter and runs in a normal game. Until 26 December 2026 it was off in "on" too, so older numbers are without it.
if ('hit-filter' -in $Features -and 'hit-opt-in' -in $before -and 'hit-opt-in' -notin $Features) { $Features += 'hit-opt-in' }
if (-not $switches -and $before) { throw 'STOP: -Order none is for a start without any feature.' }
foreach ($scene in $Scenes) {
    if (-not $table.ContainsKey($scene) -or $table[$scene] -is [hashtable]) { throw "Unknown scene, or one with its own recording: $scene" }
    # In one go, so that the time between two steps is always the same too.
    $results = (Send @(@('/stl clear') + $table[$scene] | ForEach-Object { $_; 'wait:20u' }; 'mark')).results
    $results | Where-Object { $_.command -notlike 'wait:*' -or $_.error } | ForEach-Object { "   $($_.command) -> $("$($_.error) $($_.replies -join ' / ')".Trim())" }
    if ($results[-1].error) { throw "The updates of the world cannot be counted in $scene. Is the game paused, or ZenithFocusBench older than this script?" }
    # What was called is counted from here on, so that it is about this scene. "on" moves nothing in the first scene.
    $null = Get-Threads on
    $warmed = (Send @("wait:@${WarmUpdates}u") $WarmUpdates).results[0]
    if ($warmed.error) { throw "No warm-up in ${scene}: $($warmed.error)." }
    $threads = @(Get-Threads)
    $threads | ForEach-Object { "   $_" }
    if ($threads[0] -like 'threads OK*') { $counting = @(Get-Threads off)[0] -notlike 'threads OFF*' }
    elseif ($switches) {
        $null = Send @('/stl clear')
        if ($threads[0] -like 'threads STOP*') { throw "Nothing was switched in $scene. $($threads[0]). Switching could crash the game, so compare two starts with -Order none instead." }
        throw "Nothing was switched in $scene. ZenithFocusLab has to be loaded and counting, because only it can tell which threads call the hooked methods. $($threads[0])"
    }
    else { $counting = $threads[0] -match '^threads (STOP|UNKNOWN)' }
    if ($counting) { '   ** The counters of ZenithFocusLab are still in place and cost time. Turn that mod off and record again. **' }
    for ($part = 1; $part -le $Parts; $part++) {
        $mode = $Order[($part - 1) % $Order.Count]
        $begin = $WarmUpdates + $GapUpdates + ($part - 1) * ($PartUpdates + $GapUpdates)
        $active = if ($mode -ne 'none') { Switch-Features $(if ($mode -eq 'on') { $Features } else { @() }) "$scene part $part $mode" }
        $commands = "wait:@${begin}u", "/stb start H$Tag-$scene-$mode$part ${PartUpdates}u"
        $commands += "wait:@$($begin + [int]($PartUpdates / 2))u", 'status', "wait:@$($begin + $PartUpdates + 30)u"
        $results = (Send $commands ($PartUpdates + $GapUpdates + 30)).results
        $failed = @($results | Where-Object { $_.error })[0]
        if ($failed) { "$Tag $scene $part $mode : ** NOT RECORDED: $($failed.command) -> $($failed.error). Too late means that -GapUpdates has to be larger **"; continue }
        $middle = @($results | Where-Object { $_.status })[0].status
        do { Start-Sleep -Milliseconds 200; $status = Get-Status } while ($status.state -ne 'idle')
        Assert-Recording $status.last_recording
        $note = if (-not $middle.focused -or $middle.paused) { '  ** NOT IN FRONT OR PAUSED: record again **' } else { '' }
        "$Tag $scene $part $mode : speed $($middle.last_second.game_speed), update $($middle.last_second.update_ms) ms, draw $($middle.last_second.draw_ms) ms, npc $($middle.npcs), proj $($middle.projectiles), active: $(if ($active) { $active -join ' ' } else { 'nothing' })$note"
    }
    (Send @('/zenithfocus status')).results[0].replies -join ' / '
    $null = Send @('/stl clear')
}
if ($switches) { $null = Switch-Features $before 'back to the settings' }
if ($Exit) { $null = Send @('exit'); 'Game closing.' }
