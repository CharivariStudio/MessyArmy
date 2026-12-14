# ReachOf

**Dev builds only.** [ReachOf](xref:Loum.Presentation.ReachOf) asks whether a unit can reach each of the map's pieces,
of its own route kind, for a debug view that marks those it can't. It's Loum's own question, and a release build hasn't
it.

## What it answers

A `bool` per piece, by the piece's number, from 0: true where the unit reaches it. The numbers are those
[PiecesOf](pieces-of.md) gives for the unit's route kind, so ask both in the same frame. None under the JPSW search,
which has no piece, and for a unit the game doesn't walk.

## Asking it

`session.ReachOf(unit)`, after `using Loum;`, beside [ChainOf](chain-of.md) and [BoxOf](box-of.md), the three read into
one [MapChain](xref:Loum.Presentation.MapChain), its [Reached](xref:Loum.Presentation.MapChain.Reached):

[!code-csharp[](../../Snippets/Queries/ChainOf.cs#Ask)]

## In the console

```text
reach_of 42
```

## Design notes

- What a unit reaches, drawn by F3: decision 434.
- A session's special call made dev-only queries: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
