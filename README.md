# Messy

Messy is a colony sim in Godot, built on **Loum**, its own engine: a deterministic simulation in C# over Flecs, with
the speed-critical parts as C++ kernels, and a Godot kit for the presenter. Loum is meant to carry other games too,
an RTS next. Every game on it is lockstep (decision 517): every machine runs the whole simulation, and only commands
cross the network.

## What you need

- **Access** on the team's Forgejo (`forgejo.nchomelab.ovh`) to three repos: `ncadmin/Messy`, and its two
  submodules hosted there, `ncadmin/mosaic` and `ncadmin/SoftwareBrewer`. The other submodules are public, on GitHub.
- **Git LFS**, installed once: `git lfs install`. FMOD's libraries and the sound banks are in LFS.
- **Godot 4.7.2 .NET**, for the game and its editor tools.
- **FMOD Studio 2.03**, only to edit the sound banks, from the FMOD project at `github.com/Algost/FMODMessyArmy`.

## Getting started

```sh
git clone --recurse-submodules https://forgejo.nchomelab.ovh/ncadmin/Messy.git
cd Messy
./setup.sh            # Linux and macOS; on Windows: ./setup.ps1
```

`setup` fetches the submodules, installs the pinned .NET SDK into `.dotnet/` (every `dotnet` in the repo finds it),
checks the system libraries on Linux, and runs the first build, which also fetches the pinned C++ toolchain. Running
it again is cheap.

Then the game:

```sh
./godot --headless --path . --import    # once, after a fresh clone or new art
./godot --path .                        # the editor; F5 plays from the Bootstrap
```

`./godot` (`godot.ps1` on Windows) starts Godot on the repo's .NET. To build the sound banks from the editor, set
your FMOD paths in an `override.cfg` at the root, which isn't committed: `[Fmod]` `Banks/Import/fmod_studio_path` and
`fmod_project_path`.

## Everyday commands

| What | Command |
|---|---|
| Build | `dotnet build Messy.slnx` (the game's Godot project: `dotnet build Messy.csproj`) |
| Test | `dotnet test Messy.slnx` |
| Check the game data | `dotnet run --project Messy/Cli -- check Messy/Data` |
| Run the sim without Godot | `dotnet run --project Messy/Cli -- run Messy/Data` |
| Lay out the C# | `dotnet csharpier format .` |
| Format the C++ | `dotnet run --file Loum/Tools/Format/Format.cs` |

## Where things are

| Folder | What |
|---|---|
| `Loum/` | the engine: the simulation core, the data loader, the Flecs binding, the native library, the presenter's C# layer |
| `Messy/` | the game: its data (`Messy/Data`, YAML), its rules (`Messy/Game`), its Godot presenter (`Messy/Presenter`) |
| `addons/loum_godot/` | Loum's Godot kit: the sim's host node, scenes, looks, the console, the editor tools |
| `Docs/` | the architecture and its decisions, the coding rules, the designers' guide, the presenter's docs |
| `Legacy/` | the old code, until the new layout replaces it |

## Documentation

- **The presenter's docs**, a Manual and an API reference: build the game once (`dotnet build Messy.csproj`), then
  `dotnet docfx Docs/Presenter/docfx.json --serve` from the repo root, and open `http://localhost:8080`. Every master
  CI run also keeps the built site as its `presenter-docs` artifact.
- **`Docs/Architecture.md`:** how the sim and the engine fit together, and every design decision, numbered.
- **`Docs/CSharpRules.md`** and **`Loum/Native/CppRules.md`:** the coding rules, most of them enforced by the build.
- **`Docs/DesignerGuide.md`:** writing the game's data.
- **`CLAUDE.md`:** the project's instructions for Claude Code. It also lists every tool and command in detail.

## How work is tracked

On Forgejo, in `ncadmin/Messy`:

- **A milestone per slice of work,** and an issue per step, with its plan written in the issue.
- **Design questions are `decision` issues.** Once answered, they're recorded in `Docs/Architecture.md`.
- **The `status/*` labels:** `plan` (written, waiting for approval), `ready`, `in progress`, `review`, `blocked`.
- **Work happens on a branch,** with a pull request saying `Closes #N`. Nothing is merged without the project owner's
  go.
- **CI runs on pull requests and on master,** on the team's own runners (a Linux machine and a Windows VM). A change to
  documentation alone runs nothing.

## IDEs

- **Rider** for the C#, opened on `Messy.slnx`. Its inspections follow `.editorconfig`.
- **CLion** for the native C++, opened on `Loum/Native`. Its settings are shared in the repo; `CLAUDE.md` lists the two
  you set once yourself.
- **The game data's language server,** for VS Code or Rider: `Loum/Tools/Editors/`.
- `.mcp.json` points Claude Code at Rider's MCP server on one machine's port. If you use it, change the port to yours.

## Licences

Third-party code and its licences are listed in `THIRD_PARTY_NOTICES.md`, which every Release build checks. FMOD is
proprietary: free under the budget its licence sets, once the game is registered with FMOD.
