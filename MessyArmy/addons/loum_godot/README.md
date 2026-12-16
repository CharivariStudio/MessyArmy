# Loum's Godot kit

The kit puts a game made with Loum in Godot. Its runtime side is the nodes and services a game's presenter uses:
`SimHost`, the node that runs the game's session and steps it every frame; the scene service; the looks' service;
the console's view; `ScreenPoints` and `FootprintNode`. Its editor side, `Editor/`, is the tools an artist or a
designer runs in Godot's editor, which write what the art says into the game's data. Both use only
`Loum.Presentation` (the presenter profile's bans hold here too): the kit never loads or writes the data itself.

How to use it is the presenter's Manual, in `Docs/Presenter/manual/`, with the Scripting API beside it: master's site
is at https://messy-docs.nchomelab.ovh/, or build it with `dotnet docfx Docs/Presenter/docfx.json --serve` from the
repo's root, after a build of the Godot project.

- Getting started, a host and a view: `manual/getting-started.md`.
- Giving a node a service, `[Inject]`, and a scene's services: `manual/services.md`.
- Loading scenes in the background, the loading screen: `manual/scenes-and-loading-screen.md`.
- Reading the looks: `manual/looks.md`.
- The in-game console, and adding a command: `manual/console.md`.
- The editor tools, and writing one: `manual/editor-tools.md`.
