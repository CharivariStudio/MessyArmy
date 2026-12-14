# At

[At](xref:Messy.Game.Commands.At) asks what stands on a tile: its terrain, the tree or boulder covering it, and the
building on it, a site still to build or one built. It's how a view finds what a click is on: a building to demolish,
a site to send a builder to. It's Messy's question, of its map.

## What it answers

One [OnTile](xref:Messy.Game.Commands.OnTile) for a tile of the map; none for a tile off it.

- **[Terrain](xref:Messy.Game.Commands.OnTile.Terrain)**, the tile's terrain, by its place among the map's terrains,
  the data's order: the session's map facts give a terrain's place, `session.Map.TerrainOf(Terrains.Grass)`, the
  number [TilesOf](tiles-of.md) answers for its tiles.
- **[MapObject](xref:Messy.Game.Commands.OnTile.MapObject)**, the tree or boulder covering the tile, by its kind's
  place, `session.Map.KindOf(MapObjects.Tree)`, and **[MapObjectAt](xref:Messy.Game.Commands.OnTile.MapObjectAt)**,
  where it stands, in milli-tiles; [HasMapObject](xref:Messy.Game.Commands.OnTile.HasMapObject) is false when none
  does.
- **[Building](xref:Messy.Game.Commands.OnTile.Building)**, the building covering the tile, by its id: what
  [RemoveBuilding](../commands/remove-building.md) and [AssignBuilder](../commands/assign-builder.md) name it by.
  [HasBuilding](xref:Messy.Game.Commands.OnTile.HasBuilding) is false when there's none.
  [EntryOf](entry-of.md) says which building it is.
- **[Site](xref:Messy.Game.Commands.OnTile.Site)**, true when that building is a site still to build.

A footprint covers a tile when it blocks part of it or covers its centre, as units walking round it find it. Where two
trees cover one tile, the answer names the first of them, by row, then column.

## Asking it

`session.At(x, y)`, after `using Messy.Game;`, the tile under the pointer from the projection, floored. A click asks
once, and reads the answer in that frame, or in the next one when it's still to come:

[!code-csharp[](../../Snippets/Queries/At.cs#Ask)]

The tile is as the last tick left it: a building whose placement hasn't run yet isn't on it.

## In the console

The tile by its column and row:

```text
at 30 31
```

The console answers with the tile's numbers on a line, `terrain 0, object 2 at 30500,31200, building 42, a site`, or
`none, at tick 120` off the map.

## Design notes

- A query of Messy's, of its map, answered by its map's system: decision 517, built in
  [#382](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/382).
- What a footprint covers, the tiles it cuts: decisions 444, 462 and 465. A building's entity at its footprint's
  centre: decisions 498 and 500.
