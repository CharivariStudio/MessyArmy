# Runs Godot on this repo's .NET, the one global.json pins and ./setup.ps1 installs into .dotnet\:
# Godot finds .NET through DOTNET_ROOT or the dotnet on PATH, never through global.json, so a
# system .NET of another major version would fail to load the game. Arguments go to Godot as they
# are, e.g. .\godot.ps1 --path .   or   .\godot.ps1 --headless --path . -- --smoke
# $env:GODOT, when set, is the Godot executable to run (godot-mono unless said). Linux, macOS: ./godot.
$ErrorActionPreference = 'Stop'

$dotnetDir = if ($env:LOUM_DOTNET_DIR) { $env:LOUM_DOTNET_DIR } else { Join-Path $PSScriptRoot '.dotnet' }

if (-not (Test-Path (Join-Path $dotnetDir 'dotnet.exe'))) {
    Write-Error "godot: no .NET in ${dotnetDir}: run .\setup.ps1 first."
    exit 1
}

$env:DOTNET_ROOT = $dotnetDir
$env:PATH = "$dotnetDir;$env:PATH"
$godot = if ($env:GODOT) { $env:GODOT } else { 'godot-mono' }
& $godot @args
exit $LASTEXITCODE
