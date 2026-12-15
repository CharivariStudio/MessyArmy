# Instant feedback without rollback

A game on Loum runs its sim the same way on every machine, from the same commands: each command runs on its own tick,
the next one, or a few later with an [input delay](commands-and-rejections.md#the-input-delay). The sim never runs an
order early, and never guesses one and corrects it after: there's no rollback. So a right click can't move the unit in
the frame it's made.

The screen can still answer at once. The session keeps every order it sent that the sim hasn't run yet: a view draws
them, a flag where a unit was sent, a building's outline where it was placed, from the frame of the click until the
frame the order runs. Then the snapshot shows what the sim made of it, and the view draws that instead. This is how
real-time strategy games hide their input delay.

## The orders still to run

[SimSession.Pending&lt;T&gt;](xref:Loum.Presentation.SimSession.Pending*) lists the orders of one kind the session sent
that haven't run yet, in the order sent: `session.Pending<MoveUnit>()`. Each is a
[PendingCommand&lt;T&gt;](xref:Loum.Presentation.PendingCommand`1):

- [Sequence](xref:Loum.Presentation.PendingCommand`1.Sequence), the number `Send` returned;
- [RunsOn](xref:Loum.Presentation.PendingCommand`1.RunsOn), the tick it runs on;
- [Command](xref:Loum.Presentation.PendingCommand`1.Command), the order as sent, so a view reads its target from it:
  a move's point, a building's key and tile.

The list is the session's own: reading it allocates nothing, and it lasts until the next step or send. Read it each
frame, after the step, and draw what it holds.

[!code-csharp[](../Snippets/Commands/MoveUnit.cs#Pending)]

## When it ran: Snapshot.Ran

An order leaves the list in the frame its tick runs, whether the sim took it or refused it. That frame's
[Snapshot.Ran](xref:Loum.Presentation.Snapshot.Ran) lists its number, and when the sim refused it, the same
snapshot's [Rejections](xref:Loum.Presentation.Snapshot.Rejections) say why: a view takes its flag down, and says the
reason where there is one. `Ran` is the answer to "has my order run", whatever way the sim runs and whatever the input
delay: never work out the tick an order runs on as you send it.

[!code-csharp[](../Snippets/Commands/MoveUnit.cs#Answer)]

`Ran` is empty after a frame that ran no tick, and a second step in a frame leaves only its own, as the change lists
do: read it after the frame's last step.

```mermaid
sequenceDiagram
    participant Player
    participant View as A view
    participant Session as SimSession
    participant Sim as The sim

    Player->>View: a right click
    View->>Session: Send(MoveUnit)
    Session-->>View: its number, 41
    View->>Session: Pending of MoveUnit
    Session-->>View: 41, its point, the tick it runs on
    View->>View: a flag drawn at the point, this frame
    Note over Session,Sim: a frame or more: the input delay, or the sim's worker taking it
    Session->>Sim: the order's tick, its commands first
    alt taken
        Sim->>Sim: the unit sets off once its route is found
    else refused
        Sim-->>Session: 41 rejected, Unreachable
    end
    Session->>Session: the snapshot of that tick
    View->>Session: Snapshot.Ran, 41 in it, and Pending, 41 gone
    alt taken
        View->>View: the flag taken down, the unit drawn walking
    else refused
        View->>View: the flag taken down, Unreachable said where it stood
    end
```

## Called back with its outcome

The code that sends an order can instead be called back with what became of it, with nothing kept between frames:
[SimSession.Send(command, onDone)](xref:Loum.Presentation.SimSession.Send*), or, allocating nothing, with a state and
a static lambda, `session.Send(order, this, static (view, outcome) => view.Answered(outcome))`. The callback gets a
[CommandOutcome](xref:Loum.Presentation.CommandOutcome), its
[How](xref:Loum.Presentation.CommandOutcome.How) one of three:

- `Ran`, on its [Tick](xref:Loum.Presentation.CommandOutcome.Tick);
- `Refused`, its [Refusal](xref:Loum.Presentation.CommandOutcome.Refusal) why, read typed with
  [Is(out reason)](xref:Loum.Presentation.CommandOutcome.Is*);
- `Dropped`: a new game, a load or a reload replaced the game before a frame showed the outcome. Mostly it never
  ran; with the sim on a worker it may have run in that game's last ticks, which no frame showed. Either way that
  game is gone: take back what was drawn for it.

It's the same signal as `Ran` and the rejections, read from the same place: the session calls it at the end of the
[Step](xref:Loum.Presentation.SimSession.Step*) whose snapshot shows the outcome, once that snapshot is whole, on the
presenter's thread, the step's callbacks in the orders' order. So the callback reads the frame it's about.

- A callback may send and ask; it may not step the session: `Step` from a callback throws.
- When one throws, the step calls its other callbacks all the same, then throws a
  [CommandCallbackException](xref:Loum.Presentation.CommandCallbackException): the first callback's exception
  inside it, its command's [Sequence](xref:Loum.Presentation.CommandCallbackException.Sequence), and how many threw.
  It's told apart from the sim's faults, a tick's, the worker's or a query handler's answering the step, which
  keep throwing as themselves, first: a callback's exception is a view's bug, the step whole, so log it and step on.
  In Godot, the kit's host does that, with `GD.PushError`, and the game runs on; a fault of the sim still stops it.
  Without a host, catch it around `Step`:

  [!code-csharp[](../Snippets/Session.cs#CallbackFailed)]

  Two things are not said: a step that also has a fault of the sim throws that fault alone, the callbacks'
  failures dropped, the game stopping on it anyway; and of several callbacks that threw in one step, only the first's
  exception is kept, the others counted. What a callback does itself is its own: an ask the sim answers at once, or a
  dispose of the session, throwing inside a callback, is that callback's failure.
- Messy refuses its orders on their tick. A game that refuses one some ticks after it ran has it called back `Ran`;
  its rejection comes later, in that frame's `Rejections`.
- A session disposed before an order's outcome calls nothing back, even when a callback disposed it: the step's
  callbacks after that one aren't called.

The polling way, beside it:

[!code-csharp[](../Snippets/Commands/PlaceBuilding.cs#Answer)]

The same with a callback:

[!code-csharp[](../Snippets/Commands/PlaceBuilding.cs#Callback)]

In Godot, a node may be freed before its order's outcome comes: a menu closed, a scene left. The kit's
[SendFor](xref:Loum.GodotKit.NodeSends.SendFor*) gives the node to its callback and skips the callback once the node
is freed:

[!code-csharp[](../Snippets/Kit/Callbacks.cs#SendFor)]

## The tick it runs on

With the sim on the presenter's thread, an order's tick is known as it's sent: the next one, plus the input delay.
With the sim on a worker ([The sim on a worker thread](session-and-snapshot.md#the-sim-on-a-worker-thread)), the
worker sets it as it takes the order, which it does as it's sent or as the tick it's running ends, and the first
snapshot it publishes after says it: [RunsOn](xref:Loum.Presentation.PendingCommand`1.RunsOn) is 0 until then. With no
input delay that snapshot is the one of the tick the order runs on, so `RunsOn` stays 0 for as long as the order is
pending; with a delay it's known a tick or so after the send. A view that shows a countdown shows none while it's 0;
one that only draws the order needs nothing of it.

## A promise, not the game

A pending order is what the player asked for, not what the sim will do:

- **It may be refused.** A building's outline drawn where it was placed is taken back when the sim refuses it, the
  ground having changed under it since the ghost was asked, say. Draw pending orders apart from what the snapshot
  shows, fainter or outlined, so the player never takes one for the game.
- **The flag is the order, not where the unit stops.** The sim moves a point a unit can't stand on to the nearest one
  it can, and a point no route reaches is refused: the unit's route, and its position, are the sim's answer.
- **A restart drops them.** The orders sent to a game a new game, a load or a reload replaced never run: they leave
  the list with that game, in the frame whose snapshot says
  [Restarted](xref:Loum.Presentation.Snapshot.Restarted), and none is listed in `Ran`: on that frame, drop what you
  keep of an order of the game before, as the building's ghost does.

The snapshot always wins: once an order has run, draw what the snapshot holds, never the order.

## In a Godot node

A right click sends the selected unit, a flag drawn where it goes from the frame of the click, and the refusal said
when the sim refuses it. Messy's game draws its move flags the same way, in `MoveFlags`, a red cross with the reason's
name left a moment where a refused order's flag stood; and a building's ghost keeps its tiles drawn until its
placement runs ([PlaceBuilding](commands/place-building.md)).

An order sent and run in the same frame, a click in a frame whose clock gives a tick with no input delay, is never
pending when the views read: the step that runs it comes before them. A view that only draws pending orders needs
nothing more; one that answers each order it sends, as the node below does, keeps the number `Send` returned and
reads `Ran` and `Rejected` for it. Messy's units view tells its move flags of each move it sends, so a refused one
gets its cross even then.

[!code-csharp[](../Snippets/Kit/Commands/MoveUnit.cs#Node)]

## Design notes

- Lockstep without rollback, the rollback measured and dropped: decision 517 as amended,
  [#379](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/379),
  [#387](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/387).
- The pending orders, typed per kind, a refused one leaving with its rejection in the same frame, and `Snapshot.Ran`
  as the answer to "has my order run", every mode alike: [#407](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/407).
  An order leaves the list when the snapshot's last command taken (#402) reaches its number; its tick, with the sim on
  a worker, comes in the published snapshot after the worker took it.
- The callback on `Send`, decided by the user on #407: two overloads beside `Send`, one with a state for static
  lambdas; called at the end of the step whose snapshot shows the outcome, the same signal as `Ran`; a throwing
  callback leaving the others called; the kit's `SendFor` skipping a freed node. Then the user's decision on #407: a
  throwing callback is a `CommandCallbackException`, logged by the kit's host and the game run on, the sim's faults
  thrown first and fatal.
- A goal on a blocked sub-tile moved: decision 454.
