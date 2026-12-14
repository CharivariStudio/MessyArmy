# The map and the isometric view

The sim's map is a square grid of tiles; Messy draws it 2:1 isometric. Every view reads the presenter's own copy of
the map, kept by its session, and converts between the sim's tiles and the screen through one projection.

## The presenter's copy of the map

The session's [Map](xref:Loum.Presentation.SimSession.Map), a [ClientMap](xref:Loum.Presentation.ClientMap), is the
map as of the last snapshot:

- each tile's terrain, [At(x, y)](xref:Loum.Presentation.ClientMap.At*), its place among the map's
  [Terrains](xref:Loum.Presentation.ClientMap.Terrains), named as the data names them (`terrains.grass`);
- the objects placed, trees and boulders, [Placed](xref:Loum.Presentation.ClientMap.Placed), each where it stands to
  the milli-tile, its kind's place among [Kinds](xref:Loum.Presentation.ClientMap.Kinds);
- the sub-tiles their footprints block, [Mask(x, y)](xref:Loum.Presentation.ClientMap.Mask*), a tile cut into
  [SubTiles](xref:Loum.Presentation.ClientMap.SubTiles) a side where a footprint stands;
- the route kinds, a kind of movement with a body or a point, [RouteKinds](xref:Loum.Presentation.ClientMap.RouteKinds).

A terrain or a kind of object is named in code by the bake's handle, its place looked up once:
[TerrainOf](xref:Loum.Presentation.ClientMap.TerrainOf*), [KindOf](xref:Loum.Presentation.ClientMap.KindOf*).

[!code-csharp[](../Snippets/Map.cs#Terrain)]

## From its first state, then its changes

The first snapshot holds the whole map, and the session makes its copy from it. Each later snapshot holds only what
changed in the frame's ticks, which the session applies to the copy right after building the snapshot. The
snapshot's [Map](xref:Loum.Presentation.Snapshot.Map) keeps those changes for the views, to draw again only what
changed.

```mermaid
flowchart TD
    first["The first snapshot<br/>SnapshotMap.Whole: every tile, object and route kind"]
    later["Each later snapshot<br/>SnapshotMap.Changes: a rectangle given a terrain,<br/>an object placed or taken off"]
    copy["ClientMap, the session's copy<br/>Edits: how many changes it has taken"]
    views["The views<br/>draw it all, then again where it changed"]

    first -->|"made anew from it"| copy
    later -->|"applied in order, after each Build"| copy
    copy -->|"read every frame"| views
    later -.->|"what to draw again"| views
```

A view keeps the [Edits](xref:Loum.Presentation.ClientMap.Edits) it last drew. Nothing changed while the count is the
same; when it moved by as many as the frame's changes, those are what to draw again; otherwise, on the first frame or
after changes the view didn't see, it draws the whole map.

[!code-csharp[](../Snippets/Map.cs#Changes)]

A `SetTerrain` edits the map in play: Messy's map view draws the changed cells again from the frame's changes, and the
debug overlays follow by `Edits`.

## The projection, both ways

[Isometric](xref:Loum.Presentation.Isometric) is the one conversion between the sim's milli-tiles and the map's pixels,
both ways; every view goes through it. A tile is a diamond `W` pixels wide and half that tall, and the sim's tile
`(x, y)` has its top corner at `((x − y) × W/2, (x + y) × H/2)`: the sim's x runs down to the right, its y down to
the left. A click is floored once to the milli-tile a command names, so a point drawn and clicked back is the same
milli-tile.

```mermaid
flowchart TD
    sim["The sim's point, in milli-tiles"]
    map["The map's pixels, before the camera"]
    screen["The screen"]

    sim -->|"MilliTilesToScreen"| map
    map -->|"ScreenToMilliTiles, floored once"| sim
    map -->|"the camera"| screen
    screen -->|"MakeInputLocal"| map
```

[!code-csharp[](../Snippets/IsometricView.cs#ClickAndBack)]

## Messy's map in Godot

- **The tiles.** The map is a `TileMapLayer`, cell `(x, y)` the sim's tile `(x, y)`, drawn from
  `Messy/Presenter/Art/Tiles/Terrain.tres`: isometric, Diamond Down, 256 × 128 tiles. The tile size is set there and
  nowhere else, and the map's projection takes it. `TerrainTiles`, in `MapView.cs`, is the one table from a terrain's
  key to its tile: grass and dirt the first tile of their sheets, water and rock flat diamonds until their art comes.
  A terrain's look belongs to the tile set, never to the game's data.
- **The objects.** Each tree or boulder is its scene, by its key (`ObjectScenes.cs`, the one table, the scenes in
  `Art/Objects/`), drawn at its point and Y-sorted by it with the units; flat diamonds stand on the sub-tiles its
  shapes block until its art comes. A scene is drawn round its origin, the point it stands on, and the collision
  shapes of its `StaticBody2D` are its footprint, which [Write footprints](editor-tools.md) writes into the data. The
  data's `map: { sub_tiles: 5 }` sets how many sub-tiles a side a tile is cut into: 2, 4, 5 or 8.
- **The units.** Each unit is a disc of its faction's look color, Y-sorted by its foot, with a marker of the way it
  faces, one of 8 ([Isometric.Facing](xref:Loum.Presentation.Isometric.Facing*)). A left click selects the unit whose
  disc is under the pointer, the front one where two overlap; a right click sends it there, a
  [MoveUnit](xref:Messy.Game.MoveUnit).
- **The camera.** A middle drag or the arrow keys pan, kept on the map's diamond; the wheel zooms at the pointer.

## Debug views, dev builds only

Each asks the sim by dev-only queries ([Asking the sim](asking-the-sim.md#dev-builds-only)), and while an answer
hasn't come, it draws what it last had.

- The selected unit's route, a line through its waypoints to its goal, the next waypoint ringed:
  [RouteOf](queries/route-of.md).
- **F1** every walker's route.
- **F2** what each tile costs a walker, darker the dearer, the tiles it can't cross hatched, each sub-tile a footprint
  blocks darker: [CostsOf](queries/costs-of.md).
- **F3** how the map is cut up for route searches (`MosaicView.cs`): each piece tinted by its region's cost and
  outlined, leaf by leaf, a tile a footprint masks by its sub-tiles, the blocked ones bare; the storage tiles' edges
  faint; the portals short bars: [PiecesOf](queries/pieces-of.md) and [PortalsOf](queries/portals-of.md). The selected
  unit's leg and its chain through the portals, or the box its route was searched in, the pieces it can't reach
  hatched: [ChainOf](queries/chain-of.md), [BoxOf](queries/box-of.md) and [ReachOf](queries/reach-of.md). Under JPSW
  (`-- --search jpsw`), F3 shows the tile grid alone.

## Design notes

- The isometric projection, the sim keeping its square grid: [#116](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/116);
  "Space and the map" in [Docs/Architecture.md](https://forgejo.nchomelab.ovh/ncadmin/Messy/src/branch/master/Docs/Architecture.md).
- The map reaching the presenter whole, then its changes: decision 506,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302); a map edited in play, decision 432.
- Terrain visuals in the tile set, never the data: decision 425.
- Map objects placed to the milli-tile, their footprints: decisions 437, 441 and 444; sub-tiles, decision 445; the
  objects drawn, [#131](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/131).
- The debug views: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); the Mosaic's structure, decision 434;
  asking by dev-only queries, decision 517, [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
