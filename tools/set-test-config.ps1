# Changes one value in a mod's settings file of an isolated test profile. It cannot reach the player's own settings.
#   set-test-config.ps1 -Profile full -File HighFPSSupport_Config.json -Key allowTickRateModification -Value false
param([Parameter(Mandatory)][string]$Profile, [Parameter(Mandatory)][string]$File, [Parameter(Mandatory)][string]$Key, [Parameter(Mandatory)][string]$Value)
$ErrorActionPreference = 'Stop'
foreach ($name in $Profile, $File) { if ($name -match '[\\/:]|\.\.') { throw "Only a plain name is allowed: $name" } }
$folder = "$(Split-Path $PSScriptRoot -Parent)\.dev-save\$Profile\ModConfigs"
if (-not (Test-Path -LiteralPath $folder)) { throw "Start the profile '$Profile' once before changing its settings." }
$path = "$folder\$File"
$settings = if (Test-Path -LiteralPath $path) { [IO.File]::ReadAllText($path) | ConvertFrom-Json } else { New-Object psobject }
$new = ConvertFrom-Json $Value
$old = $settings.$Key
$settings | Add-Member -NotePropertyName $Key -NotePropertyValue $new -Force
[IO.File]::WriteAllText($path, (ConvertTo-Json $settings -Depth 20), (New-Object System.Text.UTF8Encoding $false))
"${File}: $Key was '$old', now '$(([IO.File]::ReadAllText($path) | ConvertFrom-Json).$Key)'"
