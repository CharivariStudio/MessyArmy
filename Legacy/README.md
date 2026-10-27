# Legacy

The code from before the Loum layout (see "Repo layout" in `Docs/Architecture.md`), moved here as
is on 2026-10-27, with its relative paths unchanged so it still builds and its tests still run:

- `Core/`: the old model, the baked defs (`Core/Core/Defs`), the first sim runtime
  (`Core/Core/Sim`) and the `SoftwareBrewer` submodule. `GD.yaml` and its backlog have moved to
  `Messy/Data/`; the old tests read them there.
- `Authoring/`, `Runner/`, `Tests/` and `Messy.sln`.

Build with `dotnet build Legacy/Messy.sln`, test with `dotnet test Legacy/Tests`. It's not part of
the new `Messy.slnx`, and its `.gdignore` keeps Godot from scanning it.

**It's a reference, not a place to work.** The generic part of `Authoring` (YAML reading,
diagnostics, design units, the document) is already in `Loum/Authoring/`. Messy's words, rules and
bake cases, and the sim, are ported one word at a time into `Messy/Game/` on Flecs, with this
code and its tests as the reference.

**Deleted** once the new sim passes the old sim's tests (`Tests/Sim`, the `Stacking.Apply`,
condition, state and `while` cases). It stays in git history after that.
