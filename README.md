# Messy

Messy is a colony sim in Godot, built on **Loum**, its own engine: a deterministic simulation in C# over Flecs, with
the speed-critical parts as C++ kernels, and a Godot kit for the game's Godot project, `MessyArmy/`. Loum is meant
to carry other games too, an RTS next. Every game on it is lockstep (decision 517): every machine runs the whole
simulation, and only commands cross the network.

## Reaching the forge

The team's Forgejo and the docs site live on a home server, reached from outside its network through a VPN of their
own. Before anything else:

- **The guest VPN profile**, a WireGuard file (or QR code) of your own: ask the project owner. Install WireGuard
  (`wireguard.com/install`), import the profile, and turn it on whenever you work with the forge. It opens the forge
  and the docs site, nothing else, and the rest of your traffic doesn't go through it.
- **A Forgejo account**: with the VPN on, sign up at `https://forgejo.nchomelab.ovh/`. The account stays inactive
  until the project owner activates it and gives it the repos below; tell them once you've signed up. Then turn on
  two-factor authentication (Settings → Security).

## What you need

- **Access** on the team's Forgejo (`forgejo.nchomelab.ovh`) to `Charivari/Messy`. Its submodules `mosaic` and
  `SoftwareBrewer` are public there, at `ncadmin/mosaic` and `ncadmin/SoftwareBrewer`; the others are public, on GitHub.
- **Git LFS**, installed once: `git lfs install`. FMOD's libraries and the sound banks are in LFS.
- **FMOD Studio 2.03**, only to edit the sound banks, from the FMOD project at `github.com/Algost/FMODMessyArmy`.

Nothing else: the .NET SDK and Godot 4.8 .NET are pinned, and the clone's setup installs them into it. On macOS,
install Godot 4.8 .NET yourself and set `GODOT` to its executable.

## Getting started

With the VPN on:

```sh
git clone --recurse-submodules https://forgejo.nchomelab.ovh/Charivari/Messy.git
```

Git asks for your Forgejo user name and a password: the password is an **access token**, not your account's (with
two-factor authentication on, Forgejo refuses the account's own over Git). Make one in Forgejo's Settings →
Applications → Generate new token, with the `repository` permission set to read and write, and let Git remember it:
Git for Windows and macOS keep it in the system's keychain already; on Linux, `git config --global credential.helper
libsecret` where your distribution packages it, else `store` (a plain-text file, `~/.git-credentials`). The same token sends your branches back, and Git LFS uses
it too.

Or over SSH: add your public key in Forgejo's Settings → SSH / GPG keys, then clone
`ssh://git@forgejo.nchomelab.ovh:30143/Charivari/Messy.git`. The submodules `mosaic` and `SoftwareBrewer` still come
over HTTPS, from their public repos, with no password. Git LFS still moves its files over HTTPS, the forge handing it a
key over SSH, so it needs the forge's HTTPS as well.

Then open the game's Godot editor with a double-click, at the clone's root:

- **Windows:** `Godot Editor.cmd` the first time, then **Godot (Messy)** from the Start menu, named by the clone's
  folder, which setup adds for this clone, with Godot's icon: it opens the editor with no console, and opens the
  launcher's console instead when something is missing, after a pull that changes the pinned Godot for instance.
- **Linux:** `Godot Editor.desktop`. KDE, XFCE and Cinnamon ask once whether to trust it. GNOME Files runs no
  `.desktop` file outside the desktop folder: run `Messy/Tools/GodotEditor/godot-editor.sh` from a terminal the first
  time, then open **Messy: Godot editor** from the app menu, which setup adds for this clone.

The first double-click sets up what's missing, in a console that shows its progress, for a few minutes: the
submodules, the .NET SDK and Godot (into `.dotnet/` and `.godot-bin/`), the first build and Godot's first import. Then
it opens the editor; later double-clicks only open it. F5 plays from the Bootstrap. A launcher never pulls nor switches
branches: it opens what's checked out. If a step fails, its console stays open on the error. On Windows, setup first
asks whether to install the .NET SDK 11 for all programs: if you use Rider, say yes (see "IDEs" below).

The same by hand:

```sh
./setup.sh                              # Linux, macOS; Windows: powershell -ExecutionPolicy Bypass -File setup.ps1
./godot --headless --path MessyArmy --import    # after new art; twice after a fresh clone, FMOD's importer loading late
./godot -e --path MessyArmy             # the editor; F5 plays from the Bootstrap
./godot --path MessyArmy                # the game alone, without the editor
```

`setup` fetches the submodules, installs the pinned .NET SDK into `.dotnet/` (every `dotnet` in the repo finds it) and
the pinned Godot into `.godot-bin/` (`Godot.props`), checks the system libraries on Linux, and runs the first build,
which also fetches the pinned C++ toolchain. Running it again is cheap. `./godot` (`godot.ps1` on Windows) starts that
Godot on the repo's .NET; `GODOT`, when set, names another. To build the sound banks from the editor, set your FMOD
paths in an `override.cfg` in `MessyArmy/`, which isn't committed: `[Fmod]` `Banks/Import/fmod_studio_path` and
`fmod_project_path`.

## Everyday commands

| What | Command |
|---|---|
| Build | `dotnet build Messy.slnx` (the game's Godot project: `dotnet build MessyArmy/MessyArmy.csproj`) |
| Test | `dotnet test Messy.slnx` |
| Check the game data | `dotnet run --project Messy/Cli -- check Messy/Data` |
| Run the sim without Godot | `dotnet run --project Messy/Cli -- run Messy/Data` |
| Lay out the C# | `dotnet csharpier format .` |
| Format the C++ | `dotnet run --file Loum/Tools/Format/Format.cs` |

## Where things are

| Folder | What |
|---|---|
| `Loum/` | the engine: the sim's core, the data loader, the Flecs binding, the native library, the presenter's C# |
| `Messy/` | the game's sim: its data (`Messy/Data`), its rules (`Messy/Game`), its CLI, tests and tools |
| `MessyArmy/` | the game's Godot project (`res://`): `Scenes/`, `Scripts/`, `Art/`, `Audio/`, `Looks/` and `addons/` |
| `MessyArmy/addons/loum_godot/` | Loum's Godot kit: the sim's host node, scenes, looks, the console, the editor tools |
| `Docs/` | the architecture and its decisions, the coding rules, the designers' guide, the Godot docs |

## Documentation

- **The Godot docs**, a Manual and an API reference: master's at `https://messy-docs.nchomelab.ovh/` (with
  the VPN on), published by CI whenever master changes them, each run also keeping the site as its `presenter-docs`
  artifact. To read your own branch's: build the game once (`dotnet build MessyArmy/MessyArmy.csproj`), then
  `dotnet docfx Docs/Presenter/docfx.json --serve` from the repo root, and open `http://localhost:8080`.
- **`Docs/Architecture.md`:** how the sim and the engine fit together, and every design decision, numbered.
- **`Docs/CSharpRules.md`** and **`Loum/Native/CppRules.md`:** the coding rules, most of them enforced by the build.
- **`Docs/DesignerGuide.md`:** writing the game's data.
- **`CLAUDE.md`:** the project's instructions for Claude Code. It also lists every tool and command in detail.

## How work is tracked

On Forgejo, in `Charivari/Messy`:

- **A milestone per slice of work,** and an issue per step, with its plan written in the issue.
- **Design questions are `decision` issues.** Once answered, they're recorded in `Docs/Architecture.md`.
- **The `status/*` labels:** `plan` (written, waiting for approval), `ready`, `in progress`, `review`, `blocked`.
- **Work happens on a branch,** with a pull request saying `Closes #N`. Nothing is merged without the project owner's
  go.
- **CI runs on pull requests and on master,** on the team's own runners (a Linux machine and a Windows VM). A change to
  documentation alone runs nothing.

## IDEs

- **Rider** for the C#, opened on `Messy.slnx`. Its inspections follow `.editorconfig`. Nothing to set by hand for
  .NET: where setup installed the repo's `.dotnet`, it sets Rider's .NET CLI for this clone to it (Settings → Build,
  Execution, Deployment → Toolset and Build, kept in `Messy.sln.DotSettings.user`, which isn't committed). Close Rider
  before setup, or reopen the solution after it, if Toolset and Build doesn't show it.
- **Rider's Godot support:** point it at the Godot setup installed, in `.godot-bin/`:
  `Godot_v4.8-stable_mono_win64\Godot_v4.8-stable_mono_win64.exe` on Windows,
  `Godot_v4.8-stable_mono_linux_x86_64/Godot_v4.8-stable_mono_linux.x86_64` on Linux. Rider's own "Player" and
  "Editor" run configurations then start Godot on the repo's .NET, as Rider gives a program it runs the `DOTNET_ROOT`
  of its .NET CLI: running and debugging the game from Rider needs no system .NET 11. What they don't give Godot is a
  `dotnet` on `PATH`, which the Build button inside Godot's editor runs (F5 too, which builds first): to build there,
  open the editor with the launcher or the Start menu entry, which start it with the repo's .NET on `PATH`, or have a
  .NET SDK 11 installed for all programs.
- **If you use Rider on Windows, answer yes when setup asks to install the .NET SDK 11 for all programs.** It's the .NET
  a Godot finds by itself when it isn't given the repo's, and Rider starts two such Godots: the editor of its "Editor"
  configuration, whose Build button needs a `dotnet` on `PATH`, and, each time it opens the solution, the Godot its
  Godot plugin runs in the background to read Godot's documentation ("Check GDScript SDK for the project"), given no
  .NET at all, which otherwise shows Godot's box "Failed to load .NET runtime ... hostfxr". Setup asks only when no
  `dotnet` on `PATH` has an SDK 11 (Enter says yes, then Windows asks for administrator rights; `setup.ps1
  -NoSystemDotnet` doesn't ask), and installs it with winget. It goes in Program Files, whose `dotnet` sees every SDK
  installed, so projects pinning another .NET keep theirs, and setup then uses it instead of installing `.dotnet`.
- **CLion** for the native C++, opened on `Loum/Native`. Its settings are shared in the repo; `CLAUDE.md` lists the two
  you set once yourself.
- **The game data's language server,** for VS Code or Rider: `Loum/Tools/Editors/`.
- `.mcp.json` points Claude Code at Rider's MCP server on one machine's port. If you use it, change the port to yours.

## Licences

Third-party code and its licences are listed in `THIRD_PARTY_NOTICES.md`, which every Release build checks. FMOD is
proprietary: free under the budget its licence sets, once the game is registered with FMOD.
