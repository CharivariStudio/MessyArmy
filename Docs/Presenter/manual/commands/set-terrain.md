# SetTerrain

[SetTerrain](xref:Messy.Game.SetTerrain) turns a rectangle of the map's tiles to a terrain: rock walled up, a ford
filled in. It's what an editor's brush sends, or a game's power that reshapes the ground.

## What it does

The edit runs at the start of the next tick, among that tick's commands in the order they were sent, before any unit
takes that tick's orders: where those orders lead is the edited map's.

- **The tiles.** Each tile of the rectangle takes the terrain. A tile that has it already changes nothing, and is no
  refusal. A tile under a tree or a building keeps what they block, whatever its terrain.
- **The units.** A unit on a tile it can no longer cross is moved to the nearest place it can. A walker whose way is
  cut goes round, or stops when no way is left; one whose goal is on such a tile walks on to where an order onto it
  would go.
- **The presenter.** The snapshot built after that tick holds the edit in
  [Snapshot.Map](xref:Loum.Presentation.Snapshot.Map)'s changes, and [TilesOf](../queries/tiles-of.md) answers it
  from then on: a map view asks again and draws those tiles anew
  ([The map and the isometric view](../map-and-isometric-view.md)).

## Making it

`SetTerrain.Of(data, terrain, x, y, width, height)`:

- **`data`**, the game's data: `BakedContent.Data`.
- **`terrain`**, by the bake's handle: `Terrains.Rock`.
- **`x`, `y`**, the rectangle's first column and row, in tiles; **`width`, `height`**, how many columns and rows, 1 at
  least. A tile under the pointer comes from the projection's
  [ScreenToTiles](xref:Loum.Presentation.Isometric.ScreenToTiles*), floored.

[!code-csharp[](../../Snippets/Commands/SetTerrain.cs#Make)]

## Sending it and reading its answer

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) returns the edit's number. A brush sends many: their
refusals are read in one loop over [Snapshot.Rejections](xref:Loum.Presentation.Snapshot.Rejections), each frame
after the session's step. [Rejection.Is](xref:Loum.Presentation.Rejection.Is*) picks out a `SetTerrain`'s, leaving
the other commands' rejections to their own readers.

[!code-csharp[](../../Snippets/Commands/SetTerrain.cs#Answer)]

### In a Godot node

A brush that paints the tiles the pointer crosses while the left button is held, one edit a tile. It sends nothing
the sim would refuse for the map's sake: no tile off the map, and nothing on a map that can't be edited
(the session's map facts, [MapFacts.ReadOnly](xref:Loum.Presentation.MapFacts.ReadOnly)).

[!code-csharp[](../../Snippets/Kit/Commands/SetTerrain.cs#Node)]

## Its refusals

A refused edit comes back with a [TerrainRefusal](xref:Messy.Game.TerrainRefusal), whose page says when each happens,
and changes nothing. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/SetTerrain.cs#Refusals)]

## In the console

For trying it by hand, the rectangle in tiles, then the terrain by its key:

```text
set_terrain 10 12 1 20 rock
```

The console answers `ran` once its tick has run, or `rejected:` and the reason's name, `rejected: OffMap`.

## Design notes

- A map edited in play, the routes edited with its tiles: decision 432; the units on a tile closed to them moved off,
  decision 442; a walker's goal on such a tile moved, decision 440.
- A tile under a footprint keeping its mask: decision 437. A save holding the map as edited: decision 449.
- The map that can't be edited, read from a file: decision 490.
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
