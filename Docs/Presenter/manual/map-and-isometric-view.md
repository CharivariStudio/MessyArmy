# The map and the isometric view

The sim's map is a square grid of tiles; Messy draws it 2:1 isometric. A view reads what can't change about the map
from the session, asks the sim for what can, and converts between the sim's tiles and the screen through one
projection.

## What can't change: the map's facts

The session's [Map](xref:Loum.Presentation.SimSession.Map), a [MapFacts](xref:Loum.Presentation.MapFacts), is read
once as the session starts, like its looks. It holds only what stays the same for the whole session:

- the map's size, [Width](xref:Loum.Presentation.MapFacts.Width) and [Height](xref:Loum.Presentation.MapFacts.Height),
  and [SubTiles](xref:Loum.Presentation.MapFacts.SubTiles), how many sub-tiles a side a tile is cut into where a
  footprint stands;
- the terrains, [Terrains](xref:Loum.Presentation.MapFacts.Terrains), named as the data names them (`terrains.grass`),
  in the data's order;
- the kinds of object, [Kinds](xref:Loum.Presentation.MapFacts.Kinds), trees and boulders then buildings, each with its
  [Shapes](xref:Loum.Presentation.MapFacts.Shapes*), and the [Footprint](xref:Loum.Presentation.MapFacts.Footprint*)
  an object blocks where it stands, worked out from them by the sim's own rule;
- the route kinds, a kind of movement with a body or a point,
  [RouteKinds](xref:Loum.Presentation.MapFacts.RouteKinds), and the one a walker with no body takes,
  [Walker](xref:Loum.Presentation.MapFacts.Walker);
- whether the map takes edits at all, [ReadOnly](xref:Loum.Presentation.MapFacts.ReadOnly).

Nothing in it changes in play, and nothing that changes in play is in it. A terrain or a kind of object is named in
code by the bake's handle, its place looked up once: [TerrainOf](xref:Loum.Presentation.MapFacts.TerrainOf*),
[KindOf](xref:Loum.Presentation.MapFacts.KindOf*).

[!code-csharp[](../Snippets/Map.cs#Terrain)]

## What changes: asked, again on each change

Each tile's terrain and the objects standing on the map change in play: an edit of the terrain, a building placed or
removed. A view asks for them:

- [TilesOf](queries/tiles-of.md), a byte a tile, row by row, the terrain's place among the facts' terrains;
- [PlacedOf](queries/placed-of.md), each object where it stands, trees, boulders and buildings told apart by their
  kind.

The snapshot's [Map](xref:Loum.Presentation.Snapshot.Map) says when to ask again. Its
[Changes](xref:Loum.Presentation.SnapshotMap.Changes) are the frame's moments: a rectangle given a terrain, an object
placed or taken off, in the order the ticks made them. Its [Edits](xref:Loum.Presentation.SnapshotMap.Edits) counts
every change since the session started, a step's outside a frame too. A view keeps the count it asked at, and asks
again when it moved. Messy's views ask only for a change of what they draw: the map view when a terrain changed, the
objects view when an object was placed or taken off, either when the count moved by more than the frame's changes, a
step it never saw.

```mermaid
flowchart TD
    start["The session starts<br/>MapFacts read once: size, names, shapes, route kinds"]
    step["Each step<br/>Snapshot.Map: the frame's changes, Edits counting them"]
    view["A view<br/>keeps the Edits it asked at"]
    ask["TilesOf, PlacedOf<br/>the map as the last tick left it"]

    start -->|"names a tile's terrain, an object's kind"| view
    step -->|"Edits moved"| view
    view -->|"asks again"| ask
    ask -->|"at once, or by the next frame"| view
```

[!code-csharp[](../Snippets/Queries/TilesOf.cs#Ask)]

Until the answer comes, a view keeps drawing what it had: answers can come a frame late where the sim runs on another
thread. A `SetTerrain` edits the map in play: Messy's map view asks the tiles again and draws each cell whose terrain
changed, its objects view keeps each object's scene that's still answered, and the debug overlays ask again by
`Edits` too. A session started on a loaded or reloaded game reads its facts and asks its map again from the start.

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
- The map reaching the presenter as data, never the sim's object: decision 506,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302); its fixed facts read once and the rest asked, the
  session's copy retired: decision 517, amended, [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383); a map
  edited in play, decision 432.
- Terrain visuals in the tile set, never the data: decision 425.
- Map objects placed to the milli-tile, their footprints: decisions 437, 441 and 444; sub-tiles, decision 445; the
  objects drawn, [#131](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/131).
- The debug views: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); the Mosaic's structure, decision 434;
  asking by dev-only queries, decision 517, [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
