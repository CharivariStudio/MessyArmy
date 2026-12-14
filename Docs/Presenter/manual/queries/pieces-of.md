# PiecesOf

**Dev builds only.** [PiecesOf](xref:Loum.Presentation.PiecesOf) asks how the map is cut into pieces for route
searches, for one route kind, for a debug view that draws them. Under the default search, the Mosaic, the map is cut
into pieces, each a stretch of tiles of one cost within a square of
[StorageSide](xref:Loum.Presentation.MapStructure.StorageSide) tiles a side, and a route goes from piece to piece
through portals ([PortalsOf](portals-of.md)). It's Loum's own question, and a release build hasn't it.

## What it answers

A [MapLeaf](xref:Loum.Presentation.MapLeaf) per leaf, the least part of the map a piece holds: a whole tile, or each
sub-tile of a tile an object's footprint cuts. None under the JPSW search, which has the tile grid alone, and none for a
route kind the map hasn't.

- **[X](xref:Loum.Presentation.MapLeaf.X)** and **[Y](xref:Loum.Presentation.MapLeaf.Y)**, its tile;
  **[Sub](xref:Loum.Presentation.MapLeaf.Sub)**, its place among the tile's sub-tiles, -1 for a whole tile.
- **[Piece](xref:Loum.Presentation.MapLeaf.Piece)**, the piece it's in, -1 where the kind doesn't cross it.
- **[Cost](xref:Loum.Presentation.MapLeaf.Cost)**, what crossing it costs, a piece being of one cost.

To draw it in later frames, read it with the portals into a [MapStructure](xref:Loum.Presentation.MapStructure) and keep
that: it looks up each tile's and sub-tile's piece.

## Asking it

`session.PiecesOf(kind)`, after `using Loum;`, beside `session.PortalsOf(kind)` in the same frame, so both are answered
together. Ask again when the snapshot's [Map.Edits](xref:Loum.Presentation.SnapshotMap.Edits) changed, and draw the
structure last answered while new answers wait:

[!code-csharp[](../../Snippets/Queries/PiecesOf.cs#Ask)]

## In the console

```text
pieces_of 0
```

The console answers with a leaf a line, the whole map's.

## Design notes

- The Mosaic's structure: decision 434; sub-tiles, decision 445; JPSW, decision 433.
- A session's special call made dev-only queries: decision 517, built in
  [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
