# PlaceBuilding

[PlaceBuilding](xref:Messy.Game.Commands.PlaceBuilding) places a building on the map: the player's build order, a
click on the map with a building chosen. A presenter shows a ghost of the building under the pointer first, asked of
the sim by the rule it runs on the order's tick, and sends the order on the click.

## What it does

The order runs at the start of the next tick.

- **The building.** It stands with its footprint's centre tile on the tile named, the lower middle one for an even
  size. Every tile it covers must be on the map, buildable, and free of trees, boulders and other buildings.
- **A site.** From that tick it's a site for builders to build ([AssignBuilder](assign-builder.md)), or built at once
  when it takes no work.
- **The units.** Walkers whose way it cuts go round it, and units standing on it are moved off.
- **The presenter.** The snapshot built after that tick has it among the map's changes, and
  [PlacedOf](../queries/placed-of.md) answers it among the map's objects from then on; and it has a slot of its own,
  its [Position](xref:Messy.Game.Position) the centre of its centre tile, holding a
  [Construction](xref:Messy.Game.Construction) while it's a site.

## Making it

`PlaceBuilding.Of(data, building, x, y)`:

- **`data`**, the game's data: `BakedContent.Data`.
- **`building`**, by the bake's handle: `Buildings.Warehouse`.
- **`x`, `y`**, the tile the footprint's centre tile stands on: the tile under the pointer, from the projection's
  [ScreenToTiles](xref:Loum.Presentation.Isometric.ScreenToTiles*), floored.

[!code-csharp[](../../Snippets/Commands/PlaceBuilding.cs#Make)]

## Sending it and reading its answer

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) returns the order's number. A game shows the building at
once where the player put it, then waits for the sim's answer: in the frame whose step ran the order's tick,
[Snapshot.Ran](xref:Loum.Presentation.Snapshot.Ran) lists that number, whichever way the sim runs and whatever the
input delay, and [Snapshot.Rejected](xref:Loum.Presentation.Snapshot.Rejected*) says whether it was refused, and why.
A refused building is taken back; one that stands is the map's from then on. Until then the order is among the
session's pending placements, [SimSession.Pending&lt;PlaceBuilding&gt;](xref:Loum.Presentation.SimSession.Pending*)
([Instant feedback without rollback](../instant-feedback.md)).

[!code-csharp[](../../Snippets/Commands/PlaceBuilding.cs#Answer)]

## Its refusals

A refused placement comes back with a [PlaceRefusal](xref:Messy.Game.Commands.PlaceRefusal), whose page says when
each happens and which is told when several apply, and changes nothing. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/PlaceBuilding.cs#Refusals)]

## Predicting it: the ghost

Whether a building may stand on a tile is asked of the sim, [CanPlace](../queries/can-place.md): it runs
`Placement.Check`, the very rule the sim runs on the order's tick, over its own map, and answers each tile the
building would cover with its own [TileStatus](xref:Messy.Game.Commands.TileStatus), so the ghost shows which tile is
wrong.
[CanPlace.RefusalOf](xref:Messy.Game.Commands.CanPlace.RefusalOf*) reads the answer's refusal, the worst of its tiles',
none when the building may stand there. A ghost asks every frame, at no cost: asking allocates nothing.

A click the answer refuses sends nothing: the sim would refuse it too. The sim's answer still wins over the ghost's.
The ghost reads the map as the last tick left it; the order runs on the next tick, or later with an input delay, and
another order run before it, a building or an edit of the map, may change the ground under it.

```mermaid
sequenceDiagram
    participant Ghost as The ghost
    participant Session as SimSession
    participant Sim as The sim

    loop every frame
        Ghost->>Session: CanPlace(building, x, y)
        Session->>Sim: Placement.Check, on its map as it is
        Sim-->>Ghost: each tile's status, now or by the next frame
    end
    Note over Ghost: a click, no tile refused
    Ghost->>Session: Send(PlaceBuilding)
    Session-->>Ghost: its number
    Session->>Sim: its tick, commands first
    Sim->>Sim: the same check, on its map as it is then
    alt refused
        Sim-->>Session: rejected, and why
        Ghost->>Session: Snapshot.Rejected(number)
        Note over Ghost: taken back, the reason said
    else placed
        Sim-->>Session: the map's change, a new slot
        Note over Ghost: the map's views draw it
    end
```

The ghost in a Godot node: each tile green or red under the pointer, the last answer drawn while the next waits, a
left click placing it, the building placed drawn until the sim answers and taken back, saying why, when it refuses:

[!code-csharp[](../../Snippets/Kit/Commands/PlaceBuilding.cs#Node)]

## In the console

For trying it by hand, the building by its key, then the tile:

```text
can_place warehouse 30 30
place_building warehouse 30 30
```

`can_place` is the [CanPlace](../queries/can-place.md) query, sending nothing: a tile a line, each with its status,
`30,31 Blocked`. `place_building` sends the order: `ran` once its tick has run, or `rejected:` and the reason's name.

## Design notes

- Buildings placed in play, their footprints' tiles: decisions 497, 498 and 503; the building's entity standing at
  its point, decision 508; its construction, decision 510.
- The placement checked by the sim's own rule before the order, the command's answer winning: decision 506, amended,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302),
  [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280);
  asked of the sim since decision 517, amended, [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383); each
  tile's status, [#281](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/281).
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
