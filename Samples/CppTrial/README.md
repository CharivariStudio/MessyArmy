# C++ trial: Flecs vs EnTT

The five checks of `Samples/FlecsTrial`, redone in C++20 on **Flecs v4.1.6** and **EnTT v4.0.0**.
Not part of `Messy.sln`. Run on 2026-10-26 on the committed `Core/GD.yaml`.

- `Export/` (C#): bakes `GD.yaml` and writes `trial_defs.txt`: stat paths, unit templates, decay
  rates, host modifiers, the `SimWorld` oracle for check 2, and the C# trial's checksum.
  `dotnet run --project Samples/CppTrial/Export -c Release -- <GD.yaml> <trial_defs.txt>`
- `src/`: the trial. `sim.hpp` is the check 4 sim, written once over a storage backend, with the
  same algorithm as the C# `TrialSim`. `flecs_trial.cpp` and `entt_trial.cpp` are the two backends
  and their checks 1-3. `abi.cpp` is the C ABI.
  `cmake --preset clang|gcc|msvc && cmake --build --preset <same>`, then
  `build/<preset>/cpptrial <trial_defs.txt>`. MSVC needs a VS developer environment; GCC needs
  `C:\msys64\ucrt64\bin` on `PATH`. Dependencies come from FetchContent (trial only; the engine
  will use submodules).
- `Binding/` (netstandard2.1): P/Invoke over the C ABI, with no callbacks. `Native/` runs it from
  .NET 10; `Godot/` runs it from Godot 4.6.3 (net8.0).

## Results: everything passes, everywhere

| | Flecs | EnTT |
|---|---|---|
| 1. Stats defined by data | pairs `(StatV, stat)` with a runtime target | named storages, one `StatV` pool per stat id |
| 2. Chain + stacking (455 values vs `SimWorld`) | native `IsA` prefabs | host table outside the registry, templates copied on spawn |
| 3. Relation cleanup, observer, children | built in (`OnDeleteTarget`, observers, `ChildOf`) | written by hand: ~25 lines of `on_destroy` signals |
| 4. Save/load (own format, also reversed) | pass | pass |
| 4. Native serialization | JSON: pass, 68 KB; Flecs ids change | snapshot: pass, 21 KB; EnTT ids kept |
| 4. Trap (draws in library order) | diverges, as expected | diverges, as expected |
| 5. C ABI from .NET 10 and Godot 4.6.3 | pass | pass |

**Checksum after 1000 ticks: `FE177CCBAF40B02D` everywhere.** That's Flecs and EnTT, built with
Clang 21.1.6, GCC 16.1.0 and MSVC 19.44 (17.14), through the C ABI in .NET and Godot, and equal to
the C# trial's.

## Findings

- **Flecs, names:** the C++ API separates paths with `::`, but JSON (and the C/C# APIs) read `.`
  as a separator. A name like `family.mage` doesn't survive a JSON round trip. Rule: no dots in
  entity names.
- **Flecs, JSON:** 4.1.6 round-trips `INT64_MIN`. The garbage output seen with Flecs.NET (Flecs
  4.0.4) is gone.
- **EnTT, destroy order:** `registry.destroy` empties pools in creation order, so an
  `on_destroy<WorksAt>` listener can't read the dying entity's `SimId` any more. Rule: the
  engine's destroy removes relations first, then destroys.
- **Godot, native library:** Godot's assembly load context only resolves native libraries listed
  in `deps.json`, and `Assembly.Location` is empty. The adapter registers a
  `NativeLibrary.SetDllImportResolver`. The binding stays engine-free; Unity uses its Plugins
  import settings instead.
- **Speed** (Release, 10,000 units, every need stat decayed once per tick): Flecs 25-32 µs/tick,
  EnTT dense pool loop 38-51 µs/tick, depending on the compiler. Both are far under budget.
- **Code and build:** backend class 152 lines (Flecs) vs 189 (EnTT), plus EnTT's hand-written
  cleanup. Rebuilding the backend's translation unit takes 2.3 s (Flecs) vs 3.8 s (EnTT,
  header-only templates). The native DLL (MSVC, both libraries) is 1.1 MB.
