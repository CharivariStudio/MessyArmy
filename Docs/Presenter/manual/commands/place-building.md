# PlaceBuilding

[PlaceBuilding](xref:Messy.Game.Commands.PlaceBuilding) places a building on the map: the player's build order, a
click on the map with a building chosen. A presenter shows a ghost of the building under the pointer first, checked on
the client by the rule the sim runs, and sends the order on the click.

## What it does

The order runs at the start of the next tick.

- **The building.** It stands with its footprint's centre tile on the tile named, the lower middle one for an even
  size. Every tile it covers must be on the map, buildable, and free of trees, boulders and other buildings.
- **A site.** From that tick it's a site for builders to build ([AssignBuilder](assign-builder.md)), or built at once
  when it takes no work.
- **The units.** Walkers whose way it cuts go round it, and units standing on it are moved off.
- **The presenter.** The snapshot built after that tick has it among the map's changes, and the session's
  [map](xref:Loum.Presentation.SimSession.Map) among its objects, [Placed](xref:Loum.Presentation.ClientMap.Placed);
  and it has a slot of its own, its [Position](xref:Messy.Game.Position) the centre of its centre tile, holding a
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
[Snapshot.Rejected](xref:Loum.Presentation.Snapshot.Rejected*) says whether it was refused, and why. A refused
building is taken back; one that stands is the map's from then on.

[!code-csharp[](../../Snippets/Commands/PlaceBuilding.cs#Answer)]

## Its refusals

A refused placement comes back with a [PlaceRefusal](xref:Messy.Game.Commands.PlaceRefusal), whose page says when
each happens and which is told when several apply, and changes nothing. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/PlaceBuilding.cs#Refusals)]

## Predicting it on the client: the ghost

Whether a building may stand on a tile is a rule the presenter runs too, on its own copy of the map:
[Placement.Check](xref:Messy.Game.Commands.Placement.Check*) is the one the sim runs on the order's tick. A ghost
checks it every frame, at no cost: it allocates nothing.

- **Its ground**, an [IPlacementGround](xref:Messy.Game.Commands.IPlacementGround) over the session's
  [ClientMap](xref:Loum.Presentation.ClientMap). Messy's presenter has one, `ClientGround`, which matches the map's
  terrains to the rules' by name; its `BuildingPlacement` holds it with the rules, one for each session, and answers
  with `CanPlace(building, x, y)`.
- **Its rules**, the data's: [PlacementRules.Of(data)](xref:Messy.Game.PlacementRules.Of*).
- **Its answer**, a [PlaceAnswer](xref:Messy.Game.Commands.PlaceAnswer), made once and filled again by each check: its
  [Refusal](xref:Messy.Game.Commands.PlaceAnswer.Refusal), none when the building may stand there, and its
  [Tiles](xref:Messy.Game.Commands.PlaceAnswer.Tiles), every tile the building would cover with its own
  [TileStatus](xref:Messy.Game.Commands.TileStatus), so the ghost shows which tile is wrong.

A click the check refuses sends nothing: the sim would refuse it too. The sim's answer still wins over the ghost's:
another order run before it on the same tick, a building or an edit of the map, may change the ground under it.

```mermaid
sequenceDiagram
    participant Ghost as The ghost
    participant Rule as BuildingPlacement
    participant Session as SimSession
    participant Sim as The sim

    loop every frame
        Ghost->>Rule: CanPlace(building, x, y)
        Rule-->>Ghost: each tile's status
    end
    Note over Ghost: a click, the check passed
    Ghost->>Session: Send(PlaceBuilding)
    Session-->>Ghost: its number
    Session->>Sim: the next tick, commands first
    Sim->>Sim: the same check, on its map
    alt refused
        Sim-->>Session: rejected, and why
        Ghost->>Session: Snapshot.Rejected(number)
        Note over Ghost: taken back, the reason said
    else placed
        Sim-->>Session: the map's change, a new slot
        Note over Ghost: the map view draws it
    end
```

The ghost in a Godot node: each tile green or red under the pointer, a left click placing it, the building placed
drawn until the sim answers and taken back, saying why, when it refuses:

[!code-csharp[](../../Snippets/Kit/Commands/PlaceBuilding.cs#Node)]

## In the console

For trying it by hand, the building by its key, then the tile:

```text
can_place warehouse 30 30
place_building warehouse 30 30
```

`can_place` asks the client's check, sending nothing: `yes`, or `no:` and the reason a placement there would be
refused for, `no: Blocked`. `place_building` sends the order: `ran` once its tick has run, or `rejected:` and the
reason's name.

## Design notes

- Buildings placed in play, their footprints' tiles: decisions 497, 498 and 503; the building's entity standing at
  its point, decision 508; its construction, decision 510.
- The placement checked on the client by the sim's own rule, the command's answer winning: decision 506, amended,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302); `can_place`,
  [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280); each tile's status,
  [#281](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/281).
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
