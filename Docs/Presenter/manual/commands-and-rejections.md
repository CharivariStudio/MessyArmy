# Commands and rejections

The presenter changes the game only by sending commands: a unit sent somewhere, a building placed, a tile's terrain
edited. The sim runs each at its tick, where it checks it again, and runs it or rejects it with a reason the
presenter can show.

## Send a command

[SimSession.Send](xref:Loum.Presentation.SimSession.Send*) sends one of the game's commands as the session's player.
It runs first in the next tick, before that tick's systems. A command names an entity by its id, the snapshot's
[IdOf](xref:Loum.Presentation.Snapshot.IdOf*) its slot, and a point in milli-tiles, a thousandth of a tile
([Space](xref:Loum.Presentation.Space)). `Send` returns the command's **sequence**, the number a rejection of it
names.

[!code-csharp[](../Snippets/Commands.cs#Send)]

Messy's commands, each with the reasons it may be refused. Each has a page of its own: what it does, how to make it,
send it and read its answer, what to tell the player of each refusal, and how to try it in the console.

| Command | What it does | Its refusals |
|---|---|---|
| [MoveUnit](commands/move-unit.md) | sends a unit to a point, by the cheapest route there | [MoveRefusal](xref:Messy.Game.MoveRefusal) |
| [PlaceBuilding](commands/place-building.md) | places a building, its footprint's centre on a tile | [PlaceRefusal](xref:Messy.Game.Commands.PlaceRefusal) |
| [AssignBuilder](commands/assign-builder.md) | sets a unit to build a site | [BuilderRefusal](xref:Messy.Game.Commands.BuilderRefusal) |
| [RemoveBuilding](commands/remove-building.md) | removes a building | [RemoveRefusal](xref:Messy.Game.Commands.RemoveRefusal) |
| [SetTerrain](commands/set-terrain.md) | turns a rectangle of tiles to a terrain | [TerrainRefusal](xref:Messy.Game.TerrainRefusal) |

A command that names a data entry takes it by its handle, through its `Of`:
`PlaceBuilding.Of(data, Buildings.Warehouse, 30, 30)`.

## The input delay

A session can run its commands a few ticks later than the next: its **input delay**, given when it starts,
`new SimSession(game.Sim, inputDelay: 3)`, and read back from
[SimSession.InputDelay](xref:Loum.Presentation.SimSession.InputDelay). It's 0 unless set, and then a command runs on
the next tick, as above. With 3, a command sent before tick 10 runs on tick 13, and the player sees the order taken
3 ticks, 150 ms at 20 ticks a second, after the click.

A game played over a network will need it: every machine runs the whole game on the same commands, so each command
must reach them all before its tick, and the delay is the time it has to get there. On one machine it lets you feel
what players would. Nothing else changes for the presenter:

- `Send` still returns the sequence at once, and the rejection still comes in the frame of the tick the command ran
  on: `Rejected` is false while it waits, however long.
- It's pending meanwhile, in [Pending&lt;T&gt;](xref:Loum.Presentation.SimSession.Pending*) with the tick it runs on,
  and `Ran` lists it in the frame that tick runs: what a view shows the player meanwhile is
  [Instant feedback without rollback](instant-feedback.md)'s.
- The commands for one tick run in the order each player sent them, player by player in a game of several, the same
  on every machine.
- The console says `ran` once the command's own tick has run, the delay counted.
- Until its tick, a command is the session's, not the game's, as it would be on its way over a network: a save taken
  meanwhile doesn't hold it, so a game saved within the delay of an order loses that order, and a loaded game starts
  with none waiting.

A headless run tries it the same way: `run --input-delay 3`. Underneath, the session sends through a
[CommandRelay](xref:Loum.Presentation.CommandRelay), the same path a game over a network will take; a presenter never
needs one of its own.

## A command's way

```mermaid
sequenceDiagram
    participant Presenter
    participant Session as SimSession
    participant Sim as The sim

    Presenter->>Session: Send(command)
    Session-->>Presenter: its sequence, 41
    Presenter->>Session: Step, a later frame
    Session->>Sim: the next tick, its commands first
    alt accepted
        Sim->>Sim: it runs
    else refused
        Sim-->>Session: 41 rejected, and why
    end
    Session->>Session: Snapshot.Build
    Presenter->>Session: Snapshot.Ran, 41 among them, and Snapshot.Rejections
    opt a game's option, not Messy's
        Sim-->>Session: 41 rejected some ticks later
        Presenter->>Session: a later frame's Rejections
    end
```

- **Sent**: the command is stamped with the next tick, or later with an input delay, and the session's player; `Send`
  returns its sequence.
- **Run**: in that tick the sim runs its commands first, in the order sent, and checks each again. A refused one
  changes nothing.
- **Answered**: the snapshot built after that step lists the commands that ran in its
  [Ran](xref:Loum.Presentation.Snapshot.Ran), refused or not, and the frame's rejections in its
  [Rejections](xref:Loum.Presentation.Snapshot.Rejections). A command in `Ran` and not in `Rejections` ran and was
  taken.

Until it runs, a command is **pending**: [SimSession.Pending&lt;T&gt;](xref:Loum.Presentation.SimSession.Pending*)
lists those of one kind, each with its number, the tick it runs on and the command as sent, so a view can draw the
order at once, a flag or a building's outline, before the sim takes it: [Instant feedback without
rollback](instant-feedback.md).

Messy refuses every command on its own tick: a move no route answers is rejected `Unreachable` at once, whether a
route exists being known when the order runs. Loum lets a game refuse a command some ticks later; that rejection then
comes in a later frame's list, by the same sequence.

## The sim on a worker thread

With the sim on a thread of its own ([The sim on a worker thread](session-and-snapshot.md#the-sim-on-a-worker-thread)),
`Send` hands the command to the worker at once, and the worker sets its tick as it takes it: its next tick, or
[InputDelay](xref:Loum.Presentation.SimSession.InputDelay) ticks after it. The presenter can't work that tick out as
it sends: the snapshot it draws is a tick or so behind the worker, so the tick after
[SimSession.Tick](xref:Loum.Presentation.SimSession.Tick) may be one the worker has run already, and the command runs
later than it says.

Read a command's answer by the number `Send` returned, never by a tick worked out at sending:
[Snapshot.Ran](xref:Loum.Presentation.Snapshot.Ran) lists it in the frame whose snapshot takes the tick it ran on, and
[Rejected](xref:Loum.Presentation.Snapshot.Rejected*) is true in that frame when the sim refused it, whichever way
the sim runs and whatever the input delay. The console says `ran` or `rejected:` by that number too.

## Read the rejections

Each frame, after the frame's last step, [Snapshot.Rejections](xref:Loum.Presentation.Snapshot.Rejections) lists the
session player's commands the sim refused during the frame's ticks, in the order it refused them; another player's
never show. It's empty after a frame that ran no tick. Each is a [Rejection](xref:Loum.Presentation.Rejection):

- [Sequence](xref:Loum.Presentation.Rejection.Sequence), the number `Send` returned, which pairs it with its order;
- [Refusal](xref:Loum.Presentation.Rejection.Refusal), why, in the command's own terms, a
  [CommandRefusal](xref:Loum.Presentation.CommandRefusal): equal for the same reason of the same kind of command, so it
  keys a table of messages, its [Value](xref:Loum.Presentation.CommandRefusal.Value) the reason as a number;
- [Name](xref:Loum.Presentation.Rejection.Name), the reason's name in the command's refusal enum (`Unreachable`), for a
  log line, the console or a message table: showing any rejection is one loop, and no code per command;
- [Is(out reason)](xref:Loum.Presentation.Rejection.Is*), the reason typed: `rejection.Is(out MoveRefusal why)` is
  true with the reason for a `MoveUnit`'s rejection, false for another command's, so a command needing a reaction of
  its own is an `if` in that one loop;
- its `ToString()`, `"41: Unreachable"`, for a log line.

The code that sent an order asks for its answer directly, with no loop:
[Rejected(sequence, out reason)](xref:Loum.Presentation.Snapshot.Rejected*), `snapshot.Rejected(order, out
PlaceRefusal why)`, true in the frame its order was refused, false while it waits for its tick or once it ran. Any
number of readers may read the list: the console is one, a building's ghost another.

[!code-csharp[](../Snippets/Commands.cs#Rejection)]

`Name` is empty when the session doesn't know the command, when the command declares no refusal enum, or when the
reason isn't one of its members. The session knows the commands it sent itself, its last 1024: for one sent before a
save was loaded, or sent to the sim another way, `Is` is false whatever the enum.

A command the presenter knows will be refused needn't be sent: Messy asks the sim whether a building may stand
where the pointer is, [CanPlace](queries/can-place.md), the same rule the sim runs on the order's tick, over its own
map. The console's `can_place` is that query. The sim's answer still wins: a ghost drawn as placed is taken back
when its `PlaceBuilding` is rejected ([PlaceBuilding](commands/place-building.md)).

In the console, a sim command typed waits for its tick, then says `ran`, or `rejected:` and its reason by name
([The console](console.md)).

## Taking a unit off its job

Loum has a command of its own, `Unassign`, which ends a unit's job. A presenter can't send it: it's Loum's, in
`Loum.Core`, which a presenter may not use. A console takes it, as `unassign`, when it's given Loum's catalogue beside
the game's, as Messy's console is.

In Messy, the player takes a unit off its job by giving it another order: a [MoveUnit](commands/move-unit.md) or an
[AssignBuilder](commands/assign-builder.md) replaces what the unit was doing, the job it replaces ending `Replaced`.

## Design notes

- The command envelope (tick, player, sequence) and the first command, `MoveUnit`: decision 374.
- The rejections in the snapshot, any number of readers, each refusal typed by its command's enum: decision 515 and
  its amendment, [#349](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/349), built in
  [#350](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/350).
- The placement checked before the order, the command's answer winning: decision 506,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302),
  [#280](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/280);
  asked of the sim, decision 517 amended, [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383).
- A move's route searched on the path workers, its first waypoint later: decision 415; `Unreachable`, decision 425.
- Loum's `Unassign`, its own command: decision 512. A way for a presenter to send it, for a "stop working" button, is
  an open point of [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374), for a decision.
- A page per command, kept complete by a test: [#374](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/374).
- Lockstep, the relay and the input delay: decision 517, [#379](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/379),
  built in [#384](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/384).
- The sim on a worker, a command numbered as it's sent and given its tick as the worker takes it, the console judging
  by the number: decision 517 amended, mode B, [#402](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/402), in Godot
  [#404](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/404); its milestone,
  [#386](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/386).
- `Snapshot.Ran` and the pending commands, the answer to "has my command run" in every mode: decision 517 amended,
  [#407](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/407).
