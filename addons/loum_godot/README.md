# Loum's Godot kit

The kit's nodes (`SimHost`, `ScreenPoints`, `FootprintNode`) are the runtime side: a game's presenter derives them
(see "Presenter layers" in `Docs/Architecture.md`). `Editor/` is the editor side: tools an artist
or a designer runs in Godot's editor, which write what the art says into the game's data. Both use
only `Loum.Presentation` (the presenter profile's bans hold here too): the kit never loads or
writes the data itself.

## Giving a node a service

A node receives the presenter's client services (audio, settings, resources…) by marking members `[Inject]`
(decision 477); nothing else:

```csharp
public partial class Door : Node2D
{
    [Inject] internal IAudio Audio { get; set; } = null!;          // a property or a field
    [Inject("ui")] internal ISounds? UiSounds;                       // a tagged binding
    [Inject] internal void Receive(ISettings settings) { /* ... */ } // a method, its parameters filled

    public override void _Ready() => Audio.Play("creak");            // filled before _Ready, from the constructor on
}
```

The services are bound in the game's composition (Messy: `Messy/Presenter/Composition.cs`), a Pure.DI setup:
`.Bind().As(Singleton).To<GodotAudio>()`, and so on. The kit adds the rest (`Injection.cs`, a global setup), and
Loum.Godot.Generators writes the node's constructor, which Godot calls. The class is `partial`, as Godot already
asks. If it needs its own parameterless constructor, it declares it `public partial Door();` (the generator writes
it), or writes it and calls `InjectDependencies()`. Not with `[Export]` on the same member (Godot sets exports after
the constructor), not in a `[Tool]` node (the editor would construct it): both are build errors, as each other rule.
A subclass of an injected node needs nothing of its own: its base's constructor fills it, its own members too.
An injected member is `internal` or `public`, with a `set` as visible (Pure.DI fills nothing else; LOUM1409 says
so). To keep a service private, assign it from an injected method:

```csharp
private IAudio _audio = null!;

[Inject] internal void Inject(IAudio audio) => _audio = audio;
```
A service that needs nodes (players, scene containers) is never a node itself: it makes its own, under a node of
its own added to the tree's root on the next frame (`CallDeferred`: the service is made while Godot may be making a
scene), as the kit's `SceneService` and Messy's `GodotPlayerService` do.

### A scene's services

Some services belong to a scene, and only some scenes have one: a time manager for the game's scene, none for the
menu's (decision 486). The composition can't hold those: `[Inject]` fills a node in its constructor, before it's in a
tree. A node in the scene provides it instead, and the nodes below find it:

```csharp
public interface ITimeManager { float Scale { get; } }

[ProvideToScene(typeof(ITimeManager))]                       // offered to its scene while it's in the tree
public sealed partial class TimeManagerNode : Node, ITimeManager
{
    public float Scale { get; set; } = 1;
}

public sealed partial class UnitView : Node2D
{
    [InjectFromScene] internal partial ITimeManager? Time { get; } // its scene's, read from _Ready on

    public override void _Process(double delta) => Rotation += (float)(delta * (Time?.Scale ?? 1));
}
```

Put the provider in the scenes that have the service, anywhere in their tree. Loum.Godot.Generators writes, in its
constructor, hooks on its own `TreeEntered` and `TreeExiting`: it's offered to its scene's root (the `.tscn`'s root it
was saved in, its `Owner`; else its parent) and withdrawn when it leaves, so its `_EnterTree` stays free; it implements
each service it names (LOUM1410 otherwise), several attributes for several, and may `[Inject]` too. An
`[InjectFromScene]` property is `partial` and get-only (LOUM1411 otherwise): its getter walks up from the node to the
nearest provider, once the node is in the tree, and keeps it. Read it from `_Ready` on: every node of a scene has
entered the tree, its providers offered, before any `_Ready`; before the tree, or in a scene without one, a nullable
property is `null`, and a non-nullable one throws saying which provider its scene lacks; a provider that leaves is
looked for again. A found one is kept, a miss isn't: in a scene that may have none, read it once in `_Ready` into a
field rather than at every frame, each read walking up the tree. Its type is an interface or a plain class, never a
Godot class (LOUM1411): Godot would show that as the script's variable and read it itself. A node spawned in play
under a scene finds that scene's. Without the attribute, `this.TryGetInScene(out ITimeManager? time)` (`SceneServices`)
does the same walk. One provider of a type per scene: a second replaces the first, with a warning. The build checks
the provider, not whether a scene has one: that's the price of a scene opting in.

## Loading scenes in the background

The scenes are a set, each loaded and unloaded by its key (decision 483), through `ISceneService`, bound by the kit:

```csharp
await scenes.Load(MyScenes.Hud, SceneLayer.Overlay);       // false when it can't load, or is loaded already (said)
await scenes.Switch([(MyScenes.Game, SceneLayer.World)], [MyScenes.Menu], screen); // all or none, at one frame
if (scenes.TryGet<Hud>(MyScenes.Hud, out var hud)) hud.Show(); // the scene's root, once it's shown
await scenes.Unload(MyScenes.Hud);
```

A key's name is the scene's `res://` or `uid://` path. `World` follows the game's camera, `Overlay` is fixed on
screen; each scene sits in a node of its own in its layer, added when it's asked for, so scenes stack in the order
they were asked for. Every call starts at once: await one before the next to order them. `Preload` loads a scene
without showing it, and a later `Load` or `Switch` takes it over. Progress goes to an `IProgress<float>`; a loading
screen is the game's own scene, shown around the wait and passed as the progress (Messy's `LoadingScreen`).

`SceneService` loads scenes on Godot's loader threads. Before the first one, it loads every C# script of the game on
the main thread (`ScriptWarmup`, #240): GodotSharp fills a cache, with no lock, the first time a script of each native
base loads, and two loader threads filling it at once corrupt it. A game adding scripts needs nothing more: they're
found by their `[ScriptPath]`, and it says at start when one can't load. The smoke run checks the cache holds every
script's base. One thing it can't cover: a Godot object of a type with no script path (a generic class), made while a
scene loads, by a `Resource` script's constructor: such a constructor makes none.

## Reading the looks

What an entry shows (its `look`, decision 97) is a resource of the game's, one per entry, written by **Write looks**
(decision 504, below): a node takes the kit's `ILooks` by `[Inject]` and reads an entry's look by the bake's handle:

```csharp
public partial class BuildingView : Node2D
{
    [Inject] internal ILooks Looks { get; set; } = null!;

    public void Show(EntryKey<BuildingEntry> building)
    {
        var look = Looks.Of(building);                 // a BuildingLook: Name, Description, Icon, Prefab...
        if (look.Prefab?.Instantiate() is { } prefab)  // an asset the artist hasn't set yet is null
            AddChild(prefab);
    }
}

await Looks.Preload(MessyLooks.Buildings, screen);    // a loading screen's: every building's look, in the background
```

Each section's look is a class, `BuildingLook`, a property a slot, typed (`text` a `string`, `color` a `Color`,
`number` a `float`, `texture` a `Texture2D`, `animation` a `SpriteFrames`, `prefab` a `PackedScene`, `sound` the game's
`SoundKey`, from the key's name the artist sets); an entry adding slots of its own has a class deriving it
(`GoblinShamanLook : UnitLook`), what `Of` gives typed as the section's. A slot renamed in the data stops the code that
reads it from compiling. The game's service (Messy's `MessyLooks`, generated beside the classes) derives the kit's
`LookService`, bound once in the composition: `Bind<ILooks>().As(Singleton).To<MessyLooks>()`. It loads a look's `.tres`
the first time it's asked for and keeps it; `Preload` loads a set on Godot's loader threads, the game's scripts warmed up
first as the scenes' are, its progress reported, and a later `Of` takes each, finished or not. A look missing, or of
another class, is said once in the output and given empty: the game never stops on a look. A test or a mod's looks built
in memory replace the binding, never the nodes. Loum's `LookStore` holds that logic, engine-agnostic, tested with a fake
loader.

## The in-game console

`Console/ConsoleView.tscn` is the console's view (#227): the log, the line typed, its hint and its completions, over
everything. The game loads it once, as an overlay, at its start (`KitScenes.Console`, Messy's `Bootstrap`), so it lives
as long as the game. The key under Esc opens and closes it, by its place (` on QWERTY, ² on AZERTY): the
`loum_console` action, rebindable in Project Settings > Input Map. Enter runs the line, Tab completes, Up and Down
browse what was typed, Esc closes. It's on a canvas layer of its own (15), above the other overlays. While it's open
its line has the keyboard and the keys it doesn't take stop at it, so the game's `_UnhandledInput` gets none; a node
that polls the keyboard (`Input.GetVector`, `Input.IsActionPressed`) skips its keys while `ConsoleView.Typing(this)`,
as Messy's `CameraRig` does. A dev build shows Godot's warnings and errors in it too. Its look is the scene's: restyle it in the editor.
`IConsole` (Loum's `CommandConsole`, `Loum.Presentation.Console`) is bound in the kit's global setup: a node takes it by
`[Inject]`.

The sim's commands come by themselves (#226): the game's `SimHost` makes `Commands = new SimCommands(LoumCommands.Catalogue,
session, Console)` in `Start`, after adding the parsers of its own types (Messy's `PositionParser`), and the host adds
them, answers them after each step and abandons them when the game ends. A command of the game's over the session, not
the sim's (Messy's `can_place`), goes in `GameCommands`, one object made in `Start` beside `Commands`: the host adds it
after them and removes it when the game ends or the sim fails, so it never outlives its session. `SimHost`'s own
commands are `pause [on|off]` and `step [ticks]`.

### Adding a console command

A method of a node (or of any class) marked `[ConsoleCommand]` is a command; its class is `partial`:

```csharp
public partial class CameraRig : Camera2D
{
    [Inject]
    internal IConsole Console { get; set; } = null!;

    public override void _EnterTree() => Console.Add(this);
    public override void _ExitTree() => Console.Remove(this);

    /// <summary>Centres the camera on a tile.</summary>
    /// <param name="x">The tile's column.</param>
    /// <param name="y">The tile's row.</param>
    [ConsoleCommand("camera.goto")]
    public void GoTo(int x, int y) => CenterOn(x, y);
}
```

- Loum.Presentation.Generators writes the rest: no registration, no reflection. Its `<summary>` is `help`'s text, each
  `<param>` the parameter's. A command lives as long as the object added: `Add` when it's there, `Remove` when it goes.
- The name is lowercase words of letters, digits and `_`, joined by dots; `help`, `commands` and `clear` are the
  console's own. `DevOnly = true` leaves it out of a release build, for a cheat.
- A parameter is read from what's typed: `int`, `long`, `float`, `double`, `bool` (`true`, `on`…), `string` (quotes
  keep spaces), a unit's `SimId` (its number), an enum's member by name, a data entry's `Ref<T>` by key (completed
  from the data). A default value makes it optional. Another type needs a parser of the game's: a class implementing
  `IConsoleParser<T>`, marked `[ConsoleParser(typeof(T))]`, added before the commands that use it,
  `Console.Context.Parsers.Add(new PositionParser())`.
- It returns `void` (it says "done"), a `string` (said), a `ConsoleResult` (`ConsoleResult.Failed("why")` for a refusal),
  or a `ValueTask`/`Task` of one for an answer that comes later. What it throws is its failure, said in the log.
- A mistake is a build error with its place: LOUM1501 to 1512 (a class not partial, a parameter no parser reads, a
  return the console can't read…).

## Writing an editor tool

The first one is **Write footprints** (#143, decision 437). The next ones follow its pattern; what
is the kit's is shared, what is the tool's is its own.

**The kit's (reuse it):**

- **How a tool is loaded.** `plugin.cfg` enables `Editor/LoumEditorPlugin.cs`, an `EditorPlugin`
  (`[Tool]`, the whole file under `#if TOOLS`, so no export carries it). A tool is a `KitTool` (its name, a
  sentence saying what it does, how it runs) in the plugin's list, which makes it an item of
  Project > Tools > Loum and a row of the **Loum dock** (`Editor/ToolsDock.cs`: its button, what it
  does, what it said when it last ran, coloured by how it went), both added in `_EnterTree` and
  removed in `_ExitTree`; nothing in the editor's toolbar. An assembly reload calls neither: the menu
  and the dock stay as they were made, their handlers the plugin's methods by name (never a closure,
  which a reload can't restore), finding the tool by its name, so a tool added or renamed shows once
  the plugin is disabled and enabled again (Project Settings > Plugins). It runs when pressed, and says what it did in
  the Output panel and in the dock, which it brings to the front. A tool's
  editor settings (each user's own, under `loum/`) are boxes at the dock's foot, ticked unless unticked: Write sounds'
  run on a bank's reimport, Write looks' after a build when the data changed (its only run on Play, before the game
  starts). What follows the art by itself hooks the plugin's `SceneSaved` instead (Footprint
  on save, below), saying what it did in the Output panel only, never a dialog in the way of a save;
  what it runs outside the editor runs in the background, behind a modal progress window when it
  takes long enough to see.
- **How it finds the game.** `Editor/EditorGame.cs`: an abstract `RefCounted` the game derives
  once, as a `[Tool]` script, named in `project.godot` under `loum/editor/game`. It gives the data
  folder, the game's program, the map's projection and the lists of elements a tool works on. No
  tool names a game; a tool needing more of the game adds an abstract member here.
- **How it writes into the data: a generated file of its own, never a hand-written one** (decision
  441). Through the game's program, never by itself: the tool hands it plain values on standard
  input as JSON, and a Loum command (`Loum.Presentation.FootprintCommand` for footprints) makes
  what the tool stands for and rewrites the tool's own file in the data folder it's given
  (`Generated/footprints.yaml`), whole: a header saying it's generated and not to be edited, the
  game's section for it (`footprints:`) with its entries sorted by key, LF, no byte order mark, no
  time, so the same input writes the same bytes on every machine, and the file is written only when
  its text changes. Entries the run wasn't given are kept. Element names are keys, never paths. The
  data is read and merged but not checked, so the error the run is there to fix (a map object the
  generator places without a footprint) never stops it. A read-only file is refused; the new text is
  written beside the target (a symbolic link's target, so the link stays), with its mode, then
  moved over it, so a failure leaves the old file whole. A mod runs the same tool or command on its
  own folder. A game's list of elements is compiled code, so a tool must never be the only way out
  of data that stops the build: the data is read without its checks, the headless runner and the
  game's verb work whatever the data's state, and a new element is added in the order the
  designer's guide gives (entry, scene, list, build, write, then the generator places it). The program is the one every build of the Godot project publishes for the language
  server, in the folder the build names in `artifacts/server/platform.txt` (its own runtime
  identifier, never guessed again), run from the project's folder; built from older sources
  (decision 233's stamp), it says so first, and the plugin shows it as a warning. A Unity tool, or a
  script, writes the same JSON and runs the same command.
- **How it runs headless.** `Editor/EditorTools.tscn` (`EditorToolRunner`, whose code is under
  `#if TOOLS`, so an export holds the scene and the script's path but no code) runs a tool by its
  name after `--` and quits with its exit code:
  `godot-mono --headless --path . res://addons/loum_godot/Editor/EditorTools.tscn -- footprints` (`sounds`,
  `looks`). A new tool adds its name there.
- **How it runs the game's program.** `Editor/ToolProgram.cs`: a `ProgramRun` (the program, its folder, its arguments,
  what it's given on its standard input, its limit, and how to delete what a run stopped at its limit was writing),
  made on the editor's thread, run on any (decision 448). Write footprints, a save's footprint and Write looks share it.
- **How it's tested.** Everything engine-agnostic is in Loum and tested by `dotnet test`: the
  command with plain vertices (`Loum/Tests/Presentation/FootprintCommandTests.cs`, as a Unity tool
  would call it), the writer, the shapes' rings and the conversion
  (`ShapeOutlinesTests.cs`). The Godot side, kept to reading nodes, is exercised by the headless
  run (run it twice: the data's bytes must not change the second time) and by the presenter's
  smoke run, which checks the shapes the tool would write against those committed, and saves a
  scene through the save hook's code on a copy of the data.

**Write footprints' own:**

- `Editor/FootprintShapes.cs`: an element's scene instantiated (no script of it runs), the
  `CollisionShape2D` and `CollisionPolygon2D` children of its `StaticBody2D` nodes read, each a
  shape: a polygon as one ring, a rectangle's four corners, a circle or a capsule cut into 32
  vertices, a convex polygon's points, disabled ones left out; each node's transform built from
  its position, rotation, scale and skew up to the scene's root (`Loum.Presentation.Affine`, a
  quarter turn exact); the rings cut by `ShapeOutlines` and turned into whole milli-tiles from the
  scene's origin, the point the element stands on, by `Isometric.ShapeVertex` (decision 444). The
  command writes those shapes into the data, and beside them the rows of sub-tiles they block
  standing at a tile's centre, as many a tile as the data's `map: { sub_tiles }` says (decision
  445; Messy's five); the sim moves the shapes to wherever the generator places the element, to
  the milli-tile, and masks what they cover there (`Loum.Values.Footprints.Of`). Changing
  `sub_tiles` changes every row: run the tool again (it writes the rows of elements it isn't given
  again too), or `check` refuses the rows that aren't what the shapes give.
- `Editor/FootprintTool.cs`: every element of `EditorGame.Footprinted` read, those whose root's box
  is unticked reported and left as they are, the rest sent to `footprints <data folder> -`, one with
  no collider as `"shapes": []`, which the command takes as its footprint removed; all or nothing.
- **Footprint on save** (#149, decision 443). `FootprintNode.cs` (runtime side, `[Tool]`): the root
  of an element's scene derives it (Messy's `MapObjectMarker`), and its exported box,
  `FootprintFromColliders`, true unless unticked, says the footprint follows its colliders. In the
  editor only (`#if TOOLS`, `Engine.IsEditorHint()`), it adds an internal child,
  `Editor/FootprintPreview.cs`, which reads its shapes five times a second through
  `FootprintShapes.Read(Node, ...)` and `Footprints.Of` at `EditorGame.SubTiles`, draws the
  sub-tiles they block over the art (the element standing at a tile's centre), and gives the node's
  configuration warnings: no collider ("this object blocks nothing"), a shape the tool refuses or
  that blocks nothing, a scene in no element's list, and a footprint out of date: what the
  colliders give isn't the element's entry in the generated file, read from the file
  (`FootprintCommand.Current`), so whatever wrote it or failed to counts. A removal of an element
  the game's map places (`EditorGame.Placed`) says the build then fails. Polling rather than
  each node's signals, so a collider moved, resized, added, removed or toggled shows whatever
  changed it. `Editor/FootprintSave.cs`: on `SceneSaved` (every scene the editor saves), the root's
  script read from the scene's state first, so other scenes cost nothing; one whose root is a ticked
  `FootprintNode` read from the file just saved, its element found in `EditorGame.Footprinted` by
  its path (none: a warning, nothing written), and that one element sent to the same command, which
  writes only what differs, or removes its footprint when it has no collider. What the save gives is
  read on the editor's thread at the save, and the program run on another
  (Loum's `DataWrites`): one at a time, in the order the saves came, so the last save's state
  wins, polled by the plugin's `_Process`, which says each in the Output panel, and shows a modal
  progress window (an indeterminate `ProgressBar`) once one has run 0.3 s, until none is left; the
  program is stopped after 5 s (Write footprints' after a minute), and what it was writing beside
  the generated file deleted. While any is queued, the editor holds Loum's `WriteLock` on
  `artifacts/data-writes.lock` (decision 448), which the bake waits for, at most 5 s, before it reads
  the data: Godot runs Play's save and then its build in one call, so the build waits for the writes
  the save queued. Write footprints, the plugin leaving the tree (disabled, the editor quitting) and
  an assembly reload (the outgoing assembly's `Unloading`: a reload never calls `_ExitTree`) wait for
  them first, the editor's thread blocked meanwhile (5 s at most each), its window then not redrawn. A failure is a
  warning in the Output panel, the node then warning of its footprint out of date; the scene is
  saved anyway. An unticked scene is
  never written, by a save or by Write footprints; a scene whose root isn't the kit's node counts
  as ticked.
- Its determinism: what reaches the command is whole numbers. The circle's vertices come from a
  table of literals, never `Math.Cos`; every other step is `+`, `−`, `×`, `÷` of doubles, which
  IEEE 754 rounds the same everywhere, and one round to the nearest milli-tile. Only a node turned
  by an angle that isn't a quarter turn goes through `Math.Sin` and `Math.Cos`, whose last bit a
  platform may round otherwise: that moves a vertex only when it lies within about 1e-12 of half a
  milli-tile. The data, not the shapes, is what the sim and CI read.
- A circle or a capsule is a 32-gon *inside* it, its vertices on the curve: a circle that only
  just reaches a sub-tile's centre can miss it, by up to 0.5 % of its radius. Draw it a little
  larger, or check what the tool wrote.
- The scene's root is where the game places the element: its position is never read, and a root
  turned, scaled or skewed is refused (it would turn the art in the game but not the footprint);
  turn or scale the shapes or a node under the root instead. A shape under a top-level node, or
  under a node that isn't 2D, is refused too, as is a `CollisionPolygon2D` built as segments.

**Write looks' own** (decision 504):

- `Editor/LooksTool.cs`: the game's program run as `looks <data folder>` (Loum's `LookCommand`) from the project's
  folder, within a minute, the bake's lock held meanwhile (decision 448), so a build started then compiles the classes
  it writes whole; stopped at its limit, what it was writing beside the looks is deleted from
  `EditorGame.LooksFolder`. A class written or removed is compiled code: it says to build again. After it wrote, the
  plugin scans Godot's file system, so the editor reloads a look it has open, and stamps what it wrote from
  (`LookCommand.Stamp`: the data's YAML and the program) in the project's editor metadata; after a build (the editor's
  start and each assembly reload, and Play's build before the game runs) it runs again when that stamp changed, unless
  its box in the dock is unticked.
- What the command writes, into the game's looks folder (Messy's `Messy/Presenter/Looks/`), never edited by hand but for
  the artist's slots: in `Generated/`, a `[GlobalClass]` class per section and per entry adding slots, each in a file
  named as its class (`BuildingLook.cs`, never a `.g.cs`: Godot finds a script's class by its file's name, and would
  register none), and the service (`MessyLooks.g.cs`); a `.tres` per entry, `<section>/<key>.tres`, in Godot 4.7's own
  text, so an artist's save there and a rewrite give the same bytes: each value the data writes set, listed as the
  data's with its source in the resource's metadata (`_loum_data`, hidden from Godot's inspector), each asset slot the
  data leaves out as the artist set it, with what it names (an inline `SpriteFrames` among them), its ids and uids
  kept, one external resource a file however many slots name it. A slot the data takes over is the data's; one it stops
  writing is unset, the artist's again; an entry gone has its `.tres` removed, a class gone its file and `.uid`, said.
  Only what it wrote is removed (a `.tres` holding the data's sources): an artist's own resource saved beside the looks
  is never touched. It lists the artist's to-do: each asset slot set
  neither in the data nor in Godot. All or nothing: data with an error, a slot C# or Godot would refuse (one named as
  a member every resource has, `free`, `script`), a `.tres` it can't read, an asset of another kind than its slot, or
  a sound written in the data (no key of the game's stands for a file yet) writes nothing, said.
- **The data's slots, read-only in the inspector** (decision 100): `Editor/LooksInspector.cs`, an
  `EditorInspectorPlugin` the plugin adds, handles a resource holding the data's sources. Each slot the data owns is
  Godot's own editor for it, read-only, its source under it, "set in buildings.yaml:24", and an **Edit in YAML** button
  opening that file at that line in Godot's external editor (Editor Settings > Text Editor > External, its arguments
  as Godot gives them for a script). Without one, the file is selected in the FileSystem dock, its line said in the
  Output panel: Godot 4.7 opens a text file in its own editor from there, but gives a plugin no way to open one at a
  line. A slot the data leaves out keeps Godot's editor: the artist's. Two things of Godot's inspector it works with:
  the editor a plugin makes for a property (`EditorInspector.InstantiatePropertyEditor`) is made by asking the plugins
  again, so it leaves that ask to Godot (else it recurses until the editor crashes); and the inspector sets each
  editor's read-only state after its plugins, so it sets its own deferred. `Editor/LookInspection.cs` holds what the
  smoke run checks of it as a game: the source of a slot, and the external editor's arguments; `Editor/InspectorCheck.cs`
  checks it in the real editor, headless: `./godot --headless -e --path . -- --inspect-looks` inspects a look whose data
  owns a slot and quits 0 when each slot the data owns is read-only with its source and its button, each other
  editable, 1 otherwise.
- Tested: the command on a small data folder (`Loum/Tests/Presentation/LookCommandTests.cs`, its generated files as
  snapshots), Godot's text format (`GodotLookFilesTests.cs`), the service's logic (`LookStoreTests.cs`); Messy's
  committed looks are what its data writes (`Messy/Tests/Data/LookWriteTests.cs`, CI having no Godot); the smoke run
  loads every building's look and instantiates its prefab, checks the inspector's sources and the external editor's
  arguments, and runs the published program as the tool does on a copy of the looks, which must write nothing; and the
  editor's `-- --inspect-looks` checks the inspector itself.
