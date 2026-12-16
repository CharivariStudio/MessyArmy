# Scenes and the loading screen

The game's screens, the main menu, the game, a HUD, a pause menu, a loading screen, are a set of scenes, each loaded
and unloaded by its key, in the background, while the game renders on. A loading screen is a scene of the game's own,
shown around a wait and told its progress.

## The scene service

A node takes the kit's [ISceneService](xref:Loum.Presentation.Scenes.ISceneService) by [`[Inject]`](services.md):

- [Preload](xref:Loum.Presentation.Scenes.ISceneService.Preload*) loads a scene without showing it; a later `Load`
  or `Switch` of it takes the load over, finished or not.
- [Load](xref:Loum.Presentation.Scenes.ISceneService.Load*) shows a scene in a layer, loading it first if it isn't
  yet; false when it can't load, or that key is loaded or loading already, said in Godot's output.
- [Unload](xref:Loum.Presentation.Scenes.ISceneService.Unload*) removes it, or drops it while it's still loading.
- [Switch](xref:Loum.Presentation.Scenes.ISceneService.Switch*) replaces scenes with others, all or none, at one
  frame: from the main menu to the game, say.
- [TryGet](xref:Loum.Presentation.Scenes.ISceneService.TryGet*) gives a shown scene's root node, to reach a screen it
  loaded: a loading screen's bar, a HUD.
- [Loaded](xref:Loum.Presentation.Scenes.ISceneService.Loaded) lists the scenes shown, in the order they were asked
  for.

[!code-csharp[](../Snippets/Kit/Scenes.cs#Overlay)]

A scene goes into one of two layers ([SceneLayer](xref:Loum.Presentation.Scenes.SceneLayer)): `World` follows the
game's camera, `Overlay` is fixed on screen, over the world. Each scene sits in a node of its own in its layer, added
when it's asked for, so the scenes stack in the order they were asked for, whenever each arrives. Every call starts at
once, beside the others: await one before the next to order them. A scene that can't load is said in the output, and
changes nothing; a key that names no scene, or a switch naming a scene twice, throws.

## The keys

A key, a [SceneKey](xref:Loum.Presentation.Scenes.SceneKey), names a scene by its path: `res://`, or `uid://`, which
survives the scene's moving (the FileSystem dock's Copy UID). The kit's own is
[KitScenes.Console](xref:Loum.GodotKit.KitScenes.Console), the console's view. Messy's are in `MessyScenes`
(`MessyArmy/Scripts/Main/MessyScenes.cs`), internal to the game's assembly:

| Key | The scene | Where it goes |
|---|---|---|
| `MessyScenes.Loading` | `Loading.tscn`, the loading screen, the transition: a bar over everything | an overlay, loaded once by the Bootstrap, kept for the whole game |
| `MessyScenes.MainMenu` | `MainMenu.tscn`: Play, Quit | an overlay, until Play |
| `MessyScenes.Game` | `Main.tscn`: the map, its units, its overlays | the world, loaded by Play |

A new scene of the game's is a new key there, beside the others.

## The game's start: the Bootstrap

The project's main scene is `Bootstrap.tscn`. Its node shows the loading screen, prepares the menu, the console and
the sounds behind it, shows the console and the menu, hides the loading screen and frees itself.

```mermaid
sequenceDiagram
    participant Boot as Bootstrap
    participant Scenes as ISceneService
    participant Screen as LoadingScreen
    participant Sounds as ISoundPlayer

    Note over Boot: _Ready
    Boot->>Scenes: Load(Loading)
    Boot->>Screen: Open()
    par at once
        Boot->>Scenes: Preload(MainMenu)
    and
        Boot->>Scenes: Preload(Console)
    and
        Boot->>Sounds: Preload()
    end
    Boot->>Sounds: Missing(Sounds.All)
    Boot->>Scenes: Load(Console)
    Boot->>Scenes: Load(MainMenu)
    Boot->>Screen: Close()
    Boot->>Boot: QueueFree()
```

- **The loading screen**, `MessyScenes.Loading`, is loaded first as an overlay, reached with `TryGet` and opened. It
  stays for the whole game, hidden between waits.
- **One bar, three parts**, each asked before the first load starts so the bar never goes back: the menu's preload,
  the sounds' preload, and the menu shown. The console's preload runs beside them, too small to count.
- **Each missing sound**, a key of `Sounds.All` the banks lack, is said as a warning.
- **The console**, `KitScenes.Console`, and **the main menu**, `MessyScenes.MainMenu`, are loaded as overlays, the
  console for the whole game.
- **The screen is closed** whatever happened, and the Bootstrap frees itself. The menu, once shown, preloads the game
  behind it.

A failure along the way is said in the output, and the screen is hidden all the same, so the console beneath it
shows it. The scenes live under the scene service's own nodes, not the Bootstrap's.

## A switch, with its progress

The main menu preloads the game as soon as it's shown, so Play finds it ready, or partly. Play opens the loading
screen, switches to the game, the menu unloaded at the same frame, and closes the screen.

[!code-csharp[](../Snippets/Kit/Scenes.cs#PreloadAndSwitch)]

```mermaid
sequenceDiagram
    participant Menu as Play
    participant Screen as LoadingScreen
    participant Scenes as ISceneService
    participant Loader as Godot's loader

    Menu->>Screen: Open()
    Menu->>Scenes: Switch(Game, MainMenu, screen)
    alt preloaded
        Scenes->>Scenes: that load taken over
    else not yet
        Scenes->>Loader: load it
        loop once a frame
            Scenes->>Screen: Report(progress)
        end
    end
    Scenes->>Scenes: next frame's start
    alt all loaded
        Scenes-->>Menu: true, game shown, menu gone
    else one failed
        Scenes-->>Menu: false, nothing changed
    end
    Menu->>Screen: Close()
```

- **The screen**, the Bootstrap's, is reached with `TryGet` and opened, its bar empty.
- **The switch** takes each new scene's place in its layer at once, in the order given. A scene preloaded is taken
  over, finished or not; any other loads on Godot's loader threads, its progress reported once a frame. Several
  scenes' progress is averaged into one.
- **At the next frame's start**, when every scene loaded, the game is shown and the menu unloaded at the same frame,
  and the switch answers true. When one couldn't load, the new ones are freed, the old ones kept as they were, and it
  answers false, said in the output.
- **The screen is closed** either way.

A switch only reports its progress: the loading screen is the caller's, a scene loaded before and bound to the
switch's progress, kept and shown around it, or unloaded with the old scenes. A report can come after the switch is
done: a screen bound to it ignores one once it's gone, and empties its bar when it's opened for the next wait.

## Messy's loading screen

`LoadingScreen` (`MessyArmy/Scripts/Main/LoadingScreen.cs`, the root of `Loading.tscn`) is a `CanvasLayer` over everything,
the console included, and an `IProgress<float>`: it is the progress it shows. `Open()` shows it, its bar empty;
`Close()` hides it until the next wait; `Report(value)` fills the bar. Whoever waits on a load opens it, passes it as
that load's or switch's progress, then closes it. To fill one bar from several loads,
[SharedProgress](xref:Loum.Presentation.SharedProgress) gives each its part, every part asked before the first load starts, so the bar never goes back.

## The game's scripts, loaded first

The scene service loads scenes on Godot's loader threads. Before the first one, it loads every C# script of the game
on the main thread: GodotSharp fills a cache, with no lock, the first time a script of each native base loads, and two
loader threads filling it at once corrupt it. A game adding scripts needs nothing more: they're found by their
`[ScriptPath]`, and the game says at its start when one can't load. One thing it can't cover: a Godot object of a type
with no script path (a generic class), made while a scene loads, by a `Resource` script's constructor. Such a
constructor makes none.

## Design notes

- The scenes as a set, `Load`, `Unload` and a `Switch` with a transition scene: decision 483,
  [#244](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/244).
- The Bootstrap, the loading screen kept for the whole game, preloading: decision 480; the console loaded at the start
  and Play switching to the game, [#227](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/227).
- The scripts warmed up before the loader threads: [#240](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/240).
- The scenes' smoke run, which checks this sequence: [#246](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/246).
