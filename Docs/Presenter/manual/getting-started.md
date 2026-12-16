# Getting started: a game on screen

This page puts the sim in a Godot scene and draws its units: a host node that runs the game, and a view that reads
what there is to draw. The pages after it take each part further.

## A client of the sim

The presenter is a client of the sim, as a game's client is of its server. It never holds the sim's objects, not
even to read them:

- **State comes as data**, through a [SimSession](xref:Loum.Presentation.SimSession): the
  [Snapshot](xref:Loum.Presentation.Snapshot) of the units and the map's changes after each frame's ticks, what can't
  change about the map, [MapFacts](xref:Loum.Presentation.MapFacts), and the looks of the data's entries, both read
  once, and the answers to its queries, the map's tiles and objects among them.
- **Changes go as commands**, sent with [SimSession.Send](xref:Loum.Presentation.SimSession.Send*): a
  [MoveUnit](xref:Messy.Game.MoveUnit), a [PlaceBuilding](xref:Messy.Game.Commands.PlaceBuilding). The sim runs each
  at its tick, or rejects it with a reason the presenter shows (a
  [MoveRefusal](xref:Messy.Game.MoveRefusal), a [PlaceRefusal](xref:Messy.Game.Commands.PlaceRefusal)).
- **The data's entries are named by handles**, generated from the game's data in
  [Messy.Content](xref:Messy.Content): `Factions.Goblin`, `Buildings.Warehouse`, never a string.

The build holds the line: the presenter's projects are compiled with a ban list that refuses the sim's own
namespaces (`Loum.Core`, `Loum.Authoring`, `Loum.Ecs`) and the sim's map objects. A value of the sim's types may pass
through untouched, the `Sim` handed to a session or a unit's `SimId` put in a command, but none of their members can
be used.

What a presenter may reach, its surface against the sim's inside:

```mermaid
flowchart TD
    presenter["<b>The presenter</b><br/>the game's Godot project<br/><br/>views, menus, input<br/>the Godot kit, Loum.GodotKit<br/>the game's sounds, scenes and looks"]
    surface["<b>The presenter's surface</b><br/>this site's Scripting API<br/><br/>Loum.Presentation: the session, the snapshot,<br/>the client's map, the console, looks, scenes, audio<br/>Messy.Game's commands and their refusals,<br/>MessyGame.New, the placement and map rules<br/>Messy.Content: the data's handles<br/>Loum.Values: footprints and shapes"]
    sim["<b>The sim's inside</b><br/>banned to the presenter<br/><br/>Loum.Core: the Sim, its systems and ticks<br/>Loum.Ecs: the world's entities<br/>Loum.Authoring: the data's loader<br/>Messy.Game's systems and map"]

    presenter -->|"reads the state,<br/>sends the commands"| surface
    surface <-->|"the session: commands in,<br/>run at their tick; the snapshot,<br/>map changes and answers out"| sim

    classDef banned stroke-dasharray: 6 4
    class sim banned
```

## 1. A host that runs the game

The kit's [SimHost](xref:Loum.GodotKit.SimHost) is the node that holds the game's session. Derive it once, and make
the session in [Start](xref:Loum.GodotKit.SimHost.Start*): a new game from the baked data and a seed, its factions
named by their handles, on the host's [Thread](xref:Loum.GodotKit.SimHost.Thread).

[!code-csharp[](../Snippets/Kit/Host.cs#Host)]

From its `_Ready`, the host calls `Start`, sets its clock at the data's tick rate, and from then on runs the ticks
each frame's time holds, before every other node's `_Process`. A start or a tick that fails quits Godot with exit
code 1, the error in its output; [Running](xref:Loum.GodotKit.SimHost.Running) says whether the session runs. When
the host leaves the tree, it disposes of the session, and the session of the sim.

The sim runs on Godot's main thread unless the host's `Thread` says a worker, in the inspector or with `-- --worker`
on the command line: it then ticks on a thread of its own, and the views draw a frame later, the same way
([The sim on a worker thread](session-and-snapshot.md#the-sim-on-a-worker-thread)).

## 2. A view that reads the snapshot

A view is any node that reads the host's [Session](xref:Loum.GodotKit.SimHost.Session) in its own `_Process`, which
runs after the host's: the frame's ticks are then in the snapshot. Each unit has a slot, and each value of the game's
components a channel; the host's [Alpha](xref:Loum.GodotKit.SimHost.Alpha) says how far the frame is between the last
two ticks, so a unit drawn between its previous and current positions moves smoothly at any frame rate.

[!code-csharp[](../Snippets/Kit/Host.cs#View)]

The [Isometric](xref:Loum.Presentation.Isometric) projection turns the sim's tiles into the map's pixels:
[The map and the isometric view](map-and-isometric-view.md) says more.

## 3. Run it

Put the host in a scene, the view under it, and build the Godot project once: `dotnet build MessyArmy/MessyArmy.csproj`. Then
`./godot --path MessyArmy` opens the editor (F5 plays), and `./godot --path MessyArmy res://Scenes/Main.tscn` goes straight
into Messy's game scene. After Godot's own arguments, `-- --seed 7` picks the seed, and `-- --worker` runs the sim on
a thread of its own.

Messy's own host is `MessySimHost`, in `MessyArmy/Scripts/Main/MessySimHost.cs`, its game scene `Main.tscn`. The game itself
starts at `Bootstrap.tscn`, which shows the main menu; its Play switches to the game scene
([Scenes and the loading screen](scenes-and-loading-screen.md)).

## Profiling the game

The profiler is [Tracy](https://github.com/wolfpld/tracy). It sees the game in its profiling build alone, which is
optimised like the game that ships and keeps the names a dev build has. Godot always runs the game's Debug build, so a
tool puts the profiling build in its place for one run, then puts the Debug build back:

```sh
dotnet run --file Loum/Tools/Tracy/Tracy.cs        # Tracy's viewer, waiting for the game
dotnet run --file Messy/Tools/ProfileGame/ProfileGame.cs -- -- --path MessyArmy res://Scenes/Main.tscn
```

The arguments after the second `--` are Godot's, as `./godot` takes them, the game's own after a third:
`-- --worker` profiles the sim on a worker thread. The tool refuses to start while a Godot editor has the project open,
since that editor would load the profiling build too. With `--capture artifacts/tracy/game.tracy` in place of the
viewer, the run is recorded headless, each zone's count, mean, least and most in `game.csv` beside it:

```sh
dotnet run --file Messy/Tools/ProfileGame/ProfileGame.cs -- --capture artifacts/tracy/game.tracy -- \
    --headless --path MessyArmy res://Scenes/Main.tscn --max-fps 60 --quit-after 3600 -- --worker
```

Each frame shows as the host's zone, `MessySimHost._Process`, then a zone per view, named by its type and its method,
`UnitsView._Process`. With the sim on the presenter's thread, the frame's ticks and the snapshot built after them are
inside the host's zone. With the sim on a worker, the host's zone holds the snapshot taken from the worker, and the
ticks show on the worker's own thread, `Loum sim`:

```mermaid
flowchart LR
    subgraph A["The sim on Godot's main thread"]
        direction TB
        hostA["MessySimHost._Process"] --> tickA["Tick, its systems<br/>(the frame's ticks, 0 or more)"]
        tickA --> builtA["Snapshot built"]
        builtA --> viewsA["UnitsView._Process<br/>MapView._Process<br/>..."]
    end
    subgraph B["The sim on a worker thread"]
        direction TB
        hostB["MessySimHost._Process"] --> takenB["Snapshot taken"]
        takenB --> viewsB["UnitsView._Process<br/>MapView._Process<br/>..."]
        worker["Loum sim: Tick, its systems,<br/>Snapshot published"]
    end
```

A view of your own times its frame with [FrameProfile.Zone](xref:Loum.Presentation.FrameProfile.Zone*), first in the
method, held by a `using`; outside the profiling build it does nothing:

[!code-csharp[](../Snippets/Kit/Host.cs#ProfiledView)]

## Outside Godot

The kit is Godot's. Another engine holds a [SimSession](xref:Loum.Presentation.SimSession) itself, steps it once a
frame with a [TickClock](xref:Loum.Presentation.TickClock), and reads its snapshot after the step:
[The session and the snapshot](session-and-snapshot.md) shows how.

## Design notes

- The presenter as a client of the sim, its state reaching it as data: decision 506,
  [#302](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/302).
- The presenter's bans, `Loum/Tools/Loum.Analyzers/BannedSymbols.Godot.txt`: "Presenters" and "Presenter layers"
  in [Docs/Architecture.md](https://forgejo.nchomelab.ovh/ncadmin/Messy/src/branch/master/Docs/Architecture.md).
- The kit's first node, `SimHost`: [#104](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/104).
- The profiling build, `-c Profile`, and Tracy: decisions 369 to 373, the headless capture decision 493. The game's
  profiling run, the tool that swaps the build Godot loads, and the frame's zones:
  [#416](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/416).
- This site, its Manual and its Scripting API: decision 514,
  [#336](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/336).
