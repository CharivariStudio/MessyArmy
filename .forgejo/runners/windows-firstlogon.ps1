# Windows' side of windows-vm.sh, run in a window at the VM's first logon (from the answer ISO,
# which also carries windows.ps1). It keeps the VM awake and logged on, waits for winget, then
# runs windows.ps1, which asks for the runner's UUID and token. Safe to run again by hand:
#
#   powershell -ExecutionPolicy Bypass -File C:\messy-vm\firstlogon.ps1
$ErrorActionPreference = 'Stop'
$home_ = 'C:\messy-vm'
$host.UI.RawUI.WindowTitle = 'Messy: Windows CI runner setup'

# Keep the scripts, keyboard.txt and timezone.txt on C:, so this can be rerun once the answer ISO is gone.
New-Item -ItemType Directory -Force -Path $home_ | Out-Null
if ($PSScriptRoot -ne $home_) { Copy-Item -Force -Path (Join-Path $PSScriptRoot '*') -Destination $home_ }
Start-Transcript -Append -Path (Join-Path $home_ 'firstlogon.log') | Out-Null

Write-Host '== Stay awake, log on by itself'
# A sleeping or logged-off VM takes no jobs. quickget's answer file logs on once; this makes it
# every boot. The password is quickget's default for this throwaway account.
powercfg /change standby-timeout-ac 0
powercfg /change monitor-timeout-ac 0
$winlogon = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon'
Set-ItemProperty $winlogon AutoAdminLogon '1'
Set-ItemProperty $winlogon DefaultUserName $env:USERNAME
Set-ItemProperty $winlogon DefaultPassword 'quickemu'
Remove-ItemProperty $winlogon AutoLogonCount -ErrorAction SilentlyContinue

Write-Host '== Clock'
# QEMU's hardware clock is UTC; Windows reads it as local time, which put the VM hours off (and
# every CI step's times with it). Read it as UTC, keep it synced, and show the host's time zone.
$tzInfo = 'HKLM:\SYSTEM\CurrentControlSet\Control\TimeZoneInformation'
Set-ItemProperty $tzInfo RealTimeIsUniversal 1 -Type DWord
$timezoneFile = Join-Path $home_ 'timezone.txt'
$timezone = if (Test-Path $timezoneFile) { (Get-Content -Raw $timezoneFile).Trim() } else { 'UTC' }
tzutil /s $timezone
Set-Service w32time -StartupType Automatic
Start-Service w32time
w32tm /resync /force | Out-Null
Write-Host "Clock in UTC, shown as $timezone."

Write-Host '== Defender'
# A CI-only VM: scanning every DLL a build writes slows builds and tests, for nothing here.
# The runner's work folder and our toolchain and SDK only.
Add-MpPreference -ExclusionPath "$env:USERPROFILE\.cache\act", "$env:LOCALAPPDATA\Loum"
Write-Host 'The runner and toolchain folders are not scanned.'

Write-Host '== Keyboard'
# The host's layout (keyboard.txt, written by windows-vm.sh), as the only one: Windows stays in its
# ISO's language, only the keys change. Also for the logon screen and new accounts.
$keyboardFile = Join-Path $home_ 'keyboard.txt'
$keyboard = if (Test-Path $keyboardFile) { (Get-Content -Raw $keyboardFile).Trim() } else { '' }
if ($keyboard) {
    $languages = Get-WinUserLanguageList
    $languageId = ($languages[0].InputMethodTips[0] -split ':')[0]
    $languages[0].InputMethodTips.Clear()
    $languages[0].InputMethodTips.Add("${languageId}:$keyboard")
    Set-WinUserLanguageList $languages -Force
    Copy-UserInternationalSettingsToSystem -WelcomeScreen $true -NewUser $true
    Write-Host "Keyboard layout $keyboard."
} else {
    Write-Host "Keeping Windows' layout."
}

Write-Host '== Waiting for winget'
# On a new install, winget (App Installer) registers itself some minutes after the first logon.
$deadline = (Get-Date).AddMinutes(20)
while (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
    if ((Get-Date) -gt $deadline) {
        Write-Host 'winget never showed up: update "App Installer" from the Microsoft Store, then rerun this.' -ForegroundColor Red
        exit 1
    }
    try { Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe } catch { }
    Start-Sleep -Seconds 15
}

Write-Host '== The runner'
Write-Host 'On Forgejo: Messy > Settings > Actions > Runners > Create new runner, then paste its UUID and token below.'
& (Join-Path $home_ 'windows.ps1')

Stop-Transcript | Out-Null
Write-Host "`nDone: this VM is a runner. Close this window." -ForegroundColor Green
