# Opens the game's Godot editor on Windows (#426, #442), for both ways to start it: `Godot Editor.cmd`, at the repo's
# root, runs it in its console, and the Start menu's "Godot (<clone folder>)", which setup.ps1 writes for this clone, runs
# it with -Shortcut, its console hidden. Linux: godot-editor.sh beside it.
#
# In the console, it sets up what's missing, in order, its progress shown:
#
#  1. setup.ps1 (the submodules, the .NET SDK, Godot, the first build, the Start menu entry: a few minutes, once), when
#     no .NET SDK that global.json accepts is found (.dotnet\ or the system's) or Godot.props' Godot isn't the one in
#     .godot-bin\ (a fresh clone, or a changed pin); else only the Start menu entry, StartMenuEntry.ps1;
#  2. dotnet build MessyArmy\MessyArmy.csproj, when the Godot project's Debug assemblies are missing;
#  3. godot.ps1 --headless --path MessyArmy --import, twice, when Godot hasn't imported the project's assets yet
#     (MessyArmy\.godot\imported\);
#
# then starts the editor through godot.ps1 (its GUI executable, on the repo's .NET) and returns, exit code 1 when a step
# failed, its error above. With -Shortcut, nothing is shown: when all three are done it starts the editor alone, and
# otherwise, or when starting it fails, it opens `Godot Editor.cmd`'s console, which does the rest where it can be
# read. It opens what's checked out: it never pulls nor switches branches.
#
# Windows PowerShell 5.1 or PowerShell 7. Every PowerShell script it runs runs in the host running it, with
# -ExecutionPolicy Bypass, so the machine's policy doesn't matter.
param([switch] $Shortcut)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
Set-Location -LiteralPath $root

# The host running this script, powershell.exe or pwsh.exe, for the scripts it runs.
$powershell = (Get-Process -Id $PID).Path

function Step([string] $name) { Write-Host "`n== $name" -ForegroundColor White }
function Fail([string] $message) { Write-Host "`n$message" -ForegroundColor Red; exit 1 }

# True when `& $dotnet --version` finds an SDK that global.json accepts.
function Test-Sdk([string] $dotnet) {
    try { & $dotnet --version *> $null; return $LASTEXITCODE -eq 0 } catch { return $false }
}

# What step 1 makes: the SDK global.json pins, in .dotnet\ or the system's, and the pinned Godot, the stamp
# InstallGodot.cs writes holding the pinned archive's hash on its first line, and its editor executable.
function Test-Setup {
    $local = Join-Path $root '.dotnet\dotnet.exe'
    $system = Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue
    if (-not (((Test-Path -LiteralPath $local -PathType Leaf) -and (Test-Sdk $local)) -or ($system -and (Test-Sdk 'dotnet')))) {
        return $false
    }

    $pin = ([xml] (Get-Content -Raw -LiteralPath (Join-Path $root 'Godot.props'))).Project.PropertyGroup
    $stamp = Join-Path $root '.godot-bin\installed'
    if (-not $pin.GodotWindowsSha512 -or -not $pin.GodotWindowsEditor) { return $false }
    if (-not (Test-Path -LiteralPath $stamp -PathType Leaf)) { return $false }
    # -ceq: the stamp and Godot.props both hold the hash in lowercase, and InstallGodot.cs compares them case and all.
    if (-not ((Get-Content -LiteralPath $stamp -TotalCount 1) -ceq $pin.GodotWindowsSha512)) { return $false }
    return Test-Path -LiteralPath (Join-Path $root ".godot-bin\$($pin.GodotWindowsEditor)") -PathType Leaf
}

# What step 2 makes.
function Test-Build { Test-Path -LiteralPath (Join-Path $root 'MessyArmy\.godot\mono\temp\bin\Debug\MessyArmy.dll') -PathType Leaf }

# What step 3 makes.
function Test-Import { Test-Path -LiteralPath (Join-Path $root 'MessyArmy\.godot\imported') -PathType Container }

# The editor, through godot.ps1, which runs its GUI executable and returns at once.
function Start-Editor {
    & $powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'godot.ps1') -e --path MessyArmy
    return $LASTEXITCODE -eq 0
}

if ($Shortcut) {
    # Started hidden, so anything that goes wrong is said in the launcher's console, which runs every step again.
    $started = $false
    try {
        if ((Test-Setup) -and (Test-Build) -and (Test-Import)) { $started = Start-Editor }
    } catch {
        $started = $false
    }
    if (-not $started) { Start-Process -FilePath (Join-Path $root 'Godot Editor.cmd') -WorkingDirectory $root }
    exit 0
}

if (-not (Test-Setup)) {
    Step 'Setup: the submodules, the .NET SDK, Godot and the first build (a few minutes, once)'
    & $powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'setup.ps1')
    if ($LASTEXITCODE -ne 0) { Fail 'Setup failed: its error is above.' }
} else {
    # Setup writes it; a clone set up before it existed gets it here, and every run keeps it in step.
    & (Join-Path $PSScriptRoot 'StartMenuEntry.ps1')
}

if (-not (Test-Build)) {
    Step 'Build: the Godot project'
    $dotnet = Join-Path $root '.dotnet\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { $dotnet = 'dotnet' }
    & $dotnet build MessyArmy\MessyArmy.csproj
    if ($LASTEXITCODE -ne 0) { Fail 'The build failed: its error is above.' }
}

if (-not (Test-Import)) {
    # Twice: the first loads the GDExtensions only once it has listed them, so FMOD's banks wait for the second, which
    # has its importer.
    Step 'Godot''s first import of the project''s assets'
    foreach ($pass in 1, 2) {
        & $powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'godot.ps1') --headless --path MessyArmy --import
        if ($LASTEXITCODE -ne 0) { Fail 'Godot''s import failed: its error is above.' }
    }
}

Step 'Godot''s editor'
if (-not (Start-Editor)) { Fail 'Starting Godot''s editor failed: its error is above.' }
exit 0
