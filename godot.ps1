# Runs Godot on this repo's .NET, the one global.json pins: Godot finds .NET through DOTNET_ROOT or
# the dotnet on PATH, never through global.json, so a system .NET of another major version would
# fail to load the game. Which .NET: $env:LOUM_DOTNET_DIR when set; else .dotnet\, where .\setup.ps1
# installs it; else, as .\setup.ps1 installs nothing when the system's dotnet already has the pinned
# SDK (#272), the system's, resolved to its real folder, if it has the pinned major version's
# runtime. Arguments go to Godot as they are, e.g. .\godot.ps1 --path .   or
# .\godot.ps1 --headless --path . -- --smoke
# $env:GODOT, when set, is the Godot executable to run (godot-mono unless said). Linux, macOS: ./godot.
$ErrorActionPreference = 'Stop'

$repoDotnet = Join-Path $PSScriptRoot '.dotnet'
if ($env:LOUM_DOTNET_DIR) {
    $dotnetDir = $env:LOUM_DOTNET_DIR
    if (-not (Test-Path (Join-Path $dotnetDir 'dotnet.exe'))) {
        Write-Error "godot: no .NET in ${dotnetDir} (LOUM_DOTNET_DIR)."
        exit 1
    }
} elseif (Test-Path (Join-Path $repoDotnet 'dotnet.exe')) {
    $dotnetDir = $repoDotnet
} else {
    $version = (Get-Content -Raw (Join-Path $PSScriptRoot 'global.json') | ConvertFrom-Json).sdk.version
    if (-not $version) {
        Write-Error 'godot: no sdk version in global.json.'
        exit 1
    }
    $major = $version.Split('.')[0]
    $found = $null
    $command = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) {
        $item = Get-Item $command.Source
        $real = if ($item.LinkTarget) { $item.ResolveLinkTarget($true).FullName } else { $item.FullName }
        $dotnetDir = Split-Path $real
        $runtimes = @(& (Join-Path $dotnetDir 'dotnet.exe') --list-runtimes 2> $null)
        $versions = @($runtimes | ForEach-Object { if ($_ -match '^Microsoft\.NETCore\.App (\S+) ') { $Matches[1] } })
        $found = if ($versions | Where-Object { $_.StartsWith("$major.") }) { 'yes' } else { $versions -join ' ' }
    }
    if ($found -ne 'yes') {
        $what = if ($found) { $found } else { 'none' }
        Write-Error "godot: no .NET in ${repoDotnet}, and no system .NET with the .NET $major runtime (found: $what): run .\setup.ps1 first."
        exit 1
    }
}

$env:DOTNET_ROOT = $dotnetDir
$env:PATH = "$dotnetDir;$env:PATH"
$godot = if ($env:GODOT) { $env:GODOT } else { 'godot-mono' }
& $godot @args
exit $LASTEXITCODE
