# Asking the sim

A view sometimes needs to know what the snapshot doesn't carry: who works on a site, say. It asks the sim a
question, a **query**, and reads the answer when it comes. Asking changes nothing in the sim, and the question never
leaves the machine: it isn't sent to the other players, nor kept in a save or a replay.

The presenter has three ways to the sim, and no other:

- **Commands** change it, at a coming tick ([Commands and rejections](commands-and-rejections.md)).
- **The snapshot** says what to draw, every frame ([The session and the snapshot](session-and-snapshot.md)).
- **Queries** answer a question, when a view asks one.

## Ask a query

Each query has a method of its own on the session: `session.CrewOf(target)`, `session.At(x, y)`. Loum's are in the
`Loum` namespace and the game's in its sim assembly's, so a presenter's file adds `using Loum;` to ask Loum's and
`using Messy.Game;` to ask Messy's. A query names an entity by its id, the snapshot's
[IdOf](xref:Loum.Presentation.Snapshot.IdOf*) its slot.

A game's query methods are written into the presenter's own project as it builds, from the queries of the sim
assemblies it references: a project that asks them references the presentation generator,
`Loum/Tools/Loum.Presentation.Generators`, as Messy's does for its console commands.

A method is named after its query's type, so each query a presenter sees takes a type name of its own: one named like
a member of the session (`Step`), like Loum's (`CrewOf`) or like another query of any assembly the presenter
references gets no method, and the build says which to rename (LOUM1513, LOUM1514). A query answers one
`IQuery<T>`, and a struct is a command or a query, never both (LOUM1515, LOUM1610 and LOUM1611).

The method returns a [QueryHandle](xref:Loum.Presentation.QueryHandle`1), and its answer comes by it:

- [TryGet(out answer)](xref:Loum.Presentation.QueryHandle`1.TryGet*) gives the answer once it's
  [Ready](xref:Loum.Presentation.QueryHandle`1.Ready), and is false while it's
  [Waiting](xref:Loum.Presentation.QueryHandle`1.Waiting);
- the answer, a [QueryAnswer](xref:Loum.Presentation.QueryAnswer`1), is a list of items, none or several, read with
  `foreach`: a question of one value answers with one item, or none for "nothing there";
- its [Tick](xref:Loum.Presentation.QueryAnswer`1.Tick) says which tick it was taken at.

A view asks in the frame it needs the answer, and keeps the handle while it waits:

[!code-csharp[](../Snippets/Queries/CrewOf.cs#Ask)]

## When the answer comes

The answer is **ready in the frame it's asked, or by a later one**, depending on where the sim runs:

- **On the presenter's thread**, the default, the sim answers between two frames' steps, so every answer is ready at
  once.
- **On a thread of its own** ([The sim on a worker thread](session-and-snapshot.md#the-sim-on-a-worker-thread)), the
  sim answers between its ticks, and the step after the ask takes the answer: it's ready the next frame, unless a tick
  runs longer than a frame, which leaves it waiting a frame or so more.

Every view handles "not yet", so none changes with the way the sim runs: it keeps what it shows until the answer is
ready.

On a worker, an answer reads the sim at the tick the worker is at as it answers, which may be a tick past the
snapshot the frame draws, or, while the frame takes a newer snapshot than the answer saw, a tick before it. Where that
matters, compare the answer's [Tick](xref:Loum.Presentation.QueryAnswer`1.Tick) with the snapshot's
[Time](xref:Loum.Presentation.Snapshot.Time): a site's crew asked as a unit joins it may not list the unit the picture
already shows at work, until the next answer.

In a dev build, [SimSession.DelayAnswers](xref:Loum.Presentation.SimSession.DelayAnswers) makes every answer come a
frame late with the sim on the presenter's thread, to try that path there; with the sim on a worker it changes nothing,
the answers coming late already:

```csharp
session.DelayAnswers = true; // every view's "not yet" runs
```

### Test a view's "not yet"

- **In the game:** start it with `-- --delay-answers` after Godot's own arguments, `./godot --path MessyArmy --
  --delay-answers`, and the kit's `SimHost` turns the delay on as the game starts. Each view that asks must keep what
  it shows for a frame, then draw the answer.
- **With the sim on a worker:** `-- --worker`, every answer comes late as it does there, the path a release build
  takes too.
- **In the smoke run:** `./godot --headless --path MessyArmy res://Scenes/Main.tscn -- --smoke --delay-answers` runs
  every check with the answers late, on the smoke run's own seed as the plain run, and must pass as the plain run
  does; `-- --smoke --worker` runs them all with the sim on a worker. A view that asks is checked by every run.
- **In a test:** set `DelayAnswers` on the test's session, and step once between the ask and the answer.

A release build has no delay, and ignores `--delay-answers`; it takes `--worker`.

An answer **lasts until the session's next step**: the step lets it go, and its items with it. Ask again in each frame
the answer is needed; a handle kept past the step is neither waiting nor ready, and its `TryGet` throws. Copy what a
view keeps longer.

Asking allocates nothing once each query's buffers have grown, so a view may ask every frame.

## A query's way

```mermaid
sequenceDiagram
    participant View as A view
    participant Session as SimSession
    participant Sim as The sim
    participant System as The system that knows

    View->>Session: CrewOf(site)
    alt the sim on the view's thread
        Session->>Sim: the question, between two ticks
        Sim->>System: Answer, read-only
        System-->>Session: the items, at its tick
        Session-->>View: a handle, Ready
    else a sim answering by the next frame
        Session-->>View: a handle, Waiting
        View->>Session: Step, the next frame
        Session->>Sim: the question, after the frame's ticks
        Sim->>System: Answer, read-only
        System-->>Session: the items, at its tick
    end
    View->>Session: TryGet, in the frame it's Ready
    Session-->>View: the answer, until the next Step
```

- **Asked**: the session hands the question to the sim, now or after the frame's ticks.
- **Answered**: the system that already knows the answer gives it, read-only, from the sim as its last tick left it.
- **Read**: the view reads it in the frame it's ready, and asks again in a later frame.

## The queries

Each has a page of its own: what it asks, how to ask it and read its answer, and how to try it in the console.

| Query | What it asks | Its answer, an item per |
|---|---|---|
| [TilesOf](queries/tiles-of.md) | each tile's terrain, the whole map's grid | a `byte`: a tile's terrain, row by row |
| [PlacedOf](queries/placed-of.md) | every object standing on the map: trees, boulders, buildings | [MapPlacement](xref:Loum.Presentation.MapPlacement): an object |
| [At](queries/at.md) | what stands on a tile: its terrain, a tree, a building | [OnTile](xref:Messy.Game.Commands.OnTile): the tile, once |
| [CanPlace](queries/can-place.md) | whether a building may stand on a tile, a ghost's question | [PlaceTile](xref:Messy.Game.Commands.PlaceTile): a tile it would cover |
| [CrewOf](queries/crew-of.md) | who works on a target, a site's builders say | [CrewMember](xref:Loum.Presentation.CrewMember): a unit's job on it |
| [EntryOf](queries/entry-of.md) | which entry of the data an entity was made from | [MadeFrom](xref:Loum.Presentation.MadeFrom): its template, once |

### Dev builds only

A debug view's queries, Loum's own, exist in a dev build alone, so that a release presenter can't depend on them. The
map views keep their answers past the frame in what Loum gives for it,
[MapStructure](xref:Loum.Presentation.MapStructure), [MapChain](xref:Loum.Presentation.MapChain) and
[MapCosts](xref:Loum.Presentation.MapCosts), each filled by its `Read`.

| Query | What it asks | Its answer, an item per |
|---|---|---|
| [RouteOf](queries/route-of.md) | the waypoints a unit will walk through | [RoutePoint](xref:Loum.Presentation.RoutePoint): a waypoint |
| [CostsOf](queries/costs-of.md) | what each tile costs a route kind | [TileCost](xref:Loum.Presentation.TileCost): a tile |
| [PiecesOf](queries/pieces-of.md) | how the map is cut into pieces for route searches | [MapLeaf](xref:Loum.Presentation.MapLeaf): a tile or sub-tile |
| [PortalsOf](queries/portals-of.md) | the steps between the pieces | [MapPortal](xref:Loum.Presentation.MapPortal): a portal |
| [ChainOf](queries/chain-of.md) | a unit's route over the pieces | [ChainPoint](xref:Loum.Presentation.ChainPoint): a turn |
| [ReachOf](queries/reach-of.md) | which pieces a unit can reach | `bool`: a piece |
| [BoxOf](queries/box-of.md) | the box a unit's short route was searched in | [MapBox](xref:Loum.Presentation.MapBox): the box, or none |

## In the console

A query typed in the console says its answer, an item a line, at once or after the next step:

```text
crew_of 42
2 at tick 120:
unit 7, layer 1, active
unit 9, layer 1, paused
```

A console takes Loum's queries when it's given Loum's catalogue beside the game's, as Messy's console is
([The console](console.md)).

## Design notes

- The three paths, and a query answered read-only by the system that knows: decision 517,
  [#379](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/379), built in
  [#380](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/380).
- One API for every way the sim runs, the answer ready by the next frame, and the dev delay: decision 517.
- Answers with the sim on a worker, given between its ticks and taken by the step after, a tick or so off the picture:
  [#402](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/402)'s decision B2-2; `--delay-answers` changing nothing
  there, [#404](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/404)'s decision B4-2.
- Read-only, enforced: a handler that writes, spawns, assigns, walks, publishes or draws doesn't build (LOUM2007 to
  LOUM2009).
- A page per query, kept complete by a test, as commands' are.
- The first game queries, `At` and `EntryOf`, a game's query methods written in its presenter's project, and Loum's
  catalogue in Messy's console: [#382](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/382).
- The session's special calls for the debug views, `Route`, `Structure`, `Chain` and `Costs`, become dev-only queries:
  decision 517, built in [#381](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/381).
- A query's method name refused where it's taken anywhere the presenter sees, rather than written under a qualified
  name, so every method reads as its query: [#390](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/390).
- The map asked, its tiles and objects, what can't change about it read once, and a building's ghost asked of the sim:
  decision 517, amended, [#383](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/383).
