# Legacy

The code from before the Loum layout (see "Repo layout" in `Docs/Architecture.md`), moved here as
is on 2026-10-27, with its relative paths unchanged so it still builds and its tests still run:

- `Core/`: the old model, the baked defs (`Core/Core/Defs`), the first sim runtime
  (`Core/Core/Sim`), `GD.yaml` and its backlog, and the `SoftwareBrewer` submodule.
- `Authoring/`, `Runner/`, `Tests/` and `Messy.sln`.

Build with `dotnet build Legacy/Messy.sln`, test with `dotnet test Legacy/Tests`. It's not part of
the new `Messy.slnx`, and its `.gdignore` keeps Godot from scanning it.

**It's a reference, not a place to work.** `Authoring` is copied into `Loum/Authoring/`, and
`GD.yaml` and the backlog move to `Messy/Data/`: from then on they're edited there only. The sim
is rewritten on Flecs with `Core/Core/Sim` as a reference.

**Deleted** once the new sim passes the old sim's tests (`Tests/Sim`, the `Stacking.Apply`,
condition, state and `while` cases). It stays in git history after that.
