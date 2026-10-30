# Makes this Windows machine (the test VM) a Forgejo Actions runner for this repo, label `windows`:
# jobs run on the host as this user, started when this user logs on. Run it once, in the VM:
#
#   powershell -ExecutionPolicy Bypass -File .forgejo\runners\windows.ps1
#
# It installs Git, Node.js (for actions such as checkout) and Go (Forgejo ships no Windows runner,
# so Go builds the pinned version, checked by Go's checksum database), then asks for the
# runner's UUID and token: on Forgejo, the repo's Settings → Actions → Runners → Create new
# runner. Create it on the repo, not in your user settings: a host runner runs whatever a
# workflow says. Paste the token only here (it's the runner's password). The .NET SDK and the
# native toolchain are not installed: each job's setup.ps1 does that, as for a new teammate.
# Rerun it to update the runner; the connection is kept (delete config.yml in the runner's
# folder to enter a new one).
param([string] $Instance = 'https://forgejo.nchomelab.ovh')

$ErrorActionPreference = 'Stop'
$version = '13.2.0'
$dir = Join-Path $env:LOCALAPPDATA 'forgejo-runner'
$exe = Join-Path $dir 'forgejo-runner.exe'

function Fail([string] $message) { Write-Host "runner: $message" -ForegroundColor Red; exit 1 }

Write-Host '== Git, Node.js, Go'
foreach ($id in 'Git.Git', 'OpenJS.NodeJS.LTS', 'GoLang.Go') {
    winget install --id $id --exact --silent --accept-source-agreements --accept-package-agreements
    # 0, or "already installed" (-1978335189): both fine.
    if ($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne -1978335189) { Fail "installing $id failed (winget $LASTEXITCODE)." }
}
# Pick up what winget just put on PATH.
$env:PATH = [Environment]::GetEnvironmentVariable('PATH', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('PATH', 'User')

# Jobs run PowerShell steps from script files, and setup.ps1 is one: allow local scripts. When this
# window itself runs with -ExecutionPolicy Bypass, PowerShell applies the change but reports that
# Bypass still wins here as an error: that one is fine.
try {
    Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy RemoteSigned -Force
} catch [System.Security.SecurityException] {
    if ($_.FullyQualifiedErrorId -notlike 'ExecutionPolicyOverride*') { throw }
}
git config --global core.longpaths true

Write-Host "== forgejo-runner $version"
New-Item -ItemType Directory -Force -Path $dir | Out-Null
Set-Location -LiteralPath $dir
$env:GOBIN = $dir
$env:CGO_ENABLED = '0'
go install "code.forgejo.org/forgejo/runner/v13@v$version"
if ($LASTEXITCODE -ne 0) { Fail 'building the runner failed.' }
Move-Item -Force -LiteralPath (Join-Path $dir 'runner.exe') -Destination $exe

# The connection lives in config.yml, readable by this user only: the token is the runner's password.
$config = Join-Path $dir 'config.yml'
if (-not (Test-Path $config)) {
    $uuid = Read-Host "Runner UUID (from $Instance, the repo's Settings > Actions > Runners)"
    $secure = Read-Host -AsSecureString 'Runner token'
    $token = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    if (-not $uuid -or -not $token) { Fail 'both the UUID and the token are needed.' }
    $lines = @(
        '# Written by .forgejo/runners/windows.ps1. Every key left out keeps the runner''s default.'
        'runner:'
        '  capacity: 1'
        'cache:'
        '  enabled: true'
        'server:'
        '  connections:'
        '    forgejo:'
        "      url: $($Instance.TrimEnd('/'))/"
        "      uuid: $uuid"
        "      token: $token"
        '      labels:'
        '        - windows:host'
    )
    [IO.File]::WriteAllLines($config, [string[]] $lines, (New-Object Text.UTF8Encoding $false))
    # This user only: drop inherited access, then grant full control to the current user.
    icacls $config /inheritance:r /grant:r "$($env:USERNAME):F" | Out-Null
}

Write-Host '== Start at logon'
$task = 'Forgejo runner'
# Hidden, its output in runner.log: a console window would stop the runner when closed.
$action = New-ScheduledTaskAction -Execute 'powershell.exe' -WorkingDirectory $dir `
    -Argument "-NoProfile -WindowStyle Hidden -Command `"& '$exe' daemon --config config.yml *>> runner.log`""
$trigger = New-ScheduledTaskTrigger -AtLogOn -User "$env:USERDOMAIN\$env:USERNAME"
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 `
    -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
Register-ScheduledTask -TaskName $task -Action $action -Trigger $trigger -Settings $settings -Force | Out-Null
Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
Start-ScheduledTask -TaskName $task

Write-Host "The runner is up, hidden, and starts each time $env:USERNAME logs on. Its log: $dir\runner.log"
Write-Host 'For a VM that runs unattended, let this user log on automatically.'
