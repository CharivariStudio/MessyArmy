# The session and the snapshot

A [SimSession](xref:Loum.Presentation.SimSession) is a presenter's link to one running sim. Once a frame, it runs the
ticks the frame's time holds, then builds the [Snapshot](xref:Loum.Presentation.Snapshot), what there is to draw.
Every view reads the snapshot and asks the sim what else it needs by query; none ever touches the sim.

## Start a session

A session is made from a sim with the game's systems added: Messy's comes from
[MessyGame.New](xref:Messy.Game.MessyGame.New*), with the baked data, a seed and the factions by their handles. The
session owns the sim from then on: dispose of the session, never the sim. Its first snapshot is built at once, of
the sim's current tick, so there is something to draw before the first step.

Outside Godot, a game loop does the rest: a [TickClock](xref:Loum.Presentation.TickClock) at the session's
[TickLength](xref:Loum.Presentation.SimSession.TickLength) turns each frame's time into ticks, the session runs them,
then the views read the snapshot.

[!code-csharp[](../Snippets/Session.cs#StartAndStep)]

In Godot, the kit's [SimHost](xref:Loum.GodotKit.SimHost) does all of this
([Getting started](getting-started.md)). Use the session from the thread that made it, the engine's main thread.

## A frame

With the sim on the presenter's thread, the default, each frame the clock says how many ticks are due: 0 on most
frames, between two ticks or while paused, and 5 at most, a slower frame dropping the rest. The session runs them,
builds the snapshot once, and answers the asks still waiting. The views then read the snapshot, and ask what they
need. In Godot:

```mermaid
sequenceDiagram
    participant Host as SimHost
    participant Session as SimSession
    participant Sim as The sim
    participant Views as The views

    Note over Host: _Process, first of all nodes
    Host->>Host: its clock: 0 to 5 ticks due
    Host->>Session: Step(ticks)
    alt no tick due
        Session->>Session: change lists emptied
    else one tick or more
        Session->>Sim: the ticks
        Session->>Session: Snapshot.Build
    end
    Session->>Session: the asks still waiting answered
    Host->>Host: console answered
    Note over Views: _Process, after the host
    Views->>Session: the snapshot, the map's facts
    Views->>Session: queries, the map's tiles again where it changed
    Views->>Host: Alpha
```

- **The host's clock**, a [TickClock](xref:Loum.Presentation.TickClock), turns the frame's time into the ticks due:
  none while paused, 5 at most.
- **The session's step** runs them, the commands sent since the last tick first in the next, then builds the snapshot
  once: each channel copied with the slots that changed, the jobs started and ended, the map's changes. With no tick
  due, it only empties the change lists, the values kept.
- **The asks still waiting**, where answers come a frame late, are answered right after, and those of the frame
  before let go ([Asking the sim](asking-the-sim.md)).
- **The console's sim commands** whose tick has run are answered by the host then.
- **The views** read the snapshot in their own `_Process`, ask what else they need, the map's tiles again where the
  snapshot says it changed, and read the host's [Alpha](xref:Loum.GodotKit.SimHost.Alpha), how far the frame is
  between the last two ticks.

Inside a step of one tick or more, each value's previous one is kept for interpolation, that of the tick before the
last:

```mermaid
sequenceDiagram
    participant Session as SimSession
    participant Sim as The sim
    participant Snapshot

    loop each tick but the last
        Session->>Sim: a tick
    end
    opt more than one tick
        Session->>Snapshot: the values kept, as previous
    end
    Session->>Sim: the last tick
    Session->>Snapshot: Build, the map's changes among it
    Session->>Session: the asks still waiting answered
```

Every frame steps, a frame with no tick included: the change lists are then emptied, so a view reading them each
frame never sees a frame before's changes again. Read the snapshot after the frame's last step: a second step in one
frame replaces the first's changes with its own.

With the sim on a thread of its own, the frame is the same for the views, but the sim ticks on its own clock: see
[The sim on a worker thread](#the-sim-on-a-worker-thread).

## Read the snapshot

Each entity the snapshot has seen has a **slot**, a number from 0 below [Count](xref:Loum.Presentation.Snapshot.Count),
kept for the whole session: a removed entity keeps its slot, whose channels then hold no value. A view sizes its
arrays by `Count`. A command names an entity by its id instead, [IdOf](xref:Loum.Presentation.Snapshot.IdOf*) its
slot.

The values come in **channels**, a [Channel&lt;T&gt;](xref:Loum.Presentation.Channel`1) each: one value per slot,
[Has](xref:Loum.Presentation.Channel`1.Has*) when the entity holds one,
[Current](xref:Loum.Presentation.Channel`1.Current*) and [Previous](xref:Loum.Presentation.Channel`1.Previous*) its
values at the last tick and the one before, and [Changed](xref:Loum.Presentation.Channel`1.Changed), the slots whose
value changed since the snapshot before, so a view updates only those.

- **A component of the game's**, a unit's position say: [Component&lt;T&gt;()](xref:Loum.Presentation.Snapshot.Component*).
  Ask once and keep it: it's the same channel every frame.

  [!code-csharp[](../Snippets/SnapshotChannels.cs#Positions)]

- **What each entity was made from**: [Templates](xref:Loum.Presentation.Snapshot.Templates), a data entry by its
  number in the session's [Looks](xref:Loum.Presentation.SimSession.Looks), which gives the entry above it (a unit
  type's faction) and its look's colors.
- **The jobs**: [Jobs(layer)](xref:Loum.Presentation.Snapshot.Jobs*), each unit's job on a layer, its kind and its
  target's slot; [ActiveLayer](xref:Loum.Presentation.Snapshot.ActiveLayer*), the job a unit is doing now, -1 for
  none; [JobsStarted](xref:Loum.Presentation.Snapshot.JobsStarted) and
  [JobsEnded](xref:Loum.Presentation.Snapshot.JobsEnded), the moments of the frame's ticks, for a sound or a log line.
  A job's kind and its look come from the session's `Looks`, `JobKind(Jobs.Build)` and `JobLook(kind)`.

  [!code-csharp[](../Snippets/SnapshotChannels.cs#Jobs)]

- **The named traits** the data gives each unit, for a UI's filters: [Traits](xref:Loum.Presentation.Snapshot.Traits),
  `Of(Traits.Builder)` once, then `Has(slot, trait)`.

  [!code-csharp[](../Snippets/SnapshotChannels.cs#Traits)]

- **The game's time**: [Time](xref:Loum.Presentation.Snapshot.Time), that of the tick the snapshot was built after.
- **The map's changes**: [Map](xref:Loum.Presentation.Snapshot.Map), the frame's moments, a terrain edited or an
  object placed or taken off, and the count of every change, which tells a view when to ask the map again. What can't
  change about the map is the session's [Map](xref:Loum.Presentation.SimSession.Map), read once; its tiles and objects
  are asked ([The map and the isometric view](map-and-isometric-view.md)).
- **The commands it ran**: [Ran](xref:Loum.Presentation.Snapshot.Ran), the numbers of the player's commands the sim
  ran in the frame's ticks, refused or not; those still to run are the session's
  [Pending&lt;T&gt;](xref:Loum.Presentation.SimSession.Pending*) ([Instant feedback without
  rollback](instant-feedback.md)).
- **The commands it refused**: [Rejections](xref:Loum.Presentation.Snapshot.Rejections), the player's commands the
  sim rejected in the frame's ticks ([Commands and rejections](commands-and-rejections.md)).

## The sim on a worker thread

A session runs its sim on the thread that made it unless told otherwise. Given
[SimThread.Worker](xref:Loum.Presentation.SimThread), `new SimSession(game.Sim, thread: SimThread.Worker)`, it runs
the sim on a thread of its own instead, which ticks on its own clock at the data's rate: a frame never waits for a
tick, and a tick never waits for a frame. In Godot, set the host's [Thread](xref:Loum.GodotKit.SimHost.Thread) in the
inspector, or start the game with `-- --worker`.

**When to choose it**: when a tick takes a good part of a frame, a large map's say, so that the game would stutter
each time a frame runs one. While a tick takes a small part of a frame, the default is simpler and draws a frame
sooner. A view needs no change either way: it reads the snapshot, sends its commands and asks its queries as it does
on one thread.

```mermaid
sequenceDiagram
    participant Host as SimHost
    participant Session as SimSession
    participant Worker as Sim worker
    participant Views as The views

    Note over Worker: its own clock: tick 41 due
    Worker->>Worker: the commands kept for 41 first, then tick 41
    Worker->>Session: snapshot 41 published, with when 41 was due
    Note over Host: frame n, its _Process first of all nodes
    Host->>Session: Step(0), or the console's step's ticks
    Session->>Session: takes the newest: snapshot 41, the answers given
    Session->>Session: Alpha, from when 41 was due
    Host->>Host: console answered
    Note over Views: their _Process, after the host
    Views->>Session: read snapshot 41 and Alpha
    Views->>Session: Send(command): reaches the worker at once
    Views->>Session: ask a query: Waiting
    Worker->>Worker: the command kept for its next tick, 42
    Worker->>Worker: the asks answered at tick 41
    Note over Host: frame n+1, no tick published since
    Host->>Session: Step(0)
    Session->>Session: change lists emptied, the answers taken
    Views->>Session: still snapshot 41, the answers Ready
    Note over Views: an answer may be a tick past the picture
```

What changes for a view:

- **The picture is a frame later.** The step takes the newest snapshot the worker has published, with the change
  lists and moments of every tick since the frame before: none is lost, none shown twice. The worker may already be
  running the next tick, so the snapshot shows the sim as it was, never as it is.
- **The alpha is the session's**, [SimSession.Alpha](xref:Loum.Presentation.SimSession.Alpha), from when the worker's
  clock had the snapshot's tick due; in Godot the host's [Alpha](xref:Loum.GodotKit.SimHost.Alpha) gives it. Draw
  between a value's previous and current as before: the motion stays smooth while a tick takes less than a frame,
  and holds at the current values while a longer tick runs, never jumping back.
- **A channel taken after the start comes empty**, and a later frame fills it, every entity holding the value in its
  first change list: the worker opens it at its next tick. Take the channels a view needs as the game starts, as
  Messy's host does, and they're filled at once.
- **A unit born and gone between two frames** may take a slot that never holds a value, where the sim on the
  presenter's thread would give it none. Size the arrays by [Count](xref:Loum.Presentation.Snapshot.Count) as before,
  and skip a slot whose channels don't [Has](xref:Loum.Presentation.Channel`1.Has*) it.
- **Commands** reach the worker as they're sent, and run on its next tick: read their answers by the number `Send`
  returned ([Commands and rejections](commands-and-rejections.md#the-sim-on-a-worker-thread)).
- **Answers** come by a later frame, the next one unless a tick runs longer than a frame
  ([Asking the sim](asking-the-sim.md#when-the-answer-comes)).
- **A pause** is an order to the worker, [SimSession.Paused](xref:Loum.Presentation.SimSession.Paused): the host's
  `pause` sets it, and the console's `step` asks the worker for its ticks ([The console](console.md)). `Step(ticks)`
  returns the step's number: [HasRun](xref:Loum.Presentation.SimSession.HasRun*) says when the snapshot shows those
  ticks run, whatever the worker's clock ran before the pause reached it. With the sim on the presenter's thread it's
  true as the step returns, so the same code answers a step in both. A step that throws
  [CommandCallbackException](xref:Loum.Presentation.CommandCallbackException) has asked its ticks all the same: its
  number is then [LastStep](xref:Loum.Presentation.SimSession.LastStep).

[!code-csharp[](../Snippets/Session.cs#StepAnswered)]

Disposing of the session stops the worker, waiting for the tick it's in to end, then frees the sim: leaving the game
scene leaves no thread behind.

## The session's life

```mermaid
flowchart TD
    made(["new SimSession(sim)"]) --> running["Running: Step, Send"]
    running -->|"Restart(next): another game, the same session"| running
    running -->|"a step throws"| failed["Failed"]
    failed -->|"Dispose()"| disposed(["Disposed"])
    running -->|"Dispose()"| disposed
```

A new session builds its first snapshot and reads the map's fixed facts. Each frame it steps once, and commands are
sent between two steps. Disposing of it frees the snapshot, then the sim. A step throws when its sim faulted or its
map changed in a way its snapshot can't say; a session that failed refuses every step after: the kit's host then quits
the game, saying why. A sim whose map another session already shows is refused, and left to that session: one session
sees a sim's map at a time. A new game, a loaded one or a reloaded one is another sim in the same session: a restart.

## A restart

[Restart](xref:Loum.Presentation.SimSession.Restart*) orders another game in the running one's place, in the same
session. Its argument makes the new sim, given the running one: a new game ignores it, a load reads a save
(`Sim.Load`), a reload reads the running sim (`old.Reload(data, addSystems)`). It's an order, as a command is: carried
out between two ticks, on the sim's thread, by the next step, before its ticks. While the sim runs on a worker, the
frames go on drawing the game before until the new one is built; a load at a million units takes a second or so.

```mermaid
sequenceDiagram
    participant Pres as Presenter's thread
    participant Sim as Sim's thread
    participant Old as Old sim
    participant New as New sim

    Pres->>Sim: Restart(next), in the frame's orders
    Sim->>Sim: between two ticks
    Sim->>New: next(old): new game, load or reload
    alt refused
        Sim->>Pres: LastRestart = why, nothing else changed
    else a new sim
        Sim->>Old: door closed, channel sources and answers freed
        Sim->>Old: disposed, on its thread
        Sim->>New: moved here if built elsewhere
        Sim->>New: Loum's answers added, door opened
        Sim->>Sim: facts and looks read again
        Sim->>Sim: every channel re-sourced on the new world
        Sim->>Sim: relay emptied, numbers read again
        Sim->>Sim: asks waiting dropped, ticks still due dropped
        Sim->>Sim: snapshot built, Restarted
        Sim->>Pres: published
    end
    Pres->>Pres: at the take: Map and Looks replaced
    Pres->>Pres: views see Restarted, ask the map again
```

What a view keeps, and what changes under it:

- **The same objects**: the session, the snapshot and every channel a view took. Each now reads the new game; nothing
  needs taking again.
- **The slots**: every unit of the game before is in each channel's change list in the first frame of the new one, with
  no value from then on ([Has](xref:Loum.Presentation.Channel`1.Has*) false). The new game's entities take slots after
  them, as a first snapshot lists them. A slot is never given twice, so a view's arrays by slot stay right; an old
  slot's id is `default`, so an order naming it is refused rather than run on a new unit.
- **The map's facts and the looks**: [Map](xref:Loum.Presentation.SimSession.Map) and
  [Looks](xref:Loum.Presentation.SimSession.Looks) are new objects from the frame whose snapshot says
  [Restarted](xref:Loum.Presentation.Snapshot.Restarted), never mid-frame. A view that keeps what it read of them
  compares the object, as Messy's map view does, and reads them again.
- **The map's changes**: the snapshot's [Map.Edits](xref:Loum.Presentation.SnapshotMap.Edits) moves past its changes,
  so a view that asks the map again when it did asks the new map with no new code.
- **What else a view keeps**, a selection, an order under way, a ghost: dropped when
  [Restarted](xref:Loum.Presentation.Snapshot.Restarted) is true, for that one frame.

What goes with the game before: the commands sent and not yet run, those waiting for an input delay among them, and
any sent while [Restarting](xref:Loum.Presentation.SimSession.Restarting) is true; the answers still to come, their
handles neither waiting nor ready, so a view asks again; the ticks the clock still owed; and the console's lines still
waiting, which fail saying `the game restarted`. The numbers [Send](xref:Loum.Presentation.SimSession.Send*) returns go
on from the new sim's.

A refused restart, a broken save or one of another build, changes nothing: the game before runs on, and
[LastRestart](xref:Loum.Presentation.SimSession.LastRestart) says why, as the command line says it. Several restarts
ordered before the next step run in order.

[!code-csharp[](../Snippets/Session.cs#Restart)]

In Godot, the console's `restart [seed]` orders a new game ([The console](console.md)).

## Dev builds only

A dev build's session answers a debug view's questions, queries absent from a release build so that a release
presenter can't depend on them ([Asking the sim](asking-the-sim.md#dev-builds-only)): the waypoints a unit will walk
through, what each tile costs a kind of movement, how the map is cut up for route searches and a unit's route over it.
Ask them sparingly: most are a search.

## Design notes

- The snapshot and the presentation events: "Output: events and the snapshot" and "Reading the snapshot" in
  [Docs/Architecture.md](https://forgejo.nchomelab.ovh/ncadmin/Messy/src/branch/master/Docs/Architecture.md);
  [#104](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/104).
- The map reaching the presenter as data: decision 506, [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302);
  its fixed facts read once, its tiles and objects asked, its changes moments of the snapshot: decision 517, amended,
  [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383).
- The jobs in the snapshot: decisions 512 and 513; their layers, [#326](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/326).
- The rejections in the snapshot: decision 515, [#349](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/349),
  built in [#350](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/350).
- A restart, the session kept and the slots never given twice: decisions B3-1 to B3-3 of
  [#403](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/403), under decision 517.
- The sim on a worker thread, mode B of decision 517 amended (milestone
  [#386](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/386)): the snapshot published tick by tick into three
  buffers, [#401](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/401); the worker on its own clock, the alpha from
  when each tick was due, [#402](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/402)'s decision B2-1; in Godot
  behind the host's `Thread`, off by default, and `--worker`, `--delay-answers` changing nothing there,
  [#404](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/404)'s decisions B4-1 and B4-2. The sim's passes split over
  the same threads in either mode, half the cores, 2 to 4, the rest left to rendering and the system: decision 187.
- The debug views' questions: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); the map's pieces,
  decision 434.
