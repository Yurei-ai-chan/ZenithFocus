# Proves that a test left the player's own files alone. Run with -Step before, then after. Only reads.
#   -Folders: the normal tModLoader save folder, and any other folder to watch. Results go to -State.
param([Parameter(Mandatory)][ValidateSet('before', 'after')][string]$Step, [Parameter(Mandatory)][string[]]$Folders, [Parameter(Mandatory)][string]$State)
$ErrorActionPreference = 'Stop'
$Folders = $Folders -split ';'
New-Item -ItemType Directory -Force $State | Out-Null
# .NET does not follow the shell's current folder, so it needs the full path.
$State = (Resolve-Path -LiteralPath $State).ProviderPath
$lines = @(foreach ($folder in $Folders) {
    $root = (Resolve-Path -LiteralPath $folder).ProviderPath.TrimEnd('\') + '\'
    Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object { '{0}|{1}|{2}' -f $_.FullName, $_.Length, $_.LastWriteTimeUtc.Ticks }
})
$lines += 'user variable WoTGDataPath|' + [Environment]::GetEnvironmentVariable('WoTGDataPath', 'User')
$lines = @($lines | Sort-Object)
[IO.File]::WriteAllLines("$State\$Step.txt", [string[]]$lines)
if ($Step -eq 'after') {
    $change = @(Compare-Object ([IO.File]::ReadAllLines("$State\before.txt")) $lines)
    if ($change.Count -eq 0) { "UNCHANGED: $($lines.Count - 1) files" }
    else { "CHANGED: $($change.Count) lines"; $change | Select-Object -First 20 | ForEach-Object { "$($_.SideIndicator) $($_.InputObject)" } }
}
else { "Recorded $($lines.Count - 1) files." }
