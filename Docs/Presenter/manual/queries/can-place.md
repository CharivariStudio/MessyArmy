# CanPlace

[CanPlace](xref:Messy.Game.Commands.CanPlace) asks whether a building may stand on a tile, and which of its tiles is
wrong: what a building's ghost under the pointer shows before the player clicks. It's Messy's question: the sim answers
it with the rule a [PlaceBuilding](../commands/place-building.md) runs on its tick, over its own map.

## What it answers

A [PlaceTile](xref:Messy.Game.Commands.PlaceTile) per tile the building would cover, in its footprint's order:

- **[X](xref:Messy.Game.Commands.PlaceTile.X)** and **[Y](xref:Messy.Game.Commands.PlaceTile.Y)**, the tile;
- **[Status](xref:Messy.Game.Commands.PlaceTile.Status)**, a [TileStatus](xref:Messy.Game.Commands.TileStatus):
  `Free`, or why the building may not cover it, `OffMap`, `NotBuildable` or `Blocked`.

**The refusal is the worst status.** [CanPlace.RefusalOf](xref:Messy.Game.Commands.CanPlace.RefusalOf*) reads it from
the answer's tiles, as the [PlaceRefusal](xref:Messy.Game.Commands.PlaceRefusal) a placement there would be rejected
for:

- **Off the map** first, then **not buildable**, then **blocked**. Each is the refusal of the same number, a smaller
  one the worse.
- **Null** when every tile is free: the building may stand there.
- **An answer with no tile** is a building that can stand nowhere: `ReadOnlyMap` on a map that takes no edit (the
  session's [Map.ReadOnly](xref:Loum.Presentation.MapFacts.ReadOnly)), else `NoSuchBuilding`, a value naming no
  building the data can build.

The point it stands on is on the map too. Where that point is off the map and no tile it covers is, its centre tile
left free, the answer holds that point as a tile of its own, off the map.

## Asking it

`session.CanPlace(building, x, y)`, after `using Messy.Game;`, the tile under the pointer from the projection,
floored. With a handle of the bake's, `CanPlace.Of(BakedContent.Data, Buildings.Warehouse, x, y)` makes the
question, asked with `session.Ask<CanPlace, PlaceTile>(...)`. A ghost asks every frame, and draws the last answer it
has until the next comes:

[!code-csharp[](../../Snippets/Queries/CanPlace.cs#Ask)]

Asking allocates nothing once its buffer has grown, so every frame is fine.

**The answer is about the map now, not when the order runs.** It reads the map as the last tick left it. An order runs
on the next tick, or later with an input delay ([SimSession.InputDelay](xref:Loum.Presentation.SimSession.InputDelay)),
and the sim checks it again then, on the map as it is then: another order run before it, a building or an edit of the
map, may refuse a placement the ghost showed free. The order's rejection wins over the ghost, read in the snapshot as
any command's ([Commands and rejections](../commands-and-rejections.md)).

## In the console

The building by its key, then the tile:

```text
can_place warehouse 30 30
```

The console answers with a tile a line, each with its status, `30,31 Blocked`, or `none, at tick 120` for a building
that can stand nowhere. Nothing is sent: `place_building` sends the order.

## Design notes

- The ghost asked of the sim, by the rule the command runs, over its own map, so there's one rule and one map: decision
  517, amended, built in [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383); it was worked out on the
  client, over the session's copy of the map, decision 506 amended,
  [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280).
- Each tile's status and the refusal's order: decision 497,
  [#281](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/281).
- The input delay: [#384](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/384).
