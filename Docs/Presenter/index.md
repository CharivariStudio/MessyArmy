# The presenter

A game made with Loum is two halves. The **sim** is the game itself: its world, its rules, its ticks, written once
and run the same on every machine. The **presenter** is what the player sees and touches: the map drawn, the units
moving, the sounds, the menus, the clicks turned into orders. Messy's presenter is a Godot project; another engine's
would be another presenter over the same sim.

This site is for the developer who writes a presenter: the **Manual** explains how its parts fit, a page per task,
and the **Scripting API** lists every type and member a presenter may use, and nothing else.

> [!TIP]
> **Coming: the Godot layer.** A simpler way to write the game in Godot, the sim an injected service and each unit and
> building a node, is planned. See it under [Proposals](https://outline.nchomelab.ovh/doc/about-proposals-gykYuHacbB),
> on the team's Outline, and comment there.

## The Manual

- [Getting started: a game on screen](manual/getting-started.md): the sim in a Godot scene, its units drawn, and
  what a presenter may reach.
- [The session and the snapshot](manual/session-and-snapshot.md): a frame, from the clock's ticks to the views.
- [Commands and rejections](manual/commands-and-rejections.md): the player's orders, and why one was refused.
- [The map and the isometric view](manual/map-and-isometric-view.md): the map's facts, its tiles and objects
  asked, and the projection between the sim's tiles and the screen.
- [Looks](manual/looks.md): what each entry of the data shows, set by the designer and the artist.
- [Scenes and the loading screen](manual/scenes-and-loading-screen.md): the game's screens, loaded in the background.
- [Audio](manual/audio.md): sounds and music by their keys.
- [Services by `[Inject]`](manual/services.md): how a node receives the presenter's services.
- [The console](manual/console.md): the in-game console, and adding a command to it.
- [Editor tools](manual/editor-tools.md): the kit's tools in Godot's editor, which write what the art says into the
  game's data.

## The Scripting API

- **The session and the snapshot**: [SimSession](xref:Loum.Presentation.SimSession) and
  [Snapshot](xref:Loum.Presentation.Snapshot), in [Loum.Presentation](xref:Loum.Presentation).
- **In Godot**: the kit's [SimHost](xref:Loum.GodotKit.SimHost), the node that starts a game's session and steps it
  every frame, and the rest of [Loum.GodotKit](xref:Loum.GodotKit).
- **The map on screen**: [Isometric](xref:Loum.Presentation.Isometric), the one conversion between the sim's tiles
  and the screen's pixels, [MapFacts](xref:Loum.Presentation.MapFacts), and the map's queries,
  [TilesOf](xref:Loum.Presentation.TilesOf) and [PlacedOf](xref:Loum.Presentation.PlacedOf).
- **Orders**: the commands in [Messy.Game](xref:Messy.Game) and [Messy.Game.Commands](xref:Messy.Game.Commands).
- **The console**: [Loum.Presentation.Console](xref:Loum.Presentation.Console) and the kit's
  [ConsoleView](xref:Loum.GodotKit.Console.ConsoleView).
- **The editor tools**: [Loum.GodotKit.Editor](xref:Loum.GodotKit.Editor), the kit's tools in Godot's editor.
