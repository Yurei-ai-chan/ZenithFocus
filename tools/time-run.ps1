# Where the time goes in a running fight, measured with timers and not by sampling. The game gets a little slower meanwhile.
#   time-run.ps1 -Profile accept -Scenes idog-magic,scal -Exit
param([string]$Profile = 'run', [string[]]$Scenes = @('idog-magic', 'scal'), [int]$Seconds = 4, [int]$Warm = 25, [int]$WaitWorldSec = 240, [switch]$Exit)
$ErrorActionPreference = 'Stop'
$Scenes = $Scenes -split ','
. "$PSScriptRoot\scenes.ps1"
$groups = @(
    'NPCLoader::ResetEffects NPCLoader::PreAI NPCLoader::AI NPCLoader::PostAI NPCLoader::FindFrame NPCLoader::UpdateLifeRegen NPCLoader::BossHeadSlot NPCLoader::CanHitPlayer'
    'NPCLoader::PreDraw NPCLoader::PostDraw NPCLoader::DrawEffects ProjectileLoader::PreAI ProjectileLoader::AI ProjectileLoader::PostAI ProjectileLoader::CanDamage ProjectileLoader::PreDraw'
    'Terraria.Main::RenderTiles Terraria.Main::RenderTiles2 Terraria.Main::RenderWater Terraria.Main::RenderBlack LightingEngine::ProcessArea SceneMetrics::ScanAndExportToMain TileLightScanner::ExportTo'
    'ShadowIllusionDrawSystem::PrepareShadowTargets PlayerPostProcessingShaderSystem::UpdateTargets BaseMusicSceneEffect::SetSceneEffect WelkingShieldGProj::PreAI AnnoyingConfigMessageSystem::DrawAnimationWrapper CalamityPolarityNPC::PostDraw LegacyPlayerRenderer::DrawPlayerFull'
    'SpriteBatch::End SpriteBatch::FlushBatch EffectPass::Apply Terraria.Main::DrawDust Terraria.Player::UpdateBiomes PlayerLoader::PostUpdate PlayerLoader::PostUpdateMiscEffects'
)
# Mods of the pack may use the same names, so the loaders are written out.
$groups = $groups | ForEach-Object { $_ -replace '(?<![\w.])(NPCLoader|ProjectileLoader|PlayerLoader)::', 'Terraria.ModLoader.$1::' }
function Measure-Command([string]$command, [string]$prefix, [int]$wait) {
    $before = @(Get-Log).Count
    $result = (Send @($command)).results[0]
    if ($why = Get-Failure $result) { "   ** $command WAS NOT DONE: $why **"; return }
    $end = (Get-Date).AddSeconds($wait + 25); $last = -1
    # The result is written in one go; two equal looks in a row mean it is complete.
    do {
        Start-Sleep -Milliseconds 900
        $lines = @(Get-Log | Select-Object -Skip $before | Where-Object { $_ -match "\]: ${prefix}: " })
        $done = $lines.Count -gt 0 -and $lines.Count -eq $last; $last = $lines.Count
    } while (-not $done -and (Get-Date) -lt $end)
    if (-not $lines.Count) { "   ** NO RESULT for $command **" }
    $lines | ForEach-Object { '   ' + ($_ -replace '^.*?\]: ', '') } | Where-Object { $_ -notmatch 'times and bytes include|own is the AI' }
}
Wait-World
foreach ($scene in $Scenes) {
    if (-not $table.ContainsKey($scene) -or $table[$scene] -is [hashtable]) { throw "Unknown scene, or one with its own recording: $scene" }
    "$scene"
    foreach ($step in @('/stl clear') + $table[$scene]) {
        foreach ($result in (Send @($step)).results) { if ($result.error) { "   $($result.command) -> $($result.error)" } }
    }
    Start-Sleep -Seconds $Warm
    $s = Get-Status; "   npc $($s.npcs), proj $($s.projectiles), update $($s.last_second.update_ms) ms, draw $($s.last_second.draw_ms) ms"
    Measure-Command '/stlab types 10' 'types' 10
    foreach ($group in $groups) { Measure-Command "/stlab time $group $Seconds" 'time' $Seconds }
    (Send @('/zenithfocus status')).results[0].replies -join ' / '
    $null = Send @('/stl clear')
}
if ($Exit) { $null = Send @('exit'); 'Game closing.' }
