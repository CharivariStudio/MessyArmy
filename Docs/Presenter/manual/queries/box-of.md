# BoxOf

**Dev builds only.** [BoxOf](xref:Loum.Presentation.BoxOf) asks the box of tiles a unit's route from its next waypoint
was searched in, when, near its goal, it took the cheapest route in that box rather than one through the portals. It's
Loum's own question, and a release build hasn't it.

## What it answers

That one [MapBox](xref:Loum.Presentation.MapBox), its first and last column and row, or none: a route through the
portals, a unit whose next waypoint is its goal, the JPSW search, and a unit the game doesn't walk. The box reaches
[BoxHalf](xref:Loum.Presentation.MapStructure.BoxHalf) tiles each way round the goal.

## Asking it

`session.BoxOf(unit)`, after `using Loum;`, beside [ChainOf](chain-of.md) and [ReachOf](reach-of.md), the three read
into one [MapChain](xref:Loum.Presentation.MapChain), its [Box](xref:Loum.Presentation.MapChain.Box):

[!code-csharp[](../../Snippets/Queries/ChainOf.cs#Ask)]

## In the console

```text
box_of 42
```

## Design notes

- The box round a goal: decisions 436 and 447.
- A session's special call made dev-only queries: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
