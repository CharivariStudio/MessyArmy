# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

Messy is an early-stage, engine-agnostic game simulation core in C# (factions, families, units with
needs, traits). The core is meant to be consumed by a Unity or Godot presentation layer later, so it
must not depend on any engine.

## Build and run

- Clone with submodules: `git submodule update --init` (`Core/SoftwareBrewer` is required to build).
- Build: `dotnet build Messy.sln` (net10.0, nullable enabled).
- Run the console harness: `dotnet run --project Runner` (it's still a placeholder "Hello, World!").
- There is no test project yet.
- A Rider MCP server is configured in `.mcp.json`. When Rider is open, its build, inspection and refactoring tools are available.

## Layout and architecture

- `Core/Core.csproj` (root namespace `Messy`) compiles **every `.cs` file under `Core/`**, which
  includes the `Core/SoftwareBrewer` submodule's sources. There is no separate project reference.
- `Core/SoftwareBrewer` is a git submodule (`forgejo.nchomelab.ovh/ncadmin/SoftwareBrewer`) and also a
  **Unity package** (`.asmdef`, `.meta` files). Unity-only code is wrapped in `#if UNITY_5_3_OR_NEWER`
  so it compiles out under plain .NET. Keep that guard on any engine-specific code added there. Changes
  to it are commits in the submodule repo, not in Messy.
- `Runner/` is a console exe for headless runs. It does not yet reference Core.
- `Core/GD.yaml` is the game data spec for the vertical slice: families, factions, units,
  buildings, resources, states, requests and the director. Its header defines the conventions
  (design units vs integer sim units, shapes, effects, conditions). No code loads it yet.
  `Core/GD.backlog.md` lists the design gaps it doesn't cover yet; update it when one is settled.

### Core model (`Core/Core/`)

- **Data and model split.** `Data/I*Data` holds static, authored definitions (name, icon, colour,
  family type). `Model/I*` holds runtime entities that expose their data through `IData<T>.Data`
  and a `ushort` id through `IMessyId`. `IMessyData<T>` combines the two.
- **Engine-agnostic fields.** `IAssetRef` and `ILocalizedText` only carry identity. The core never
  loads assets or locales; each engine layer downcasts to its own concrete type. `ILocalizedText.Resolve`
  must never throw, because it runs headless and before a locale is selected.
- **Traits** (from `SoftwareBrewer.Traits`): entities implement `ITraitHost` and own a
  `TraitContainer`. A container holds at most one trait per concrete type, and queries fall through
  a `Parent` chain: unit → faction → family. Inherited traits stay attached to their own host.
  Inheritance shares capabilities and modifiers, never per-entity state.
- **Capabilities** (`Traits/Capabilities.cs`): gameplay code queries capability interfaces
  (`ICombatModifier`, `IExplorer`, `IUnlockProvider`) through the extension methods in
  `CapabilityQueries`, never concrete trait types. Several traits can feed the same capability.
- **Determinism**: the sim uses integer math (e.g. percent bonuses) so results match across
  platforms. Avoid floats in simulation logic.
- **Properties** (from `SoftwareBrewer.Properties`): observable values such as `IPropertyMinMax<int>`
  / `MinMaxProp<int>` with `MinLimit`/`MaxLimit`. They're used for health, happiness and diplomacy scores.
- Trait containers and event buses are single-threaded.
