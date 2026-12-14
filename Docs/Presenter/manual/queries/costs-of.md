# CostsOf

**Dev builds only.** [CostsOf](xref:Loum.Presentation.CostsOf) asks what crossing each tile of the map costs one route
kind, a kind of movement with a body or a point, for a debug view that shades the tiles by their cost. It's Loum's own
question, of the map's searches, and a release build hasn't it.

## What it answers

A [TileCost](xref:Loum.Presentation.TileCost) per tile, row by row; none for a route kind the map hasn't.

- **[Cost](xref:Loum.Presentation.TileCost.Cost)**, what crossing the tile costs; 0 where the kind can't cross it at
  all: a terrain it doesn't cross, a tile the objects on it or its body leave no way through, and under the JPSW
  search any tile an object's footprint cuts.
- **[Closed](xref:Loum.Presentation.TileCost.Closed)**, the sub-tiles the kind's body is too large to reach, as a
  footprint's masks hold a tile's sub-tiles ([MapFacts.Footprint](xref:Loum.Presentation.MapFacts.Footprint*)).

To draw it in later frames, read it into a [MapCosts](xref:Loum.Presentation.MapCosts) and keep that: it also gives
the dearest tile, to scale a shade by.

## Asking it

`session.CostsOf(kind)`, after `using Loum;`, the kind by its place in
[MapFacts.RouteKinds](xref:Loum.Presentation.MapFacts.RouteKinds). Ask again when the snapshot's
[Map.Edits](xref:Loum.Presentation.SnapshotMap.Edits) changed, and draw the costs last answered while new ones wait:

[!code-csharp[](../../Snippets/Queries/CostsOf.cs#Ask)]

## In the console

```text
costs_of 0
```

The console answers with a tile a line, the whole map's.

## Design notes

- The costs' overlay: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); a body's radius, decision 474.
- A session's special call made a dev-only query: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
