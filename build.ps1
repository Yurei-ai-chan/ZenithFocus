# Builds the mods and puts the .tmod files in dist\.
# tModLoader writes the source folder path into every package. Building through a temporary drive letter keeps the
# user name out of it, and stops the game from rewriting our localization files when a test copy is loaded.
param([string[]]$Mods = @('ZenithFocus', 'ZenithFocusBench', 'ZenithFocusLoad'), [switch]$Test)
$ErrorActionPreference = 'Stop'
$Mods = $Mods -split ',' # 'powershell -File' passes a list as one string
$root = $PSScriptRoot
$letter = 'X', 'Y', 'W', 'V', 'U', 'T' | Where-Object { -not (Test-Path "${_}:\") } | Select-Object -First 1
if (-not $letter) { throw 'No free drive letter.' }
$drive = "${letter}:"
subst $drive $root
if ($LASTEXITCODE) { throw 'subst failed.' }
try {
    New-Item -ItemType Directory -Force "$root\dist" | Out-Null
    foreach ($mod in $Mods) {
        dotnet build "$drive\src\$mod\$mod.csproj" -c Release --nologo -v q -nodeReuse:false -p:UseSharedCompilation=false "-p:DevSaveDir=$drive\.dev-save\dist"
        if ($LASTEXITCODE) { throw "$mod failed to build." }
        $package = "$root\.dev-save\dist\Mods\$mod.tmod"
        $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($package))
        if ($text.Contains($env:USERNAME)) { throw "$mod.tmod contains the user name." }
        Copy-Item -LiteralPath $package -Destination "$root\dist\$mod.tmod" -Force
        "{0}: {1:N0} bytes" -f $mod, (Get-Item "$root\dist\$mod.tmod").Length
    }
    if ($Test) {
        foreach ($project in Get-ChildItem "$root\tests\*\*.csproj") {
            dotnet run --project $project.FullName -c Release
            if ($LASTEXITCODE) { throw "$($project.BaseName) failed." }
        }
    }
}
finally {
    subst $drive /D
}
