# PlacedOf

[PlacedOf](xref:Loum.Presentation.PlacedOf) asks for every object standing on the map: trees, boulders and buildings
alike, what a view draws over the tiles. It's Loum's own question, of the map a game shows, so it works for every
game.

## What it answers

A [MapPlacement](xref:Loum.Presentation.MapPlacement) per object, in the order the game keeps them; none while the game
shows no map.

- **[X](xref:Loum.Presentation.MapPlacement.X)** and **[Y](xref:Loum.Presentation.MapPlacement.Y)**, where it stands, in
  milli-tiles: its origin, where its art is drawn.
- **[Kind](xref:Loum.Presentation.MapPlacement.Kind)**, its kind's place among the session's map facts'
  [Kinds](xref:Loum.Presentation.MapFacts.Kinds): a tree, a boulder or a building, told apart by it.
  [KindOf](xref:Loum.Presentation.MapFacts.KindOf*) gives a handle's, `session.Map.KindOf(MapObjects.Tree)`.

What an object blocks, the sub-tiles of each tile its shapes cover, is
[MapFacts.Footprint](xref:Loum.Presentation.MapFacts.Footprint*) of it: its kind's shapes moved to where it stands, by
the sim's own rule.

## Asking it

`session.PlacedOf()`, after `using Loum;`. A view asks as it starts, then again whenever the snapshot's
[Map.Edits](xref:Loum.Presentation.SnapshotMap.Edits) moved, keeping what it drew until the answer comes:

[!code-csharp[](../../Snippets/Queries/PlacedOf.cs#Ask)]

Messy's objects view keeps each object's scene the new answer still holds, makes one for each new object and frees
the rest. The objects are as the last tick left them: a building whose placement hasn't run yet isn't among them.

## In the console

```text
placed_of
```

The console answers with an object a line.

## Design notes

- A query of Loum's, of the map a game shows: decision 517, amended, built in
  [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383), which retired the session's copy of the map.
- Trees, boulders and buildings in one list, told apart by kind: the user's answer on #383.
- Footprints, placed to the milli-tile: decisions 437, 444 and 445.
