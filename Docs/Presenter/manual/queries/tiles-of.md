# TilesOf

[TilesOf](xref:Loum.Presentation.TilesOf) asks for each tile's terrain: the whole map's grid, what a map view draws.
It's Loum's own question, of the map a game shows, so it works for every game.

## What it answers

A `byte` per tile, row by row: tile `(x, y)` at `y × Width + x`, the map's
[Width](xref:Loum.Presentation.MapFacts.Width) from the session's [map facts](../map-and-isometric-view.md). Each is the
terrain's place among the facts' [Terrains](xref:Loum.Presentation.MapFacts.Terrains), which
[TerrainOf](xref:Loum.Presentation.MapFacts.TerrainOf*) gives for a handle of the bake's,
`session.Map.TerrainOf(Terrains.Water)`. None while the game shows no map.

Messy numbers its terrains in the data's order. A map read from a file in a dev build may hold terrains the data
hasn't, `terrains.cost_3`, after the data's.

## Asking it

`session.TilesOf()`, after `using Loum;`. A view asks as it starts, then again whenever the snapshot's
[Map.Edits](xref:Loum.Presentation.SnapshotMap.Edits) moved, and draws what it has until the answer comes:

[!code-csharp[](../../Snippets/Queries/TilesOf.cs#Ask)]

Each ask copies every tile once: ask when the map changed, never every frame. The tiles are as the last tick left them:
an edit whose command hasn't run yet isn't in them.

## In the console

```text
tiles_of
```

The console answers with a tile a line, the whole map's, each its terrain's place.

## Design notes

- A query of Loum's, of the map a game shows: decision 517, amended, built in
  [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383), which retired the session's copy of the map.
- What changes in play is asked; what can't is read once, the map's facts.
- The terrains in the data's order, a file's made-up ones after them: #383.
