# GD.yaml backlog

What `GD.yaml` doesn't cover yet. Remove an entry once it's settled in `GD.yaml`; small
placeholder values stay as `TODO` comments in `GD.yaml` itself.

## Main loop

- **Farm seasons**: not decided yet.

## Needs and happiness

- **Furious, per faction**: placeholders today (skeleton leaves, goblin breaks 2 buildings, troll
  breaks one and may leave, orc nothing). Which faction does what? Orcs fighting needs combat.
- **Heat**: decays at a flat rate; should it depend on weather or seasons?
- **Poop**: can it make units sick?

## Factions and relations

- **`relation`**: changed by effects, but no starting values and nothing reacts to it.
- **Special buildings**: skeleton, orc and troll have none (goblin has the market).
- **Idols**: only `goblin_idol` exists; one per faction is planned.
- **Troll**: family (`is: brute`) and faction traits are placeholders.

## World and combat

- **Combat**: no enemies, no rule for what fights what, no damage formula using `defense`.
- **World map**: expeditions (`lucky_expedition`, `lucky_loot`) and recruitment locations don't
  exist; recruiting is only a request.
- **`tone`**: what bonus/malus does in the director and the UI.

## Map objects

- **Stump**: should every stump be troll-only forever, or can others clear it another way?

## Open TODOs on traits

- **Mage**: `unlocks` and `unlocks_meta` ids.
- **Scout**: `awareness` stat (no trait has it), and whether `on_enter_happy` is the unit's own
  level or the faction's.
- **`more_storage`**: `on_fail` is empty.
- **Skeleton `respawn` vs `on_die`**: does a respawning skeleton drop bones at each death?
- **`rarity`**: on every resource, used by nothing.
- **Slots**: how an item gets into a slot (player, automatic?).
- **Per-resource harvest bonus** (goblins mine faster): would need `harvester.<resource>`.

## Code to catch up with GD.yaml

`Authoring` loads, checks and bakes `GD.yaml` into `Messy.Core.Defs.GameDefs`
(`dotnet run --project Runner -- check|bake Core/GD.yaml`); the check lists every planned word the
file uses. No runtime system uses the definitions yet, and what exists in `Core/Core/Traits` is
older than the data and doesn't match it.

**Existing code to change**

- `StorageTrait`: capacity as total weight (it counts amounts today), `start`, `refill`, `grows`,
  the `camp` flag; no C# `Changed` event (sim state changes go through the per-tick event queue).
- `DestructibleTrait`: add `defense`; drop the C# `Destroyed` event (the `die` event goes through
  the queue).
- `BruteTrait`, `ScoutTrait`, `MageTrait`: the data gives families plain `modifiers` instead
  (brute: +10% attack). Keep them only for what modifiers can't say (mage `unlocks`, scout
  `lucky_*`), or remove them.
- `ICombatModifier`, `IExplorer`, `IUnlockProvider`: check them against the modifier system.

**Traits to add** (one class per key under `traits`)

- Units: `combatant`, `mobile`, `builder`, `harvester`, `carrier`, `needs`, `respawn`,
  `digests`, `slots`.
- Buildings: `constructible` (with `builders`), `workplace` (`workers`, `gathers`, `hauls`,
  `radius`), `producer`, `restores`.
- Resources: `harvestable` (with `only_if`), `edible`, `use`.
- Map objects and buildings: `aura` (with `only_if`).
- Granted at runtime: `drain`, `modifiers`.
- Scout: `lucky_expedition`, `lucky_loot` (meaning still open, see above).

**Systems and rules**

- Baked file format: today Authoring bakes in memory. An engine build will need the
  definitions saved to a file Core can load without YAML (binary or JSON).
- Stats: `StatPath` is still `trait.field` text; bind it to real stat handles at runtime.
- Modifier stacking and the grant registry (grants tagged by source).
- States: levels, `margin`, enter/exit events, faction averages, state `while`.
- `on_<event>` dispatch through the per-tick queue; effects `add` (value or modifier), `drop`
  (resource or map object), `kill`, `leave` (unit, building, faction), `unlock`, `offer`,
  `game_over`; `chance` on any effect.
- `while` and `aura` grants, added and removed as conditions change.
- Conditions: `level`, `min`/`max`, `recruited`, `is`, `held`, `not`, lists; `scope` (self,
  faction, camp, faction id).
- Unit AI: needs first (lowest need, after the current action; food on the ground, nearest,
  first come first served, ties by unit id), then the assigned workplace (harvest, then `use`,
  then produce), hauling, carrying within `carrier.weight`.
- Camp storage as the combined `camp: true` storages; `deliver` reads it (and ground food).
- Director: offers, pressure, `decision_time`, `competes_for`, templates, dilemmas, the
  director's own RNG stream; player choices (offers, recipes, assignments, planting tiles) as
  tick-stamped input commands.
