# MoveUnit

[MoveUnit](xref:Messy.Game.MoveUnit) sends a unit walking to a point of the map, by the cheapest route there. It's the
player's move order: in Messy, a right click on the ground with a unit selected.

## What it does

The order runs at the start of the next tick.

- **The point.** A point the unit can't stand on, water or a tree's trunk, is moved to the nearest one it can.
- **The unit.** The order replaces what the unit was doing, a build among them. It sets off a few ticks later, once
  its route is found, and stops exactly on the point.
- **A busy unit.** A unit seeing to a need finishes that first, then walks. If the order can't be followed by then,
  it's dropped, and no rejection says so.
- **Several orders.** Of a unit's orders run on the same tick, the last one sent is followed; the others are replaced,
  not refused.

The unit's move is a job: [Snapshot.JobsStarted](xref:Loum.Presentation.Snapshot.JobsStarted) has it start, and
[Snapshot.JobsEnded](xref:Loum.Presentation.Snapshot.JobsEnded) has it end `Completed` once the walk is over: on the
point, or where its way ended when an edit of the map has cut it since.

## Making it

`new MoveUnit(unit, to)`:

- **`unit`**, the unit's id: the snapshot's [IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*), for the unit the
  player selected, kept by its slot.
- **`to`**, a [Position](xref:Messy.Game.Position) in milli-tiles, a thousand to a tile. From a click, the projection's
  [ScreenToMilliTiles](xref:Loum.Presentation.Isometric.ScreenToMilliTiles*), in the map's pixels; from tiles,
  [Space.MilliTiles](xref:Loum.Presentation.Space.MilliTiles*).

[!code-csharp[](../../Snippets/Commands/MoveUnit.cs#Make)]

A click is floored once to its milli-tile, on the machine that clicked: every machine then runs the same order.

## Sending it and reading its answer

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) returns the order's number. In the frame whose step ran its
tick, [Snapshot.Ran](xref:Loum.Presentation.Snapshot.Ran) lists that number, whichever way the sim runs and whatever
the input delay; Messy answers an order on the tick it runs, so in that same frame
[Snapshot.Rejected](xref:Loum.Presentation.Snapshot.Rejected*) says whether it was refused, and why. An order that ran
and wasn't refused sets the unit off.

[!code-csharp[](../../Snippets/Commands/MoveUnit.cs#Answer)]

Read the answer every frame, after the frame's step: the next step's snapshot holds only its own.

Until its tick runs, the order is pending, in
[SimSession.Pending&lt;MoveUnit&gt;](xref:Loum.Presentation.SimSession.Pending*): a flag drawn where it goes shows the
click was taken at once, though the unit sets off a tick or more later ([Instant feedback without
rollback](../instant-feedback.md)). The flag is the order, not where the unit will stop: a point on a blocked sub-tile
is moved by the sim, and the unit's route says where it goes.

[!code-csharp[](../../Snippets/Commands/MoveUnit.cs#Pending)]

### In a Godot node

A right click sends the unit selected in Messy's units view, a flag drawn where it goes until the order runs, and a
refusal is said on screen. It takes the units view's own right click over, so it sits after the units view in the
scene: Godot hands unhandled input to the last node first.

[!code-csharp[](../../Snippets/Kit/Commands/MoveUnit.cs#Node)]

## Its refusals

A refused order comes back with a [MoveRefusal](xref:Messy.Game.MoveRefusal), whose page says when each happens. The
unit walks on as it was, though a refusal for the unit itself has still ended what it was doing, as the last order
given. What a game might tell the player for each:

[!code-csharp[](../../Snippets/Kit/Commands/MoveUnit.cs#Refusals)]

## In the console

For trying it by hand, the unit by its id, the number the sim gave it, and the point in tiles:

```text
move_unit 3 40,30.5
```

The console answers `ran` once its tick has run, or `rejected:` and the reason's name, `rejected: Unreachable`.

## Design notes

- The command and its envelope: decision 374. The point moved to the nearest one the unit can stand on: decision 440.
- The route searched on the path workers, the first waypoint a few ticks later: decision 415. `Unreachable`: decision
  425.
- A move as a job, replacing the unit's task and waiting under a need: decision 513.
- The page: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
- The answer by `Snapshot.Ran`, the flag from the pending orders: decision 517 amended,
  [#407](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/407).
