# The presenter

A game made with Loum is two halves. The **sim** is the game itself: its world, its rules, its ticks, written once
and run the same on every machine. The **presenter** is what the player sees and touches: the map drawn, the units
moving, the sounds, the menus, the clicks turned into orders. Messy's presenter is a Godot project; another engine's
would be another presenter over the same sim.

This site is for the developer who writes a presenter: the Manual explains how its parts fit, and the Scripting API
lists every type and member a presenter may use, and nothing else.

## A client of the sim

The presenter is a client of the sim, as a game's client is of its server. It never holds the sim's objects, not
even to read them:

- **State comes as data**, through a [SimSession](xref:Loum.Presentation.SimSession): the
  [Snapshot](xref:Loum.Presentation.Snapshot) of the units after each frame's ticks, the session's copy of the map,
  [ClientMap](xref:Loum.Presentation.ClientMap), kept up to date by the snapshot's changes, the looks of the data's
  entries, and the answers to its queries.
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
flowchart LR
    presenter["<b>The presenter</b><br/>the game's Godot project<br/><br/>views, menus, input<br/>the Godot kit, Loum.GodotKit<br/>the game's sounds, scenes and looks"]
    surface["<b>The presenter's surface</b><br/>this site's Scripting API<br/><br/>Loum.Presentation: the session, the snapshot,<br/>the client's map, the console, looks, scenes, audio<br/>Messy.Game's commands and their refusals,<br/>MessyGame.New, the placement and map rules<br/>Messy.Content: the data's handles<br/>Loum.Values: footprints and shapes"]
    sim["<b>The sim's inside</b><br/>banned to the presenter<br/><br/>Loum.Core: the Sim, its systems and ticks<br/>Loum.Ecs: the world's entities<br/>Loum.Authoring: the data's loader<br/>Messy.Game's systems and map"]

    presenter -->|"reads the state,<br/>sends the commands"| surface
    surface <-->|"the session: commands in,<br/>run at their tick; the snapshot,<br/>map changes and answers out"| sim

    classDef banned stroke-dasharray: 6 4
    class sim banned
```

## Where to start

- **The session and the snapshot**: [SimSession](xref:Loum.Presentation.SimSession) and
  [Snapshot](xref:Loum.Presentation.Snapshot), in [Loum.Presentation](xref:Loum.Presentation).
- **In Godot**: the kit's [SimHost](xref:Loum.GodotKit.SimHost), the node that starts a game's session and steps it
  every frame, and the rest of [Loum.GodotKit](xref:Loum.GodotKit).
- **The map on screen**: [Isometric](xref:Loum.Presentation.Isometric), the one conversion between the sim's tiles
  and the screen's pixels, and [ClientMap](xref:Loum.Presentation.ClientMap).
- **Orders**: the commands in [Messy.Game](xref:Messy.Game) and [Messy.Game.Commands](xref:Messy.Game.Commands).
- **The console**: [Loum.Presentation.Console](xref:Loum.Presentation.Console) and the kit's
  [ConsoleView](xref:Loum.GodotKit.Console.ConsoleView).
- **The editor tools**: [Loum.GodotKit.Editor](xref:Loum.GodotKit.Editor), the kit's tools in Godot's editor.
