# Starts tModLoader with an isolated save folder. Enables the mods built here plus the Workshop mods named in -Workshop, nothing else.
# Never touches the player's own saves, mod list or settings.
#   -ModList       enable everything named in this enabled.json, except the names in -Exclude
#   -SettingsFrom  copy config.json and ModConfigs of a normal save folder into the isolated one, the first time only (sound off)
#   -Detail        switch the detailed sampling of ZenithFocusBench on for this start, otherwise it is switched off
#   -LabHooks      let /stlab hooks time every hook. The game is a little slower then, so not for frame rates
#   -LoadGlobals   register the 32 empty global classes of ZenithFocusLoad, for the scenes load3 and load4
param([string]$Profile = 'run', [string[]]$Mods = @('ZenithFocusBench'), [string[]]$Workshop = @(), [string]$LocalMods = '', [string]$ModList = '', [string[]]$Exclude = @(), [string]$SettingsFrom = '', [switch]$Detail, [switch]$LoadGlobals, [switch]$LabHooks, [hashtable]$Env = @{}, [int]$Width = 1920, [int]$Height = 1200, [switch]$Vsync)
$ErrorActionPreference = 'Stop'
$Mods = $Mods -split ',' # 'powershell -File' passes a list as one string
$Workshop = @($Workshop -split ',' | Where-Object { $_ })
$Exclude = @($Exclude -split ',' | Where-Object { $_ })
# Two steps: Windows PowerShell hands a JSON list on as one single object.
if ($ModList) { $listed = [IO.File]::ReadAllText($ModList) | ConvertFrom-Json; $Workshop += @($listed | Where-Object { $_ -notin $Mods }) }
$Workshop = @($Workshop | Where-Object { $_ -notin $Exclude } | Select-Object -Unique)
$root = Split-Path $PSScriptRoot -Parent
$tml = $env:TModLoaderDir
if (-not $tml -and (Test-Path "$root\local.props")) { $tml = ([xml](Get-Content "$root\local.props")).Project.PropertyGroup.TModLoaderDir }
if (-not (Test-Path "$tml\tModLoader.dll")) { throw 'Set TModLoaderDir first.' }
$save = "$root\.dev-save\$Profile"
New-Item -ItemType Directory -Force "$save\Mods", "$save\control" | Out-Null
$names = @()
foreach ($m in $Mods) {
    $src = Get-ChildItem "$root\mods\$m.tmod", "$root\.dev-save\*\Mods\$m.tmod" -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notlike "$save\*" } | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $src) { throw "$m.tmod not built yet." }
    Copy-Item $src.FullName "$save\Mods\$m.tmod" -Force
    $names += $m
}
# Workshop mods are found by the game itself; naming them is enough. A mod that only exists as a file comes from -LocalMods.
foreach ($m in $Workshop) {
    if ($LocalMods -and (Test-Path "$LocalMods\$m.tmod")) { if (-not (Test-Path "$save\Mods\$m.tmod")) { Copy-Item "$LocalMods\$m.tmod" "$save\Mods\$m.tmod" } }
    $names += $m
}
# A ready-made test character and world, when the package brings them along.
foreach ($kind in 'Players', 'Worlds') {
    foreach ($file in Get-ChildItem "$root\testworld\$kind\STBench*" -File -ErrorAction SilentlyContinue) {
        New-Item -ItemType Directory -Force "$save\$kind" | Out-Null
        if (-not (Test-Path "$save\$kind\$($file.Name)")) { Copy-Item $file.FullName "$save\$kind" }
    }
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo("$tml\tModLoader.dll").ProductVersion -replace '^[^+]*\+([0-9.]+).*$', '$1'
$utf8 = New-Object System.Text.UTF8Encoding $false
[IO.File]::WriteAllText("$save\Mods\enabled.json", (ConvertTo-Json @($names)), $utf8)
if ($SettingsFrom -and -not (Test-Path "$save\config.json")) {
    $text = [IO.File]::ReadAllText("$SettingsFrom\config.json") -replace '("Volume(?:Sound|Ambient|Music)"\s*:\s*)[0-9.eE+-]+', '${1}0.0'
    [IO.File]::WriteAllText("$save\config.json", $text, $utf8)
    New-Item -ItemType Directory -Force "$save\ModConfigs" | Out-Null
    Get-ChildItem -LiteralPath "$SettingsFrom\ModConfigs" -File -ErrorAction SilentlyContinue | Copy-Item -Destination "$save\ModConfigs"
}
New-Item -ItemType Directory -Force "$save\ModConfigs" | Out-Null
[IO.File]::WriteAllText("$save\ModConfigs\ZenithFocusBench_BenchConfig.json", $(if ($Detail) { '{ "DetailedSampling": true }' } else { '{ "DetailedSampling": false }' }), $utf8)
if (-not (Test-Path "$save\config.json")) {
    # The version fields keep the game from resetting these settings and from waiting on its first-start message.
    $cfg = [ordered]@{ LastLaunchedVersion = 279; LastLaunchedTModLoaderVersion = $version; Fullscreen = $false; WindowMaximized = $false; WindowBorderless = $false; DisplayWidth = $Width; DisplayHeight = $Height; FrameSkipMode = 0; VolumeSound = 0.0; VolumeAmbient = 0.0; VolumeMusic = 0.0; Language = 'zh-Hans'; GraphicsQuality = 1; ThrottleWhenInactive = $false; SeenFirstLaunchModderWelcomeMessage = $true; BetaUpgradeWelcomed144 = $true }
    [IO.File]::WriteAllText("$save\config.json", (ConvertTo-Json $cfg), $utf8)
} elseif ($PSBoundParameters.ContainsKey('Width') -or $PSBoundParameters.ContainsKey('Height')) {
    # An existing profile keeps its size unless one is asked for.
    $text = [IO.File]::ReadAllText("$save\config.json") -replace '("DisplayWidth"\s*:\s*)\d+', "`${1}$Width" -replace '("DisplayHeight"\s*:\s*)\d+', "`${1}$Height"
    [IO.File]::WriteAllText("$save\config.json", $text, $utf8)
}
$env:DOTNET_ROLL_FORWARD = 'Disable'
$env:STB_CONTROL = "$save\control"
# Nobody has these when playing: even while they do nothing they add eight calls to every hit check.
$env:STL_GLOBALS = if ($LoadGlobals) { '1' } else { '0' }
$env:STLAB_HOOKS = if ($LabHooks) { '1' } else { '0' }
foreach ($k in $Env.Keys) { Set-Item "env:$k" $Env[$k] }
$dotnet = "$tml\dotnet\dotnet.exe"; if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }
# No stream redirection here: the game would inherit the caller's pipes and block the caller until it exits.
$p = Start-Process $dotnet -ArgumentList 'tModLoader.dll', '-tmlsavedirectory', "`"$save`"" -WorkingDirectory $tml -PassThru
"pid=$($p.Id)"
