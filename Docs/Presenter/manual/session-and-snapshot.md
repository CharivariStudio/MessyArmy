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

Each frame, the clock says how many ticks are due: 0 on most frames, between two ticks or while paused, and 5 at most,
a slower frame dropping the rest. The session runs them, builds the snapshot once, and answers the asks still waiting.
The views then read the snapshot, and ask what they need. In Godot:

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
- **The commands it refused**: [Rejections](xref:Loum.Presentation.Snapshot.Rejections), the player's commands the
  sim rejected in the frame's ticks ([Commands and rejections](commands-and-rejections.md)).

## The session's life

```mermaid
flowchart TD
    made(["new SimSession(sim)"]) --> running["Running: Step, Send"]
    running -->|"a step throws"| failed["Failed"]
    failed -->|"Dispose()"| disposed(["Disposed"])
    running -->|"Dispose()"| disposed
```

A new session builds its first snapshot and reads the map's fixed facts. Each frame it steps once, and commands are
sent between two steps. Disposing of it frees the snapshot, then the sim. A step throws when its sim faulted or its
map changed in a way its snapshot can't say; a session that failed refuses every step after: the kit's host then quits
the game, saying why. A sim whose map another session already shows is refused, and left to that session: one session
sees a sim's map at a time. A loaded or reloaded game is another sim, so another session: its views read its facts and
ask its map anew.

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
- The debug views' questions: [#111](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/111); the map's pieces,
  decision 434.
