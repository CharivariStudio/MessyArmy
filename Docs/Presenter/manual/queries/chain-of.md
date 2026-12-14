# ChainOf

**Dev builds only.** [ChainOf](xref:Loum.Presentation.ChainOf) asks a unit's whole route over the map's pieces, for a
debug view: where it stands, its next waypoint, then each turn of its route to its goal, each point saying whether the
route crosses a portal to reach it. With [ReachOf](reach-of.md) and [BoxOf](box-of.md), it's the picture F3 draws of
the selected unit. It's Loum's own question, and a release build hasn't it.

## What it answers

A [ChainPoint](xref:Loum.Presentation.ChainPoint) per point, in milli-tiles, where the unit stands first and its goal
last: only where it stands for a unit standing still, none for one the game doesn't walk.
[Crosses](xref:Loum.Presentation.ChainPoint.Crosses) is true when the route crosses a portal from the point before to
this one; the points before the first such one are the leg the unit walks now. Under the JPSW search, none crosses.

It costs a search: ask again when the unit moved, not every frame.

## Asking it

`session.ChainOf(unit)`, after `using Loum;`, the unit by its id, the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*), beside `ReachOf` and `BoxOf` in the same frame, the three read
into one [MapChain](xref:Loum.Presentation.MapChain) once all have come:

[!code-csharp[](../../Snippets/Queries/ChainOf.cs#Ask)]

## In the console

```text
chain_of 42
```

## Design notes

- The chain through the portals: decision 434.
- A session's special call made dev-only queries: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
