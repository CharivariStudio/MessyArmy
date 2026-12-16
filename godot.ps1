# Runs Godot on this repo's .NET, the one global.json pins: Godot finds .NET through DOTNET_ROOT or
# the dotnet on PATH, never through global.json, so a system .NET of another major version would
# fail to load the game. Which .NET: $env:LOUM_DOTNET_DIR when set; else .dotnet\, where .\setup.ps1
# installs it; else, as .\setup.ps1 installs nothing when the system's dotnet already has the pinned
# SDK (#272), the system's, resolved to its real folder, if it has the pinned major version's
# runtime. Arguments go to Godot as they are:
#   .\godot.ps1 -e --path MessyArmy     the editor
#   .\godot.ps1 --path MessyArmy        the game
#   .\godot.ps1 --headless --path MessyArmy res://Scenes/Main.tscn -- --smoke
# Which Godot (#426): $env:GODOT when set; else the one .\setup.ps1 installs into .godot-bin\, Godot.props' pin; else
# godot-mono. Of the pinned Godot, the editor (-e or --editor, not --headless) runs its GUI executable, which returns at
# once and leaves no console behind (Godot Editor.cmd's double-click); every other run its console one, which this
# script waits for, its output and exit code Godot's. Linux, macOS: ./godot.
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

# The editor, by Godot's own arguments: those before a `--`, the game's coming after it.
$own = @()
foreach ($arg in $args) {
    if ($arg -eq '--') { break }
    $own += $arg
}
$editor = (($own -contains '-e') -or ($own -contains '--editor')) -and -not ($own -contains '--headless')

$gui = $false
if ($env:GODOT) {
    $godot = $env:GODOT
} else {
    $pin = ([xml] (Get-Content -Raw (Join-Path $PSScriptRoot 'Godot.props'))).Project.PropertyGroup
    $name = if ($editor) { $pin.GodotWindowsEditor } else { $pin.GodotWindowsConsole }
    $pinned = if ($name) { Join-Path (Join-Path $PSScriptRoot '.godot-bin') $name } else { $null }
    if ($pinned -and (Test-Path -LiteralPath $pinned -PathType Leaf)) {
        $godot = $pinned
        $gui = $editor
    } elseif (Get-Command godot-mono -ErrorAction SilentlyContinue) {
        $godot = 'godot-mono'
    } else {
        Write-Error "godot: no Godot in $(Join-Path $PSScriptRoot '.godot-bin'), nor godot-mono on PATH: run .\setup.ps1, which installs the Godot Godot.props pins, or set GODOT to a Godot .NET executable."
        exit 1
    }
}

$env:DOTNET_ROOT = $dotnetDir
$env:PATH = "$dotnetDir;$env:PATH"
& $godot @args
# A GUI executable isn't waited for and leaves no exit code: started is all it can say.
if ($gui) { exit 0 }
exit $LASTEXITCODE
