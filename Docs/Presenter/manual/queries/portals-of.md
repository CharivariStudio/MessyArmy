# PortalsOf

**Dev builds only.** [PortalsOf](xref:Loum.Presentation.PortalsOf) asks the portals between the map's pieces
([PiecesOf](pieces-of.md)), for one route kind: each the step a route takes from one piece to the next. It's Loum's own
question, and a release build hasn't it.

## What it answers

A [MapPortal](xref:Loum.Presentation.MapPortal) per portal, by the centres of the two leaves on either side, in
milli-tiles; none under the JPSW search and for a route kind the map hasn't.

## Asking it

`session.PortalsOf(kind)`, after `using Loum;`, beside `session.PiecesOf(kind)` in the same frame, both read into one
[MapStructure](xref:Loum.Presentation.MapStructure):

[!code-csharp[](../../Snippets/Queries/PiecesOf.cs#Ask)]

## In the console

```text
portals_of 0
```

## Design notes

- Portals: decision 427; the Mosaic's structure, decision 434.
- A session's special call made dev-only queries: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
