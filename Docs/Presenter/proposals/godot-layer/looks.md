# Give each type its look

> [!NOTE]
> **Proposal, not built yet.** Tell us what you think on [#449](https://forgejo.nchomelab.ovh/Charivari/Messy/issues/449).

Each unit type has a look, generated from the data: `MessyArmy/Looks/units/goblin.tres`. Select it in the FileSystem
dock and fill its slots in the inspector: **Prefab** `res://Scenes/Units/Unit.tscn`, the same for every unit type, and
in its **Spine** group, **Skeleton** the goblin's `SpineSkeletonDataResource` (the `.tres` Spine's importer makes from
its `.skel` or `.json` and its atlas), **Idle** and **Walk** its animation names. (The slots come from `units.yaml`'s
`look_schema`: `prefab: prefab, spine: { skeleton: spine, idle: animation_of skeleton, walk: animation_of skeleton }`,
then Write looks; a misspelt animation name is caught by the looks check.) Every
building's look has the same Prefab too, `res://Scenes/Buildings/Building.tscn`, and a **Scaffold** scene.

A slot left empty shows in the artist's to-do until it's set. In the game, a look with no Prefab shows the kit's
placeholder, and the log names the look.

## What the spawner does with it

For each entity of the sim, `SimSpawner2D`:

1. finds its type's look (`units/goblin.tres` for a goblin);
2. instances the look's Prefab (`Unit.tscn`);
3. gives the node its `Id` and its `Look`;
4. builds the look's visuals (`Spine` from `Look.Spine`, `Scaffold` from `Look.Scaffold`) before the script's `_Ready`.

So one `Unit` script is a goblin or an orc depending on the look it gets, and there's nothing to place in `Unit.tscn`
for the art.

## A type with its own behaviour

It gets its own scene and script deriving from `Unit`: `Goblin : Unit`, its look's Prefab pointing at
`res://Scenes/Units/Goblin.tscn`.

**Next:** [Units](units.md).
