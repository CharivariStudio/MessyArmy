# One step to make a fresh clone build on Windows: ./setup.ps1 (PowerShell 5.1 or 7)
#
#  1. fetches the submodules (Flecs, Blosc2 with zstd and lz4, the Mosaic library, and Tracy for the Profile
#     build);
#  2. installs the .NET SDK that global.json pins into .dotnet\ in this repo, unless a matching one
#     is already found (global.json's sdk.paths makes any `dotnet` from .NET 10 on use .dotnet\);
#  3. installs the Godot that Godot.props pins into .godot-bin\ (#426), where godot.ps1 finds it, and a Start menu entry
#     for this clone, "Godot (<its folder>)", which opens Godot's editor with no console (#442; neither on CI);
#  4. where it installed .dotnet\, sets Rider's .NET CLI for this clone to it, in Messy.sln.DotSettings.user (#442,
#     Messy/Tools/RiderToolset/RiderToolset.cs; not on CI);
#  5. restores the pinned .NET tools (CSharpier for C# layout, ReportGenerator for coverage);
#  6. runs `dotnet build`, which fetches the pinned clang, CMake and Ninja on first use.
#
# With the default execution policy, run it as `powershell -ExecutionPolicy Bypass -File setup.ps1`; a double-click
# on `Godot Editor.cmd` runs it so when anything is missing.
#
# LOUM_DOTNET_DIR, when set, is where the SDK goes instead of .dotnet\ (CI keeps it outside the
# work folder, so later runs find it and the runner can clean up), under a lock beside it.
# LOUM_SDK_INSTALL=always, set by CI only, installs the pinned SDK there even when a system `dotnet` finds a
# matching one, and builds with it: CI builds with the SDK global.json pins, never a runner's own (#292).
#
# Windows needs nothing else from the system: the pinned llvm-mingw brings its own C library.
# Nothing is written outside this repo, except the toolchain cache of Toolchain.props and the Start menu entry. Run it
# again at any time: each step skips what is already done. Linux, macOS: setup.sh.
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

function Step([string] $name) { Write-Host "`n== $name" -ForegroundColor White }
function Fail([string] $message) { Write-Host "`nsetup: $message" -ForegroundColor Red; exit 1 }

# True when `& $dotnet --version` finds an SDK that global.json accepts.
function Test-Sdk([string] $dotnet) {
    try { & $dotnet --version *> $null; return $LASTEXITCODE -eq 0 } catch { return $false }
}

# #418 removed Legacy\, Samples\ and the SoftwareBrewer submodule, but a pull leaves a clone's copies: git deletes
# neither a submodule's checked-out tree nor its git folder, so Messy.csproj would compile them. Removed only when HEAD
# tracks none of them, so checking out an older commit loses nothing. The submodule's git folder is this worktree's
# own (under .git\worktrees\<name>\modules in a linked worktree) or the main one's, under .git\modules; that one and the
# shared config are kept while another worktree still has the submodule's tree. This can go once every clone has run it.
function Remove-LegacyLeftovers {
    $names = 'SoftwareBrewer', 'Legacy/Core/SoftwareBrewer'
    $removed = @()
    foreach ($folder in 'Legacy', 'Samples') {
        if ((Test-Path -LiteralPath $folder -PathType Container) -and -not (git ls-files -- $folder)) {
            Remove-Item -LiteralPath $folder -Recurse -Force
            $removed += "$folder\"
        }
    }
    if (-not (git config -f .gitmodules --get submodule.SoftwareBrewer.path)) {
        $own = git rev-parse --path-format=absolute --git-dir
        $common = git rev-parse --path-format=absolute --git-common-dir
        $inUse = $null
        foreach ($line in @(git worktree list --porcelain)) {
            if ($line.StartsWith('worktree ') -and
                (Test-Path -LiteralPath (Join-Path $line.Substring(9) 'Legacy/Core/SoftwareBrewer/.git'))) {
                $inUse = $line.Substring(9)
            }
        }
        $dirs = @()
        if ($own -ne $common) { $dirs += $own }
        if ($inUse) {
            Write-Host "Kept the old SoftwareBrewer submodule's git folder and config: $inUse still has its tree."
        } else {
            $dirs += $common
            foreach ($name in $names) {
                if (git config --get-regexp "^submodule\.$name\.") {
                    git config --remove-section "submodule.$name"
                    if ($LASTEXITCODE -ne 0) { Fail "removing the submodule.$name config section failed." }
                    $removed += "the submodule.$name config section"
                }
            }
        }
        foreach ($dir in $dirs) {
            foreach ($name in $names) {
                $path = Join-Path $dir "modules/$name"
                if (Test-Path -LiteralPath $path -PathType Container) {
                    Remove-Item -LiteralPath $path -Recurse -Force
                    $removed += $path
                }
            }
            foreach ($empty in 'modules/Legacy/Core', 'modules/Legacy') {
                $path = Join-Path $dir $empty
                if ((Test-Path -LiteralPath $path -PathType Container) -and -not (Get-ChildItem -LiteralPath $path -Force)) {
                    Remove-Item -LiteralPath $path -Force
                }
            }
        }
    }
    if ($removed.Count -gt 0) { Write-Host "Removed what #418 left in this clone: $($removed -join ', ')." }
}

Step 'Submodules'
git rev-parse --git-dir *> $null
if ($LASTEXITCODE -eq 0) {
    Remove-LegacyLeftovers
    # Only the pinned commit: Flecs's full history is ~200 MB (.gitmodules also says shallow).
    git submodule update --init --depth 1 Loum/Native/extern/flecs
    if ($LASTEXITCODE -ne 0) { Fail 'fetching the Flecs submodule failed.' }
    # Tracy, pinned the same way: the Profile build's client and its viewer (decisions 369 and 370).
    git submodule update --init --depth 1 Loum/Native/extern/tracy
    if ($LASTEXITCODE -ne 0) { Fail 'fetching the Tracy submodule failed.' }
    # Blosc2 and its two codecs, pinned the same way: a save's columns (decision 385).
    git submodule update --init --depth 1 Loum/Native/extern/c-blosc2 Loum/Native/extern/zstd Loum/Native/extern/lz4
    if ($LASTEXITCODE -ne 0) { Fail 'fetching the Blosc2, zstd and lz4 submodules failed.' }
    # The Mosaic library, pinned the same way, from the homelab's Forgejo: the routes' kernel (decision 478).
    git submodule update --init --depth 1 Loum/Native/extern/mosaic
    if ($LASTEXITCODE -ne 0) { Fail 'fetching the Mosaic submodule failed.' }
} elseif (Test-Path Loum/Native/extern/flecs/distr/flecs.c) {
    Write-Host 'Not a git checkout, but Flecs is there: carrying on.'
} else {
    Fail 'not a git checkout, and Flecs (Loum/Native/extern/flecs) is missing: clone the repo with git.'
}

Step '.NET SDK'
$version = (Get-Content -Raw global.json | ConvertFrom-Json).sdk.version
if (-not $version) { Fail 'no sdk version in global.json.' }
$sdkDir = if ($env:LOUM_DOTNET_DIR) { $env:LOUM_DOTNET_DIR } else { Join-Path $PSScriptRoot '.dotnet' }
$local = Join-Path $sdkDir 'dotnet.exe'
$installAlways = $false
if ($env:LOUM_SDK_INSTALL -eq 'always') { $installAlways = $true }
elseif ($env:LOUM_SDK_INSTALL) {
    Fail "LOUM_SDK_INSTALL is '$env:LOUM_SDK_INSTALL': leave it unset, or set it to 'always'."
}

# CI's jobs share LOUM_DOTNET_DIR, two at a time: one installs, the other waits and finds it done.
$gate = $null
if ($env:LOUM_DOTNET_DIR) {
    New-Item -ItemType Directory -Force -Path (Split-Path $sdkDir) | Out-Null
    while (-not $gate) {
        try { $gate = [IO.File]::Open("$sdkDir.lock", 'OpenOrCreate', 'ReadWrite', 'None') }
        # Only another holder is worth waiting for (a sharing violation): a full disk fails here.
        catch [IO.IOException] { if ($_.Exception.GetBaseException().HResult -ne 0x80070020) { throw }; Start-Sleep -Seconds 2 }
    }
}

# The dotnet to run: the system one if it finds a matching SDK (in .dotnet\ or its own), else ours. With
# LOUM_SDK_INSTALL=always, ours only: installed if it isn't there yet.
$dotnet = $null
if (-not $installAlways -and (Get-Command dotnet -ErrorAction SilentlyContinue) -and (Test-Sdk 'dotnet')) {
    $dotnet = 'dotnet'
}
elseif ((Test-Path $local) -and (Test-Sdk $local)) { $dotnet = $local }

if ($dotnet) {
    Write-Host "Found SDK $(& $dotnet --version)."
} else {
    Write-Host "Installing SDK $version into $sdkDir."
    $installer = Join-Path ([System.IO.Path]::GetTempPath()) "loum-dotnet-install-$PID.ps1"
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing https://dot.net/v1/dotnet-install.ps1 -OutFile $installer
        & $installer -Version $version -InstallDir $sdkDir -NoPath
    } finally {
        Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue
    }
    $dotnet = $local
    # The system dotnet now finds .dotnet\ through global.json.
    if (-not $installAlways -and (Get-Command dotnet -ErrorAction SilentlyContinue) -and (Test-Sdk 'dotnet')) {
        $dotnet = 'dotnet'
    }
}
if ($gate) { $gate.Dispose() }

Step 'Godot (Godot.props)'
# Downloaded once per pin, checked against its SHA-512, never fetched from anywhere else. Not on CI (CI=true, set by
# its runner): no runner starts Godot, and a normal run downloads next to nothing. `fast` builds the tool instead.
if ($env:CI) {
    Write-Host 'On CI: skipped.'
} else {
    & $dotnet run --file Messy/Tools/InstallGodot/InstallGodot.cs
    if ($LASTEXITCODE -ne 0) { Fail 'installing Godot failed (see above).' }
    # The Start menu's entry for this clone (#442), which opens the editor with no console.
    & (Join-Path $PSScriptRoot 'Messy/Tools/GodotEditor/StartMenuEntry.ps1')
}

Step 'Rider (its .NET CLI for this clone)'
# Where setup installed .dotnet\ (#442): Rider's .NET CLI set to it, so that Rider runs Godot on the repo's .NET. Not
# on CI. A failure only warns: Rider then keeps its own setting.
if ($env:CI) {
    Write-Host 'On CI: skipped.'
} else {
    & $dotnet run --file Messy/Tools/RiderToolset/RiderToolset.cs
    if ($LASTEXITCODE -ne 0) { Write-Host 'Setting Rider''s .NET CLI failed (see above).' -ForegroundColor Yellow }
}

Step 'The pinned .NET tools (dotnet-tools.json)'
& $dotnet tool restore
if ($LASTEXITCODE -ne 0) { Fail 'restoring the .NET tools failed (see above).' }

Step 'Build (fetches the native toolchain on the first run)'
& $dotnet build Messy.slnx
if ($LASTEXITCODE -ne 0) { Fail 'the build failed (see above).' }

Step 'Done'
if ($installAlways) {
    Write-Host "Built with $dotnet (LOUM_SDK_INSTALL=always)."
} elseif ($dotnet -ne 'dotnet') {
    Write-Host "No system dotnet finds this repo's SDK, so run it as .dotnet\dotnet.exe, or put it on your PATH:"
    Write-Host "    `$env:PATH = `"$PSScriptRoot\.dotnet;`$env:PATH`""
} else {
    Write-Host 'Build with `dotnet build Messy.slnx`, test with `dotnet test Messy.slnx`.'
}
Write-Host 'Open Godot''s editor from the Start menu entry above, with a double-click on `Godot Editor.cmd`, or with `.\godot.ps1 -e --path .`.'
