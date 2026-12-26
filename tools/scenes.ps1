# The scenes of the test game, and how to talk to it. Used by sim-run.ps1, ab-run.ps1 and the others, which define $Profile and $WaitWorldSec.
# load3 and load4 need the empty global classes of ZenithFocusLoad to be the same as in older recordings: start the game with
# dev-launch.ps1 -LoadGlobals, and give the script -LoadGlobals too. Everything else has to run without them.
# 'wait:180u' waits in the game, for 180 updates of the world: 3 seconds at full speed, and the same moment of the fight at every other.
# The difficulty stays with the world after a scene, even over a restart, so every scene that is compared sets its own.
$revengeance = @('/stl difficulty revengeance')
$table = @{
    idle     = @()
    load3    = $revengeance + '/stl level 3'
    load4    = $revengeance + '/stl level 4'
    scal     = $revengeance + @('/stl set fly 40', '/stl set proj 60', '/stl boss CalamityMod/SupremeCalamitas 60')
    dog      = $revengeance + @('/stl set fly 40', '/stl set proj 60', '/stl boss CalamityMod/DevourerofGodsHead 60')
    yharon   = $revengeance + @('/stl set fly 40', '/stl set proj 60', '/stl boss CalamityMod/Yharon 60')
    goozma   = @('/stl gamemode 1', '/stl set fly 40', '/stl set proj 60', '/stl boss CalamityHunt/Goozma 60')
    cruiser  = @('/stl gamemode 1', '/stl set fly 40', '/stl set proj 60', '/stl boss CalamityEntropy/CruiserHead 60')
    moonlord = @('/stl gamemode 1', '/stl set fly 40', '/stl set proj 60', '/stl boss Terraria/MoonLordCore 100')
}
# Second round: Infernum, real weapons, and the whole Empress fight recorded from before she appears until she is dead.
$infernum = '/stl difficulty infernum', '/stl set fly 40'
foreach ($class in 'ranged', 'magic') {
    $table["empress-$class"] = @{ Seconds = 185; Steps = $infernum + @('/stl time night', "/stl loadout eol-$class", '/stl events on', 'record', 'wait:180u', '/stl boss Terraria/HallowBoss 100-0 150') }
}
# Flying straight into new terrain at 8, 18 and 26 pixels per update (41, 92 and 133 mph), alone and during the same fight.
foreach ($speed in 40, 90, 130) {
    $table["dash$speed"] = @{ Seconds = 40; Steps = @('/stl difficulty infernum', '/stl time night', '/stl events on', 'record', "/stl set dash $speed") }
    # The same flight as if the world had been entered again: textures are loaded, sections are not prepared.
    $table["dash$speed-reentered"] = @{ Seconds = 40; Steps = @('/stl difficulty infernum', '/stl time night', '/stl events on', '/stl reframe', 'record', "/stl set dash $speed") }
    $table["empress-dash$speed"] = @{ Seconds = 125; Steps = @('/stl difficulty infernum', "/stl set dash $speed", '/stl time night', '/stl loadout eol-ranged', '/stl events on', 'record', 'wait:180u', '/stl boss Terraria/HallowBoss 100-20 120') }
}
# The same boss at the same health with nothing, with the simulated projectiles, and with two real sets of gear.
$gear = @{ none = @(); proj = @('/stl set proj 60'); ranged = @('/stl loadout {0}-ranged'); magic = @('/stl loadout {0}-magic') }
foreach ($kind in $gear.Keys) {
    $table["iscal60-$kind"] = $infernum + @($gear[$kind] | ForEach-Object { $_ -f 'scal' }) + '/stl boss CalamityMod/SupremeCalamitas 60'
    # Below 45 % she only goes on when she got there step by step.
    $table["iscal35-$kind"] = $infernum + @($gear[$kind] | ForEach-Object { $_ -f 'scal' }) + '/stl boss CalamityMod/SupremeCalamitas 100-35 40' + 'wait:2700u'
}
foreach ($class in 'ranged', 'magic') {
    $table["rscal-$class"] = $revengeance + @('/stl set fly 40', "/stl loadout scal-$class", '/stl boss CalamityMod/SupremeCalamitas 60')
    # From before it appears until well after it comes out of the portal for the second phase.
    $table["idog-phase2-$class"] = @{ Seconds = 60; Steps = $infernum + @("/stl loadout dog-$class", '/stl events on', 'record', 'wait:180u', '/stl boss CalamityMod/DevourerofGodsHead 60') }
    # The second phase only starts when she is really hit, and takes about nine seconds.
    $table["idog-$class"] = $infernum + @("/stl loadout dog-$class", '/stl boss CalamityMod/DevourerofGodsHead 60', 'wait:1200u')
}
$send = "$PSScriptRoot\dev-send.ps1"
# dev-send.ps1 switches to this for its replies. In the middle of the output that would garble the rest.
[Console]::OutputEncoding = New-Object System.Text.UTF8Encoding $false
# -Updates: how many the waits with an @ take at most, because only the game knows what is left of them.
function Send([string[]]$commands, [int]$Updates = 0) {
    $limit = 20
    foreach ($command in $commands) { if ($command -match '^wait:(\d+)u$') { $Updates += $Matches[1] } elseif ($command -match '^wait:(\d+)$') { $limit += $Matches[1] } }
    # The game gives up when the world stands still, or runs at less than an eighth of the full speed.
    if ($Updates) { $limit += 15 + [int]($Updates / 60 * 8) }
    (& $send -Profile $Profile -Commands $commands -TimeoutSec $limit) | ConvertFrom-Json
}
# Why a command did nothing, or nothing. Older versions of ZenithFocusBench only pass on the answer of ZenithFocusLab.
function Get-Failure($result) { if ($result.error) { $result.error } else { @($result.replies | Where-Object { $_ -like 'failed: *' })[0] } }
function Get-Status { (Send @('status')).results[0].status }

function Wait-World {
    $end = (Get-Date).AddSeconds($WaitWorldSec)
    while ($true) {
        $status = $null
        try { $status = Get-Status } catch { }
        if ($status.in_world) { break }
        if ((Get-Date) -gt $end) { throw "Not in the test world after $WaitWorldSec s." }
        Start-Sleep -Seconds 2
    }
    # Empty global classes of our own load mod once made every comparison look better than it was.
    $loaded = @(Get-Log | Where-Object { $_ -match 'load globals registered (True|False)' })[-1]
    if ($loaded -notmatch "registered $([bool]$LoadGlobals)`$") { throw "STOP: $(Get-Mismatch), or the log does not say. Nothing measured now would be right. [$loaded]" }
    Start-Sleep -Seconds 4
}
function Get-Mismatch { if ($LoadGlobals) { 'the empty globals of ZenithFocusLoad are missing (dev-launch.ps1 -LoadGlobals)' } else { 'the empty globals of ZenithFocusLoad are registered (start the game with dev-launch.ps1, without -LoadGlobals)' } }
# The same from a finished recording: there ZenithFocusBench has counted what is really registered.
function Assert-Recording([string]$Name) {
    $added = ([IO.File]::ReadAllText("$(Split-Path $PSScriptRoot -Parent)\.dev-save\$Profile\ZenithFocusBench\$Name\meta.json") | ConvertFrom-Json).added_by_our_test_mods
    if (-not $added) {
        if (-not $script:toldOnce) { '   ** This ZenithFocusBench is too old to write down what our test mods add to the game. **' }
        $script:toldOnce = $true
    }
    elseif ($added.load_globals_registered -ne [bool]$LoadGlobals) {
        $null = Send @('/stl clear')
        throw "STOP: in the recording $Name $(Get-Mismatch)."
    }
}
# All lines of the running game's log. The game keeps the file open for writing.
function Get-Log {
    $tml = $env:TModLoaderDir
    if (-not $tml -and (Test-Path "$PSScriptRoot\..\local.props")) { $tml = ([xml](Get-Content "$PSScriptRoot\..\local.props")).Project.PropertyGroup.TModLoaderDir }
    $path = "$tml\tModLoader-Logs\client.log"
    if (-not (Test-Path -LiteralPath $path)) { throw 'Set TModLoaderDir first.' }
    $file = New-Object IO.FileStream $path, 'Open', 'Read', 'ReadWrite'
    try { $text = (New-Object IO.StreamReader $file, ([Text.Encoding]::UTF8)).ReadToEnd() } finally { $file.Dispose() }
    $text -split "`r?`n"
}
