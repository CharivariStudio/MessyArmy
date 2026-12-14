#!/usr/bin/env bash
# The Windows CI runner as a VM on this Linux machine (quickemu), from nothing to a runner taking
# jobs. Linux only; Arch gets its packages offered, NixOS and other distros are told what's missing.
#
#   windows-vm.sh                  create the VM (or finish creating it), then boot it: Windows
#                                  installs unattended, and at its first logon a window asks for
#                                  the runner's UUID and token (repo Settings → Actions → Runners)
#   windows-vm.sh start            boot it headless (the runner starts at logon)
#   windows-vm.sh view             open a window on the running VM
#   windows-vm.sh stop             shut Windows down cleanly
#   windows-vm.sh reinstall        erase Windows and install it again (an install cut short)
#   windows-vm.sh replace          set this VM aside and create a new one, with the scripts as they
#                                  are now (it asks for a new runner's UUID and token at its logon)
#   windows-vm.sh back             drop the new VM and bring back the one set aside
#   windows-vm.sh drop-old         delete the VM set aside, once the new runner works
#   windows-vm.sh snapshot NAME    save the disk as NAME (VM stopped)
#   windows-vm.sh restore NAME     go back to NAME (VM stopped)
#
# Every step of `create` skips what's done, so rerun it after fixing whatever stopped it.
# LOUM_VM_DIR moves the VM (default ~/VMs); WINDOWS_LANGUAGE picks the ISO's language for
# quickget (default English).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
vms="${LOUM_VM_DIR:-$HOME/VMs}"
name=windows-11
conf="$vms/$name.conf"
vm="$vms/$name"

step() { printf '\n\033[1m== %s\033[0m\n' "$1"; }
fail() { printf '\n\033[31mwindows-vm: %s\033[0m\n' "$1" >&2; exit 1; }
running() { [[ -f "$vm/$name.pid" ]] && kill -0 "$(cat "$vm/$name.pid")" 2> /dev/null; }

is_arch() { [[ -r /etc/os-release ]] && grep -qE '^(ID|ID_LIKE)=.*arch' /etc/os-release; }
is_nixos() { [[ -e /etc/NIXOS ]]; }

# quickemu's command line needs QEMU's SPICE, USB redirection, smartcard, virtio-vga and PipeWire
# modules; Arch splits them out of qemu-system-x86 (qemu-desktop brings them all), NixOS builds
# them into QEMU itself. NixOS installs nothing from here: it's told what to add to its config.
check_host() {
    [[ -e /dev/kvm ]] || fail "no /dev/kvm: turn on virtualization (VT-x / AMD-V) in the firmware."
    # What's missing, as Arch packages: the official repos' ones for pacman, quickemu (AUR) apart.
    local missing=() packages=() aur=() tool package module
    for tool in quickemu:quickemu quickget:quickemu mkisofs:cdrtools swtpm:swtpm socat:socat spicy:spice-gtk curl:curl; do
        command -v "${tool%%:*}" > /dev/null && continue
        missing+=("${tool%%:*}")
        package="${tool#*:}"
        if [[ $package == quickemu ]]; then aur=(quickemu); else packages+=("$package"); fi
    done
    is_nixos || for module in ui-spice-core chardev-spice hw-usb-redirect hw-usb-smartcard hw-display-virtio-vga audio-pipewire; do
        [[ -e "/usr/lib/qemu/$module.so" ]] && continue
        missing+=("qemu:$module")
        [[ " ${packages[*]} " == *" qemu-desktop "* ]] || packages+=(qemu-desktop)
    done
    (( ${#missing[@]} == 0 )) && return
    echo "Missing: ${missing[*]}"
    # nixpkgs names these packages as Arch does, quickemu included.
    is_nixos && fail "add $(printf '%s ' "${packages[@]}" "${aur[@]}")to environment.systemPackages, run nixos-rebuild switch, then rerun."
    is_arch || fail "install them (quickemu, QEMU with its SPICE and USB-redirection modules, mkisofs, swtpm, socat, spicy)."

    if (( ${#packages[@]} > 0 )); then
        read -rp "Install with: sudo pacman -S --needed ${packages[*]} ? [Y/n] " answer
        [[ "${answer:-y}" =~ ^[Yy] ]] || fail "they're needed."
        sudo pacman -S --needed "${packages[@]}"
    fi
    if (( ${#aur[@]} > 0 )); then
        local helper
        helper="$(command -v yay || command -v paru || true)"
        [[ -n "$helper" ]] || fail "quickemu comes from the AUR: install it with your AUR helper, then rerun."
        "$helper" -S --needed quickemu
    fi
}

# Microsoft often refuses quickget's scripted download; a browser always works.
fetch_windows_iso() {
    [[ -f "$vm/$name.iso" ]] && return
    local downloads iso=""
    downloads="$(xdg-user-dir DOWNLOAD 2> /dev/null || echo "$HOME/Downloads")"
    find_iso() { find "$downloads" -maxdepth 1 -iname 'win*11*.iso' -mtime -30 -printf '%T@ %p\n' 2> /dev/null \
        | sort -nr | head -n 1 | cut -d' ' -f2-; }
    iso="$(find_iso)"
    if [[ -z "$iso" ]]; then
        echo "Microsoft refused the scripted download. In the page that opens, under \"Download Windows 11"
        echo "Disk Image (ISO) for x64 devices\", pick Windows 11, a language, then 64-bit Download."
        echo "Waiting for the Windows 11 ISO to finish in $downloads (Ctrl+C to stop; rerun later picks it up)."
        xdg-open https://www.microsoft.com/software-download/windows11 > /dev/null 2>&1 || true
        # Done when the file is there, the browser's partial file is gone and the size holds still.
        local size=-1
        while :; do
            sleep 5
            iso="$(find_iso)"
            [[ -n "$iso" && ! -e "$iso.part" ]] || continue
            local now
            now=$(stat -c %s "$iso")
            (( now == size )) && break
            size=$now
        done
    fi
    echo "Using $iso."
    mv "$iso" "$vm/$name.iso"
}

fetch_virtio() {
    [[ -f "$vm/virtio-win.iso" ]] && return
    echo "Downloading the VirtIO drivers."
    curl -fL --retry 3 -o "$vm/virtio-win.iso.partial" \
        https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/stable-virtio/virtio-win.iso
    mv "$vm/virtio-win.iso.partial" "$vm/virtio-win.iso"
}

# Room for the build: the first one compiles Flecs and fetches ~1 GB of tools.
size_vm() {
    local cores ram
    cores=$(( $(nproc) / 2 )); (( cores > 8 )) && cores=8; (( cores < 2 )) && cores=2
    ram=$(( $(awk '/MemTotal/ {print int($2 / 1048576)}' /proc/meminfo) / 2 )); (( ram > 12 )) && ram=12; (( ram < 4 )) && ram=4
    sed -i '/^cpu_cores=/d; /^ram=/d; /^disk_size=/d' "$conf"
    printf 'cpu_cores="%s"\nram="%sG"\ndisk_size="100G"\n' "$cores" "$ram" >> "$conf"
    # A disk Windows was never installed on is still tiny: drop it so quickemu makes it 100G.
    if [[ -f "$vm/disk.qcow2" ]] && (( $(stat -c %s "$vm/disk.qcow2") < 50 * 1024 * 1024 )); then
        rm -f "$vm/disk.qcow2"
    fi
    echo "$cores cores, ${ram} GB of RAM, a 100 GB disk."
}

# The Windows keyboard layout matching this machine's (localectl), so the VM types what the keys
# say; WINDOWS_KEYBOARD (fr, us, de...) overrides it. Empty: Windows keeps its ISO's layout.
keyboard_id() {
    local layout="${WINDOWS_KEYBOARD:-$(localectl status 2> /dev/null | sed -n 's/.*X11 Layout: *\([a-z]*\).*/\1/p')}"
    case "$layout" in
        fr) echo 0000040C ;;   be) echo 0000080C ;;   ch) echo 0000100C ;;   ca) echo 00001009 ;;
        us) echo 00000409 ;;   gb) echo 00000809 ;;   de) echo 00000407 ;;   es) echo 0000040A ;;
        it) echo 00000410 ;;   dk) echo 00000406 ;;   se) echo 0000041D ;;   no) echo 00000414 ;;
        *) echo "" ;;
    esac
}

# The Windows time zone matching this machine's (timedatectl). quickemu gives the VM this machine's
# local time, which Windows reads in its own zone, so the two must match or the VM's clock (and
# CI's times) is off. WINDOWS_TIMEZONE (a Windows id, like "Romance Standard Time") sets it for a
# zone the table doesn't know; there, `create` stops and asks for it.
timezone_id() {
    if [[ -n "${WINDOWS_TIMEZONE:-}" ]]; then echo "$WINDOWS_TIMEZONE"; return; fi
    case "$(timedatectl show -p Timezone --value 2> /dev/null)" in
        Europe/Paris|Europe/Brussels|Europe/Madrid|Europe/Copenhagen) echo "Romance Standard Time" ;;
        Europe/Berlin|Europe/Amsterdam|Europe/Rome|Europe/Zurich|Europe/Vienna|Europe/Stockholm|Europe/Oslo)
            echo "W. Europe Standard Time" ;;
        Europe/London|Europe/Dublin|Europe/Lisbon) echo "GMT Standard Time" ;;
        America/New_York|America/Toronto|America/Montreal) echo "Eastern Standard Time" ;;
        America/Chicago) echo "Central Standard Time" ;;
        America/Denver) echo "Mountain Standard Time" ;;
        America/Los_Angeles|America/Vancouver) echo "Pacific Standard Time" ;;
        Etc/UTC|UTC) echo "UTC" ;;
        *) echo "" ;;
    esac
}

# Our step at Windows' first logon: quickget's answer file already creates the Quickemu account,
# logs it on and installs the guest tools; this adds a window that makes the VM a runner.
add_first_logon() {
    local answer="$vm/unattended/autounattend.xml"
    [[ -f "$answer" ]] || fail "quickget wrote no answer file ($answer): delete $vm and $conf, then rerun."
    mkdir -p "$vm/unattended/messy"
    cp "$here/windows-firstlogon.ps1" "$vm/unattended/messy/firstlogon.ps1"
    cp "$here/windows.ps1" "$vm/unattended/messy/windows.ps1"
    keyboard_id > "$vm/unattended/messy/keyboard.txt"
    local timezone
    timezone="$(timezone_id)"
    [[ -n "$timezone" ]] || fail "this machine's time zone ($(timedatectl show -p Timezone --value 2> /dev/null)) isn't in the table: rerun with WINDOWS_TIMEZONE set to its Windows id (tzutil /l lists them)."
    echo "$timezone" > "$vm/unattended/messy/timezone.txt"
    if ! grep -q 'messy\\firstlogon' "$answer"; then
        local order entry
        order=$(( $(grep -c '<SynchronousCommand' "$answer") + 1 ))
        # Finds whichever drive holds the answer ISO, then opens a window that waits for input
        # without holding up the logon. Quoted heredoc: every character as written.
        entry="$(cat <<'EOF'
        <SynchronousCommand wcm:action="add">
          <CommandLine>powershell -NoProfile -ExecutionPolicy Bypass -Command "$d = Get-PSDrive -PSProvider FileSystem | Where-Object { Test-Path ($_.Root + 'messy\firstlogon.ps1') } | Select-Object -First 1; Start-Process powershell -ArgumentList '-NoExit','-NoProfile','-ExecutionPolicy','Bypass','-File',($d.Root + 'messy\firstlogon.ps1')"</CommandLine>
          <Description>Messy: make this VM a Forgejo runner</Description>
          <Order>ORDER</Order>
        </SynchronousCommand>
EOF
)"
        entry="${entry/ORDER/$order}"
        # Through the environment: awk -v would read the backslashes as escapes.
        ENTRY="$entry" awk '/<\/FirstLogonCommands>/ { print ENVIRON["ENTRY"] } { print }' "$answer" > "$answer.new"
        mv "$answer.new" "$answer"
    fi
    mkisofs -quiet -J -o "$vm/unattended.iso" "$vm/unattended/"
}

create() {
    step "Host packages"
    check_host

    step "VM files ($vms)"
    mkdir -p "$vms"
    cd "$vms"
    if [[ ! -f "$conf" ]]; then
        # It may stop at the Windows download: the steps below finish what it couldn't.
        quickget windows 11 ${WINDOWS_LANGUAGE:+"$WINDOWS_LANGUAGE"} || true
    fi
    [[ -f "$conf" ]] || fail "quickget didn't write $conf (see above)."
    fetch_virtio
    fetch_windows_iso
    # No 3D: Windows has no VirGL driver, and quickemu's GL path renders through the first render
    # node it guesses (renderD128), which shows a black screen on machines with two GPUs.
    sed -i '/^gl=/d' "$conf"
    echo 'gl="off"' >> "$conf"

    local fresh=false
    [[ ! -f "$vm/disk.qcow2" ]] || (( $(stat -c %s "$vm/disk.qcow2") < 50 * 1024 * 1024 )) && fresh=true
    if $fresh; then
        step "Size"
        size_vm
        step "First logon"
        add_first_logon
        echo "At Windows' first logon, a window asks for the runner's UUID and token."
    else
        echo "Windows is already installed: to redo the runner, run C:\\messy-vm\\firstlogon.ps1 in the VM."
    fi

    step "Boot"
    running && { echo "Already running: windows-vm.sh view"; return; }
    echo "Windows installs by itself (about 20 minutes, a few reboots). Closing the window leaves the VM running."
    if $fresh; then
        # The ISO boots only if a key is pressed at "Press any key to boot from CD or DVD"; otherwise
        # the firmware falls through to its boot menu. Press Space for the first 40 s only: after
        # Setup's own reboots that prompt must time out, or Setup would start over.
        (
            for _ in $(seq 40); do
                sleep 1
                echo "sendkey spc" | socat - "unix-connect:$vm/$name-monitor.socket" > /dev/null 2>&1 || true
            done
        ) &
    fi
    quickemu --vm "$conf" --display spice
}

# A VM is its disk, its firmware state and its TPM; the ISOs and answer files next to them are
# downloads every VM reuses. `replace` moves only the machine aside, into $old.
old="$vms/$name.old"
machine=(disk.qcow2 OVMF_VARS.fd tpm2-00.permall)

move_machine() {   # from to
    mkdir -p "$2"
    local file
    for file in "${machine[@]}"; do
        [[ -e "$1/$file" ]] && mv "$1/$file" "$2/$file"
    done
    return 0
}

replace() {
    [[ -f "$vm/disk.qcow2" ]] || fail "no VM to replace: windows-vm.sh creates one."
    [[ -d "$old" ]] && fail "a VM is already set aside ($old): windows-vm.sh drop-old, or back, first."
    echo "This sets the current VM aside (its runner stops taking jobs) and creates a new one, which"
    echo "installs Windows again (about 30 minutes) and asks for a NEW runner's UUID and token: create"
    echo "it first on Forgejo (repo Settings > Actions > Runners > Create new runner)."
    read -rp "Go on? [y/N] " answer
    [[ "$answer" =~ ^[Yy] ]] || exit 1
    stop_vm
    move_machine "$vm" "$old"
    echo "The old VM is in $old: windows-vm.sh back returns to it, drop-old deletes it."
    create
}

back() {
    [[ -d "$old" ]] || fail "no VM set aside."
    read -rp "Delete the new VM and bring back the one set aside? [y/N] " answer
    [[ "$answer" =~ ^[Yy] ]] || exit 1
    stop_vm
    local file
    for file in "${machine[@]}"; do rm -f "$vm/$file"; done
    move_machine "$old" "$vm"
    rmdir "$old"
    echo "Back to the old VM: windows-vm.sh start. Delete the new runner on Forgejo, it won't come back."
}

drop_old() {
    [[ -d "$old" ]] || { echo "No VM set aside."; return 0; }
    read -rp "Delete the VM set aside ($(du -sh "$old" | cut -f1))? [y/N] " answer
    [[ "$answer" =~ ^[Yy] ]] || exit 1
    rm -rf "$old"
    echo "Deleted. On Forgejo, delete the old runner too (repo Settings > Actions > Runners): it stays"
    echo "listed as offline otherwise."
}

stop_vm() {
    running || { echo "Not running."; return 0; }
    echo system_powerdown | socat - "unix-connect:$vm/$name-monitor.socket" > /dev/null
    echo -n "Shutting down"
    for _ in $(seq 120); do running || { echo " done."; return 0; }; echo -n .; sleep 2; done
    fail "still running after 4 minutes: look with windows-vm.sh view."
}

case "${1:-create}" in
    create) create ;;
    reinstall)
        # An install that was cut short can't be resumed: wipe the disk, keep the downloads.
        read -rp "Erase the VM's Windows (its disk) and install it again? [y/N] " answer
        [[ "$answer" =~ ^[Yy] ]] || exit 1
        if running; then
            # Nothing to shut down cleanly in a broken install: stop QEMU outright.
            echo quit | socat - "unix-connect:$vm/$name-monitor.socket" > /dev/null || true
            for _ in $(seq 15); do running || break; sleep 1; done
        fi
        rm -f "$vm/disk.qcow2"
        create
        ;;
    start)
        running && { echo "Already running."; exit 0; }
        cd "$vms" && quickemu --vm "$conf" --display none
        ;;
    view)
        running || fail "not running: windows-vm.sh start"
        [[ -f "$vm/$name.spice" ]] || fail "started with a window already (close it and run view again)."
        spicy --title "$name" --port "$(cat "$vm/$name.spice")" > /dev/null 2>&1 &
        ;;
    stop) stop_vm ;;
    replace) replace ;;
    back) back ;;
    drop-old) drop_old ;;
    snapshot|restore)
        [[ -n "${2:-}" ]] || fail "usage: windows-vm.sh $1 NAME"
        running && fail "stop the VM first: windows-vm.sh stop"
        cd "$vms" && quickemu --vm "$conf" --snapshot "$([[ $1 == snapshot ]] && echo create || echo apply)" "$2"
        ;;
    *) sed -n '2,19p' "${BASH_SOURCE[0]}"; exit 1 ;;
esac
