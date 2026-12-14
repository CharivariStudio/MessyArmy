# RemoveBuilding

[RemoveBuilding](xref:Messy.Game.Commands.RemoveBuilding) takes a building off the map, a site still to build or one
built: a demolish tool's click, or a site's "cancel" button.

## What it does

The order runs at the start of the next tick.

- **The building.** Its entity is gone and its tiles are free again; the map's routes are edited over them, as a
  placement edits them.
- **Its builders.** A unit building it drops its job and stops where it is.
- **Just placed.** A building placed on that same tick isn't one yet: it stands only once the tick's commands have
  run, so a removal sent with its placement is refused.
- **The presenter.** The snapshot built after that tick has it taken off among the map's changes, and the session's
  [map](xref:Loum.Presentation.SimSession.Map) without it; its slot stays, holding no value any more.

## Making it

`new RemoveBuilding(building)`, the building by its id: the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*), for the building's slot.

A building has a slot in the snapshot as a unit has. To find the one under a click: the session's map lists the
objects placed on it, [Placed](xref:Loum.Presentation.ClientMap.Placed), each with the tiles its footprint covers,
[Footprint](xref:Loum.Presentation.ClientMap.Footprint*); a building's entity stands at that same point, the centre of
its centre tile, its [Position](xref:Messy.Game.Position). A tree or a boulder has no slot, and a unit holds a
[Mobile](xref:Messy.Game.Mobile), so the slot standing at an object's point that doesn't walk is the building's.

[!code-csharp[](../../Snippets/Commands/RemoveBuilding.cs#Make)]

## Sending it and reading its answer

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) returns the order's number. In the frame whose step ran the
order's tick, [Snapshot.Rejected](xref:Loum.Presentation.Snapshot.Rejected*) says whether it was refused, and why;
once that tick has run, an order that wasn't refused ran.

[!code-csharp[](../../Snippets/Commands/RemoveBuilding.cs#Answer)]

### In a Godot node

A demolish tool: a left click on a building removes it, and a refusal is said on screen.

[!code-csharp[](../../Snippets/Kit/Commands/RemoveBuilding.cs#Node)]

## Its refusals

A refused removal comes back with a [RemoveRefusal](xref:Messy.Game.Commands.RemoveRefusal), whose page says when each
happens, and changes nothing. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/RemoveBuilding.cs#Refusals)]

## In the console

For trying it by hand, the building by its id, the number the sim gave it:

```text
remove_building 42
```

The console answers `ran` once its tick has run, or `rejected:` and the reason's name, `rejected: NoSuchBuilding`.

## Design notes

- The removal, the mirror of a placement: [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280); its
  builders' jobs cancelled, decision 513.
- The map that can't be edited, read from a file: decision 490.
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
