# Flecs trial

Answers whether Flecs (through Flecs.NET) can hold the Messy sim state. Not part of `Messy.sln`.
Run on 2026-10-26 with Flecs.NET.Release 4.0.4-build.548, .NET 10.0.14, Godot 4.6.3 mono, on the
committed `Core/GD.yaml` (the working copy didn't bake at the time).

- `Trial/`: the checks. It builds Flecs from the baked `GameDefs`: one entity per stat path, a
  prefab chain camp ← family ← faction ← unit. Stats are `(StatV, stat)` pairs on the unit prefab,
  copied into each instance. Modifiers are `(Mod, stat)` pairs, shared through `IsA`.
- `Cli/`: `dotnet run --project Samples/FlecsTrial/Cli -c Release -- <GD.yaml>`
- `Godot/`: `dotnet build Samples/FlecsTrial/Godot`, then
  `Godot_v4.6.3-stable_mono_win64_console.exe --headless --path Samples/FlecsTrial/Godot -- <GD.yaml>`
  (run `--headless --import` once first).

## Results: all five pass

1. **Stats defined at runtime from GD.yaml.** 14 stat entities come from the data. Each instance
   owns a copy of its prefab's stats, and modifiers stay shared. One query per need stat decays
   them correctly. This uses pairs with a runtime target, not untyped components: one C# type
   covers any number of data-defined stats.
2. **IsA chain + `Stacking.Apply`.** 455 effective values match the current `SimWorld`: authored
   modifiers, a faction change (one write on the prefab), a family malus below -100%, an
   instance's own modifier, and a unit spawned after the change.
3. **Relation cleanup.** Deleting a building removes `(WorksAt, building)` from its workers. An
   observer sees each removal, a dead worker drops out of the building's query, `ChildOf`
   children are deleted with their parent, and deletes during a query are deferred.
4. **Save / load / checksum.** A 1000-tick run with movement, needs, food races, deaths, spawns and
   job changes. Saving at tick 500 and loading gives the same checksum at tick 1000 as an
   uninterrupted run. This holds with our own format, whether entities are recreated in order or
   in reverse, and with Flecs' own JSON. Flecs' iteration order changes after a load. It doesn't
   matter, because every random draw and tie-break follows our `SimId`. With draws in Flecs' order
   instead, a reversed load diverges: the trap is real.
5. **Godot.** Checks 1-4 pass inside Godot 4.6.3 on a net10.0 project. The native `flecs.dll`
   loads, and the checksum (`FE177CCBAF40B02D`) is identical to the CLI's.

## Findings

- **Flecs JSON bug.** `long.MinValue` is written as garbage (`-'..--).0-*(+`), so Flecs can't read
  its own output back. `long.MaxValue` is written as a quoted string. The trial stores
  `long.MinValue + 1`. Our own save format doesn't have the problem.
- **Flecs ids are not stable.** They're recycled and change after a JSON load. Anything
  deterministic (ties, draws, checksums, saves) must use our own `SimId`.
- **Speed** (Release, 10,000 units, every need stat decayed once per tick): Flecs `Each`
  ~300 µs/tick, Flecs spans ~108 µs/tick, plain `long[]` columns ~24 µs/tick. Part of the gap is
  layout (`StatV` is 32 bytes with min/max; a column is 8). All of them are far under the
  per-tick budget.
- **Binding.** Flecs.NET ships only `net9.0` (so the Godot project must target net9+), and has no
  Android natives. The last prerelease is from March 2025.
