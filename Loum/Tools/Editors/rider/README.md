# Loum game data

Loum's language server for the game data, `Messy/Data`: completion of sections, fields, traits and ids, a doc
comment on hover, and `check`'s errors, warnings and what has no code yet as you type.

- **Build the repo first**: `dotnet build` publishes the server for your platform to `artifacts/server/<platform>/`
  and names the platform in `artifacts/server/platform.txt` (`./setup.sh` builds a fresh clone). The command reads
  that file, so it is the same on every machine. Without a build, it fails saying `platform.txt` doesn't exist.
- It runs from the repo root (`$PROJECT_DIR$`, with Rider open on `Messy.slnx`), as `check` does: the data folder and
  the assets root are relative to it.
- Every `*.yaml` goes to it (language id `yaml`); it answers for those of `Messy/Data`.
- **After a build, restart it**: the Language Servers tool window (View → Tool Windows), right-click the server,
  Restart. A server older than the repo's code says so at the top of each data file.

More, and the same set up by hand: `Loum/Tools/Editors/README.md`.
