# Sends commands to a running test game through the STB_CONTROL folder and prints the reply.
param([string]$Profile = 'run', [Parameter(Mandatory)][string[]]$Commands, [int]$TimeoutSec = 20)
$ErrorActionPreference = 'Stop'
$dir = "$(Split-Path $PSScriptRoot -Parent)\.dev-save\$Profile\control"
if (-not (Test-Path $dir)) { throw "No control folder for profile '$Profile'." }
$cmd = "$dir\cmd.txt"; $reply = "$dir\reply.json"
if (Test-Path $cmd) { throw 'An earlier command is still waiting; is the game running?' }
if (Test-Path $reply) { Remove-Item -LiteralPath $reply }
$utf8 = New-Object System.Text.UTF8Encoding $false
[IO.File]::WriteAllText("$cmd.tmp", ($Commands -join "`n"), $utf8)
Move-Item -LiteralPath "$cmd.tmp" -Destination $cmd
$end = (Get-Date).AddSeconds($TimeoutSec)
while (-not (Test-Path $reply)) {
    if ((Get-Date) -gt $end) { throw "No reply within $TimeoutSec s." }
    Start-Sleep -Milliseconds 100
}
[Console]::OutputEncoding = $utf8
[IO.File]::ReadAllText($reply, $utf8)
