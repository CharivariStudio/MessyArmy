# Writes the Start menu's entry for this clone (#442), the counterpart of the app menu entry app-menu-entry.sh beside
# it writes on Linux: a shortcut that opens Godot's editor with no console, through GodotEditor.ps1 -Shortcut beside
# this script, which opens `Godot Editor.cmd`'s console instead when something is missing. setup.ps1 runs it once
# Godot is installed, and GodotEditor.ps1 each time it opens the editor from that console, so a clone set up before the
# entry existed gets it on its next double-click.
#
#  - Its console is conhost's, named in the shortcut, so that Windows Terminal, where it's the default terminal, doesn't
#    take it over: Windows Terminal ignores -WindowStyle Hidden (microsoft/terminal#12464). It starts minimized and
#    PowerShell hides it as it starts, so all that shows is its taskbar button, for that moment. Neither VBScript, which
#    Windows is removing, nor a launcher .exe of ours, which antivirus and SmartScreen would flag.
#  - Godot's icon, from the pinned executable in .godot-bin\, so it follows the pin.
#  - Written on every run, so it follows the pin and the launcher. One per clone, found by its working folder, named by
#    the clone's folder, "Godot (Messy)" (the Start menu shows a shortcut by its file's name, which can't hold the ':' of
#    Linux's "Messy: Godot editor"), with a short hash of its path too when another clone's folder has the same name.
#    Its description names the clone's path. A clone moved elsewhere gets a new one; the old one stays until it's
#    deleted by hand.
#
# Never on CI, which has no Start menu. A failure only warns: `Godot Editor.cmd` still opens the editor.
$ErrorActionPreference = 'Stop'

if ($env:CI) { return }
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
try {
    $programs = [Environment]::GetFolderPath('Programs')
    if (-not $programs) { throw 'this user has no Start menu folder' }
    $shell = New-Object -ComObject WScript.Shell

    $name = $null
    $taken = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $programs -Filter 'Godot (*).lnk' -File)) {
        if ($shell.CreateShortcut($file.FullName).WorkingDirectory -eq $root) {
            $name = $file.BaseName
            break
        }
        $taken[$file.BaseName] = $true
    }
    if (-not $name) {
        $leaf = Split-Path -Leaf $root
        $sha = [Security.Cryptography.SHA256]::Create()
        $bytes = $sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($root.ToLowerInvariant()))
        $sha.Dispose()
        $hash = -join ($bytes[0..3] | ForEach-Object { $_.ToString('x2') })
        foreach ($candidate in "Godot ($leaf)", "Godot ($leaf $hash)") {
            if (-not $taken.ContainsKey($candidate)) {
                $name = $candidate
                break
            }
        }
        if (-not $name) { throw "both `"Godot ($leaf)`" and `"Godot ($leaf $hash)`" are other shortcuts" }
    }

    $pin = ([xml] (Get-Content -Raw -LiteralPath (Join-Path $root 'Godot.props'))).Project.PropertyGroup
    $godot = Join-Path $root ".godot-bin\$($pin.GodotWindowsEditor -replace '/', '\')"
    $system = [Environment]::GetFolderPath('System')
    $path = Join-Path $programs "$name.lnk"
    $shortcut = $shell.CreateShortcut($path)
    $shortcut.TargetPath = Join-Path $system 'conhost.exe'
    $shortcut.Arguments = "`"$(Join-Path $system 'WindowsPowerShell\v1.0\powershell.exe')`" -NoProfile " +
        "-ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $PSScriptRoot 'GodotEditor.ps1')`" -Shortcut"
    $shortcut.WorkingDirectory = $root
    $shortcut.WindowStyle = 7   # minimized
    $shortcut.IconLocation = "$godot,0"
    $shortcut.Description = "Opens Godot's editor on $root, setting up what's missing first"
    $shortcut.Save()
    Write-Host "The Start menu has `"$name`" for this clone ($path)."
} catch {
    Write-Host "Couldn't write the Start menu's entry ($($_.Exception.Message)): open Godot's editor with Godot Editor.cmd." -ForegroundColor Yellow
}
