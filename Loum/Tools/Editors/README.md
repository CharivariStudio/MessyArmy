# Editors: the game data language server

Loum's language server (decision 81) runs the real loader on the data folder as the designer
types: errors in red, warnings in yellow, what has no code yet in blue (an information
diagnostic), with the same messages as `check`. It completes sections, fields, the traits a
section allows, keyed traits' keys and ids from the data, and hovering a section, trait or field
shows its doc comment. It is the game's program, `serve`, which every `dotnet build` publishes
self-contained for your platform when its code changed (decisions 232 and 233):

```sh
dotnet build                                                # publishes artifacts/server/<platform>/Messy.Cli
artifacts/server/linux-x64/Messy.Cli serve Messy/Data       # LSP over stdin and stdout (win-x64: Messy.Cli.exe)
```

Start it from the repo root, as `check`: the assets root (`Messy/Art`) is relative to it. The
buffers you have open replace their files; every other `*.yaml` of the folder is read from disk.
The server knows the code it was built from: older than the repo's, it says so at the top of each
data file ("run `dotnet build`, then restart it").

## VS Code

The extension is in `vscode/`: it starts the published server for the `*.yaml` under
`Messy/Data` (settings `loum.dataFolder` and `loum.program` change them). Build the repo once
first (`./setup.sh` does).

1. `cd Loum/Tools/Editors/vscode && npm install` (once: it fetches `vscode-languageclient`).
2. Either run it from source, `code --extensionDevelopmentPath="$PWD/Loum/Tools/Editors/vscode" .`
   from the repo root, or install it for good: link the folder into your extensions,
   `ln -s "$PWD/Loum/Tools/Editors/vscode" ~/.vscode/extensions/messy.loum-data-0.0.1` (Windows:
   `mklink /J "%USERPROFILE%\.vscode\extensions\messy.loum-data-0.0.1" Loum\Tools\Editors\vscode`),
   then reload VS Code.
3. Open the repo folder and a file of `Messy/Data`, `units.yaml`. The "Loum game data" output shows the server's
   log; "Loum: Restart the game data language server" restarts it after a build.

If the Red Hat YAML extension is installed too, both complete: its items come from its schemas,
ours from the declarations.

## Rider (LSP4IJ)

The template in `rider/` sets the server up, the same on every machine (#290):

1. Settings → Plugins → Marketplace: install **LSP4IJ** (Red Hat), restart.
2. Build the repo once (`./setup.sh`, or `dotnet build`): it publishes the server.
3. Settings → Languages & Frameworks → Language Servers → `+` → **Import template...** → choose the folder
   `Loum/Tools/Editors/rider` → OK. Its command starts the server of the platform `artifacts/server/platform.txt`
   names, from the repo root, for the `*.yaml` files; the dialog's help icon shows its `README.md`.
4. Open a file of `Messy/Data`, `units.yaml`. The Language Servers tool window (View → Tool Windows) shows the
   server's state, its log and its traces; right-click it there to restart after a build.

By hand instead of step 3, Settings → Languages & Frameworks → Language Servers → `+`:

- **Server** tab: Name `Loum game data`; Command
  `$PROJECT_DIR$/artifacts/server/linux-x64/Messy.Cli serve $PROJECT_DIR$/Messy/Data` (your
  platform's folder: `win-x64` and `Messy.Cli.exe` on Windows, `osx-arm64` on an Apple Mac).
  LSP4IJ starts it in the project's folder, the repo root, so the assets root resolves.
- **Mappings** tab → File name patterns: add `*.yaml`, language id `yaml`.

Rider shows LSP information diagnostics as weak warnings, so "not implemented yet" is
underlined less strongly than a warning rather than in blue.

The demo for the team is `Demo.md`.
